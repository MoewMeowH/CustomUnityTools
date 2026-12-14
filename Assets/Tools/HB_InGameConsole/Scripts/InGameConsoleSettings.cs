#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif
using UnityEngine;
using UnityEngine.UIElements;

namespace InGameConsoleSystem
{
    public enum ConsoleInitMode
    {
        AutoOnGameStart = 0,
        Manual = 1
    }

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    public class InGameConsoleSettings : ScriptableObject
    {
        /// <summary>
        /// 설정 원본 (사용 프로젝트). Resources 밖이라 빌드에 그냥 들어가지 않는다 (Editor 폴더).
        /// USE_HLOG가 켜진 빌드에서만 빌드 처리기가 임시 Resources 사본(<see cref="ResourcesName"/>)을 만들어 넣는다.
        /// 패키지는 UPM으로 설치되면 읽기 전용이라 사용자 설정은 프로젝트에 둔다.
        /// </summary>
        public const string EditorAssetPath = "Assets/Editor/HBInGameConsole/HB_InGameConsoleSettings.asset";
        /// <summary>빌드에 넣는 사본의 Resources 이름 (플레이어가 읽음)</summary>
        public const string ResourcesName = "HB_InGameConsoleSettings";
        /// <summary>1.3 이하의 위치. 에디터가 열리거나 빌드할 때 <see cref="EditorAssetPath"/>로 옮긴다</summary>
        public const string LegacyAssetPath = "Assets/Resources/HB_InGameConsoleUserSettings.asset";
        /// <summary>빌드 처리기의 임시 폴더 (빌드 중에만 있음). 에디터 빌드 처리기도 이 값을 쓴다</summary>
        internal const string BuildTempRoot = "Assets/HBInGameConsoleBuildTemp";

        [System.Obsolete("설정은 Resources 밖 EditorAssetPath로 옮겼습니다. EditorAssetPath를 쓰세요.")]
        public const string UserAssetPath = EditorAssetPath;

        [System.Obsolete("설정은 Resources로 읽지 않습니다 (빌드 사본 이름은 ResourcesName).")]
        public const string UserResourcePath = "HB_InGameConsoleUserSettings";

        private static InGameConsoleSettings s_Instance;

#if UNITY_EDITOR
        // 모든 Unity 버전에서 플레이 진입마다 다시 읽는다 (도메인 리로드를 꺼도 · 6.5+ NoAutoStaticsCleanup이어도 같은 수명).
        // 에디트 모드에서 설정 에셋을 새로 만들거나 바꾼 것이 다음 플레이에 반영되게
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticsOnPlayStart()
        {
            s_Instance = null;
        }
#endif

        [Header("Initialization")]
        [SerializeField] private ConsoleInitMode initMode = ConsoleInitMode.AutoOnGameStart;
        [SerializeField] private bool dontDestroyOnLoad = true;

        [Header("UI")]
        [SerializeField] private bool autoCreateUI = true;
        [SerializeField] private bool showFpsGraph = true;
        [Tooltip("맨 아래를 보고 있을 때 새 로그를 따라 자동으로 스크롤합니다. 위로 스크롤하면 멈추고, 다시 맨 아래로 내리면 이어서 따라갑니다.")]
        [SerializeField] private bool autoScroll = true;
        [Tooltip("콘솔 크기 배수 (0.5~2). 패키지 기본 패널 설정을 쓸 때만 적용됩니다. 인게임 Settings 탭에서 바꾸면 그 값(PlayerPrefs)이 우선합니다.")]
        [Range(0.5f, 2f)]
        [SerializeField] private float uiScale = 1f;

        [Header("Logs")]
        [Tooltip("보관하는 로그 최대 개수 (100~20000). 넘치면 가장 오래된 Info · Warning부터 버리고, 모두 에러일 때만 가장 오래된 에러를 버립니다. 인게임 콘솔 목록도 같은 개수를 보관합니다. 개발 빌드는 로그마다 스택 문자열이 있어 많을수록 메모리를 더 씁니다.")]
        [Range(HLogCore.MinMaxLogCount, HLogCore.MaxMaxLogCount)]
        [SerializeField] private int maxLogCount = HLogCore.DefaultMaxLogCount;

        [Header("UI Assets")]
        [Tooltip("콘솔 UXML. 비우면 패키지 기본값")]
        [SerializeField] private VisualTreeAsset consoleVisualTree;
        [Tooltip("콘솔 USS. 비우면 패키지 기본값")]
        [SerializeField] private StyleSheet consoleStyleSheet;
        [Tooltip("패널 설정에 테마가 비어 있을 때 채울 테마. 비우면 패키지 기본값")]
        [SerializeField] private ThemeStyleSheet themeStyleSheet;
        [SerializeField] private PanelSettings panelSettings;

        public ConsoleInitMode InitMode
        {
            get => initMode;
            set => initMode = value;
        }

        public bool PersistAcrossScenes
        {
            get => dontDestroyOnLoad;
            set => dontDestroyOnLoad = value;
        }

        public bool AutoCreateUI
        {
            get => autoCreateUI;
            set => autoCreateUI = value;
        }

        public bool ShowFpsGraph
        {
            get => showFpsGraph;
            set => showFpsGraph = value;
        }

        public bool AutoScroll
        {
            get => autoScroll;
            set => autoScroll = value;
        }

        public float UiScale
        {
            get => uiScale;
            set => uiScale = value;
        }

        public int MaxLogCount
        {
            get => maxLogCount;
            set => maxLogCount = value;
        }

        public VisualTreeAsset ConsoleVisualTree
        {
            get => consoleVisualTree;
            set => consoleVisualTree = value;
        }

        public StyleSheet ConsoleStyleSheet
        {
            get => consoleStyleSheet;
            set => consoleStyleSheet = value;
        }

        public ThemeStyleSheet ThemeStyleSheet
        {
            get => themeStyleSheet;
            set => themeStyleSheet = value;
        }

        public PanelSettings PanelSettings
        {
            get => panelSettings;
            set => panelSettings = value;
        }

        public static InGameConsoleSettings Instance
        {
            get
            {
                if (s_Instance == null)
                {
#if UNITY_EDITOR
                    // 에디터 Play Mode: Resources 사본은 빌드 중에만 있다. 원본을 바로 읽는다
                    s_Instance = UnityEditor.AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(EditorAssetPath);
                    if (s_Instance == null)
                    {
                        WarnMisplacedSettingsOnce();
                    }
#else
                    s_Instance = Resources.Load<InGameConsoleSettings>(ResourcesName);
#endif
                    if (s_Instance == null)
                    {
                        // 설정이 없으면 코드 기본값 (패키지에 .asset을 두지 않음: 상위 Unity 버전 직렬화 호환 문제).
                        // UXML · USS · 테마는 에디터에서는 패키지 기본값을 찾아 쓰고, 빌드에서는 빌드 처리기가 사본에 채운다
                        s_Instance = CreateInstance<InGameConsoleSettings>();
                        s_Instance.name = "InGameConsoleSettings";
                    }
                }
                return s_Instance;
            }
        }

        // 패키지 기본 UI 에셋 (UI 폴더). 런타임은 설정의 직렬화 참조로만 읽고, 이 GUID는 에디터에서만 쓴다
        internal const string DefaultVisualTreeGuid = "9d2ac7e01bc143b4af6183952912f762";
        internal const string DefaultStyleSheetGuid = "74617df47f024b6c958bdb5ab6e704d2";
        internal const string DefaultThemeGuid = "e1a0c8423f5b4976a479d20c78a3e901";

#if UNITY_EDITOR
        internal static T LoadPackageDefault<T>(string guid) where T : Object
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
        }

