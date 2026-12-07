using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ExpressProfiler
{
    /// <summary>
    /// Compares grid rows by a typed sort key (a number, a date or a string), independent of the display format
    /// and of the current culture. Rows without a value sort first in ascending order.
    /// </summary>
    internal sealed class EventRowComparer : IComparer<ListViewItem>
    {
        private readonly Func<ListViewItem, object> m_KeySelector;
        private readonly bool m_Descending;

        public EventRowComparer(Func<ListViewItem, object> keySelector, SortOrder sortOrder)
        {
            m_KeySelector = keySelector;
            m_Descending = sortOrder == SortOrder.Descending;
        }

        public int Compare(ListViewItem x, ListViewItem y)
        {
            int result = CompareKeys(m_KeySelector(x), m_KeySelector(y));
            return m_Descending ? -result : result;
        }

        private static int CompareKeys(object x, object y)
        {
            if (x == null) return y == null ? 0 : -1;
            if (y == null) return 1;
            if (x is string sx && y is string sy) return string.Compare(sx, sy, StringComparison.OrdinalIgnoreCase);
            if (x.GetType() == y.GetType() && x is IComparable cx) return cx.CompareTo(y);
            return string.CompareOrdinal(x.GetType().FullName, y.GetType().FullName);
        }
    }
}
