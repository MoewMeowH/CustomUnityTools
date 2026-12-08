using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;

namespace HB.CustomBuild.Editor
{
    /// <summary> 빌드 한 번의 툴 심볼 표 상태. 빌드 시작 검사가 만들고 심볼 스텝이 적용 결과를 남긴다 </summary>
    internal sealed class ToolDefineBuildState
    {
        public readonly EToolDefineSettingsState State;
        public readonly ToolDefineSettings Settings;
        public readonly ToolDefineSnapshot Snapshot;
        /// <summary> 이 빌드에서 표를 적용하는지 (표 등록됨 + 심볼 스텝 켜짐) </summary>
        public readonly bool Apply;
        /// <summary> 시작 검사 때 고정한 빌드 타입 · LIVE 예외 (사전 스텝이 context 값을 바꿔도 이 값으로 계산하고, 직전 검사가 실패시킨다) </summary>
        public readonly EBuildType BuildType;
        public readonly IReadOnlyCollection<string> LiveToolIds;

        public bool Applied { get; private set; }
        public IReadOnlyCollection<string> Managed { get; private set; } = Array.Empty<string>();
        public IReadOnlyCollection<string> Expected { get; private set; } = Array.Empty<string>();

        public ToolDefineBuildState(EToolDefineSettingsState state, ToolDefineSettings settings, ToolDefineSnapshot snapshot, bool apply,
            EBuildType buildType, HashSet<string> liveToolIds)
        {
            State = state;
            Settings = settings;
            Snapshot = snapshot;
            Apply = apply;
            BuildType = buildType;
            LiveToolIds = liveToolIds;
        }

        public ToolDefineResolveInput CreateInput(BuildContext context, IReadOnlyList<string> baseSymbols, bool baseFromContainer) => new ToolDefineResolveInput
        {
            BuildType = BuildType,
            Platform = BuildHelper.GetPlatformType(context.Target),
            BaseSymbols = baseSymbols ?? Array.Empty<string>(),
            BaseFromContainer = baseFromContainer,
            Tools = Snapshot.Tools,
            ActiveCompanions = Snapshot.ActiveCompanions,
            Rows = Settings != null ? Settings.Rows : Array.Empty<ToolDefineSettings.Row>(),
            LiveToolIds = LiveToolIds.ToList(),
        };

        public void RecordApplied(ToolDefineResolveResult result)
        {
            Managed = new HashSet<string>(result.Managed, StringComparer.Ordinal);
            Expected = new HashSet<string>(result.Expected, StringComparer.Ordinal);
            Applied = true;
        }
    }

    /// <summary> 툴 심볼 표 빌드 검사: 시작 검사(사전 스텝 전) · 직전 검사(BuildPlayer 전) </summary>
    internal static class ToolDefineBuildValidation
    {
        private const string HOW_TO_ENABLE = "Turn tool symbols on in Build Manager > Tool Symbols (LIVE: the profile's Live Tool list).";

        internal static void ValidateStart(BuildContext context)
        {
            ToolDefineRegistry.Reload();
            ValidateStart(context, ToolDefineRegistry.CreateSnapshot(context.Target));
        }

        /// <summary> 시험은 가짜 공급자로 만든 스냅샷을 넘긴다 </summary>
        internal static void ValidateStart(BuildContext context, ToolDefineSnapshot snapshot)
        {
            var state = ToolDefineSettingsStore.Load(out var settings);
            bool live = context.BuildType == EBuildType.LIVE;
            // LIVE는 기존 검사(ValidateLiveDefines)가 스텝 끄기를 이미 막는다
            bool stepDisabled = context.DisabledStepIds.Contains(PreBuildStep_ConfigDefines.FIXED_STEP_ID);

            if (state == EToolDefineSettingsState.Missing)
                throw BuildHelper.ThrowError($"Tool define table is registered ({ToolDefineSettingsStore.ConfigKey}) but the asset is missing. Re-assign or unregister it in Build Manager > Tool Symbols.");
            if (state == EToolDefineSettingsState.InvalidLocation)
                throw BuildHelper.ThrowError($"Tool define table '{AssetDatabase.GetAssetPath(settings)}' must be under Assets/ and outside Resources folders.");
            if (state == EToolDefineSettingsState.Unregistered && context.IsLiveToolBuild)
                throw BuildHelper.ThrowError($"LIVE tool exceptions ({string.Join(", ", context.LiveToolIds)}) need a registered tool define table. Register it in Build Manager > Tool Symbols or clear the profile's Live Tool list.");

            // LIVE DefineContainer 항목의 Forbidden 심볼은 표 등록과 무관하게 막는다
            if (live)
                ThrowIfForbiddenInLiveEntry(context, snapshot);

            if (state == EToolDefineSettingsState.Valid && !stepDisabled)
            {
                var rowErrors = settings.ValidateRows();
                if (rowErrors.Count > 0)
                    throw BuildHelper.ThrowError($"Tool define table '{AssetDatabase.GetAssetPath(settings)}' rows are invalid (fix them in Build Manager > Tool Symbols):\n  " + string.Join("\n  ", rowErrors));
            }

            bool apply = state == EToolDefineSettingsState.Valid && !stepDisabled;
            if (state == EToolDefineSettingsState.Valid && stepDisabled)
                context.AddWarning($"[ToolDefines] '{PreBuildStep_ConfigDefines.FIXED_STEP_ID}' is disabled in this profile, so the tool define table is not applied (symbols come from PlayerSettings as-is).");

            // 표가 적용되지 않는 빌드(미등록, DEV · QA에서 스텝 끔)는 선언 오류만으로 막지 않는다 (기존 빌드를 새 기능 때문에 깨지 않게)
            if (apply || context.IsLiveToolBuild)
            {
                if (snapshot.Errors.Count > 0)
                    throw BuildHelper.ThrowError("Tool define declarations are invalid:\n  " + string.Join("\n  ", snapshot.Errors));
                if (live)
                    ThrowIfInvalidLiveToolIds(context, snapshot);
            }

            context.ToolDefines = new ToolDefineBuildState(state, settings, snapshot, apply,
                context.BuildType, new HashSet<string>(context.LiveToolIds, StringComparer.Ordinal));
        }