        /// <summary>비어 있는 UXML · USS · 테마 참조를 패키지 기본값으로 채운다 (빌드 사본에 쓴다). 바꾼 것이 있으면 true</summary>
        internal bool FillPackageDefaults()
        {
            bool changed = false;
            if (consoleVisualTree == null) { consoleVisualTree = LoadPackageDefault<VisualTreeAsset>(DefaultVisualTreeGuid); changed |= consoleVisualTree != null; }
            if (consoleStyleSheet == null) { consoleStyleSheet = LoadPackageDefault<StyleSheet>(DefaultStyleSheetGuid); changed |= consoleStyleSheet != null; }
            if (themeStyleSheet == null) { themeStyleSheet = LoadPackageDefault<ThemeStyleSheet>(DefaultThemeGuid); changed |= themeStyleSheet != null; }
            return changed;
        }

        internal bool HasAllUiAssets => consoleVisualTree != null && consoleStyleSheet != null && themeStyleSheet != null;

        private static bool s_WarnedMisplaced;

        private static void WarnMisplacedSettingsOnce()
        {
            if (s_WarnedMisplaced) return;
            s_WarnedMisplaced = true;

            string[] guids = UnityEditor.AssetDatabase.FindAssets("t:InGameConsoleSettings");
            if (guids == null) return;
            foreach (string guid in guids)
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                // 빌드 중 임시 사본 · 옛 위치(곧 옮겨짐)는 알리지 않는다
                if (path.StartsWith(BuildTempRoot + "/", System.StringComparison.Ordinal) || path == LegacyAssetPath) continue;
                Debug.LogWarning($"[InGameConsole] 설정 에셋 '{path}'은(는) 읽는 위치가 아니라 사용하지 않습니다. " +
                                 $"'{EditorAssetPath}'로 옮기세요 (Tools > HB > In-Game Console > Settings).");
                return;
            }
        }
#endif

        /// <summary>
        /// 캐시된 설정을 버리고 다음 접근 시 다시 로드합니다. (사용자 설정 에셋을 새로 만든 뒤 호출)
        /// </summary>
        public static void ReloadInstance()
        {
            s_Instance = null;
        }
    }
}
