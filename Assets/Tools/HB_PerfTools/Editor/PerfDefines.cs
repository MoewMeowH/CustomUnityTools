using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Compilation;

namespace HB.Perf.Editor
{
    /// <summary>
    /// HB_PERF 심볼 관리. 콘솔(HB_InGameConsole)이 UPM 패키지가 아니라 Assets 안에 있으면 versionDefines가 걸리지 않으므로
    /// HB_PERF를 켜고 끌 때 HB_PERF_HAS_HLOG도 같이 넣고 뺀다 (HB_Cheat의 HB_CHEAT_HAS_CONSOLE과 같은 방식).
    /// </summary>
    internal static class PerfDefines
    {
        public const string CoreDefine = "HB_PERF";
        public const string HLogDefine = "HB_PERF_HAS_HLOG";
        public const string ReleaseDefine = "LIVE";
        private const string ConsoleAssemblyName = "HB.InGameConsole";
        private const string ConsolePackageName = "com.hb.ingameconsole";

        private static readonly NamedBuildTarget[] s_Targets =
        {
            NamedBuildTarget.Standalone,
            NamedBuildTarget.Android,
            NamedBuildTarget.iOS
        };

        /// <summary>Standalone · Android · iOS + 현재 활성 플랫폼이 그 밖이면 그것도 (에디터 컴파일은 활성 플랫폼 심볼을 쓴다)</summary>
        public static List<NamedBuildTarget> GetTargets()
        {
            var targets = new List<NamedBuildTarget>(s_Targets);
            var active = GetActiveTarget();
            if (!targets.Contains(active)) targets.Add(active);
            return targets;
        }

        /// <summary>현재 활성 플랫폼 (Dedicated Server는 Standalone 그룹이지만 Server 심볼)</summary>
        public static NamedBuildTarget GetActiveTarget() => TargetFor(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));

        public static NamedBuildTarget TargetFor(BuildTargetGroup group) =>
            TargetFor(group, EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server);

        public static NamedBuildTarget TargetFor(BuildTargetGroup group, bool server) =>
            group == BuildTargetGroup.Standalone && server ? NamedBuildTarget.Server : NamedBuildTarget.FromBuildTargetGroup(group);

        public static HashSet<string> GetDefines(NamedBuildTarget target)
        {
            PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
            return new HashSet<string>(defines, StringComparer.Ordinal);
        }

        /// <summary>플랫폼 심볼 + 활성 Build Profile 심볼 (빌드의 유효 심볼).</summary>
        public static HashSet<string> GetEffectiveDefines(NamedBuildTarget target)
        {
            var all = GetDefines(target);
            var profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null && profile.scriptingDefines != null) all.UnionWith(profile.scriptingDefines);
            return all;
        }

        public static bool IsEnabled(NamedBuildTarget target) => GetDefines(target).Contains(CoreDefine);

        /// <summary>활성 Build Profile에 HB_PERF가 있으면 플랫폼 줄을 꺼도 켜진 채로 빌드된다 — 창에 알린다.</summary>
        public static bool ActiveProfileHasCore()
        {
            var profile = BuildProfile.GetActiveBuildProfile();
            return profile != null && profile.scriptingDefines != null && Array.IndexOf(profile.scriptingDefines, CoreDefine) >= 0;
        }

        public static void SetEnabled(NamedBuildTarget target, bool enabled)
        {
            var defines = GetDefines(target);
            if (enabled)
            {
                defines.Add(CoreDefine);
                if (NeedsManualHLogDefine()) defines.Add(HLogDefine);
            }
            else
            {
                defines.Remove(CoreDefine);
                defines.Remove(HLogDefine);
            }
            PlayerSettings.SetScriptingDefineSymbols(target, defines.OrderBy(d => d, StringComparer.Ordinal).ToArray());
            UnityEngine.Debug.Log($"[HBPerf] {target.TargetName}: {CoreDefine} {(enabled ? "ON" : "OFF")}");
        }

        /// <summary>콘솔 어셈블리가 있지만 UPM 패키지가 아니라서 versionDefines로 감지되지 않는 경우</summary>
        public static bool NeedsManualHLogDefine()
        {
            bool hasConsoleAssembly = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(ConsoleAssemblyName) != null;
            if (!hasConsoleAssembly) return false;
            return UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/" + ConsolePackageName) == null;
        }
    }
}
