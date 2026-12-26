using System;
using System.Collections.Generic;
using UnityEngine;

namespace HB.UIResolution.Flow
{
    /// <summary>적을 스크롤 줄이 앞에 적은 것과 어떤 사이인가.</summary>
    internal enum FlowScrollLine
    {
        New,
        /// <summary>바로 앞에 적은 스크롤을 이은 것. 그 줄을 고치면 된다.</summary>
        Continued,
        /// <summary>이 목록에 마지막으로 적은 것과 같다. 그 줄이 앞에 남아 있으면 적지 않아도 된다.</summary>
        Repeated,
    }

    /// <summary>
    /// 사람이 끌거나 휠로 굴린 목록을 지켜보다가, 멎으면 어디까지 갔는지를 칸의 경로로 알린다.
    /// 끈 거리로는 적지 않는다 — 떼고 나서 더 굴러가는 거리가 목록마다 다르고 해상도가 바뀌면 달라진다.
    /// 조심할 점은 글로 돌려준다. 줄을 적으면 창이 앞 안내를 지우므로, 부르는 쪽이 줄을 다 적은 뒤에 알린다.
    /// </summary>
    internal sealed class FlowScrollWatcher
    {
        private const float k_StillSeconds = 0.2f;
        /// <summary>이보다 적게 움직인 것은 제자리로 본다 (끝에서 당겼다가 되돌아온 것).</summary>
        private const float k_MinTravel = 2f;

        private sealed class Watch
        {
            public FlowList List;
            public bool IsVertical;
            public Dictionary<Transform, Vector2> Places;
            public float Travel;
            public float LastMoved;
        }

        private readonly FlowTargetFinder m_Finder;
        private readonly Action<string, FlowScrollLine> m_Report;
        /// <summary>바깥 목록이 앞에 온다. 재생할 때도 바깥부터 끌어야 안쪽이 보인다.</summary>
        private readonly List<Watch> m_Watches = new List<Watch>();
        private bool m_IsDrag;

        // 마지막에 적은 줄이 스크롤이면 그 목록과, 그 줄을 적기 전부터 움직인 거리.
        private GameObject m_LastList;
        private float m_LastTravel;
        private bool m_LastIsByOrder;

        /// <summary>
        /// 움직인 적이 있는 목록마다 마지막으로 적은 경로 (아직 안 적었으면 null).
        /// 재생은 적은 칸이 막 들어온 데서 멈추므로, 기록할 때 그 뒤에 보이던 칸은 아직 화면 밖일 수 있다.
        /// 그래서 이 목록의 것을 누르거나 고를 때마다 앞에 스크롤을 적는다 (이미 보이면 재생이 바로 넘어간다).
        /// </summary>
        private readonly Dictionary<GameObject, string> m_Paths = new Dictionary<GameObject, string>();

        /// <summary><paramref name="report"/>는 칸의 경로와, 앞에 적은 것과의 사이를 받는다.</summary>
        internal FlowScrollWatcher(FlowTargetFinder finder, Action<string, FlowScrollLine> report)
        {
            m_Finder = finder;
            m_Report = report;
        }

        /// <summary><paramref name="top"/> 자리에서 <paramref name="handler"/>가 받는 끌기 · 휠로 움직일 수 있는 목록을 모두 지켜본다. 목록이 없으면 false.</summary>
        internal bool Begin(GameObject top, GameObject handler, bool isDrag)
        {
            List<FlowList> lists = WithOuter(FlowList.HandledBy(handler) ?? FlowList.Around(top.transform));
            lists.Reverse();
            foreach (FlowList list in lists)
            {
                if (!m_Watches.Exists(watch => watch.List.Handler == list.Handler))
                    m_Watches.Add(new Watch { List = list, IsVertical = list.IsVertical, Places = list.Places(), LastMoved = Time.realtimeSinceStartup });
            }
            m_IsDrag |= isDrag;
            return lists.Count > 0;
        }

        /// <summary>이 목록과 그것이 든 바깥 목록들. 안쪽부터.</summary>
        private static List<FlowList> WithOuter(FlowList list)
        {
            var lists = new List<FlowList>();
            for (; list != null; list = list.IsAlive ? FlowList.Of(list.Handler.transform) : null)
                lists.Add(list);
            return lists;
        }

        /// <summary>이 목록이나 그 바깥 목록이 아직 구르고 있는가.</summary>
        internal bool IsRolling(FlowList list) => WithOuter(list).Exists(each =>
            m_Watches.Exists(watch => watch.List.Handler == each.Handler && Mathf.Abs(watch.Travel) >= k_MinTravel && Time.realtimeSinceStartup - watch.LastMoved < 0.1f));

        /// <summary>프레임마다 게임이 목록을 움직인 뒤에 부른다.</summary>
        internal string Tick(bool isDown)
        {
            bool isStill = !isDown && m_Watches.Count > 0;
            foreach (Watch watch in m_Watches)
            {
                Measure(watch);
                isStill &= Time.realtimeSinceStartup - watch.LastMoved >= k_StillSeconds;
            }
            return isStill ? Flush(null, null, false) : null;
        }

