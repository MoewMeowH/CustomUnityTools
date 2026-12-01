#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif
using System.Reflection;
using InGameConsoleSystem;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// 인게임 콘솔 진입점. USE_HLOG 심볼이 있을 때만 동작하며(에디터 포함), 없으면 모든 API가 아무것도 하지 않습니다.
/// 공개 API는 메인 스레드 전용입니다 (다른 스레드에서 호출하면 처리하지 않고 처음 한 번만 에러 로그).
/// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
[AutoStaticsCleanup]
#endif
public static partial class InGameConsole
{
#if USE_HLOG
    private static HB_InGameConsoleUI s_UIInstance;
    private static PanelSettings s_DefaultPanelSettings;
    private static bool s_IsInitialized = false;
    // UI Scale 캐시 (음수 = 아직 안 읽음). 콘솔 UI가 매 프레임 비교하므로 PlayerPrefs를 매번 읽지 않는다
    private static float s_UiScale = -1f;
#endif

    public static bool IsInitialized
    {
#if USE_HLOG
        get => s_IsInitialized;
#else
        get => false;
#endif
    }

    public static HB_InGameConsoleUI Instance
    {
        get
        {
#if USE_HLOG
            if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return null;
            if (s_UIInstance == null)
            {
#if UNITY_2023_1_OR_NEWER
                s_UIInstance = Object.FindAnyObjectByType<HB_InGameConsoleUI>();
#else
                s_UIInstance = Object.FindObjectOfType<HB_InGameConsoleUI>();
#endif
            }
            return s_UIInstance;
#else
            return null;
#endif
        }
    }

#if USE_HLOG
#if !(UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER)
#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticsOnDomainReload()
    {
        s_UIInstance = null;
        s_DefaultPanelSettings = null;
        s_IsInitialized = false;
        s_UiScale = -1f;
    }
#endif
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitializeOnGameStart()
    {
        var settings = InGameConsoleSettings.Instance;
        if (settings != null && settings.InitMode == ConsoleInitMode.AutoOnGameStart)
        {
            Initialize();
        }
    }
#endif

    public static void Initialize()
    {
#if USE_HLOG
        if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return;
        if (s_IsInitialized) return;

        HLogCore.Initialize();

        var settings = InGameConsoleSettings.Instance;
        if (settings != null && settings.AutoCreateUI)
        {
            EnsureUIInstance();
        }

        s_IsInitialized = true;
#endif
    }

    public static HB_InGameConsoleUI EnsureUIInstance()
    {
#if USE_HLOG
        if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return null;
        if (Instance != null)
        {
            return s_UIInstance;
        }

        var settings = InGameConsoleSettings.Instance;
        var go = new GameObject("[InGameConsole]");
        // 비활성으로 만들어 Awake를 미룬다 → 프로젝트 설정을 넣은 뒤 켠다 (씬에 직접 놓은 콘솔은 인스펙터 값을 그대로 씀)
        go.SetActive(false);

        try
        {
            // 테마를 먼저 채운 PanelSettings를 연결해야 "No Theme Style Sheet" 경고가 나지 않는다
            var panelSettings = ResolvePanelSettings(settings);
            var visualTree = ResolveVisualTree(settings);

#if UNITY_6000_5_OR_NEWER
            // Unity 6.5+ 권장 PanelRenderer 컴포넌트 생성 (UIDocument 대체)
            var panelRenderer = go.AddComponent<PanelRenderer>();
            panelRenderer.sortingOrder = 9999;
            panelRenderer.panelSettings = panelSettings;
            panelRenderer.visualTreeAsset = visualTree;
#else
            var uiDoc = go.AddComponent<UIDocument>();
            uiDoc.sortingOrder = 9999;
            uiDoc.panelSettings = panelSettings;
            uiDoc.visualTreeAsset = visualTree;
#endif

            s_UIInstance = go.AddComponent<HB_InGameConsoleUI>();
            s_UIInstance.ApplyProjectSettings(settings);

            bool shouldDontDestroy = settings == null || settings.PersistAcrossScenes;
            if (shouldDontDestroy)
            {
                Object.DontDestroyOnLoad(go);
            }
        }
        catch
        {
            // 붙이는 중에 실패하면 비활성 GameObject가 남지 않게 지운다 (다음 호출이 다시 만든다)
            s_UIInstance = null;
            Object.Destroy(go);
            throw;
        }

        go.SetActive(true);
        return s_UIInstance;
#else
        return null;
#endif
    }

#if USE_HLOG
    /// <summary>
    /// 사용할 PanelSettings를 결정합니다. 설정에 지정된 것이 없으면 코드로 만든 기본 PanelSettings를 씁니다.
    /// (패키지에 .asset을 두면 상위 Unity 버전에서 저장된 직렬화 형식을 하위 버전이 읽지 못하므로 코드로 생성)
    /// 반환 전에 테마를 채우므로 UIDocument/PanelRenderer에 바로 연결해도 됩니다.
    /// </summary>
    internal static PanelSettings ResolvePanelSettings(InGameConsoleSettings settings)
    {
        if (settings != null && settings.PanelSettings != null)
        {
            EnsureThemeStyleSheet(settings.PanelSettings);
            return settings.PanelSettings;
        }

        return GetDefaultPanelSettings();
    }

