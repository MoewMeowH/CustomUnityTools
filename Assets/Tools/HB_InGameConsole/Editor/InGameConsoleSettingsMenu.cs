#if UNITY_EDITOR
using InGameConsoleSystem;
using UnityEditor;
using UnityEngine;

namespace InGameConsoleSystem.Editor
{
    public static class InGameConsoleSettingsMenu
    {
        [MenuItem("Tools/HB/In-Game Console/Settings", priority = 11)]
        public static void OpenSettings()
        {
            // 패키지(UPM) 안은 읽기 전용이므로, 편집은 항상 프로젝트의 설정 원본에서 한다
            InGameConsoleSettingsMigration.MigrateIfNeeded();
            var settings = AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.EditorAssetPath);
            if (settings == null)
            {
                settings = CreateSettingsAsset();
            }

            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
        }

        /// <summary>기본값으로 설정 원본을 만든다 (있으면 그것을 돌려줌)</summary>
        internal static InGameConsoleSettings CreateSettingsAsset()
        {
            var existing = AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.EditorAssetPath);
            if (existing != null) return existing;

            string path = InGameConsoleSettings.EditorAssetPath;
            EnsureFolder(path.Substring(0, path.LastIndexOf('/')));

            var settings = ScriptableObject.CreateInstance<InGameConsoleSettings>();

            // UXML · USS · 테마 · PanelSettings는 비워 두면 패키지 기본값을 사용한다 (필요할 때만 프로젝트 에셋을 지정)

            AssetDatabase.CreateAsset(settings, InGameConsoleSettings.EditorAssetPath);
            // 빌드 전처리에서도 불리므로 프로젝트 전체가 아니라 이 에셋만 저장한다
            AssetDatabase.SaveAssetIfDirty(settings);

            InGameConsoleSettings.ReloadInstance();
            Debug.Log($"[InGameConsole] Created settings: {InGameConsoleSettings.EditorAssetPath}");
            return settings;
        }

        /// <summary>"Assets/A/B" 같은 폴더를 없는 단계부터 만든다</summary>
        internal static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            int slash = folder.LastIndexOf('/');
            string parent = slash > 0 ? folder.Substring(0, slash) : string.Empty;
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, folder.Substring(slash + 1));
        }
    }
}
#endif
