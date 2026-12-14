using System;
using System.Collections.Generic;
using InGameConsoleSystem;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// UI Toolkit 기반 인게임 콘솔 UI 및 성능 모니터링 컨트롤러입니다.
/// Unity 6+ 권장 사양인 PanelRenderer(또는 하위 호환 UIDocument) 컴포넌트와 연동되어 동작하며,
/// 실시간 Watch, 동적 태그 필터, 검색/제외 필터, 스택트레이스 정제 기능을 지원합니다.
/// </summary>
public class HB_InGameConsoleUI : MonoBehaviour
{
    private enum LogFilter
    {
        All,
        Info,
        Warning,
        Error
    }

    private enum ConsoleViewMode
    {
        Logs,
        Watch,
        Settings,
        External
    }

#pragma warning disable 0414 // USE_HLOG가 없으면 일부 직렬화 필드를 쓰지 않는다 (씬·프리팹 직렬화 호환을 위해 유지)
    [Header("UI Toolkit")]
    [Tooltip("비워둘 경우 PanelRenderer/UIDocument의 VisualTreeAsset 또는 InGameConsoleSettings 설정을 자동으로 사용합니다.")]
    [SerializeField] private VisualTreeAsset consoleVisualTree;
    [SerializeField] private bool dontDestroyOnLoad = true;

    [Header("Performance Monitor")]
    [SerializeField] private bool showFpsGraph = true;

    [Header("Log List")]
    [Tooltip("맨 아래를 보고 있을 때 새 로그를 따라 자동으로 스크롤합니다.")]
    [SerializeField] private bool autoScroll = true;
#pragma warning restore 0414

#if USE_HLOG

    // 사용자가 맨 아래를 보고 있는지 여부. 위로 스크롤하면 false가 되어 새 로그를 따라가지 않는다
    private bool isStickToBottom = true;
    // 코드에서 스크롤 값을 바꾸는 중에는 사용자 스크롤로 판단하지 않는다
    private bool isProgrammaticScroll;
    private const float BottomTolerance = 2f;

    // 로그 한 줄 높이 (USS 단위). 가상화 ListView는 고정 높이로 그린다 — USS .hb-log-row의 height와 같아야 한다
    private const float LogRowHeight = 36f;
    private const int GraphSampleCount = 80;

#if UNITY_6000_5_OR_NEWER
    private PanelRenderer panelRenderer;
    // OnPanelReloaded(6.5+)에서만 쓴다 (밖에 두면 6.3에서 CS0414)
    private int handledUIVersion = -1;
#endif
    private UIDocument uiDocument;
    private VisualElement rootElement;

    // 안전 영역 (노치 · 카메라 구멍): 루트 컨테이너를 그 안으로 들인다. 바뀔 때만 다시 계산
    private VisualElement safeAreaContainer;
    private Rect lastSafeArea;
    private Vector2 lastPanelSize = new Vector2(-1f, -1f);

    // View Mode elements
    private Button viewLogsBtn;
    private Button viewWatchBtn;
    private Button viewSettingsBtn;
    private ConsoleViewMode currentViewMode = ConsoleViewMode.Logs;

    // 다른 패키지가 붙이는 탭 (예: HB_Cheat). 패널 재로드 시 다시 붙인다.
    private sealed class ExternalView
    {
        public string Name;
        public VisualElement Content;
        public Button Button;
        public Action OnClicked;
    }
    private readonly List<ExternalView> externalViews = new List<ExternalView>();
    private ExternalView currentExternalView;

    // Header Toolbar elements
    private Button openButton;
    private VisualElement consoleWindow;
    private Button closeButton;
    private Button clearButton;
    private Button filterAllButton;
    private Button filterInfoButton;
    private Button filterWarnButton;
    private Button filterErrorButton;
    private Button bottomBtn;
    private Label consoleStatsLabel;

    // Sub Toolbar elements (Search & Tags)
    private VisualElement subToolBar;
    private TextField searchField;
    private Button clearSearchBtn;
    // 태그 필터: 버튼 하나 + 누르면 콘솔 안에 뜨는 목록 (채널이 많아도 한 줄을 넘지 않게)
    private Button tagFilterBtn;
    private VisualElement tagPopup;
    private TextField tagPopupSearch;
    private ScrollView tagPopupList;
    private string tagPopupQuery = string.Empty;
    private Dictionary<string, int> tagPopupCounts;
    private readonly List<string> tagPopupKeys = new List<string>();
    private EventCallback<PointerDownEvent> onConsolePointerDown;
    private EventCallback<ChangeEvent<string>> onTagSearchChanged;

    // ScrollViews & Detail Panel
    // 로그 목록: 보이는 줄만 만드는 가상화 ListView (itemsSource = logList.Visible)
    private ListView logListView;
    private ScrollView logListScroll;
    private ScrollView watchScrollView;
    private ScrollView settingsScrollView;
    private VisualElement detailPanel;
    private Label detailLabel;
    private Button copyDetailBtn;
    private Button toggleDetailSizeBtn;
    private Button collapseDetailBtn;
    private bool isDetailExpanded = false;
    private bool isDetailCollapsed = false;

    // Settings elements
    private Button toggleLogEnableBtn;
    private Button toggleFpsWidgetBtn;
    private Button toggleAutoScrollBtn;
    private VisualElement channelTogglesContainer;
    private Button clearAllLogsSettingBtn;

    // UI Scale (패키지 기본 패널 설정일 때만)
    private VisualElement uiScaleCard;
    private Label uiScaleValueLabel;
    private Button uiScaleDownBtn;
    private Button uiScaleUpBtn;
    private Button uiScaleResetBtn;
    private float uiScaleMultiplier = 1f;
    private int lastScaleScreenWidth = -1;
    private float lastScaleDpi = -1f;
    private float lastScaleMultiplier = -1f;
    private PanelSettings lastScalePanelSettings;
    private float appliedPanelScale;
    private const float UiScaleStep = 0.1f;
    // 패널 너비가 이보다 좁으면 헤더를 두 줄로 (hb-narrow)
    private const float NarrowPanelWidth = 900f;

    // FPS & Graph elements
    private VisualElement fpsWidget;
    private Label fpsLabel;
    private Label msLabel;
    private VisualElement fpsGraphCanvas;

    // 받은 로그 · 필터 · 보이는 목록. 개수 상한은 코어(HLogCore.MaxLogCount)와 같다
    private readonly ConsoleLogList logList = new ConsoleLogList(HLogCore.DefaultMaxLogCount);
    private HLogCore.LogEntry selectedEntry;
    // 이번 프레임에 목록이 바뀌었는지 (로그가 한 프레임에 많이 와도 ListView 갱신은 Update에서 한 번)
    private bool isLogListDirty;
    // 상한으로 보이는 목록 앞에서 빠진 줄 수 (위를 보고 있을 때 화면이 밀리지 않게 스크롤을 그만큼 올린다)
    private int removedFrontRows;
    private readonly Dictionary<string, string> tagLabelCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 줄 선택: 누른 순간 손가락 밑 줄의 로그를 기억했다가, 거의 움직이지 않고 떼면 그 로그를 고른다.
    // (ClickEvent는 누른 요소와 뗀 요소가 같아야 오는데, 로그가 계속 오면 가상화 목록이 줄 요소를 재활용해 자주 빠졌다)
    // 누르고 있는 동안은 목록 갱신 · 자동 스크롤을 멈춰 손가락 밑 줄이 움직이지 않게 한다.
    private bool isPressingLogList;
    private int pressPointerId = -1;
    private Vector2 pressPosition;
    private HLogCore.LogEntry pressEntry;
    private float pressStartTime;
    private const float TapMoveTolerance = 12f;
    // 손을 뗀 이벤트를 놓쳐도(창 밖에서 뗌 등) 목록이 영영 멈추지 않게
    private const float MaxPressSeconds = 3f;
    private EventCallback<PointerDownEvent> onLogListPointerDown;
    private EventCallback<PointerMoveEvent> onConsolePointerMove;
    private EventCallback<PointerUpEvent> onConsolePointerUp;
    private EventCallback<PointerCancelEvent> onConsolePointerCancel;

    // 검색: 입력이 멈추고 SearchDelay 뒤(또는 Enter) 거른다 — 글자마다 받은 로그 전체를 다시 거르지 않게
    private const float SearchDelay = 0.25f;
    private string pendingSearch;
    private float searchApplyTime;
    private EventCallback<KeyDownEvent> onSearchKeyDown;

    // 콘솔이 닫혀 있는 동안은 목록을 고치지 않고 표시만 해 두었다가 열 때 코어 기록으로 맞춘다.
    private bool hasEverOpened;
    private bool isLogsDirty;
    private bool isWatchesDirty;
    private bool isTagsDirty;

    // 개수 표시는 개수가 바뀔 때만 문자열을 만든다 (로그·Watch 이벤트마다 할당하지 않도록)
    private int shownLogCount = -1;
    private int shownWatchCount = -1;

    private Action<bool> onLogEnableChanged;
    private readonly Dictionary<string, (VisualElement row, Label valLabel, Label timeLabel)> watchRowMap =
        new Dictionary<string, (VisualElement row, Label valLabel, Label timeLabel)>(StringComparer.OrdinalIgnoreCase);

    // Delegate caches for clean event unregistration
    private Action onLogsModeClicked;
    private Action onWatchModeClicked;
    private Action onSettingsModeClicked;
    private Action onFilterAllClicked;
    private Action onFilterInfoClicked;
    private Action onFilterWarnClicked;
    private Action onFilterErrorClicked;
    private Action onClearSearchClicked;
    private EventCallback<ChangeEvent<string>> onSearchChangedCallback;

    // Frame metrics
    private readonly float[] frameTimes = new float[GraphSampleCount];
    private int bufferIndex = 0;
    private int recordedCount = 0;
    private float textUpdateTimer = 0f;
    private const float TextUpdateInterval = 0.12f;
    private float accumulatedDelta = 0f;
    private int accumulatedFrames = 0;
    private bool isGraphCollapsed = false;
    private float graphRepaintTimer;
    // 1/30보다 조금 짧게: 30fps 기기에서 프레임 시간 오차로 한 프레임씩 건너뛰지 않게
    private const float GraphRepaintInterval = 1f / 32f;

    public bool IsConsoleOpen => consoleWindow != null && !consoleWindow.ClassListContains("hb-hidden");
#if UNITY_6000_5_OR_NEWER
    public PanelRenderer PanelRendererComponent => panelRenderer != null ? panelRenderer : (panelRenderer = GetComponent<PanelRenderer>());
#endif
    public UIDocument Document => uiDocument != null ? uiDocument : (uiDocument = GetComponent<UIDocument>());
    public VisualElement RootElement => rootElement;

    /// <summary> 코드가 만든 콘솔에 프로젝트 설정 값을 넣는다 (InGameConsole.EnsureUIInstance가 비활성 상태로 붙인 뒤, Awake 전에 호출) </summary>
    internal void ApplyProjectSettings(InGameConsoleSettings settings)
    {
        if (settings == null) return;
        dontDestroyOnLoad = settings.PersistAcrossScenes;
        showFpsGraph = settings.ShowFpsGraph;
        autoScroll = settings.AutoScroll;
    }

