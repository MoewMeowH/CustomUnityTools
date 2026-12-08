using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 툴 심볼 표: 툴마다 DEV · QA × PC · MOBILE에서 빌드 심볼을 켤지. LIVE는 칸이 없다 (프로필의 Live Tool 목록).
    /// Assets/ 안 아무 곳(Resources 폴더 밖)에 두고 Build Manager에서 등록한다 (EditorBuildSettings config object).
    /// </summary>
    public sealed class ToolDefineSettings : ScriptableObject
    {
        [Serializable]
        public sealed class Row
        {
            public string ToolId;
            public string LastDisplayName;
            public bool DevPc, DevMobile, QaPc, QaMobile;
            /// <summary> 마지막으로 본 소유 심볼. 툴 패키지를 지운 뒤에도 빌드에서 빼는 데 쓴다 </summary>
            public List<string> LastOwnedSymbols = new List<string>();
        }

        [SerializeField] private List<Row> m_Rows = new List<Row>();

        public IReadOnlyList<Row> Rows => m_Rows;

        internal Row FindRow(string toolId) => m_Rows.Find(r => r != null && r.ToolId == toolId);

        /// <summary>
        /// 설치된 툴의 행이 없으면 기본값으로 만들고, 표시 이름 · 소유 심볼을 지금 선언으로 맞춘다.
        /// 바뀌었으면 SetDirty 하고 true (부르는 쪽은 SetDirty를 따로 하지 않는다)
        /// </summary>
        internal bool SyncDeclarations(IReadOnlyList<ToolDefineEntry> tools)
        {
            bool changed = false;
            foreach (var t in tools)
            {
                var row = FindRow(t.ToolId);
                if (row == null)
                {
                    bool on = t.DefaultOnInDevQa;
                    row = new Row { ToolId = t.ToolId, DevPc = on, DevMobile = on, QaPc = on, QaMobile = on };
                    m_Rows.Add(row);
                    changed = true;
                }
                if (row.LastDisplayName != t.DisplayName)
                {
                    row.LastDisplayName = t.DisplayName;
                    changed = true;
                }
                row.LastOwnedSymbols ??= new List<string>();
                if (!row.LastOwnedSymbols.SequenceEqual(t.OwnedSymbols))
                {
                    row.LastOwnedSymbols.Clear();
                    row.LastOwnedSymbols.AddRange(t.OwnedSymbols);
                    changed = true;
                }
            }
            if (changed)
                EditorUtility.SetDirty(this);
            return changed;
        }

        /// <summary> 설치된 툴인데 행이 없거나 저장된 표시 이름 · 소유 심볼이 다르다 </summary>
        internal bool NeedsDeclarationSync(IReadOnlyList<ToolDefineEntry> tools) =>
            tools.Any(t =>
            {
                var row = FindRow(t.ToolId);
                return row == null || row.LastDisplayName != t.DisplayName
                       || row.LastOwnedSymbols == null || !row.LastOwnedSymbols.SequenceEqual(t.OwnedSymbols);
            });

        /// <summary> 빈 ToolId · 같은 ToolId 행 여럿 (브랜치 병합 등) </summary>
        internal IReadOnlyList<string> ValidateRows()
        {
            var errors = new List<string>();
            if (m_Rows.Any(r => r == null || string.IsNullOrWhiteSpace(r.ToolId)))
                errors.Add("A row has an empty ToolId.");
            foreach (var g in m_Rows.Where(r => r != null && !string.IsNullOrWhiteSpace(r.ToolId))
                         .GroupBy(r => r.ToolId, StringComparer.Ordinal).Where(g => g.Count() > 1))
                errors.Add($"ToolId '{g.Key}' has {g.Count()} rows.");
            return errors;
        }

        /// <summary> 빈 행 · 같은 ToolId의 두 번째 행부터 지운다 (첫 행 유지). 바뀌었으면 SetDirty 하고 true </summary>
        internal bool RemoveInvalidRows()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int removed = m_Rows.RemoveAll(r => r == null || string.IsNullOrWhiteSpace(r.ToolId) || !seen.Add(r.ToolId));
            if (removed > 0)
                EditorUtility.SetDirty(this);
            return removed > 0;
        }

        /// <summary> 설치 안 된 툴의 행을 지운다 (그 툴의 옛 심볼은 더 이상 빌드에서 빠지지 않는다) </summary>
        internal bool RemoveRow(string toolId)
        {
            int removed = m_Rows.RemoveAll(r => r != null && r.ToolId == toolId);
            if (removed > 0)
                EditorUtility.SetDirty(this);
            return removed > 0;
        }
    }
}
