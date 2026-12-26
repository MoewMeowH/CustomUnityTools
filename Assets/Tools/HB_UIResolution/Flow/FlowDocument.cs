using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HB.UIResolution.Flow
{
    /// <summary>플로우 파일에서 할 일이 적힌 줄 하나 (잘못 적은 줄도 하나로 친다).</summary>
    internal sealed class FlowItem
    {
        /// <summary>파일의 줄 번호 (1부터).</summary>
        public int Line;
        public string Source;
        /// <summary>잘못된 줄이면 null.</summary>
        public FlowStep Step;
        /// <summary>잘못된 줄의 이유. 맞는 줄이면 null.</summary>
        public string Error;
        /// <summary>앞 할 일과 이 줄 사이의 주석. 없으면 빈 글.</summary>
        public string Comment;
    }

    /// <summary>
    /// 플로우 파일 글을 할 일 목록으로 보고 고친다. 고치는 함수는 새 글을 돌려주고 이 객체는 그대로다.
    /// 건드린 줄만 바뀐다 — 주석 · 빈 줄 · 줄 끝 문자는 있던 자리에 그대로 남는다.
    /// </summary>
    internal sealed class FlowDocument
    {
        private readonly List<string> m_Lines = new List<string>();
        /// <summary>줄마다의 끝 문자. 마지막 줄은 늘 빈 글이다.</summary>
        private readonly List<string> m_Ends = new List<string>();
        private readonly List<FlowItem> m_Items = new List<FlowItem>();
        private readonly int m_TimeoutLine;

        internal IReadOnlyList<FlowItem> Items => m_Items;
        internal float TimeoutSeconds { get; }

        internal FlowDocument(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                bool cr = line.Length > 0 && line[line.Length - 1] == '\r';
                m_Lines.Add(cr ? line.Substring(0, line.Length - 1) : line);
                m_Ends.Add(cr ? "\r\n" : "\n");
            }
            int last = m_Lines.Count - 1;
            if (m_Ends[last] == "\r\n")
                m_Lines[last] += "\r"; // 뒤에 \n이 없는 \r은 줄 끝이 아니다
            m_Ends[last] = string.Empty;

            var errors = new List<FlowError>();
            FlowScript script = FlowScript.Parse(text, errors);
            TimeoutSeconds = script.TimeoutSeconds;
            m_TimeoutLine = script.TimeoutLine;
            foreach (FlowStep step in script.Steps)
                m_Items.Add(new FlowItem { Line = step.Line, Source = step.Source, Step = step });
            foreach (FlowError error in errors)
            {
                if (error.Line > 0)
                    m_Items.Add(new FlowItem { Line = error.Line, Source = error.Source, Error = error.Message });
            }
            m_Items.Sort((a, b) => a.Line.CompareTo(b.Line));

            int from = 0;
            foreach (FlowItem item in m_Items)
            {
                item.Comment = CommentsBetween(from, item.Line - 1);
                from = item.Line;
            }
        }

        private string CommentsBetween(int from, int to)
        {
            var sb = new StringBuilder();
            for (int i = from; i < to; i++)
            {
                string line = m_Lines[i].Trim();
                if (line.Length > 0 && line[0] == '#')
                    sb.Append(sb.Length == 0 ? string.Empty : "\n").Append(line.Substring(1).Trim());
            }
            return sb.ToString();
        }

        /// <summary><paramref name="index"/>번째 할 일 앞에 한 줄을 넣는다. 할 일 수와 같으면 맨 뒤.</summary>
        internal string Insert(int index, string line)
        {
            var lines = new List<string>(m_Lines);
            var ends = new List<string>(m_Ends);
            int at = LineBefore(index);
            lines.Insert(at, line);
            ends.Insert(Math.Min(at, ends.Count - 1), ends.Count > 1 ? ends[0] : "\n");
            return Join(lines, ends);
        }

        internal string Replace(int index, string line)
        {
            var lines = new List<string>(m_Lines) { [m_Items[index].Line - 1] = line };
            return Join(lines, m_Ends);
        }

        /// <summary>할 일을 지운다. 그 위의 주석은 남는다.</summary>
        internal string Remove(IEnumerable<int> indexes)
        {
            var lines = new List<string>(m_Lines);
            var ends = new List<string>(m_Ends);
            foreach (int index in Descending(indexes))
            {
                int line = m_Items[index].Line - 1;
                if (lines.Count == 1)
                {
                    lines[0] = string.Empty;
                    break;
                }
                // 마지막 줄을 지우면 앞줄의 끝 문자가 빠져야 파일 끝 모양이 그대로다.
                ends.RemoveAt(Math.Min(line, ends.Count - 2));
                lines.RemoveAt(line);
            }
            return Join(lines, ends);
        }

        /// <summary>할 일들을 차례를 지키며 <paramref name="index"/>번째 할 일 앞으로 옮긴다 (옮기기 전 차례로 센다). 주석은 따라가지 않는다.</summary>
        internal string Move(ICollection<int> indexes, int index)
        {
            // 같이 옮기는 줄에 붙이면 자리가 사라지므로 안 옮기는 줄까지 거슬러 간다.
            while (index > 0 && indexes.Contains(index - 1))
                index--;
            var lines = new List<string>(m_Lines);
            int at = LineBefore(index);
            List<int> descending = Descending(indexes);
            foreach (int moved in descending)
                lines.Insert(at, m_Lines[m_Items[moved].Line - 1]);
            foreach (int moved in descending)
            {
                int line = m_Items[moved].Line - 1;
                lines.RemoveAt(line >= at ? line + descending.Count : line);
            }
            return Join(lines, m_Ends);
        }

        /// <summary>한 줄이 기다리는 최대 초를 바꾼다. 적힌 줄이 없으면 첫 할 일 앞에 넣는다.</summary>
        internal string SetTimeout(float seconds)
        {
            string line = "timeout " + seconds.ToString("0.###", CultureInfo.InvariantCulture);
            if (m_TimeoutLine == 0)
                return Insert(0, line);
            var lines = new List<string>(m_Lines) { [m_TimeoutLine - 1] = line };
            return Join(lines, m_Ends);
        }

        /// <summary>
        /// 이 할 일 앞에 넣을 때 들어갈 줄 (0부터). 앞 할 일의 바로 다음 줄이라, 사이의 주석은 뒤 할 일에 붙어 남는다.
        /// 잘못된 줄이 timeout 줄보다 위에 있어도 그 위로는 가지 않는다 (timeout이 맨 위가 아니면 읽지 못한다).
        /// </summary>
        private int LineBefore(int index)
        {
            if (index > 0)
                return Math.Max(m_Items[index - 1].Line, m_TimeoutLine);
            if (m_Items.Count > 0)
                return Math.Max(m_Items[0].Line - 1, m_TimeoutLine);
            int end = m_Lines.Count;
            while (end > 0 && string.IsNullOrWhiteSpace(m_Lines[end - 1]))
                end--;
            return end;
        }

        private static List<int> Descending(IEnumerable<int> indexes)
        {
            var list = new List<int>(indexes);
            list.Sort((a, b) => b.CompareTo(a));
            return list;
        }

        private static string Join(List<string> lines, List<string> ends)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
                sb.Append(lines[i]).Append(ends[i]);
            return sb.ToString();
        }
    }
}
