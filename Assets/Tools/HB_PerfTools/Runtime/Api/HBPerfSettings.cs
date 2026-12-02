using UnityEngine;

namespace HB.Perf
{
    /// <summary>원격 명령 소켓을 여는 빌드.</summary>
    public enum RemoteCommandMode
    {
        Off,
        /// <summary>Development 빌드만 (QA 릴리즈 빌드에서는 열지 않음)</summary>
        DevelopmentBuildsOnly,
        /// <summary>QA 릴리즈 빌드에서도 연다</summary>
        AllBuilds
    }

    /// <summary>
    /// 녹화 설정. 원본은 소비 프로젝트 <see cref="EditorAssetPath"/> (Editor 폴더라 빌드에 안 들어감).
    /// HB_PERF가 켜진 빌드에서만 빌드 처리기가 임시 Resources 사본을 만들어 넣는다. 에셋이 없으면 코드 기본값.
    /// HB_PERF가 꺼져도 이 타입은 남는다 (에셋이 Missing Script가 되지 않게).
    /// </summary>
    public sealed class HBPerfSettings : ScriptableObject
    {
        public const string EditorAssetPath = "Assets/Editor/HBPerfTools/HBPerfSettings.asset";
        public const string ResourcesName = "HBPerfSettings";

        [Header("Recording")]
        [Tooltip("에디터 Play Mode에서도 녹화한다 (기본 끔)")]
        public bool RecordInEditorPlayMode = false;

        [Header("Hitch")]
        [Tooltip("이 값(ms)을 넘으면 늘 히치")]
        public float HitchAbsoluteMs = 50f;
        [Tooltip("최근 120프레임 중앙값의 이 배수를 넘으면 히치")]
        public float HitchMultiplier = 2f;
        [Tooltip("메모리에 전 해상도로 두는 최근 시간(초)")]
        public float RingSeconds = 60f;
        [Tooltip("링 · 스냅샷 칸 크기를 잡는 예상 최대 FPS")]
        public int ExpectedMaxFps = 120;
        public float HitchPreSeconds = 5f;
        public float HitchPostSeconds = 3f;
        public float HitchMaxChunkSeconds = 30f;

        [Header("Screenshot")]
        public bool CaptureHitchScreenshot = true;
        public int ScreenshotLongEdge = 480;
        public float ScreenshotCooldownSeconds = 3f;
        public int MaxScreenshotsPerSession = 30;

        [Header("Census (stage 3)")]
        public bool AutoCensusOnSceneChange = true;
        public float CensusDelaySeconds = 3f;
        public bool CensusGcCollectBefore = false;
        public int CensusTopKPerType = 200;
        public string[] CensusTrackedTypes =
        {
            "Texture2D", "RenderTexture", "Mesh", "AudioClip", "Material", "Shader", "AnimationClip", "AssetBundle"
        };

        [Header("Integrations")]
        public bool RecordHLogWarningsAndErrors = true;
        public bool ExportAndroidTrace = true;

        [Header("Storage")]
        public int MaxSessions = 20;
        public int MaxStorageMB = 200;

        [Header("Remote (PC)")]
        [Tooltip("PC(adb forward)에서 저장 · 인구 조사 · 메모리 스냅샷 명령을 받고, 1초 요약을 logcat에도 쓴다. Android 플레이어에서만 연다 (LIVE 빌드에서는 꺼짐)")]
        public RemoteCommandMode RemoteCommands = RemoteCommandMode.DevelopmentBuildsOnly;
        [Tooltip("기기 127.0.0.1 포트. Unity 에디터 · 플레이어 연결이 쓰는 34999는 피한다")]
        public int RemotePort = 34990;

        /// <summary>
        /// 녹화 시작 때 한 번 읽는다 (메인 스레드). 에디터는 원본을, 플레이어는 Resources 사본을 읽고 없으면 코드 기본값.
        /// </summary>
        internal static HBPerfSettings LoadForSession()
        {
            HBPerfSettings loaded;
#if UNITY_EDITOR
            // 에디터 Play Mode: Resources 사본은 빌드 중에만 있다. 원본을 같은 경로 규칙으로 바로 읽는다
            loaded = UnityEditor.AssetDatabase.LoadAssetAtPath<HBPerfSettings>(EditorAssetPath);
#else
            loaded = Resources.Load<HBPerfSettings>(ResourcesName);
#endif
            return loaded != null ? loaded : CreateDefault();
        }

        /// <summary>에셋이 없어 코드 기본값으로 만든 임시 객체 — 만든 쪽이 Destroy한다.</summary>
        internal bool IsTransientDefault { get; private set; }

        internal static HBPerfSettings CreateDefault()
        {
            var settings = CreateInstance<HBPerfSettings>();
            settings.hideFlags = HideFlags.HideAndDontSave;
            settings.IsTransientDefault = true;
            return settings;
        }
    }
}
