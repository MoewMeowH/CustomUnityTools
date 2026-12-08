using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>
    /// 빌드 처리. 대상 빌드의 유효 심볼(플랫폼 + 활성 Build Profile)에 HB_PERF가 있을 때만 설정 원본을 임시 Resources 폴더에 복제해
    /// 빌드에 넣고, 빌드가 끝나면(성공 · 실패) 지운다. PlayerSettings(preloadedAssets)는 건드리지 않는다.
    /// HB_PERF와 LIVE가 둘 다 있으면 경고 한 번 (빌드는 막지 않음) + 빌드 사본의 원격 명령(RemoteCommands)을 끈다.
    /// Development가 아닌 것만으로는 경고하지 않는다 (QA 릴리즈가 정상 사용).
    /// LIVE를 심볼로 표시하지 않는 팀은 경고가 뜨지 않는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal sealed class PerfBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public const string TempRoot = "Assets/HBPerfToolsBuildTemp";
        public const string TempResources = TempRoot + "/Resources";
        public const string TempAssetPath = TempResources + "/" + HBPerfSettings.ResourcesName + ".asset";

        private static bool s_CleanupScheduled;

        // 다른 빌드 단계가 심볼을 바꾼 뒤에 판단하도록 늦게 (HLog 릴리즈 검사와 같은 순서)
        public int callbackOrder => 10000;

        internal struct Decision
        {
            public bool IncludeSettings;
            public bool WarnLive;
        }

        internal static Decision Decide(ICollection<string> effectiveDefines)
        {
            bool perf = effectiveDefines.Contains(PerfDefines.CoreDefine);
            return new Decision
            {
                IncludeSettings = perf,
                WarnLive = perf && effectiveDefines.Contains(PerfDefines.ReleaseDefine)
            };
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            // Dedicated Server는 이번 빌드의 서브타깃으로 판정한다 (에디터의 현재 설정이 아니라).
            // GetSubtarget은 Standalone이 아닌 플랫폼(Android 등)에서 ArgumentException을 던지므로 Standalone일 때만 묻는다
            bool server = report.summary.platformGroup == BuildTargetGroup.Standalone
                          && report.summary.GetSubtarget<StandaloneBuildSubtarget>() == StandaloneBuildSubtarget.Server;
            var target = PerfDefines.TargetFor(report.summary.platformGroup, server);
            var decision = Decide(PerfDefines.GetEffectiveDefines(target));

            if (decision.WarnLive)
            {
                Debug.LogWarning($"[HBPerf] {PerfDefines.CoreDefine} is ON in a {PerfDefines.ReleaseDefine} build: the performance recorder is compiled into this build. " +
                                 $"Remove {PerfDefines.CoreDefine} for release (HB_Build 1.2.0+: it is on only when the profile's Live Tool list includes it (or the LIVE DefineContainer entry has it)). " +
                                 "Remote commands are turned off in this build.");
            }

            if (!decision.IncludeSettings) return;
            if (CreateBuildCopy(decision.WarnLive)) ScheduleCleanupAfterBuild();
        }

        public void OnPostprocessBuild(BuildReport report) => DeleteBuildCopy();

        /// <summary>
        /// 원본이 있으면 임시 Resources 사본을 만든다. 원본이 없으면 만들지 않는다 (플레이어는 코드 기본값 — 원격은 Development 빌드만).
        /// remoteOff면 사본의 RemoteCommands를 Off로 바꾼다 (출시 빌드에서 QA용 AllBuilds가 그대로 나가지 않게).
        /// </summary>
        internal static bool CreateBuildCopy(bool remoteOff = false)
        {
            if (AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath) == null) return false;
            DeleteBuildCopy();
            PerfSettingsWindow.EnsureFolder(TempResources);
            if (!AssetDatabase.CopyAsset(HBPerfSettings.EditorAssetPath, TempAssetPath))
            {
                Debug.LogWarning("[HBPerf] Failed to copy settings into the build. The player will use default settings.");
                return false;
            }
            if (remoteOff)
            {
                var copy = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(TempAssetPath);
                copy.RemoteCommands = RemoteCommandMode.Off;
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssetIfDirty(copy);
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

        /// <summary>빠뜨린 경우를 위해 에디터 시작 때 빌드 중이 아니면 남은 임시 폴더를 지운다.</summary>
        [InitializeOnLoadMethod]
        private static void CleanupOnLoad()
        {
            if (BuildPipeline.isBuildingPlayer) return;
            if (!AssetDatabase.IsValidFolder(TempRoot) && !Directory.Exists(TempRoot)) return;
            EditorApplication.delayCall += () =>
            {
                if (!BuildPipeline.isBuildingPlayer) DeleteBuildCopy();
            };
        }
    }
}
