using System.IO;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    /// <summary>Tools &gt; HB &gt; Perf Tools &gt; Settings — 설정 원본 에셋 만들기 · 편집, 플랫폼별 HB_PERF 켜기/끄기.</summary>
    internal sealed class PerfSettingsWindow : EditorWindow
    {
        private UnityEditor.Editor m_SettingsEditor;
        private Vector2 m_Scroll;

        [MenuItem("Tools/HB/Perf Tools/Settings")]
        private static void Open()
        {
            var window = GetWindow<PerfSettingsWindow>("HB Perf Tools");
            window.minSize = new Vector2(420, 360);
        }

        // 툴 심볼 표 등록 여부 (OnEnable · OnFocus · OnProjectChange에서만 다시 묻는다)
        private bool m_ToolTableRegistered;

        private void OnEnable() => m_ToolTableRegistered = PerfBuildToolDefinesLink.QueryTableRegistered();

        private void OnFocus() => m_ToolTableRegistered = PerfBuildToolDefinesLink.QueryTableRegistered();

        private void OnProjectChange()
        {
            m_ToolTableRegistered = PerfBuildToolDefinesLink.QueryTableRegistered();
            Repaint();
        }

        private void OnDisable()
        {
            if (m_SettingsEditor != null) DestroyImmediate(m_SettingsEditor);
        }

        private void OnGUI()
        {
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            DrawDefines();
            EditorGUILayout.Space(8);
            DrawSettings();
            EditorGUILayout.EndScrollView();
        }

        private void DrawDefines()
        {
            EditorGUILayout.LabelField("Recording Define (" + PerfDefines.CoreDefine + ")", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "HB_PERF가 켜진 플랫폼 빌드(Development · QA 릴리즈 모두)에서 녹화합니다. 꺼지면 Perf.* 호출과 녹화 코드가 컴파일에서 빠집니다.\n" +
                "LIVE 심볼과 같이 켜져 있으면 빌드 때 경고합니다 (막지는 않음).", MessageType.None);

            bool manualHLog = PerfDefines.NeedsManualHLogDefine();
            if (manualHLog)
                EditorGUILayout.HelpBox("HB_InGameConsole이 Assets 안에 있어 versionDefines가 걸리지 않습니다. 켜고 끌 때 " + PerfDefines.HLogDefine + "도 함께 다룹니다.", MessageType.Info);

            // 표 연동이 꺼진 HB_Build(1.2.0 미만 · Assets 배치)나 표 미등록이면 빌드 심볼은 DefineContainer가 정한다
            if (PerfBuildToolDefinesLink.HasBuildManager && !(PerfBuildToolDefinesLink.IsLinked && m_ToolTableRegistered))
                EditorGUILayout.HelpBox("HB_Build로 빌드하면 DefineContainer 항목이 심볼을 정합니다. 녹화할 DEV · QA 항목에 " + PerfDefines.CoreDefine +
                                        (manualHLog ? "와 " + PerfDefines.HLogDefine : "") + "를 넣고, LIVE 항목에서는 빼세요.", MessageType.None);

            foreach (var target in PerfDefines.GetTargets())
            {
                bool on = PerfDefines.IsEnabled(target);
                if (on && manualHLog && !PerfDefines.GetDefines(target).Contains(PerfDefines.HLogDefine))
                    EditorGUILayout.HelpBox(target.TargetName + ": " + PerfDefines.HLogDefine + "가 없어 HLog 연동이 빠져 있습니다 (콘솔을 나중에 넣은 경우). Turn Off 뒤 Turn On 하면 함께 넣습니다.", MessageType.Warning);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(target.TargetName, GUILayout.Width(140));
                EditorGUILayout.LabelField(on ? "ON" : "OFF", GUILayout.Width(40));
                if (GUILayout.Button(on ? "Turn Off" : "Turn On", GUILayout.Width(90)))
                {
                    PerfDefines.SetEnabled(target, !on);
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }

            if (PerfDefines.ActiveProfileHasCore())
                EditorGUILayout.HelpBox("활성 Build Profile의 Scripting Defines에 HB_PERF가 있습니다. 플랫폼 줄을 꺼도 그 프로필로 빌드하면 켜져 있습니다.", MessageType.Warning);

            EditorGUILayout.Space(4);
            PerfBuildToolDefinesLink.DrawNotice(m_ToolTableRegistered);
        }

        private void DrawSettings()
        {
            EditorGUILayout.LabelField("Settings Asset", EditorStyles.boldLabel);
            var settings = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath);
            if (settings == null)
            {
                EditorGUILayout.HelpBox("설정 에셋이 없어 코드 기본값으로 녹화합니다.\n만들면 " + HBPerfSettings.EditorAssetPath +
                                        "에 생깁니다 (Editor 폴더라 빌드에 안 들어가고, HB_PERF 빌드에만 임시 사본이 들어갑니다).", MessageType.Info);
                if (GUILayout.Button("Create Settings Asset", GUILayout.Width(180))) CreateSettingsAsset();
                return;
            }

            EditorGUILayout.ObjectField("Asset", settings, typeof(HBPerfSettings), false);
            UnityEditor.Editor.CreateCachedEditor(settings, null, ref m_SettingsEditor);
            m_SettingsEditor.OnInspectorGUI();
        }

        internal static HBPerfSettings CreateSettingsAsset()
        {
            var existing = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath);
            if (existing != null) return existing;

            EnsureFolder(Path.GetDirectoryName(HBPerfSettings.EditorAssetPath).Replace('\\', '/'));
            var settings = CreateInstance<HBPerfSettings>();
            AssetDatabase.CreateAsset(settings, HBPerfSettings.EditorAssetPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[HBPerf] Created " + HBPerfSettings.EditorAssetPath);
            return settings;
        }

        internal static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