        private static void ThrowIfForbiddenInLiveEntry(BuildContext context, ToolDefineSnapshot snapshot)
        {
            var container = ProjectDefine.FromContext(context);
            var defines = container != null ? container.GetDefineArray(EBuildType.LIVE, context.Target) : null;
            if (defines == null) return;
            var found = defines.Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s) && snapshot.ForbiddenSymbols.Contains(s)).Distinct().ToList();
            if (found.Count > 0)
                throw BuildHelper.ThrowError($"LIVE DefineContainer entry ('{container.name}') contains tool symbol(s) that must never ship: {string.Join(", ", found)}. Remove them from the DefineContainer.");
        }

        private static void ThrowIfInvalidLiveToolIds(BuildContext context, ToolDefineSnapshot snapshot)
        {
            var errors = new List<string>();
            foreach (string id in context.LiveToolIds.OrderBy(x => x, StringComparer.Ordinal))
            {
                var tool = snapshot.Tools.FirstOrDefault(t => t.ToolId == id);
                if (tool == null)
                    errors.Add($"'{id}' is not an installed tool");
                else if (tool.LivePolicy != EToolLivePolicy.AllowWithWarning)
                    errors.Add($"'{id}' ({tool.DisplayName}) must never ship in LIVE");
            }
            if (errors.Count > 0)
                throw BuildHelper.ThrowError($"The profile's Live Tool list is invalid: {string.Join("; ", errors)}. Fix it in Build Manager.");
        }

        internal static void ValidateBeforeBuildPlayer(BuildContext context)
        {
            var tool = context.ToolDefines;
            if (tool == null) return;

            if (context.BuildType != tool.BuildType || !context.LiveToolIds.SetEquals(tool.LiveToolIds))
                throw BuildHelper.ThrowError($"A pre-build step changed the build type or the Live Tool list after the build started " +
                                             $"(was {tool.BuildType} [{string.Join(", ", tool.LiveToolIds)}], now {context.BuildType} [{string.Join(", ", context.LiveToolIds)}]). " +
                                             "The output name and warnings would not match the build. " + HOW_TO_ENABLE);

            if (!tool.Apply) return;

            if (!tool.Applied)
                throw BuildHelper.ThrowError($"The tool define table is registered, but the define step did not apply it (a step that overrides '{PreBuildStep_ConfigDefines.FIXED_STEP_ID}' OnPreBuild must call the base). " + HOW_TO_ENABLE);

            var errors = new List<string>();
            var named = NamedBuildTarget.FromBuildTargetGroup(context.TargetGroup);
            PlayerSettings.GetScriptingDefineSymbols(named, out string[] current);
            var currentManaged = new HashSet<string>(current.Select(s => s.Trim()).Where(s => tool.Managed.Contains(s)), StringComparer.Ordinal);
            var added = currentManaged.Where(s => !tool.Expected.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var removed = tool.Expected.Where(s => !currentManaged.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (added.Count > 0)
                errors.Add($"Player Settings ({named.TargetName}) has tool symbol(s) the table turned off for this build: {string.Join(", ", added)} (a later pre-build step added them)");
            if (removed.Count > 0)
                errors.Add($"Player Settings ({named.TargetName}) is missing tool symbol(s) the table turned on: {string.Join(", ", removed)} (a later pre-build step removed them)");

            var profile = BuildProfile.GetActiveBuildProfile();
            var fromProfile = ToolDefineResolver.FindUnexpected(profile != null ? profile.scriptingDefines : null, tool.Managed.ToList(), tool.Expected.ToList());
            if (fromProfile.Count > 0)
                errors.Add($"Active Unity Build Profile '{profile.name}' Scripting Defines turn on tool symbol(s) the table turned off: {string.Join(", ", fromProfile)}");

            var fromOptions = ToolDefineResolver.FindUnexpected(context.PlayerOptions.extraScriptingDefines, tool.Managed.ToList(), tool.Expected.ToList());
            if (fromOptions.Count > 0)
                errors.Add($"BuildPlayerOptions.extraScriptingDefines turn on tool symbol(s) the table turned off: {string.Join(", ", fromOptions)}");

            if (errors.Count > 0)
                throw BuildHelper.ThrowError("Tool symbols do not match the tool define table:\n  " + string.Join("\n  ", errors) + "\n" + HOW_TO_ENABLE);
        }

        /// <summary> LIVE 예외로 들어가는 툴 이름 (경고 · 확인 창용) </summary>
        internal static string DescribeLiveTools(BuildContext context)
        {
            var tools = ToolDefineRegistry.Tools;
            return string.Join(", ", context.LiveToolIds.OrderBy(x => x, StringComparer.Ordinal)
                .Select(id => tools.FirstOrDefault(t => t.ToolId == id)?.DisplayName ?? id));
        }
    }
}