    // 런타임은 Resources를 쓰지 않는다: UXML · USS · 테마는 설정 에셋의 직렬화 참조로만 읽는다
    // (빌드에서는 빌드 처리기가 사본의 빈 참조를 패키지 기본값으로 채움, 에디터에서는 패키지 기본값을 GUID로 찾음)
    internal static VisualTreeAsset ResolveVisualTree(InGameConsoleSettings settings)
    {
        if (settings != null && settings.ConsoleVisualTree != null)
            return settings.ConsoleVisualTree;
#if UNITY_EDITOR
        return InGameConsoleSettings.LoadPackageDefault<VisualTreeAsset>(InGameConsoleSettings.DefaultVisualTreeGuid);
#else
        WarnMissingUiAssetsOnce();
        return null;
#endif
    }

    internal static StyleSheet ResolveStyleSheet(InGameConsoleSettings settings)
    {
        if (settings != null && settings.ConsoleStyleSheet != null)
            return settings.ConsoleStyleSheet;
#if UNITY_EDITOR
        return InGameConsoleSettings.LoadPackageDefault<StyleSheet>(InGameConsoleSettings.DefaultStyleSheetGuid);
#else
        WarnMissingUiAssetsOnce();
        return null;
#endif
    }

    internal static ThemeStyleSheet ResolveTheme(InGameConsoleSettings settings)
    {
        if (settings != null && settings.ThemeStyleSheet != null)
            return settings.ThemeStyleSheet;
#if UNITY_EDITOR
        return InGameConsoleSettings.LoadPackageDefault<ThemeStyleSheet>(InGameConsoleSettings.DefaultThemeGuid);
#else
        WarnMissingUiAssetsOnce();
        return null;
#endif
    }

#if !UNITY_EDITOR
    private static bool s_WarnedMissingUiAssets;

    // 빌드 처리기를 거치지 않은 빌드 (예: 빌드 뒤에 심볼만 바꾼 경우)
    private static void WarnMissingUiAssetsOnce()
    {
        if (s_WarnedMissingUiAssets) return;
        s_WarnedMissingUiAssets = true;
        Debug.LogError("[InGameConsole] Console UI assets (UXML/USS/theme) are not in this build. The console build step adds them only when " +
                       "it sees USE_HLOG in the platform or active Build Profile defines. If USE_HLOG is passed another way " +
                       "(e.g. BuildPlayerOptions.extraScriptingDefines), set the environment variable HB_IGC_INCLUDE=1 for the build.");
    }
#endif

