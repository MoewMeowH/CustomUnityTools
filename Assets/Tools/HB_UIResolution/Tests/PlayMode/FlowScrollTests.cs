using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    /// <summary>
    /// 목록을 끌어 칸을 찾는다. 목록은 <c>List/Viewport/Content/Cell(Clone)</c>이고, 칸에는 "칸 N"과 [받기] 버튼(<c>Claim</c>)이 있다.
    /// 보이는 칸은 다섯 개 반이다.
    /// </summary>
    public class FlowScrollTests
    {
        private const float k_VisibleCells = 5.5f;

        private GameObject m_EventSystem;
        private RectTransform m_Canvas;
        private FlowRunner m_Runner;
        private readonly List<string> m_Clicks = new List<string>();

        // 기록하는 동안
        private Mouse m_Mouse;
        private FlowRecorder m_Recorder;
        private InputSettings.BackgroundBehavior m_Background;
        private InputSettings.EditorInputBehaviorInPlayMode m_EditorBehavior;
        private readonly List<string> m_Lines = new List<string>();
        private readonly List<string> m_Notices = new List<string>();
        /// <summary>적은 줄과 알림이 온 차례 (<c>줄</c> · <c>알림</c>).</summary>
        private readonly List<string> m_Order = new List<string>();
        private InputSettings.UpdateMode m_UpdateMode;

        [SetUp]
        public void SetUp()
        {
            m_Clicks.Clear();
            m_Lines.Clear();
            m_Notices.Clear();
            m_Order.Clear();
            m_UpdateMode = InputSystem.settings.updateMode;
            m_EventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            var canvas = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            m_Canvas = (RectTransform)canvas.transform;
        }

        [TearDown]
        public void TearDown()
        {
            FaultyText.IsFaulty = false;
            InputSystem.settings.updateMode = m_UpdateMode;
            StopRecording();
            if (m_Runner != null)
                Object.DestroyImmediate(m_Runner.gameObject);
            Object.DestroyImmediate(m_Canvas.gameObject);
            Object.DestroyImmediate(m_EventSystem);
        }

        // ───────────── 목록 만들기 ─────────────

        private static RectTransform Rect(string name, Transform parent, Vector2 min, Vector2 max, params Type[] components)
        {
            var rt = (RectTransform)new GameObject(name, components.Prepend(typeof(RectTransform)).ToArray()).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        private static Text Label(string name, Transform parent, Vector2 min, Vector2 max, string value)
        {
            var text = Rect(name, parent, min, max, typeof(Text)).GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = value;
            text.raycastTarget = false;
            return text;
        }

        private RectTransform Frame(string name = "List", float left = 0.1f, float right = 0.9f)
        {
            RectTransform list = Rect(name, m_Canvas, new Vector2(left, 0.1f), new Vector2(right, 0.9f), typeof(Image));
            Rect("Content", Rect("Viewport", list, Vector2.zero, Vector2.one, typeof(RectMask2D)), Vector2.zero, Vector2.one);
            return list;
        }

        private RectTransform Cell(Transform content, string text, bool isVertical, float size)
        {
            RectTransform cell = Rect("Cell(Clone)", content, isVertical ? new Vector2(0f, 1f) : Vector2.zero, isVertical ? Vector2.one : new Vector2(0f, 1f), typeof(Image));
            cell.pivot = new Vector2(0f, 1f);
            cell.sizeDelta = isVertical ? new Vector2(0f, size) : new Vector2(size, 0f);
            Text label = Label("Name", cell, new Vector2(0.05f, 0.1f), new Vector2(0.5f, 0.9f), text);
            RectTransform claim = Rect("Claim", cell, new Vector2(0.6f, 0.2f), new Vector2(0.9f, 0.8f), typeof(Image), typeof(Button));
            claim.GetComponent<Button>().onClick.AddListener(() => m_Clicks.Add(label.text));
            Label("Text", claim, Vector2.zero, Vector2.one, "받기");
            return cell;
        }

        /// <summary>칸을 모두 만드는 uGUI ScrollRect.</summary>
        private ScrollRect Basic(RectTransform list, int count, bool isVertical = true, bool fromEnd = false)
        {
            var viewport = (RectTransform)list.GetChild(0);
            var content = (RectTransform)viewport.GetChild(0);
            float size = (isVertical ? list.rect.height : list.rect.width) / k_VisibleCells;
            for (int i = 0; i < count; i++)
            {
                RectTransform cell = Cell(content, "칸 " + (i + 1), isVertical, size);
                int place = fromEnd ? count - 1 - i : i;
                cell.anchoredPosition = isVertical ? new Vector2(0f, -place * size) : new Vector2(place * size, 0f);
            }
            Vector2 edge = isVertical ? new Vector2(0f, fromEnd ? 0f : 1f) : new Vector2(fromEnd ? 1f : 0f, 0f);
            content.anchorMin = edge;
            content.anchorMax = isVertical ? new Vector2(1f, edge.y) : new Vector2(edge.x, 1f);
            content.pivot = edge;
            content.sizeDelta = isVertical ? new Vector2(0f, count * size) : new Vector2(count * size, 0f);
            var scroll = list.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.vertical = isVertical;
            scroll.horizontal = !isVertical;
            return scroll;
        }

        /// <summary>칸 몇 개를 돌려쓰는 목록.</summary>
        private RecycledList Recycled(RectTransform list, int count, int cells = 8, Action<RecycledList> setUp = null)
        {
            var recycled = list.gameObject.AddComponent<RecycledList>();
            recycled.Count = count;
            recycled.Bind = (cell, index) => LabelOf(cell).text = "칸 " + (index + 1);
            setUp?.Invoke(recycled);
            float size = list.rect.height / k_VisibleCells;
            Transform content = list.GetChild(0).GetChild(0);
            recycled.Fill(Enumerable.Range(0, cells).Select(_ => Cell(content, string.Empty, true, size)).ToArray(), size, list.rect.height);
            return recycled;
        }

        private void Build(string kind, int count, string name = "List")
        {
            switch (kind)
            {
                case "recycled": Recycled(Frame(name), count); break;
                case "vertical": Basic(Frame(name), count); break;
                case "horizontal": Basic(Frame(name), count, false); break;
                case "bottom up": Basic(Frame(name), count, true, true); break;
                case "right to left": Basic(Frame(name), count, false, true); break;
                default: throw new ArgumentException(kind);
            }
        }

        /// <summary>칸 안에 가로로 끄는 목록을 넣는다. 항목은 "보상 N"이고 셋씩 보인다.</summary>
        private ScrollRect Row(RectTransform cell)
        {
            Object.DestroyImmediate(cell.Find("Claim").gameObject);
            RectTransform row = Rect("Row", cell, new Vector2(0.5f, 0f), Vector2.one, typeof(Image));
            RectTransform view = Rect("Viewport", row, Vector2.zero, Vector2.one, typeof(RectMask2D));
            RectTransform content = Rect("Content", view, Vector2.zero, new Vector2(0f, 1f));
            content.pivot = new Vector2(0f, 0.5f);
            for (int i = 0; i < 12; i++)
            {
                RectTransform item = Rect("Item(Clone)", content, Vector2.zero, new Vector2(0f, 1f), typeof(Image), typeof(Button));
                item.pivot = new Vector2(0f, 0.5f);
                item.sizeDelta = new Vector2(row.rect.width / 3f, 0f);
                item.anchoredPosition = new Vector2(i * row.rect.width / 3f, 0f);
                Text label = Label("Text", item, Vector2.zero, Vector2.one, "보상 " + (i + 1));
                item.GetComponent<Button>().onClick.AddListener(() => m_Clicks.Add(label.text));
            }
            content.sizeDelta = new Vector2(row.rect.width * 4f, 0f);
            var scroll = row.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = view;
            scroll.content = content;
            scroll.vertical = false;
            return scroll;
        }

        // ───────────── 돌리기 ─────────────

        private void Run(string text)
        {
            var errors = new List<FlowError>();
            FlowScript script = FlowScript.Parse(text, errors);
            Assert.IsEmpty(errors);
            m_Runner = FlowRunner.Run(script, (step, isFailure, done) => done(null));
        }

        private IEnumerator RunToEnd(string text)
        {
            Run(text);
            yield return WaitDone();
        }

        /// <summary><paramref name="delay"/>는 프레임마다 더 걸리게 할 시간 (밀리초).</summary>
        private IEnumerator WaitDone(Func<int> delay = null)
        {
            float limit = Time.realtimeSinceStartup + 90f;
            while (!m_Runner.IsDone && Time.realtimeSinceStartup < limit)
            {
                if (delay != null)
                    Thread.Sleep(delay());
                yield return null;
            }
            Assert.IsTrue(m_Runner.IsDone, "90초 안에 끝나지 않았다");
        }

        private string FailedMessage() => m_Runner.Results.Single(r => r.status == FlowStepResult.Failed).message;

        private void AssertPassed() =>
            Assert.IsFalse(m_Runner.HasFailed, string.Join("\n", m_Runner.Results.Select(r => $"{r.source} → {r.status} {r.message}")));

        private RectTransform Find(string path) => (RectTransform)m_Canvas.Find(path);

        private static void AssertInside(RectTransform cell, RectTransform list)
        {
            Rect area = FlowTargetFinder.ScreenRect(list), rect = FlowTargetFinder.ScreenRect(cell);
            Assert.IsTrue(rect.xMin >= area.xMin - 1.5f && rect.xMax <= area.xMax + 1.5f && rect.yMin >= area.yMin - 1.5f && rect.yMax <= area.yMax + 1.5f, $"칸 {rect} · 목록 {area}");
        }

        // ───────────── 재생 ─────────────

        [UnityTest]
        public IEnumerator Scroll_BringsCell_ThenTapHitsIt([Values("vertical", "recycled", "horizontal", "bottom up", "right to left")] string kind)
        {
            Build(kind, 30);
            yield return RunToEnd("scroll \"Cell{칸 24}\"\ntap \"Cell{칸 24}/Claim\"\nscroll \"Cell{칸 2}\"\ntap \"Cell{칸 2}/Claim\"");
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 24", "칸 2" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Scroll_StopsAsSoonAsCellIsWhole()
        {
            Build("vertical", 30);
            RectTransform content = Find("List/Viewport/Content");
            float size = Find("List").rect.height / k_VisibleCells;

            // 이미 다 보이면 끌지 않는다.
            yield return RunToEnd("scroll \"Cell{칸 5}\"");
            AssertPassed();
            Assert.AreEqual(0f, content.anchoredPosition.y, 0.01f);
            Assert.Less(m_Runner.Results[0].seconds, 1f);

            // 반만 보이면 나머지 반만 끈다.
            Object.DestroyImmediate(m_Runner.gameObject);
            yield return RunToEnd("scroll \"Cell{칸 6}\"");
            AssertPassed();
            Assert.AreEqual(size * 0.5f, content.anchoredPosition.y, 4f);

            // 목록 밖에서 보이는 것도 끌 것이 없다.
            Object.DestroyImmediate(m_Runner.gameObject);
            Rect("Title", m_Canvas, new Vector2(0f, 0.92f), Vector2.one, typeof(Image));
            float before = content.anchoredPosition.y;
            yield return RunToEnd("scroll Canvas/Title");
            AssertPassed();
            Assert.AreEqual(before, content.anchoredPosition.y, 1f); // 앞 줄이 끈 것이 아직 조금 구른다
        }

        [UnityTest]
        public IEnumerator Scroll_CellBiggerThanList_ShowsItsCenter()
        {
            ScrollRect list = Basic(Frame(), 3);
            var last = (RectTransform)list.content.GetChild(2);
            last.sizeDelta = new Vector2(0f, list.viewport.rect.height * 1.5f);
            list.content.sizeDelta = new Vector2(0f, last.sizeDelta.y - last.anchoredPosition.y);
            yield return RunToEnd("scroll \"Cell{칸 3}\"");
            AssertPassed();
            Assert.IsTrue(FlowTargetFinder.ScreenRect(list.viewport).Contains(FlowTargetFinder.ScreenRect(last).center));
        }

        [UnityTest]
        public IEnumerator Scroll_NoSuchCell_FailsAfterBothEnds([Values("vertical", "recycled")] string kind)
        {
            Build(kind, 12);
            // 글자가 저절로 바뀌는 칸이 있어도 끝인 것을 안다.
            Text clock = Label("Clock", Find("List/Viewport"), new Vector2(0f, 0.9f), Vector2.one, "0");
            Run("scroll \"Cell{칸 99}\"\nshot after");
            while (!m_Runner.IsDone)
            {
                clock.text = Time.frameCount.ToString();
                yield return null;
            }
            StringAssert.Contains("양쪽 끝까지", FailedMessage());
            StringAssert.Contains("List/Viewport", FailedMessage());
            Assert.AreEqual(FlowStepResult.NotRun, m_Runner.Results[1].status);
            Assert.Less(m_Runner.Results[0].seconds, 20f);
        }

        [UnityTest]
        public IEnumerator Scroll_IgnoresShortTimeout_WhileListMoves()
        {
            Build("recycled", 60);
            yield return RunToEnd("timeout 1\nscroll \"Cell{칸 55}\"\ntap \"Cell{칸 55}/Claim\"");
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 55" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Scroll_WaitsForListAndItsCells()
        {
            RectTransform list = Frame();
            list.gameObject.SetActive(false);
            Run("scroll \"Viewport/Content/Cell{칸 9}\"\ntap \"Cell{칸 9}/Claim\"");
            yield return new WaitForSecondsRealtime(0.5f);
            list.gameObject.SetActive(true);
            ScrollRect scroll = Basic(list, 0);
            yield return new WaitForSecondsRealtime(3f);
            Assert.IsFalse(m_Runner.IsDone, "빈 목록을 끝까지 본 것으로 쳤다");
            Object.DestroyImmediate(scroll);
            Basic(list, 15);
            yield return WaitDone();
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 9" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Scroll_LoadsMoreAtEnd_KeepsGoing()
        {
            RectTransform list = Frame();
            RecycledList recycled = Recycled(list, 10);
            Run("scroll \"Cell{칸 18}\"\ntap \"Cell{칸 18}/Claim\"");
            float bottom = 4.5f * list.rect.height / k_VisibleCells, since = 0f;
            while (!m_Runner.IsDone)
            {
                since = recycled.Offset >= bottom - 1f ? since + Time.unscaledDeltaTime : 0f;
                if (since > 0.6f)
                    recycled.Count = 20;
                yield return null;
            }
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 18" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Scroll_ListNotFound_SaysWhy()
        {
            Basic(Frame("Left", 0f, 0.45f), 10);
            Basic(Frame("Right", 0.55f, 1f), 10);
            yield return RunToEnd("timeout 0.5\nscroll \"Cell{칸 8}\"");
            StringAssert.Contains("목록 2개", FailedMessage());
            StringAssert.Contains("Left/Viewport", FailedMessage());
            StringAssert.Contains("Right/Viewport", FailedMessage());

            Object.DestroyImmediate(m_Runner.gameObject);
            yield return RunToEnd("scroll \"Right/Viewport/Content/Cell{칸 8}\"\ntap \"Right/Viewport/Content/Cell{칸 8}/Claim\"");
            AssertPassed();
            Assert.AreEqual(0f, Find("Left/Viewport/Content").anchoredPosition.y, 0.01f);

            Object.DestroyImmediate(m_Runner.gameObject);
            yield return RunToEnd("timeout 0.5\nscroll Nowhere/Row");
            StringAssert.Contains("그런 이름이 없다", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Tap_CellOutsideView_SuggestsScroll()
        {
            Build("vertical", 30);
            yield return RunToEnd("timeout 0.5\ntap \"Cell{칸 20}/Claim\"");
            StringAssert.Contains("scroll", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Scroll_StartsWhereListTakesDrag([Values("Slider", "ScrollRect")] string inner)
        {
            RectTransform list = Frame();
            ScrollRect scroll = Basic(list, 20);
            foreach (Transform cell in scroll.content)
            {
                // 칸을 거의 다 덮는다. 목록이 직접 받는 곳은 오른쪽 끝뿐이다.
                RectTransform cover = Rect("Inner", cell, Vector2.zero, new Vector2(0.9f, 1f), typeof(Image), inner == "Slider" ? typeof(Slider) : typeof(ScrollRect));
                if (cover.TryGetComponent(out ScrollRect nested))
                {
                    nested.vertical = false;
                    nested.content = Rect("Items", cover, Vector2.zero, Vector2.one);
                }
            }
            yield return RunToEnd("scroll \"Cell{칸 15}\"");
            AssertPassed();
            AssertInside(scroll.content.GetChild(14) as RectTransform, list);
        }

        [UnityTest]
        public IEnumerator Scroll_OnlyInnerThingsTakeDrag_SaysListDoesNotMove()
        {
            ScrollRect scroll = Basic(Frame(), 20);
            foreach (Transform cell in scroll.content)
                Rect("Inner", cell, Vector2.zero, Vector2.one, typeof(Image), typeof(Slider));
            yield return RunToEnd("timeout 1\nscroll \"Cell{칸 15}\"");
            StringAssert.Contains("목록이 움직이지 않는다", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Scroll_BehindPopup_SaysWhatCovers()
        {
            Build("vertical", 20);
            Rect("Popup", m_Canvas, Vector2.zero, Vector2.one, typeof(Image));
            yield return RunToEnd("timeout 0.5\nscroll \"Cell{칸 15}\"");
            StringAssert.Contains("가려졌다", FailedMessage());
            StringAssert.Contains("Canvas/Popup", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Scroll_CenterUnderFloatingBar_GoesFurther()
        {
            RectTransform list = Frame();
            ScrollRect scroll = Basic(list, 20);
            RectTransform bar = Rect("Bar", m_Canvas, new Vector2(0f, 0.1f), new Vector2(1f, 0.3f), typeof(Image));
            yield return RunToEnd("scroll \"Cell{칸 10}/Claim\"\ntap \"Cell{칸 10}/Claim\"");
            AssertPassed();
            Assert.IsNull(m_Runner.Results[0].message);
            Assert.IsNull(m_Runner.Results[1].message);
            CollectionAssert.AreEqual(new[] { "칸 10" }, m_Clicks);

            // 맨 아래 칸은 더 올라올 수 없다. 보이는 데까지 하고 알린다.
            Object.DestroyImmediate(m_Runner.gameObject);
            bar.anchorMax = new Vector2(1f, 0.19f);
            yield return RunToEnd("scroll \"Cell{칸 20}/Claim\"");
            AssertPassed();
            StringAssert.Contains("Canvas/Bar", m_Runner.Results[0].message);
        }

        [UnityTest]
        public IEnumerator Scroll_ListClosedMidway_FailsWithReason([Values(false, true)] bool isDestroyed)
        {
            Build("recycled", 200);
            Run("timeout 1\nscroll \"Cell{칸 190}\"");
            yield return new WaitForSecondsRealtime(1.2f);
            Assert.IsFalse(m_Runner.IsDone);
            if (isDestroyed)
                Object.DestroyImmediate(Find("List").gameObject);
            else
                Find("List").gameObject.SetActive(false);
            yield return WaitDone();
            StringAssert.Contains("화면에 없다", FailedMessage());
        }

        /// <summary>쪽으로 붙는 목록은 절반을 넘겨 끌지 않으면 되돌아간다. 막 나온 칸이 다 보이는 데는 아직 절반이 아니다.</summary>
        [UnityTest]
        public IEnumerator Scroll_PagedList_ReachesFirstCellsOfNextPage([Values(0, 60)] int milliseconds)
        {
            RectTransform list = Frame();
            Recycled(list, 20, 7, recycled => recycled.Page = list.rect.height);
            Run("scroll \"Cell{칸 8}\"\ntap \"Cell{칸 8}/Claim\"\nscroll \"Cell{칸 2}\"\ntap \"Cell{칸 2}/Claim\"");
            yield return WaitDone(() => milliseconds);
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 8", "칸 2" }, m_Clicks);
        }

        /// <summary>프레임이 튀면 칸이 한참 안쪽에서 처음 보이거나 지나친다. 그래도 들어온 끝에 세워야 찍은 그림이 돌릴 때마다 같다.</summary>
        [UnityTest]
        public IEnumerator Scroll_UnevenFrames_StopsAtSamePlace([Values("vertical", "recycled")] string kind, [Values(1, 2)] int seed)
        {
            Build(kind, 60);
            var random = new System.Random(seed);
            foreach ((int number, float sign) in new[] { (30, 1f), (12, -1f), (24, 1f) })
            {
                if (m_Runner != null)
                    Object.DestroyImmediate(m_Runner.gameObject);
                Run($"scroll \"Content/Cell{{칸 {number}}}\"");
                yield return WaitDone(() => random.Next(4) == 0 ? 120 : 0);
                AssertPassed();
                yield return Settle(ListOf());
                string edge = NameOf(ListOf().WholeCells(true, sign)[0]);
                Assert.LessOrEqual(Math.Abs(int.Parse(edge.Substring(2)) - number), 1, $"칸 {number}까지 끌었는데 들어온 끝에 있는 칸은 {edge}");
            }
        }

        /// <summary>칸은 제자리에 있고 글자만 바뀌는 목록. 떼고 나서도 한동안 글자가 바뀐다.</summary>
        [UnityTest]
        public IEnumerator Scroll_OnlyTextsChange_KeepsGoing()
        {
            Recycled(Frame(), 60, 5, recycled =>
            {
                recycled.IsInPlace = true;
                recycled.Remaining = 0.001f;
            });
            Text clock = Label("Clock", Find("List/Viewport"), new Vector2(0f, 0.9f), Vector2.one, "0");
            Run("scroll \"Cell{칸 50}\"\ntap \"Cell{칸 50}/Claim\"");
            while (!m_Runner.IsDone)
            {
                clock.text = Time.frameCount.ToString();
                yield return null;
            }
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 50" }, m_Clicks);
        }

        /// <summary>한 번에 칸의 절반이 반대쪽으로 옮겨지면 간 것과 온 것이 비긴다. 글자까지 같으면 움직인 것을 알 길이 자리뿐이다.</summary>
        [UnityTest]
        public IEnumerator Scroll_HalfOfCellsWrapped_IsNotEnd()
        {
            Recycled(Frame(), 60, 8, recycled =>
            {
                recycled.HasInertia = false;
                recycled.Bind = (cell, index) => LabelOf(cell).text = index == 39 ? "보물" : "상자";
            });
            yield return RunToEnd("scroll Cell{보물}\ntap Cell{보물}/Claim");
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "보물" }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Scroll_ListClosedWhileUncovering_Fails()
        {
            Build("vertical", 20);
            Rect("Bar", m_Canvas, new Vector2(0f, 0.1f), new Vector2(1f, 0.3f), typeof(Image));
            Run("timeout 1\nscroll \"Cell{칸 10}/Claim\"");
            FlowList list = ListOf();
            RectTransform claim = (RectTransform)Find("List/Viewport/Content").GetChild(9).Find("Claim");
            while (list.Missing(claim, true) != 0f || IsTouched())
                yield return null;
            // 다 보이지만 가려져 있다. 비켜나기를 기다리는 동안 창이 닫힌다.
            yield return Settle(list);
            Assert.IsFalse(m_Runner.IsDone);
            Find("List").gameObject.SetActive(false);
            yield return WaitDone();
            StringAssert.Contains("화면에 없다", FailedMessage());
        }

        [UnityTest]
        public IEnumerator Scroll_TouchNotRead_Fails_AndLiftsFinger([Values("press", "release")] string lost)
        {
            Build("vertical", 30);
            if (lost == "press")
                InputSystem.settings.updateMode = InputSettings.UpdateMode.ProcessEventsManually;
            Run("timeout 1\nscroll \"Cell{칸 24}\"");
            if (lost == "release")
            {
                while (!IsTouched())
                    yield return null;
                InputSystem.settings.updateMode = InputSettings.UpdateMode.ProcessEventsManually;
            }
            yield return WaitDone();
            StringAssert.Contains(lost == "press" ? "손가락을 댔지만" : "손을 뗀 것이", FailedMessage());

            InputSystem.settings.updateMode = m_UpdateMode;
            yield return null;
            yield return null;
            Assert.IsFalse(IsTouched(), "손가락이 눌린 채 남았다");
        }

        [UnityTest]
        public IEnumerator Scroll_ErrorWhileDragging_Fails_AndLiftsFinger()
        {
            Build("vertical", 30);
            Transform first = Find("List/Viewport/Content").GetChild(0);
            Object.DestroyImmediate(first.Find("Name").gameObject);
            Rect("Name", first, Vector2.zero, new Vector2(0.5f, 1f), typeof(FaultyText));
            Run("scroll \"Cell{칸 24}\"");
            while (!m_Runner.IsDone)
            {
                FaultyText.IsFaulty = IsTouched();
                yield return null;
            }
            FaultyText.IsFaulty = false;
            StringAssert.Contains("시험용 예외", FailedMessage());
            yield return null;
            yield return null;
            Assert.IsFalse(IsTouched(), "손가락이 눌린 채 남았다");
        }

        private static bool IsTouched() => Touchscreen.current != null && Touchscreen.current.primaryTouch.press.isPressed;

        /// <summary>따로 정렬하는 Canvas 안은 바깥 마스크에 잘리지 않는다 (Dropdown이 펼친 목록).</summary>
        [UnityTest]
        public IEnumerator Scroll_ListOnItsOwnCanvas_IgnoresMaskOutside()
        {
            RectTransform box = Rect("Box", m_Canvas, new Vector2(0.1f, 0.05f), new Vector2(0.9f, 0.15f), typeof(Image), typeof(RectMask2D));
            RectTransform list = Frame();
            list.SetParent(box, false);
            list.anchorMin = new Vector2(0f, 1.5f);
            list.anchorMax = new Vector2(1f, 9f);
            var canvas = list.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 1;
            list.gameObject.AddComponent<GraphicRaycaster>();
            Basic(list, 30);
            yield return RunToEnd("scroll \"Cell{칸 24}\"\ntap \"Cell{칸 24}/Claim\"");
            AssertPassed();
            CollectionAssert.AreEqual(new[] { "칸 24" }, m_Clicks);
        }

        /// <summary>끌 자리를 한 번 찾는 데 레이캐스트가 100번 든다.</summary>
        [UnityTest]
        public IEnumerator Scroll_BehindPopup_DoesNotSearchEveryPoll()
        {
            Build("vertical", 20);
            var counter = Rect("Popup", m_Canvas, Vector2.zero, Vector2.one, typeof(Image), typeof(RaycastCounter)).GetComponent<RaycastCounter>();
            yield return RunToEnd("timeout 3\nscroll \"Cell{칸 15}\"");
            StringAssert.Contains("가려졌다", FailedMessage());
            Assert.Less(counter.Count, 1000);
        }

        /// <summary>거꾸로 쌓이는 목록에서 앞 줄이 맞는 쪽을 알아냈으면, 다음 줄은 처음으로 되돌아가지 않는다.</summary>
        [UnityTest]
        public IEnumerator Scroll_SameListAgain_StartsTheWayThatWorked()
        {
            RectTransform list = Frame();
            RecycledList recycled = Recycled(list, 60, setUp: r => r.IsFromBottom = true);
            Run("scroll \"Cell{칸 20}\"\nscroll \"Cell{칸 40}\"");
            float start = -1f, nearest = float.MaxValue;
            while (!m_Runner.IsDone)
            {
                if (m_Runner.Results[0].status == FlowStepResult.Passed)
                {
                    if (start < 0f)
                        start = recycled.Offset;
                    nearest = Mathf.Min(nearest, recycled.Offset);
                }
                yield return null;
            }
            AssertPassed();
            Assert.Greater(nearest, start - list.rect.height / k_VisibleCells);
        }

        // ───────────── 목록 찾기 ─────────────

        [Test]
        public void List_IsFoundFromCell_NotFromScrollbar()
        {
            RectTransform list = Frame();
            ScrollRect scroll = Basic(list, 3);
            RectTransform bar = Rect("Bar", list, new Vector2(0.95f, 0f), Vector2.one, typeof(Image), typeof(Scrollbar));
            FlowList found = FlowList.Of(scroll.content.GetChild(1).GetChild(0));
            Assert.AreEqual(list.gameObject, found.Handler);
            Assert.AreEqual(scroll.viewport, found.Viewport);
            Assert.IsNull(FlowList.Of(bar));
            Assert.IsNull(FlowList.Of(list));

            // 칸 안의 마스크(아바타)는 목록의 창이 아니다.
            Object.DestroyImmediate(scroll);
            Recycled(list, 10);
            RectTransform avatar = Rect("Avatar", list.GetChild(0).GetChild(0).GetChild(0), Vector2.zero, new Vector2(0.1f, 1f), typeof(Image), typeof(Mask));
            found = FlowList.Of(Rect("Face", avatar, Vector2.zero, Vector2.one, typeof(Image)));
            Assert.AreEqual(list.gameObject, found.Handler);
            Assert.AreEqual(list.GetChild(0), found.Viewport);
        }

        /// <summary>끌기를 받으면서 제 내용을 자르는 칸 (EventTrigger는 끌기도 받는다). 자를 것이 넘치지 않으면 목록이 아니다.</summary>
        [Test]
        public void List_CellTakesDragAndMasks_IsNotTheList()
        {
            RectTransform list = Frame();
            Basic(list, 10);
            Transform cell = Find("List/Viewport/Content").GetChild(0);
            cell.gameObject.AddComponent<EventTrigger>();
            cell.gameObject.AddComponent<RectMask2D>();
            Assert.AreEqual(list.gameObject, FlowList.Of(cell.Find("Claim")).Handler);
        }

        /// <summary>TMP는 화면을 그릴 때 글자를 풀어 둔다. 막 바꾼 글자는 그 전에도 새 글자로 읽어야 한다.</summary>
        [Test]
        public void ReadText_TmpNotDrawnYet_GivesNewText()
        {
            RectTransform rt = Rect("Tmp", m_Canvas, Vector2.zero, Vector2.one);
            rt.gameObject.SetActive(false);
            var type = Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro", true);
            type.GetProperty("text").SetValue(rt.gameObject.AddComponent(type), "칸 1");
            Assert.IsTrue(FlowTargetFinder.TryReadText(rt, out string raw, out string plain));
            Assert.AreEqual("칸 1", raw);
            Assert.AreEqual("칸 1", plain);
        }

        // ───────────── 기록 ─────────────

        private void StartRecording()
        {
            InputSettings settings = InputSystem.settings;
            m_Background = settings.backgroundBehavior;
            m_EditorBehavior = settings.editorInputBehaviorInPlayMode;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            m_Mouse = InputSystem.AddDevice<Mouse>();
            InputSystem.EnableDevice(m_Mouse);
            m_Recorder = FlowRecorder.GetOrCreate();
            m_Recorder.IsRecording = true;
            m_Recorder.Tapped += path => AddLine(FlowScript.Format(FlowCommand.Tap, path));
            m_Recorder.Scrolled += (path, kind) =>
            {
                string line = FlowScript.Format(FlowCommand.Scroll, path);
                if (kind == FlowScrollLine.Repeated && m_Lines.Contains(line))
                    return;
                if (kind == FlowScrollLine.Continued)
                    m_Lines.RemoveAt(m_Lines.Count - 1);
                AddLine(line);
            };
            m_Recorder.Picked += (path, text) => AddLine(FlowScript.Format(text == null ? FlowCommand.Gone : FlowCommand.Text, path, text ?? string.Empty));
            m_Recorder.Noticed += message =>
            {
                m_Notices.Add(message);
                m_Order.Add("알림");
            };
        }

        private void AddLine(string line)
        {
            m_Lines.Add(line);
            m_Order.Add("줄");
        }

        private void StopRecording()
        {
            if (m_Mouse == null)
                return;
            FlowRecorder.Close();
            InputSystem.RemoveDevice(m_Mouse);
            m_Mouse = null;
            InputSystem.settings.backgroundBehavior = m_Background;
            InputSystem.settings.editorInputBehaviorInPlayMode = m_EditorBehavior;
        }

        private void QueueMouse(Vector2 position, bool down, float wheel = 0f)
        {
            var state = new MouseState { position = position, scroll = new Vector2(0f, wheel) };
            InputSystem.QueueStateEvent(m_Mouse, down ? state.WithButton(MouseButton.Left) : state);
        }

        /// <summary>목록 가운데를 지나며 <paramref name="move"/>만큼 끈다 (목록 크기의 비율). 멈추지 않고 떼어, 떼고도 구른다.</summary>
        private IEnumerator Flick(Vector2 move, string list = "List", float x = 0.5f)
        {
            const float seconds = 0.15f;
            Rect area = FlowTargetFinder.ScreenRect(Find(list));
            Vector2 distance = Vector2.Scale(area.size, move);
            Vector2 from = area.position + Vector2.Scale(area.size, new Vector2(x, 0.5f)) - distance * 0.5f;
            QueueMouse(from, false);
            yield return null;
            QueueMouse(from, true);
            yield return null;
            // 끌기로 치는 문턱을 넘은 자리부터 목록이 따라온다. 프레임 속도가 달라도 같은 만큼 움직이게 문턱만 먼저 넘는다.
            QueueMouse(from + distance.normalized * (EventSystem.current.pixelDragThreshold + 1f), true);
            yield return null;
            for (float start = Time.realtimeSinceStartup, part = 0f; part < 1f;)
            {
                part = Mathf.Min(1f, (Time.realtimeSinceStartup - start) / seconds);
                QueueMouse(from + distance * part, true);
                yield return null;
            }
            QueueMouse(from + distance, false);
            yield return null;
        }

        private IEnumerator ClickAt(Vector2 position)
        {
            QueueMouse(position, false);
            yield return null;
            QueueMouse(position, true);
            yield return null;
            QueueMouse(position, false);
            yield return null;
            yield return null;
        }

        /// <summary>목록이 멎고 그것을 적을 때까지.</summary>
        private static IEnumerator Settle(FlowList list)
        {
            float still = Time.realtimeSinceStartup;
            Dictionary<Transform, Vector2> places = list.Places();
            while (Time.realtimeSinceStartup - still < 0.4f)
            {
                yield return null;
                Dictionary<Transform, Vector2> now = list.Places();
                if (!FlowList.IsSame(places, now))
                {
                    still = Time.realtimeSinceStartup;
                    places = now;
                }
            }
        }

        private FlowList ListOf(string name = "List") => FlowList.Around(Find(name + "/Viewport/Content"));

        /// <summary>목록 가운데쯤에 다 보이는 칸.</summary>
        private RectTransform MiddleCell()
        {
            Rect area = FlowTargetFinder.ScreenRect(Find("List"));
            return Find("List/Viewport/Content").Cast<RectTransform>().Where(c => c.gameObject.activeInHierarchy)
                .OrderBy(c => (FlowTargetFinder.ScreenRect(c).center - area.center).sqrMagnitude).First();
        }

        private static Text LabelOf(Transform cell) => cell.Find("Name").GetComponent<Text>();

        private static string NameOf(Transform cell) => LabelOf(cell).text;

        private IEnumerator Click(Transform item) => ClickAt(FlowTargetFinder.ScreenRect((RectTransform)item).center);

        /// <summary>가로 목록을 항목 두 개쯤 왼쪽으로 끈다.</summary>
        private IEnumerator DragRow(ScrollRect row)
        {
            Rect area = FlowTargetFinder.ScreenRect((RectTransform)row.transform);
            QueueMouse(area.center + Vector2.right * area.width * 0.4f, true);
            yield return null;
            for (int i = 1; i <= 6; i++)
            {
                QueueMouse(area.center + Vector2.right * area.width * (0.4f - 0.13f * i), true);
                yield return null;
            }
            QueueMouse(area.center - Vector2.right * area.width * 0.38f, false);
        }

        [UnityTest]
        public IEnumerator Recorded_FlickAndClick_PlaysBackOnNewList([Values("vertical", "recycled", "horizontal", "bottom up", "right to left")] string kind)
        {
            Build(kind, 60);
            StartRecording();
            Vector2 move = kind == "horizontal" ? Vector2.left : kind == "right to left" ? Vector2.right : kind == "bottom up" ? Vector2.down : Vector2.up;
            yield return Flick(move * 0.7f);
            yield return Flick(move * 0.7f);
            yield return Settle(ListOf());
            Assert.AreEqual(1, m_Lines.Count, string.Join("\n", m_Lines));
            RectTransform cell = MiddleCell();
            string clicked = NameOf(cell);
            Assert.Greater(int.Parse(clicked.Substring(2)), 6, "처음 화면에 없던 칸이어야 한다");
            yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)cell.GetChild(1)).center);
            CollectionAssert.AreEqual(new[] { clicked }, m_Clicks);
            CollectionAssert.AreEqual(new[] { $"scroll \"Cell{{{clicked}}}/Claim\"", $"tap \"Cell{{{clicked}}}/Claim\"" }, m_Lines);
            CollectionAssert.IsEmpty(m_Notices);
            StopRecording();

            Object.DestroyImmediate(Find("List").gameObject);
            Build(kind, 60);
            m_Clicks.Clear();
            yield return RunToEnd(string.Join("\n", m_Lines));
            AssertPassed();
            CollectionAssert.AreEqual(new[] { clicked }, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Recorded_ScrollOnly_ShowsSameCells([Values("vertical", "recycled")] string kind, [Values(false, true)] bool goesBack)
        {
            Build(kind, 200);
            StartRecording();
            yield return Flick(Vector2.up * 0.8f);
            yield return Settle(ListOf());
            string first = m_Lines.Single();
            yield return Flick(goesBack ? Vector2.down * 0.2f : Vector2.up * 0.6f);
            yield return Settle(ListOf());
            Assert.AreEqual(1, m_Lines.Count, "이어서 끈 것은 한 줄로 적는다");
            Assert.AreNotEqual(first, m_Lines[0]);
            CollectionAssert.IsEmpty(m_Notices);
            string middle = NameOf(MiddleCell());
            StopRecording();

            Object.DestroyImmediate(Find("List").gameObject);
            Build(kind, 200);
            yield return RunToEnd(m_Lines[0]);
            AssertPassed();
            yield return Settle(ListOf());
            int apart = Math.Abs(int.Parse(NameOf(MiddleCell()).Substring(2)) - int.Parse(middle.Substring(2)));
            Assert.LessOrEqual(apart, 1, $"기록할 때 가운데 {middle}, {m_Lines[0]}, 재생 뒤 가운데 {NameOf(MiddleCell())}");
        }

        /// <summary>재생은 적힌 칸이 막 들어온 데서 멈춘다. 기록할 때 그 뒤에 보이던 칸은 아직 화면 밖이다.</summary>
        [UnityTest]
        public IEnumerator Recorded_ClickFurtherCell_AfterOtherLine_PlaysBack([Values("shot", "tap", "text")] string between)
        {
            Build("vertical", 60);
            Find("List").GetComponent<ScrollRect>().inertia = false;
            StartRecording();
            yield return Flick(Vector2.up * 0.8f);
            yield return Settle(ListOf());
            Transform content = Find("List/Viewport/Content");
            if (between == "shot")
                m_Recorder.FinishScroll();
            else
                yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)content.GetChild(6).GetChild(1)).center);
            if (between == "text")
            {
                m_Recorder.BeginPick(FlowCommand.Text);
                yield return null;
                yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)content.GetChild(9).GetChild(0)).center);
                Assert.AreEqual("text \"Cell{칸 10}/Name\" = 칸 10", m_Lines.Last());
            }
            // 끝에 걸친 칸
            yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)content.GetChild(9).GetChild(1)).center);
            Assert.AreEqual("칸 10", m_Clicks.Last());
            string[] clicks = m_Clicks.ToArray();
            StopRecording();

            Object.DestroyImmediate(Find("List").gameObject);
            Build("vertical", 60);
            m_Clicks.Clear();
            yield return RunToEnd(string.Join("\n", m_Lines));
            AssertPassed();
            CollectionAssert.AreEqual(clicks, m_Clicks);
        }

        [UnityTest]
        public IEnumerator Recorded_Wheel_IsScroll_AndTapSplitsLines()
        {
            Build("vertical", 60);
            Find("List").GetComponent<ScrollRect>().scrollSensitivity = 1f;
            StartRecording();
            Vector2 center = FlowTargetFinder.ScreenRect(Find("List")).center;
            for (int i = 0; i < 3; i++)
            {
                QueueMouse(center, false, -120f);
                yield return null;
            }
            QueueMouse(center, false);
            yield return Settle(ListOf());
            Assert.AreEqual(1, m_Lines.Count);
            StringAssert.StartsWith("scroll \"Content/Cell{칸 ", m_Lines[0]);

            yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)MiddleCell().GetChild(1)).center);
            Assert.AreEqual(2, m_Lines.Count);
            RectTransform content = Find("List/Viewport/Content");
            float before = content.anchoredPosition.y;
            QueueMouse(center, false, -120f);
            yield return null;
            QueueMouse(center, false);
            yield return Settle(ListOf());
            Assert.Greater(content.anchoredPosition.y, before + 5f);
            Assert.AreEqual("scroll tap scroll", string.Join(" ", m_Lines.Select(line => line.Split(' ')[0])));
            CollectionAssert.IsEmpty(m_Notices);
        }

        [UnityTest]
        public IEnumerator Recorded_ClickWhileRolling_IsWritten_WithWarning()
        {
            Build("vertical", 60);
            // 누르는 순간까지 목록이 얼마나 굴렀든 버튼이 눌리게 칸 높이를 채운다.
            foreach (Transform cell in Find("List/Viewport/Content"))
            {
                var claim = (RectTransform)cell.GetChild(1);
                claim.anchorMin = new Vector2(0.6f, 0f);
                claim.anchorMax = new Vector2(0.9f, 1f);
            }
            StartRecording();
            yield return Flick(Vector2.up * 0.7f);
            CollectionAssert.IsEmpty(m_Lines);
            yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)MiddleCell().GetChild(1)).center);
            Assert.AreEqual("scroll tap", string.Join(" ", m_Lines.Select(line => line.Split(' ')[0])));
            Assert.AreEqual(m_Lines[0].Substring("scroll".Length), m_Lines[1].Substring("tap".Length));
            StringAssert.Contains("구르는 중", m_Notices.Single());
        }

        [UnityTest]
        public IEnumerator Recorded_CellsWithoutOwnText_AreByOrder_WithWarning()
        {
            Build("vertical", 30);
            foreach (Transform cell in Find("List/Viewport/Content"))
                cell.GetChild(0).GetComponent<Text>().text = "같은 글자";
            StartRecording();
            yield return Flick(Vector2.up * 0.7f);
            yield return Settle(ListOf());
            StringAssert.StartsWith("scroll Content/Cell[", m_Lines.Single());
            StringAssert.Contains("순번", m_Notices.Single());
            yield return ClickAt(FlowTargetFinder.ScreenRect((RectTransform)MiddleCell().GetChild(1)).center);
            Assert.AreEqual(2, m_Lines.Count);
            StringAssert.StartsWith("tap Cell[", m_Lines[1]);
            StringAssert.Contains("순번", m_Notices[1]);
        }

        [UnityTest]
        public IEnumerator Recorded_DragThatMovesNothing_IsNoticed()
        {
            Build("vertical", 3);
            Find("List").GetComponent<ScrollRect>().movementType = ScrollRect.MovementType.Clamped;
            StartRecording();
            yield return Flick(Vector2.up * 0.5f);
            yield return Settle(ListOf());
            CollectionAssert.IsEmpty(m_Lines);
            StringAssert.Contains("움직이지 않았다", m_Notices.Single());

            Find("List").gameObject.SetActive(false);
            RectTransform stick = Rect("Stick", m_Canvas, new Vector2(0.1f, 0.1f), new Vector2(0.9f, 0.9f), typeof(EventTrigger));
            Rect("Knob", stick, Vector2.zero, Vector2.one, typeof(Image), typeof(Button));
            yield return Flick(Vector2.up * 0.5f, "Stick");
            CollectionAssert.IsEmpty(m_Lines);
            Assert.AreEqual(2, m_Notices.Count);
            StringAssert.Contains("Canvas/Stick", m_Notices[1]);
        }

        [UnityTest]
        public IEnumerator Recorded_ListInList_WritesOuterFirst()
        {
            ScrollRect outer = Basic(Frame(), 20);
            var cell = (RectTransform)outer.content.GetChild(9);
            ScrollRect row = Row(cell);
            StartRecording();
            FlowList outerList = ListOf(), innerList = FlowList.Around(row.content);
            Assert.AreSame(row.gameObject, innerList.Handler);
            outer.content.anchoredPosition = new Vector2(0f, cell.sizeDelta.y * 6f);
            yield return null;

            yield return Flick(Vector2.up * 0.1f, x: 0.2f); // 안쪽 목록이 없는 왼쪽
            yield return Settle(outerList);
            Assert.AreEqual(1, m_Lines.Count);
            StringAssert.StartsWith("scroll \"Content/Cell{칸 ", m_Lines[0]);
            yield return DragRow(row);
            yield return Settle(innerList);
            Assert.AreEqual(2, m_Lines.Count, string.Join("\n", m_Lines));
            StringAssert.Contains("Item{보상 ", m_Lines[1]);
            CollectionAssert.IsEmpty(m_Notices);
        }

        /// <summary>바깥 목록의 끝에 걸친 칸 안의 것을 눌렀다. 바깥을 끄는 줄이 그 칸까지가 아니면 재생할 때 안 보인다.</summary>
        [UnityTest]
        public IEnumerator Recorded_ClickInInnerList_PlaysBack([Values(false, true)] bool isInnerMoved)
        {
            ScrollRect Lists()
            {
                ScrollRect outer = Basic(Frame(), 20);
                outer.inertia = false;
                ScrollRect inner = Row((RectTransform)outer.content.GetChild(9));
                inner.inertia = false;
                return inner;
            }

            ScrollRect row = Lists();
            StartRecording();
            yield return Flick(Vector2.up * 0.8f, x: 0.2f);
            yield return Settle(ListOf());
            if (isInnerMoved)
            {
                yield return DragRow(row);
                yield return Settle(FlowList.Around(row.content));
            }
            yield return Click(row.content.GetChild(isInnerMoved ? 3 : 1));
            string[] clicks = m_Clicks.ToArray();
            Assert.AreEqual(1, clicks.Length);
            StopRecording();

            Object.DestroyImmediate(Find("List").gameObject);
            Lists();
            m_Clicks.Clear();
            yield return RunToEnd(string.Join("\n", m_Lines));
            AssertPassed();
            CollectionAssert.AreEqual(clicks, m_Clicks);
        }

        /// <summary>칸이 둘이면 지금 하나뿐인 글자라도, 다른 칸끼리 같은 자리의 글자가 겹치면 이 칸만의 것이라고 볼 수 없다.</summary>
        [UnityTest]
        public IEnumerator Recorded_LabelSharedByOtherCells_IsPassedOver()
        {
            RecycledList recycled = Recycled(Frame(), 40);
            foreach (Transform cell in Find("List/Viewport/Content"))
                Label("Grade", cell, Vector2.zero, Vector2.zero, string.Empty).transform.SetAsFirstSibling();
            Action<Transform, int> bind = recycled.Bind;
            recycled.Bind = (cell, index) =>
            {
                bind(cell, index);
                cell.Find("Grade").GetComponent<Text>().text = index % 17 == 3 ? "영웅" : "희귀";
            };
            recycled.Refresh();
            StartRecording();
            yield return Click(Find("List/Viewport/Content").GetChild(3).Find("Claim"));
            CollectionAssert.AreEqual(new[] { "tap \"Cell{칸 4}/Claim\"" }, m_Lines);
        }

        /// <summary>창에서 줄을 지웠으면 다음에 같은 칸을 누를 때 다시 적는다. 그대로 있으면 또 적지 않는다.</summary>
        [UnityTest]
        public IEnumerator Recorded_ScrollLineDeleted_IsWrittenAgain()
        {
            Build("vertical", 60);
            StartRecording();
            yield return Flick(Vector2.up * 0.8f);
            yield return Settle(ListOf());
            Transform claim = MiddleCell().Find("Claim");
            yield return Click(claim);
            string scroll = m_Lines[0], tap = m_Lines[1];
            yield return Click(claim);
            CollectionAssert.AreEqual(new[] { scroll, tap, tap }, m_Lines);
            m_Lines.RemoveRange(0, 2);
            yield return Click(claim);
            CollectionAssert.AreEqual(new[] { tap, scroll, tap }, m_Lines);
        }

        /// <summary>창은 줄을 넣을 때 앞 안내를 지운다.</summary>
        [UnityTest]
        public IEnumerator Recorded_Notice_ComesAfterLine()
        {
            Build("vertical", 3);
            Find("List").GetComponent<ScrollRect>().movementType = ScrollRect.MovementType.Clamped;
            RectTransform ok = Rect("Ok", m_Canvas, new Vector2(0.1f, 0.92f), new Vector2(0.9f, 1f), typeof(Image), typeof(Button));
            StartRecording();
            yield return Flick(Vector2.up * 0.5f);
            yield return Click(ok);
            Assert.AreEqual("tap Canvas/Ok", m_Lines.Single());
            StringAssert.Contains("움직이지 않았다", m_Notices.Single());
            Assert.AreEqual("줄 알림", string.Join(" ", m_Order));
        }

        /// <summary>칸도 버튼이고 그 가운데에 다른 버튼이 있다. 그 버튼이 칸을 가린 것은 아니다.</summary>
        [UnityTest]
        public IEnumerator Recorded_ButtonInTheMiddleOfCell_IsNotCover()
        {
            Build("vertical", 60);
            foreach (Transform cell in Find("List/Viewport/Content"))
            {
                cell.gameObject.AddComponent<Button>();
                ((RectTransform)cell.Find("Claim")).anchorMin = new Vector2(0.3f, 0.2f);
            }
            StartRecording();
            yield return Flick(Vector2.up * 0.7f);
            yield return Settle(ListOf());
            CollectionAssert.IsEmpty(m_Notices);
            StringAssert.StartsWith("scroll \"Content/Cell{칸 ", m_Lines.Single());
            StopRecording();

            yield return RunToEnd("scroll \"Cell{칸 30}\"");
            AssertPassed();
            Assert.IsNull(m_Runner.Results[0].message);
        }

        /// <summary>사라지기를 기다리는 것을 끌어서 찾으면 안 된다.</summary>
        [UnityTest]
        public IEnumerator Recorded_PickGone_WritesNoScroll()
        {
            Build("vertical", 60);
            Find("List").GetComponent<ScrollRect>().inertia = false;
            StartRecording();
            yield return Flick(Vector2.up * 0.8f);
            yield return Settle(ListOf());
            Transform content = Find("List/Viewport/Content");
            yield return Click(content.GetChild(6).Find("Claim"));
            m_Recorder.BeginPick(FlowCommand.Gone);
            yield return null;
            yield return Click(content.GetChild(8).Find("Claim"));
            CollectionAssert.AreEqual(new[] { "scroll \"Cell{칸 7}/Claim\"", "tap \"Cell{칸 7}/Claim\"", "gone \"Cell{칸 9}/Claim\"" }, m_Lines);
        }

        [UnityTest]
        public IEnumerator Recorded_ClickCellByOrder_ScrollsToThatCell()
        {
            void SameNames()
            {
                Build("vertical", 60);
                Find("List").GetComponent<ScrollRect>().inertia = false;
                foreach (Transform cell in Find("List/Viewport/Content"))
                    LabelOf(cell).text = "같은 글자";
            }

            SameNames();
            StartRecording();
            yield return Flick(Vector2.up * 0.8f);
            yield return Settle(ListOf());
            // 끝에 걸친 칸
            yield return Click(Find("List/Viewport/Content").GetChild(9).Find("Claim"));
            CollectionAssert.AreEqual(new[] { "scroll Cell[9]/Claim", "tap Cell[9]/Claim" }, m_Lines);
            StringAssert.Contains("순번", m_Notices.Last());
            StopRecording();

            Object.DestroyImmediate(Find("List").gameObject);
            SameNames();
            yield return RunToEnd(string.Join("\n", m_Lines));
            AssertPassed();
            Assert.AreEqual(2, m_Clicks.Count);
        }

        [UnityTest]
        public IEnumerator Recorded_ListClosedBeforeWritten_SaysSo()
        {
            Build("vertical", 60);
            StartRecording();
            yield return Flick(Vector2.up * 0.7f);
            Find("List").gameObject.SetActive(false);
            yield return new WaitForSecondsRealtime(0.5f);
            CollectionAssert.IsEmpty(m_Lines);
            StringAssert.Contains("닫혔다", m_Notices.Single());
        }

        /// <summary>목록 안에 늘 움직이는 것(화살표 · 반짝임)이 있어도 목록이 멎은 것을 안다.</summary>
        [UnityTest]
        public IEnumerator Recorded_SomethingInListNeverStops_IsStillWritten()
        {
            Build("vertical", 60);
            RectTransform arrow = Rect("Arrow", Find("List/Viewport"), new Vector2(0.9f, 0.1f), new Vector2(1f, 0.2f), typeof(Image));
            arrow.GetComponent<Image>().raycastTarget = false;
            IEnumerator Bob()
            {
                while (true)
                {
                    arrow.anchoredPosition = new Vector2(0f, Time.frameCount % 2 * 20f);
                    yield return null;
                }
            }
            m_EventSystem.GetComponent<EventSystem>().StartCoroutine(Bob());
            StartRecording();
            yield return Flick(Vector2.up * 0.7f);
            // ScrollRect는 3초쯤 구른다.
            for (float start = Time.realtimeSinceStartup; m_Lines.Count == 0 && Time.realtimeSinceStartup - start < 8f;)
                yield return null;
            Assert.AreEqual(1, m_Lines.Count);
            CollectionAssert.IsEmpty(m_Notices);
        }
    }
}
