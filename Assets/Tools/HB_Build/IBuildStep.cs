using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 빌드 파이프라인 전반에서 공유되는 데이터 컨텍스트입니다.
    /// </summary>
    public class BuildContext
    {
        public BuildTarget Target { get; set; }
        public BuildTargetGroup TargetGroup { get; set; }
        public EBuildType BuildType { get; set; }
        public string Version { get; set; } = "1.0.0";
        /// <summary> Android versionCode / iOS buildNumber. 모바일 빌드에서는 비어 있으면 실패 (기본값으로 채우지 않음) </summary>
        public string VersionCode { get; set; } = string.Empty;
        public bool IsDevBuild { get; set; }
        public bool IsDeepProfile { get; set; }
        public bool IsCleanBuild { get; set; }
        public bool IsAab { get; set; }
        public bool ZipPackage { get; set; }
        /// <summary> Android 크래시 심볼 수준 (PreBuildStep_AndroidSymbols). 프로필 값, 코드로 만든 컨텍스트는 프로젝트 설정 그대로 </summary>
        public EAndroidSymbolLevel AndroidSymbolLevel { get; set; } = EAndroidSymbolLevel.ProjectSetting;
        /// <summary> Development Build면 플레이어가 에디터 Profiler에 자동 연결 </summary>
        public bool AutoConnectProfiler { get; set; }
        /// <summary> 출력 폴더 BuildOutput/&lt;Target&gt; (프로젝트 루트 기준). 로컬 · Jenkins 모두 같고 바꿀 수 없다 </summary>
        public string OutputPath => BuildHelper.GetOutputPath(Target);
        /// <summary> 산출물 이름의 소스 칸: 커밋 짧은 해시(커밋 안 한 변경이 있으면 -dirty, git이 없으면 nogit). 빌드 시작 때 채운다 </summary>
        public string SourceRevision { get; set; }
        /// <summary> Jenkins 빌드면 BUILD_NUMBER(없으면 빈 문자열), 아니면 null. 빌드 시작 때 채운다 </summary>
        public string JenkinsBuildNumber { get; set; }
        public List<string> Scenes { get; set; } = new List<string>();
        public BuildPlayerOptions PlayerOptions;
        public BuildReport Report { get; set; }

        /// <summary>
        /// 이번 빌드에서 제외할 스텝 ID 목록 (프로필 에셋의 DisabledStepIds)
        /// </summary>
        public HashSet<string> DisabledStepIds { get; } = new HashSet<string>();

        /// <summary>
        /// LIVE인데 Development Build가 켜진 빌드 (라이브 환경 프로파일링 · 로그 확인용으로 허용하되 눈에 띄게 표시)
        /// </summary>
        public bool IsLiveDevBuild => BuildType == EBuildType.LIVE && IsDevBuild;

        /// <summary>
        /// LIVE 빌드에 넣을 툴 (프로필의 Live Tool 목록, 툴 심볼 표의 ToolId). LIVE가 아니면 쓰지 않는다
        /// </summary>
        public HashSet<string> LiveToolIds { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// LIVE인데 진단 툴(Live Tool 목록)이 들어가는 빌드. 막지 않되 산출물 이름 _DIAG · 경고로 눈에 띄게 남긴다
        /// </summary>
        public bool IsLiveToolBuild => BuildType == EBuildType.LIVE && LiveToolIds.Count > 0;

        /// <summary> 툴 심볼 표 상태 (빌드 시작 검사가 채운다. 외부 스텝이 바꾸지 못하게 internal) </summary>
        internal ToolDefineBuildState ToolDefines { get; set; }

        /// <summary> 프로필의 빌드 플래그 값 (ToBuildContext가 채운다) </summary>
        internal List<HBBuildProfile.BuildFlagValue> ProfileFlagValues { get; } = new List<HBBuildProfile.BuildFlagValue>();
        /// <summary> CLI -buildFlags 덮어쓰기 (없으면 null) </summary>
        internal Dictionary<string, bool> FlagOverrides { get; set; }
        /// <summary> 빌드 플래그 상태 (빌드 시작 검사가 채운다) </summary>
        internal BuildFlagBuildState BuildFlags { get; set; }
        private Dictionary<string, bool> m_PreviewFlags;

        /// <summary>
        /// 이번 빌드의 플래그 값 (정의 이름 → 값, 대소문자 무시). 빌드 시작 검사 뒤에는 CLI 덮어쓰기까지 반영한 값이고,
        /// 그 전(창 미리보기의 IsActive 등)에는 프로필 값이다. 스텝이 바꿀 수 없다 (심볼과 어긋나지 않게)
        /// </summary>
        public IReadOnlyDictionary<string, bool> Flags
        {
            get
            {
                if (BuildFlags != null) return BuildFlags.Values;
                return m_PreviewFlags ??= BuildFlagBuildValidation.PreviewValues(ProfileFlagValues);
            }
        }

        /// <summary> 플래그 값. 정의에 없는 이름이면 예외 (오타가 조용히 false가 되지 않게) </summary>
        public bool GetFlag(string name)
        {
            if (name != null && Flags.TryGetValue(name.Trim(), out bool value))
                return value;
            throw new KeyNotFoundException($"Build flag '{name}' is not defined in the build flag settings (defined: {string.Join(", ", Flags.Keys)}).");
        }

        private readonly List<(string Name, Action Restore)> m_Restores = new List<(string, Action)>();
        private bool m_RestoresDone;

        /// <summary>
        /// 스텝이 바꾼 설정을 되돌리는 동작을 등록한다. 빌드가 성공하든 실패하든 빌드 끝에(PlayerSettings 복원 전) 등록의 역순으로 실행한다.
        /// 되돌리기가 실패하면 성공한 빌드는 실패로, 이미 실패한 빌드는 경고로 남는다.
        /// </summary>
        public void RegisterRestore(string name, Action restore)
        {
            if (restore == null) throw new ArgumentNullException(nameof(restore));
            if (m_RestoresDone) throw new InvalidOperationException($"RegisterRestore('{name}') was called after the build finished restoring settings.");
            m_Restores.Add((string.IsNullOrWhiteSpace(name) ? "(unnamed)" : name, restore));
        }

        /// <summary> 등록한 되돌리기를 역순으로 모두 실행한다 (하나가 실패해도 나머지 실행). 실패가 있으면 메시지, 없으면 null </summary>
        internal string RunRegisteredRestores()
        {
            m_RestoresDone = true;
            var errors = new List<string>();
            for (int i = m_Restores.Count - 1; i >= 0; i--)
            {
                var (name, restore) = m_Restores[i];
                try
                {
                    restore();
                    BuildHelper.Log($"[Pipeline] Restored: {name}");
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    errors.Add($"{name}: {ex.GetType().Name}: {ex.Message}");
                }
            }
            m_Restores.Clear();
            return errors.Count > 0 ? $"Failed to run {errors.Count} registered restore(s):\n  {string.Join("\n  ", errors)}" : null;
        }

        /// <summary>
        /// 빌드를 막지는 않지만 사람이 확인해야 할 경고. 빌드가 끝나면 BuildOutput/HB_BUILD_WARNINGS.txt로 남는다 (Jenkins는 UNSTABLE 처리)
        /// </summary>
        public List<string> Warnings { get; } = new List<string>();

        public void AddWarning(string message)
        {
            Warnings.Add(message);
            BuildHelper.LogWarning(message);
        }

        /// <summary>
        /// 빌드 결과물 경로를 계산합니다.
        /// Windows는 버전별 하위 폴더에 실행 파일과 데이터 폴더를 모으고, Android는 단일 파일, iOS는 Xcode 프로젝트 폴더입니다.
        /// 이름 규칙은 BuildHelper.ComposeArtifactName (LIVE + Development는 _DEVBUILD, LIVE + 진단 툴은 _DIAG, 커밋 해시, Jenkins 표시).
        /// </summary>
        public string GetLocationPathName()
        {
            string outDir = BuildHelper.ResolveProjectRelativePath(OutputPath);
            string baseName = BuildHelper.ComposeArtifactName(Application.productName, Version, VersionCode, BuildType,
                IsLiveDevBuild, IsLiveToolBuild, SourceRevision, JenkinsBuildNumber);
            return Target switch
            {
                BuildTarget.Android => Path.Combine(outDir, baseName + (IsAab ? ".aab" : ".apk")),
                BuildTarget.StandaloneWindows or BuildTarget.StandaloneWindows64 => Path.Combine(outDir, baseName, baseName + ".exe"),
                _ => Path.Combine(outDir, baseName)
            };
        }

        /// <summary>
        /// 현재 컨텍스트 값(씬, 경로, 개발 빌드 옵션 등)으로 PlayerOptions를 다시 구성합니다.
        /// 컨텍스트 값을 바꾼 뒤에는 반드시 호출해야 실제 빌드 옵션에 반영됩니다.
        /// </summary>
        public void RebuildPlayerOptions()
        {
            PlayerOptions = new BuildPlayerOptions
            {
                scenes = Scenes.ToArray(),
                target = Target,
                targetGroup = TargetGroup,
                locationPathName = GetLocationPathName(),
                options = BuildOptions.CompressWithLz4HC
            };

            if (IsDevBuild)
            {
                PlayerOptions.options |= BuildOptions.Development;
                if (IsDeepProfile)
                    PlayerOptions.options |= BuildOptions.EnableDeepProfilingSupport;
                // BuildPipeline.BuildPlayer는 EditorUserBuildSettings.connectProfiler가 아니라 이 옵션을 따른다
                if (AutoConnectProfiler)
                    PlayerOptions.options |= BuildOptions.ConnectWithProfiler;
            }

            if (IsCleanBuild)
                PlayerOptions.options |= BuildOptions.CleanBuildCache;
        }

        /// <summary>
        /// 프로젝트 전용 커스텀 스텝들이 자유롭게 데이터를 주고받을 수 있는 확장 딕셔너리
        /// </summary>
        public Dictionary<string, object> CustomData { get; } = new Dictionary<string, object>();

        public void SetCustomData<T>(string key, T value) => CustomData[key] = value;

        public T GetCustomData<T>(string key, T defaultValue = default)
        {
            if (CustomData.TryGetValue(key, out var val) && val is T typedVal)
                return typedVal;
            return defaultValue;
        }
    }

    /// <summary>
    /// Unity BuildPipeline.BuildPlayer 실행 직전에 호출되는 사전 빌드 스텝 인터페이스입니다.
    /// </summary>
    public interface IPreBuildStep
    {
        /// <summary> 스텝 고유 식별자 (체크박스 On/Off 저장용) </summary>
        string StepId => GetType().FullName;

        /// <summary> 실행 우선순위 (낮을수록 먼저 실행) </summary>
        int ExecutionOrder { get; }

        /// <summary> 에디터 UI에 표시될 설명 </summary>
        string StepName { get; }

        /// <summary> 현재 빌드 대상(플랫폼, 옵션 등)에 활성화할지 여부 </summary>
        bool IsActive(BuildContext context) => true;

        /// <summary> 사전 빌드 설정 로직 실행 </summary>
        void OnPreBuild(BuildContext context);
    }

    /// <summary>
    /// Unity BuildPipeline.BuildPlayer 실행 완료 후 호출되는 사후 빌드 스텝 인터페이스입니다.
    /// </summary>
    public interface IPostBuildStep
    {
        /// <summary> 스텝 고유 식별자 (체크박스 On/Off 저장용) </summary>
        string StepId => GetType().FullName;

        /// <summary> 실행 우선순위 (낮을수록 먼저 실행) </summary>
        int ExecutionOrder { get; }

        /// <summary> 에디터 UI에 표시될 설명 </summary>
        string StepName { get; }

        /// <summary> 현재 빌드 대상(플랫폼, 옵션 등)에 활성화할지 여부 </summary>
        bool IsActive(BuildContext context) => true;

        /// <summary> 사후 빌드 로직 실행 </summary>
        void OnPostBuild(BuildContext context);
    }
}