    private static PanelSettings GetDefaultPanelSettings()
    {
        if (s_DefaultPanelSettings != null) return s_DefaultPanelSettings;

        var panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
        panelSettings.name = "HB_RuntimePanelSettings";
        // 배율은 콘솔 UI가 화면 · dpi · UI Scale에 맞춰 직접 넣는다 (ComputePanelScale)
        panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
        panelSettings.scale = ComputePanelScale(Screen.width, CurrentRenderDpi(), Application.isMobilePlatform, UiScale);
        panelSettings.sortingOrder = 1000;
        EnsureThemeStyleSheet(panelSettings);

        // 테마를 못 찾은 경우에도 경고가 반복되지 않도록 (코드로 만든 기본 객체에만 적용).
        // 비공개 필드라 Unity 버전에 따라 없을 수 있으며, 없으면 경고 억제만 빠진다.
        try
        {
            var field = typeof(PanelSettings).GetField("m_DisableNoThemeWarning", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            field?.SetValue(panelSettings, true);
        }
        catch (System.Exception)
        {
            // 경고 억제 실패는 동작에 영향이 없다
        }

        s_DefaultPanelSettings = panelSettings;
        return panelSettings;
    }

    /// <summary>
    /// 테마가 비어 있으면 설정의 테마(비우면 패키지 기본 HB_DefaultRuntimeTheme.tss)를 채웁니다.
    /// </summary>
    internal static void EnsureThemeStyleSheet(PanelSettings panelSettings)
    {
        if (panelSettings == null || panelSettings.themeStyleSheet != null) return;

        var theme = ResolveTheme(InGameConsoleSettings.Instance);
        if (theme != null)
            panelSettings.themeStyleSheet = theme;
    }

    internal static float CurrentRenderDpi()
    {
        var display = Display.main;
        return RenderDpi(Screen.dpi, Screen.width, Screen.height,
            display != null ? display.systemWidth : 0, display != null ? display.systemHeight : 0);
    }

    /// <summary>코드가 만든 기본 패널 설정인지 (UI Scale은 이때만 적용)</summary>
    internal static bool IsDefaultPanelSettings(PanelSettings panelSettings)
    {
        return panelSettings != null && panelSettings == s_DefaultPanelSettings;
    }
#endif

    public const float MinUiScale = 0.5f;
    public const float MaxUiScale = 2f;
    internal const string UiScalePrefsKey = "HB_InGameConsole.UiScale";
    private const float ReferenceWidth = 1200f;
    private const float ReferenceDpi = 160f;

    /// <summary>
    /// 콘솔 크기 배수 (0.5~2). 인게임에서 바꾼 값(PlayerPrefs)이 있으면 그 값, 없으면 설정 에셋 값 (처음 읽을 때).
    /// 바꾸면 떠 있는 콘솔에 다음 프레임에 반영되고 PlayerPrefs에 남습니다. 메인 스레드 전용, USE_HLOG가 없으면 1이고 바꿔도 아무것도 하지 않습니다.
    /// 패키지 기본 패널 설정을 쓸 때만 적용됩니다 (설정 에셋에 PanelSettings를 지정했으면 그 설정을 그대로 씀).
    /// </summary>
    public static float UiScale
    {
        get
        {
#if USE_HLOG
            if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return 1f;
            if (s_UiScale < 0f)
            {
                float value = PlayerPrefs.HasKey(UiScalePrefsKey)
                    ? PlayerPrefs.GetFloat(UiScalePrefsKey)
                    : (InGameConsoleSettings.Instance != null ? InGameConsoleSettings.Instance.UiScale : 1f);
                s_UiScale = ClampUiScale(value);
            }
            return s_UiScale;
#else
            return 1f;
#endif
        }
        set
        {
#if USE_HLOG
            if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return;
            s_UiScale = ClampUiScale(value);
            PlayerPrefs.SetFloat(UiScalePrefsKey, s_UiScale);
            PlayerPrefs.Save();
#endif
        }
    }

    /// <summary>인게임에서 바꾼 UI Scale을 지우고 설정 에셋 값으로 돌아갑니다. 메인 스레드 전용.</summary>
    public static void ResetUiScale()
    {
#if USE_HLOG
        if (!HLogCore.RequireMainThread(HLogCore.MainThreadApi.ConsoleUI)) return;
        PlayerPrefs.DeleteKey(UiScalePrefsKey);
        PlayerPrefs.Save();
        s_UiScale = -1f;
#endif
    }

    internal static float ClampUiScale(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value)) return 1f;
        return Mathf.Clamp(value, MinUiScale, MaxUiScale);
    }

    /// <summary>
    /// 기본 패널 배율: 화면 너비 1200 기준 (예전 ScaleWithScreenSize와 같음).
    /// 모바일은 실제 크기가 너무 작아지지 않게 dpi/160 (안드로이드 dp)보다 작게 하지 않는다. 여기에 UI Scale 배수.
    /// </summary>
    internal static float ComputePanelScale(int screenWidth, float dpi, bool mobile, float uiScale)
    {
        float scale = screenWidth > 0 ? screenWidth / ReferenceWidth : 1f;
        if (mobile && dpi > 0f) scale = Mathf.Max(scale, dpi / ReferenceDpi);
        return Mathf.Max(0.1f, scale * ClampUiScale(uiScale));
    }

    /// <summary>
    /// Screen.dpi는 기기 화면 기준이라, 해상도를 낮춰 그리면(Resolution Scaling · Screen.SetResolution) 렌더 픽셀당 dpi로 줄인다.
    /// 회전과 무관하게 긴 변끼리 비교한다. 네이티브 해상도를 모르면 그대로.
    /// </summary>
    internal static float RenderDpi(float dpi, int renderWidth, int renderHeight, int nativeWidth, int nativeHeight)
    {
        int renderLong = Mathf.Max(renderWidth, renderHeight);
        int nativeLong = Mathf.Max(nativeWidth, nativeHeight);
        if (dpi <= 0f || renderLong <= 0 || nativeLong <= 0) return dpi;
        return dpi * Mathf.Min(1f, (float)renderLong / nativeLong);
    }

    public static void Open()
    {
#if USE_HLOG
        var ui = Instance;
        if (ui != null) ui.OpenConsole();
#endif
    }

    public static void Close()
    {
#if USE_HLOG
        var ui = Instance;
        if (ui != null) ui.CloseConsole();
#endif
    }

    public static void Toggle()
    {
#if USE_HLOG
        var ui = Instance;
        if (ui != null) ui.ToggleConsole();
#endif
    }

    public static void ClearLogs() => HLogCore.Clear();

    /// <summary>
    /// 콘솔 상단 탭에 외부 뷰를 붙입니다 (예: HB_Cheat). 콘솔 UI가 없으면 false.
    /// </summary>
    public static bool AddExternalView(string viewName, VisualElement content)
    {
#if USE_HLOG
        var ui = Instance;
        if (ui == null) return false;
        ui.AddExternalView(viewName, content);
        return true;
#else
        return false;
#endif
    }

    public static void RemoveExternalView(string viewName)
    {
#if USE_HLOG
        var ui = Instance;
        if (ui != null) ui.RemoveExternalView(viewName);
#endif
    }

    public static void ShowExternalView(string viewName)
    {
#if USE_HLOG
        var ui = Instance;
        if (ui != null) ui.ShowExternalView(viewName);
#endif
    }

    public static bool IsExternalViewActive(string viewName)
    {
#if USE_HLOG
        var ui = Instance;
        return ui != null && ui.IsExternalViewActive(viewName);
#else
        return false;
#endif
    }
}
