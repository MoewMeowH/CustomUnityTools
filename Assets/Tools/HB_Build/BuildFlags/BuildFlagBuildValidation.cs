using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary> 빌드 한 번의 빌드 플래그 상태. 빌드 시작 검사가 만들고 심볼 스텝이 적용 결과를 남긴다 </summary>
    internal sealed class BuildFlagBuildState
    {
        /// <summary> 시작 때 복사한 정의 (빌드 중 에셋을 고쳐도 이 값으로 계산) </summary>
        public readonly IReadOnlyList<HBBuildFlagSettings.Flag> Definitions;
        public readonly IReadOnlyDictionary<string, bool> Values;
        /// <summary> 이 빌드에서 심볼 스텝이 플래그 심볼을 적용하는지 (심볼 있는 정의가 있고 심볼 스텝이 켜짐) </summary>
        public readonly bool ApplySymbols;
        public readonly HashSet<string> Managed;
        public readonly HashSet<string> Expected;
        public bool Applied { get; set; }

        public BuildFlagBuildState(IReadOnlyList<HBBuildFlagSettings.Flag> definitions, Dictionary<string, bool> values, bool applySymbols)
        {
            Definitions = definitions;
            // 사본을 읽기 전용으로 감싼다 (스텝이 형변환해 값을 바꾸면 심볼과 어긋남)
            Values = new System.Collections.ObjectModel.ReadOnlyDictionary<string, bool>(new Dictionary<string, bool>(values, StringComparer.OrdinalIgnoreCase));
            ApplySymbols = applySymbols;
            Managed = BuildFlagResolver.ManagedSymbols(definitions);
            Expected = new HashSet<string>(BuildFlagResolver.ExpectedSymbols(definitions, values), StringComparer.Ordinal);
        }
    }

    /// <summary> 빌드 플래그 빌드 검사: 시작 검사(사전 스텝 전) · 심볼 적용(심볼 스텝) · 직전 검사(BuildPlayer 전) </summary>
    internal static class BuildFlagBuildValidation
    {
        internal static void ValidateStart(BuildContext context)
        {
            var state = BuildFlagSettingsStore.Load(out var settings);
            if (state == EBuildFlagSettingsState.Missing)
                throw BuildHelper.ThrowError($"Build flag settings are registered ({BuildFlagSettingsStore.ConfigKey}) but the asset is missing. Re-assign or unregister them in Build Manager > Build Flags.");
            if (state == EBuildFlagSettingsState.InvalidLocation)
                throw BuildHelper.ThrowError($"Build flag settings '{AssetDatabase.GetAssetPath(settings)}' must be under Assets/ and outside Resources folders.");

            var definitions = state == EBuildFlagSettingsState.Valid ? CopyDefinitions(settings) : new List<HBBuildFlagSettings.Flag>();
            ValidateStart(context, definitions, ToolSymbols(context), Application.isBatchMode);
        }

        /// <summary> 시험은 정의 · 툴 심볼 · 배치 여부를 넘긴다 </summary>
        internal static void ValidateStart(BuildContext context, IReadOnlyList<HBBuildFlagSettings.Flag> definitions,
            IReadOnlyCollection<string> toolSymbols, bool batchMode)
        {
            if (definitions.Count == 0 && context.FlagOverrides != null && context.FlagOverrides.Count > 0)
                throw BuildHelper.ThrowError($"-{BuildHelper.BUILD_FLAGS} was given, but no build flags are defined. Register build flag settings in Build Manager > Build Flags.");

            var defErrors = HBBuildFlagSettings.ValidateDefinitions(definitions, toolSymbols);
            if (defErrors.Count > 0)
                throw BuildHelper.ThrowError("Build flag definitions are invalid (fix them in the build flag settings Inspector):\n  " + string.Join("\n  ", defErrors));

            bool live = context.BuildType == EBuildType.LIVE;
            var result = BuildFlagResolver.Resolve(definitions, context.ProfileFlagValues, context.FlagOverrides, live || batchMode, live);
            if (result.Errors.Count > 0)
                throw BuildHelper.ThrowError("[BuildFlags]\n  " + string.Join("\n  ", result.Errors));
            foreach (string log in result.Logs)
                BuildHelper.Log(log);
            foreach (string warning in result.Warnings)
                context.AddWarning(warning);

            bool stepDisabled = context.DisabledStepIds.Contains(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            var flagState = new BuildFlagBuildState(definitions, result.Values, !stepDisabled && definitions.Any(d => !string.IsNullOrWhiteSpace(d.Symbol)));
            // 켰는데 심볼이 조용히 안 들어가는 빌드를 막는다 (LIVE는 스텝 끄기를 ValidateLiveDefines가 이미 막음)
            if (stepDisabled && flagState.Expected.Count > 0)
                throw BuildHelper.ThrowError($"Build flag symbol(s) {string.Join(", ", flagState.Expected.OrderBy(s => s, StringComparer.Ordinal))} are on, but '{PreBuildStep_ConfigDefines.FIXED_STEP_ID}' is disabled in this profile, so they would not be applied. Re-enable the step or turn the flags off.");

            // 반대쪽: 스텝을 꺼서 지금 심볼이 그대로 들어가는데 꺼진 플래그의 심볼이 남아 있으면 값과 코드가 어긋난다 (툴 표처럼 경고)
            if (stepDisabled)
            {
                PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(context.TargetGroup), out string[] current);
                var stale = current.Select(s => s.Trim()).Where(s => flagState.Managed.Contains(s) && !flagState.Expected.Contains(s)).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (stale.Count > 0)
                    context.AddWarning($"[BuildFlags] '{PreBuildStep_ConfigDefines.FIXED_STEP_ID}' is disabled, so Player Settings symbols are used as-is, and they include symbol(s) of build flags that are off: {string.Join(", ", stale)}. The code is compiled with them while context.GetFlag returns false.");
            }

            context.BuildFlags = flagState;
            if (definitions.Count > 0)
                BuildHelper.Log("[BuildFlags] " + string.Join(", ", definitions.Select(d => $"{d.Name}={(result.Values[d.Name] ? "true" : "false")}")));
        }

        /// <summary> 심볼 스텝 끝에서 부른다: 지금 PlayerSettings 심볼에 플래그 심볼을 맞춘다 </summary>
        internal static void ApplySymbols(BuildContext context, string[] containerDefines)
        {
            var flags = context.BuildFlags;
            if (flags == null || !flags.ApplySymbols) return;

            var inContainer = (containerDefines ?? Array.Empty<string>()).Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s) && flags.Managed.Contains(s)).Distinct().ToList();
            if (inContainer.Count > 0)
                context.AddWarning($"[BuildFlags] DefineContainer entry {context.BuildType}/{context.Target} has build flag symbol(s): {string.Join(", ", inContainer)}. The build flags decide them; remove them from the DefineContainer.");

            var named = NamedBuildTarget.FromBuildTargetGroup(context.TargetGroup);
            PlayerSettings.GetScriptingDefineSymbols(named, out string[] current);
            string[] final = BuildFlagResolver.ApplySymbols(current, flags.Definitions, flags.Values);
            if (!final.SequenceEqual(current))
                PlayerSettings.SetScriptingDefineSymbols(named, final);
            flags.Applied = true;
            BuildHelper.Log("[Defines] Build flag symbols: " + (flags.Expected.Count > 0 ? string.Join(", ", flags.Expected.OrderBy(s => s, StringComparer.Ordinal)) : "(none on)"));
        }

        internal static void ValidateBeforeBuildPlayer(BuildContext context)
        {
            var flags = context.BuildFlags;
            if (flags == null || !flags.ApplySymbols) return;

            if (!flags.Applied)
                throw BuildHelper.ThrowError($"Build flags have symbols, but the define step did not apply them (a step that overrides '{PreBuildStep_ConfigDefines.FIXED_STEP_ID}' OnPreBuild must call the base).");

            var errors = new List<string>();
            var named = NamedBuildTarget.FromBuildTargetGroup(context.TargetGroup);
            PlayerSettings.GetScriptingDefineSymbols(named, out string[] current);
            var currentManaged = new HashSet<string>(current.Select(s => s.Trim()).Where(flags.Managed.Contains), StringComparer.Ordinal);
            var added = currentManaged.Where(s => !flags.Expected.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var removed = flags.Expected.Where(s => !currentManaged.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (added.Count > 0)
                errors.Add($"Player Settings ({named.TargetName}) has symbol(s) of build flags that are off: {string.Join(", ", added)} (a later pre-build step added them)");
            if (removed.Count > 0)
                errors.Add($"Player Settings ({named.TargetName}) is missing symbol(s) of build flags that are on: {string.Join(", ", removed)} (a later pre-build step removed them)");

            var profile = BuildProfile.GetActiveBuildProfile();
            var fromProfile = ToolDefineResolver.FindUnexpected(profile != null ? profile.scriptingDefines : null, flags.Managed, flags.Expected);
            if (fromProfile.Count > 0)
                errors.Add($"Active Unity Build Profile '{profile.name}' Scripting Defines turn on symbol(s) of build flags that are off: {string.Join(", ", fromProfile)}");

            var fromOptions = ToolDefineResolver.FindUnexpected(context.PlayerOptions.extraScriptingDefines, flags.Managed, flags.Expected);
            if (fromOptions.Count > 0)
                errors.Add($"BuildPlayerOptions.extraScriptingDefines turn on symbol(s) of build flags that are off: {string.Join(", ", fromOptions)}");

            if (errors.Count > 0)
                throw BuildHelper.ThrowError("Build flag symbols do not match the build flags:\n  " + string.Join("\n  ", errors));
        }

        /// <summary> 창 미리보기 · 빌드 전 context.Flags: 등록된 정의(모두 false) ← 프로필 값. 모르는 이름은 건너뛴다 </summary>
        internal static Dictionary<string, bool> PreviewValues(IReadOnlyList<HBBuildProfile.BuildFlagValue> profileValues)
        {
            var definitions = BuildFlagSettingsStore.Load(out var settings) == EBuildFlagSettingsState.Valid
                ? CopyDefinitions(settings).Where(d => HBBuildFlagSettings.IsValidName(d.Name)).ToList()
                : new List<HBBuildFlagSettings.Flag>();
            var values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in definitions)
                values[d.Name] = false;
            foreach (var pv in profileValues)
            {
                string name = pv.Name?.Trim();
                if (!string.IsNullOrEmpty(name) && values.ContainsKey(name))
                    values[name] = pv.Value;
            }
            return values;
        }

        private static List<HBBuildFlagSettings.Flag> CopyDefinitions(HBBuildFlagSettings settings) =>
            settings.Flags.Where(f => f != null).Select(f => new HBBuildFlagSettings.Flag
            {
                Name = f.Name?.Trim(),
                Symbol = f.Symbol?.Trim(),
                Description = f.Description,
            }).ToList();

        /// <summary> 툴 시작 검사가 만든 스냅샷 · 등록된 툴 심볼 표로 계산한 툴 심볼 </summary>
        private static IReadOnlyCollection<string> ToolSymbols(BuildContext context)
        {
            var tool = context.ToolDefines;
            if (tool == null) return Array.Empty<string>();
            return ToolSymbols(tool.Snapshot, tool.State == EToolDefineSettingsState.Valid ? tool.Settings : null);
        }

        /// <summary>
        /// 플래그가 쓰면 안 되는 툴 심볼: 선언의 소유 심볼 · Forbidden 심볼 · 툴 심볼 표 행의 마지막 소유 심볼(설치 안 된 툴 등 — 표가 빌드에서 빼는 심볼).
        /// 빌드 검사와 창이 같이 쓴다
        /// </summary>
        internal static HashSet<string> ToolSymbols(ToolDefineSnapshot snapshot, ToolDefineSettings toolTable)
        {
            var symbols = new HashSet<string>(StringComparer.Ordinal);
            if (snapshot != null)
            {
                symbols.UnionWith(snapshot.Tools.SelectMany(t => t.OwnedSymbols));
                if (snapshot.ForbiddenSymbols != null) symbols.UnionWith(snapshot.ForbiddenSymbols);
            }
            if (toolTable != null)
            {
                foreach (var row in toolTable.Rows)
                {
                    if (row?.LastOwnedSymbols == null) continue;
                    symbols.UnionWith(row.LastOwnedSymbols.Where(ToolDefineRegistry.IsValidSymbol));
                }
            }
            return symbols;
        }
    }
}
