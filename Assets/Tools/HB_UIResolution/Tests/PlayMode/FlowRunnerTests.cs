using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HB.UIResolution.Flow;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace HB.UIResolution.Tests
{
    /// <summary>코드로 만든 작은 상점(로비 → 상점 창 → 사기 → 닫기)에서 플로우를 실제로 돌린다.</summary>
    public class FlowRunnerTests
    {
        private const string k_Buy = "tap Lobby/ShopButton\nshot open | 이름\ntap ShopPopup/BuyButton\ntext Lobby/GoldText = 900\ntap ShopPopup/CloseButton\ngone ShopPopup\nshot closed";

        private GameObject m_EventSystem;
        private GameObject m_Canvas;
        private RectTransform m_Popup;
        private Text m_Gold;
        private int m_GoldValue;
        private readonly List<string> m_Shots = new List<string>();
        private Action m_OnShot;
        private FlowRunner m_Runner;
        private Mouse m_Mouse;

        [SetUp]
        public void SetUp()
        {
            m_OnShot = null;
            m_GoldValue = 1000;
            m_Shots.Clear();
            m_EventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            m_Canvas = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            m_Canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;

            RectTransform lobby = Panel("Lobby", m_Canvas.transform, new Vector2(0f, 0f), new Vector2(1f, 1f));
            m_Gold = Label("GoldText", lobby, new Vector2(0.1f, 0.85f), new Vector2(0.9f, 0.95f), "1000");
            Button(lobby, "ShopButton", new Vector2(0.3f, 0.1f), new Vector2(0.7f, 0.2f), () => m_Popup.gameObject.SetActive(true));

            m_Popup = Panel("ShopPopup(Clone)", m_Canvas.transform, new Vector2(0.1f, 0.05f), new Vector2(0.9f, 0.7f));
            Button(m_Popup, "BuyButton", new Vector2(0.1f, 0.1f), new Vector2(0.45f, 0.3f), () => m_Gold.text = (m_GoldValue -= 100).ToString());
            Button(m_Popup, "CloseButton", new Vector2(0.55f, 0.1f), new Vector2(0.9f, 0.3f), () => m_Popup.gameObject.SetActive(false));
            m_Popup.gameObject.SetActive(false);
        }

        [TearDown]
        public void TearDown()
        {
            if (m_Runner != null)
                Object.DestroyImmediate(m_Runner.gameObject);
            if (m_Mouse != null && m_Mouse.added)
                InputSystem.RemoveDevice(m_Mouse);
            m_Mouse = null;
            Object.DestroyImmediate(m_Canvas);
            Object.DestroyImmediate(m_EventSystem);
        }

        private static RectTransform Panel(string name, Transform parent, Vector2 min, Vector2 max)
        {
            var rt = (RectTransform)new GameObject(name, typeof(Image)).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        private static void Button(Transform parent, string name, Vector2 min, Vector2 max, UnityEngine.Events.UnityAction onClick) =>
            Panel(name, parent, min, max).gameObject.AddComponent<Button>().onClick.AddListener(onClick);

        private static Text Label(string name, Transform parent, Vector2 min, Vector2 max, string value)
        {
            var rt = (RectTransform)new GameObject(name, typeof(Text)).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var text = rt.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = value;
            return text;
        }

        private void Run(string text)
        {
            var errors = new List<FlowError>();
            FlowScript script = FlowScript.Parse(text, errors);
            Assert.IsEmpty(errors);
            m_Runner = FlowRunner.Run(script, (step, isFailure, done) =>
            {
                m_Shots.Add(isFailure ? "failed" : step.ShotName);
                m_OnShot?.Invoke();
                done(null);
            });
        }

        private IEnumerator RunToEnd(string text)
        {
            Run(text);
            float limit = Time.realtimeSinceStartup + 30f;
            while (!m_Runner.IsDone && Time.realtimeSinceStartup < limit)
                yield return null;
            Assert.IsTrue(m_Runner.IsDone, "30초 안에 끝나지 않았다");
        }

        private string FailedMessage() => m_Runner.Results.Single(r => r.status == FlowStepResult.Failed).message;

        private void AssertPassed() =>
            Assert.IsFalse(m_Runner.HasFailed, string.Join("\n", m_Runner.Results.Select(r => $"{r.source} → {r.status} {r.message}")));

        [UnityTest]
        public IEnumerator Shop_BuyAndClose_Passes()
        {
            yield return RunToEnd(k_Buy);
            AssertPassed();
            Assert.AreEqual(900, m_GoldValue);
            CollectionAssert.AreEqual(new[] { "open", "closed" }, m_Shots);
            Assert.IsTrue(m_Runner.Results.All(r => r.status == FlowStepResult.Passed));
        }

        [UnityTest]
        public IEnumerator Covered_Button_FailsWithCoverName_AndStops()
        {
            m_Popup.gameObject.SetActive(true);
            yield return RunToEnd("timeout 0.5\ntap Lobby/ShopButton\nshot after");
            StringAssert.Contains("가려졌다", FailedMessage());
            StringAssert.Contains("ShopPopup", FailedMessage());
            StringAssert.Contains("보이는 데도", FailedMessage());
            Assert.AreEqual(FlowStepResult.NotRun, m_Runner.Results[1].status);
            CollectionAssert.AreEqual(new[] { "failed" }, m_Shots);
        }

        [UnityTest]
        public IEnumerator CoveredCenter_IsTappedWhereVisible_AndNoted()
        {
            // 왼쪽 · 위쪽 가장자리만 조금 보인다.
            Panel("Overlay", m_Canvas.transform, new Vector2(0.35f, 0f), new Vector2(1f, 0.18f));
            yield return RunToEnd("tap Lobby/ShopButton\nwait ShopPopup");
            AssertPassed();
            StringAssert.Contains("보이는 데를 눌렀다", m_Runner.Results[0].message);
            StringAssert.Contains("Canvas/Overlay", m_Runner.Results[0].message);
            Assert.IsNull(m_Runner.Results[1].message);
        }

        [UnityTest]
        public IEnumerator CenterOffScreen_IsTappedWhereVisible_AndNoted()
        {
            int clicked = 0;
            Button(m_Gold.transform.parent, "Edge", new Vector2(-0.3f, 0.4f), new Vector2(0.2f, 0.5f), () => clicked++);
            yield return RunToEnd("tap Edge");
            AssertPassed();
            Assert.AreEqual(1, clicked);
            StringAssert.Contains("화면 밖", m_Runner.Results[0].message);
        }

        [UnityTest]
        public IEnumerator BrieflyCoveredCenter_WaitsForCenter()
        {
            RectTransform overlay = Panel("Overlay", m_Canvas.transform, new Vector2(0.35f, 0f), new Vector2(1f, 0.18f));
            Run("tap Lobby/ShopButton\nwait ShopPopup");
            yield return new WaitForSecondsRealtime(0.4f);
            Assert.IsFalse(m_Popup.gameObject.activeSelf);
            Object.DestroyImmediate(overlay.gameObject);
            while (!m_Runner.IsDone)
                yield return null;
            AssertPassed();
            Assert.IsNull(m_Runner.Results[0].message);
        }

        [UnityTest]
        public IEnumerator BrieflyCoveredCenter_OfLateButton_WaitsForCenter()
        {
            GameObject shop = m_Canvas.transform.Find("Lobby/ShopButton").gameObject;
            shop.SetActive(false);
            Run("tap Lobby/ShopButton\nwait ShopPopup");
            yield return new WaitForSecondsRealtime(1.5f);
            shop.SetActive(true);
            RectTransform overlay = Panel("Overlay", m_Canvas.transform, new Vector2(0.35f, 0f), new Vector2(1f, 0.18f));
            yield return new WaitForSecondsRealtime(0.4f);
            Assert.IsFalse(m_Popup.gameObject.activeSelf);
            Object.DestroyImmediate(overlay.gameObject);
            while (!m_Runner.IsDone)
                yield return null;
            AssertPassed();
            Assert.IsNull(m_Runner.Results[0].message);
        }

        [UnityTest]
        public IEnumerator TapWhereVisible_NotReceived_SaysWhereItTapped()
        {
            Panel("Overlay", m_Canvas.transform, new Vector2(0.35f, 0f), new Vector2(1f, 0.18f));
            m_EventSystem.GetComponent<InputSystemUIInputModule>().actionsAsset.Disable();
            yield return RunToEnd("tap Lobby/ShopButton");
            StringAssert.Contains("닿지 않았다", FailedMessage());
            StringAssert.Contains("보이는 데를 눌렀다", FailedMessage());
            StringAssert.Contains("Canvas/Overlay", FailedMessage());
        }

        [UnityTest]
        public IEnumerator LongWait_DoesNotSayTimedOut_WhenButtonAppears()
        {
            GameObject shop = m_Canvas.transform.Find("Lobby/ShopButton").gameObject;
            shop.SetActive(false);
            Run("tap Lobby/ShopButton");
            var seen = new HashSet<string>();
            float show = Time.realtimeSinceStartup + 1.3f;
            while (!m_Runner.IsDone)
            {
                shop.SetActive(Time.realtimeSinceStartup >= show);
                if (m_Runner.CurrentStep?.message != null)
                    seen.Add(m_Runner.CurrentStep.message);
                yield return null;
            }
            AssertPassed();
            Assert.IsNotEmpty(seen);
            Assert.IsFalse(seen.Any(m => m.Contains("시간이 지났다")), string.Join("\n", seen));
        }

        [UnityTest]
        public IEnumerator SlowShot_ShowsReasonWhileWaiting()
        {
            Action<string> finish = null;
            m_Runner = FlowRunner.Run(FlowScript.Parse("shot slow", new List<FlowError>()), (step, isFailure, done) => finish = done);
            while (finish == null)
                yield return null;
            yield return new WaitForSecondsRealtime(1.3f);
            StringAssert.Contains("찍히지 않았다", m_Runner.CurrentStep.message);
            finish(null);
            while (!m_Runner.IsDone)
                yield return null;
            AssertPassed();
            Assert.IsNull(m_Runner.Results[0].message);
        }

        [UnityTest]
        public IEnumerator LongWait_ShowsReasonBeforeFailing()
        {
            Panel("Overlay", m_Canvas.transform, Vector2.zero, Vector2.one);
            Run("tap Lobby/ShopButton");
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.IsFalse(m_Runner.IsDone);
            StringAssert.Contains("Canvas/Overlay", m_Runner.CurrentStep.message);
        }

        [UnityTest]
        public IEnumerator Text_NeverMatches_FailsWithCurrentText()
        {
            yield return RunToEnd("timeout 0.5\ntext GoldText = 5");
            StringAssert.Contains("\"1000\"", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Missing_SaysInactive_OrSimilarName()
        {
            yield return RunToEnd("timeout 0.3\ntap ShopPopup/BuyButton");
            StringAssert.Contains("ShopPopup가 꺼져 있다", FailedMessage());
            Object.DestroyImmediate(m_Runner.gameObject);

            yield return RunToEnd("timeout 0.3\nwait Shop/BuyButton");
            StringAssert.Contains("Canvas/ShopPopup/BuyButton", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Ambiguous_Path_ListsCandidates_AndIndexPicksOne()
        {
            int clicked = 0;
            RectTransform lobby = (RectTransform)m_Gold.transform.parent;
            Button(lobby, "Slot", new Vector2(0.1f, 0.4f), new Vector2(0.4f, 0.5f), () => clicked = 1);
            Button(lobby, "Slot", new Vector2(0.6f, 0.4f), new Vector2(0.9f, 0.5f), () => clicked = 2);
            yield return RunToEnd("timeout 0.3\ntap Slot");
            StringAssert.Contains("Lobby/Slot[1]", FailedMessage());
            Object.DestroyImmediate(m_Runner.gameObject);

            yield return RunToEnd("tap Slot[1]");
            AssertPassed();
            Assert.AreEqual(2, clicked);
        }

        [UnityTest]
        public IEnumerator Disabled_Button_FailsUntilEnabled()
        {
            Button shop = m_Canvas.transform.Find("Lobby/ShopButton").GetComponent<Button>();
            shop.interactable = false;
            yield return RunToEnd("timeout 0.3\ntap ShopButton");
            StringAssert.Contains("interactable", FailedMessage());
            Object.DestroyImmediate(m_Runner.gameObject);

            Run("timeout 5\ntap ShopButton\nwait ShopPopup");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsFalse(m_Popup.gameObject.activeSelf);
            shop.interactable = true;
            while (!m_Runner.IsDone)
                yield return null;
            AssertPassed();
        }

        [UnityTest]
        public IEnumerator Transparent_Group_CountsAsGone()
        {
            m_Popup.gameObject.SetActive(true);
            var group = m_Popup.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            yield return RunToEnd("timeout 0.3\ngone ShopPopup");
            AssertPassed();
        }

        [UnityTest]
        public IEnumerator ScaledToZero_OnOneAxis_CountsAsGone()
        {
            m_Popup.gameObject.SetActive(true);
            m_Popup.localScale = new Vector3(1f, 0f, 1f);
            yield return RunToEnd("timeout 0.3\ngone ShopPopup");
            AssertPassed();
        }

        [UnityTest]
        public IEnumerator DisabledCanvas_IsNamedInReason()
        {
            m_Popup.gameObject.SetActive(true);
            m_Popup.gameObject.AddComponent<Canvas>().enabled = false;
            yield return RunToEnd("timeout 0.3\nwait ShopPopup/BuyButton");
            StringAssert.Contains("ShopPopup의 Canvas가 꺼져 있다", FailedMessage());
        }

        [UnityTest]
        public IEnumerator ScrolledOut_CountsAsGone_UnlessSortedSeparately()
        {
            RectTransform viewport = Panel("Viewport", m_Gold.transform.parent, new Vector2(0.1f, 0.5f), new Vector2(0.9f, 0.8f));
            viewport.gameObject.AddComponent<RectMask2D>();
            Panel("Inside", viewport, new Vector2(0f, 0.5f), new Vector2(1f, 1f));
            RectTransform below = Panel("Below", viewport, new Vector2(0f, -0.5f), new Vector2(1f, -0.1f));
            yield return RunToEnd("timeout 0.3\nwait Inside\ngone Below\nwait Below");
            Assert.AreEqual(FlowStepResult.Passed, m_Runner.Results[1].status);
            StringAssert.Contains("스크롤 영역 밖", FailedMessage());
            Object.DestroyImmediate(m_Runner.gameObject);

            below.gameObject.AddComponent<Canvas>().overrideSorting = true;
            yield return RunToEnd("timeout 0.3\nwait Below");
            AssertPassed();
        }

        [UnityTest]
        public IEnumerator Text_WithLineBreak_MatchesAndReportsAsWritten()
        {
            m_Gold.text = "불꽃의 검\r\n100골드";
            yield return RunToEnd("timeout 0.3\ntext GoldText = 불꽃의 검\\n100골드\ntext GoldText = 다름");
            Assert.AreEqual(FlowStepResult.Passed, m_Runner.Results[0].status);
            StringAssert.Contains("\"불꽃의 검\\n100골드\"", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Shot_WaitsForFadeToFinish()
        {
            m_Popup.gameObject.SetActive(true);
            var group = m_Popup.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0.1f;
            float alphaAtShot = 0f;
            m_OnShot = () => alphaAtShot = group.alpha;
            Run("shot faded");
            while (!m_Runner.IsDone)
            {
                group.alpha += Time.unscaledDeltaTime;
                yield return null;
            }
            AssertPassed();
            Assert.AreEqual(1f, alphaAtShot);
        }

        [UnityTest]
        public IEnumerator MovingButton_IsTappedAfterWaiting()
        {
            var shop = (RectTransform)m_Canvas.transform.Find("Lobby/ShopButton");
            Run("timeout 4\ntap ShopButton\nwait ShopPopup");
            while (!m_Runner.IsDone)
            {
                shop.anchoredPosition += new Vector2(30f * Time.unscaledDeltaTime, 0f);
                yield return null;
            }
            AssertPassed();
            Assert.GreaterOrEqual(m_Runner.Results[0].seconds, 2f);
        }

        [UnityTest]
        public IEnumerator Button_CoveredByItsOwnPress_CountsAsTapped()
        {
            RectTransform opener = Panel("Opener", m_Gold.transform.parent, new Vector2(0.3f, 0.3f), new Vector2(0.7f, 0.4f));
            opener.gameObject.AddComponent<DownAction>().OnDown = () => m_Popup.gameObject.SetActive(true);
            yield return RunToEnd("tap Opener\nwait ShopPopup");
            AssertPassed();
        }

        [UnityTest]
        public IEnumerator Tap_InFixedUpdateInput_FinishesClickBeforeNextLine()
        {
            InputSettings settings = InputSystem.settings;
            InputSettings.UpdateMode mode = settings.updateMode;
            float fixedDelta = Time.fixedDeltaTime;
            settings.updateMode = InputSettings.UpdateMode.ProcessEventsInFixedUpdate;
            Time.fixedDeltaTime = 0.1f;
            try
            {
                yield return RunToEnd("tap Lobby/ShopButton");
                AssertPassed();
                Assert.IsTrue(m_Popup.gameObject.activeSelf, "플로우가 끝났는데 클릭이 아직 안 됐다");
            }
            finally
            {
                settings.updateMode = mode;
                Time.fixedDeltaTime = fixedDelta;
            }
        }

        [UnityTest]
        public IEnumerator ConsoleError_FromOtherThread_IsRecorded()
        {
            m_Canvas.transform.Find("Lobby/ShopButton").GetComponent<Button>().onClick.AddListener(() => Task.Run(() => Debug.LogError("다른 스레드 오류")).Wait());
            LogAssert.Expect(LogType.Error, "다른 스레드 오류");
            yield return RunToEnd("tap ShopButton\nwait ShopPopup");
            AssertPassed();
            Assert.AreEqual(1, m_Runner.LogCount);
        }

        [UnityTest]
        public IEnumerator ConsoleError_IsRecorded_WithoutStopping()
        {
            m_Canvas.transform.Find("Lobby/ShopButton").GetComponent<Button>().onClick.AddListener(() => Debug.LogError("상점 오류"));
            LogAssert.Expect(LogType.Error, "상점 오류");
            yield return RunToEnd("wait Lobby\ntap ShopButton\nwait ShopPopup");
            AssertPassed();
            Assert.AreEqual(1, m_Runner.LogCount);
            Assert.AreEqual("상점 오류", m_Runner.Logs[0].message);
        }

        [UnityTest]
        public IEnumerator MovingMouse_DoesNotDisturb_AndComesBack()
        {
            m_Mouse = InputSystem.AddDevice<Mouse>();
            InputSystem.EnableDevice(m_Mouse); // 포커스 없는 에디터에서는 꺼진 채 붙는다
            Run(k_Buy);
            Assert.IsFalse(m_Mouse.enabled);
            for (int i = 0; !m_Runner.IsDone; i++)
            {
                InputSystem.QueueStateEvent(m_Mouse, new MouseState { position = new Vector2(10 + i % 50, 10) });
                yield return null;
            }
            AssertPassed();
            Object.DestroyImmediate(m_Runner.gameObject);
            Assert.IsTrue(m_Mouse.enabled);
        }

        [UnityTest]
        public IEnumerator Mouse_AddedWhileRunning_IsDisabledToo()
        {
            Run("timeout 5\nwait Nothing");
            yield return null;
            m_Mouse = InputSystem.AddDevice<Mouse>();
            yield return null;
            Assert.IsFalse(m_Mouse.enabled);
            Object.DestroyImmediate(m_Runner.gameObject);
            Assert.IsTrue(m_Mouse.enabled);
        }

        [UnityTest]
        public IEnumerator Stopped_Midway_RestoresInputSettings()
        {
            InputSettings settings = InputSystem.settings;
            InputSettings.BackgroundBehavior background = settings.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode editor = settings.editorInputBehaviorInPlayMode;
            bool runInBackground = Application.runInBackground;
            int devices = InputSystem.devices.Count;
            Application.runInBackground = false;
            try
            {
                Run("timeout 5\nwait Nothing");
                yield return null;
                Assert.AreEqual(InputSettings.BackgroundBehavior.IgnoreFocus, settings.backgroundBehavior);
                Assert.IsTrue(Application.runInBackground);
                Assert.AreEqual(devices + 1, InputSystem.devices.Count);

                Object.DestroyImmediate(m_Runner.gameObject);
                Assert.AreEqual(background, settings.backgroundBehavior);
                Assert.AreEqual(editor, settings.editorInputBehaviorInPlayMode);
                Assert.IsFalse(Application.runInBackground);
                Assert.AreEqual(devices, InputSystem.devices.Count);
            }
            finally
            {
                Application.runInBackground = runInBackground;
            }
        }
    }
}