    private void Awake()
    {
#if UNITY_6000_5_OR_NEWER
        panelRenderer = GetComponent<PanelRenderer>();
#endif
        uiDocument = GetComponent<UIDocument>();

        // 프로젝트 설정은 코드가 만든 콘솔에만 적용된다 (ApplyProjectSettings). 씬에 직접 놓은 콘솔은 인스펙터 값을 그대로 쓴다

        if (dontDestroyOnLoad && transform.parent == null)
        {
            DontDestroyOnLoad(gameObject);
        }
    }

    private void OnEnable()
    {
#if UNITY_6000_5_OR_NEWER
        if (panelRenderer == null)
            panelRenderer = GetComponent<PanelRenderer>();
        if (uiDocument == null)
            uiDocument = GetComponent<UIDocument>();

        if (panelRenderer == null && uiDocument == null)
        {
            panelRenderer = gameObject.AddComponent<PanelRenderer>();
        }

        InitializePanelHost();

        if (panelRenderer != null)
        {
            panelRenderer.RegisterUIReloadCallback(OnPanelReloaded);
        }
        else if (uiDocument != null)
        {
            InitializeWithRoot(uiDocument.rootVisualElement);
        }
#else
        if (uiDocument == null)
            uiDocument = GetComponent<UIDocument>();

        if (uiDocument == null)
        {
            uiDocument = gameObject.AddComponent<UIDocument>();
        }

        InitializePanelHost();

        if (uiDocument != null)
        {
            InitializeWithRoot(uiDocument.rootVisualElement);
        }
#endif

        HLogCore.OnLogAdded += HandleLogAdded;
        HLogCore.OnLogsCleared += HandleLogsCleared;
        HLogCore.OnWatchUpdated += HandleWatchUpdated;
        HLogCore.OnWatchRemoved += HandleWatchRemoved;
        HLogCore.OnTagDiscovered += HandleTagDiscovered;
        // 코드나 에디터 창에서 Log ON/OFF를 바꿔도 Settings 탭 표시가 따라오도록
        onLogEnableChanged ??= _ => UpdateLogEnableButtonUI();
        HLogCore.OnLogEnableChanged += onLogEnableChanged;
    }

#if UNITY_6000_5_OR_NEWER
    private void OnPanelReloaded(PanelRenderer renderer, VisualElement root, int version)
    {
        if (version == handledUIVersion) return;
        handledUIVersion = version;

        InitializeWithRoot(root);
    }
#endif

    private void InitializeWithRoot(VisualElement root)
    {
        // 재초기화(패널 재로드 등) 때 이전 요소에 걸린 콜백이 남거나 두 번 걸리지 않도록 먼저 해제한다
        UnregisterCallbacks();

        rootElement = root;
        if (rootElement == null) return;

        EnsureVisualTreeCloned();
        EnsureStyleSheetAttached();

        BindUIElements();
        RegisterCallbacks();
        AttachAllExternalViews();

        // 새 루트에는 이전 행·버튼이 없다
        watchRowMap.Clear();
        hasEverOpened = false;
        shownLogCount = -1;
        shownWatchCount = -1;

        if (IsConsoleOpen)
        {
            SyncOnOpen();
        }
        else
        {
            isLogsDirty = true;
            isWatchesDirty = true;
            isTagsDirty = true;
            UpdateOpenButtonText(HLogCore.HistoryCount);
            UpdateWatchButtonCount();
        }

        if (fpsGraphCanvas != null)
        {
            fpsGraphCanvas.generateVisualContent -= DrawFrameTimeGraph;
            fpsGraphCanvas.generateVisualContent += DrawFrameTimeGraph;
        }
    }

    private void InitializePanelHost()
    {
        var settings = InGameConsoleSettings.Instance;

#if UNITY_6000_5_OR_NEWER
        if (panelRenderer != null)
        {
            if (panelRenderer.visualTreeAsset == null)
            {
                if (consoleVisualTree != null)
                    panelRenderer.visualTreeAsset = consoleVisualTree;
                else if (settings != null && settings.ConsoleVisualTree != null)
                    panelRenderer.visualTreeAsset = settings.ConsoleVisualTree;
                else
                    panelRenderer.visualTreeAsset = InGameConsole.ResolveVisualTree(settings);
            }

            if (panelRenderer.panelSettings == null)
                panelRenderer.panelSettings = InGameConsole.ResolvePanelSettings(settings);
            else
                InGameConsole.EnsureThemeStyleSheet(panelRenderer.panelSettings);

            if (panelRenderer.sortingOrder < 1000)
            {
                panelRenderer.sortingOrder = 9999;
            }
        }
        else
#endif
        if (uiDocument != null)
        {
            if (uiDocument.visualTreeAsset == null)
            {
                if (consoleVisualTree != null)
                    uiDocument.visualTreeAsset = consoleVisualTree;
                else if (settings != null && settings.ConsoleVisualTree != null)
                    uiDocument.visualTreeAsset = settings.ConsoleVisualTree;
                else
                    uiDocument.visualTreeAsset = InGameConsole.ResolveVisualTree(settings);
            }

            if (uiDocument.panelSettings == null)
                uiDocument.panelSettings = InGameConsole.ResolvePanelSettings(settings);
            else
                InGameConsole.EnsureThemeStyleSheet(uiDocument.panelSettings);

            if (uiDocument.sortingOrder < 1000)
            {
                uiDocument.sortingOrder = 9999;
            }
        }
    }

    private void EnsureVisualTreeCloned()
    {
        if (rootElement == null) return;

        VisualTreeAsset vta = null;
#if UNITY_6000_5_OR_NEWER
        if (panelRenderer != null) vta = panelRenderer.visualTreeAsset;
        else
#endif
        if (uiDocument != null) vta = uiDocument.visualTreeAsset;
        if (vta == null) vta = consoleVisualTree;

        // VisualTree가 자동 클론되지 않은 경우 직접 복제
        if (rootElement.Q<VisualElement>("rootContainer") == null && vta != null)
        {
            vta.CloneTree(rootElement);
        }
    }

    private void EnsureStyleSheetAttached()
    {
        if (rootElement == null) return;

        StyleSheet uss = InGameConsole.ResolveStyleSheet(InGameConsoleSettings.Instance);
        if (uss != null && !rootElement.styleSheets.Contains(uss))
        {
            rootElement.styleSheets.Add(uss);
        }
    }

    private void OnDisable()
    {
        HLogCore.OnLogAdded -= HandleLogAdded;
        HLogCore.OnLogsCleared -= HandleLogsCleared;
        HLogCore.OnWatchUpdated -= HandleWatchUpdated;
        HLogCore.OnWatchRemoved -= HandleWatchRemoved;
        HLogCore.OnTagDiscovered -= HandleTagDiscovered;
        if (onLogEnableChanged != null) HLogCore.OnLogEnableChanged -= onLogEnableChanged;

        if (fpsGraphCanvas != null)
        {
            fpsGraphCanvas.generateVisualContent -= DrawFrameTimeGraph;
        }

#if UNITY_6000_5_OR_NEWER
        if (panelRenderer != null)
        {
            panelRenderer.UnregisterUIReloadCallback(OnPanelReloaded);
        }
#endif

        UnregisterCallbacks();
    }

    private void Update()
    {
        // PlayerLoop에 넣은 처리 시스템이 다른 코드의 SetPlayerLoop로 빠져도 콘솔이 떠 있는 동안은 처리되도록
        HLogCore.FlushPendingLogs();
        HLogCore.PollWatchGetters();
        UpdatePerformanceMetrics();
        ApplyPanelScale();
        ApplySafeArea();
        if (pendingSearch != null && Time.unscaledTime >= searchApplyTime) ApplyPendingSearch();
        if (isPressingLogList && Time.unscaledTime - pressStartTime > MaxPressSeconds) EndLogListPress();
        FlushLogListChanges();
    }

    /// <summary>기본 패널 설정이면 화면 너비 · dpi · UI Scale로 배율을 넣는다 (바뀔 때만)</summary>
    private void ApplyPanelScale()
    {
        var settings = GetCurrentPanelSettings();
        int width = Screen.width;
        float dpi = InGameConsole.CurrentRenderDpi();
        // 코드에서 InGameConsole.UiScale · ResetUiScale을 불러도 다음 프레임에 반영되도록 캐시 값을 따라간다
        uiScaleMultiplier = InGameConsole.UiScale;
        if (settings == lastScalePanelSettings && width == lastScaleScreenWidth
            && Mathf.Approximately(dpi, lastScaleDpi) && Mathf.Approximately(uiScaleMultiplier, lastScaleMultiplier))
            return;

        lastScalePanelSettings = settings;
        lastScaleScreenWidth = width;
        lastScaleDpi = dpi;
        lastScaleMultiplier = uiScaleMultiplier;

        bool isDefault = InGameConsole.IsDefaultPanelSettings(settings);
        if (uiScaleCard != null) uiScaleCard.style.display = isDefault ? DisplayStyle.Flex : DisplayStyle.None;
        if (!isDefault) return;

        appliedPanelScale = InGameConsole.ComputePanelScale(width, dpi, Application.isMobilePlatform, uiScaleMultiplier);
        settings.scale = appliedPanelScale;
        UpdateUiScaleUI();
    }

    private void ChangeUiScale(float delta)
    {
        // 0.1 단위로 맞춰 부동소수 오차가 쌓이지 않게
        InGameConsole.UiScale = Mathf.Round((InGameConsole.UiScale + delta) * 10f) / 10f;
    }

    private void OnUiScaleDown() => ChangeUiScale(-UiScaleStep);

    private void OnUiScaleUp() => ChangeUiScale(UiScaleStep);

    private void OnUiScaleReset() => InGameConsole.ResetUiScale();

    private void UpdateUiScaleUI()
    {
        if (uiScaleValueLabel != null) uiScaleValueLabel.text = $"x{uiScaleMultiplier:0.0}  (panel {appliedPanelScale:0.00})";
        if (uiScaleDownBtn != null) uiScaleDownBtn.SetEnabled(uiScaleMultiplier > InGameConsole.MinUiScale + 0.001f);
        if (uiScaleUpBtn != null) uiScaleUpBtn.SetEnabled(uiScaleMultiplier < InGameConsole.MaxUiScale - 0.001f);
    }

    /// <summary>Screen.safeArea를 패널 좌표로 바꿔 루트 컨테이너(FPS 위젯 · 열기 버튼 · 콘솔 창)를 그 안에 둔다</summary>
    private void ApplySafeArea()
    {
        if (safeAreaContainer == null || safeAreaContainer.panel == null || Screen.width <= 0 || Screen.height <= 0) return;

        var panelLayout = safeAreaContainer.panel.visualTree.layout;
        if (float.IsNaN(panelLayout.width) || panelLayout.width <= 0f || panelLayout.height <= 0f) return;

        Rect safe = Screen.safeArea;
        var panelSize = new Vector2(panelLayout.width, panelLayout.height);
        if (safe == lastSafeArea && panelSize == lastPanelSize) return;
        lastSafeArea = safe;
        lastPanelSize = panelSize;

        ApplyNarrowLayout(panelSize.x < NarrowPanelWidth);
        var s = safeAreaContainer.style;
        if (!UsesMainScreenSafeArea())
        {
            s.left = 0f;
            s.right = 0f;
            s.top = 0f;
            s.bottom = 0f;
            return;
        }

        float scaleX = panelSize.x / Screen.width;
        float scaleY = panelSize.y / Screen.height;
        s.left = Mathf.Max(0f, safe.xMin * scaleX);
        s.right = Mathf.Max(0f, (Screen.width - safe.xMax) * scaleX);
        s.top = Mathf.Max(0f, (Screen.height - safe.yMax) * scaleY);
        s.bottom = Mathf.Max(0f, safe.yMin * scaleY);
    }

