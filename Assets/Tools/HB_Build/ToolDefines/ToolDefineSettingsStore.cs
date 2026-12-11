using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    public enum EToolDefineSettingsState
    {
        /// <summary> 표를 쓰지 않는다 (지금까지의 빌드 동작 그대로) </summary>
        Unregistered,
        Valid,
        /// <summary> 등록 키는 있는데 표 에셋이 없다 (지워짐 · 못 읽음) → 모든 빌드 실패 </summary>
        Missing,
        /// <summary> 표 에셋이 Assets/ 밖이거나 Resources 폴더 안 → 모든 빌드 실패 </summary>
        InvalidLocation,
    }

    /// <summary>
    /// 툴 심볼 표의 등록 (EditorBuildSettings config object). 등록 · 해제는 프로젝트를 저장해야 ProjectSettings/EditorBuildSettings.asset에 써진다.
    /// </summary>
    public static class ToolDefineSettingsStore
    {
        public const string ConfigKey = "com.hb.custombuild.tool-defines";

        public static EToolDefineSettingsState Load(out ToolDefineSettings settings)
        {
            settings = null;
            if (Array.IndexOf(EditorBuildSettings.GetConfigObjectNames(), ConfigKey) < 0)
                return EToolDefineSettingsState.Unregistered;
            // 키는 남고 객체만 비면 에셋이 지워졌거나 못 읽은 것이다 (재시작 · 배치 모드에서도 키는 남는다)
            if (!EditorBuildSettings.TryGetConfigObject(ConfigKey, out ToolDefineSettings found) || found == null)
                return EToolDefineSettingsState.Missing;
            settings = found;
            return IsAllowedPath(AssetDatabase.GetAssetPath(found), out _)
                ? EToolDefineSettingsState.Valid
                : EToolDefineSettingsState.InvalidLocation;
        }

        /// <summary> Assets/ 아래 .asset, ".." 없음, 폴더 칸에 Resources 없음 (대소문자 무시, 파일 이름은 보지 않음) </summary>
        public static bool IsAllowedPath(string assetPath, out string error) => IsAllowedPath(assetPath, "tool define table", out error);

        /// <summary> 같은 규칙을 빌드 플래그 정의 에셋도 쓴다 (label은 오류 메시지의 에셋 이름) </summary>
        internal static bool IsAllowedPath(string assetPath, string label, out string error)
        {
            error = null;
            string path = (assetPath ?? string.Empty).Trim().Replace('\\', '/');
            string[] parts = path.Split('/');
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                error = $"The {label} must be an .asset under Assets/: '{assetPath}'";
            else if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
                error = $"The {label} path must not contain empty, '.' or '..' parts: '{assetPath}'";
            else if (parts.Take(parts.Length - 1).Any(p => p.Equals("Resources", StringComparison.OrdinalIgnoreCase)))
                error = $"The {label} must not be in a Resources folder (it would ship in the player): '{assetPath}'";
            return error == null;
        }

        /// <summary>
        /// 경로에 표를 만들고 등록한다. 같은 경로에 표가 있으면 그것을 등록하고,
        /// 다른 파일(다른 타입 · 깨진 파일)이 있으면 덮어쓰지 않고 예외. 프로젝트 저장은 하지 않는다 (창이 확인 뒤 한다)
        /// </summary>
        public static ToolDefineSettings CreateAndRegister(string assetPath)
        {
            if (!IsAllowedPath(assetPath, out string error))
                throw new InvalidOperationException(error);
            string path = assetPath.Trim().Replace('\\', '/');

            var settings = AssetDatabase.LoadMainAssetAtPath(path) as ToolDefineSettings;
            if (settings == null && File.Exists(path))
                throw new InvalidOperationException($"A file exists at {path} but is not a tool define table (different type, import error, or missing script). It was not overwritten.");

            if (settings == null)
            {
                string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(folder) && !AssetDatabase.IsValidFolder(folder))
                {
                    Directory.CreateDirectory(folder);
                    AssetDatabase.Refresh();
                }
                settings = ScriptableObject.CreateInstance<ToolDefineSettings>();
                AssetDatabase.CreateAsset(settings, path);
            }
            Register(settings);
            return settings;
        }

        /// <summary> 표를 등록한다 (선언 정보를 맞추고 표 파일만 저장). 프로젝트 저장은 하지 않는다 </summary>
        public static void Register(ToolDefineSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!AssetDatabase.IsMainAsset(settings))
                throw new InvalidOperationException("The tool define table must be a main asset (not a sub-asset).");
            if (!IsAllowedPath(AssetDatabase.GetAssetPath(settings), out string error))
                throw new InvalidOperationException(error);
            settings.SyncDeclarations(ToolDefineRegistry.Tools);
            AssetDatabase.SaveAssetIfDirty(settings);
            EditorBuildSettings.AddConfigObject(ConfigKey, settings, true);
        }

        /// <summary> 등록을 지운다 (표 파일은 그대로). 프로젝트 저장은 하지 않는다 </summary>
        public static void Unregister() => EditorBuildSettings.RemoveConfigObject(ConfigKey);

        // 표 칸은 편집할 때 바로 디스크에 쓴다. 되돌린 값도 Build Manager 창이 닫혀 있든 말든 디스크에 남긴다
        // (안 그러면 이 세션의 로컬 빌드는 메모리 값, Jenkins는 디스크 값으로 빌드한다)
        [InitializeOnLoadMethod]
        private static void SubscribeUndo()
        {
            Undo.undoRedoPerformed -= SaveTableAfterUndo;
            Undo.undoRedoPerformed += SaveTableAfterUndo;
        }

        private static void SaveTableAfterUndo()
        {
            if (Load(out var settings) == EToolDefineSettingsState.Valid && EditorUtility.IsDirty(settings))
                AssetDatabase.SaveAssetIfDirty(settings);
        }

        // 도메인 리로드 뒤 표의 선언 정보(행 · 소유 심볼)를 맞춘다. 툴 패키지를 넣은 순간 소유 심볼이 저장돼야
        // 나중에 편집 없이 패키지를 지워도 옛 심볼을 빌드에서 뺄 수 있다
        private const string AUTO_SYNC_WARNED_KEY = "HB.CustomBuild.ToolDefines.AutoSyncWarned";

        [InitializeOnLoadMethod]
        private static void ScheduleAutoSync()
        {
            if (Application.isBatchMode) return;
            EditorApplication.delayCall += AutoSync;
        }

        /// <summary> 자동 갱신을 지금 할 수 있는 에디터 상태인지 </summary>
        internal static bool CanAutoSyncNow(bool batchMode, bool compiling, bool updating, bool enteringPlayMode) =>
            !batchMode && !compiling && !updating && !enteringPlayMode;

        private static void AutoSync()
        {
            if (!CanAutoSyncNow(Application.isBatchMode, EditorApplication.isCompiling, EditorApplication.isUpdating,
                    EditorApplication.isPlayingOrWillChangePlaymode))
                return;
            if (Load(out var settings) != EToolDefineSettingsState.Valid) return;
            var tools = ToolDefineRegistry.Tools;
            if (!settings.NeedsDeclarationSync(tools)) return;

            string path = AssetDatabase.GetAssetPath(settings);
            if (!AssetDatabase.IsOpenForEdit(settings))
            {
                if (!SessionState.GetBool(AUTO_SYNC_WARNED_KEY, false))
                {
                    SessionState.SetBool(AUTO_SYNC_WARNED_KEY, true);
                    BuildHelper.LogWarning($"[ToolDefines] Tool declarations changed, but '{path}' is not editable. Update it in Build Manager > Tool Symbols.");
                }
                return;
            }
            settings.SyncDeclarations(tools);
            AssetDatabase.SaveAssetIfDirty(settings);
            BuildHelper.Log($"[ToolDefines] Updated tool declarations in '{path}'.");
        }
    }
}
