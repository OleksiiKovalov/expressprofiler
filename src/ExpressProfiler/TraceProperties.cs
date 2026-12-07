using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Serialization;

namespace ExpressProfiler
{
    public partial class TraceProperties : Form
    {
        public enum StringFilterCondition
        {
            Like,
            NotLike
        }

        public enum IntFilterCondition
        {
            Equal,
            NotEqual,
            GreaterThan,
            LessThan
        }

        public static StringFilterCondition ParseStringCondition(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "like":
                case "eq":
                case "=": return StringFilterCondition.Like;
                case "notlike": return StringFilterCondition.NotLike;
            }
            throw new FormatException("Unknown filter condition: " + value);
        }

        public static IntFilterCondition ParseIntCondition(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "equal":
                case "eq":
                case "=":
                    return IntFilterCondition.Equal;
                case "notequal":
                case "ne":
                case "!=":
                case "<>": return IntFilterCondition.NotEqual;
                case "greaterthan":
                case "ge":
                case ">": return IntFilterCondition.GreaterThan;
                case "lessthan":
                case "le":
                case "<": return IntFilterCondition.LessThan;
            }
            throw new FormatException("Unknown filter condition: " + value);
        }

        [Serializable]
        public class TraceSettings
        {
            public TraceEventsColumns EventsColumns;
            public TraceFilters Filters;

            public TraceSettings()
            {
                EventsColumns = new TraceEventsColumns
                {
                    BatchCompleted = true,
                    RPCCompleted = true,
                    StartTime = true,
                    EndTime = true
                };
                Filters = new TraceFilters
                {
                    MaximumEventCount = 5000,
                    CpuFilterCondition = IntFilterCondition.GreaterThan,
                    ReadsFilterCondition = IntFilterCondition.GreaterThan,
                    WritesFilterCondition = IntFilterCondition.GreaterThan,
                    DurationFilterCondition = IntFilterCondition.GreaterThan
                };
            }

            public string GetAsXmlString()
            {
                XmlSerializer x = new XmlSerializer(typeof(TraceSettings));
                using (StringWriter sw = new StringWriter())
                {
                    x.Serialize(sw, this);
                    return sw.ToString();
                }
            }

            public static TraceSettings GetDefaultSettings()
            {
                return new TraceSettings();
            }

            public TraceSettings GetCopy()
            {
                return new TraceSettings
                {
                    EventsColumns = new TraceEventsColumns
                    {
                        BatchCompleted = EventsColumns.BatchCompleted,
                        BatchStarting = EventsColumns.BatchStarting,
                        ExistingConnection = EventsColumns.ExistingConnection,
                        LoginLogout = EventsColumns.LoginLogout,
                        RPCCompleted = EventsColumns.RPCCompleted,
                        RPCStarting = EventsColumns.RPCStarting,
                        SPStmtCompleted = EventsColumns.SPStmtCompleted,
                        SPStmtStarting = EventsColumns.SPStmtStarting,
                        UserErrorMessage = EventsColumns.UserErrorMessage,
                        ApplicationName = EventsColumns.ApplicationName,
                        HostName = EventsColumns.HostName,
                        DatabaseName = EventsColumns.DatabaseName,
                        EndTime = EventsColumns.EndTime,
                        ObjectName = EventsColumns.ObjectName,
                        StartTime = EventsColumns.StartTime,
                        BlockedProcessReport = EventsColumns.BlockedProcessReport,
                        SQLStmtStarting = EventsColumns.SQLStmtStarting,
                        SQLStmtCompleted = EventsColumns.SQLStmtCompleted
                    },
                    Filters = new TraceFilters
                    {
                        CPU = Filters.CPU,
                        CpuFilterCondition = Filters.CpuFilterCondition,
                        DatabaseName = Filters.DatabaseName,
                        DatabaseNameFilterCondition = Filters.DatabaseNameFilterCondition,
                        Duration = Filters.Duration,
                        DurationFilterCondition = Filters.DurationFilterCondition,
                        LoginName = Filters.LoginName,
                        HostName = Filters.HostName,
                        HostNameFilterCondition = Filters.HostNameFilterCondition,
                        LoginNameFilterCondition = Filters.LoginNameFilterCondition,
                        Reads = Filters.Reads,
                        ReadsFilterCondition = Filters.ReadsFilterCondition,
                        TextData = Filters.TextData,
                        TextDataFilterCondition = Filters.TextDataFilterCondition,
                        Writes = Filters.Writes,
                        WritesFilterCondition = Filters.WritesFilterCondition,
                        MaximumEventCount = Filters.MaximumEventCount,
                        SPID = Filters.SPID,
                        SPIDFilterCondition = Filters.SPIDFilterCondition,
                        ApplicationName = Filters.ApplicationName,
                        ApplicationNameFilterCondition = Filters.ApplicationNameFilterCondition
                    }
                };
            }
        }

        internal TraceSettings m_currentsettings;

        // XmlSerializer does not write a value equal to its [DefaultValue]. On load it creates this object with the
        // parameterless constructor (all false), so every [DefaultValue] here must stay false.
        [Serializable]
        public class TraceEventsColumns
        {
            [Category(@"Events")]
            [DisplayName(@"ExistingConnection")]
            [Description(@"The ExistingConnection event class indicates the properties of existing user connections when the trace was started. The server raises one ExistingConnection event per existing user connection.")]
            [DefaultValue(false)]
            public bool ExistingConnection { get; set; }
            [Category(@"Events")]
            [DisplayName(@"LoginLogout")]
            [Description(@"The Audit Login event class indicates that a user has successfully logged in to SQL Server. Events in this class are fired by new connections or by connections that are reused from a connection pool. The Audit Logout event class indicates that a user has logged out of (logged off) Microsoft SQL Server. Events in this class are fired by new connections or by connections that are reused from a connection pool.")]
            [DefaultValue(false)]
            public bool LoginLogout { get; set; }
            [Category(@"Events")]
            [DisplayName(@"RPC:Starting")]
            [Description(@"The RPC:Starting event class indicates that a remote procedure call has started.")]
            [DefaultValue(false)]
            public bool RPCStarting { get; set; }
            [Category(@"Events")]
            [DisplayName(@"RPC:Completed")]
            [Description(@"The RPC:Completed event class indicates that a remote procedure call has been completed. ")]
            [DefaultValue(false)]
            public bool RPCCompleted { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SQL:BatchStarting")]
            [Description(@"The SQL:BatchStarting event class indicates that a Transact-SQL batch is starting.")]
            [DefaultValue(false)]
            public bool BatchStarting { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SQL:BatchCompleted")]
            [Description(@"The SQL:BatchCompleted event class indicates that the Transact-SQL batch has completed. ")]
            [DefaultValue(false)]
            public bool BatchCompleted { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SP:StmtCompleted")]
            [Description(@"The SP:StmtCompleted event class indicates that a Transact-SQL statement within a stored procedure has completed. ")]
            [DefaultValue(false)]
            public bool SPStmtCompleted { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SP:StmtStarting")]
            [Description(@"The SP:StmtStarting event class indicates that a Transact-SQL statement within a stored procedure has started. ")]
            [DefaultValue(false)]
            public bool SPStmtStarting { get; set; }
            [Category(@"Events")]
            [DisplayName(@"User Error Message")]
            [Description(@"The User Error Message event class displays the error message as seen by the user in the case of an error or exception. The error message text appears in the TextData field.")]
            [DefaultValue(false)]
            public bool UserErrorMessage { get; set; }
            [Category(@"Events")]
            [DisplayName(@"Blocked process report")]
            [Description(@"The Blocked Process Report event class indicates that a task has been blocked for more than a specified amount of time. This event class does not include system tasks or tasks that are waiting on non deadlock-detectable resources.")]
            [DefaultValue(false)]
            [XmlElement("BlockedProcessPeport")] // the element name of earlier versions, kept so that saved settings still load
            public bool BlockedProcessReport { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SQL:StmtStarting")]
            [Description(@"The SQL:StmtStarting event class indicates that a Transact-SQL statement has started.")]
            [DefaultValue(false)]
            public bool SQLStmtStarting { get; set; }
            [Category(@"Events")]
            [DisplayName(@"SQL:StmtCompleted")]
            [Description(@"The SQL:StmtCompleted event class indicates that a Transact-SQL statement has completed. ")]
            [DefaultValue(false)]
            public bool SQLStmtCompleted { get; set; }

            [Category(@"Columns")]
            [DisplayName(@"Start time")]
            [Description(@"The time at which the event started, when available.")]
            [DefaultValue(false)]
            public bool StartTime { get; set; }
            [Category(@"Columns")]
            [DisplayName(@"End time")]
            [Description(@"The time at which the event ended. This column is not populated for event classes that refer to an event that is starting, such as SQL:BatchStarting or SP:Starting.")]
            [DefaultValue(false)]
            public bool EndTime { get; set; }
            [Category(@"Columns")]
            [DisplayName(@"DatabaseName")]
            [Description(@"The name of the database in which the user statement is running.")]
            [DefaultValue(false)]
            public bool DatabaseName { get; set; }
            [Category(@"Columns")]
            [DisplayName(@"Application name")]
            [Description(@"The name of the client application that created the connection to an instance of SQL Server. This column is populated with the values passed by the application and not the name of the program.")]
            [DefaultValue(false)]
            public bool ApplicationName { get; set; }
            [Category(@"Columns")]
            [DisplayName(@"Object name")]
            [Description(@"The name of the object that is referenced.")]
            [DefaultValue(false)]
            public bool ObjectName { get; set; }
            [Category(@"Columns")]
            [DisplayName(@"Host name")]
            [Description(@"Name of the client computer that originated the request.")]
            [DefaultValue(false)]
            public bool HostName { get; set; }
        }

        [Serializable]
        public class TraceFilters
        {
            [Category(@"CPU")]
            [DisplayName(@"Condition")]
            public IntFilterCondition CpuFilterCondition { get; set; }
            [Category(@"CPU")]
            [DisplayName(@"Value")]
            public int? CPU { get; set; }

            [Category(@"DatabaseName")]
            [DisplayName(@"Condition")]
            public StringFilterCondition DatabaseNameFilterCondition { get; set; }
            [Category(@"DatabaseName")]
            [DisplayName(@"Value")]
            public string DatabaseName { get; set; }

            [Category(@"Duration")]
            [DisplayName(@"Condition")]
            public IntFilterCondition DurationFilterCondition { get; set; }
            [Category(@"Duration")]
            [DisplayName(@"Value")]
            public int? Duration { get; set; }

            [Category(@"LoginName")]
            [DisplayName(@"Condition")]
            public StringFilterCondition LoginNameFilterCondition { get; set; }
            [Category(@"LoginName")]
            [DisplayName(@"Value")]
            public string LoginName { get; set; }

            [Category(@"HostName")]
            [DisplayName(@"Condition")]
            public StringFilterCondition HostNameFilterCondition { get; set; }
            [Category(@"HostName")]
            [DisplayName(@"Value")]
            public string HostName { get; set; }

            [Category(@"Reads")]
            [DisplayName(@"Condition")]
            public IntFilterCondition ReadsFilterCondition { get; set; }
            [Category(@"Reads")]
            [DisplayName(@"Value")]
            public int? Reads { get; set; }

            [Category(@"TextData")]
            [DisplayName(@"Condition")]
            public StringFilterCondition TextDataFilterCondition { get; set; }
            [Category(@"TextData")]
            [DisplayName(@"Value")]
            public string TextData { get; set; }

            [Category(@"Writes")]
            [DisplayName(@"Condition")]
            public IntFilterCondition WritesFilterCondition { get; set; }
            [Category(@"Writes")]
            [DisplayName(@"Value")]
            public int? Writes { get; set; }

            [Category(@"Maximum events count")]
            [DisplayName(@"Maximum events count")]
            public int MaximumEventCount { get; set; }

            [Category(@"SPID")]
            [DisplayName(@"Condition")]
            public IntFilterCondition SPIDFilterCondition { get; set; }
            [Category(@"SPID")]
            [DisplayName(@"Value")]
            public int? SPID { get; set; }

            [Category(@"ApplicationName")]
            [DisplayName(@"Condition")]
            public StringFilterCondition ApplicationNameFilterCondition { get; set; }
            [Category(@"ApplicationName")]
            [DisplayName(@"Value")]
            public string ApplicationName { get; set; }

            /// <summary>
            /// Builds a test for captured events with the same meaning as the server-side trace filters:
            /// LIKE patterns for strings, the duration in milliseconds, and columns the event does not carry pass.
            /// </summary>
            internal Predicate<ProfilerEvent> CreatePredicate()
            {
                List<Predicate<ProfilerEvent>> tests = new List<Predicate<ProfilerEvent>>();
                AddStringTest(tests, ApplicationName, ApplicationNameFilterCondition, ProfilerEventColumns.ApplicationName);
                AddStringTest(tests, TextData, TextDataFilterCondition, ProfilerEventColumns.TextData);
                AddStringTest(tests, LoginName, LoginNameFilterCondition, ProfilerEventColumns.LoginName);
                AddStringTest(tests, HostName, HostNameFilterCondition, ProfilerEventColumns.HostName);
                AddStringTest(tests, DatabaseName, DatabaseNameFilterCondition, ProfilerEventColumns.DatabaseName);
                AddIntTest(tests, CPU, CpuFilterCondition, ProfilerEventColumns.CPU, 1);
                AddIntTest(tests, Reads, ReadsFilterCondition, ProfilerEventColumns.Reads, 1);
                AddIntTest(tests, Writes, WritesFilterCondition, ProfilerEventColumns.Writes, 1);
                AddIntTest(tests, Duration, DurationFilterCondition, ProfilerEventColumns.Duration, 1000);
                AddIntTest(tests, SPID, SPIDFilterCondition, ProfilerEventColumns.SPID, 1);
                return evt => tests.TrueForAll(test => test(evt));
            }

            private static void AddStringTest(List<Predicate<ProfilerEvent>> tests, string pattern, StringFilterCondition condition, int column)
            {
                if (string.IsNullOrEmpty(pattern)) return;
                Regex regex = SqlLikePattern.ToRegex(pattern);
                bool like = condition == StringFilterCondition.Like;
                tests.Add(evt => regex.IsMatch((string)evt.GetValue(column) ?? "") == like);
            }

            private static void AddIntTest(List<Predicate<ProfilerEvent>> tests, int? value, IntFilterCondition condition, int column, long scale)
            {
                if (!value.HasValue) return;
                long limit = value.Value * scale;
                tests.Add(evt =>
                {
                    if (!evt.ColumnIsSet(column)) return true;
                    long actual = evt.GetNumber(column);
                    switch (condition)
                    {
                        case IntFilterCondition.Equal: return actual == limit;
                        case IntFilterCondition.NotEqual: return actual != limit;
                        case IntFilterCondition.GreaterThan: return actual > limit;
                        case IntFilterCondition.LessThan: return actual < limit;
                        default: return true;
                    }
                });
            }
        }

        public TraceProperties()
        {
            InitializeComponent();
        }

        public void SetSettings(TraceSettings st)
        {
            m_currentsettings = st;
            edEvents.SelectedObject = m_currentsettings.EventsColumns;
            edFilters.SelectedObject = m_currentsettings.Filters;
        }

        private void btnReset_Click(object sender, EventArgs e)
        {
            SetSettings(TraceSettings.GetDefaultSettings());
        }

        private void btnSaveAsDefault_Click(object sender, EventArgs e)
        {
            Properties.Settings.Default.TraceSettings = m_currentsettings.GetAsXmlString();
            Properties.Settings.Default.Save();
        }

        internal static bool AtLeastOneEventSelected(TraceSettings ts)
        {
            return ts.EventsColumns.BatchCompleted
                    || ts.EventsColumns.BatchStarting
                    || ts.EventsColumns.LoginLogout
                    || ts.EventsColumns.ExistingConnection
                    || ts.EventsColumns.RPCCompleted
                    || ts.EventsColumns.RPCStarting
                    || ts.EventsColumns.SPStmtCompleted
                    || ts.EventsColumns.SPStmtStarting
                    || ts.EventsColumns.UserErrorMessage
                    || ts.EventsColumns.BlockedProcessReport
                    || ts.EventsColumns.SQLStmtStarting
                    || ts.EventsColumns.SQLStmtCompleted;
        }

        private void btnRun_Click(object sender, EventArgs e)
        {
            if (!AtLeastOneEventSelected(m_currentsettings))
            {
                MessageBox.Show("You should select at least 1 event", "Starting trace", MessageBoxButtons.OK, MessageBoxIcon.Error);
                tabControl1.SelectedTab = tabPage2;
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>
    /// Translates a T-SQL LIKE pattern into a regular expression with the same meaning:
    /// % is any run of characters, _ is one character, [...] and [^...] are character sets,
    /// case-insensitive, and a pattern without wildcards matches the whole value only.
    /// </summary>
    internal static class SqlLikePattern
    {
        public static Regex ToRegex(string pattern)
        {
            StringBuilder sb = new StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                switch (c)
                {
                    case '%':
                        sb.Append(".*");
                        break;
                    case '_':
                        sb.Append('.');
                        break;
                    case '[':
                        string characterClass = TryTranslateSet(pattern, i, out int close);
                        if (characterClass == null)
                        {
                            sb.Append(Regex.Escape(c.ToString()));
                            break;
                        }
                        sb.Append(characterClass);
                        i = close;
                        break;
                    default:
                        sb.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        }

        // Translates the set that starts at pattern[open] ('['); returns null when there is no valid set there,
        // so that the '[' is taken literally.
        private static string TryTranslateSet(string pattern, int open, out int close)
        {
            close = pattern.IndexOf(']', open + 2);
            if (close < 0) return null;
            string set = pattern.Substring(open + 1, close - open - 1);
            bool negate = set.StartsWith("^", StringComparison.Ordinal);
            if (negate) set = set.Substring(1);
            if (set.Length == 0) return null;
            string characterClass = (negate ? "[^" : "[") + EscapeSetCharacters(set) + "]";
            try
            {
                // Rejects sets the regex engine cannot take, such as a reversed range [z-a].
                new Regex(characterClass);
            }
            catch (ArgumentException)
            {
                return null;
            }
            return characterClass;
        }

        // Inside a set only '-' keeps its meaning (a range); everything else is literal.
        private static string EscapeSetCharacters(string set)
        {
            StringBuilder sb = new StringBuilder(set.Length);
            foreach (char c in set)
            {
                if (c == '\\' || c == '[' || c == ']' || c == '^')
                {
                    sb.Append('\\');
                }
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