    /// <summary>좁은 화면: 헤더 두 줄 · 검색 줄 / 태그 줄 (USS hb-narrow). 바뀌면 열린 태그 목록은 닫는다 (자리가 달라짐)</summary>
    private void ApplyNarrowLayout(bool narrow)
    {
        consoleWindow?.EnableInClassList("hb-narrow", narrow);
        // 자리가 바뀌므로 열린 태그 목록은 닫는다
        CloseTagPopup();
    }

    /// <summary>
    /// Screen.safeArea(주 화면 기준)를 적용할 패널인지. 렌더 텍스처 · 월드 공간 패널은 화면 안전 영역과 무관하고,
    /// 다른 디스플레이(targetDisplay)에 그리는 패널은 그 디스플레이의 안전 영역을 알 수 없어 여백을 두지 않는다.
    /// </summary>
    private bool UsesMainScreenSafeArea()
    {
        var settings = GetCurrentPanelSettings();
        if (settings == null) return true;
        if (settings.targetTexture != null) return false;
        if (settings.renderMode == PanelRenderMode.WorldSpace) return false;
        return settings.targetDisplay == 0;
    }

    private PanelSettings GetCurrentPanelSettings()
    {
        PanelSettings settings = null;
#if UNITY_6000_5_OR_NEWER
        if (panelRenderer != null) settings = panelRenderer.panelSettings;
#endif
        if (settings == null && uiDocument != null) settings = uiDocument.panelSettings;
        return settings;
    }

    private void BindUIElements()
    {
        safeAreaContainer = rootElement.Q<VisualElement>("rootContainer");
        lastPanelSize = new Vector2(-1f, -1f);

        uiScaleCard = rootElement.Q<VisualElement>("uiScaleCard");
        uiScaleValueLabel = rootElement.Q<Label>("uiScaleValueLabel");
        uiScaleDownBtn = rootElement.Q<Button>("uiScaleDownBtn");
        uiScaleUpBtn = rootElement.Q<Button>("uiScaleUpBtn");
        uiScaleResetBtn = rootElement.Q<Button>("uiScaleResetBtn");
        lastScalePanelSettings = null;
        lastScaleScreenWidth = -1;
        openButton = rootElement.Q<Button>("openButton");
        consoleWindow = rootElement.Q<VisualElement>("consoleWindow");
        closeButton = rootElement.Q<Button>("closeButton");
        clearButton = rootElement.Q<Button>("clearBtn");

        viewLogsBtn = rootElement.Q<Button>("viewLogsBtn");
        viewWatchBtn = rootElement.Q<Button>("viewWatchBtn");
        viewSettingsBtn = rootElement.Q<Button>("viewSettingsBtn");

        filterAllButton = rootElement.Q<Button>("filterAllBtn");
        filterInfoButton = rootElement.Q<Button>("filterInfoBtn");
        filterWarnButton = rootElement.Q<Button>("filterWarnBtn");
        filterErrorButton = rootElement.Q<Button>("filterErrorBtn");
        bottomBtn = rootElement.Q<Button>("bottomBtn");

        subToolBar = rootElement.Q<VisualElement>("subToolBar");
        searchField = rootElement.Q<TextField>("searchField");
        clearSearchBtn = rootElement.Q<Button>("clearSearchBtn");
        tagFilterBtn = rootElement.Q<Button>("tagFilterBtn") ?? ReplaceLegacyElement<Button>(rootElement.Q<ScrollView>("tagScrollView"), () =>
        {
            var btn = new Button { name = "tagFilterBtn" };
            btn.AddToClassList("hb-tag-btn");
            btn.AddToClassList("hb-tag-filter-btn");
            return btn;
        });
        tagPopup = null;

        // 1.4 이하의 커스텀 UXML은 로그 목록이 ScrollView(logScrollView)다 → 같은 자리에 ListView를 넣는다
        logListView = rootElement.Q<ListView>("logListView") ?? ReplaceLegacyElement<ListView>(rootElement.Q<ScrollView>("logScrollView"), () => new ListView { name = "logListView" });
        SetupLogListView();
        watchScrollView = rootElement.Q<ScrollView>("watchScrollView");
        settingsScrollView = rootElement.Q<ScrollView>("settingsScrollView");
        detailPanel = rootElement.Q<VisualElement>("detailPanel");

        toggleLogEnableBtn = rootElement.Q<Button>("toggleLogEnableBtn");
        toggleFpsWidgetBtn = rootElement.Q<Button>("toggleFpsWidgetBtn");
        toggleAutoScrollBtn = rootElement.Q<Button>("toggleAutoScrollBtn");
        channelTogglesContainer = rootElement.Q<VisualElement>("channelTogglesContainer");
        clearAllLogsSettingBtn = rootElement.Q<Button>("clearAllLogsSettingBtn");

        detailLabel = rootElement.Q<Label>("detailLabel");
        copyDetailBtn = rootElement.Q<Button>("copyDetailBtn");
        toggleDetailSizeBtn = rootElement.Q<Button>("toggleDetailSizeBtn");
        collapseDetailBtn = rootElement.Q<Button>("collapseDetailBtn");
        consoleStatsLabel = rootElement.Q<Label>("consoleStatsLabel");

        fpsWidget = rootElement.Q<VisualElement>("fpsWidget");
        fpsLabel = rootElement.Q<Label>("fpsLabel");
        msLabel = rootElement.Q<Label>("msLabel");
        fpsGraphCanvas = rootElement.Q<VisualElement>("fpsGraphCanvas");

        // 레이아웃 고정 제약 설정 (로그 증가 시 디테일 패널 축소/소멸 완전 방지)
        if (detailPanel != null)
        {
            detailPanel.style.flexShrink = 0;
        }
        if (logListView != null)
        {
            logListView.style.flexGrow = 1;
            logListView.style.flexShrink = 1;
            logListView.style.flexBasis = 0;
            logListView.style.minHeight = 0;
        }
        if (watchScrollView != null)
        {
            watchScrollView.style.flexGrow = 1;
            watchScrollView.style.flexShrink = 1;
            watchScrollView.style.flexBasis = 0;
            watchScrollView.style.minHeight = 0;
        }
        if (settingsScrollView != null)
        {
            settingsScrollView.style.flexGrow = 1;
            settingsScrollView.style.flexShrink = 1;
            settingsScrollView.style.flexBasis = 0;
            settingsScrollView.style.minHeight = 0;
        }

        if (fpsWidget != null && !showFpsGraph)
        {
            fpsWidget.style.display = DisplayStyle.None;
        }
    }

    private void RegisterCallbacks()
    {
        onLogsModeClicked = () => SwitchViewMode(ConsoleViewMode.Logs);
        onWatchModeClicked = () => SwitchViewMode(ConsoleViewMode.Watch);
        onSettingsModeClicked = () => SwitchViewMode(ConsoleViewMode.Settings);

        onFilterAllClicked = () => SetFilter(LogFilter.All);
        onFilterInfoClicked = () => SetFilter(LogFilter.Info);
        onFilterWarnClicked = () => SetFilter(LogFilter.Warning);
        onFilterErrorClicked = () => SetFilter(LogFilter.Error);

        onClearSearchClicked = () =>
        {
            if (searchField != null) searchField.value = string.Empty;
            // 값 변경 이벤트는 이 클릭 처리 뒤에 올 수 있다 → 기다리지 않고 빈 검색어로 바로 거른다 (뒤늦은 이벤트는 같은 검색어라 무시됨)
            pendingSearch = string.Empty;
            ApplyPendingSearch();
        };
        onSearchChangedCallback = OnSearchValueChanged;

        if (openButton != null) openButton.clicked += OpenConsole;
        if (closeButton != null) closeButton.clicked += CloseConsole;
        if (clearButton != null) clearButton.clicked += ClearConsole;

        if (viewLogsBtn != null) viewLogsBtn.clicked += onLogsModeClicked;
        if (viewWatchBtn != null) viewWatchBtn.clicked += onWatchModeClicked;
        if (viewSettingsBtn != null) viewSettingsBtn.clicked += onSettingsModeClicked;

        if (toggleLogEnableBtn != null) toggleLogEnableBtn.clicked += ToggleMasterLogEnable;
        if (toggleFpsWidgetBtn != null) toggleFpsWidgetBtn.clicked += ToggleFpsWidget;
        if (toggleAutoScrollBtn != null) toggleAutoScrollBtn.clicked += ToggleAutoScroll;
        if (clearAllLogsSettingBtn != null) clearAllLogsSettingBtn.clicked += ClearConsole;
        if (uiScaleDownBtn != null) uiScaleDownBtn.clicked += OnUiScaleDown;
        if (uiScaleUpBtn != null) uiScaleUpBtn.clicked += OnUiScaleUp;
        if (uiScaleResetBtn != null) uiScaleResetBtn.clicked += OnUiScaleReset;

        if (filterAllButton != null) filterAllButton.clicked += onFilterAllClicked;
        if (filterInfoButton != null) filterInfoButton.clicked += onFilterInfoClicked;
        if (filterWarnButton != null) filterWarnButton.clicked += onFilterWarnClicked;
        if (filterErrorButton != null) filterErrorButton.clicked += onFilterErrorClicked;
        if (bottomBtn != null) bottomBtn.clicked += ScrollToBottom;

        if (logListScroll != null)
        {
            logListScroll.verticalScroller.valueChanged += OnLogScrollValueChanged;
            logListScroll.contentContainer.RegisterCallback<GeometryChangedEvent>(OnLogContentGeometryChanged);
        }
        if (tagFilterBtn != null) tagFilterBtn.clicked += ToggleTagPopup;
        onConsolePointerDown ??= OnConsolePointerDown;
        consoleWindow?.RegisterCallback(onConsolePointerDown, TrickleDown.TrickleDown);

        onLogListPointerDown ??= OnLogListPointerDown;
        onConsolePointerMove ??= OnConsolePointerMove;
        onConsolePointerUp ??= OnConsolePointerUp;
        onConsolePointerCancel ??= OnConsolePointerCancel;
        logListView?.RegisterCallback(onLogListPointerDown, TrickleDown.TrickleDown);
        // 뗌 · 움직임은 목록 밖으로 나가도 받도록 콘솔 창에서 본다 (스크롤이 포인터를 잡아도 조상이라 받는다)
        consoleWindow?.RegisterCallback(onConsolePointerMove, TrickleDown.TrickleDown);
        consoleWindow?.RegisterCallback(onConsolePointerUp, TrickleDown.TrickleDown);
        consoleWindow?.RegisterCallback(onConsolePointerCancel, TrickleDown.TrickleDown);

        onSearchKeyDown ??= OnSearchKeyDown;
        searchField?.RegisterCallback(onSearchKeyDown, TrickleDown.TrickleDown);

        if (searchField != null)
        {
            searchField.RegisterValueChangedCallback(onSearchChangedCallback);
        }
        if (clearSearchBtn != null)
        {
            clearSearchBtn.clicked += onClearSearchClicked;
        }

        if (copyDetailBtn != null)
        {
            copyDetailBtn.clicked += CopySelectedDetail;
        }
        if (toggleDetailSizeBtn != null)
        {
            toggleDetailSizeBtn.clicked += ToggleDetailSize;
        }
        if (collapseDetailBtn != null)
        {
            collapseDetailBtn.clicked += ToggleDetailCollapsed;
        }

        if (fpsWidget != null)
        {
            fpsWidget.RegisterCallback<ClickEvent>(OnFpsWidgetClicked);
        }
    }

