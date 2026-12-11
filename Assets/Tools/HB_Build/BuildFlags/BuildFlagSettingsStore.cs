using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    public enum EBuildFlagSettingsState
    {
        /// <summary> 빌드 플래그를 쓰지 않는다 </summary>
        Unregistered,
        Valid,
        /// <summary> 등록 키는 있는데 정의 에셋이 없다 (지워짐 · 못 읽음) → 모든 빌드 실패 </summary>
        Missing,
        /// <summary> 정의 에셋이 Assets/ 밖이거나 Resources 폴더 안 → 모든 빌드 실패 </summary>
        InvalidLocation,
    }

    /// <summary>
    /// 빌드 플래그 정의 에셋의 등록 (EditorBuildSettings config object, 툴 심볼 표와 같은 방식).
    /// 등록 · 해제는 프로젝트를 저장해야 ProjectSettings/EditorBuildSettings.asset에 써진다.
    /// </summary>
    public static class BuildFlagSettingsStore
    {
        public const string ConfigKey = "com.hb.custombuild.build-flags";
        private const string LABEL = "build flag settings";

        public static EBuildFlagSettingsState Load(out HBBuildFlagSettings settings)
        {
            settings = null;
            if (Array.IndexOf(EditorBuildSettings.GetConfigObjectNames(), ConfigKey) < 0)
                return EBuildFlagSettingsState.Unregistered;
            if (!EditorBuildSettings.TryGetConfigObject(ConfigKey, out HBBuildFlagSettings found) || found == null)
                return EBuildFlagSettingsState.Missing;
            settings = found;
            return IsAllowedPath(AssetDatabase.GetAssetPath(found), out _)
                ? EBuildFlagSettingsState.Valid
                : EBuildFlagSettingsState.InvalidLocation;
        }

        public static bool IsAllowedPath(string assetPath, out string error) =>
            ToolDefineSettingsStore.IsAllowedPath(assetPath, LABEL, out error);

        /// <summary>
        /// 경로에 정의 에셋을 만들고 등록한다. 같은 경로에 정의 에셋이 있으면 그것을 등록하고,
        /// 다른 파일이 있으면 덮어쓰지 않고 예외. 프로젝트 저장은 하지 않는다 (창이 확인 뒤 한다)
        /// </summary>
        public static HBBuildFlagSettings CreateAndRegister(string assetPath)
        {
            if (!IsAllowedPath(assetPath, out string error))
                throw new InvalidOperationException(error);
            string path = assetPath.Trim().Replace('\\', '/');

            var settings = AssetDatabase.LoadMainAssetAtPath(path) as HBBuildFlagSettings;
            if (settings == null && File.Exists(path))
                throw new InvalidOperationException($"A file exists at {path} but is not build flag settings (different type, import error, or missing script). It was not overwritten.");

            if (settings == null)
            {
                string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(folder) && !AssetDatabase.IsValidFolder(folder))
                {
                    Directory.CreateDirectory(folder);
                    AssetDatabase.Refresh();
                }
                settings = ScriptableObject.CreateInstance<HBBuildFlagSettings>();
                AssetDatabase.CreateAsset(settings, path);
            }
            Register(settings);
            return settings;
        }

        /// <summary> 정의 에셋을 등록한다. 프로젝트 저장은 하지 않는다 </summary>
        public static void Register(HBBuildFlagSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!AssetDatabase.IsMainAsset(settings))
                throw new InvalidOperationException("The build flag settings must be a main asset (not a sub-asset).");
            if (!IsAllowedPath(AssetDatabase.GetAssetPath(settings), out string error))
                throw new InvalidOperationException(error);
            EditorBuildSettings.AddConfigObject(ConfigKey, settings, true);
        }

        /// <summary> 등록을 지운다 (정의 파일은 그대로). 프로젝트 저장은 하지 않는다 </summary>
        public static void Unregister() => EditorBuildSettings.RemoveConfigObject(ConfigKey);
    }
}
