#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace InGameConsoleSystem.Editor
{
    /// <summary>이 빌드의 유효 심볼 (플랫폼 심볼 + 활성 Build Profile 심볼). Dedicated Server는 빌드의 서브타깃으로 판정한다.</summary>
    internal static class HLogBuildDefines
    {
        public static HashSet<string> Collect(BuildReport report)
        {
            // GetSubtarget은 Standalone이 아닌 플랫폼(Android 등)에서 ArgumentException을 던지므로 Standalone일 때만 묻는다
            bool server = report.summary.platformGroup == BuildTargetGroup.Standalone
                          && report.summary.GetSubtarget<StandaloneBuildSubtarget>() == StandaloneBuildSubtarget.Server;
            var target = server ? NamedBuildTarget.Server : NamedBuildTarget.FromBuildTargetGroup(report.summary.platformGroup);

            PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
            var all = new HashSet<string>(defines, StringComparer.Ordinal);
            var profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null && profile.scriptingDefines != null) all.UnionWith(profile.scriptingDefines);
            return all;
        }
    }

    /// <summary>
    /// 콘솔 빌드 처리. 설정 원본과 패키지 UI 에셋(UXML · USS · 테마)은 Resources 밖이라 그냥은 빌드에 들어가지 않는다.
    /// 빌드의 유효 심볼에 USE_HLOG가 있을 때만 설정 원본을 임시 Resources 폴더에 복제하고, 사본의 빈 UI 참조를 패키지 기본값으로 채워
    /// 사본이 참조하는 UI 에셋까지 같이 들어가게 한다. 빌드가 끝나면(성공 · 실패) 지운다. PlayerSettings(preloadedAssets)는 건드리지 않는다.
    /// USE_HLOG 빌드인데 설정 원본이 없으면 기본값으로 만든다 (경고).
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal sealed class InGameConsoleBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public const string TempRoot = InGameConsoleSettings.BuildTempRoot;
        /// <summary>
        /// USE_HLOG를 BuildPlayerOptions.extraScriptingDefines로 넘기면 빌드 보고에서 읽을 수 없다 → 그런 빌드는 이 환경 변수를 1로 (HB_Cheat의 HB_CHEAT_RELEASE와 같은 처리)
        /// </summary>
        public const string IncludeEnvironmentVariable = "HB_IGC_INCLUDE";
        public const string TempResources = TempRoot + "/Resources";
        public const string TempAssetPath = TempResources + "/" + InGameConsoleSettings.ResourcesName + ".asset";

        private static bool s_CleanupScheduled;

        // 다른 빌드 단계가 심볼을 바꾼 뒤에 판단하도록 늦게 (HLog 릴리즈 검사와 같은 순서)
        public int callbackOrder => 10000;

        internal static bool ShouldInclude(ICollection<string> effectiveDefines) =>
            ShouldInclude(effectiveDefines, Environment.GetEnvironmentVariable(IncludeEnvironmentVariable));

        internal static bool ShouldInclude(ICollection<string> effectiveDefines, string includeEnv) =>
            effectiveDefines.Contains(LogChannelGeneratorSettings.ConditionalSymbol)
            || includeEnv == "1" || string.Equals(includeEnv, "true", StringComparison.OrdinalIgnoreCase);

        public void OnPreprocessBuild(BuildReport report)
        {
            // 옛 위치(Assets/Resources)의 설정은 심볼과 무관하게 빌드에 들어가므로 먼저 옮긴다 (에디터 시작 때 못 옮긴 배치 빌드 등)
            InGameConsoleSettingsMigration.MigrateIfNeeded();

            DeleteBuildCopy();
            bool include = ShouldInclude(HLogBuildDefines.Collect(report));
            // 옮기지 못한 옛 설정은 Resources 안이라 이 빌드에 그대로 들어간다 — 빌드마다 알린다 (출시 빌드면 오류 수준)
            InGameConsoleSettingsMigration.ReportLegacyLeftInBuild(!include);
            if (!include) return;

            if (CreateBuildCopy()) ScheduleCleanupAfterBuild();
        }

        public void OnPostprocessBuild(BuildReport report) => DeleteBuildCopy();

        /// <summary>
        /// 임시 Resources 사본을 만든다. 원본이 없으면 기본값으로 만든 뒤 복제한다.
        /// 원본은 바꾸지 않는다 (빈 참조 = 패키지 기본값이라는 뜻을 유지) — 기본값은 사본에만 채운다.
        /// </summary>
        internal static bool CreateBuildCopy()
        {
            string sourcePath = InGameConsoleSettings.EditorAssetPath;
            if (AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(sourcePath) == null
                && AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.LegacyAssetPath) != null)
            {
                // 옛 설정을 옮기지 못한 경우 (VCS 잠금 등): 새 기본값을 만들지 않고 옛 설정 값을 쓴다
                sourcePath = InGameConsoleSettings.LegacyAssetPath;
            }
            else if (AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(sourcePath) == null)
            {
                InGameConsoleSettingsMenu.CreateSettingsAsset();
                Debug.LogWarning($"[InGameConsole] {LogChannelGeneratorSettings.ConditionalSymbol} build without console settings: " +
                                 $"created '{InGameConsoleSettings.EditorAssetPath}' with default values. Commit it with your project.");
            }

            DeleteBuildCopy();
            InGameConsoleSettingsMenu.EnsureFolder(TempResources);
            if (!AssetDatabase.CopyAsset(sourcePath, TempAssetPath))
            {
                Debug.LogError("[InGameConsole] Failed to copy console settings into the build. The console UI will not appear in this build.");
                return false;
            }

            var copy = AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(TempAssetPath);
            if (copy == null)
            {
                Debug.LogError("[InGameConsole] Failed to load the console settings build copy. The console UI will not appear in this build.");
                return true; // 폴더는 만들었으니 지우기는 예약한다
            }

            if (copy.FillPackageDefaults())
            {
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssetIfDirty(copy);
            }
            if (!copy.HasAllUiAssets)
            {
                Debug.LogError("[InGameConsole] Console UI assets (UXML/USS/theme) were not found in the package (UI folder). The console UI may not appear in this build.");
            }
            return true;
        }

        internal static void DeleteBuildCopy()
        {
            if (AssetDatabase.IsValidFolder(TempRoot))
            {
                AssetDatabase.DeleteAsset(TempRoot);
            }
            else if (Directory.Exists(TempRoot))
            {
                // 임포트되지 않은 채 남은 폴더
                Directory.Delete(TempRoot, true);
                if (File.Exists(TempRoot + ".meta")) File.Delete(TempRoot + ".meta");
            }
        }

        // 빌드가 실패하면 IPostprocessBuildWithReport가 오지 않는다. 빌드가 끝나 에디터 루프가 다시 돌면 지운다
        private static void ScheduleCleanupAfterBuild()
        {
            if (s_CleanupScheduled) return;
            s_CleanupScheduled = true;
            EditorApplication.update += CleanupWhenIdle;
        }

        private static void CleanupWhenIdle()
        {
            if (BuildPipeline.isBuildingPlayer) return;
            EditorApplication.update -= CleanupWhenIdle;
            s_CleanupScheduled = false;
            DeleteBuildCopy();
        }

        /// <summary>빠뜨린 경우(에디터 강제 종료 등)를 위해 에디터 시작 때 빌드 중이 아니면 남은 임시 폴더를 지운다.</summary>
        [InitializeOnLoadMethod]
        private static void CleanupOnLoad()
        {
            // 로드 중에는 에셋 DB를 읽지 않는다 (임포트 중일 수 있음) — 파일만 보고 미룬다
            if (BuildPipeline.isBuildingPlayer) return;
            if (!Directory.Exists(TempRoot)) return;
            EditorApplication.delayCall += () =>
            {
                if (!BuildPipeline.isBuildingPlayer) DeleteBuildCopy();
            };
        }
    }

    /// <summary>
    /// 1.3 이하의 설정(Assets/Resources/HB_InGameConsoleUserSettings.asset)을 새 위치로 옮긴다.
    /// MoveAsset이라 GUID가 그대로여서 그 에셋을 가리키던 참조는 깨지지 않는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class InGameConsoleSettingsMigration
    {
        private static bool s_WarnedBothExist;

        [InitializeOnLoadMethod]
        private static void MigrateOnLoad()
        {
            // 로드 중에는 에셋 DB를 읽지 않는다 (임포트 중일 수 있음) — 파일만 보고 미룬다
            if (!File.Exists(InGameConsoleSettings.LegacyAssetPath)) return;
            EditorApplication.delayCall += () =>
            {
                if (BuildPipeline.isBuildingPlayer || EditorApplication.isPlayingOrWillChangePlaymode) return;
                MigrateIfNeeded();
            };
        }

        /// <summary>
        /// 빌드 전처리용: 옛 설정이 아직 Resources에 남아 있으면 (옮기기 실패 · 새 위치에도 있음) 빌드마다 알린다.
        /// 출시 빌드(설정을 넣지 않는 빌드)에는 원하지 않는 에셋이 들어가는 것이라 오류 수준으로.
        /// </summary>
        internal static void ReportLegacyLeftInBuild(bool releaseBuild)
        {
            if (AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.LegacyAssetPath) == null) return;
            string message = $"[InGameConsole] Old console settings '{InGameConsoleSettings.LegacyAssetPath}' is still under Resources, so it is included in this build " +
                             $"(with the assets it references). Move or delete it (settings are now '{InGameConsoleSettings.EditorAssetPath}').";
            if (releaseBuild) Debug.LogError(message);
            else Debug.LogWarning(message);
        }

        internal static bool MigrateIfNeeded() => Migrate(InGameConsoleSettings.LegacyAssetPath, InGameConsoleSettings.EditorAssetPath);

        /// <summary>옮겼으면 true. 옛 에셋이 없거나 새 위치에 이미 있으면(경고) 옮기지 않는다.</summary>
        internal static bool Migrate(string legacyPath, string newPath)
        {
            if (AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(legacyPath) == null) return false;

            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(newPath) != null)
            {
                if (!s_WarnedBothExist)
                {
                    s_WarnedBothExist = true;
                    Debug.LogWarning($"[InGameConsole] Old console settings '{legacyPath}' is not used (settings are now '{newPath}'), " +
                                     "but being under Resources it is still included in every build. Delete it.");
                }
                return false;
            }

            InGameConsoleSettingsMenu.EnsureFolder(newPath.Substring(0, newPath.LastIndexOf('/')));
            string error = AssetDatabase.MoveAsset(legacyPath, newPath);
            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogWarning($"[InGameConsole] Could not move console settings '{legacyPath}' to '{newPath}': {error}");
                return false;
            }

            InGameConsoleSettings.ReloadInstance();
            Debug.Log($"[InGameConsole] Moved console settings out of Resources: '{legacyPath}' -> '{newPath}' " +
                      "(Resources assets are included in every build; the console now adds its settings only to USE_HLOG builds).");
            return true;
        }
    }
}
#endif
