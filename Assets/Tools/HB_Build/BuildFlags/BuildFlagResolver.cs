using System;
using System.Collections.Generic;
using System.Linq;

namespace HB.CustomBuild.Editor
{
    internal sealed class BuildFlagResolveResult
    {
        /// <summary> 정의된 플래그 이름(정의 표기) → 값. 대소문자 무시로 찾는다 </summary>
        public readonly Dictionary<string, bool> Values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Logs = new List<string>();
    }

    /// <summary> 빌드 플래그 계산 (에셋 · PlayerSettings를 읽지 않는 순수 함수, 시험이 직접 부른다) </summary>
    internal static class BuildFlagResolver
    {
        /// <summary>
        /// -buildFlags 값 "A=true,B=false"를 읽는다. 빈 항목은 건너뛰고, '=' 없음 · 이름 형식 · true/false 아님 · 같은 이름 두 번은 오류
        /// </summary>
        internal static bool TryParseCli(string raw, out Dictionary<string, bool> values, out string error)
        {
            values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            error = null;
            foreach (string item in (raw ?? string.Empty).Split(','))
            {
                string token = item.Trim();
                if (token.Length == 0) continue;
                int eq = token.IndexOf('=');
                string name = eq > 0 ? token.Substring(0, eq).Trim() : null;
                string value = eq > 0 ? token.Substring(eq + 1).Trim() : null;
                if (name == null)
                    error = $"'{token}' is not Name=true|false";
                else if (!HBBuildFlagSettings.IsValidName(name))
                    error = $"'{name}' is not a valid flag name";
                else if (!bool.TryParse(value, out bool b))
                    error = $"'{token}': value must be true or false";
                else if (values.ContainsKey(name))
                    error = $"flag '{name}' is given more than once";
                else
                    values[name] = b;
                if (error != null)
                {
                    values.Clear();
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 정의(모두 false로 시작) ← 프로필 값 ← CLI 덮어쓰기.
        /// 프로필의 모르는 이름은 strictProfile(LIVE · 배치)이면 오류, 아니면 경고. 같은 이름 두 번은 늘 오류. CLI의 모르는 이름은 늘 오류.
        /// LIVE에서 CLI가 프로필 값과 다르게 바꾸면 경고.
        /// </summary>
        internal static BuildFlagResolveResult Resolve(IReadOnlyList<HBBuildFlagSettings.Flag> definitions,
            IReadOnlyList<HBBuildProfile.BuildFlagValue> profileValues, IReadOnlyDictionary<string, bool> overrides,
            bool strictProfile, bool live)
        {
            var r = new BuildFlagResolveResult();
            foreach (var d in definitions)
                r.Values[d.Name.Trim()] = false;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();
            foreach (var pv in profileValues ?? Array.Empty<HBBuildProfile.BuildFlagValue>())
            {
                string name = pv.Name?.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (!seen.Add(name))
                {
                    r.Errors.Add($"The build profile has flag '{name}' more than once. Remove the duplicate in Build Manager.");
                    continue;
                }
                if (!TryGetCanonical(r.Values, name, out string canonical))
                {
                    unknown.Add(name);
                    continue;
                }
                r.Values[canonical] = pv.Value;
            }
            if (unknown.Count > 0)
            {
                string msg = $"The build profile has value(s) for undefined flag(s): {string.Join(", ", unknown)}. Remove them in Build Manager (the flag may have been renamed or removed).";
                if (strictProfile) r.Errors.Add(msg + " LIVE / batch builds fail on this.");
                else r.Warnings.Add("[BuildFlags] " + msg + " LIVE / batch builds fail on this.");
            }

            if (overrides != null)
            {
                foreach (var kv in overrides.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!TryGetCanonical(r.Values, kv.Key, out string canonical))
                    {
                        r.Errors.Add($"-{BuildHelper.BUILD_FLAGS}: flag '{kv.Key}' is not defined in the build flag settings.");
                        continue;
                    }
                    bool before = r.Values[canonical];
                    r.Logs.Add($"[CLI Override] Flag {canonical}: {Str(before)} -> {Str(kv.Value)}");
                    if (live && before != kv.Value)
                        r.Warnings.Add($"[BuildFlags] LIVE build flag '{canonical}' was overridden from the command line: {Str(before)} -> {Str(kv.Value)} (profile value differs).");
                    r.Values[canonical] = kv.Value;
                }
            }
            return r;
        }

        /// <summary> 모든 플래그 심볼을 빼고 켠 플래그의 심볼을 넣는다 (나머지 심볼 순서는 그대로, 중복 없음) </summary>
        internal static string[] ApplySymbols(IEnumerable<string> current, IReadOnlyList<HBBuildFlagSettings.Flag> definitions,
            IReadOnlyDictionary<string, bool> values)
        {
            var managed = ManagedSymbols(definitions);
            var result = new List<string>();
            foreach (string raw in current ?? Array.Empty<string>())
            {
                string s = raw?.Trim();
                if (string.IsNullOrEmpty(s) || managed.Contains(s) || result.Contains(s)) continue;
                result.Add(s);
            }
            result.AddRange(ExpectedSymbols(definitions, values).Where(s => !result.Contains(s)));
            return result.ToArray();
        }

        internal static HashSet<string> ManagedSymbols(IReadOnlyList<HBBuildFlagSettings.Flag> definitions) =>
            new HashSet<string>(definitions.Select(d => d.Symbol?.Trim()).Where(s => !string.IsNullOrEmpty(s)), StringComparer.Ordinal);

        internal static List<string> ExpectedSymbols(IReadOnlyList<HBBuildFlagSettings.Flag> definitions, IReadOnlyDictionary<string, bool> values) =>
            definitions.Where(d => !string.IsNullOrWhiteSpace(d.Symbol) && values.TryGetValue(d.Name.Trim(), out bool on) && on)
                .Select(d => d.Symbol.Trim()).Distinct().ToList();

        private static bool TryGetCanonical(Dictionary<string, bool> values, string name, out string canonical)
        {
            canonical = values.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            return canonical != null;
        }

        private static string Str(bool b) => b ? "true" : "false";
    }
}