    private void UnregisterCallbacks()
    {
        if (openButton != null) openButton.clicked -= OpenConsole;
        if (closeButton != null) closeButton.clicked -= CloseConsole;
        if (clearButton != null) clearButton.clicked -= ClearConsole;

        if (viewLogsBtn != null && onLogsModeClicked != null) viewLogsBtn.clicked -= onLogsModeClicked;
        if (viewWatchBtn != null && onWatchModeClicked != null) viewWatchBtn.clicked -= onWatchModeClicked;
        if (viewSettingsBtn != null && onSettingsModeClicked != null) viewSettingsBtn.clicked -= onSettingsModeClicked;

        if (toggleLogEnableBtn != null) toggleLogEnableBtn.clicked -= ToggleMasterLogEnable;
        if (toggleFpsWidgetBtn != null) toggleFpsWidgetBtn.clicked -= ToggleFpsWidget;
        if (toggleAutoScrollBtn != null) toggleAutoScrollBtn.clicked -= ToggleAutoScroll;
        if (clearAllLogsSettingBtn != null) clearAllLogsSettingBtn.clicked -= ClearConsole;
        if (uiScaleDownBtn != null) uiScaleDownBtn.clicked -= OnUiScaleDown;
        if (uiScaleUpBtn != null) uiScaleUpBtn.clicked -= OnUiScaleUp;
        if (uiScaleResetBtn != null) uiScaleResetBtn.clicked -= OnUiScaleReset;

        if (filterAllButton != null && onFilterAllClicked != null) filterAllButton.clicked -= onFilterAllClicked;
        if (filterInfoButton != null && onFilterInfoClicked != null) filterInfoButton.clicked -= onFilterInfoClicked;
        if (filterWarnButton != null && onFilterWarnClicked != null) filterWarnButton.clicked -= onFilterWarnClicked;
        if (filterErrorButton != null && onFilterErrorClicked != null) filterErrorButton.clicked -= onFilterErrorClicked;
        if (bottomBtn != null) bottomBtn.clicked -= ScrollToBottom;

        if (logListScroll != null)
        {
            logListScroll.verticalScroller.valueChanged -= OnLogScrollValueChanged;
            logListScroll.contentContainer.UnregisterCallback<GeometryChangedEvent>(OnLogContentGeometryChanged);
        }
        if (tagFilterBtn != null) tagFilterBtn.clicked -= ToggleTagPopup;
        if (consoleWindow != null && onConsolePointerDown != null) consoleWindow.UnregisterCallback(onConsolePointerDown, TrickleDown.TrickleDown);
        if (logListView != null && onLogListPointerDown != null) logListView.UnregisterCallback(onLogListPointerDown, TrickleDown.TrickleDown);
        if (consoleWindow != null)
        {
            if (onConsolePointerMove != null) consoleWindow.UnregisterCallback(onConsolePointerMove, TrickleDown.TrickleDown);
            if (onConsolePointerUp != null) consoleWindow.UnregisterCallback(onConsolePointerUp, TrickleDown.TrickleDown);
            if (onConsolePointerCancel != null) consoleWindow.UnregisterCallback(onConsolePointerCancel, TrickleDown.TrickleDown);
        }
        if (searchField != null && onSearchKeyDown != null) searchField.UnregisterCallback(onSearchKeyDown, TrickleDown.TrickleDown);
        EndLogListPress();
        CloseTagPopup();

        if (searchField != null && onSearchChangedCallback != null)
        {
            searchField.UnregisterValueChangedCallback(onSearchChangedCallback);
        }
        if (clearSearchBtn != null && onClearSearchClicked != null)
        {
            clearSearchBtn.clicked -= onClearSearchClicked;
        }

        if (copyDetailBtn != null) copyDetailBtn.clicked -= CopySelectedDetail;
        if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.clicked -= ToggleDetailSize;
        if (collapseDetailBtn != null) collapseDetailBtn.clicked -= ToggleDetailCollapsed;

        if (fpsWidget != null)
        {
            fpsWidget.UnregisterCallback<ClickEvent>(OnFpsWidgetClicked);
        }
    }

    private void OnFpsWidgetClicked(ClickEvent evt)
    {
        if (fpsGraphCanvas == null) return;

        isGraphCollapsed = !isGraphCollapsed;
        if (isGraphCollapsed)
        {
            fpsGraphCanvas.AddToClassList("hb-graph-collapsed");
        }
        else
        {
            fpsGraphCanvas.RemoveFromClassList("hb-graph-collapsed");
        }
    }

    #region Performance & Frame Graph

    private int GetTargetFps()
    {
        int target = Application.targetFrameRate;
        if (target > 0) return target;

#if UNITY_2022_2_OR_NEWER
        double refresh = Screen.currentResolution.refreshRateRatio.value;
        if (refresh > 10.0) return Mathf.RoundToInt((float)refresh);
#else
        int refresh = Screen.currentResolution.refreshRate;
        if (refresh > 10) return refresh;
#endif

        return 60;
    }

    private void UpdatePerformanceMetrics()
    {
        float dt = Time.unscaledDeltaTime;
        float frameMs = dt * 1000f;

        frameTimes[bufferIndex] = frameMs;
        bufferIndex = (bufferIndex + 1) % GraphSampleCount;
        if (recordedCount < GraphSampleCount) recordedCount++;

        // 샘플은 매 프레임 쌓고, 다시 그리기는 초당 약 30번까지 (주사율이 높은 기기에서 그래프 메시를 매 프레임 다시 만들지 않게)
        graphRepaintTimer += dt;
        if (fpsGraphCanvas != null && !isGraphCollapsed && graphRepaintTimer >= GraphRepaintInterval)
        {
            graphRepaintTimer = 0f;
            fpsGraphCanvas.MarkDirtyRepaint();
        }

        accumulatedDelta += dt;
        accumulatedFrames++;
        textUpdateTimer += dt;

        if (textUpdateTimer >= TextUpdateInterval)
        {
            float avgDt = accumulatedDelta / Mathf.Max(accumulatedFrames, 1);
            float currentFps = avgDt > 0.0001f ? 1.0f / avgDt : 0f;
            float avgMs = avgDt * 1000f;

            int intFps = Mathf.RoundToInt(currentFps);
            int targetFps = GetTargetFps();
            float ratio = targetFps > 0 ? (currentFps / targetFps) : 1f;

            if (fpsLabel != null)
            {
                fpsLabel.text = $"{intFps} FPS";
                fpsLabel.RemoveFromClassList("hb-fps-good");
                fpsLabel.RemoveFromClassList("hb-fps-warn");
                fpsLabel.RemoveFromClassList("hb-fps-bad");

                if (ratio >= 0.9f)
                    fpsLabel.AddToClassList("hb-fps-good");
                else if (ratio >= 0.7f)
                    fpsLabel.AddToClassList("hb-fps-warn");
                else
                    fpsLabel.AddToClassList("hb-fps-bad");
            }

            if (msLabel != null)
            {
                msLabel.text = $"{avgMs:F1} ms";
            }

            if (consoleStatsLabel != null)
            {
                consoleStatsLabel.text = $"[{intFps}/{targetFps} FPS | {avgMs:F1}ms]";
            }

            textUpdateTimer = 0f;
            accumulatedDelta = 0f;
            accumulatedFrames = 0;
        }
    }

    // 그래프 색 (Painter2D 경로 대신 삼각형을 직접 만든다 — 경로 채우기의 삼각분할 비용이 매 프레임 들었다)
    private static readonly Color32 GraphFillColor = new Color(0.25f, 0.7f, 1f, 0.16f);
    private static readonly Color32 GraphLineColor = new Color(0.35f, 0.75f, 1f, 0.95f);
    private static readonly Color32 GraphTargetColor = new Color(0.29f, 0.87f, 0.5f, 0.35f);
    private static readonly Color32 GraphWarnColor = new Color(0.97f, 0.5f, 0.2f, 0.35f);
    private const float GraphLineWidth = 1.4f;

    private void DrawFrameTimeGraph(MeshGenerationContext mgc)
    {
        if (fpsGraphCanvas == null || recordedCount < 2) return;

        float width = fpsGraphCanvas.contentRect.width;
        float height = fpsGraphCanvas.contentRect.height;
        if (width <= 10f || height <= 10f) return;

        int targetFps = GetTargetFps();
        float targetMs = 1000f / Mathf.Max(targetFps, 1);
        float warnMs = 1000f / Mathf.Max(targetFps * 0.7f, 1);

        float maxMs = Mathf.Max(warnMs * 1.25f, 40f);
        for (int i = 0; i < recordedCount; i++)
        {
            if (frameTimes[i] > maxMs)
            {
                maxMs = Mathf.Min(frameTimes[i], 100f);
            }
        }

        int samples = recordedCount;
        float stepX = width / Mathf.Max(samples - 1, 1);
        float yTarget = height - (targetMs / maxMs * height);
        float yWarn = height - (warnMs / maxMs * height);
        bool drawTarget = yTarget >= 0f && yTarget <= height;
        bool drawWarn = yWarn >= 0f && yWarn <= height;

        // 채우기 띠 + 선 띠 (샘플마다 정점 2개씩) + 기준선 사각형 최대 2개
        int segments = samples - 1;
        int lineQuads = (drawTarget ? 1 : 0) + (drawWarn ? 1 : 0);
        var mesh = mgc.Allocate(samples * 4 + lineQuads * 4, segments * 12 + lineQuads * 6);

        float halfLine = GraphLineWidth * 0.5f;
        ushort v = 0;

        // 채우기: (x, y) · (x, 바닥)
        for (int i = 0; i < samples; i++)
        {
            float x = i * stepX;
            float y = SampleY(i, samples, maxMs, height);
            mesh.SetNextVertex(new Vertex { position = new Vector3(x, y, Vertex.nearZ), tint = GraphFillColor });
            mesh.SetNextVertex(new Vertex { position = new Vector3(x, height, Vertex.nearZ), tint = GraphFillColor });
        }
        for (int i = 0; i < segments; i++)
        {
            ushort a = (ushort)(v + i * 2);
            SetQuadIndices(mesh, a, (ushort)(a + 1), (ushort)(a + 2), (ushort)(a + 3));
        }
        v = (ushort)(v + samples * 2);

        // 선: 세로로 두께를 준 띠 (가파른 구간은 조금 가늘어 보이지만 프레임 그래프에는 충분)
        for (int i = 0; i < samples; i++)
        {
            float x = i * stepX;
            float y = SampleY(i, samples, maxMs, height);
            mesh.SetNextVertex(new Vertex { position = new Vector3(x, y - halfLine, Vertex.nearZ), tint = GraphLineColor });
            mesh.SetNextVertex(new Vertex { position = new Vector3(x, y + halfLine, Vertex.nearZ), tint = GraphLineColor });
        }
        for (int i = 0; i < segments; i++)
        {
            ushort a = (ushort)(v + i * 2);
            SetQuadIndices(mesh, a, (ushort)(a + 1), (ushort)(a + 2), (ushort)(a + 3));
        }
        v = (ushort)(v + samples * 2);

        if (drawTarget) v = AddHorizontalLine(mesh, v, yTarget, width, GraphTargetColor);
        if (drawWarn) AddHorizontalLine(mesh, v, yWarn, width, GraphWarnColor);
    }

