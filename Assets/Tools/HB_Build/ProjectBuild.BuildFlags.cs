using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary> Build Manager 창의 '빌드 플래그' 영역: 정의 등록 · 해제, 프로필의 플래그 값(체크박스). 정의 편집은 정의 에셋 Inspector에서 한다 </summary>
    public partial class ProjectBuild
    {
        private HBBuildFlagSettings m_FlagPickSettings;

        private void DrawBuildFlagsSection()
        {
            var state = BuildFlagSettingsStore.Load(out var settings);
            var prop = Prop(nameof(HBBuildProfile.FlagValues));
            var values = ReadFlagValues(prop);

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("빌드 플래그 (Build Flags)", EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(settings == null))
            {
                if (GUILayout.Button("정의 편집 (Inspector)", EditorStyles.miniButton, GUILayout.Width(120)))
                {
                    Selection.activeObject = settings;
                    EditorGUIUtility.PingObject(settings);
                }
            }
            EditorGUILayout.EndHorizontal();

            var definitions = new List<HBBuildFlagSettings.Flag>();
            switch (state)
            {
                case EBuildFlagSettingsState.Unregistered:
                    EditorGUILayout.HelpBox("빌드 플래그 정의가 등록되지 않았습니다. 정의를 만들면 프로필마다 플래그 값을 정하고, 켠 플래그의 심볼을 빌드에 넣습니다.\n" +
                                            $"CLI -{BuildHelper.BUILD_FLAGS} · Jenkins FLAG_<이름> 파라미터로 덮어쓸 수 있습니다.", MessageType.Info);
                    DrawFlagPickAndRegister("기존 정의 등록");
                    if (GUILayout.Button("정의 만들기… (Assets 안, Resources 폴더 밖)"))
                        EditorApplication.delayCall += CreateFlagSettings;
                    break;
                case EBuildFlagSettingsState.Missing:
                    EditorGUILayout.HelpBox($"정의가 등록돼 있지만({BuildFlagSettingsStore.ConfigKey}) 에셋이 없습니다 (지워졌거나 못 읽음). 이대로는 모든 빌드가 실패합니다. 다시 지정하거나 등록을 해제하세요.", MessageType.Error);
                    DrawFlagPickAndRegister("다시 지정");
                    if (GUILayout.Button("등록 해제"))
                        EditorApplication.delayCall += UnregisterFlagSettings;
                    break;
                case EBuildFlagSettingsState.InvalidLocation:
                    EditorGUILayout.HelpBox($"정의 '{AssetDatabase.GetAssetPath(settings)}'가 Assets/ 밖이거나 Resources 폴더 안에 있습니다. 이대로는 모든 빌드가 실패합니다. 옮기거나 등록을 해제하세요.", MessageType.Error);
                    if (GUILayout.Button("등록 해제"))
                        EditorApplication.delayCall += UnregisterFlagSettings;
                    break;
                default:
                    EditorGUILayout.BeginHorizontal();
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.ObjectField("등록된 정의", settings, typeof(HBBuildFlagSettings), false);
                    if (GUILayout.Button("등록 해제", GUILayout.Width(70)))
                        EditorApplication.delayCall += UnregisterFlagSettings;
                    EditorGUILayout.EndHorizontal();
                    definitions = settings.Flags.Where(f => f != null).ToList();
                    break;
            }

            var next = new List<HBBuildProfile.BuildFlagValue>(values);
            if (state == EBuildFlagSettingsState.Valid)
            {
                EnsureToolCache();
                // 빌드 검사와 같은 툴 심볼 (Forbidden · 툴 표의 설치 안 된 툴 심볼 포함)
                var toolSymbols = BuildFlagBuildValidation.ToolSymbols(ToolDefineRegistry.CreateSnapshot(m_SelectedProfile.GetResolvedBuildTarget()),
                    m_ToolState == EToolDefineSettingsState.Valid ? m_ToolSettings : null);
                var defErrors = HBBuildFlagSettings.ValidateDefinitions(definitions, toolSymbols);
                if (defErrors.Count > 0)
                    EditorGUILayout.HelpBox("정의 오류 (모든 빌드 실패, Inspector에서 고치세요):\n" + string.Join("\n", defErrors), MessageType.Error);
                if (definitions.Count == 0)
                    EditorGUILayout.LabelField("  ↳ 정의된 플래그가 없습니다. [정의 편집]에서 추가하세요.", EditorStyles.miniLabel);

                foreach (var d in definitions)
                {
                    string name = d.Name?.Trim();
                    if (!HBBuildFlagSettings.IsValidName(name)) continue;
                    int index = next.FindIndex(v => string.Equals(v.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
                    bool on = index >= 0 && next[index].Value;
                    string symbol = string.IsNullOrWhiteSpace(d.Symbol) ? "심볼 없음" : d.Symbol.Trim();
                    bool toggled = EditorGUILayout.ToggleLeft(new GUIContent($"{name}  [{symbol}]", d.Description), on);
                    if (toggled != on)
                    {
                        var entry = new HBBuildProfile.BuildFlagValue { Name = name, Value = toggled };
                        if (index >= 0) next[index] = entry;
                        else next.Add(entry);
                    }
                    if (!string.IsNullOrWhiteSpace(d.Description))
                        EditorGUILayout.LabelField("      " + d.Description, EditorStyles.wordWrappedMiniLabel);
                }
            }

            // 정의를 읽지 못하는 상태면 값마다 '정의에 없음'으로 보이지 않게 한 줄만 (빌드는 정의 상태 때문에 실패)
            bool canCheckNames = state == EBuildFlagSettingsState.Valid || state == EBuildFlagSettingsState.Unregistered;
            if (!canCheckNames && values.Any(v => !string.IsNullOrWhiteSpace(v.Name)))
                EditorGUILayout.HelpBox($"정의를 읽지 못해 이 프로필의 플래그 값 {values.Count(v => !string.IsNullOrWhiteSpace(v.Name))}개를 검사할 수 없습니다. 값은 그대로 둡니다.", MessageType.Warning);

            // 정의에 없는 이름 · 같은 이름 두 번은 체크 칸으로 숨기지 않고 오류 줄로 보인다
            var known = new HashSet<string>(definitions.Select(d => d.Name?.Trim()).Where(n => !string.IsNullOrEmpty(n)), StringComparer.OrdinalIgnoreCase);
            foreach (var group in values.Where(v => canCheckNames && !string.IsNullOrWhiteSpace(v.Name)).GroupBy(v => v.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToList())
            {
                bool unknown = !known.Contains(group.Key);
                if (!unknown && group.Count() == 1) continue;
                string message = unknown
                    ? $"'{group.Key}': 정의에 없는 플래그 — LIVE · 배치(Jenkins) 빌드는 실패합니다."
                    : $"'{group.Key}': 프로필에 두 번 이상 있음 — 빌드가 실패합니다.";
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.HelpBox(message, MessageType.Error);
                if (GUILayout.Button(unknown ? "제거" : "정리", GUILayout.Width(45), GUILayout.Height(38)))
                {
                    var first = next.First(v => string.Equals(v.Name?.Trim(), group.Key, StringComparison.OrdinalIgnoreCase));
                    next.RemoveAll(v => string.Equals(v.Name?.Trim(), group.Key, StringComparison.OrdinalIgnoreCase));
                    if (!unknown) next.Add(first);
                }
                EditorGUILayout.EndHorizontal();
            }

            if (!SameFlagValues(next, values))
                WriteFlagValues(prop, next);
            EditorGUILayout.EndVertical();
            ApplyProfileEdits();
        }

        /// <summary>
        /// 미리보기의 스텝 IsActive. 스텝이 예외를 던지면(예: 정의에 없는 플래그를 GetFlag) 창이 깨지지 않게 실행되는 것으로 보고 오류를 돌려준다
        /// </summary>
        private static bool PreviewIsActive(Func<BuildContext, bool> isActive, BuildContext context, out string error)
        {
            error = null;
            try
            {
                return isActive(context);
            }
            catch (Exception ex) when (ex is not ExitGUIException)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return true;
            }
        }

        /// <summary> Jenkinsfile에 넣을 플래그 정의 (등록된 정의 중 이름이 올바른 것, 같은 이름은 처음 것만) </summary>
        private static List<HBBuildFlagSettings.Flag> GetJenkinsFlagDefinitions()
        {
            if (BuildFlagSettingsStore.Load(out var settings) != EBuildFlagSettingsState.Valid)
                return new List<HBBuildFlagSettings.Flag>();
            return settings.Flags.Where(f => f != null && HBBuildFlagSettings.IsValidName(f.Name?.Trim()))
                .GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        /// <summary> 플래그마다 choice 파라미터 FLAG_&lt;이름&gt; ((profile) · true · false) </summary>
        internal static void AppendBuildFlagParameters(System.Text.StringBuilder sb, IReadOnlyList<HBBuildFlagSettings.Flag> definitions)
        {
            foreach (var d in definitions)
            {
                string name = d.Name.Trim();
                string symbol = string.IsNullOrWhiteSpace(d.Symbol) ? "심볼 없음" : d.Symbol.Trim();
                string description = $"빌드 플래그 {name} [{symbol}] ({PROFILE_VALUE} = 프로필 값)" + (string.IsNullOrWhiteSpace(d.Description) ? string.Empty : " — " + d.Description.Trim());
                sb.AppendLine($"        choice(name: 'FLAG_{name}', choices: ['{PROFILE_VALUE}', 'true', 'false'], description: {GroovyQuote(description)})");
            }
        }

        /// <summary> 프로필 값이 아닌 플래그 파라미터만 모아 -buildFlags "A=true,B=false"를 덧붙인다 (overrides 목록에) </summary>
        internal static void AppendBuildFlagOverrides(System.Text.StringBuilder body, IReadOnlyList<HBBuildFlagSettings.Flag> definitions)
        {
            if (definitions.Count == 0) return;
            body.AppendLine("                    def flagOverrides = []");
            foreach (var d in definitions)
            {
                string name = d.Name.Trim();
                // 값이 명령줄에 들어가므로 선택지 밖 값(상위 job의 string 파라미터 등)은 막는다
                body.AppendLine($"                    if (!(params.FLAG_{name} in [null, '{PROFILE_VALUE}', 'true', 'false'])) error(\"FLAG_{name} must be {PROFILE_VALUE}, true or false: ${{params.FLAG_{name}}}\")");
                body.AppendLine($"                    if (params.FLAG_{name} && params.FLAG_{name} != '{PROFILE_VALUE}') flagOverrides << \"{name}=${{params.FLAG_{name}}}\"");
            }
            body.AppendLine($"                    if (flagOverrides) overrides << \"-{BuildHelper.BUILD_FLAGS} \\\"${{flagOverrides.join(',')}}\\\"\"");
        }

        private static List<HBBuildProfile.BuildFlagValue> ReadFlagValues(SerializedProperty array)
        {
            var list = new List<HBBuildProfile.BuildFlagValue>(array.arraySize);
            for (int i = 0; i < array.arraySize; i++)
            {
                var e = array.GetArrayElementAtIndex(i);
                list.Add(new HBBuildProfile.BuildFlagValue
                {
                    Name = e.FindPropertyRelative(nameof(HBBuildProfile.BuildFlagValue.Name)).stringValue,
                    Value = e.FindPropertyRelative(nameof(HBBuildProfile.BuildFlagValue.Value)).boolValue,
                });
            }
            return list;
        }

        private static void WriteFlagValues(SerializedProperty array, IList<HBBuildProfile.BuildFlagValue> values)
        {
            array.arraySize = values.Count;
            for (int i = 0; i < values.Count; i++)
            {
                var e = array.GetArrayElementAtIndex(i);
                e.FindPropertyRelative(nameof(HBBuildProfile.BuildFlagValue.Name)).stringValue = values[i].Name;
                e.FindPropertyRelative(nameof(HBBuildProfile.BuildFlagValue.Value)).boolValue = values[i].Value;
            }
        }

        private static bool SameFlagValues(IList<HBBuildProfile.BuildFlagValue> a, IList<HBBuildProfile.BuildFlagValue> b) =>
            a.Count == b.Count && a.Select((v, i) => v.Name == b[i].Name && v.Value == b[i].Value).All(x => x);

        private void DrawFlagPickAndRegister(string buttonLabel)
        {
            EditorGUILayout.BeginHorizontal();
            m_FlagPickSettings = (HBBuildFlagSettings)EditorGUILayout.ObjectField("정의 에셋", m_FlagPickSettings, typeof(HBBuildFlagSettings), false);
            using (new EditorGUI.DisabledScope(m_FlagPickSettings == null))
            {
                if (GUILayout.Button(buttonLabel, GUILayout.Width(90)))
                {
                    var picked = m_FlagPickSettings;
                    EditorApplication.delayCall += () => RegisterFlagSettings(picked);
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private bool ConfirmRegisterFlags(string path) => EditorUtility.DisplayDialog("빌드 플래그 정의 등록",
            $"빌드 플래그 정의를 등록합니다: {path}\n\n등록하면 프로필마다 플래그 값을 정하고, 켠 플래그의 심볼을 심볼 설정 스텝이 넣습니다 (DefineContainer에 있는 같은 심볼은 플래그 값이 이김)." + SAVE_PROJECT_NOTE,
            "등록", "취소");

        private void RegisterFlagSettings(HBBuildFlagSettings picked)
        {
            if (this == null || picked == null) return;
            if (!ConfirmRegisterFlags(AssetDatabase.GetAssetPath(picked))) return;
            try
            {
                BuildFlagSettingsStore.Register(picked);
                AssetDatabase.SaveAssets();
                m_FlagPickSettings = null;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("빌드 플래그 정의 등록 실패", ex.Message, "확인");
            }
            Repaint();
        }

        private void CreateFlagSettings()
        {
            if (this == null) return;
            string path = EditorUtility.SaveFilePanelInProject("빌드 플래그 정의 만들기", "BuildFlagSettings", "asset",
                "빌드 플래그 정의를 저장할 곳 (Assets 안, Resources 폴더 밖)", BuildHelper.USER_BUILD_DATA_DIR);
            if (string.IsNullOrEmpty(path)) return;
            if (!BuildFlagSettingsStore.IsAllowedPath(path, out string error))
            {
                EditorUtility.DisplayDialog("빌드 플래그 정의 만들기", error, "확인");
                return;
            }
            if (!ConfirmRegisterFlags(path)) return;
            try
            {
                var created = BuildFlagSettingsStore.CreateAndRegister(path);
                AssetDatabase.SaveAssets();
                Selection.activeObject = created;
                EditorGUIUtility.PingObject(created);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("빌드 플래그 정의 만들기 실패", ex.Message, "확인");
            }
            Repaint();
        }

        private void UnregisterFlagSettings()
        {
            if (this == null) return;
            if (!EditorUtility.DisplayDialog("빌드 플래그 정의 등록 해제",
                    "빌드 플래그 정의 등록을 해제합니다 (정의 파일은 지우지 않음). 프로필의 플래그 값이 남아 있으면 LIVE · 배치 빌드가 실패하고, Jenkins의 -buildFlags 인자도 실패합니다." +
                    "\n\n등록 해제도 프로젝트를 저장해야 써지므로 프로젝트 저장(Save Project)도 같이 합니다 — 저장 안 한 다른 에셋도 저장됩니다.",
                    "등록 해제", "취소"))
                return;
            BuildFlagSettingsStore.Unregister();
            AssetDatabase.SaveAssets();
            Repaint();
        }
    }
}
