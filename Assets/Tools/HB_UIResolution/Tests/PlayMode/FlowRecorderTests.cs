using System.Collections;
using System.Collections.Generic;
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
    /// <summary>가상 마우스로 누르며 기록한다. 버튼은 화면 가운데에 세로로 늘어놓는다 (자리 = 화면 높이의 비율).</summary>
    public class FlowRecorderTests
    {
        private GameObject m_EventSystem;
        private Transform m_Canvas;
        private GameObject m_Popup;
        private Mouse m_Mouse;
        private FlowRecorder m_Recorder;
        private InputSettings.BackgroundBehavior m_Background;
        private InputSettings.EditorInputBehaviorInPlayMode m_EditorBehavior;
        private readonly List<string> m_Clicks = new List<string>();
        private readonly List<string> m_Recorded = new List<string>();
        private readonly List<string> m_Notices = new List<string>();

        [SetUp]
        public void SetUp()
        {
            InputSettings settings = InputSystem.settings;
            m_Background = settings.backgroundBehavior;
            m_EditorBehavior = settings.editorInputBehaviorInPlayMode;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            m_Mouse = InputSystem.AddDevice<Mouse>();
            InputSystem.EnableDevice(m_Mouse);

            m_Clicks.Clear();
            m_Recorded.Clear();
            m_Notices.Clear();
            m_EventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            var canvas = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            m_Canvas = canvas.transform;
            m_Popup = Box(m_Canvas, "Popup", 0f, 1f);
            m_Popup.SetActive(false);

            m_Recorder = FlowRecorder.GetOrCreate();
            m_Recorder.IsRecording = true;
            m_Recorder.Tapped += path => m_Recorded.Add(path);
            m_Recorder.Picked += (path, text) => m_Recorded.Add(text == null ? path : path + " = " + text);
            m_Recorder.Noticed += m_Notices.Add;
        }

        [TearDown]
        public void TearDown()
        {
            FlowRecorder.Close();
            InputSystem.RemoveDevice(m_Mouse);
            InputSystem.settings.backgroundBehavior = m_Background;
            InputSystem.settings.editorInputBehaviorInPlayMode = m_EditorBehavior;
            Object.DestroyImmediate(m_Canvas.gameObject);
            Object.DestroyImmediate(m_EventSystem);
        }

        private static GameObject Box(Transform parent, string name, float bottom, float top)
        {
            var go = new GameObject(name, typeof(Image));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.1f, bottom);
            rt.anchorMax = new Vector2(0.9f, top);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return go;
        }

        private GameObject Button(string name, float y, Transform parent = null)
        {
            GameObject go = Box(parent != null ? parent : m_Canvas, name, y - 0.04f, y + 0.04f);
            go.AddComponent<Button>().onClick.AddListener(() => m_Clicks.Add(name));
            m_Popup.transform.SetAsLastSibling();
            return go;
        }

        private static Text Label(Transform parent, string name, float y, string value)
        {
            var rt = (RectTransform)new GameObject(name, typeof(Text)).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.1f, y - 0.04f);
            rt.anchorMax = new Vector2(0.9f, y + 0.04f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var text = rt.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = value;
            text.raycastTarget = false;
            return text;
        }

        private static Vector2 At(float y) => new Vector2(Screen.width * 0.5f, Screen.height * y);

        private void Queue(float y, bool down)
        {
            var state = new MouseState { position = At(y) };
            InputSystem.QueueStateEvent(m_Mouse, down ? state.WithButton(MouseButton.Left) : state);
        }

        private IEnumerator Click(float y, float? releaseAt = null, int holdFrames = 2)
        {
            yield return null;
            Queue(y, false);
            yield return null;
            Queue(y, true);
            for (int i = 0; i < holdFrames; i++)
                yield return null;
            Queue(releaseAt ?? y, false);
            yield return null;
            yield return null;
        }

        [UnityTest]
        public IEnumerator Click_IsRecordedOnce_AndGameStillGetsIt([Values(0, 1, 3)] int holdFrames)
        {
            Button("Shop", 0.2f);
            yield return Click(0.2f, null, holdFrames);
            CollectionAssert.AreEqual(new[] { "Shop" }, m_Clicks);
            CollectionAssert.AreEqual(new[] { "Canvas/Shop" }, m_Recorded);
            CollectionAssert.IsEmpty(m_Notices);
        }

        [UnityTest]
        public IEnumerator Click_InFixedUpdateInput_IsRecordedOnce()
        {
            InputSettings settings = InputSystem.settings;
            InputSettings.UpdateMode mode = settings.updateMode;
            float fixedDelta = Time.fixedDeltaTime;
            settings.updateMode = InputSettings.UpdateMode.ProcessEventsInFixedUpdate;
            Time.fixedDeltaTime = 0.1f;
            try
            {
                Button("Shop", 0.2f);
                Queue(0.2f, true);
                yield return new WaitForSecondsRealtime(0.4f);
                Queue(0.2f, false);
                yield return new WaitForSecondsRealtime(0.4f);
                CollectionAssert.AreEqual(new[] { "Shop" }, m_Clicks);
                CollectionAssert.AreEqual(new[] { "Canvas/Shop" }, m_Recorded);
            }
            finally
            {
                settings.updateMode = mode;
                Time.fixedDeltaTime = fixedDelta;
            }
        }

        [UnityTest]
        public IEnumerator SelfChangingButtons_AreRecordedByNameAtPress()
        {
            Button("ClickOpens", 0.1f).GetComponent<Button>().onClick.AddListener(() => m_Popup.SetActive(true));
            yield return Click(0.1f);
            m_Popup.SetActive(false);

            GameObject destroyed = Button("ClickDestroys", 0.2f);
            destroyed.GetComponent<Button>().onClick.AddListener(() => Object.DestroyImmediate(destroyed));
            yield return Click(0.2f);

            Button("DownOpens", 0.3f).AddComponent<DownAction>().OnDown = () => m_Popup.SetActive(true);
            yield return Click(0.3f);
            m_Popup.SetActive(false);

            GameObject vanishing = Button("DownVanishes", 0.4f);
            vanishing.AddComponent<DownAction>().OnDown = () => vanishing.SetActive(false);
            yield return Click(0.4f);

            GameObject dying = Button("DownDestroys", 0.5f);
            dying.AddComponent<DownAction>().OnDown = () => Object.Destroy(dying);
            yield return Click(0.5f);

            Box(m_Canvas, "DownOnly", 0.56f, 0.64f).AddComponent<DownAction>();
            yield return Click(0.6f);

            CollectionAssert.AreEqual(new[] { "Canvas/ClickOpens", "Canvas/ClickDestroys", "Canvas/DownOpens", "Canvas/DownVanishes", "Canvas/DownDestroys", "Canvas/DownOnly" }, m_Recorded);
        }

        [UnityTest]
        public IEnumerator NotClicked_IsNotRecorded()
        {
            Button("A", 0.1f);
            Button("B", 0.3f).AddComponent<DownAction>();
            Button("Blocked", 0.5f).GetComponent<Button>().interactable = false;
            Box(m_Canvas, "Panel", 0.6f, 0.7f);
            yield return Click(0.1f, 0.3f);
            yield return Click(0.3f, 0.1f);
            yield return Click(0.5f);
            yield return Click(0.65f);
            yield return Click(0.95f);
            m_Recorder.IsRecording = false;
            yield return Click(0.1f);
            CollectionAssert.IsEmpty(m_Recorded);
            CollectionAssert.AreEqual(new[] { "A" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Drag_InList_IsNotClick_ButScroll()
        {
            GameObject list = Box(m_Canvas, "List", 0f, 1f);
            var content = (RectTransform)new GameObject("Content", typeof(RectTransform)).transform;
            content.SetParent(list.transform, false);
            content.sizeDelta = new Vector2(Screen.width, Screen.height * 3f);
            var scroll = list.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.inertia = false;
            Button("Item", 0.5f, content);  // 화면 가운데
            Button("Lower", 0.4f, content); // 화면 아래에서 20%
            m_Recorder.Scrolled += (path, _) => m_Recorded.Add("scroll " + path);
            Queue(0.4f, true);
            yield return null;
            Queue(0.36f, true); // 끌기는 여기서 시작하고 목록은 다음 움직임부터 따라온다
            yield return null;
            Queue(0.32f, true);
            yield return null;
            Queue(0.32f, false);
            yield return null;
            yield return null;
            CollectionAssert.IsEmpty(m_Clicks);
            yield return new WaitForSecondsRealtime(0.4f);
            CollectionAssert.AreEqual(new[] { "scroll Content/Item" }, m_Recorded);
            CollectionAssert.IsEmpty(m_Notices);

            yield return Click(0.2f);
            CollectionAssert.AreEqual(new[] { "scroll Content/Item", "scroll Content/Lower", "Content/Lower" }, m_Recorded);
        }

        [UnityTest]
        public IEnumerator MoveAtRelease_IsClick_LikeGame()
        {
            GameObject list = Box(m_Canvas, "List", 0f, 1f);
            var content = (RectTransform)new GameObject("Content", typeof(RectTransform)).transform;
            content.SetParent(list.transform, false);
            list.AddComponent<ScrollRect>().content = content;
            Button("Item", 0.4f, list.transform);
            yield return Click(0.4f, 0.37f);
            CollectionAssert.AreEqual(new[] { "Item" }, m_Clicks);
            CollectionAssert.AreEqual(new[] { "List/Item" }, m_Recorded);
            CollectionAssert.IsEmpty(m_Notices);
        }

        [UnityTest]
        public IEnumerator CoveredCenter_IsRecorded_WithWarning()
        {
            Box(m_Canvas, "Dim", 0f, 1f).AddComponent<Button>();
            Box(m_Canvas, "Window", 0.3f, 0.7f);
            yield return Click(0.1f);
            CollectionAssert.AreEqual(new[] { "Canvas/Dim" }, m_Recorded);
            Assert.AreEqual(1, m_Notices.Count);
            StringAssert.Contains("Canvas/Window", m_Notices[0]);
            StringAssert.Contains("보이는 데", m_Notices[0]);
        }

        [UnityTest]
        public IEnumerator SliderAndScrollbar_AreNotRecorded_ButNoticed()
        {
            Box(m_Canvas, "Volume", 0.1f, 0.2f).AddComponent<Slider>();
            GameObject bar = Box(m_Canvas, "Bar", 0.3f, 0.4f);
            bar.AddComponent<Scrollbar>().handleRect = (RectTransform)Box(bar.transform, "Handle", 0f, 1f).transform;
            yield return Click(0.15f);
            yield return Click(0.35f);
            CollectionAssert.IsEmpty(m_Recorded);
            Assert.AreEqual(2, m_Notices.Count);
            StringAssert.Contains("Canvas/Volume", m_Notices[0]);
            StringAssert.Contains("Canvas/Bar", m_Notices[1]);
        }

        [UnityTest]
        public IEnumerator SamePath_OfOtherElement_IsNoticed()
        {
            GameObject first = Button("Confirm", 0.2f), second = Button("Confirm", 0.4f);
            second.SetActive(false);
            first.GetComponent<Button>().onClick.AddListener(() =>
            {
                first.SetActive(false);
                second.SetActive(true);
            });
            yield return Click(0.2f);
            CollectionAssert.IsEmpty(m_Notices);
            yield return Click(0.4f);
            yield return Click(0.4f);
            CollectionAssert.AreEqual(new[] { "Canvas/Confirm", "Canvas/Confirm", "Canvas/Confirm" }, m_Recorded);
            Assert.AreEqual(1, m_Notices.Count);
            StringAssert.Contains("앞 줄", m_Notices[0]);

            // 사이에 고른 줄이 들어가면 괜찮다.
            second.SetActive(false);
            first.SetActive(true);
            m_Recorder.BeginPick(FlowCommand.Wait);
            yield return Click(0.2f);
            yield return Click(0.2f);
            Assert.AreEqual(5, m_Recorded.Count);
            Assert.AreEqual(1, m_Notices.Count);
        }

        [Test]
        public void ShortestPath_AddsParentsOrIndex_OnlyWhenNeeded()
        {
            var finder = new FlowTargetFinder();
            Transform left = Box(m_Canvas, "Left", 0f, 0.5f).transform, right = Box(m_Canvas, "Right", 0.5f, 1f).transform;
            Transform leftSlot = Box(left, "Slot(Clone)", 0f, 1f).transform, rightSlot = Box(right, "Slot(Clone)", 0f, 1f).transform;
            Assert.AreEqual("Left/Slot", finder.ShortestPath((RectTransform)leftSlot, out _));
            GameObject buy = Button("Buy", 0.5f, leftSlot), other = Button("Buy", 0.5f, rightSlot);
            Assert.AreEqual("Left/Slot/Buy", finder.ShortestPath((RectTransform)buy.transform, out _));
            other.SetActive(false);
            Assert.AreEqual("Slot/Buy", finder.ShortestPath((RectTransform)buy.transform, out _));

            GameObject second = Button("Buy", 0.1f, leftSlot);
            Assert.AreEqual("Slot/Buy[1]", finder.ShortestPath((RectTransform)second.transform, out _));
            second.SetActive(false);
            Assert.AreEqual("Slot/Buy", finder.ShortestPath((RectTransform)buy.transform, out _));

            Assert.AreEqual("Canvas/열기/닫기", finder.ShortestPath((RectTransform)Button("열기/닫기", 0.9f).transform, out _));
            Assert.IsNull(finder.ShortestPath((RectTransform)Button("닫기/", 0.8f).transform, out _));
            Assert.IsNull(finder.ShortestPath((RectTransform)Button("5\"", 0.8f).transform, out _));
            Assert.IsNull(finder.ShortestPath((RectTransform)Button("두\n줄", 0.8f).transform, out _));
        }

        [UnityTest]
        public IEnumerator PickText_ReadsTopText_AndGameIsNotPressed()
        {
            GameObject shop = Button("Shop", 0.2f);
            Label(shop.transform, "Label", 0.5f, "상점\n열기");
            Label(m_Canvas, "Hidden", 0.2f, "숨김").color = Color.clear;
            Label(m_Canvas, "Empty", 0.2f, " ");
            yield return null;
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return Click(0.9f);
            Assert.AreEqual(1, m_Notices.Count);
            Assert.IsTrue(m_Recorder.IsPicking);

            yield return Click(0.2f);
            CollectionAssert.AreEqual(new[] { "Shop/Label = 상점\\n열기" }, m_Recorded);
            CollectionAssert.IsEmpty(m_Clicks);
            Assert.IsFalse(m_Recorder.IsPicking);

            yield return Click(0.2f);
            CollectionAssert.AreEqual(new[] { "Shop" }, m_Clicks);
            Assert.AreEqual("Canvas/Shop", m_Recorded[1]);
        }

        [UnityTest]
        public IEnumerator PickText_InsideList_IgnoresScrolledOutText()
        {
            GameObject list = Box(m_Canvas, "List", 0.3f, 0.6f);
            list.AddComponent<RectMask2D>();
            Label(m_Canvas, "Behind", 0.2f, "뒤").transform.SetAsFirstSibling();
            Label(list.transform, "Out", -0.3f, "잘린 글자");
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return Click(0.21f);
            CollectionAssert.AreEqual(new[] { "Canvas/Behind = 뒤" }, m_Recorded);
        }

        [UnityTest]
        public IEnumerator PickText_CoveredByOpaque_IsNoticed()
        {
            Label(m_Canvas, "Behind", 0.2f, "뒤");
            var cover = Box(m_Canvas, "Window", 0f, 1f).GetComponent<Image>();
            cover.color = new Color(0f, 0f, 0f, 0.5f);
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return Click(0.2f);
            CollectionAssert.IsEmpty(m_Notices);

            cover.color = Color.white;
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return Click(0.2f);
            CollectionAssert.AreEqual(new[] { "Canvas/Behind = 뒤", "Canvas/Behind = 뒤" }, m_Recorded);
            Assert.AreEqual(1, m_Notices.Count);
            StringAssert.Contains("Canvas/Window", m_Notices[0]);
        }

        [UnityTest]
        public IEnumerator PickElement_TakesButtonOfLabel_OrPanel()
        {
            GameObject shop = Button("Shop", 0.2f);
            Label(shop.transform, "Label", 0.5f, "상점").raycastTarget = true;
            Box(m_Canvas, "Panel", 0.5f, 0.7f);
            m_Recorder.BeginPick(FlowCommand.Wait);
            yield return Click(0.2f);
            m_Recorder.BeginPick(FlowCommand.Wait);
            yield return Click(0.6f);
            CollectionAssert.AreEqual(new[] { "Canvas/Shop", "Canvas/Panel" }, m_Recorded);
            CollectionAssert.IsEmpty(m_Clicks);
        }

        [UnityTest]
        public IEnumerator CancelledOrClosed_Pick_GivesInputBack()
        {
            Button("Shop", 0.2f);
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return null;
            m_Recorder.CancelPick();
            yield return Click(0.2f);
            Assert.AreEqual(1, m_Clicks.Count);

            m_Recorder.BeginPick(FlowCommand.Text);
            yield return null;
            FlowRecorder.Close();
            yield return Click(0.2f);
            Assert.AreEqual(2, m_Clicks.Count);
            Assert.AreEqual(1, m_Recorded.Count);
            CollectionAssert.AreEqual(new string[] { null, null }, m_Notices);
        }

        [UnityTest]
        public IEnumerator Escape_CancelsPick()
        {
            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
            InputSystem.EnableDevice(keyboard);
            try
            {
                m_Recorder.BeginPick(FlowCommand.Text);
                yield return null;
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
                yield return null;
                yield return null;
                Assert.IsFalse(m_Recorder.IsPicking);
                CollectionAssert.AreEqual(new string[] { null }, m_Notices);
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
            }
        }

        [UnityTest]
        public IEnumerator Pick_LeavesGameSelectionAlone_AndIsAlwaysOnTop()
        {
            GameObject selected = Box(m_Canvas, "Selected", 0.1f, 0.2f);
            int cancels = 0;
            var cancel = new EventTrigger.Entry { eventID = EventTriggerType.Cancel };
            cancel.callback.AddListener(_ => cancels++);
            selected.AddComponent<EventTrigger>().triggers.Add(cancel);
            var top = new GameObject("Top", typeof(Canvas), typeof(GraphicRaycaster));
            top.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            top.GetComponent<Canvas>().sortingOrder = short.MaxValue;
            Button("Highest", 0.5f, top.transform);
            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
            InputSystem.EnableDevice(keyboard);
            IEnumerator Escape()
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Escape));
                yield return null;
                yield return null;
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null;
                yield return null;
            }
            try
            {
                yield return null;
                EventSystem.current.SetSelectedGameObject(selected);
                m_Recorder.BeginPick(FlowCommand.Wait);
                yield return Click(0.5f);
                CollectionAssert.AreEqual(new[] { "Top/Highest" }, m_Recorded);
                CollectionAssert.IsEmpty(m_Clicks);
                Assert.AreSame(selected, EventSystem.current.currentSelectedGameObject);

                m_Recorder.BeginPick(FlowCommand.Wait);
                yield return Escape();
                Assert.IsFalse(m_Recorder.IsPicking);
                Assert.AreEqual(0, cancels);

                // 고르기가 끝나면 모두 게임으로 돌아온다.
                yield return Escape();
                Assert.AreEqual(1, cancels);
                yield return Click(0.9f);
                Assert.IsNull(EventSystem.current.currentSelectedGameObject);
                yield return Click(0.5f);
                CollectionAssert.AreEqual(new[] { "Highest" }, m_Clicks);
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
                Object.DestroyImmediate(top);
            }
        }

        [UnityTest]
        public IEnumerator RecordedFlow_PlaysBack()
        {
            int gold = 1000;
            Text goldText = Label(m_Canvas, "Gold Text", 0.9f, "1000");
            Button("Shop", 0.1f).GetComponent<Button>().onClick.AddListener(() => m_Popup.SetActive(true));
            for (int i = 0; i < 2; i++)
            {
                int price = 100 * (i + 1);
                Transform slot = Box(m_Popup.transform, "Slot(Clone)", 0.2f + i * 0.3f, 0.45f + i * 0.3f).transform;
                Button("Buy", 0.5f, slot).GetComponent<Button>().onClick.AddListener(() => goldText.text = (gold -= price).ToString());
            }
            goldText.transform.SetAsLastSibling();

            string text = string.Empty;
            void Add(string line)
            {
                var doc = new FlowDocument(text);
                text = doc.Insert(doc.Items.Count, line);
            }
            m_Recorder.Tapped += path => Add(FlowScript.Format(FlowCommand.Tap, path));
            m_Recorder.Picked += (path, value) => Add(FlowScript.Format(FlowCommand.Text, path, value));
            yield return Click(0.1f);
            yield return Click(0.625f); // 두 번째 칸의 가운데
            m_Recorder.BeginPick(FlowCommand.Text);
            yield return Click(0.9f);
            Assert.AreEqual("tap Canvas/Shop\ntap Slot[1]/Buy\ntext \"Canvas/Gold Text\" = 800\n", text);
            FlowRecorder.Close();

            gold = 1000;
            goldText.text = "1000";
            m_Popup.SetActive(false);
            var errors = new List<FlowError>();
            FlowRunner runner = FlowRunner.Run(FlowScript.Parse(text, errors), (step, isFailure, done) => done(null));
            CollectionAssert.IsEmpty(errors);
            try
            {
                float limit = Time.realtimeSinceStartup + 30f;
                while (!runner.IsDone && Time.realtimeSinceStartup < limit)
                    yield return null;
                Assert.IsTrue(runner.IsDone);
                Assert.IsFalse(runner.HasFailed, runner.CurrentStep?.message);
                Assert.AreEqual(800, gold);
            }
            finally
            {
                Object.DestroyImmediate(runner.gameObject);
            }
        }
    }
}
