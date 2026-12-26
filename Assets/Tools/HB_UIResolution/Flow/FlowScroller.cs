using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// <c>scroll</c> 줄 하나. 가상 손가락으로 목록을 끌어 경로에 맞는 것이 다 보이게 한다.
    /// 찾는 것이 아직 없으면 한쪽 끝까지, 그다음 반대쪽 끝까지 끌며 찾는다.
    /// </summary>
    internal sealed class FlowScroller
    {
        private const float k_PollSeconds = 0.1f;
        /// <summary>제한 시간이 더 짧아도 이만큼은 끈다. 목록이 움직이는 동안은 기다리는 것이 아니다.</summary>
        private const float k_LimitSeconds = 60f;
        private const float k_StillSeconds = 0.1f;
        private const float k_StillLimitSeconds = 2f;
        /// <summary>끝에 닿은 것 같을 때 더 불러오는지, 가려진 것이 비켜나는지 이만큼 더 본다.</summary>
        private const float k_PatienceSeconds = 1f;
        private const float k_TouchLimitSeconds = 0.5f;
        /// <summary>한 번에 끄는 길이 (목록이 보이는 길이의 몇 배).</summary>
        private const float k_SwipeLength = 0.8f;
        private const float k_SwipeSeconds = 0.1f;
        /// <summary>떼기 전에 멈추는 시간. 바로 떼면 목록이 화면의 두 배까지 더 굴러가고, 0.5초 멈추면 그 자리에 선다 (6000.3 · 7000.0 실측).</summary>
        private const float k_HoldSeconds = 0.5f;
        private const float k_ShortHoldSeconds = 0.1f;
        private const int k_MaxCorrections = 3;
        /// <summary>끝인지 볼 때 글자가 멎기를 기다리는 횟수 (한 번에 <see cref="k_PatienceSeconds"/>).</summary>
        private const int k_MaxEndRounds = 5;

        private readonly FlowTargetFinder m_Finder;
        private readonly FlowInput m_Input;
        private readonly FlowPath m_Path;
        private readonly float m_TimeoutSeconds;
        /// <summary>목록마다 처음 움직인 쪽. 앞 줄이 알아낸 것을 다음 줄이 이어 쓴다.</summary>
        private readonly Dictionary<GameObject, float> m_FirstWays;
        private readonly Action<string> m_Progress;
        /// <summary>남은 시간처럼 저절로 바뀌는 글자. 끌어서 바뀐 것이 아니다.</summary>
        private readonly HashSet<Transform> m_Ticking = new HashSet<Transform>();

        private FlowList m_List;
        private bool m_IsVertical;
        private int m_SwipeCount;
        /// <summary>이때까지만 끈다.</summary>
        private float m_Deadline;
        /// <summary>마지막으로 끄는 동안 찾는 것이 보였는가.</summary>
        private bool m_HasSeen;
        /// <summary>마지막으로 떼기 직전의 자리.</summary>
        private Dictionary<Transform, Vector2> m_Released;
        /// <summary>멎기를 기다리는 동안 움직인 거리.</summary>
        private float m_Rolled;

        /// <summary>실패한 이유. 됐으면 null.</summary>
        internal string Reason { get; private set; }
        /// <summary>됐지만 알릴 것. 없으면 null.</summary>
        internal string Note { get; private set; }

        internal FlowScroller(FlowTargetFinder finder, FlowInput input, FlowPath path, float timeoutSeconds, Dictionary<GameObject, float> firstWays, Action<string> progress)
        {
            m_Finder = finder;
            m_Input = input;
            m_Path = path;
            m_TimeoutSeconds = timeoutSeconds;
            m_FirstWays = firstWays;
            m_Progress = progress;
        }

        private static float Now => Time.realtimeSinceStartup;

        internal IEnumerator Run()
        {
            float start = Now;
            float limit = Mathf.Max(k_LimitSeconds, m_TimeoutSeconds);
            m_Deadline = start + limit;
            float waitingSince = start;
            float sign = 0f;
            int ends = 0;
            bool seemsEnd = false;
            bool hasMoved = false;
            bool isRolling = false;
            // 자리를 아는데도 다가가지 못한 횟수
            int stuck = 0;
            float nearest = float.MaxValue;
            bool isLong = false;
            bool isCaught = false;
            bool isUncovered = false;
            string noGrip = null;
            float gripAgainAt = 0f;

            while (true)
            {
                FlowList list = m_Finder.FindList(m_Path, out bool isShown, out string waiting);
                RectTransform target = null;
                float missing = 0f;
                Vector2 grip = default;
                bool isMissing = list == null && waiting == null;
                if (list == null)
                {
                    if (isShown)
                        yield break;
                    isRolling = false;
                    waiting ??= "화면에 없다";
                }
                else
                {
                    bool isVertical = list.IsVertical;
                    if (m_List == null || m_List.Handler != list.Handler || m_IsVertical != isVertical)
                    {
                        m_IsVertical = isVertical;
                        sign = m_FirstWays.TryGetValue(list.Handler, out float way) ? way : isVertical ? 1f : -1f;
                        ends = stuck = 0;
                        nearest = float.MaxValue;
                        seemsEnd = hasMoved = isRolling = isLong = isCaught = false;
                        noGrip = null;
                    }
                    m_List = list;
                    if (!isRolling)
                        yield return WaitStill();
                    if (!list.IsAlive)
                        continue;

                    target = list.Find(m_Path);
                    missing = target == null ? 0f : list.Missing(target, m_IsVertical);
                    // 구르다가 다 보였다. 두면 어디까지 갈지 모르므로 한 번 짚어서 세운다.
                    bool isCatching = target != null && missing == 0f && isRolling && !isCaught;
                    if (target != null && missing == 0f && !isCatching)
                    {
                        if (isRolling)
                        {
                            isRolling = false;
                            continue;
                        }
                        if (FlowTargetFinder.IsShown(target))
                        {
                            if (isUncovered)
                                yield break;
                            yield return Uncover(target);
                            if (Reason != null)
                                yield break;
                            // 그사이 창이 닫히거나 목록이 밀렸을 수 있다. 다시 본다.
                            isUncovered = true;
                            waitingSince = Now;
                            continue;
                        }
                        waiting = $"목록에서 찾았지만 보이지 않는다 (투명하거나 목록이 움직이지 않는 쪽으로 벗어났다) — {FlowPath.Describe(target)}";
                    }
                    else
                    {
                        isCaught = isCatching;
                        if (missing != 0f)
                            sign = Mathf.Sign(missing);
                        // 한 번 찾는 데 레이캐스트가 100번 든다. 못 찾았으면 잠시 뒤에, 그리고 포기하기 전에 다시 찾는다.
                        if (noGrip == null || Now >= gripAgainAt || IsLastWait(waitingSince))
                        {
                            list.TryFindGrip(m_Finder, m_IsVertical, sign, out grip, out noGrip);
                            gripAgainAt = Now + Mathf.Min(k_PatienceSeconds, m_TimeoutSeconds * 0.5f);
                        }
                        waiting = noGrip;
                        isRolling &= noGrip == null;
                    }
                }

                if (waiting != null)
                {
                    if (IsLastWait(waitingSince))
                    {
                        Reason = isMissing ? m_Finder.ExplainMissing(m_Path) : waiting;
                        yield break;
                    }
                    if (Now - waitingSince >= k_PatienceSeconds)
                        m_Progress(waiting);
                    yield return Wait(k_PollSeconds);
                    continue;
                }
                if (Now >= m_Deadline)
                {
                    Reason = $"{limit:0}초 동안 {m_SwipeCount}번 끌었지만 다 보이지 않는다";
                    yield break;
                }

                float need = Mathf.Abs(missing);
                if (need > 0f)
                {
                    stuck = need < nearest - 1f ? 0 : stuck + 1;
                    nearest = Mathf.Min(nearest, need);
                    if (stuck >= 3)
                    {
                        if (list.IsCenterInside(target, m_IsVertical))
                            Note = $"다 보이게 끌리지 않는다. 가운데는 보인다 — {FlowPath.Describe(target)}";
                        else
                            Reason = hasMoved ? $"다 보이게 끌리지 않는다 — {FlowPath.Describe(target)}" : NotMoving();
                        yield break;
                    }
                    isLong |= stuck == 2;
                }
                // 쪽 단위로 붙는 목록은 조금 끌면 되돌아간다. 그때는 한 번 길게 끌어 본다.
                if (isLong)
                    need = float.MaxValue;
                isLong = false;

                m_Progress($"목록을 끄는 중이다 ({m_SwipeCount + 1}번째)");
                Dictionary<Transform, Vector2> before = list.Places();
                Dictionary<Transform, string> textsBefore = list.Texts();
                yield return Swipe(grip, sign, need);
                waitingSince = Now;
                if (Reason != null)
                    yield break;
                isRolling = false;
                if (!list.IsAlive)
                    continue;

                bool hasSeen = target != null || m_HasSeen;
                Dictionary<Transform, Vector2> swiped = list.Places();
                yield return null;
                if (!list.IsAlive)
                    continue;
                float moving = list.Drift(swiped, list.Places(), m_IsVertical);
                float rolled = list.Drift(m_Released, swiped, m_IsVertical) + moving;
                // 구르는 동안은 멎기를 기다리지 않고 이어서 끈다. 되돌아오는 중이면 끝에 닿은 것이고, 봤던 것이 사라졌으면 지나친 것이다.
                isRolling = moving * sign > 1f && (!hasSeen || list.Find(m_Path) != null);
                if (!isRolling)
                {
                    yield return WaitStill();
                    if (!list.IsAlive)
                        continue;
                }
                bool isEnd = !isRolling && !list.HasMoved(before, list.Places(), m_IsVertical);
                if (isEnd && !hasSeen)
                    yield return CheckEnd(before, textsBefore, seemsEnd ? 0f : k_PatienceSeconds, result => isEnd = result);
                if (!isEnd)
                {
                    hasMoved = true;
                    seemsEnd = false;
                    m_FirstWays.TryAdd(list.Handler, sign);
                }
                if (hasSeen && !isRolling && list.Find(m_Path) == null)
                {
                    // 끄는 동안 보였는데 놓쳤다. 굴러서 지나쳤으면 되돌리고, 쪽 단위로 붙는 목록이 되돌아간 것이면 길게 끈다.
                    if (++stuck >= 3)
                    {
                        Reason = "끄는 동안 보였지만 놓을 때마다 사라진다 (목록이 되돌아가거나 지나친다)";
                        yield break;
                    }
                    if ((rolled + m_Rolled) * sign > 1f)
                        sign = -sign;
                    else
                        isLong = true;
                }
                if (hasSeen || !isEnd)
                    continue;

                // 그사이 더 불러왔어도 화면은 그대로일 수 있다. 한 번 더 끌어 본다.
                seemsEnd = !seemsEnd;
                if (seemsEnd)
                    continue;
                sign = -sign;
                if (++ends < 2)
                    continue;
                // 창이 열린 뒤에 채워지는 목록은 처음에 비어 있어 움직이지 않는다.
                if (!hasMoved && Now - start < m_TimeoutSeconds)
                {
                    ends = 0;
                    continue;
                }
                Reason = hasMoved ? $"목록을 양쪽 끝까지 끌어 봤지만 없다 ({m_SwipeCount}번 끎) — {FlowPath.Describe(list.Viewport)}" : $"목록에 없고, {NotMoving()}";
                yield break;
            }
        }

        private string NotMoving() => $"끌어도 목록이 움직이지 않는다 — {FlowPath.Describe(m_List.Handler.transform)}";

        /// <summary>제한 시간이 다 돼 이번이 마지막으로 보는 것인가.</summary>
        private bool IsLastWait(float since) => Now - since + k_PollSeconds >= m_TimeoutSeconds;

        /// <summary>
        /// 끌기 전과 자리가 같다. 끝인가 — 칸을 돌려써 자리만 같은 것이 아니고, <paramref name="seconds"/>만큼 더 봐도 새 칸이 생기지 않는가.
        /// 자리는 그대로 두고 글자만 바꾸는 목록이 아직 구르는 것이면 바뀌는 글자가 줄다가 멎는다. 줄지 않는 것은 저절로 바뀌는 글자다.
        /// </summary>
        private IEnumerator CheckEnd(Dictionary<Transform, Vector2> places, Dictionary<Transform, string> textsBefore, float seconds, Action<bool> done)
        {
            Dictionary<Transform, string> texts = m_List.Texts();
            var last = new HashSet<Transform>();
            int lastCount = 0;
            for (int round = 0; round < k_MaxEndRounds; round++)
            {
                var changing = new HashSet<Transform>();
                int count = 0;
                for (float since = Now; Now - since < seconds;)
                {
                    yield return Wait(k_PollSeconds);
                    if (!m_List.IsAlive || m_List.HasMoved(places, m_List.Places(), m_IsVertical))
                    {
                        done(false);
                        yield break;
                    }
                    Dictionary<Transform, string> next = m_List.Texts();
                    HashSet<Transform> changed = FlowList.Changed(texts, next);
                    changing.UnionWith(changed);
                    count += changed.Count;
                    texts = next;
                }
                if (changing.IsSubsetOf(m_Ticking))
                    break;
                if (changing.SetEquals(last) && count * 2 > lastCount)
                {
                    m_Ticking.UnionWith(changing);
                    break;
                }
                last = changing;
                lastCount = count;
            }
            done(FlowList.Changed(textsBefore, texts).IsSubsetOf(m_Ticking));
        }

        /// <summary>누를 것의 가운데가 다른 UI에 가려졌으면 목록 가운데 쪽으로 더 끈다. 그래도 가려지면 알리기만 한다 — 누르는 줄이 보이는 데를 찾는다.</summary>
        private IEnumerator Uncover(RectTransform target)
        {
            string blocked = m_Finder.WhyCovered(target);
            for (float since = Now; blocked != null && Now - since < k_PatienceSeconds;)
            {
                yield return Wait(k_PollSeconds);
                if (target == null)
                    yield break;
                blocked = m_Finder.WhyCovered(target);
            }

            while (blocked != null && Now < m_Deadline)
            {
                float left = ToCenter(target, out float size);
                if (Mathf.Abs(left) <= 1f || !m_List.TryFindGrip(m_Finder, m_IsVertical, left, out Vector2 grip, out _))
                    break;
                yield return Swipe(grip, Mathf.Sign(left), Mathf.Min(size, Mathf.Abs(left)), true);
                if (Reason != null || !m_List.IsAlive)
                    yield break;
                yield return WaitStill();
                if (target == null || !m_List.IsAlive)
                    yield break;
                blocked = m_Finder.WhyCovered(target);
                if (blocked != null && Mathf.Abs(ToCenter(target, out _)) > Mathf.Abs(left) - 1f)
                    break;
            }
            if (blocked != null)
                Note = $"보이게 끌었지만 가운데가 가려져 있다 — {blocked}";
        }

        /// <summary>요소가 목록 가운데로 가려면 내용이 움직여야 하는 거리.</summary>
        private float ToCenter(RectTransform target, out float size)
        {
            FlowList.Span(m_List.Area, m_IsVertical, out float low, out float high);
            FlowList.Span(FlowTargetFinder.ScreenRect(target), m_IsVertical, out float min, out float max);
            size = max - min;
            return (low + high - min - max) * 0.5f;
        }

        private IEnumerator Wait(float seconds)
        {
            float next = Now + seconds;
            while (Now < next)
                yield return null;
        }

        /// <summary>목록이 멎기를 기다린다. 늘 움직이는 칸도 있으므로 잠시 뒤에는 그냥 넘어간다.</summary>
        private IEnumerator WaitStill()
        {
            m_Rolled = 0f;
            float start = Now, since = start;
            Dictionary<Transform, Vector2> places = m_List.Places();
            while (Now - since < k_StillSeconds && Now - start < k_StillLimitSeconds)
            {
                yield return null;
                if (!m_List.IsAlive)
                    yield break;
                Dictionary<Transform, Vector2> now = m_List.Places();
                if (FlowList.IsSame(places, now))
                    continue;
                m_Rolled += m_List.Drift(places, now, m_IsVertical);
                places = now;
                since = Now;
            }
        }

        /// <summary>
        /// 한 번 끈다. <paramref name="need"/>는 내용이 움직여야 할 거리이고, 0이면 찾는 것이 나올 때까지 갈 수 있는 만큼 끈다.
        /// 찾는 것이 보이면 다 보이는 데까지만 끌고, 굴러가지 않게 멈췄다가 뗀다. 이미 다 보이는 것을 더 옮길 때는 <paramref name="isShown"/>.
        /// </summary>
        private IEnumerator Swipe(Vector2 grip, float sign, float need, bool isShown = false)
        {
            FlowList.Span(m_List.Area, m_IsVertical, out float low, out float high);
            float length = (high - low) * k_SwipeLength;
            float along = m_IsVertical ? grip.y : grip.x;
            float edge = sign < 0f ? along : (m_IsVertical ? FlowTargetFinder.ScreenSize.y : FlowTargetFinder.ScreenSize.x) - 1f - along;
            Vector2 direction = (m_IsVertical ? Vector2.up : Vector2.right) * sign;
            // 끌기로 치는 거리까지는 목록이 움직이지 않는다.
            float travel = EventSystem.current == null ? 0f : EventSystem.current.pixelDragThreshold + 1f;
            float max = Mathf.Max(travel, Mathf.Min(travel + length, edge));
            float goal = need > 0f ? Mathf.Min(max, travel + need) : max;
            bool isMeasured = need > 0f;
            int corrections = 0;

            m_SwipeCount++;
            m_HasSeen = false;
            m_Input.Press(grip);
            yield return WaitTouch(true);
            if (!m_Input.IsPressed)
            {
                m_Input.Release(); // 늦게라도 닿으면 눌린 채로 남지 않게
                Reason = "목록에 손가락을 댔지만 게임에 닿지 않았다";
                yield break;
            }
            m_Input.Move(grip + direction * travel);
            yield return null;

            while (m_List.IsAlive)
            {
                if (!isMeasured && m_List.Find(m_Path) != null)
                {
                    // 처음 보였다. 손가락을 멈춘 채로 내용이 따라온 다음에 남은 거리를 잰다.
                    yield return null;
                    if (!m_List.IsAlive)
                        break;
                    isMeasured = m_HasSeen = true;
                    goal = Mathf.Min(max, travel + Left(sign));
                }
                if (travel >= goal)
                {
                    // 늦게 따라오거나 문턱만큼 덜 움직이는 목록이 있다. 모자라면 조금 더 끈다.
                    if (isShown || !isMeasured || travel >= max || corrections++ >= k_MaxCorrections)
                        break;
                    yield return null;
                    if (!m_List.IsAlive)
                        break;
                    float left = Left(sign);
                    if (left <= 1f)
                        break;
                    goal = Mathf.Min(max, travel + left);
                }
                float step = Mathf.Min(length / k_SwipeSeconds * Time.unscaledDeltaTime, length * 0.5f);
                travel = Mathf.Min(goal, travel + step);
                m_Input.Move(grip + direction * travel);
                yield return null;
            }

            // 거의 다 왔으면 굴러서 지나치지 않게 오래 멈춘다. 멀면 구르는 만큼 덜 끌어도 된다.
            bool isClose = isMeasured && m_List.IsAlive && Left(sign) < length;
            yield return Wait(isClose ? k_HoldSeconds : k_ShortHoldSeconds);
            if (m_List.IsAlive)
                m_Released = m_List.Places();
            m_Input.Release();
            yield return WaitTouch(false);
            if (m_Input.IsPressed)
                Reason = "손을 뗀 것이 게임에 닿지 않았다";
            yield return null;
        }

        /// <summary>찾는 것이 다 보이려면 이쪽으로 더 끌어야 하는 거리. 지나쳤거나 사라졌으면 0.</summary>
        private float Left(float sign)
        {
            RectTransform target = m_List.Find(m_Path);
            return target == null ? 0f : Mathf.Max(0f, m_List.Missing(target, m_IsVertical) * sign);
        }

        /// <summary>보낸 터치를 게임이 읽고 UI가 처리할 때까지 기다린다.</summary>
        private IEnumerator WaitTouch(bool pressed)
        {
            float sent = Now;
            do
                yield return null;
            while (m_Input.IsPressed != pressed && Now - sent < k_TouchLimitSeconds);
        }
    }
}
