using System;
using System.Collections.Generic;
using System.Linq;

namespace HB.CustomBuild.Editor
{
    internal sealed class ToolDefineResolveInput
    {
        public EBuildType BuildType;
        public EPlatformType Platform;
        public IReadOnlyList<string> BaseSymbols = Array.Empty<string>();
        /// <summary> 바탕이 DefineContainer 항목이면 true, PlayerSettings면 false </summary>
        public bool BaseFromContainer;
        public IReadOnlyList<ToolDefineEntry> Tools = Array.Empty<ToolDefineEntry>();
        public IReadOnlyDictionary<string, IReadOnlyList<string>> ActiveCompanions = new Dictionary<string, IReadOnlyList<string>>();
        public IReadOnlyList<ToolDefineSettings.Row> Rows = Array.Empty<ToolDefineSettings.Row>();
        public ICollection<string> LiveToolIds = Array.Empty<string>();

        public bool IsLive => BuildType == EBuildType.LIVE;

        public ToolDefineSettings.Row FindRow(string toolId)
        {
            foreach (var r in Rows)
                if (r != null && r.ToolId == toolId) return r;
            return null;
        }
    }

    internal sealed class ToolDefineResolveResult
    {
        /// <summary> 표가 관리하는 심볼 (설치된 툴의 소유 심볼 + 표 행의 마지막 소유 심볼) </summary>
        public readonly HashSet<string> Managed = new HashSet<string>(StringComparer.Ordinal);
        /// <summary> 이번 빌드에 들어갈 관리 심볼 </summary>
        public readonly HashSet<string> Expected = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<string> Final = new List<string>();
        public readonly List<string> EnabledTools = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public string[] FinalSymbols => Final.ToArray();
    }

    /// <summary> 툴 심볼 표로 최종 심볼을 계산한다 (Unity API를 부르지 않는다) </summary>
    internal static class ToolDefineResolver
    {
        internal static ToolDefineResolveResult Resolve(ToolDefineResolveInput input)
        {
            var r = new ToolDefineResolveResult();
            var forbidden = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in input.Tools)
            {
                r.Managed.UnionWith(t.OwnedSymbols);
                if (t.LivePolicy == EToolLivePolicy.Forbidden) forbidden.UnionWith(t.OwnedSymbols);
            }
            // 저장된 마지막 소유 심볼도 뺀다: 설치 안 된 툴 + 새 판에서 소유 심볼이 줄었는데 아직 갱신 전인 툴
            foreach (var row in input.Rows)
            {
                if (row?.LastOwnedSymbols == null) continue;
                foreach (string s in row.LastOwnedSymbols)
                    if (ToolDefineRegistry.IsValidSymbol(s)) r.Managed.Add(s);
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in input.BaseSymbols)
            {
                string s = raw?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                if (!r.Managed.Contains(s))
                {
                    if (seen.Add(s)) r.Final.Add(s);
                    continue;
                }
                if (!input.BaseFromContainer) continue;   // PlayerSettings 바탕: 에디터용으로 켠 것이라 경고 없이 뺀다
                if (input.IsLive && forbidden.Contains(s))
                    r.Errors.Add($"LIVE DefineContainer entry contains forbidden tool symbol '{s}'. Remove it from the DefineContainer.");
                else
                    r.Warnings.Add($"[ToolDefines] DefineContainer symbol '{s}' is managed by the tool define table and was left out of this build. Remove it from the DefineContainer.");
            }

            foreach (var t in input.Tools)
            {
                if (!IsEnabled(input, t)) continue;
                r.Expected.Add(t.Symbol);
                if (seen.Add(t.Symbol)) r.Final.Add(t.Symbol);
                var companions = input.ActiveCompanions.TryGetValue(t.ToolId, out var c) ? c : Array.Empty<string>();
                foreach (string s in companions)
                {
                    r.Expected.Add(s);
                    if (seen.Add(s)) r.Final.Add(s);
                }
                r.EnabledTools.Add(companions.Count > 0 ? $"{t.Symbol}(+{string.Join(",", companions)})" : t.Symbol);
            }
            return r;
        }

        internal static bool IsEnabled(ToolDefineResolveInput input, ToolDefineEntry t)
        {
            if (input.IsLive)
                return t.LivePolicy == EToolLivePolicy.AllowWithWarning && input.LiveToolIds.Contains(t.ToolId);
            var row = input.FindRow(t.ToolId);
            bool def = t.DefaultOnInDevQa;
            return (input.BuildType, input.Platform) switch
            {
                (EBuildType.DEV, EPlatformType.PC) => row?.DevPc ?? def,
                (EBuildType.DEV, EPlatformType.MOBILE) => row?.DevMobile ?? def,
                (EBuildType.QA, EPlatformType.PC) => row?.QaPc ?? def,
                (EBuildType.QA, EPlatformType.MOBILE) => row?.QaMobile ?? def,
                _ => false
            };
        }

        /// <summary> 표 밖 입력(Unity Build Profile · extraScriptingDefines)에서 관리 심볼인데 기대 집합 밖인 것 </summary>
        internal static List<string> FindUnexpected(IEnumerable<string> external, ICollection<string> managed, ICollection<string> expected)
        {
            var result = new List<string>();
            if (external == null) return result;
            foreach (string raw in external)
            {
                string s = raw?.Trim();
                if (string.IsNullOrEmpty(s) || !managed.Contains(s) || expected.Contains(s) || result.Contains(s)) continue;
                result.Add(s);
            }
            return result;
        }
    }
}
