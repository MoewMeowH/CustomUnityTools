using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace InGameConsoleSystem
{
    /// <summary>
    /// 고정 크기 링 목록 (오래된 것부터 버림). ListView.itemsSource로 쓰므로 비제네릭 IList를 읽기 전용으로 구현한다
    /// (ListView는 Count · 인덱서만 쓴다). 앞에서 빼기 · 뒤에 넣기가 O(1) — List.RemoveAt(0)의 배열 이동이 없다.
    /// </summary>
    internal sealed class LogRing : IList, IReadOnlyList<HLogCore.LogEntry>
    {
        private HLogCore.LogEntry[] m_Items;
        private int m_Head;
        private int m_Count;

        public LogRing(int capacity)
        {
            m_Items = new HLogCore.LogEntry[Math.Max(1, capacity)];
        }

        public int Capacity => m_Items.Length;
        public int Count => m_Count;

        public HLogCore.LogEntry this[int index]
        {
            get
            {
                if ((uint)index >= (uint)m_Count) throw new ArgumentOutOfRangeException(nameof(index));
                return m_Items[(m_Head + index) % m_Items.Length];
            }
        }

        public HLogCore.LogEntry First => m_Count > 0 ? m_Items[m_Head] : null;
        public HLogCore.LogEntry Last => m_Count > 0 ? m_Items[(m_Head + m_Count - 1) % m_Items.Length] : null;

        /// <summary>뒤에 넣는다. 가득 찼으면 가장 오래된 것을 빼서 돌려준다 (없으면 null).</summary>
        public HLogCore.LogEntry Push(HLogCore.LogEntry entry)
        {
            HLogCore.LogEntry evicted = null;
            if (m_Count == m_Items.Length)
            {
                evicted = m_Items[m_Head];
                m_Items[m_Head] = entry;
                m_Head = (m_Head + 1) % m_Items.Length;
            }
            else
            {
                m_Items[(m_Head + m_Count) % m_Items.Length] = entry;
                m_Count++;
            }
            return evicted;
        }

        public HLogCore.LogEntry PopFirst()
        {
            if (m_Count == 0) return null;
            var first = m_Items[m_Head];
            m_Items[m_Head] = null;
            m_Head = (m_Head + 1) % m_Items.Length;
            m_Count--;
            return first;
        }

        public void Clear()
        {
            Array.Clear(m_Items, 0, m_Items.Length);
            m_Head = 0;
            m_Count = 0;
        }

        /// <summary>크기를 바꾼다. 최신 것부터 새 크기만큼 남긴다.</summary>
        public void Resize(int capacity)
        {
            capacity = Math.Max(1, capacity);
            if (capacity == m_Items.Length) return;
            int keep = Math.Min(m_Count, capacity);
            int drop = m_Count - keep;
            var next = new HLogCore.LogEntry[capacity];
            for (int i = 0; i < keep; i++) next[i] = m_Items[(m_Head + drop + i) % m_Items.Length];
            m_Items = next;
            m_Head = 0;
            m_Count = keep;
        }

        /// <summary>조건에 맞는 것만 순서대로 남긴다 (같은 배열 안에서 앞으로 당김 — 새 배열 없음)</summary>
        public void RemoveWhereNot(Func<HLogCore.LogEntry, bool> keep)
        {
            int write = 0;
            for (int read = 0; read < m_Count; read++)
            {
                var entry = m_Items[(m_Head + read) % m_Items.Length];
                if (!keep(entry)) continue;
                m_Items[(m_Head + write) % m_Items.Length] = entry;
                write++;
            }
            for (int i = write; i < m_Count; i++) m_Items[(m_Head + i) % m_Items.Length] = null;
            m_Count = write;
        }

        public int IndexOf(HLogCore.LogEntry entry)
        {
            if (entry == null) return -1;
            // 선택한 로그는 대개 최근 것이므로 뒤에서부터 찾는다
            for (int i = m_Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(m_Items[(m_Head + i) % m_Items.Length], entry)) return i;
            }
            return -1;
        }

        // ---- IList (읽기 전용) ----
        object IList.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException();
        }

        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => true;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        int IList.Add(object value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        bool IList.Contains(object value) => IndexOf(value as HLogCore.LogEntry) >= 0;
        int IList.IndexOf(object value) => IndexOf(value as HLogCore.LogEntry);
        void IList.Insert(int index, object value) => throw new NotSupportedException();
        void IList.Remove(object value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();

        void ICollection.CopyTo(Array array, int index)
        {
            for (int i = 0; i < m_Count; i++) array.SetValue(this[i], index + i);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public IEnumerator<HLogCore.LogEntry> GetEnumerator()
        {
            for (int i = 0; i < m_Count; i++) yield return this[i];
        }
    }

    internal enum ConsoleLevelFilter
    {
        All,
        Info,
        Warning,
        Error
    }

    /// <summary>
    /// 인게임 콘솔 로그 목록의 데이터: 받은 로그 전체(코어 기록과 같은 개수) + 필터를 통과한 목록(ListView에 바인딩).
    /// 필터: 레벨 · 숨긴 태그(태그 없는 로그는 <see cref="UntaggedKey"/>) · 검색어("!단어"는 제외). 메인 스레드 전용.
    /// </summary>
    internal sealed class ConsoleLogList
    {
        /// <summary>태그 없는 로그를 태그 필터에서 부르는 이름 (에디터 HLog Console과 같음)</summary>
        public const string UntaggedKey = "[Untagged]";

        private LogRing m_All;
        private LogRing m_Visible;

        private ConsoleLevelFilter m_Level = ConsoleLevelFilter.All;
        // 실제 거르는 기준: 켠 레벨 집합 (인게임은 SetLevel로 하나만, 에디터 창은 SetLevelMask로 토글 셋)
        private bool m_ShowInfo = true;
        private bool m_ShowWarning = true;
        private bool m_ShowError = true;
        private readonly HashSet<string> m_HiddenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string m_SearchTerm = string.Empty;
        private bool m_ExcludeSearch;

        public ConsoleLogList(int capacity)
        {
            m_All = new LogRing(capacity);
            m_Visible = new LogRing(capacity);
        }

        public LogRing Visible => m_Visible;
        public int TotalCount => m_All.Count;
        public int Capacity => m_All.Capacity;
        public HLogCore.LogEntry LastReceived => m_All.Last;
        /// <summary>인게임 레벨 버튼용: <see cref="SetLevel"/>로 고른 값. 토글로 둘만 켠 경우(에디터 창)는 All로 보인다</summary>
        public ConsoleLevelFilter Level => m_Level;
        /// <summary>해석한 검색어 (제외 검색이면 "!" 뺀 것)</summary>
        public string SearchTerm => m_SearchTerm;
        public bool IsExcludeSearch => m_ExcludeSearch;
        public IReadOnlyCollection<string> HiddenTags => m_HiddenTags;

        public struct AddResult
        {
            /// <summary>상한으로 밀려난 로그 (없으면 null)</summary>
            public HLogCore.LogEntry Evicted;
            /// <summary>밀려나며 보이는 목록 맨 앞에서 빠진 개수 (0 또는 1)</summary>
            public int RemovedFromVisibleFront;
            /// <summary>보이는 목록 뒤에 붙었는지</summary>
            public bool AddedToVisible;
        }

        public AddResult Add(HLogCore.LogEntry entry)
        {
            var result = new AddResult();
            if (entry == null) return result;

            result.Evicted = m_All.Push(entry);
            if (result.Evicted != null && ReferenceEquals(m_Visible.First, result.Evicted))
            {
                m_Visible.PopFirst();
                result.RemovedFromVisibleFront = 1;
            }

            if (Matches(entry))
            {
                // 보이는 목록은 전체의 부분집합이라 넘치지 않는다 (같은 크기)
                m_Visible.Push(entry);
                result.AddedToVisible = true;
            }
            return result;
        }

        /// <summary>코어 기록으로 전부 다시 채운다 (콘솔을 열 때 · 처음).</summary>
        public void ResetFrom(IReadOnlyList<HLogCore.LogEntry> history, int capacity)
        {
            capacity = Math.Max(1, capacity);
            if (capacity != m_All.Capacity)
            {
                m_All = new LogRing(capacity);
                m_Visible = new LogRing(capacity);
            }
            else
            {
                m_All.Clear();
            }

            int start = Math.Max(0, history.Count - capacity);
            for (int i = start; i < history.Count; i++) m_All.Push(history[i]);
            RebuildVisible();
        }

        /// <summary>
        /// 상한을 바꾼다 (최신 것부터 남김). 바꿨으면 true — 보이는 목록이 새 객체가 될 수 있으니 바인딩을 다시 건다.
        /// </summary>
        public bool SetCapacity(int capacity)
        {
            capacity = Math.Max(1, capacity);
            if (capacity == m_All.Capacity) return false;
            m_All.Resize(capacity);
            m_Visible = new LogRing(capacity);
            RebuildVisible();
            return true;
        }

        public void Clear()
        {
            m_All.Clear();
            m_Visible.Clear();
        }

        public void SetLevel(ConsoleLevelFilter level)
        {
            m_Level = level;
            m_ShowInfo = level == ConsoleLevelFilter.All || level == ConsoleLevelFilter.Info;
            m_ShowWarning = level == ConsoleLevelFilter.All || level == ConsoleLevelFilter.Warning;
            m_ShowError = level == ConsoleLevelFilter.All || level == ConsoleLevelFilter.Error;
            // 범위 밖 값(공개 SetFilter(int))은 예전처럼 거르지 않는다
            if (level < ConsoleLevelFilter.All || level > ConsoleLevelFilter.Error) m_ShowInfo = m_ShowWarning = m_ShowError = true;
            RebuildVisible();
        }

        private static ConsoleLevelFilter LevelOf(bool info, bool warning, bool error)
        {
            if (info && !warning && !error) return ConsoleLevelFilter.Info;
            if (!info && warning && !error) return ConsoleLevelFilter.Warning;
            if (!info && !warning && error) return ConsoleLevelFilter.Error;
            return ConsoleLevelFilter.All;
        }

        /// <summary>레벨마다 켜고 끈다 (에디터 창의 Info · Warn · Error 토글). Error에는 Exception · Assert 포함</summary>
        public void SetLevelMask(bool info, bool warning, bool error)
        {
            if (info == m_ShowInfo && warning == m_ShowWarning && error == m_ShowError) return;
            m_ShowInfo = info;
            m_ShowWarning = warning;
            m_ShowError = error;
            m_Level = LevelOf(info, warning, error);
            RebuildVisible();
        }

        /// <summary>검색어를 해석한다 ("!단어"는 그 단어가 없는 로그만). 앞뒤 공백은 무시.</summary>
        public void SetSearch(string query)
        {
            query = query != null ? query.Trim() : string.Empty;
            bool exclude = query.Length > 1 && query[0] == '!';
            string term = exclude ? query.Substring(1) : query;
            if (exclude == m_ExcludeSearch && string.Equals(term, m_SearchTerm, StringComparison.Ordinal)) return;

            // 포함 검색어에 글자를 더 친 경우(앞 검색어를 포함)는 결과가 지금 보이는 목록의 부분집합이다 → 보이는 것만 다시 거른다
            bool narrowing = !exclude && !m_ExcludeSearch && m_SearchTerm.Length > 0
                             && term.IndexOf(m_SearchTerm, StringComparison.OrdinalIgnoreCase) >= 0;
            m_ExcludeSearch = exclude;
            m_SearchTerm = term;
            if (narrowing) RefilterVisible();
            else RebuildVisible();
        }

        /// <summary>검색 입력 중인 글을 지금 거르는 기준과 같은지 (같으면 다시 거를 필요 없음)</summary>
        public bool IsSameSearch(string query)
        {
            query = query != null ? query.Trim() : string.Empty;
            bool exclude = query.Length > 1 && query[0] == '!';
            string term = exclude ? query.Substring(1) : query;
            return exclude == m_ExcludeSearch && string.Equals(term, m_SearchTerm, StringComparison.Ordinal);
        }

        public bool IsTagHidden(string tagKey) => m_HiddenTags.Contains(tagKey);

        /// <summary>숨긴 태그를 통째로 바꾼다 (에디터 창: 드롭다운이 고친 집합을 넘긴다). 달라졌을 때만 다시 거른다</summary>
        public void SetHiddenTags(ICollection<string> tagKeys)
        {
            if (m_HiddenTags.SetEquals(tagKeys)) return;
            m_HiddenTags.Clear();
            m_HiddenTags.UnionWith(tagKeys);
            RebuildVisible();
        }

        /// <summary>
        /// 필터를 한 번에 정한다 (다시 거르지 않음 — 바로 뒤에 <see cref="ResetFrom"/>로 채울 때). 레벨은 토글 셋.
        /// </summary>
        public void Configure(bool info, bool warning, bool error, ICollection<string> hiddenTags, string query)
        {
            m_ShowInfo = info;
            m_ShowWarning = warning;
            m_ShowError = error;
            m_Level = LevelOf(info, warning, error);
            m_HiddenTags.Clear();
            if (hiddenTags != null) m_HiddenTags.UnionWith(hiddenTags);
            query = query != null ? query.Trim() : string.Empty;
            m_ExcludeSearch = query.Length > 1 && query[0] == '!';
            m_SearchTerm = m_ExcludeSearch ? query.Substring(1) : query;
        }

        public void SetTagHidden(string tagKey, bool hidden)
        {
            if (string.IsNullOrEmpty(tagKey)) return;
            bool changed = hidden ? m_HiddenTags.Add(tagKey) : m_HiddenTags.Remove(tagKey);
            if (changed) RebuildVisible();
        }

        /// <summary>모든 태그 보이기 (숨긴 기록을 비움 — 지금 목록에 없는 태그 포함)</summary>
        public void ShowAllTags()
        {
            if (m_HiddenTags.Count == 0) return;
            m_HiddenTags.Clear();
            RebuildVisible();
        }

        /// <summary>한 태그만 보이기: 나머지(알려진 태그)는 숨긴다</summary>
        public void ShowOnly(string tagKey, IEnumerable<string> allTagKeys)
        {
            m_HiddenTags.Clear();
            foreach (var key in allTagKeys)
            {
                if (!string.IsNullOrEmpty(key)) m_HiddenTags.Add(key);
            }
            m_HiddenTags.Remove(tagKey);
            RebuildVisible();
        }

        public void HideTags(IEnumerable<string> tagKeys)
        {
            foreach (var key in tagKeys)
            {
                if (!string.IsNullOrEmpty(key)) m_HiddenTags.Add(key);
            }
            RebuildVisible();
        }

        public static string TagKeyOf(HLogCore.LogEntry entry) =>
            string.IsNullOrEmpty(entry.Tag) ? UntaggedKey : entry.Tag;

        /// <summary>받은 로그(필터 전)를 태그 키별로 센다 (태그 드롭다운의 개수)</summary>
        public Dictionary<string, int> CountByTag()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < m_All.Count; i++)
            {
                string key = TagKeyOf(m_All[i]);
                counts.TryGetValue(key, out int n);
                counts[key] = n + 1;
            }
            return counts;
        }

        public bool Matches(HLogCore.LogEntry entry)
        {
            switch (entry.LogType)
            {
                case LogType.Log: if (!m_ShowInfo) return false; break;
                case LogType.Warning: if (!m_ShowWarning) return false; break;
                default: if (!m_ShowError) return false; break;
            }

            if (m_HiddenTags.Count > 0 && m_HiddenTags.Contains(TagKeyOf(entry))) return false;

            if (!string.IsNullOrEmpty(m_SearchTerm))
            {
                bool contains = entry.RawMessage.IndexOf(m_SearchTerm, StringComparison.OrdinalIgnoreCase) >= 0;
                if (m_ExcludeSearch ? contains : !contains) return false;
            }
            return true;
        }

        public static bool IsLevelVisible(LogType type, ConsoleLevelFilter level)
        {
            switch (level)
            {
                case ConsoleLevelFilter.All: return true;
                case ConsoleLevelFilter.Info: return type == LogType.Log;
                case ConsoleLevelFilter.Warning: return type == LogType.Warning;
                case ConsoleLevelFilter.Error: return type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
                default: return true;
            }
        }

        /// <summary>보이는 목록 안에서만 다시 거른다 (조건이 좁아지기만 한 경우)</summary>
        private void RefilterVisible()
        {
            m_Visible.RemoveWhereNot(Matches);
        }

        private void RebuildVisible()
        {
            m_Visible.Clear();
            for (int i = 0; i < m_All.Count; i++)
            {
                var entry = m_All[i];
                if (Matches(entry)) m_Visible.Push(entry);
            }
        }
    }
}