    private float SampleY(int i, int samples, float maxMs, float height)
    {
        int ringIdx = (bufferIndex - samples + i + GraphSampleCount) % GraphSampleCount;
        return Mathf.Clamp(height - (frameTimes[ringIdx] / maxMs * height), 0f, height);
    }

    // 정점 순서: a=(앞 위) b=(앞 아래) c=(뒤 위) d=(뒤 아래). 시계 방향 삼각형 두 개
    private static void SetQuadIndices(MeshWriteData mesh, ushort a, ushort b, ushort c, ushort d)
    {
        mesh.SetNextIndex(a);
        mesh.SetNextIndex(c);
        mesh.SetNextIndex(b);
        mesh.SetNextIndex(c);
        mesh.SetNextIndex(d);
        mesh.SetNextIndex(b);
    }

    private static ushort AddHorizontalLine(MeshWriteData mesh, ushort v, float y, float width, Color32 color)
    {
        mesh.SetNextVertex(new Vertex { position = new Vector3(0f, y - 0.5f, Vertex.nearZ), tint = color });
        mesh.SetNextVertex(new Vertex { position = new Vector3(0f, y + 0.5f, Vertex.nearZ), tint = color });
        mesh.SetNextVertex(new Vertex { position = new Vector3(width, y - 0.5f, Vertex.nearZ), tint = color });
        mesh.SetNextVertex(new Vertex { position = new Vector3(width, y + 0.5f, Vertex.nearZ), tint = color });
        SetQuadIndices(mesh, v, (ushort)(v + 1), (ushort)(v + 2), (ushort)(v + 3));
        return (ushort)(v + 4);
    }

    #endregion

    #region View Mode & Watch System

    private void SwitchViewMode(ConsoleViewMode mode)
    {
        currentViewMode = mode;

        viewLogsBtn?.RemoveFromClassList("hb-filter-active");
        viewWatchBtn?.RemoveFromClassList("hb-filter-active");
        viewSettingsBtn?.RemoveFromClassList("hb-filter-active");

        logListView?.AddToClassList("hb-hidden");
        CloseTagPopup();
        watchScrollView?.AddToClassList("hb-hidden");
        settingsScrollView?.AddToClassList("hb-hidden");
        subToolBar?.AddToClassList("hb-hidden");
        detailPanel?.AddToClassList("hb-hidden");
        foreach (var view in externalViews)
        {
            view.Button?.RemoveFromClassList("hb-filter-active");
            view.Content?.AddToClassList("hb-hidden");
        }

        if (mode == ConsoleViewMode.Logs)
        {
            viewLogsBtn?.AddToClassList("hb-filter-active");
            logListView?.RemoveFromClassList("hb-hidden");
            subToolBar?.RemoveFromClassList("hb-hidden");
            detailPanel?.RemoveFromClassList("hb-hidden");
        }
        else if (mode == ConsoleViewMode.Watch)
        {
            viewWatchBtn?.AddToClassList("hb-filter-active");
            watchScrollView?.RemoveFromClassList("hb-hidden");
            detailPanel?.RemoveFromClassList("hb-hidden");
            // 열려 있는 동안 행은 Watch 이벤트로 최신 상태다. 닫혀 있던 동안 바뀐 경우만 맞춘다
            if (isWatchesDirty)
            {
                SyncWatches();
                isWatchesDirty = false;
            }
        }
        else if (mode == ConsoleViewMode.Settings)
        {
            viewSettingsBtn?.AddToClassList("hb-filter-active");
            settingsScrollView?.RemoveFromClassList("hb-hidden");
            RefreshSettingsView();
        }
        else if (mode == ConsoleViewMode.External && currentExternalView != null)
        {
            currentExternalView.Button?.AddToClassList("hb-filter-active");
            currentExternalView.Content?.RemoveFromClassList("hb-hidden");
        }
    }

    #region External Views

    /// <summary>
    /// 콘솔 상단 탭(Logs / Watch / Settings 옆)에 외부 뷰를 추가합니다. 같은 이름이면 내용을 교체합니다.
    /// </summary>
    public void AddExternalView(string viewName, VisualElement content)
    {
        if (string.IsNullOrEmpty(viewName) || content == null) return;

        var view = externalViews.Find(v => v.Name == viewName);
        if (view == null)
        {
            view = new ExternalView { Name = viewName };
            externalViews.Add(view);
        }
        else
        {
            DetachExternalView(view);
        }

        view.Content = content;
        if (rootElement != null) AttachExternalView(view);
    }

    public void RemoveExternalView(string viewName)
    {
        var view = externalViews.Find(v => v.Name == viewName);
        if (view == null) return;

        DetachExternalView(view);
        externalViews.Remove(view);
        if (currentExternalView == view)
        {
            currentExternalView = null;
            if (currentViewMode == ConsoleViewMode.External) SwitchViewMode(ConsoleViewMode.Logs);
        }
    }

    /// <summary>콘솔을 열고 해당 외부 뷰로 전환합니다.</summary>
    public void ShowExternalView(string viewName)
    {
        var view = externalViews.Find(v => v.Name == viewName);
        if (view == null) return;

        OpenConsole();
        currentExternalView = view;
        SwitchViewMode(ConsoleViewMode.External);
    }

    public bool IsExternalViewActive(string viewName)
    {
        return IsConsoleOpen && currentViewMode == ConsoleViewMode.External
            && currentExternalView != null && currentExternalView.Name == viewName;
    }

    private void AttachAllExternalViews()
    {
        foreach (var view in externalViews)
        {
            DetachExternalView(view);
            AttachExternalView(view);
        }
    }

    private void AttachExternalView(ExternalView view)
    {
        if (consoleWindow == null) return;

        var button = new Button { text = view.Name };
        button.AddToClassList("hb-filter-btn");
        view.OnClicked = () =>
        {
            currentExternalView = view;
            SwitchViewMode(ConsoleViewMode.External);
        };
        button.clicked += view.OnClicked;
        view.Button = button;

        // 마지막 뷰 탭(Settings 또는 앞서 붙은 외부 탭) 뒤에 넣는다
        var anchor = (VisualElement)viewSettingsBtn;
        int index = externalViews.IndexOf(view);
        for (int i = index - 1; i >= 0; i--)
        {
            if (externalViews[i].Button != null && externalViews[i].Button.parent != null)
            {
                anchor = externalViews[i].Button;
                break;
            }
        }
        if (anchor != null && anchor.parent != null)
            anchor.parent.Insert(anchor.parent.IndexOf(anchor) + 1, button);

        var content = view.Content;
        content.style.flexGrow = 1;
        content.style.flexShrink = 1;
        content.style.flexBasis = 0;
        content.style.minHeight = 0;
        int contentIndex = settingsScrollView != null && settingsScrollView.parent == consoleWindow
            ? consoleWindow.IndexOf(settingsScrollView) + 1
            : consoleWindow.childCount;
        consoleWindow.Insert(Mathf.Min(contentIndex + index, consoleWindow.childCount), content);

        bool active = currentViewMode == ConsoleViewMode.External && currentExternalView == view;
        if (active)
        {
            button.AddToClassList("hb-filter-active");
            content.RemoveFromClassList("hb-hidden");
        }
        else
        {
            content.AddToClassList("hb-hidden");
        }
    }

    private static void DetachExternalView(ExternalView view)
    {
        if (view.Button != null)
        {
            if (view.OnClicked != null) view.Button.clicked -= view.OnClicked;
            view.Button.RemoveFromHierarchy();
            view.Button = null;
        }
        view.Content?.RemoveFromHierarchy();
    }

    #endregion

    #region Settings View Handlers

    private void RefreshSettingsView()
    {
        UpdateLogEnableButtonUI();
        UpdateFpsWidgetButtonUI();
        UpdateAutoScrollButtonUI();
        RefreshChannelToggles();
    }

    private void UpdateLogEnableButtonUI()
    {
        if (toggleLogEnableBtn == null) return;
        bool isEnabled = HLogCore.IsLogEnabled;
        toggleLogEnableBtn.text = isEnabled ? "Log: ON" : "Log: OFF";
        if (isEnabled)
        {
            toggleLogEnableBtn.AddToClassList("hb-toggle-on");
            toggleLogEnableBtn.RemoveFromClassList("hb-toggle-off");
        }
        else
        {
            toggleLogEnableBtn.AddToClassList("hb-toggle-off");
            toggleLogEnableBtn.RemoveFromClassList("hb-toggle-on");
        }
    }

    private void ToggleMasterLogEnable()
    {
        HLogCore.IsLogEnabled = !HLogCore.IsLogEnabled;
        UpdateLogEnableButtonUI();
    }

    private void UpdateFpsWidgetButtonUI()
    {
        if (toggleFpsWidgetBtn == null) return;
        bool isVisible = fpsWidget != null && fpsWidget.style.display != DisplayStyle.None;
        toggleFpsWidgetBtn.text = isVisible ? "FPS: ON" : "FPS: OFF";
        if (isVisible)
        {
            toggleFpsWidgetBtn.AddToClassList("hb-toggle-on");
            toggleFpsWidgetBtn.RemoveFromClassList("hb-toggle-off");
        }
        else
        {
            toggleFpsWidgetBtn.AddToClassList("hb-toggle-off");
            toggleFpsWidgetBtn.RemoveFromClassList("hb-toggle-on");
        }
    }

    private void UpdateAutoScrollButtonUI()
    {
        if (toggleAutoScrollBtn == null) return;
        toggleAutoScrollBtn.text = autoScroll ? "Scroll: ON" : "Scroll: OFF";
        if (autoScroll)
        {
            toggleAutoScrollBtn.AddToClassList("hb-toggle-on");
            toggleAutoScrollBtn.RemoveFromClassList("hb-toggle-off");
        }
        else
        {
            toggleAutoScrollBtn.AddToClassList("hb-toggle-off");
            toggleAutoScrollBtn.RemoveFromClassList("hb-toggle-on");
        }
    }

    private void ToggleAutoScroll()
    {
        AutoScroll = !AutoScroll;
    }

    private void ToggleFpsWidget()
    {
        if (fpsWidget == null) return;
        bool isVisible = fpsWidget.style.display != DisplayStyle.None;
        fpsWidget.style.display = isVisible ? DisplayStyle.None : DisplayStyle.Flex;
        UpdateFpsWidgetButtonUI();
    }

