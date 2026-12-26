using System;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// Play 중에 사람이 누른 버튼과 끌어 움직인 목록을 경로로 알려 주고(<see cref="IsRecording"/>), 글자 · 요소를 하나 고르게 한다(<see cref="BeginPick"/>).
    /// 입력이 갱신된 직후, 게임 UI가 그 입력을 처리하기 전에 읽는다 — 누르는 순간 사라지는 버튼은 나중에 읽으면 이미 없다 (6000.3 · 7000.0 실측).
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class FlowRecorder : MonoBehaviour
    {
        internal const string ByOrderNotice = "적었지만 칸을 순번으로 골랐다 (하나로 고를 글자가 없다). 목록이 칸을 돌려쓰면 재생할 때 다른 칸을 고를 수 있다";

        private readonly FlowTargetFinder m_Finder = new FlowTargetFinder();
        private FlowScrollWatcher m_Scrolls;
        /// <summary>게임 루프에서 읽어 둔 화면 크기. 에디터 창의 단추에서 읽으면 그 창의 크기가 나온다 (6000.3 · 7000.0 실측).</summary>
        private Vector2 m_ScreenSize;
        private bool m_IsRecording;

        // 누르고 있는 동안
        private bool m_IsDown;
        private Vector2 m_DownPosition;
        private GameObject m_Top;
        private GameObject m_Pressed;
        private string m_PressedPath;
        private bool m_IsPressedByOrder;
        private string m_PressedWarning;
        private FlowList m_PressedList;
        private bool m_ReactsOnDown;
        private GameObject m_DragHandler;

        // 바로 앞에 적은 누름. 그 뒤에 다른 것을 골라 넣었으면 null.
        private GameObject m_LastTapped;
        private string m_LastPath;

        // 고르는 동안 게임 UI를 막는다. 고른 손을 뗀 뒤 게임 UI가 그 입력까지 처리하면 치운다.
        private FlowBlocker m_Blocker;
        private FlowCommand m_PickCommand;

        internal static FlowRecorder Current { get; private set; }

        /// <summary>누른 요소의 경로.</summary>
        internal event Action<string> Tapped;
        /// <summary>목록을 움직여 보이게 한 칸의 경로와, 앞에 알린 스크롤과의 사이.</summary>
        internal event Action<string, FlowScrollLine> Scrolled;
        /// <summary>고른 요소의 경로와 글자 (글자를 고르는 것이 아니면 null).</summary>
        internal event Action<string, string> Picked;
        /// <summary>적지 못한 까닭 · 조심할 점. 고르지 않고 끝나면 null (띄운 안내를 지운다).</summary>
        internal event Action<string> Noticed;

        internal bool IsRecording
        {
            get => m_IsRecording;
            set
            {
                string notice = value ? null : FinishScroll();
                m_IsRecording = value;
                Notice(notice);
            }
        }

        internal bool IsPicking { get; private set; }

        /// <summary>Play 모드에서만. 이미 있으면 그것을 준다.</summary>
        internal static FlowRecorder GetOrCreate()
        {
            if (Current != null)
                return Current;
            var go = new GameObject("HB_UIResolution_FlowRecorder") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            FlowPath.PersistentScene = go.scene;
            return Current = go.AddComponent<FlowRecorder>();
        }

        /// <summary>기록과 고르기를 끝내고 막은 것을 푼다. 없으면 아무것도 하지 않는다.</summary>
        internal static void Close()
        {
            if (Current != null)
                DestroyImmediate(Current.gameObject);
        }

        private void Awake() => m_Scrolls = new FlowScrollWatcher(m_Finder, OnScrolled);

        private void OnEnable() => InputSystem.onAfterUpdate += OnInput;

        private void OnDisable()
        {
            InputSystem.onAfterUpdate -= OnInput;
            if (IsPicking)
                CancelPick();
            RemoveBlocker();
        }

        // 여기서는 EventSystem(Update)이 이번 입력을 이미 처리했다. 먼저 치우면 고른 누름이나 Esc가 게임에 간다.
        private void LateUpdate()
        {
            if (!IsPicking && !m_IsDown)
                RemoveBlocker();
            m_ScreenSize = new Vector2(Screen.width, Screen.height);
            if (IsRecording)
                Notice(m_Scrolls.Tick(m_IsDown));
        }

        /// <summary>
        /// 아직 구르는 목록이 있으면 지금 자리로 적는다. 에디터 창이 사이에 다른 줄을 넣기 전에 부른다.
        /// 조심할 점이 있으면 돌려준다 — 넣을 줄을 다 넣은 뒤에 보인다.
        /// </summary>
        internal string FinishScroll() => FlowTargetFinder.WithScreenSize(m_ScreenSize, m_Scrolls.Finish);

        private void OnScrolled(string path, FlowScrollLine kind)
        {
            if (kind != FlowScrollLine.Repeated)
            {
                m_LastTapped = null;
                m_LastPath = null;
            }
            Scrolled?.Invoke(path, kind);
        }

        private void Notice(params string[] messages)
        {
            string message = string.Join("\n", messages.Where(each => each != null).Distinct());
            if (message.Length > 0)
                Noticed?.Invoke(message);
        }

        /// <summary>다음에 누르는 것 하나를 <paramref name="command"/> 줄에 쓸 것으로 고른다. 그동안 게임 UI는 눌리지 않는다.</summary>
        internal void BeginPick(FlowCommand command)
        {
            m_PickCommand = command;
            IsPicking = true;
            if (m_Blocker == null)
                m_Blocker = gameObject.AddComponent<FlowBlocker>();
        }

        internal void CancelPick()
        {
            IsPicking = false;
            Noticed?.Invoke(null);
        }

        private void RemoveBlocker()
        {
            if (m_Blocker != null)
                Destroy(m_Blocker);
            m_Blocker = null;
        }

        private void OnInput()
        {
            // 에디터 창의 입력(Editor)과 그리기 직전의 갱신(BeforeRender)은 게임이 받는 누름이 아니다.
            const InputUpdateType game = InputUpdateType.Dynamic | InputUpdateType.Fixed | InputUpdateType.Manual;
            if ((InputState.currentUpdateType & game) == 0)
                return;
            if (IsPicking && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                CancelPick();
            if (Mouse.current != null && Mouse.current.scroll.ReadValue() != Vector2.zero)
                Wheel(Mouse.current.position.ReadValue());
            Pointer pointer = Pointer.current;
            if (pointer == null)
                return;

            Vector2 position = pointer.position.ReadValue();
            bool pressed = pointer.press.wasPressedThisFrame;
            bool released = pointer.press.wasReleasedThisFrame;
            // 뗀 순간의 움직임은 끌기가 아니다 — uGUI도 클릭을 먼저 처리한다 (빠르게 스치며 누른 것).
            if (m_IsDown && released)
                Release(position);
            else if (m_IsDown)
                CheckDrag(position);
            if (pressed)
            {
                Press(position);
                if (!pointer.press.isPressed)
                    Release(position); // 한 번의 갱신 안에서 누르고 뗌
            }
        }

        private void Wheel(Vector2 position)
        {
            if (!IsRecording || m_Blocker != null)
                return;
            GameObject top = m_Finder.TopHit(position);
            GameObject handler = top == null ? null : ExecuteEvents.GetEventHandler<IScrollHandler>(top);
            if (handler != null)
                m_Scrolls.Begin(top, handler, false);
        }

        private void Press(Vector2 position)
        {
            m_IsDown = true;
            m_DownPosition = position;
            m_Pressed = null;
            m_DragHandler = null;
            GameObject top = m_Finder.TopHit(position, gameObject);
            if (IsPicking)
            {
                Pick(position, top);
                return;
            }
            if (!IsRecording || m_Blocker != null || top == null)
                return;

            m_Top = top;
            m_DragHandler = ExecuteEvents.GetEventHandler<IDragHandler>(top);
            GameObject handler = FlowTargetFinder.HandlerOf(top);
            if (handler == null || !(handler.transform is RectTransform rt))
                return;
            if (handler.TryGetComponent(out Selectable selectable) && !selectable.IsInteractable())
                return;
            bool clicks = ExecuteEvents.GetEventHandler<IPointerClickHandler>(top) != null;
            if (!clicks && handler == m_DragHandler)
            {
                m_DragHandler = null;
                Notice(m_Scrolls.Finish(), $"적지 못했다 — 누른 자리에 따라 값이 달라지는 것(Slider · Scrollbar · 조이스틱)은 아직 적지 못한다: {FlowPath.Describe(rt)}");
                return;
            }
            m_Pressed = handler;
            m_PressedPath = m_Finder.ShortestPath(rt, out m_IsPressedByOrder);
            m_PressedList = FlowList.Of(rt);
            m_PressedWarning = PressWarning(rt);
            m_ReactsOnDown = HasOwnDownHandler(top);
            if (!clicks)
                Report();
        }

        /// <summary>적지 못하거나 재생이 다르게 될 수 있는 까닭. 없으면 null.</summary>
        private string PressWarning(RectTransform rt)
        {
            if (m_PressedPath == null)
                return $"적지 못했다 — 이 요소 하나만 고를 경로가 없다: {FlowPath.Describe(rt)}";
            if (m_Scrolls.IsRolling(m_PressedList))
                return "적었지만 목록이 구르는 중에 눌렀다. 게임이 누르기를 무시하고 목록만 멈췄을 수 있다 — 화면이 그대로면 이 줄을 지우고 멎은 뒤에 다시 누른다";
            if (m_IsPressedByOrder)
                return ByOrderNotice;
            if (!FlowTargetFinder.CanReceiveTap(rt, out GameObject handler, out string reason))
                return $"적었지만 재생할 때 실패할 수 있다 — {reason}";
            reason = m_Finder.WhyCenterBlocked(rt, handler, out _);
            if (reason != null && !m_Finder.TryFindSpot(rt, handler, out _))
                return $"적었지만 재생할 때는 누를 자리를 못 찾아 실패할 수 있다 — {reason}";
            if (m_PressedPath == m_LastPath && m_Pressed != m_LastTapped)
                return "적었지만 앞 줄과 경로가 같은 다른 요소다. 재생할 때 앞 것이 아직 남아 있으면 앞 것을 또 누른다 — 두 줄 사이에 새로 뜬 것을 기다리는 줄([+기다리기])을 넣는다";
            if (reason != null)
                return $"적었다. 재생할 때도 가운데가 비지 않으면 보이는 데를 누른다 — {reason}";
            return null;
        }

        /// <summary>버튼이 원래 하는 색 바꾸기 말고 누르는 순간 하는 일이 있는가.</summary>
        private static bool HasOwnDownHandler(GameObject top)
        {
            GameObject receiver = ExecuteEvents.GetEventHandler<IPointerDownHandler>(top);
            if (receiver == null)
                return false;
            foreach (IPointerDownHandler handler in receiver.GetComponents<IPointerDownHandler>())
            {
                if (!(handler is Selectable))
                    return true;
            }
            return false;
        }

        private void CheckDrag(Vector2 position)
        {
            if (m_DragHandler == null || !HasMoved(position))
                return;
            // uGUI는 끌기를 받는 것이 누른 것과 다르면 클릭을 취소한다 (목록 안의 버튼).
            if (m_DragHandler != m_Pressed)
                m_Pressed = null;
            if (m_Top == null || !m_Scrolls.Begin(m_Top, m_DragHandler, true))
                Notice(m_Scrolls.Finish(), $"적지 못했다 — 끌기는 목록을 움직인 것만 적는다: {FlowPath.Describe(m_DragHandler.transform)}");
            m_DragHandler = null;
        }

        private bool HasMoved(Vector2 position)
        {
            float threshold = EventSystem.current == null ? 0f : EventSystem.current.pixelDragThreshold;
            return (position - m_DownPosition).sqrMagnitude >= threshold * threshold;
        }

        private void Release(Vector2 position)
        {
            m_IsDown = false;
            // 누르는 순간 지워진 것도 누른 것이므로 Unity의 null 비교를 쓰지 않는다.
            if (ReferenceEquals(m_Pressed, null))
                return;
            GameObject top = m_Finder.TopHit(position);
            GameObject handler = top == null ? null : FlowTargetFinder.HandlerOf(top);
            bool clicks = handler != null && handler == m_Pressed;
            // 누르는 순간 스스로 창을 열어 가려진 버튼은 클릭이 되지 않지만 게임은 이미 반응했다.
            if (clicks || (m_ReactsOnDown && !HasMoved(position)))
                Report();
            m_Pressed = null;
        }

        private void Report()
        {
            string notice = m_Scrolls.FinishBefore(m_PressedPath, m_PressedList, m_IsPressedByOrder);
            m_LastTapped = m_Pressed;
            m_LastPath = m_PressedPath;
            m_Pressed = null;
            if (m_PressedPath != null)
                Tapped?.Invoke(m_PressedPath);
            Notice(notice, m_PressedWarning);
        }

        private void Pick(Vector2 position, GameObject top)
        {
            RectTransform rt;
            bool isText = m_PickCommand == FlowCommand.Text;
            if (isText)
            {
                rt = m_Finder.TopDrawn(position, true);
            }
            else
            {
                // 버튼의 글자 · 아이콘을 누르면 버튼을 고른다.
                GameObject handler = top == null ? null : FlowTargetFinder.HandlerOf(top);
                if (handler == null)
                    handler = top;
                rt = handler == null ? null : handler.transform as RectTransform;
                if (rt == null)
                    rt = m_Finder.TopDrawn(position, false);
            }
            if (rt == null)
            {
                Noticed?.Invoke(isText ? "그 자리에 글자(TMP · Text)가 없다. 다시 누른다" : "그 자리에 UI가 없다. 다시 누른다");
                return;
            }
            string path = m_Finder.ShortestPath(rt, out bool isByOrder);
            if (path == null)
            {
                Noticed?.Invoke($"이 요소 하나만 고를 경로가 없다: {FlowPath.Describe(rt)}");
                return;
            }
            string text = null;
            if (isText)
            {
                FlowTargetFinder.TryReadText(rt, out _, out string plain);
                text = FlowRunner.OneLine(plain);
            }
            IsPicking = false;
            // 사라지기를 기다리는 것 앞에서 그것이 보일 때까지 끌면, 이미 사라졌을 때 실패한다.
            string notice = m_PickCommand == FlowCommand.Gone ? m_Scrolls.Finish() : m_Scrolls.FinishBefore(path, FlowList.Of(rt), isByOrder);
            m_LastTapped = null;
            m_LastPath = null;
            Picked?.Invoke(path, text);
            string warning = null;
            if (isByOrder)
                warning = ByOrderNotice;
            else if (isText && FlowTargetFinder.IsCovered(rt, top))
                warning = $"고른 글자 위에 다른 것이 그려져 있다 — 맨 위: {FlowPath.Describe(top.transform)}. 가려져 안 보이는 글자면 지우고 다시 고른다";
            Notice(notice, warning);
        }
    }
}
