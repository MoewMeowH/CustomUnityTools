using System;
using UnityEditor;
using UnityEditor.Compilation;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Cheat.Editor
{
    /// <summary>
    /// HB_Build 1.2.0+ 툴 심볼 표 연동 창구. 이 어셈블리는 HB_Build를 참조하지 않는다 —
    /// 통합 어셈블리(HB.Cheat.BuildIntegration.Editor, HB_Build 1.2.0+ UPM일 때만 컴파일)가 대리자를 채운다.
    /// (static은 도메인 리로드에서만 초기화. 통합 어셈블리가 리로드마다 다시 채운다)
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class CheatBuildToolDefinesLink
    {
        private const string BuildManagerAssembly = "HB.CustomBuild.Editor";
        private const string BuildManagerMenu = "Tools/HB/Custom Build Manager";

        /// <summary>Build Manager를 열고 툴 심볼 절로 옮긴다. null이면 HB_Build가 없거나 1.2.0 미만 · Assets 배치</summary>
        internal static Action OpenToolDefines;
        /// <summary>툴 심볼 표가 등록돼 있고 유효한지</summary>
        internal static Func<bool> IsTableRegistered;
        internal static bool IsLinked => OpenToolDefines != null;

        // 어셈블리 구성은 도메인 리로드 전에는 안 바뀌므로 한 번만 묻는다
        private static bool? s_HasBuildManager;
        internal static bool HasBuildManager => s_HasBuildManager ??=
            CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(BuildManagerAssembly) != null;

        /// <summary>창이 OnEnable · OnFocus · OnProjectChange에서 부르고 결과를 필드에 둔다 (매 그리기마다 묻지 않음)</summary>
        internal static bool QueryTableRegistered() => IsTableRegistered != null && IsTableRegistered();

        /// <summary>툴 창의 빌드 심볼 안내. HB_Build가 없으면 그리지 않는다</summary>
        internal static void DrawNotice(bool tableRegistered)
        {
            if (IsLinked)
            {
                EditorGUILayout.HelpBox(tableRegistered
                        ? "빌드 심볼은 Build Manager의 툴 심볼 표가 정합니다 (위 토글은 에디터 · Player Settings용). 표에서 켠 칸도 Development Build가 아니면 Release Guard에 걸립니다."
                        : "툴 심볼 표가 등록되지 않아 빌드 심볼은 DefineContainer · Player Settings가 정합니다. 표를 쓰려면 Build Manager에서 등록하세요.",
                    MessageType.Info);
                if (UnityEngine.GUILayout.Button("툴 심볼 표 열기")) OpenToolDefines();
            }
            else if (HasBuildManager)
            {
                EditorGUILayout.HelpBox(
                    "HB_Build가 1.2.0 미만이거나 Assets 안에 있어 툴 심볼 표와 연동되지 않습니다. 빌드 심볼은 DefineContainer · Player Settings가 정합니다.",
                    MessageType.Info);
                if (UnityEngine.GUILayout.Button("Build Manager 열기")) EditorApplication.ExecuteMenuItem(BuildManagerMenu);
            }
        }
    }
}