    private void RefreshChannelToggles()
    {
        if (channelTogglesContainer == null) return;
        channelTogglesContainer.Clear();

        // 실제 채널만 칩으로 보인다. Debug.Log("#Foo# …")처럼 로그 문자열에서 생긴 태그는 채널이 아니라서
        // 칩을 만들면 채널 객체만 생기고 꺼도 그 로그는 막히지 않는다
        var channelTags = HLogCore.ChannelTags;
        if (channelTags.Count == 0)
        {
            HLogCore.DiscoverAllChannels();
            channelTags = HLogCore.ChannelTags;
        }

        foreach (var tag in channelTags)
        {
            string tagName = tag;
            var channel = HLogCore.GetChannel(tagName);
            bool isChEnabled = channel.Enabled;

            var chipBtn = new Button();
            chipBtn.text = isChEnabled ? $"{tagName}: ON" : $"{tagName}: OFF";
            chipBtn.AddToClassList("hb-channel-chip");
            chipBtn.AddToClassList(isChEnabled ? "hb-toggle-on" : "hb-toggle-off");

            chipBtn.clicked += () =>
            {
                channel.Enabled = !channel.Enabled;
                bool nowEnabled = channel.Enabled;
                chipBtn.text = nowEnabled ? $"{tagName}: ON" : $"{tagName}: OFF";
                if (nowEnabled)
                {
                    chipBtn.AddToClassList("hb-toggle-on");
                    chipBtn.RemoveFromClassList("hb-toggle-off");
                }
                else
                {
                    chipBtn.AddToClassList("hb-toggle-off");
                    chipBtn.RemoveFromClassList("hb-toggle-on");
                }
            };

            channelTogglesContainer.Add(chipBtn);
        }
    }

    #endregion

    private void HandleWatchUpdated(string key, string value)
    {
        UpdateWatchButtonCount();

        if (watchScrollView == null) return;
        if (!IsConsoleOpen)
        {
            isWatchesDirty = true;
            return;
        }

        if (watchRowMap.TryGetValue(key, out var rowInfo))
        {
            rowInfo.valLabel.text = value;
            rowInfo.timeLabel.text = DateTime.Now.ToString("HH:mm:ss");
        }
        else
        {
            AddWatchElement(key, value, DateTime.Now);
        }
    }

    private void HandleWatchRemoved(string key)
    {
        UpdateWatchButtonCount();

        if (watchScrollView == null) return;
        if (!IsConsoleOpen)
        {
            isWatchesDirty = true;
            return;
        }

        // 지워진 키의 행만 제거 (owner 파괴로 여러 개가 한꺼번에 지워져도 전체를 다시 만들지 않음)
        if (watchRowMap.TryGetValue(key, out var rowInfo))
        {
            rowInfo.row.RemoveFromHierarchy();
            watchRowMap.Remove(key);
        }
    }

    private void RefreshAllWatches()
    {
        if (watchScrollView == null) return;

        watchScrollView.Clear();
        watchRowMap.Clear();

        var map = HLogCore.Watches;
        foreach (var kvp in map)
        {
            AddWatchElement(kvp.Key, kvp.Value.Value, kvp.Value.Timestamp);
        }

        UpdateWatchButtonCount();
    }

    /// <summary>
    /// 남아 있는 Watch 행을 재사용해 코어 상태와 맞춘다: 없어진 키만 지우고, 바뀐 값만 고치고, 새 키만 추가한다.
    /// </summary>
    private void SyncWatches()
    {
        if (watchScrollView == null) return;

        var map = HLogCore.Watches;
        List<string> removed = null;
        foreach (var kvp in watchRowMap)
        {
            if (!map.ContainsKey(kvp.Key)) (removed ??= new List<string>()).Add(kvp.Key);
        }
        if (removed != null)
        {
            foreach (var key in removed)
            {
                watchRowMap[key].row.RemoveFromHierarchy();
                watchRowMap.Remove(key);
            }
        }

        foreach (var kvp in map)
        {
            if (watchRowMap.TryGetValue(kvp.Key, out var rowInfo))
            {
                if (rowInfo.valLabel.text != kvp.Value.Value)
                {
                    rowInfo.valLabel.text = kvp.Value.Value;
                    rowInfo.timeLabel.text = kvp.Value.Timestamp.ToString("HH:mm:ss");
                }
            }
            else
            {
                AddWatchElement(kvp.Key, kvp.Value.Value, kvp.Value.Timestamp);
            }
        }

        UpdateWatchButtonCount();
    }

    private void AddWatchElement(string key, string value, DateTime time)
    {
        var row = new VisualElement();
        row.AddToClassList("hb-watch-row");

        var keyLabel = new Label(key);
        keyLabel.AddToClassList("hb-watch-key");

        var valLabel = new Label(value);
        valLabel.AddToClassList("hb-watch-val");

        var timeLabel = new Label(time.ToString("HH:mm:ss"));
        timeLabel.AddToClassList("hb-watch-time");

        row.Add(keyLabel);
        row.Add(valLabel);
        row.Add(timeLabel);

        watchScrollView.Add(row);
        watchRowMap[key] = (row, valLabel, timeLabel);
    }

    private void UpdateWatchButtonCount()
    {
        if (viewWatchBtn == null) return;
        int count = HLogCore.WatchCount;
        if (count == shownWatchCount) return;
        shownWatchCount = count;
        viewWatchBtn.text = $"Watch [{count}]";
    }

    #endregion

    #region Tag Filter (dropdown)

    /// <summary>예전 UXML의 요소(legacy)를 같은 자리 · 같은 클래스의 새 요소로 바꾼다. legacy가 없으면 null.</summary>
    private static T ReplaceLegacyElement<T>(VisualElement legacy, Func<T> create) where T : VisualElement
    {
        if (legacy == null || legacy.parent == null) return null;
        var element = create();
        // ScrollView 내장 클래스(unity-…)는 옮기지 않는다 (테마 선택자가 새 요소에 먹지 않게)
        foreach (var className in legacy.GetClasses())
        {
            if (!className.StartsWith("unity-", StringComparison.Ordinal)) element.AddToClassList(className);
        }
        var parent = legacy.parent;
        parent.Insert(parent.IndexOf(legacy), element);
        legacy.RemoveFromHierarchy();
        return element;
    }

    private void HandleTagDiscovered(string tag)
    {
        // 버튼 글자(보이는 태그 수 / 전체)만 바뀐다. 열린 목록은 다음에 열 때 다시 만든다
        UpdateTagFilterButtonText();
    }

    private void SyncTags()
    {
        UpdateTagFilterButtonText();
    }

    /// <summary>드롭다운에 보일 태그 키: 알려진 태그 + 태그 없는 로그가 있으면 [Untagged]. 이름순</summary>
    private List<string> CollectTagKeys()
    {
        var keys = new List<string>(HLogCore.KnownTags);
        keys.Sort(StringComparer.OrdinalIgnoreCase);
        if (HLogCore.HasUntaggedLogs) keys.Insert(0, ConsoleLogList.UntaggedKey);
        return keys;
    }

    private void UpdateTagFilterButtonText()
    {
        if (tagFilterBtn == null) return;
        if (logList.HiddenTags.Count == 0)
        {
            tagFilterBtn.text = "Tags: All";
            tagFilterBtn.RemoveFromClassList("hb-tag-btn-active");
            return;
        }

        var keys = CollectTagKeys();
        int visible = 0;
        foreach (var key in keys)
        {
            if (!logList.IsTagHidden(key)) visible++;
        }
        tagFilterBtn.text = $"Tags: {visible}/{keys.Count}";
        tagFilterBtn.AddToClassList("hb-tag-btn-active");
    }

    private void ToggleTagPopup()
    {
        if (tagPopup != null) CloseTagPopup();
        else OpenTagPopup();
    }

    private void OpenTagPopup()
    {
        if (tagFilterBtn == null || consoleWindow == null) return;
        CloseTagPopup();

        tagPopup = new VisualElement { name = "tagPopup" };
        tagPopup.AddToClassList("hb-tag-popup");
        // 1.4 이하 USS 사본(Console Style Sheet)에는 .hb-tag-popup 규칙이 없다 → 자리 잡기에 꼭 필요한 값은 코드로
        tagPopup.style.position = Position.Absolute;
        tagPopup.style.width = TagPopupWidth;

        tagPopupSearch = new TextField { name = "tagPopupSearch" };
        tagPopupSearch.AddToClassList("hb-search-field");
        tagPopupSearch.AddToClassList("hb-tag-popup-search");
        tagPopupSearch.value = tagPopupQuery;
        onTagSearchChanged ??= evt =>
        {
            tagPopupQuery = evt.newValue ?? string.Empty;
            RebuildTagPopupList();
        };
        tagPopupSearch.RegisterValueChangedCallback(onTagSearchChanged);
        tagPopup.Add(tagPopupSearch);

        var buttons = new VisualElement();
        buttons.AddToClassList("hb-tag-popup-buttons");
        var allBtn = new Button(() => { logList.ShowAllTags(); OnTagFilterChanged(); }) { text = "All" };
        var noneBtn = new Button(() => { logList.HideTags(CollectTagKeys()); OnTagFilterChanged(); }) { text = "None" };
        var closeBtn = new Button(CloseTagPopup) { text = "Close" };
        foreach (var b in new[] { allBtn, noneBtn, closeBtn })
        {
            b.AddToClassList("hb-tag-btn");
            buttons.Add(b);
        }
        tagPopup.Add(buttons);

        tagPopupList = new ScrollView(ScrollViewMode.Vertical);
        tagPopupList.AddToClassList("hb-tag-popup-list");
        tagPopup.Add(tagPopupList);

        tagPopupCounts = logList.CountByTag();
        RebuildTagPopupList();

        // 버튼 바로 아래 (콘솔 창 좌표)
        consoleWindow.Add(tagPopup);
        Rect btn = tagFilterBtn.worldBound;
        Vector2 local = consoleWindow.WorldToLocal(new Vector2(btn.xMin, btn.yMax));
        float windowWidth = consoleWindow.layout.width;
        float left = local.x;
        if (!float.IsNaN(windowWidth) && windowWidth > 0f) left = Mathf.Clamp(left, 4f, Mathf.Max(4f, windowWidth - TagPopupWidth - 4f));
        tagPopup.style.left = left;
        tagPopup.style.top = local.y + 2f;
        tagFilterBtn.AddToClassList("hb-tag-filter-open");
    }

    private const float TagPopupWidth = 300f;

    private void CloseTagPopup()
    {
        if (tagPopup == null) return;
        if (tagPopupSearch != null && onTagSearchChanged != null) tagPopupSearch.UnregisterValueChangedCallback(onTagSearchChanged);
        tagPopup.RemoveFromHierarchy();
        tagPopup = null;
        tagPopupSearch = null;
        tagPopupList = null;
        tagPopupCounts = null;
        tagFilterBtn?.RemoveFromClassList("hb-tag-filter-open");
    }

    /// <summary>검색어에 맞는 태그만 줄로 (체크 + Only). All · None은 검색과 무관하게 전체 (에디터 창과 같음)</summary>
    private void RebuildTagPopupList()
    {
        if (tagPopupList == null) return;
        tagPopupList.Clear();
        tagPopupKeys.Clear();

        foreach (var key in CollectTagKeys())
        {
            if (!string.IsNullOrEmpty(tagPopupQuery) && key.IndexOf(tagPopupQuery, StringComparison.OrdinalIgnoreCase) < 0) continue;
            tagPopupKeys.Add(key);

            int count = 0;
            tagPopupCounts?.TryGetValue(key, out count);
            string capturedKey = key;
            var line = new VisualElement();
            line.AddToClassList("hb-tag-popup-row");
            var toggle = new Toggle($"{key}  ({count})") { value = !logList.IsTagHidden(key) };
            toggle.AddToClassList("hb-tag-popup-item");
            toggle.RegisterValueChangedCallback(evt =>
            {
                logList.SetTagHidden(capturedKey, !evt.newValue);
                OnTagFilterChanged(rebuildPopup: false);
            });
            var onlyBtn = new Button(() => { logList.ShowOnly(capturedKey, CollectTagKeys()); OnTagFilterChanged(); }) { text = "Only" };
            onlyBtn.AddToClassList("hb-tag-btn");
            onlyBtn.AddToClassList("hb-tag-popup-only");
            line.Add(toggle);
            line.Add(onlyBtn);
            tagPopupList.Add(line);
        }

        if (tagPopupKeys.Count == 0)
        {
            var empty = new Label(string.IsNullOrEmpty(tagPopupQuery) ? "No tags yet." : "No matching tags.");
            empty.AddToClassList("hb-tag-popup-empty");
            tagPopupList.Add(empty);
        }
    }