        private static void Measure(Watch watch)
        {
            if (!watch.List.IsAlive)
                return;
            Dictionary<Transform, Vector2> now = watch.List.Places();
            float moved = watch.List.Drift(watch.Places, now, watch.IsVertical);
            // 목록은 멎었는데 칸 하나가 늘 흔들리기도 한다. 목록 전체가 움직인 것만 본다.
            if (Mathf.Abs(moved) <= 1f)
            {
                foreach (KeyValuePair<Transform, Vector2> place in now)
                    watch.Places.TryAdd(place.Key, place.Value);
                return;
            }
            watch.Travel += moved;
            watch.Places = now;
            watch.LastMoved = Time.realtimeSinceStartup;
        }

        /// <summary>곧 다른 줄을 적는다. 지켜보던 것을 먼저 적고, 다음 스크롤은 새 줄로 적는다.</summary>
        internal string Finish() => FinishBefore(null, null, false);

        /// <summary>
        /// 곧 누르거나 고른 것을 적는다. 그것이 움직인 목록 안에 있으면 스크롤을 그것까지로 적는다.
        /// 순번으로 고른 것이면(<paramref name="isByOrder"/>) 돌려쓰는 목록에서 다른 칸을 가리킬 수 있으므로, 글자로 고른 칸까지의 스크롤도 앞에 남긴다.
        /// </summary>
        internal string FinishBefore(string path, FlowList list, bool isByOrder)
        {
            string notice = Flush(path, path == null ? null : list, isByOrder);
            m_LastList = null;
            return notice;
        }

        private string Flush(string nextPath, FlowList nextList, bool isByOrder)
        {
            Watch[] watches = m_Watches.ToArray();
            bool isDrag = m_IsDrag;
            m_Watches.Clear();
            m_IsDrag = false;

            string notice = null;
            bool hasMoved = false;
            List<FlowList> next = WithOuter(nextList);
            foreach (Watch watch in watches)
            {
                Measure(watch);
                if (Mathf.Abs(watch.Travel) < k_MinTravel)
                    continue;
                hasMoved = true;
                bool isNext = next.Exists(list => list.Handler == watch.List.Handler);
                if (!isNext && !watch.List.IsAlive)
                {
                    notice = "스크롤을 적지 못했다 — 적기 전에 목록이 닫혔다. 멎은 뒤에 닫는다";
                    continue;
                }
                m_Paths.TryAdd(watch.List.Handler, null);
                if (!isNext || (isByOrder && watch.List.IsAlive))
                    notice = ReportEdge(watch) ?? notice;
            }
            if (nextList != null)
                Write(nextList, nextPath, isByOrder);
            if (isDrag && !hasMoved)
                notice = "끌기는 적지 않았다 — 목록이 움직이지 않았다 (목록을 움직인 것만 적는다)";
            return notice;
        }

        /// <summary>
        /// 움직인 쪽 끝에 다 보이는 칸까지로 적는다. 재생은 그 칸이 막 들어온 데서 멈추므로 지금과 거의 같은 화면이 된다.
        /// 조심할 점이 있으면 돌려준다.
        /// </summary>
        private string ReportEdge(Watch watch)
        {
            float travel = watch.Travel + (ReferenceEquals(m_LastList, watch.List.Handler) ? m_LastTravel : 0f);
            float sign = Mathf.Sign(Mathf.Abs(travel) < k_MinTravel ? watch.Travel : travel);
            string path = null;
            string byOrder = null;
            foreach (RectTransform cell in watch.List.WholeCells(watch.IsVertical, sign))
            {
                if (m_Finder.WhyCovered(cell) != null)
                    continue;
                string found = m_Finder.ShortestPath(cell, out bool isByOrder);
                if (isByOrder)
                {
                    byOrder ??= found;
                    continue;
                }
                path = found;
                if (path != null)
                    break;
            }
            if (path == null && byOrder == null)
                return $"스크롤을 적지 못했다 — 고를 수 있는 칸이 목록에 없다: {FlowPath.Describe(watch.List.Viewport)}";
            Write(watch.List, path ?? byOrder, path == null);
            if (ReferenceEquals(m_LastList, watch.List.Handler))
                m_LastTravel = travel;
            return path == null ? FlowRecorder.ByOrderNotice : null;
        }

        /// <summary>이 목록이 움직인 적이 있으면 이 칸까지로 적는다. 바깥 목록도 그랬으면 이 목록까지를 먼저 적는다 — 안쪽은 바깥이 끌린 다음에야 보인다.</summary>
        private void Write(FlowList list, string path, bool isByOrder)
        {
            List<FlowList> outer = WithOuter(list);
            if (outer.FindIndex(1, each => m_Paths.ContainsKey(each.Handler)) > 0)
            {
                string own = m_Finder.ShortestPath((RectTransform)list.Handler.transform, out bool isOwnByOrder);
                if (own != null)
                    Write(outer[1], own, isOwnByOrder);
            }
            if (!m_Paths.TryGetValue(list.Handler, out string last))
                return;
            FlowScrollLine kind = FlowScrollLine.Repeated;
            if (path != last)
            {
                // 닫힌 목록끼리는 ==로 같아 보이므로 Unity의 비교를 쓰지 않는다.
                kind = ReferenceEquals(m_LastList, list.Handler) && (!isByOrder || m_LastIsByOrder) ? FlowScrollLine.Continued : FlowScrollLine.New;
                m_Paths[list.Handler] = path;
                m_LastList = list.Handler;
                m_LastIsByOrder = isByOrder;
            }
            m_Report(path, kind);
        }
    }
}
