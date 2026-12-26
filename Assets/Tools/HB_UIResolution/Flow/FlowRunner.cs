using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace HB.UIResolution.Flow
{
    [Serializable]
    internal sealed class FlowStepResult
    {
        internal const string Passed = "passed";
        internal const string Failed = "failed";
        internal const string NotRun = "not_run";

        public int line;
        public string source;
        public string status = NotRun;
        public float seconds;
        /// <summary>실패한 이유, 오래 기다리는 중이면(도중에 멈췄으면) 기다린 이유. 통과했어도 알릴 것이 있으면 적는다 (가운데가 아닌 데를 눌렀다).</summary>
        public string message;
    }

    [Serializable]
    internal sealed class FlowLogEntry
    {
        /// <summary>이 로그가 났을 때 하던 줄 번호.</summary>
        public int line;
        public string type;
        public string message;
        public string stack;
    }

    /// <summary>
    /// 플로우 한 장을 위에서 아래로 돌린다. 줄 하나가 실패하면 그 화면을 찍고 멈춘다.
    /// 찍기는 밖에서 받은 함수로 한다 — 에디터와 기기에서 저장하는 방법이 다르다.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class FlowRunner : MonoBehaviour
    {
        /// <summary>찍기 요청. 다 찍으면 <paramref name="done"/>을 부른다 (실패면 이유, 아니면 null).</summary>
        internal delegate void CaptureRequest(FlowStep step, bool isFailure, Action<string> done);

        private const float k_PollSeconds = 0.1f;
        private const float k_StillLimitSeconds = 2f;
        /// <summary>이만큼 기다려도 안 되면 까닭을 보이고, 가려진 가운데 대신 보이는 데를 찾는다.</summary>
        private const float k_PatienceSeconds = 1f;
        private const float k_CaptureLimitSeconds = 15f;
        private const float k_TouchLimitSeconds = 0.5f;
        private const string k_NotCaptured = "찍히지 않았다 (도는 동안 Game 탭이 가려졌거나 Device Simulator 창이 열렸는지 본다)";
        private const int k_MaxLogs = 50;

        private readonly FlowTargetFinder m_Finder = new FlowTargetFinder();
        private readonly Dictionary<GameObject, float> m_FirstWays = new Dictionary<GameObject, float>();
        private FlowScript m_Script;
        private CaptureRequest m_Capture;
        private FlowInput m_Input;
        private int m_Index;
        private float m_StepStart;
        private float m_TappableSince;
        private Vector2? m_LastTapPosition;
        /// <summary>누를 것의 가운데가 막혀 기다리기 시작한 때 (보이는 데를 찾다 못 찾았으면 그때). 막히지 않았으면 null.</summary>
        private float? m_BlockedSince;
        private bool m_HasNoSpot;
        private int? m_LastLayoutHash;
        private Vector2 m_TapPosition;
        private GameObject m_TapHandler;
        /// <summary>통과해도 결과에 적을 것 (가운데가 아닌 데를 누르게 된 이유). 없으면 null.</summary>
        private string m_Note;

        internal FlowStepResult[] Results { get; private set; }
        internal List<FlowLogEntry> Logs { get; } = new List<FlowLogEntry>();
        internal int LogCount { get; private set; }
        internal bool IsDone { get; private set; }
        internal bool HasFailed { get; private set; }
        internal Vector2Int ScreenSize { get; private set; }
        /// <summary>지금 하는 줄. 다 끝났으면 null.</summary>
        internal FlowStepResult CurrentStep => m_Index < Results.Length ? Results[m_Index] : null;

        /// <summary>Play 모드에서만. 입력을 바로 넘겨받는다.</summary>
        internal static FlowRunner Run(FlowScript script, CaptureRequest capture)
        {
            var go = new GameObject("HB_UIResolution_FlowRunner") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            FlowPath.PersistentScene = go.scene;
            var runner = go.AddComponent<FlowRunner>();
            runner.Begin(script, capture);
            return runner;
        }

        private void Begin(FlowScript script, CaptureRequest capture)
        {
            m_Script = script;
            m_Capture = capture;
            Results = new FlowStepResult[script.Steps.Count];
            for (int i = 0; i < Results.Length; i++)
                Results[i] = new FlowStepResult { line = script.Steps[i].Line, source = script.Steps[i].Source };
            m_Input = new FlowInput();
            Application.logMessageReceivedThreaded += OnLog;
            StartCoroutine(RunSteps());
        }

        // Play 종료 · 스크립트 다시 로드 · 도중 취소 모두 여기로 온다.
        private void OnDisable()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            m_Input?.Dispose();
            m_Input = null;
        }

        private IEnumerator RunSteps()
        {
            // 에디터 업데이트에서 읽은 Screen은 가끔 다른 에디터 창의 크기다 (6.3 실측). 게임 루프로 넘어간 뒤에 시작한다.
            yield return null;
            ScreenSize = new Vector2Int(Screen.width, Screen.height);
            for (m_Index = 0; m_Index < m_Script.Steps.Count; m_Index++)
            {
                FlowStep step = m_Script.Steps[m_Index];
                FlowStepResult result = Results[m_Index];
                m_StepStart = Time.realtimeSinceStartup;
                m_LastTapPosition = null;
                m_BlockedSince = null;
                m_LastLayoutHash = null;
                m_Note = null;

                string reason;
                while (!Check(step, out reason) && Elapsed < m_Script.TimeoutSeconds)
                {
                    if (Elapsed >= k_PatienceSeconds)
                        result.message = reason;
                    float next = Time.realtimeSinceStartup + k_PollSeconds;
                    while (Time.realtimeSinceStartup < next)
                        yield return null;
                }
                result.message = null;

                if (reason == null && step.Command == FlowCommand.Tap)
                {
                    int touchId = m_Input.Press(m_TapPosition);
                    float sent = Time.realtimeSinceStartup;
                    bool received = false;
                    // 보통 한 프레임이면 닿는다. 입력을 FixedUpdate에서 읽는 프로젝트는 몇 프레임 더 걸린다.
                    // 누르는 순간 스스로 창을 여는 버튼은 다음 프레임에 가려지므로 매 프레임 본다.
                    for (int frame = 0; frame < 2 || (!received && Time.realtimeSinceStartup - sent < k_TouchLimitSeconds); frame++)
                    {
                        yield return null;
                        received |= ReceivedTouch(touchId);
                    }
                    if (!received)
                        reason = "터치를 보냈지만 이 버튼에 닿지 않았다 (누르는 순간 다른 것이 덮었거나 게임이 입력을 막고 있다)";

                    m_Input.Release();
                    sent = Time.realtimeSinceStartup;
                    // 뗀 것까지 닿아야 클릭이 된다. 여기서 안 기다리면 마지막 줄의 클릭이 사라지거나 다음 터치와 섞인다.
                    do
                        yield return null;
                    while (m_Input.IsPressed && Time.realtimeSinceStartup - sent < k_TouchLimitSeconds);
                    if (m_Input.IsPressed)
                        reason ??= "손을 뗀 것이 게임에 닿지 않아 클릭이 끝나지 않았다";
                    if (reason != null && m_Note != null)
                        reason += $" — {m_Note}";
                    yield return null;
                }
                else if (reason == null && step.Command == FlowCommand.Scroll)
                {
                    var scroller = new FlowScroller(m_Finder, m_Input, step.Path, m_Script.TimeoutSeconds, m_FirstWays, progress => result.message = progress);
                    yield return Guard(scroller.Run(), error => reason = error);
                    // 끌다가 예외가 났다. 눌린 채로 두면 실패 화면을 찍는 동안 목록이 손가락에 붙어 있다.
                    if (m_Input.IsPressed)
                    {
                        m_Input.Release();
                        yield return null;
                    }
                    reason ??= scroller.Reason;
                    m_Note = scroller.Note;
                }
                else if (reason == null && step.Command == FlowCommand.Shot)
                {
                    yield return Capture(step, false, error => reason = error);
                }

                result.seconds = Elapsed;
                result.status = reason == null ? FlowStepResult.Passed : FlowStepResult.Failed;
                result.message = reason ?? m_Note;
                if (reason != null)
                {
                    HasFailed = true;
                    if (step.Command != FlowCommand.Shot)
                        yield return Capture(step, true, error => result.message += error == null ? string.Empty : $" (실패 화면을 찍지 못했다: {error})");
                    break;
                }
            }
            IsDone = true;
        }

        private float Elapsed => Time.realtimeSinceStartup - m_StepStart;

        /// <summary>안에서 예외가 나면 코루틴이 조용히 죽지 않게 이유로 바꾼다. 안에서 또 돌리는 것(IEnumerator)도 여기서 돌린다.</summary>
        private static IEnumerator Guard(IEnumerator routine, Action<string> onError)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            while (stack.Count > 0)
            {
                object current;
                try
                {
                    if (!stack.Peek().MoveNext())
                    {
                        stack.Pop();
                        continue;
                    }
                    current = stack.Peek().Current;
                }
                catch (Exception e)
                {
                    onError(Describe(e));
                    yield break;
                }
                if (current is IEnumerator inner)
                    stack.Push(inner);
                else
                    yield return current;
            }
        }

        private static string Describe(Exception e) => $"확인하다 예외가 났다 — {e.GetType().Name}: {e.Message}";

        private IEnumerator Capture(FlowStep step, bool isFailure, Action<string> done)
        {
            bool finished = false;
            string error = null;
            float start = Time.realtimeSinceStartup;
            m_Capture(step, isFailure, e =>
            {
                finished = true;
                error = e;
            });
            while (!finished && Time.realtimeSinceStartup - start < k_CaptureLimitSeconds)
            {
                if (!isFailure && Time.realtimeSinceStartup - start >= k_PatienceSeconds)
                    Results[m_Index].message = "아직 " + k_NotCaptured;
                yield return null;
            }
            done(finished ? error : $"{k_CaptureLimitSeconds:0}초 안에 {k_NotCaptured}");
        }

        /// <summary>
        /// 이 줄을 지금 해도 되는가(기다리기 · 확인은 끝났는가). 아니면 이유 — 제한 시간이 지나면 그대로 실패 이유가 된다.
        /// 게임이 만든 UI 컴포넌트가 예외를 던져도 코루틴이 조용히 죽지 않게 이유로 바꾼다.
        /// 스크롤은 기다리는 것도 끌면서 하므로 여기서 보지 않는다.
        /// </summary>
        private bool Check(FlowStep step, out string reason)
        {
            try
            {
                reason = step.Command == FlowCommand.Scroll ? null : step.Command == FlowCommand.Shot ? CheckStill() : CheckElement(step);
            }
            catch (Exception e)
            {
                reason = Describe(e);
            }
            return reason == null;
        }

        private string CheckElement(FlowStep step)
        {
            if (step.Command == FlowCommand.Gone)
            {
                IReadOnlyList<RectTransform> left = m_Finder.FindShown(step.Path);
                return left.Count == 0 ? null : $"아직 화면에 있다 — {FlowPath.Describe(left[0])}";
            }

            RectTransform rt = m_Finder.FindOne(step.Path, out string reason);
            if (rt == null)
            {
                m_LastTapPosition = null;
                m_BlockedSince = null;
                bool lastChance = Elapsed + k_PollSeconds >= m_Script.TimeoutSeconds;
                return lastChance && m_Finder.FindShown(step.Path).Count == 0 ? m_Finder.ExplainMissing(step.Path) : reason;
            }

            switch (step.Command)
            {
                case FlowCommand.Text:
                    if (!FlowTargetFinder.TryReadText(rt, out string raw, out string plain))
                        return "글자 요소가 아니다 (TMP_Text · Text가 이 오브젝트에 없다)";
                    raw = OneLine(raw);
                    return raw == step.Value || OneLine(plain) == step.Value ? null : $"글자가 다르다 — 지금 \"{raw}\"";
                case FlowCommand.Tap:
                    return CheckTap(rt);
                default:
                    return null;
            }
        }

        /// <summary>줄바꿈을 플로우 파일에 적는 꼴(<c>\n</c> 두 글자)로 바꾼다. 실패 이유에 나온 글자를 그대로 옮겨 쓸 수 있다.</summary>
        internal static string OneLine(string text) => text.Replace("\r", string.Empty).Replace("\n", "\\n");

        private string CheckTap(RectTransform rt)
        {
            Vector2? last = m_LastTapPosition;
            m_LastTapPosition = null;
            m_Note = null;
            if (!FlowTargetFinder.CanReceiveTap(rt, out m_TapHandler, out string reason))
            {
                m_BlockedSince = null;
                return reason;
            }
            reason = m_Finder.WhyCenterBlocked(rt, m_TapHandler, out m_TapPosition);
            if (reason == null)
            {
                m_BlockedSince = null;
            }
            else
            {
                // 창이 열리고 닫히는 동안에는 잠깐 가려지는 것이 많다. 기다려도 가운데가 막혀 있으면 사람처럼 보이는 데를 누르고 알린다.
                if (!m_BlockedSince.HasValue)
                {
                    m_BlockedSince = Time.realtimeSinceStartup;
                    m_HasNoSpot = false;
                }
                if (Time.realtimeSinceStartup - m_BlockedSince >= Mathf.Min(k_PatienceSeconds, m_Script.TimeoutSeconds * 0.5f))
                {
                    m_HasNoSpot = !m_Finder.TryFindSpot(rt, m_TapHandler, out m_TapPosition);
                    // 한 번 찾는 데 레이캐스트가 100번 든다 (대상 1,000개면 25ms). 못 찾았으면 다시 이만큼 기다린 뒤에 찾는다.
                    if (m_HasNoSpot)
                        m_BlockedSince = Time.realtimeSinceStartup;
                    else
                        m_Note = $"가운데 대신 보이는 데를 눌렀다 — {reason}";
                }
                if (m_Note == null)
                    return m_HasNoSpot ? $"{reason} — 보이는 데도 누를 자리가 없다" : reason;
            }
            // 열리는 연출 중에 누르면 손을 떼기 전에 버튼이 비켜난다. 두 번 재서 같은 자리일 때 누른다.
            // 늘 흔들리는 버튼도 있으므로, 누를 수 있게 되고 잠시 뒤에는 움직여도 지금 자리를 누른다.
            m_LastTapPosition = m_TapPosition;
            if (!last.HasValue)
            {
                m_TappableSince = Time.realtimeSinceStartup;
                return "방금 누를 수 있게 돼서 멎었는지 보는 중이다 (이대로 실패했으면 timeout을 늘린다)";
            }
            bool still = (last.Value - m_TapPosition).sqrMagnitude < 1f;
            return still || Time.realtimeSinceStartup - m_TappableSince >= k_StillLimitSeconds ? null : "버튼이 계속 움직인다";
        }

        /// <summary>찍기 전에 화면이 멎기를 기다린다. 계속 움직이는 화면도 있으므로 잠시 뒤에는 그냥 찍는다.</summary>
        private string CheckStill()
        {
            int hash = m_Finder.LayoutHash();
            bool still = m_LastLayoutHash == hash;
            m_LastLayoutHash = hash;
            return still || Elapsed >= Mathf.Min(k_StillLimitSeconds, m_Script.TimeoutSeconds - k_PollSeconds) ? null : "화면이 계속 움직인다";
        }

        private bool ReceivedTouch(int touchId)
        {
            // 누르자마자 사라지는 버튼은 확인할 것이 남지 않는다.
            if (m_TapHandler == null || !m_TapHandler.activeInHierarchy)
                return true;
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null || !(eventSystem.currentInputModule is InputSystemUIInputModule module))
                return false;
            GameObject hit = module.GetLastRaycastResult(touchId).gameObject;
            return hit != null && FlowTargetFinder.HandlerOf(hit) == m_TapHandler;
        }

        // 다른 스레드에서 난 로그도 온다.
        private void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Log || type == LogType.Warning)
                return;
            lock (Logs)
            {
                LogCount++;
                if (Logs.Count >= k_MaxLogs)
                    return;
                Logs.Add(new FlowLogEntry
                {
                    line = CurrentStep?.line ?? 0,
                    type = type.ToString(),
                    message = message,
                    stack = stackTrace,
                });
            }
        }
    }
}
