using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace ExpressProfiler
{
    public partial class MainForm : Form
    {
        internal static readonly string versionString = GetVersionString();

        // Our own connections carry this application name; the trace filters them out.
        private const string TraceApplicationName = "Express Profiler";
        private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss.ffff";
        private static readonly TimeSpan ThreadStopTimeout = TimeSpan.FromSeconds(5);
        private static readonly int[] IntComparisonOperators =
            { ComparisonOperators.Equal, ComparisonOperators.NotEqual, ComparisonOperators.GreaterThan, ComparisonOperators.LessThan };
        private static readonly HashSet<string> FilterParameters = new HashSet<string>
            { "-cpu", "-duration", "-reads", "-writes", "-spid", "-databasename", "-loginname", "-hostname", "-textdata", "-applicationname" };

        private class PerfInfo
        {
            internal int m_count;
            internal readonly DateTime m_date = DateTime.Now;
        }

        public class PerfColumn
        {
            public string Caption;
            public int Column;
            public int Width;
            public string Format;
            public HorizontalAlignment Alignment = HorizontalAlignment.Left;
        }

        /// <summary>
        /// The Tag of every grid row: the event, its caption and its sequence number.
        /// </summary>
        private sealed class EventRow
        {
            internal EventRow(ProfilerEvent evt, string caption, long number)
            {
                Event = evt;
                Caption = caption;
                Number = number;
            }

            internal ProfilerEvent Event { get; }
            internal string Caption { get; }
            internal long Number { get; }
        }

        private enum ProfilingStateEnum { psStopped, psProfiling, psPaused }
        private RawTraceReader m_Rdr;

        private readonly YukonLexer m_Lex = new YukonLexer();
        private SqlConnection m_Conn;
        private Thread m_Thr;
        private volatile bool m_NeedStop = true;
        private ProfilingStateEnum m_ProfilingState;
        private int m_EventCount;
        private readonly List<ListViewItem> m_Cached = new List<ListViewItem>(1024);
        // While a filter on the captured events is active, m_Cached holds the matching rows and this list all rows.
        private readonly List<ListViewItem> m_CachedUnFiltered = new List<ListViewItem>(1024);
        private Predicate<ProfilerEvent> m_CapturedFilter;
        private string m_servername = "";
        private string m_username = "";
        private string m_userpassword = "";
        internal string lastpattern = "";
        private ListViewNF lvEvents;
        // Guards m_events and m_profilerexception, which the profiler thread writes.
        private readonly object m_EventsLock = new object();
        private Queue<ProfilerEvent> m_events = new Queue<ProfilerEvent>(10);
        private bool m_autostart;
        private bool dontUpdateSource;
        private bool m_InTimerTick;
        private Exception m_profilerexception;
        private readonly Queue<PerfInfo> m_perf = new Queue<PerfInfo>();
        private PerfInfo m_first, m_prev;
        private TraceProperties.TraceSettings m_currentsettings;
        private readonly List<PerfColumn> m_columns = new List<PerfColumn>();
        internal bool matchCase;
        internal bool wholeWord;

        public MainForm()
        {
            InitializeComponent();
            tbStart.DefaultItem = tbRun;
            Text = versionString;
            edPassword.TextBox.PasswordChar = '*';
            m_servername = Properties.Settings.Default.ServerName;
            m_username = Properties.Settings.Default.UserName;
            m_currentsettings = GetDefaultSettings();
            ParseCommandLine();
            InitLV();
            edServer.Text = m_servername;
            edUser.Text = m_username;
            edPassword.Text = m_userpassword;
            tbAuth.SelectedIndex = string.IsNullOrEmpty(m_username) ? 0 : 1;
            // A trace started from the command line does not change the saved server and user name.
            if (m_autostart) RunProfiling(false, false);
            UpdateButtons();
        }

        private static string GetVersionString()
        {
            Version version = typeof(MainForm).Assembly.GetName().Version;
            return string.Format(CultureInfo.InvariantCulture, "Express Profiler v{0}.{1}", version.Major, version.Minor);
        }

        private static TraceProperties.TraceSettings GetDefaultSettings()
        {
            string xml = Properties.Settings.Default.TraceSettings;
            if (!string.IsNullOrEmpty(xml))
            {
                try
                {
                    XmlSerializer x = new XmlSerializer(typeof(TraceProperties.TraceSettings));
                    using (StringReader sr = new StringReader(xml))
                    {
                        return (TraceProperties.TraceSettings)x.Deserialize(sr);
                    }
                }
                catch (InvalidOperationException)
                {
                    // The saved trace settings cannot be read (damaged or incompatible): use the defaults.
                }
            }
            return TraceProperties.TraceSettings.GetDefaultSettings();
        }

        private static bool TryParseNumber(string name, string value, List<string> errors, out int result)
        {
            if (value != null && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }
            errors.Add(value == null
                ? string.Format(CultureInfo.InvariantCulture, "{0}: a number is expected.", name)
                : string.Format(CultureInfo.InvariantCulture, "{0}: \"{1}\" is not a valid number.", name, value));
            result = 0;
            return false;
        }

        // A value that is missing or looks like the next switch (and is not a negative number) is not consumed.
        private static bool IsValueArgument(string value)
        {
            return value != null && (!value.StartsWith("-", StringComparison.Ordinal)
                || int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
        }

        private void SetDurationShorthand(int milliseconds)
        {
            m_currentsettings.Filters.DurationFilterCondition = TraceProperties.IntFilterCondition.GreaterThan;
            m_currentsettings.Filters.Duration = milliseconds;
        }

        /// <summary>
        /// Parses a filter argument of the form "-column condition value".
        /// Returns how many arguments after args[idx] were consumed (0 when args[idx] is not a filter argument).
        /// </summary>
        private int ParseFilterParam(string[] args, int idx, List<string> errors)
        {
            string name = args[idx].ToLowerInvariant();
            if (!FilterParameters.Contains(name)) return 0;
            if (idx + 2 >= args.Length)
            {
                errors.Add(string.Format(CultureInfo.InvariantCulture, "{0}: a condition and a value are expected.", args[idx]));
                return args.Length - idx - 1;
            }
            string condition = args[idx + 1];
            string value = args[idx + 2];
            TraceProperties.TraceFilters filters = m_currentsettings.Filters;
            try
            {
                switch (name)
                {
                    case "-cpu":
                    case "-duration":
                    case "-reads":
                    case "-writes":
                    case "-spid":
                        TraceProperties.IntFilterCondition intCondition = TraceProperties.ParseIntCondition(condition);
                        if (!TryParseNumber(args[idx], value, errors, out int number)) break;
                        switch (name)
                        {
                            case "-cpu":
                                filters.CPU = number;
                                filters.CpuFilterCondition = intCondition;
                                break;
                            case "-duration":
                                filters.Duration = number;
                                filters.DurationFilterCondition = intCondition;
                                break;
                            case "-reads":
                                filters.Reads = number;
                                filters.ReadsFilterCondition = intCondition;
                                break;
                            case "-writes":
                                filters.Writes = number;
                                filters.WritesFilterCondition = intCondition;
                                break;
                            case "-spid":
                                filters.SPID = number;
                                filters.SPIDFilterCondition = intCondition;
                                break;
                        }
                        break;
                    default:
                        TraceProperties.StringFilterCondition stringCondition = TraceProperties.ParseStringCondition(condition);
                        switch (name)
                        {
                            case "-databasename":
                                filters.DatabaseName = value;
                                filters.DatabaseNameFilterCondition = stringCondition;
                                break;
                            case "-loginname":
                                filters.LoginName = value;
                                filters.LoginNameFilterCondition = stringCondition;
                                break;
                            case "-hostname":
                                filters.HostName = value;
                                filters.HostNameFilterCondition = stringCondition;
                                break;
                            case "-textdata":
                                filters.TextData = value;
                                filters.TextDataFilterCondition = stringCondition;
                                break;
                            case "-applicationname":
                                filters.ApplicationName = value;
                                filters.ApplicationNameFilterCondition = stringCondition;
                                break;
                        }
                        break;
                }
            }
            catch (FormatException e)
            {
                errors.Add(args[idx] + ": " + e.Message);
            }
            return 2;
        }

        private void ParseCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            List<string> errors = new List<string>();
            int i = 1;
            while (i < args.Length)
            {
                string ep = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i].ToLowerInvariant())
                {
                    case "-s":
                    case "-server":
                        m_servername = ep ?? "";
                        i++;
                        break;
                    case "-u":
                    case "-user":
                        m_username = ep ?? "";
                        i++;
                        break;
                    case "-p":
                    case "-password":
                        m_userpassword = ep ?? "";
                        i++;
                        break;
                    case "-m":
                    case "-maxevents":
                        if (TryParseNumber(args[i], ep, errors, out int maxEvents))
                        {
                            m_currentsettings.Filters.MaximumEventCount = maxEvents;
                        }
                        if (IsValueArgument(ep)) i++;
                        break;
                    case "-d":
                        if (TryParseNumber(args[i], ep, errors, out int duration))
                        {
                            SetDurationShorthand(duration);
                        }
                        if (IsValueArgument(ep)) i++;
                        break;
                    case "-duration":
                        // "-duration <ms>" is the shorthand of -d, "-duration <condition> <value>" the filter form.
                        if (ep != null && int.TryParse(ep, NumberStyles.Integer, CultureInfo.InvariantCulture, out int shortDuration))
                        {
                            SetDurationShorthand(shortDuration);
                            i++;
                        }
                        else
                        {
                            i += ParseFilterParam(args, i, errors);
                        }
                        break;
                    case "-start":
                        m_autostart = true;
                        break;
                    case "-batchcompleted":
                        m_currentsettings.EventsColumns.BatchCompleted = true;
                        break;
                    case "-batchstarting":
                        m_currentsettings.EventsColumns.BatchStarting = true;
                        break;
                    case "-existingconnection":
                        m_currentsettings.EventsColumns.ExistingConnection = true;
                        break;
                    case "-loginlogout":
                        m_currentsettings.EventsColumns.LoginLogout = true;
                        break;
                    case "-rpccompleted":
                        m_currentsettings.EventsColumns.RPCCompleted = true;
                        break;
                    case "-rpcstarting":
                        m_currentsettings.EventsColumns.RPCStarting = true;
                        break;
                    case "-spstmtcompleted":
                        m_currentsettings.EventsColumns.SPStmtCompleted = true;
                        break;
                    case "-spstmtstarting":
                        m_currentsettings.EventsColumns.SPStmtStarting = true;
                        break;
                    default:
                        i += ParseFilterParam(args, i, errors);
                        break;
                }
                i++;
            }
            if (string.IsNullOrEmpty(m_servername))
            {
                m_servername = @".\sqlexpress";
            }
            if (errors.Count > 0)
            {
                MessageBox.Show("These command line arguments were ignored:\r\n\r\n" + string.Join("\r\n", errors),
                    "Command line", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void tbStart_Click(object sender, EventArgs e)
        {
            if (!TraceProperties.AtLeastOneEventSelected(m_currentsettings))
            {
                MessageBox.Show("You should select at least 1 event", "Starting trace", MessageBoxButtons.OK, MessageBoxIcon.Error);
                RunProfiling(true);
            }
            else
            {
                RunProfiling(false);
            }
        }

        private void UpdateButtons()
        {
            tbStart.Enabled = m_ProfilingState == ProfilingStateEnum.psStopped || m_ProfilingState == ProfilingStateEnum.psPaused;
            tbRun.Enabled = tbStart.Enabled;
            mnRun.Enabled = tbRun.Enabled;
            tbRunWithFilters.Enabled = ProfilingStateEnum.psStopped == m_ProfilingState;
            mnRunWithFilters.Enabled = tbRunWithFilters.Enabled;
            startTraceToolStripMenuItem.Enabled = tbStart.Enabled;
            tbStop.Enabled = m_ProfilingState == ProfilingStateEnum.psPaused || m_ProfilingState == ProfilingStateEnum.psProfiling;
            stopTraceToolStripMenuItem.Enabled = tbStop.Enabled;
            tbPause.Enabled = m_ProfilingState == ProfilingStateEnum.psProfiling;
            pauseTraceToolStripMenuItem.Enabled = tbPause.Enabled;
            tmrPollEvents.Enabled = m_ProfilingState == ProfilingStateEnum.psProfiling;
            edServer.Enabled = m_ProfilingState == ProfilingStateEnum.psStopped;
            tbAuth.Enabled = m_ProfilingState == ProfilingStateEnum.psStopped;
            edUser.Enabled = edServer.Enabled && (tbAuth.SelectedIndex == 1);
            edPassword.Enabled = edServer.Enabled && (tbAuth.SelectedIndex == 1);
        }

        private void InitLV()
        {
            lvEvents = new ListViewNF
                           {
                               Dock = DockStyle.Fill,
                               Location = new System.Drawing.Point(0, 0),
                               Name = "lvEvents",
                               Size = new System.Drawing.Size(979, 297),
                               TabIndex = 0,
                               VirtualMode = true,
                               UseCompatibleStateImageBehavior = false,
                               BorderStyle = BorderStyle.None,
                               FullRowSelect = true,
                               View = View.Details,
                               GridLines = true,
                               HideSelection = false,
                               MultiSelect = true,
                               AllowColumnReorder = false
                           };
            lvEvents.RetrieveVirtualItem += lvEvents_RetrieveVirtualItem;
            lvEvents.ItemSelectionChanged += lvEvents_ItemSelectionChanged;
            lvEvents.ColumnClick += lvEvents_ColumnClick;
            lvEvents.SelectedIndexChanged += lvEvents_SelectedIndexChanged;
            lvEvents.VirtualItemsSelectionRangeChanged += LvEventsOnVirtualItemsSelectionRangeChanged;
            lvEvents.ContextMenuStrip = contextMenuStrip1;
            splitContainer1.Panel1.Controls.Add(lvEvents);
            InitGridColumns();
        }

        private void InitColumns()
        {
            m_columns.Clear();
            m_columns.Add(new PerfColumn { Caption = "Event Class", Column = ProfilerEventColumns.EventClass, Width = 122 });
            m_columns.Add(new PerfColumn { Caption = "Text Data", Column = ProfilerEventColumns.TextData, Width = 255 });
            m_columns.Add(new PerfColumn { Caption = "Login Name", Column = ProfilerEventColumns.LoginName, Width = 79 });
            m_columns.Add(new PerfColumn { Caption = "CPU", Column = ProfilerEventColumns.CPU, Width = 82, Alignment = HorizontalAlignment.Right, Format = "#,0" });
            m_columns.Add(new PerfColumn { Caption = "Reads", Column = ProfilerEventColumns.Reads, Width = 78, Alignment = HorizontalAlignment.Right, Format = "#,0" });
            m_columns.Add(new PerfColumn { Caption = "Writes", Column = ProfilerEventColumns.Writes, Width = 78, Alignment = HorizontalAlignment.Right, Format = "#,0" });
            m_columns.Add(new PerfColumn { Caption = "Duration, ms", Column = ProfilerEventColumns.Duration, Width = 82, Alignment = HorizontalAlignment.Right, Format = "#,0" });
            m_columns.Add(new PerfColumn { Caption = "SPID", Column = ProfilerEventColumns.SPID, Width = 50, Alignment = HorizontalAlignment.Right });

            if (m_currentsettings.EventsColumns.StartTime) m_columns.Add(new PerfColumn { Caption = "Start time", Column = ProfilerEventColumns.StartTime, Width = 140, Format = DateTimeFormat });
            if (m_currentsettings.EventsColumns.EndTime) m_columns.Add(new PerfColumn { Caption = "End time", Column = ProfilerEventColumns.EndTime, Width = 140, Format = DateTimeFormat });
            if (m_currentsettings.EventsColumns.DatabaseName) m_columns.Add(new PerfColumn { Caption = "DatabaseName", Column = ProfilerEventColumns.DatabaseName, Width = 70 });
            if (m_currentsettings.EventsColumns.ObjectName) m_columns.Add(new PerfColumn { Caption = "Object name", Column = ProfilerEventColumns.ObjectName, Width = 70 });
            if (m_currentsettings.EventsColumns.ApplicationName) m_columns.Add(new PerfColumn { Caption = "Application name", Column = ProfilerEventColumns.ApplicationName, Width = 70 });
            if (m_currentsettings.EventsColumns.HostName) m_columns.Add(new PerfColumn { Caption = "Host name", Column = ProfilerEventColumns.HostName, Width = 70 });

            m_columns.Add(new PerfColumn { Caption = "#", Column = -1, Width = 53, Alignment = HorizontalAlignment.Right });
        }

        private void InitGridColumns()
        {
            InitColumns();
            lvEvents.BeginUpdate();
            try
            {
                lvEvents.Columns.Clear();
                foreach (PerfColumn pc in m_columns)
                {
                    var l = lvEvents.Columns.Add(pc.Caption, pc.Width);
                    l.TextAlign = pc.Alignment;
                }
            }
            finally
            {
                lvEvents.EndUpdate();
            }
        }

        private void LvEventsOnVirtualItemsSelectionRangeChanged(object sender, ListViewVirtualItemsSelectionRangeChangedEventArgs listViewVirtualItemsSelectionRangeChangedEventArgs)
        {
            UpdateSourceBox();
        }

        void lvEvents_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateSourceBox();
        }

        void lvEvents_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            lvEvents.ToggleSortOrder();
            lvEvents.SetSortIcon(e.Column, lvEvents.SortOrder);
            PerfColumn pc = m_columns[e.Column];
            m_Cached.Sort(new EventRowComparer(lvi => GetSortKey(lvi, pc), lvEvents.SortOrder));
            lvEvents.Invalidate();
            UpdateSourceBox();
            ShowSelectedEvent();
        }

        private static object GetSortKey(ListViewItem lvi, PerfColumn pc)
        {
            EventRow row = (EventRow)lvi.Tag;
            if (pc.Column == -1) return row.Number;
            if (pc.Column == ProfilerEventColumns.EventClass) return row.Caption;
            return row.Event.GetValue(pc.Column);
        }

        private static string GetEventCaption(ProfilerEvent evt)
        {
            return ProfilerEvents.GetName(evt.EventClass);
        }

        private static string GetFormattedValue(ProfilerEvent evt, int column, string format, IFormatProvider provider)
        {
            return ProfilerEventColumns.Duration == column
                ? (evt.Duration / 1000).ToString(format, provider)
                : evt.GetFormattedData(column, format, provider);
        }

        private ListViewItem CreateListItem(ProfilerEvent evt, string caption)
        {
            m_EventCount++;
            ListViewItem lvi = new ListViewItem(caption) { Tag = new EventRow(evt, caption, m_EventCount) };
            string[] items = new string[m_columns.Count - 1];
            for (int i = 1; i < m_columns.Count; i++)
            {
                PerfColumn pc = m_columns[i];
                items[i - 1] = pc.Column == -1
                    ? m_EventCount.ToString("#,0", CultureInfo.CurrentCulture)
                    : GetFormattedValue(evt, pc.Column, pc.Format, CultureInfo.CurrentCulture) ?? "";
            }
            lvi.SubItems.AddRange(items);
            return lvi;
        }

        private void AddMarker(string caption)
        {
            AppendEvents(new List<ListViewItem> { CreateListItem(new ProfilerEvent(), caption) });
        }

        private void AppendEvents(List<ListViewItem> items)
        {
            if (items.Count == 0) return;
            ListViewItem current = lvEvents.SelectedIndices.Count > 0 ? m_Cached[lvEvents.SelectedIndices[0]] : null;
            foreach (ListViewItem lvi in items)
            {
                if (m_CapturedFilter != null)
                {
                    m_CachedUnFiltered.Add(lvi);
                    if (!m_CapturedFilter(((EventRow)lvi.Tag).Event)) continue;
                }
                m_Cached.Add(lvi);
            }
            int maximum = m_currentsettings.Filters.MaximumEventCount;
            TrimToMaximum(m_Cached, maximum);
            TrimToMaximum(m_CachedUnFiltered, maximum);
            lvEvents.VirtualListSize = m_Cached.Count;
            if (tbScroll.Checked)
            {
                SelectSingleItem(m_Cached.Count - 1, true);
            }
            else if (current != null)
            {
                SelectSingleItem(m_Cached.IndexOf(current), false);
            }
            lvEvents.Invalidate();
        }

        private static void TrimToMaximum(List<ListViewItem> list, int maximum)
        {
            if (maximum >= 0 && list.Count > maximum)
            {
                list.RemoveRange(0, list.Count - maximum);
            }
        }

        private void SelectSingleItem(int index, bool ensureVisible)
        {
            if (index < 0 || index >= m_Cached.Count) return;
            dontUpdateSource = true;
            try
            {
                lvEvents.SetAllSelected(false);
                ListViewItem lvi = lvEvents.Items[index];
                lvi.Focused = true;
                lvi.Selected = true;
            }
            finally
            {
                dontUpdateSource = false;
            }
            if (ensureVisible)
            {
                lvEvents.EnsureVisible(index);
            }
            UpdateSourceBox();
        }

        private void ProfilerThread(object state)
        {
            RawTraceReader reader = (RawTraceReader)state;
            try
            {
                while (!m_NeedStop && reader.TraceIsActive)
                {
                    ProfilerEvent evt = reader.Next();
                    if (evt != null)
                    {
                        lock (m_EventsLock)
                        {
                            m_events.Enqueue(evt);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (!m_NeedStop)
                {
                    lock (m_EventsLock)
                    {
                        m_profilerexception = e;
                    }
                }
            }
        }

        private SqlConnection GetConnection()
        {
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder
            {
                DataSource = edServer.Text.Trim(),
                InitialCatalog = "master",
                ApplicationName = TraceApplicationName,
                // Not pooled: closing the connection ends the session, and the server drops the trace with it.
                Pooling = false
            };
            if (tbAuth.SelectedIndex == 1)
            {
                builder.UserID = edUser.Text;
                builder.Password = edPassword.Text;
            }
            else
            {
                builder.IntegratedSecurity = true;
            }
            return new SqlConnection(builder.ConnectionString);
        }

        private void StartProfiling(bool saveConnectionSettings)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                m_perf.Clear();
                m_first = null;
                m_prev = null;
                if (m_ProfilingState == ProfilingStateEnum.psPaused)
                {
                    ResumeProfiling();
                    return;
                }
                CloseTraceConnection();
                ResetCapturedFilter();
                InitGridColumns();
                m_EventCount = 0;
                m_Conn = GetConnection();
                m_Conn.Open();
                m_Rdr = new RawTraceReader(m_Conn);
                m_Rdr.CreateTrace();
                SetTraceEvents();
                SetTraceFilters();
                m_Cached.Clear();
                lock (m_EventsLock)
                {
                    m_events.Clear();
                    m_profilerexception = null;
                }
                lvEvents.VirtualListSize = 0;
                StartProfilerThread();
                if (saveConnectionSettings)
                {
                    SaveDefaultSettings();
                }
            }
            catch (Exception e)
            {
                if (m_ProfilingState == ProfilingStateEnum.psStopped)
                {
                    DiscardTrace();
                }
                MessageBox.Show(e.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                UpdateButtons();
                Cursor = Cursors.Default;
            }
        }

        private void SetTraceEvents()
        {
            TraceProperties.TraceEventsColumns events = m_currentsettings.EventsColumns;
            if (events.LoginLogout)
            {
                m_Rdr.SetEvent(ProfilerEvents.SecurityAudit.AuditLogin,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.HostName
                    );
                m_Rdr.SetEvent(ProfilerEvents.SecurityAudit.AuditLogout,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.ExistingConnection)
            {
                m_Rdr.SetEvent(ProfilerEvents.Sessions.ExistingConnection,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.BatchCompleted)
            {
                m_Rdr.SetEvent(ProfilerEvents.TSQL.SQLBatchCompleted,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.BatchStarting)
            {
                m_Rdr.SetEvent(ProfilerEvents.TSQL.SQLBatchStarting,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.RPCStarting)
            {
                m_Rdr.SetEvent(ProfilerEvents.StoredProcedures.RPCStarting,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ObjectName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.RPCCompleted)
            {
                m_Rdr.SetEvent(ProfilerEvents.StoredProcedures.RPCCompleted,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ObjectName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.SPStmtCompleted)
            {
                m_Rdr.SetEvent(ProfilerEvents.StoredProcedures.SPStmtCompleted,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ObjectName,
                               ProfilerEventColumns.ObjectID,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.SPStmtStarting)
            {
                m_Rdr.SetEvent(ProfilerEvents.StoredProcedures.SPStmtStarting,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ObjectName,
                               ProfilerEventColumns.ObjectID,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.UserErrorMessage)
            {
                m_Rdr.SetEvent(ProfilerEvents.ErrorsAndWarnings.UserErrorMessage,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.BlockedProcessReport)
            {
                m_Rdr.SetEvent(ProfilerEvents.ErrorsAndWarnings.BlockedProcessReport,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.SQLStmtStarting)
            {
                m_Rdr.SetEvent(ProfilerEvents.TSQL.SQLStmtStarting,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
            if (events.SQLStmtCompleted)
            {
                m_Rdr.SetEvent(ProfilerEvents.TSQL.SQLStmtCompleted,
                               ProfilerEventColumns.TextData,
                               ProfilerEventColumns.LoginName,
                               ProfilerEventColumns.CPU,
                               ProfilerEventColumns.Reads,
                               ProfilerEventColumns.Writes,
                               ProfilerEventColumns.Duration,
                               ProfilerEventColumns.SPID,
                               ProfilerEventColumns.StartTime,
                               ProfilerEventColumns.EndTime,
                               ProfilerEventColumns.DatabaseName,
                               ProfilerEventColumns.ApplicationName,
                               ProfilerEventColumns.HostName
                    );
            }
        }

        private void SetTraceFilters()
        {
            TraceProperties.TraceFilters filters = m_currentsettings.Filters;
            // The filter is in milliseconds, the trace column in microseconds.
            SetIntFilter(filters.Duration * 1000L, filters.DurationFilterCondition, ProfilerEventColumns.Duration);
            SetIntFilter(filters.Reads, filters.ReadsFilterCondition, ProfilerEventColumns.Reads);
            SetIntFilter(filters.Writes, filters.WritesFilterCondition, ProfilerEventColumns.Writes);
            SetIntFilter(filters.CPU, filters.CpuFilterCondition, ProfilerEventColumns.CPU);
            SetIntFilter(filters.SPID, filters.SPIDFilterCondition, ProfilerEventColumns.SPID);

            SetStringFilter(filters.LoginName, filters.LoginNameFilterCondition, ProfilerEventColumns.LoginName);
            SetStringFilter(filters.HostName, filters.HostNameFilterCondition, ProfilerEventColumns.HostName);
            SetStringFilter(filters.DatabaseName, filters.DatabaseNameFilterCondition, ProfilerEventColumns.DatabaseName);
            SetStringFilter(filters.TextData, filters.TextDataFilterCondition, ProfilerEventColumns.TextData);
            SetStringFilter(filters.ApplicationName, filters.ApplicationNameFilterCondition, ProfilerEventColumns.ApplicationName);

            m_Rdr.SetFilter(ProfilerEventColumns.ApplicationName, LogicalOperators.AND, ComparisonOperators.NotLike, TraceApplicationName);
        }

        private void SaveDefaultSettings()
        {
            Properties.Settings.Default.ServerName = edServer.Text;
            Properties.Settings.Default.UserName = tbAuth.SelectedIndex == 0 ? "" : edUser.Text;
            Properties.Settings.Default.Save();
        }

        private void SetIntFilter(long? value, TraceProperties.IntFilterCondition condition, int column)
        {
            if (null != value)
            {
                m_Rdr.SetFilter(column, LogicalOperators.AND, IntComparisonOperators[(int)condition], value);
            }
        }

        private void SetStringFilter(string value, TraceProperties.StringFilterCondition condition, int column)
        {
            if (!string.IsNullOrEmpty(value))
            {
                m_Rdr.SetFilter(column, LogicalOperators.AND
                    , condition == TraceProperties.StringFilterCondition.Like ? ComparisonOperators.Like : ComparisonOperators.NotLike
                    , value
                    );
            }
        }

        private void StartProfilerThread()
        {
            // Ends the read of a paused trace before the trace is started again.
            m_Rdr.Close();
            m_Rdr.StartTrace();
            m_NeedStop = false;
            m_Thr = new Thread(ProfilerThread) { IsBackground = true, Priority = ThreadPriority.Lowest };
            m_ProfilingState = ProfilingStateEnum.psProfiling;
            AddMarker("Trace started");
            m_Thr.Start(m_Rdr);
        }

        private void ResumeProfiling()
        {
            StartProfilerThread();
            UpdateButtons();
        }

        private void tbStop_Click(object sender, EventArgs e)
        {
            StopProfiling();
        }

        /// <summary>
        /// Stops the profiler thread: it ends by itself once the trace is stopped or closed on the server;
        /// if it does not, the running sp_trace_getdata call is cancelled.
        /// </summary>
        private void WaitForProfilerThread()
        {
            m_NeedStop = true;
            Thread thread = m_Thr;
            if (thread == null) return;
            if (!thread.Join(ThreadStopTimeout))
            {
                m_Rdr?.Cancel();
                thread.Join(ThreadStopTimeout);
            }
            if (!thread.IsAlive)
            {
                m_Thr = null;
            }
        }

        /// <summary>
        /// Closes the trace reader and the trace connection. Errors are ignored: the connection is discarded either way.
        /// </summary>
        private void CloseTraceConnection()
        {
            RawTraceReader reader = m_Rdr;
            SqlConnection connection = m_Conn;
            m_Rdr = null;
            m_Conn = null;
            if (m_Thr != null && m_Thr.IsAlive)
            {
                // The profiler thread still uses the reader (it is a background thread and ends with the process).
                return;
            }
            if (reader != null)
            {
                IgnoreConnectionErrors(reader.Cancel);
                IgnoreConnectionErrors(reader.Close);
            }
            connection?.Dispose();
        }

        /// <summary>
        /// Removes a trace that was created but could not be started, then closes its connection.
        /// </summary>
        private void DiscardTrace()
        {
            RawTraceReader reader = m_Rdr;
            SqlConnection connection = m_Conn;
            if (reader != null && connection != null && reader.TraceId > 0)
            {
                IgnoreConnectionErrors(() =>
                {
                    reader.StopTrace(connection);
                    reader.CloseTrace(connection);
                });
            }
            CloseTraceConnection();
        }

        // For best-effort cleanup only: the connection may already be broken.
        private static void IgnoreConnectionErrors(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is SqlException || e is InvalidOperationException)
            {
                // Nothing more can be done with a broken connection.
            }
        }

        /// <summary>
        /// Stops and closes the trace. Always ends in the stopped state, even when the server cannot be reached.
        /// </summary>
        private void StopProfiling(bool reportErrors = true)
        {
            if (m_ProfilingState == ProfilingStateEnum.psStopped) return;
            Exception error = null;
            Cursor = Cursors.WaitCursor;
            try
            {
                m_NeedStop = true;
                if (m_Rdr != null)
                {
                    try
                    {
                        using (SqlConnection cn = GetConnection())
                        {
                            cn.Open();
                            m_Rdr.StopTrace(cn);
                            m_Rdr.CloseTrace(cn);
                        }
                    }
                    catch (Exception e)
                    {
                        // Reported below; the local side of the trace is shut down regardless.
                        error = e;
                    }
                }
                WaitForProfilerThread();
                CloseTraceConnection();
                DrainEvents();
                m_ProfilingState = ProfilingStateEnum.psStopped;
                AddMarker("Trace stopped");
            }
            finally
            {
                m_ProfilingState = ProfilingStateEnum.psStopped;
                UpdateButtons();
                Cursor = Cursors.Default;
            }
            if (error != null && reportErrors)
            {
                MessageBox.Show("The trace could not be stopped on the server: " + error.Message
                    + "\r\n\r\nThe trace connection has been closed.", "Stop trace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void lvEvents_ItemSelectionChanged(object sender, ListViewItemSelectionChangedEventArgs e)
        {
            UpdateSourceBox();
        }

        private void UpdateSourceBox()
        {
            if (dontUpdateSource) return;
            StringBuilder sb = new StringBuilder();

            foreach (int i in lvEvents.SelectedIndices)
            {
                if (i >= m_Cached.Count) continue;
                ListViewItem lv = m_Cached[i];
                if (lv.SubItems[1].Text != "")
                {
                    sb.AppendFormat("{0}\r\ngo\r\n", lv.SubItems[1].Text);
                }
            }
            m_Lex.FillRichEdit(reTextData, sb.ToString());
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (m_ProfilingState == ProfilingStateEnum.psPaused || m_ProfilingState == ProfilingStateEnum.psProfiling)
            {
                if (MessageBox.Show("There are traces still running. Are you sure you want to close the application?", "ExpressProfiler", MessageBoxButtons.YesNo, MessageBoxIcon.Question
                    , MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                {
                    StopProfiling();
                }
                else
                {
                    e.Cancel = true;
                }
            }
        }

        private void lvEvents_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            e.Item = m_Cached[e.ItemIndex];
        }

        private void tbPause_Click(object sender, EventArgs e)
        {
            PauseProfiling();
        }

        private void PauseProfiling()
        {
            if (m_ProfilingState != ProfilingStateEnum.psProfiling) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                m_NeedStop = true;
                try
                {
                    using (SqlConnection cn = GetConnection())
                    {
                        cn.Open();
                        m_Rdr.StopTrace(cn);
                    }
                }
                catch (Exception e)
                {
                    StopProfiling(false);
                    MessageBox.Show("The trace could not be paused and has been stopped: " + e.Message, "Pause trace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                WaitForProfilerThread();
                DrainEvents();
                m_ProfilingState = ProfilingStateEnum.psPaused;
                AddMarker("Trace paused");
                UpdateButtons();
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        internal void SelectAllEvents(bool select)
        {
            lvEvents.BeginUpdate();
            dontUpdateSource = true;
            try
            {
                lvEvents.SetAllSelected(select);
            }
            finally
            {
                dontUpdateSource = false;
                UpdateSourceBox();
                lvEvents.EndUpdate();
            }
        }

        private void tmrPollEvents_Tick(object sender, EventArgs e)
        {
            // A message box shown below runs a message loop: do not let the timer re-enter.
            if (m_InTimerTick) return;
            m_InTimerTick = true;
            try
            {
                DrainEvents();
                UpdateEventsPerSecond();
                CheckProfilerThread();
            }
            finally
            {
                m_InTimerTick = false;
            }
        }

        private void DrainEvents()
        {
            Queue<ProfilerEvent> saved;
            lock (m_EventsLock)
            {
                if (m_events.Count == 0) return;
                saved = m_events;
                m_events = new Queue<ProfilerEvent>(10);
            }
            List<ListViewItem> items = new List<ListViewItem>(saved.Count);
            foreach (ProfilerEvent evt in saved)
            {
                items.Add(CreateListItem(evt, GetEventCaption(evt)));
            }
            AppendEvents(items);
        }

        /// <summary>
        /// Detects a profiler thread that ended while the trace should be running (an error, a lost connection,
        /// or the trace closed by someone else), stops the trace and tells the user.
        /// </summary>
        private void CheckProfilerThread()
        {
            if (m_ProfilingState != ProfilingStateEnum.psProfiling || m_NeedStop || m_Thr == null || m_Thr.IsAlive) return;
            Exception exc;
            lock (m_EventsLock)
            {
                exc = m_profilerexception;
                m_profilerexception = null;
            }
            StopProfiling(false);
            string message = exc != null
                ? "The trace has stopped because of an error: " + exc.Message
                : "The trace has ended unexpectedly: the connection to the server may have been lost, or the trace was closed on the server.";
            MessageBox.Show(message, "ExpressProfiler", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void UpdateEventsPerSecond()
        {
            if ((null == m_prev) || (DateTime.Now.Subtract(m_prev.m_date).TotalSeconds >= 1))
            {
                PerfInfo curr = new PerfInfo { m_count = m_EventCount };
                if (m_perf.Count >= 60)
                {
                    m_first = m_perf.Dequeue();
                }
                if (null == m_first) m_first = curr;
                if (null == m_prev) m_prev = curr;

                DateTime now = DateTime.Now;
                double d1 = now.Subtract(m_prev.m_date).TotalSeconds;
                double d2 = now.Subtract(m_first.m_date).TotalSeconds;
                slEPS.Text = String.Format("{0} / {1} EPS(last/avg for {2} second(s))",
                    (Math.Abs(d1 - 0) > 0.001 ? ((curr.m_count - m_prev.m_count) / d1).ToString("#,0.00") : ""),
                    (Math.Abs(d2 - 0) > 0.001 ? ((curr.m_count - m_first.m_count) / d2).ToString("#,0.00") : ""), d2.ToString("0"));

                m_perf.Enqueue(curr);
                m_prev = curr;
            }
        }

        private void tbAuth_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateButtons();
        }

        private void ClearTrace()
        {
            m_Cached.Clear();
            ResetCapturedFilter();
            lvEvents.VirtualListSize = 0;
            UpdateSourceBox();
            lvEvents.Invalidate();
        }

        private void tbClear_Click(object sender, EventArgs e)
        {
            ClearTrace();
        }

        private static void NewAttribute(XmlNode node, string name, string value)
        {
            XmlAttribute attr = node.OwnerDocument.CreateAttribute(name);
            attr.Value = value;
            node.Attributes.Append(attr);
        }

        private static void NewAttribute(XmlNode node, string name, string value, string namespaceURI)
        {
            XmlAttribute attr = node.OwnerDocument.CreateAttribute("ss", name, namespaceURI);
            attr.Value = value;
            node.Attributes.Append(attr);
        }

        /// <summary>
        /// Removes the characters that XML 1.0 does not allow (most control characters, unpaired surrogates).
        /// </summary>
        private static string ToXmlText(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            StringBuilder sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (XmlConvert.IsXmlChar(c))
                {
                    sb?.Append(c);
                }
                else if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], c))
                {
                    sb?.Append(c).Append(value[i + 1]);
                    i++;
                }
                else if (sb == null)
                {
                    sb = new StringBuilder(value.Length);
                    sb.Append(value, 0, i);
                }
            }
            return sb == null ? value : sb.ToString();
        }

        private int[] GetSelectedIndices()
        {
            int[] indices = new int[lvEvents.SelectedIndices.Count];
            lvEvents.SelectedIndices.CopyTo(indices, 0);
            Array.Sort(indices);
            return indices;
        }

        private void copyAllToClipboardToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyEventsToClipboard(false);
        }

        private void CopyEventsToClipboard(bool copySelected)
        {
            XmlDocument doc = new XmlDocument();
            XmlNode root = doc.CreateElement("events");
            if (copySelected)
            {
                foreach (int i in GetSelectedIndices())
                {
                    CreateEventRow(((EventRow)m_Cached[i].Tag).Event, root);
                }
            }
            else
            {
                foreach (ListViewItem lvi in m_Cached)
                {
                    CreateEventRow(((EventRow)lvi.Tag).Event, root);
                }
            }
            doc.AppendChild(root);
            doc.PreserveWhitespace = true;
            using (StringWriter writer = new StringWriter(CultureInfo.InvariantCulture))
            {
                using (XmlTextWriter textWriter = new XmlTextWriter(writer) { Formatting = Formatting.Indented })
                {
                    doc.Save(textWriter);
                    textWriter.Flush();
                    Clipboard.SetText(writer.ToString());
                }
            }
            MessageBox.Show("Event(s) data copied to clipboard", "Information", MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
        }

        private static void CreateEventRow(ProfilerEvent evt, XmlNode root)
        {
            XmlNode row = root.OwnerDocument.CreateElement("event");
            NewAttribute(row, "EventClass", evt.EventClass.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "CPU", evt.CPU.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "Reads", evt.Reads.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "Writes", evt.Writes.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "Duration", evt.Duration.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "SPID", evt.SPID.ToString(CultureInfo.InvariantCulture));
            NewAttribute(row, "LoginName", ToXmlText(evt.LoginName));
            NewAttribute(row, "DatabaseName", ToXmlText(evt.DatabaseName));
            NewAttribute(row, "ObjectName", ToXmlText(evt.ObjectName));
            NewAttribute(row, "ApplicationName", ToXmlText(evt.ApplicationName));
            NewAttribute(row, "HostName", ToXmlText(evt.HostName));
            row.InnerText = ToXmlText(evt.TextData);
            root.AppendChild(row);
        }

        private void copySelectedToClipboardToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyEventsToClipboard(true);
        }

        private void clearTraceWindowToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ClearTrace();
        }

        private void extractAllEventsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyEventsToClipboard(false);
        }

        private void extractSelectedEventsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyEventsToClipboard(true);
        }

        private void pauseTraceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            PauseProfiling();
        }

        private void stopTraceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            StopProfiling();
        }

        private void findToolStripMenuItem_Click(object sender, EventArgs e)
        {
            DoFind();
        }

        private void DoFind()
        {
            if (m_ProfilingState == ProfilingStateEnum.psProfiling)
            {
                MessageBox.Show("You cannot find when trace is running", "ExpressProfiler", MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                return;
            }
            using (FindForm f = new FindForm(this))
            {
                f.TopMost = this.TopMost;
                f.ShowDialog();
            }
        }

        private void selectAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (lvEvents.Focused && (m_ProfilingState != ProfilingStateEnum.psProfiling))
            {
                SelectAllEvents(true);
            }
            else if (reTextData.Focused)
            {
                reTextData.SelectAll();
            }
        }

        internal void PerformFind(bool forwards, bool wrapAround)
        {
            if (String.IsNullOrEmpty(lastpattern)) return;
            // The pattern is plain text, not a regular expression.
            string pattern = Regex.Escape(lastpattern);
            if (wholeWord)
            {
                pattern = @"(?<!\w)" + pattern + @"(?!\w)";
            }
            RegexOptions options = RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            Regex regex = new Regex(pattern, options);

            int count = m_Cached.Count;
            int current = lvEvents.FocusedItem?.Index ?? -1;
            if (current >= count) current = -1;
            int found;
            if (forwards)
            {
                found = FindText(regex, current + 1, count - 1, 1);
                if (found < 0 && wrapAround)
                {
                    // The wrapped pass ends at the focused row: when it is the only match, it is found again.
                    found = FindText(regex, 0, current, 1);
                }
            }
            else
            {
                found = FindText(regex, current < 0 ? count - 1 : current - 1, 0, -1);
                if (found < 0 && wrapAround && current >= 0)
                {
                    found = FindText(regex, count - 1, current, -1);
                }
            }
            if (found >= 0)
            {
                SelectSingleItem(found, true);
                return;
            }
            MessageBox.Show(String.Format("Failed to find \"{0}\". Searched to the end of data. ", lastpattern), "ExpressProfiler", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Returns the first index from "from" to "to" (inclusive, in the direction of step) whose TextData matches, or -1.
        private int FindText(Regex regex, int from, int to, int step)
        {
            for (int i = from; step > 0 ? i <= to : i >= to; i += step)
            {
                if (regex.IsMatch(((EventRow)m_Cached[i].Tag).Event.TextData))
                {
                    return i;
                }
            }
            return -1;
        }

        private void ShowSelectedEvent()
        {
            int focusedIndex = lvEvents.FocusedItem?.Index ?? -1;
            if ((focusedIndex > -1) && (focusedIndex < m_Cached.Count))
            {
                SelectSingleItem(focusedIndex, true);
            }
        }

        private void findNextToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_ProfilingState == ProfilingStateEnum.psProfiling)
            {
                MessageBox.Show("You cannot find when trace is running", "ExpressProfiler", MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                return;
            }
            PerformFind(true, false);
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void RunProfiling(bool showfilters, bool saveConnectionSettings = true)
        {
            if (showfilters)
            {
                TraceProperties.TraceSettings ts = m_currentsettings.GetCopy();
                using (TraceProperties frm = new TraceProperties())
                {
                    frm.SetSettings(ts);
                    if (DialogResult.OK != frm.ShowDialog()) return;
                    m_currentsettings = frm.m_currentsettings.GetCopy();
                }
            }
            StartProfiling(saveConnectionSettings);
        }

        private void tbRunWithFilters_Click(object sender, EventArgs e)
        {
            RunProfiling(true);
        }

        private void copyToXlsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyForExcel();
        }

        private void CopyForExcel()
        {
            // Clipboard.SetData copies the data into the clipboard at once, so the stream can be disposed afterwards.
            using (MemoryStream xmlStream = new MemoryStream(BuildExcelXml()))
            {
                Clipboard.SetData("XML Spreadsheet", xmlStream);
            }
            MessageBox.Show("Event(s) data copied to clipboard", "Information", MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
        }

        private static XmlNode AppendExcelCell(XmlDocument doc, XmlNode row, string urn, string dataType, string value)
        {
            XmlNode cell = doc.CreateElement("ss", "Cell", urn);
            row.AppendChild(cell);
            XmlNode data = doc.CreateElement("ss", "Data", urn);
            cell.AppendChild(data);
            NewAttribute(data, "Type", dataType, urn);
            data.InnerText = ToXmlText(value);
            return cell;
        }

        /// <summary>
        /// Builds an Excel 2003 XML spreadsheet of all events in the grid, as UTF-8 bytes.
        /// </summary>
        private byte[] BuildExcelXml()
        {
            const string urn = "urn:schemas-microsoft-com:office:spreadsheet";
            XmlDocument doc = new XmlDocument();
            doc.AppendChild(doc.CreateXmlDeclaration("1.0", "utf-8", null));
            doc.AppendChild(doc.CreateProcessingInstruction("mso-application", "progid='Excel.Sheet'"));
            XmlNode root = doc.CreateElement("ss", "Workbook", urn);
            NewAttribute(root, "xmlns:ss", urn);
            doc.AppendChild(root);

            XmlNode styles = doc.CreateElement("ss", "Styles", urn);
            root.AppendChild(styles);
            XmlNode style = doc.CreateElement("ss", "Style", urn);
            styles.AppendChild(style);
            NewAttribute(style, "ID", "s62", urn);
            XmlNode font = doc.CreateElement("ss", "Font", urn);
            style.AppendChild(font);
            NewAttribute(font, "Bold", "1", urn);

            XmlNode worksheet = doc.CreateElement("ss", "Worksheet", urn);
            root.AppendChild(worksheet);
            NewAttribute(worksheet, "Name", "Sql Trace", urn);
            XmlNode table = doc.CreateElement("ss", "Table", urn);
            worksheet.AppendChild(table);
            NewAttribute(table, "ExpandedColumnCount", m_columns.Count.ToString(CultureInfo.InvariantCulture), urn);

            foreach (ColumnHeader lv in lvEvents.Columns)
            {
                XmlNode column = doc.CreateElement("ss", "Column", urn);
                NewAttribute(column, "AutoFitWidth", "0", urn);
                NewAttribute(column, "Width", lv.Width.ToString(CultureInfo.InvariantCulture), urn);
                table.AppendChild(column);
            }

            XmlNode row = doc.CreateElement("ss", "Row", urn);
            table.AppendChild(row);
            foreach (ColumnHeader lv in lvEvents.Columns)
            {
                XmlNode cell = AppendExcelCell(doc, row, urn, "String", lv.Text);
                NewAttribute(cell, "StyleID", "s62", urn);
            }

            long rowNumber = 1;
            foreach (ListViewItem lvi in m_Cached)
            {
                EventRow eventRow = (EventRow)lvi.Tag;
                row = doc.CreateElement("ss", "Row", urn);
                table.AppendChild(row);
                foreach (PerfColumn pc in m_columns)
                {
                    if (pc.Column == -1)
                    {
                        // The sequence number '#' of the exported row.
                        AppendExcelCell(doc, row, urn, "Number", rowNumber.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (pc.Column == ProfilerEventColumns.EventClass)
                    {
                        AppendExcelCell(doc, row, urn, "String", eventRow.Caption);
                    }
                    else
                    {
                        ProfilerColumnDataType type = ProfilerEventColumns.ProfilerColumnDataTypes[pc.Column];
                        bool numeric = type == ProfilerColumnDataType.Int || type == ProfilerColumnDataType.Long;
                        string value = GetFormattedValue(eventRow.Event, pc.Column,
                            type == ProfilerColumnDataType.DateTime ? pc.Format : "", CultureInfo.InvariantCulture);
                        AppendExcelCell(doc, row, urn, numeric ? "Number" : "String", value ?? "");
                    }
                }
                rowNumber++;
            }

            XmlWriterSettings settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
            using (MemoryStream stream = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(stream, settings))
                {
                    doc.Save(writer);
                }
                return stream.ToArray();
            }
        }

        private void mnAbout_Click(object sender, EventArgs e)
        {
            StringBuilder aboutMsg = new StringBuilder();
            aboutMsg.AppendLine(versionString + "\nhttps://github.com/OleksiiKovalov/expressprofiler");
            aboutMsg.AppendLine("Copyright © 2009-2026 Oleksii Kovalov. MIT License.");
            aboutMsg.AppendLine();
            aboutMsg.AppendLine("Filter Icon Downloaded From:");
            aboutMsg.AppendLine("    http://www.softicons.com/toolbar-icons/iconza-light-blue-icons-by-turbomilk/filter-icon");
            aboutMsg.AppendLine("    By Author Turbomilk:    http://turbomilk.com/");
            aboutMsg.AppendLine("    Used under Creative Commons License: http://creativecommons.org/licenses/by/3.0/");

            MessageBox.Show(aboutMsg.ToString(), "About", MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
        }

        private void tbStayOnTop_Click(object sender, EventArgs e)
        {
            SetStayOnTop();
        }

        private void SetStayOnTop()
        {
            tbStayOnTop.Checked = !tbStayOnTop.Checked;
            this.TopMost = tbStayOnTop.Checked;
        }

        private void tbTransparent_Click(object sender, EventArgs e)
        {
            SetTransparent();
        }

        private void SetTransparent()
        {
            tbTransparent.Checked = !tbTransparent.Checked;
            this.Opacity = tbTransparent.Checked ? 0.50 : 1;
        }

        private void stayOnTopToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SetStayOnTop();
        }

        private void transparentToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SetTransparent();
        }

        // Removes rows from the grid and, while a filter on the captured events is active, from the unfiltered list too.
        private void RemoveRows(HashSet<ListViewItem> removed)
        {
            m_Cached.RemoveAll(removed.Contains);
            m_CachedUnFiltered.RemoveAll(removed.Contains);
            lvEvents.VirtualListSize = m_Cached.Count;
            lvEvents.SetAllSelected(false);
            UpdateSourceBox();
            lvEvents.Invalidate();
        }

        private void deleteSelectedToolStripMenuItem_Click(object sender, EventArgs e)
        {
            HashSet<ListViewItem> removed = new HashSet<ListViewItem>();
            foreach (int i in GetSelectedIndices())
            {
                removed.Add(m_Cached[i]);
            }
            RemoveRows(removed);
        }

        private void keepSelectedToolStripMenuItem_Click(object sender, EventArgs e)
        {
            HashSet<ListViewItem> removed = new HashSet<ListViewItem>(m_Cached);
            foreach (int i in GetSelectedIndices())
            {
                removed.Remove(m_Cached[i]);
            }
            RemoveRows(removed);
        }

        private void SaveToExcelXmlFile()
        {
            using (SaveFileDialog sfd = new SaveFileDialog { Filter = "Excel XML|*.xml", Title = "Save the Excel XML file" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(sfd.FileName)) return;
                try
                {
                    File.WriteAllBytes(sfd.FileName, BuildExcelXml());
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    MessageBox.Show(e.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                MessageBox.Show(string.Format("File saved to: {0}", sfd.FileName), "Information", MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }

        private void SetFilterEvents()
        {
            if (m_CapturedFilter == null)
            {
                TraceProperties.TraceSettings ts = m_currentsettings.GetCopy();
                using (TraceProperties frm = new TraceProperties())
                {
                    frm.SetSettings(ts);
                    if (DialogResult.OK == frm.ShowDialog())
                    {
                        ts = frm.m_currentsettings;
                        m_CapturedFilter = ts.Filters.CreatePredicate();
                        lvEvents.SetAllSelected(false);
                        m_CachedUnFiltered.Clear();
                        m_CachedUnFiltered.AddRange(m_Cached);
                        m_Cached.Clear();
                        foreach (ListViewItem lvi in m_CachedUnFiltered)
                        {
                            if (m_Cached.Count < ts.Filters.MaximumEventCount && m_CapturedFilter(((EventRow)lvi.Tag).Event))
                            {
                                m_Cached.Add(lvi);
                            }
                        }
                        lvEvents.VirtualListSize = m_Cached.Count;
                        lvEvents.Invalidate();
                        UpdateSourceBox();
                        ShowSelectedEvent();
                    }
                }
            }
            tbFilterEvents.Checked = m_CapturedFilter != null;
        }

        private void ClearFilterEvents()
        {
            if (m_CapturedFilter != null)
            {
                m_Cached.Clear();
                m_Cached.AddRange(m_CachedUnFiltered);
                m_CachedUnFiltered.Clear();
                m_CapturedFilter = null;
                lvEvents.VirtualListSize = m_Cached.Count;
                lvEvents.SetAllSelected(false);
                lvEvents.Invalidate();
                UpdateSourceBox();
                ShowSelectedEvent();
            }
            tbFilterEvents.Checked = false;
        }

        // Turns the filter on the captured events off and forgets the unfiltered rows (used when the grid is cleared).
        private void ResetCapturedFilter()
        {
            m_CapturedFilter = null;
            m_CachedUnFiltered.Clear();
            tbFilterEvents.Checked = false;
        }

        private void saveAllEventsToExcelXmlFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveToExcelXmlFile();
        }

        private void filterCapturedEventsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SetFilterEvents();
        }

        private void clearCapturedFiltersToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ClearFilterEvents();
        }

        private void tbFilterEvents_Click(object sender, EventArgs e)
        {
            if (tbFilterEvents.Checked)
            {
                SetFilterEvents();
            }
            else
            {
                ClearFilterEvents();
            }
        }
    }
}