    private void OnTagFilterChanged(bool rebuildPopup = true)
    {
        UpdateTagFilterButtonText();
        if (rebuildPopup) RebuildTagPopupList();
        OnLogFilterChanged();
    }

    // 바깥을 누르면 태그 목록을 닫는다 (목록 · 버튼 안은 그대로)
    private void OnConsolePointerDown(PointerDownEvent evt)
    {
        if (tagPopup == null) return;
        if (evt.target is VisualElement target && (tagPopup.Contains(target) || (tagFilterBtn != null && tagFilterBtn.Contains(target)))) return;
        CloseTagPopup();
    }

    #endregion

    #region Search Filtering

    private void OnSearchValueChanged(ChangeEvent<string> evt)
    {
        pendingSearch = evt.newValue ?? string.Empty;
        searchApplyTime = Time.unscaledTime + SearchDelay;
    }

    private void OnSearchKeyDown(KeyDownEvent evt)
    {
        if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
        {
            if (pendingSearch == null && searchField != null) pendingSearch = searchField.value ?? string.Empty;
            ApplyPendingSearch();
        }
    }

    /// <summary>입력이 멈춘 뒤 · Enter · 지우기 버튼: 쌓인 검색어로 거른다 (같은 검색어면 아무것도 안 함)</summary>
    private void ApplyPendingSearch()
    {
        if (pendingSearch == null) return;
        string query = pendingSearch;
        pendingSearch = null;
        if (logList.IsSameSearch(query)) return;
        logList.SetSearch(query);
        OnLogFilterChanged();
    }

    #endregion

    #region Console UI & Logs

    public void OpenConsole()
    {
        if (consoleWindow == null) return;

        bool wasOpen = IsConsoleOpen;
        consoleWindow.RemoveFromClassList("hb-hidden");
        if (!wasOpen)
        {
            SyncOnOpen();
        }
    }

    /// <summary>
    /// 처음 열 때와 닫혀 있는 동안 로그가 바뀌었으면 목록을 코어 기록으로 맞춘다 (보이는 줄만 만들므로 개수와 무관하게 가볍다).
    /// </summary>
    private void SyncOnOpen()
    {
        if (!hasEverOpened || isLogsDirty)
        {
            ResetLogListFromHistory();
            hasEverOpened = true;
            isLogsDirty = false;
        }
        if (isWatchesDirty)
        {
            SyncWatches();
            isWatchesDirty = false;
        }
        if (isTagsDirty)
        {
            SyncTags();
            isTagsDirty = false;
        }
    }

    public void CloseConsole()
    {
        CloseTagPopup();
        // 숨은 창은 뗌 이벤트를 못 받는다
        EndLogListPress();
        if (consoleWindow != null)
        {
            consoleWindow.AddToClassList("hb-hidden");
        }
    }

    public void ToggleConsole()
    {
        if (IsConsoleOpen)
        {
            CloseConsole();
        }
        else
        {
            OpenConsole();
        }
    }

    public void ClearConsole()
    {
        HLogCore.Clear();
        if (detailLabel != null)
        {
            detailLabel.text = "Logs cleared.";
        }
    }

    /// <summary>
    /// 새 로그 자동 스크롤 사용 여부. 켜져 있어도 사용자가 위로 스크롤한 동안은 따라가지 않습니다.
    /// </summary>
    public bool AutoScroll
    {
        get => autoScroll;
        set
        {
            autoScroll = value;
            UpdateAutoScrollButtonUI();
            if (value) ScrollToBottom();
        }
    }

    /// <summary>
    /// 로그 목록의 가장 최신(맨 아래) 위치로 스크롤하고, 다시 새 로그를 따라가도록 합니다.
    /// </summary>
    public void ScrollToBottom()
    {
        isStickToBottom = true;
        if (logListView == null) return;

        // 레이아웃이 끝난 뒤에야 highValue가 갱신되므로 지금 한 번, 다음 틱에 한 번
        SetLogScrollToBottom();
        logListView.schedule.Execute(SetLogScrollToBottom);
    }

    private void SetLogScrollToBottom()
    {
        if (logListScroll == null || logListScroll.verticalScroller == null) return;

        // 예약된 뒤 실행되기 전에 사용자가 위로 스크롤했으면 끌어내리지 않는다. 줄을 누르고 있는 동안도 움직이지 않는다
        if (!isStickToBottom || isPressingLogList) return;

        isProgrammaticScroll = true;
        logListScroll.verticalScroller.value = logListScroll.verticalScroller.highValue;
        isProgrammaticScroll = false;
    }

    private bool IsLogScrollAtBottom()
    {
        var scroller = logListScroll.verticalScroller;
        return scroller.highValue <= scroller.lowValue || scroller.value >= scroller.highValue - BottomTolerance;
    }

    private void OnLogScrollValueChanged(float value)
    {
        if (isProgrammaticScroll || logListScroll == null) return;

        // 사용자가 위로 올리면 따라가기를 멈추고, 다시 맨 아래로 내리면 재개
        isStickToBottom = IsLogScrollAtBottom();
    }

    private void OnLogContentGeometryChanged(GeometryChangedEvent evt)
    {
        // 줄 수가 바뀌어 내용 높이가 바뀌었을 때, 맨 아래를 보고 있었다면 따라 내려간다
        if (autoScroll && isStickToBottom && evt.oldRect.height != evt.newRect.height)
        {
            SetLogScrollToBottom();
            logListScroll?.schedule.Execute(SetLogScrollToBottom);
        }
    }

    public void SetFilter(int filterIndex)
    {
        SetFilter((LogFilter)filterIndex);
    }

    private void SetFilter(LogFilter filter)
    {
        logList.SetLevel((ConsoleLevelFilter)filter);
        UpdateFilterButtonStyles();
        OnLogFilterChanged();
    }

    private void UpdateFilterButtonStyles()
    {
        filterAllButton?.RemoveFromClassList("hb-filter-active");
        filterInfoButton?.RemoveFromClassList("hb-filter-active");
        filterWarnButton?.RemoveFromClassList("hb-filter-active");
        filterErrorButton?.RemoveFromClassList("hb-filter-active");

        switch (logList.Level)
        {
            case ConsoleLevelFilter.All:
                filterAllButton?.AddToClassList("hb-filter-active");
                break;
            case ConsoleLevelFilter.Info:
                filterInfoButton?.AddToClassList("hb-filter-active");
                break;
            case ConsoleLevelFilter.Warning:
                filterWarnButton?.AddToClassList("hb-filter-active");
                break;
            case ConsoleLevelFilter.Error:
                filterErrorButton?.AddToClassList("hb-filter-active");
                break;
        }
    }

    // ---- 가상화 로그 목록 ----

    /// <summary>한 줄 요소: 라벨을 처음 한 번 만들고 bind 때 글자 · 클래스만 바꾼다</summary>
    private sealed class LogRowView : VisualElement
    {
        public readonly Label Time = new Label();
        public readonly Label Type = new Label();
        public readonly Label Tag = new Label();
        public readonly Label Message = new Label();
        public HLogCore.LogEntry Entry;

        public LogRowView()
        {
            AddToClassList("hb-log-row");
            Time.AddToClassList("hb-log-time");
            Type.AddToClassList("hb-log-type-tag");
            Tag.AddToClassList("hb-log-channel-tag");
            Message.AddToClassList("hb-log-message");
            Add(Time);
            Add(Type);
            Add(Tag);
            Add(Message);
        }
    }

    private void SetupLogListView()
    {
        if (logListView == null) return;

        logListView.AddToClassList("hb-log-scroll");
        logListView.virtualizationMethod = CollectionVirtualizationMethod.FixedHeight;
        logListView.fixedItemHeight = LogRowHeight;
        // 선택은 직접 관리한다 (목록이 앞에서 밀려나도 인덱스가 아니라 로그로 기억)
        logListView.selectionType = SelectionType.None;
        logListView.horizontalScrollingEnabled = false;
        logListView.showAlternatingRowBackgrounds = AlternatingRowBackground.None;
        logListView.makeNoneElement = () => new VisualElement();
        logListView.makeItem = MakeLogRow;
        logListView.bindItem = BindLogRow;
        logListView.itemsSource = logList.Visible;
        logListScroll = logListView.Q<ScrollView>();
    }

    private VisualElement MakeLogRow() => new LogRowView();

    private void BindLogRow(VisualElement element, int index)
    {
        var row = (LogRowView)element;
        var visible = logList.Visible;
        if ((uint)index >= (uint)visible.Count)
        {
            // 바인딩이 목록보다 앞선 경우: 지난 글자가 남지 않게 비운다
            row.Entry = null;
            row.Time.text = string.Empty;
            row.Type.text = string.Empty;
            row.Tag.style.display = DisplayStyle.None;
            row.Message.text = string.Empty;
            row.RemoveFromClassList("hb-log-row-selected");
            return;
        }

        var entry = visible[index];
        row.Entry = entry;
        row.Time.text = entry.TimeString;

        bool warn = entry.LogType == LogType.Warning;
        bool error = entry.LogType == LogType.Error || entry.LogType == LogType.Exception || entry.LogType == LogType.Assert;
        row.Type.text = error ? "[ERR]" : warn ? "[WARN]" : "[INFO]";
        row.Type.EnableInClassList("hb-type-error", error);
        row.Type.EnableInClassList("hb-type-warn", warn);
        row.Type.EnableInClassList("hb-type-info", !error && !warn);

        if (string.IsNullOrEmpty(entry.Tag))
        {
            row.Tag.style.display = DisplayStyle.None;
        }
        else
        {
            if (!tagLabelCache.TryGetValue(entry.Tag, out string tagText))
            {
                tagText = $"[{entry.Tag}]";
                tagLabelCache[entry.Tag] = tagText;
            }
            row.Tag.text = tagText;
            row.Tag.style.display = DisplayStyle.Flex;
        }

        row.Message.text = entry.SingleLineMessage;
        // Assert는 예전처럼 본문 색은 일반 (종류 표시만 ERR)
        row.Message.EnableInClassList("hb-text-error", entry.LogType == LogType.Error || entry.LogType == LogType.Exception);
        row.Message.EnableInClassList("hb-text-warn", warn);
        row.Message.EnableInClassList("hb-text-info", !warn && entry.LogType != LogType.Error && entry.LogType != LogType.Exception);

        row.EnableInClassList("hb-log-row-selected", ReferenceEquals(entry, selectedEntry));
    }

