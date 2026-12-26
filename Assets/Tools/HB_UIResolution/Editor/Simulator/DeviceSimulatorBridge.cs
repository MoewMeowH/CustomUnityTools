using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// Device Simulator internal API를 리플렉션으로 부르는 곳은 이 클래스뿐이다. Unity 버전이 바뀌어 멤버가 없어지면
    /// <see cref="FindMissingMembers"/>와 그 검사 테스트가 알린다. Device Simulator는 Unity가 더 손보지 않는 모듈이라 버전마다 다시 확인한다.
    /// <para>6000.3 실측: Play 중 <c>SwapMainWindow</c> · <c>deviceIndex</c> · <c>ChangeScreen</c> 모두 동작한다.
    /// <c>deviceIndex</c>를 바꾸면 safeArea는 바로, Screen 크기 · CanvasScaler 배율은 2 렌더 프레임 뒤에 바뀐다.</para>
    /// </summary>
    internal static class DeviceSimulatorBridge
    {
        private const BindingFlags k_All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private sealed class Api
        {
            public MethodInfo GetMainPlayModeView;
            public MethodInfo SwapMainWindow;
            public Type GameView;
            public Type SimulatorWindow;
            public PropertyInfo WindowMain;
            public PropertyInfo DeviceIndex;
            public PropertyInfo Devices;
            public PropertyInfo CurrentDevice;
            public PropertyInfo ScreenSimulation;
            public FieldInfo SimulatedScreen;
            public MethodInfo ChangeScreen;
            public FieldInfo DeviceInfo;
            public FieldInfo Screens;
        }

        private static Api s_Api;

        internal static IReadOnlyList<string> FindMissingMembers()
        {
            var missing = new List<string>();
            Resolve(missing);
            return missing;
        }

        /// <summary>이 Unity 버전에서 Device Simulator internal API를 모두 찾았는가. Game 뷰 드라이버는 이것 없이도 돈다.</summary>
        internal static bool IsAvailable
        {
            get
            {
                if (s_Available < 0)
                    s_Available = FindMissingMembers().Count == 0 ? 1 : 0;
                return s_Available == 1;
            }
        }

        private static int s_Available = -1;

        internal static bool IsSimulatorMainView()
        {
            Api api = RequireApi();
            object view = api.GetMainPlayModeView.Invoke(null, null);
            return view != null && api.SimulatorWindow.IsInstanceOfType(view);
        }

        /// <summary>
        /// Device Simulator 창이 하나라도 열려 있는가. 메인 뷰가 Game 뷰여도 이 창이 있으면
        /// <c>WaitForEndOfFrame</c>이 불리지 않는다 (6000.3 실측).
        /// </summary>
        internal static bool HasOpenWindow() => Resources.FindObjectsOfTypeAll(RequireApi().SimulatorWindow).Length > 0;

        /// <summary>메인 Play 뷰 창 타입의 전체 이름 (없으면 null).</summary>
        internal static string MainViewTypeName()
        {
            Api api = RequireApi();
            object view = api.GetMainPlayModeView.Invoke(null, null);
            return view == null ? null : view.GetType().FullName;
        }

        /// <summary>메인 Play 뷰 탭을 Device Simulator(<paramref name="simulator"/>=true) 또는 Game 뷰로 바꾼다. 이미 그쪽이면 그대로.</summary>
        internal static void SetMainView(bool simulator)
        {
            Api api = RequireApi();
            object view = api.GetMainPlayModeView.Invoke(null, null);
            if (view == null)
            {
                EditorWindow.GetWindow(api.GameView);
                view = api.GetMainPlayModeView.Invoke(null, null);
            }
            Type want = simulator ? api.SimulatorWindow : api.GameView;
            if (view == null || want.IsInstanceOfType(view))
                return;
            api.SwapMainWindow.Invoke(view, new object[] { want });
        }

        /// <summary>메인 Simulator의 기기 목록 순서대로 각 기기의 에셋 경로 (내장 기기는 빈 문자열). 메인 뷰가 Simulator가 아니면 예외.</summary>
        internal static IReadOnlyList<string> DeviceAssetPaths()
        {
            Api api = RequireApi();
            var devices = (Array)api.Devices.GetValue(MainSimulator(api));
            var paths = new List<string>(devices.Length);
            foreach (object device in devices)
                paths.Add(device is UnityEngine.Object o ? AssetDatabase.GetAssetPath(o) : string.Empty);
            return paths;
        }

        internal static int DeviceIndex()
        {
            Api api = RequireApi();
            return (int)api.DeviceIndex.GetValue(MainSimulator(api));
        }

        internal static void SetDeviceIndex(int index)
        {
            Api api = RequireApi();
            api.DeviceIndex.SetValue(MainSimulator(api), index);
        }

        /// <summary>
        /// 지금 시뮬레이션 중인 화면 번호. <c>DeviceSimulatorMain.m_ScreenIndex</c>는 <c>ChangeScreen</c>으로 바뀌지 않아서(6000.3 실측)
        /// 화면 시뮬레이션이 쓰는 화면 데이터가 기기 정의의 몇 번째인지로 찾는다. 못 찾으면 -1.
        /// </summary>
        internal static int ScreenIndex()
        {
            Api api = RequireApi();
            object main = MainSimulator(api);
            object screenSimulation = api.ScreenSimulation.GetValue(main);
            object device = api.CurrentDevice.GetValue(main);
            if (screenSimulation == null || device == null)
                return -1;
            object current = api.SimulatedScreen.GetValue(screenSimulation);
            var screens = (Array)api.Screens.GetValue(api.DeviceInfo.GetValue(device));
            for (int i = 0; i < screens.Length; i++)
            {
                if (ReferenceEquals(screens.GetValue(i), current))
                    return i;
            }
            return -1;
        }

        internal static void ChangeScreen(int screenIndex)
        {
            Api api = RequireApi();
            object screenSimulation = api.ScreenSimulation.GetValue(MainSimulator(api));
            if (screenSimulation == null)
                throw new InvalidOperationException("Device Simulator 화면 시뮬레이션이 없다 (Play 모드가 아니거나 기기가 아직 준비되지 않았다).");
            api.ChangeScreen.Invoke(screenSimulation, new object[] { screenIndex });
        }

        private static object MainSimulator(Api api)
        {
            object view = api.GetMainPlayModeView.Invoke(null, null);
            if (view == null || !api.SimulatorWindow.IsInstanceOfType(view))
                throw new InvalidOperationException("메인 Play 뷰가 Device Simulator가 아니다.");
            // main은 창 인스턴스의 속성이다 (정적으로 부르면 NRE — 6000.3 실측).
            object main = api.WindowMain.GetValue(view);
            if (main == null)
                throw new InvalidOperationException("Device Simulator가 아직 초기화되지 않았다.");
            return main;
        }

        private static Api RequireApi()
        {
            if (s_Api != null)
                return s_Api;
            var missing = new List<string>();
            Api api = Resolve(missing);
            if (missing.Count > 0)
                throw new NotSupportedException($"이 Unity 버전({Application.unityVersion})에서 Device Simulator internal API를 찾지 못했다: {string.Join(", ", missing)}");
            s_Api = api;
            return api;
        }

        private static Api Resolve(List<string> missing)
        {
            Assembly editor = typeof(EditorWindow).Assembly;
            Assembly sim = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "UnityEditor.DeviceSimulatorModule");
            if (sim == null)
                missing.Add("UnityEditor.DeviceSimulatorModule 어셈블리");

            Type playModeView = Need(editor.GetType("UnityEditor.PlayModeView"), "UnityEditor.PlayModeView", missing);
            Type gameView = Need(editor.GetType("UnityEditor.GameView"), "UnityEditor.GameView", missing);
            Type window = Need(sim?.GetType("UnityEditor.DeviceSimulation.SimulatorWindow"), "SimulatorWindow", missing);
            Type main = Need(sim?.GetType("UnityEditor.DeviceSimulation.DeviceSimulatorMain"), "DeviceSimulatorMain", missing);
            Type screenSim = Need(sim?.GetType("UnityEditor.DeviceSimulation.ScreenSimulation"), "ScreenSimulation", missing);
            Type infoAsset = Need(sim?.GetType("UnityEditor.DeviceSimulation.DeviceInfoAsset"), "DeviceInfoAsset", missing);
            Type info = Need(sim?.GetType("UnityEditor.DeviceSimulation.DeviceInfo"), "DeviceInfo", missing);

            return new Api
            {
                GetMainPlayModeView = Need(playModeView?.GetMethod("GetMainPlayModeView", k_All, null, Type.EmptyTypes, null), "PlayModeView.GetMainPlayModeView()", missing),
                SwapMainWindow = Need(playModeView?.GetMethod("SwapMainWindow", k_All, null, new[] { typeof(Type) }, null), "PlayModeView.SwapMainWindow(Type)", missing),
                GameView = gameView,
                SimulatorWindow = window,
                WindowMain = Need(window?.GetProperty("main", k_All), "SimulatorWindow.main", missing),
                DeviceIndex = Need(main?.GetProperty("deviceIndex", k_All), "DeviceSimulatorMain.deviceIndex", missing),
                Devices = Need(main?.GetProperty("devices", k_All), "DeviceSimulatorMain.devices", missing),
                CurrentDevice = Need(main?.GetProperty("currentDevice", k_All), "DeviceSimulatorMain.currentDevice", missing),
                ScreenSimulation = Need(main?.GetProperty("ScreenSimulation", k_All), "DeviceSimulatorMain.ScreenSimulation", missing),
                SimulatedScreen = Need(screenSim?.GetField("m_Screen", k_All), "ScreenSimulation.m_Screen", missing),
                ChangeScreen = Need(screenSim?.GetMethod("ChangeScreen", k_All, null, new[] { typeof(int) }, null), "ScreenSimulation.ChangeScreen(int)", missing),
                DeviceInfo = Need(infoAsset?.GetField("deviceInfo", k_All), "DeviceInfoAsset.deviceInfo", missing),
                Screens = Need(info?.GetField("screens", k_All), "DeviceInfo.screens", missing),
            };
        }

        private static T Need<T>(T member, string name, List<string> missing) where T : class
        {
            if (member == null)
                missing.Add(name);
            return member;
        }
    }
}
