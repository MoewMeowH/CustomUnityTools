using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.CustomBuild.Editor
{
    /// <summary> 검증을 통과한 툴 선언의 사본 (공급자 객체는 밖에 내지 않는다) </summary>
    public sealed class ToolDefineEntry
    {
        public string ToolId { get; }
        public string DisplayName { get; }
        public string Symbol { get; }
        /// <summary> 선언의 짝 심볼 전체 </summary>
        public IReadOnlyList<string> CompanionSymbols { get; }
        /// <summary> 핵심 심볼 + 짝 심볼 전체. 빌드는 이 심볼을 모두 빼고 표대로 다시 넣는다 </summary>
        public IReadOnlyList<string> OwnedSymbols { get; }
        public EToolLivePolicy LivePolicy { get; }
        public bool DefaultOnInDevQa { get; }
        internal IToolDefineProvider Provider { get; }

        internal ToolDefineEntry(string toolId, string displayName, string symbol, IReadOnlyList<string> companions,
            EToolLivePolicy livePolicy, bool defaultOnInDevQa, IToolDefineProvider provider)
        {
            ToolId = toolId;
            DisplayName = displayName;
            Symbol = symbol;
            CompanionSymbols = companions;
            OwnedSymbols = new[] { symbol }.Concat(companions).ToArray();
            LivePolicy = livePolicy;
            DefaultOnInDevQa = defaultOnInDevQa;
            Provider = provider;
        }
    }

    /// <summary> 빌드 한 번에 쓰는 고정 값 (빌드 시작 때 만든다) </summary>
    internal sealed class ToolDefineSnapshot
    {
        public IReadOnlyList<ToolDefineEntry> Tools;
        /// <summary> ToolId → 이번 대상에서 켤 때 같이 넣을 짝 심볼 </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> ActiveCompanions;
        public IReadOnlyList<string> Errors;
        /// <summary> Forbidden 선언의 소유 심볼. 오류로 Tools에서 빠진 선언도 값을 읽었으면 들어간다 (LIVE 금지 검사가 충돌로 꺼지지 않게) </summary>
        public IReadOnlyCollection<string> ForbiddenSymbols;
    }

    /// <summary> 시험 어셈블리의 가짜 공급자를 실제 수집(Reload)에서 뺀다 </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    internal sealed class ToolDefineTestProviderAttribute : Attribute { }

    /// <summary>
    /// 설치된 툴의 심볼 선언(IToolDefineProvider)을 모은다. 창은 도메인 캐시를 쓰고, 빌드는 시작 때 Reload 뒤 CreateSnapshot.
    /// </summary>
    #if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
    #endif
    public static class ToolDefineRegistry
    {
        // \z: $는 끝 줄바꿈 앞에서도 맞는다
        private static readonly Regex s_Symbol = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*\z");
        private static readonly Regex s_ToolId = new Regex(@"^[A-Za-z0-9._-]+\z");

        private static DeclarationSet s_Cache;

        [InitializeOnLoadMethod]
        private static void ResetStaticsOnDomainReload() => s_Cache = null;

        /// <summary> 검증을 통과한 선언 (ToolId 순) </summary>
        public static IReadOnlyList<ToolDefineEntry> Tools => Current.Tools;

        /// <summary> 생성 실패 · 잘못된 값 · 중복 ID · 소유 심볼 충돌 </summary>
        public static IReadOnlyList<string> Errors => Current.Errors;

        /// <summary> 공급자를 다시 만든다 (창 [새로고침] · 빌드 시작) </summary>
        public static void Reload() => s_Cache = CollectDeclarations(FindProviderTypes());

        private static DeclarationSet Current => s_Cache ??= CollectDeclarations(FindProviderTypes());

        /// <summary> 지금 캐시된 선언으로 이번 대상의 짝 심볼까지 검증해 고정한다 </summary>
        internal static ToolDefineSnapshot CreateSnapshot(BuildTarget target) => Snapshot(Current, target);

        /// <summary> 수집 코어 (시험은 가짜 공급자 타입을 직접 넘긴다) </summary>
        internal static ToolDefineSnapshot Collect(IEnumerable<Type> types, BuildTarget target) =>
            Snapshot(CollectDeclarations(types), target);

        internal static bool IsValidSymbol(string s) => !string.IsNullOrEmpty(s) && s_Symbol.IsMatch(s);

        internal static bool IsValidToolId(string id) => !string.IsNullOrEmpty(id) && s_ToolId.IsMatch(id);

        private static IEnumerable<Type> FindProviderTypes() =>
            TypeCache.GetTypesDerivedFrom<IToolDefineProvider>()
                .Where(t => !t.IsAbstract && !t.IsInterface && !t.ContainsGenericParameters
                            && !t.IsDefined(typeof(ToolDefineTestProviderAttribute), false))
                .OrderBy(t => t.FullName, StringComparer.Ordinal);

        private sealed class DeclarationSet
        {
            public IReadOnlyList<ToolDefineEntry> Tools;
            public IReadOnlyList<string> Errors;
            public IReadOnlyCollection<string> ForbiddenSymbols;
        }

        private static DeclarationSet CollectDeclarations(IEnumerable<Type> types)
        {
            var errors = new List<string>();
            var forbidden = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<ToolDefineEntry>();

            foreach (var type in types)
            {
                IToolDefineProvider provider;
                ToolDefineDeclaration d;
                try
                {
                    provider = (IToolDefineProvider)Activator.CreateInstance(type, nonPublic: true);
                    d = provider.Declaration;
                }
                catch (Exception ex)
                {
                    errors.Add($"{type.FullName}: failed to read the declaration ({(ex.InnerException ?? ex).Message})");
                    continue;
                }
                if (d == null)
                {
                    errors.Add($"{type.FullName}: Declaration is null.");
                    continue;
                }

                var companions = (d.AllCompanionSymbols ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
                // 선언이 잘못돼도 Forbidden 심볼은 LIVE 금지 검사에 남긴다
                if (d.LivePolicy == EToolLivePolicy.Forbidden)
                    forbidden.UnionWith(new[] { d.Symbol }.Concat(companions).Where(IsValidSymbol));

                string where = $"{type.FullName} ('{d.ToolId}')";
                int before = errors.Count;
                if (!IsValidToolId(d.ToolId))
                    errors.Add($"{where}: ToolId must be non-empty and use only letters, digits, '.', '_', '-'.");
                if (!IsValidSymbol(d.Symbol))
                    errors.Add($"{where}: Symbol '{d.Symbol}' is not a valid define symbol.");
                foreach (string c in companions)
                {
                    if (!IsValidSymbol(c))
                        errors.Add($"{where}: companion symbol '{c}' is not a valid define symbol.");
                    else if (c == d.Symbol)
                        errors.Add($"{where}: companion symbol '{c}' is the same as Symbol.");
                }
                if (!Enum.IsDefined(typeof(EToolLivePolicy), d.LivePolicy))
                    errors.Add($"{where}: LivePolicy {(int)d.LivePolicy} is not defined.");
                if (errors.Count > before)
                    continue;

                string displayName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.ToolId : d.DisplayName;
                candidates.Add(new ToolDefineEntry(d.ToolId, displayName, d.Symbol, companions.ToArray(), d.LivePolicy, d.DefaultOnInDevQa, provider));
            }

            // 같은 ToolId · 같은 심볼을 가진 선언은 어느 쪽이 맞는지 모르므로 관련된 것을 모두 뺀다
            var excluded = new HashSet<ToolDefineEntry>();
            foreach (var group in candidates.GroupBy(e => e.ToolId, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                errors.Add($"Duplicate ToolId '{group.Key}': {string.Join(", ", group.Select(e => e.Provider.GetType().FullName))}");
                excluded.UnionWith(group);
            }
            foreach (var group in candidates.SelectMany(e => e.OwnedSymbols.Select(s => (Symbol: s, Entry: e)))
                         .GroupBy(x => x.Symbol, StringComparer.Ordinal)
                         .Where(g => g.Select(x => x.Entry).Distinct().Count() > 1))
            {
                errors.Add($"Symbol '{group.Key}' is declared by more than one tool: {string.Join(", ", group.Select(x => x.Entry.ToolId).Distinct())}");
                excluded.UnionWith(group.Select(x => x.Entry));
            }

            return new DeclarationSet
            {
                Tools = candidates.Where(e => !excluded.Contains(e)).OrderBy(e => e.ToolId, StringComparer.Ordinal).ToArray(),
                Errors = errors,
                ForbiddenSymbols = forbidden,
            };
        }

        private static ToolDefineSnapshot Snapshot(DeclarationSet set, BuildTarget target)
        {
            var errors = new List<string>(set.Errors);
            var tools = new List<ToolDefineEntry>();
            var companions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

            foreach (var t in set.Tools)
            {
                IReadOnlyList<string> active;
                try
                {
                    active = t.Provider.GetCompanionSymbols(target);
                }
                catch (Exception ex)
                {
                    errors.Add($"{t.ToolId}: GetCompanionSymbols({target}) threw ({ex.Message})");
                    continue;
                }

                var list = (active ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
                var outside = list.Where(s => !t.CompanionSymbols.Contains(s)).ToList();
                if (outside.Count > 0)
                {
                    errors.Add($"{t.ToolId}: GetCompanionSymbols({target}) returned symbol(s) not in AllCompanionSymbols: {string.Join(", ", outside)}");
                    continue;
                }
                tools.Add(t);
                companions[t.ToolId] = list;
            }

            return new ToolDefineSnapshot
            {
                Tools = tools,
                ActiveCompanions = companions,
                Errors = errors,
                ForbiddenSymbols = set.ForbiddenSymbols,
            };
        }
    }
}