    private void OnLogListPointerDown(PointerDownEvent evt)
    {
        if (!evt.isPrimary) return;
        // 줄 위가 아니면(스크롤바 · 빈 곳) 고를 것이 없으니 멈추지 않는다
        var row = FindLogRow(evt.target as VisualElement);
        if (row == null || row.Entry == null) return;
        isPressingLogList = true;
        pressPointerId = evt.pointerId;
        pressPosition = evt.position;
        pressStartTime = Time.unscaledTime;
        pressEntry = row.Entry;
    }

    private void OnConsolePointerMove(PointerMoveEvent evt)
    {
        if (!isPressingLogList || evt.pointerId != pressPointerId) return;
        // 끌어서 스크롤하기 시작하면 탭이 아니다 → 고르지 않고, 멈춰 둔 목록 갱신도 바로 풀어 스크롤과 내용이 어긋나지 않게
        if (((Vector2)evt.position - pressPosition).sqrMagnitude > TapMoveTolerance * TapMoveTolerance) EndLogListPress();
    }

    private void OnConsolePointerUp(PointerUpEvent evt)
    {
        if (!isPressingLogList || evt.pointerId != pressPointerId) return;
        var entry = pressEntry;
        bool isTap = entry != null && ((Vector2)evt.position - pressPosition).sqrMagnitude <= TapMoveTolerance * TapMoveTolerance;
        EndLogListPress();
        if (isTap) SelectLogEntry(entry);
    }

    private void OnConsolePointerCancel(PointerCancelEvent evt)
    {
        if (isPressingLogList && evt.pointerId == pressPointerId) EndLogListPress();
    }

    /// <summary>누름이 끝남: 멈춰 둔 목록 갱신 · 자동 스크롤을 다음 Update에서 이어 간다</summary>
    private void EndLogListPress()
    {
        if (!isPressingLogList) return;
        isPressingLogList = false;
        pressPointerId = -1;
        pressEntry = null;
        if (autoScroll && isStickToBottom && logListView != null) logListView.schedule.Execute(SetLogScrollToBottom);
    }

    private static LogRowView FindLogRow(VisualElement element)
    {
        for (var e = element; e != null; e = e.parent)
        {
            if (e is LogRowView row) return row;
            if (e is ListView) break;
        }
        return null;
    }

    private void SelectLogEntry(HLogCore.LogEntry entry)
    {
        if (entry == null) return;
        selectedEntry = entry;
        UpdateSelectedRowStyles();

        // 디테일 패널이 숨겨져 있었다면 자동으로 표시
        if (isDetailCollapsed)
        {
            SetDetailCollapsed(false);
        }

        if (detailLabel != null)
        {
            string tagInfo = !string.IsNullOrEmpty(entry.Tag) ? $" [{entry.Tag}]" : "";
            string details = $"[{entry.LogType}]{tagInfo} {entry.TimeString}\n{entry.Message}";

            string cleanedStack = HLogCore.FilterStackTrace(entry.StackTrace);
            if (!string.IsNullOrEmpty(cleanedStack))
            {
                details += $"\n\n--- Stack Trace ---\n{cleanedStack}";
            }
            detailLabel.text = details;
        }
    }

    /// <summary>만들어진 줄(보이는 것만)의 선택 표시만 다시 칠한다</summary>
    private void UpdateSelectedRowStyles()
    {
        if (logListView == null) return;
        logListView.Query<LogRowView>().ForEach(row => row.EnableInClassList("hb-log-row-selected", row.Entry != null && ReferenceEquals(row.Entry, selectedEntry)));
    }

    /// <summary>코어 기록 전체로 목록을 다시 만든다 (처음 열 때 · 닫혀 있는 동안 바뀌었을 때)</summary>
    private void ResetLogListFromHistory()
    {
        if (logListView == null) return;

        var history = HLogCore.History;
        logList.ResetFrom(history, HLogCore.MaxLogCount);
        if (selectedEntry != null && logList.Visible.IndexOf(selectedEntry) < 0 && !ContainsReference(history, selectedEntry))
        {
            selectedEntry = null;
        }
        removedFrontRows = 0;
        RefreshLogListView();
        UpdateOpenButtonText(history.Count);
        UpdateTagFilterButtonText();
        if (autoScroll && isStickToBottom) ScrollToBottom();
    }

    private static bool ContainsReference(IReadOnlyList<HLogCore.LogEntry> list, HLogCore.LogEntry entry)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(list[i], entry)) return true;
        }
        return false;
    }

    /// <summary>필터(레벨 · 태그 · 검색)가 바뀐 뒤: 보이는 목록이 바뀌었으니 다시 그린다. 맨 아래를 보고 있었으면 맨 아래, 아니면 선택한 줄로</summary>
    private void OnLogFilterChanged()
    {
        removedFrontRows = 0;
        isLogListDirty = false;
        RefreshLogListView();
        if (logListView == null) return;

        if (autoScroll && isStickToBottom)
        {
            ScrollToBottom();
        }
        else if (selectedEntry != null)
        {
            int index = logList.Visible.IndexOf(selectedEntry);
            if (index >= 0) logListView.ScrollToItem(index);
        }
    }

    private void RefreshLogListView()
    {
        if (logListView == null) return;
        // 상한이 바뀌면 보이는 목록이 새 객체가 된다
        if (!ReferenceEquals(logListView.itemsSource, logList.Visible)) logListView.itemsSource = logList.Visible;
        logListView.RefreshItems();
    }

    /// <summary>쌓인 변경을 프레임당 한 번 ListView에 반영 (Update)</summary>
    private void FlushLogListChanges()
    {
        if (!isLogListDirty || logListView == null || isPressingLogList) return;
        isLogListDirty = false;

        RefreshLogListView();

        if (removedFrontRows > 0 && !(autoScroll && isStickToBottom) && logListScroll != null)
        {
            // 위를 보고 있으면 앞에서 빠진 줄만큼 올려 보던 줄이 그대로 보이게
            isProgrammaticScroll = true;
            logListScroll.verticalScroller.value = Mathf.Max(0f, logListScroll.verticalScroller.value - removedFrontRows * LogRowHeight);
            isProgrammaticScroll = false;
        }
        removedFrontRows = 0;
    }

    private void HandleLogAdded(HLogCore.LogEntry entry)
    {
        UpdateOpenButtonText(HLogCore.HistoryCount);

        if (logListView == null) return;
        if (!IsConsoleOpen || !hasEverOpened)
        {
            isLogsDirty = true;
            return;
        }

        // 코드에서 HLogCore.MaxLogCount를 바꿨으면 목록 상한도 따라간다
        if (logList.SetCapacity(HLogCore.MaxLogCount))
        {
            // 보이는 목록이 새 객체가 됐다 → 이번 로그가 필터에 걸려도 다시 바인딩해야 한다
            if (selectedEntry != null && logList.Visible.IndexOf(selectedEntry) < 0) selectedEntry = null;
            removedFrontRows = 0;
            isLogListDirty = true;
        }

        var result = logList.Add(entry);
        if (result.Evicted != null && ReferenceEquals(result.Evicted, selectedEntry))
        {
            selectedEntry = null;
        }
        // 누르는 중인 줄이 밀려났으면 떼도 고르지 않는다
        if (result.Evicted != null && ReferenceEquals(result.Evicted, pressEntry))
        {
            pressEntry = null;
        }
        // 위를 보고 있을 때 지금 보는 위치보다 앞에서 빠진 줄만 스크롤 보정에 센다.
        // 스크롤 값은 프레임 끝에 한 번만 고치므로 이번 프레임에 이미 센 줄만큼 당긴 위치와 비교한다
        if (result.RemovedVisibleIndex >= 0 && logListScroll != null
            && result.RemovedVisibleIndex * LogRowHeight < logListScroll.verticalScroller.value - removedFrontRows * LogRowHeight)
        {
            removedFrontRows++;
        }
        if (result.AddedToVisible || result.RemovedVisibleIndex >= 0)
        {
            isLogListDirty = true;
        }
    }

    private void HandleLogsCleared()
    {
        logList.Clear();
        selectedEntry = null;
        pressEntry = null;
        removedFrontRows = 0;
        isStickToBottom = true;
        isLogsDirty = false;
        isLogListDirty = false;
        RefreshLogListView();
        CloseTagPopup();
        UpdateTagFilterButtonText();

        if (IsConsoleOpen)
            RefreshAllWatches();
        else
            isWatchesDirty = true;

        UpdateOpenButtonText(0);
    }

    private void ToggleDetailSize()
    {
        if (detailPanel == null) return;

        if (isDetailCollapsed)
        {
            SetDetailCollapsed(false);
        }

        isDetailExpanded = !isDetailExpanded;
        if (isDetailExpanded)
        {
            detailPanel.AddToClassList("hb-detail-panel-expanded");
            if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.text = "Normal";
        }
        else
        {
            detailPanel.RemoveFromClassList("hb-detail-panel-expanded");
            if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.text = "Expand";
        }
    }

    private void ToggleDetailCollapsed()
    {
        SetDetailCollapsed(!isDetailCollapsed);
    }

    private void SetDetailCollapsed(bool collapsed)
    {
        if (detailPanel == null) return;
        isDetailCollapsed = collapsed;
        if (isDetailCollapsed)
        {
            detailPanel.RemoveFromClassList("hb-detail-panel-expanded");
            detailPanel.AddToClassList("hb-detail-panel-collapsed");
            if (collapseDetailBtn != null) collapseDetailBtn.text = "Show";
            if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.style.display = DisplayStyle.None;
        }
        else
        {
            detailPanel.RemoveFromClassList("hb-detail-panel-collapsed");
            if (isDetailExpanded)
            {
                detailPanel.AddToClassList("hb-detail-panel-expanded");
                if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.text = "Normal";
            }
            else
            {
                if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.text = "Expand";
            }
            if (collapseDetailBtn != null) collapseDetailBtn.text = "Hide";
            if (toggleDetailSizeBtn != null) toggleDetailSizeBtn.style.display = DisplayStyle.Flex;
        }
    }

    private void CopySelectedDetail()
    {
        if (detailLabel != null && !string.IsNullOrEmpty(detailLabel.text))
        {
            GUIUtility.systemCopyBuffer = detailLabel.text;
        }
    }

    private void UpdateOpenButtonText(int count)
    {
        if (openButton == null || count == shownLogCount) return;
        shownLogCount = count;
        openButton.text = $"Logs [{count}]";
    }

    #endregion
#else
    // USE_HLOG가 없으면 콘솔은 동작하지 않는다. 씬·프리팹에 배치된 컴포넌트도 바로 꺼지고, 공개 API는 아무것도 하지 않는다.
    public bool IsConsoleOpen => false;
#if UNITY_6000_5_OR_NEWER
    public PanelRenderer PanelRendererComponent => GetComponent<PanelRenderer>();
#endif
    public UIDocument Document => GetComponent<UIDocument>();
    public VisualElement RootElement => null;

    public bool AutoScroll
    {
        get => autoScroll;
        set => autoScroll = value;
    }

    private void Awake()
    {
        enabled = false;
    }

    public void OpenConsole() { }
    public void CloseConsole() { }
    public void ToggleConsole() { }
    public void ClearConsole() { }
    public void ScrollToBottom() { }
    public void SetFilter(int filterIndex) { }
    public void AddExternalView(string viewName, VisualElement content) { }
    public void RemoveExternalView(string viewName) { }
    public void ShowExternalView(string viewName) { }
    public bool IsExternalViewActive(string viewName) => false;
#endif
}
