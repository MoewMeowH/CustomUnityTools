using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// 손가락으로 끌어 움직이는 목록 하나. uGUI ScrollRect이거나, 게임이 만든 것이면 끌기를 받고 마스크로 내용을 자르는 것.
    /// 거리와 방향은 화면 픽셀이고, 손가락 · 내용이 위 · 오른쪽으로 가는 쪽이 +다.
    /// </summary>
    internal sealed class FlowList
    {
        /// <summary>이보다 적게 어긋난 것은 같은 자리로 본다.</summary>
        private const float k_Tolerance = 1f;
        /// <summary>끌기 시작할 자리를 찾을 때 목록을 가로 · 세로로 나눠 보는 칸 수.</summary>
        private const int k_GripCells = 10;

        /// <summary>끌기를 받는 오브젝트. 같은 목록인지는 이것으로 본다.</summary>
        internal GameObject Handler { get; }
        /// <summary>내용을 자르는 창.</summary>
        internal RectTransform Viewport { get; }

        private FlowList(GameObject handler, Transform viewport)
        {
            Handler = handler;
            Viewport = (RectTransform)viewport;
        }

        /// <summary>이 요소가 든 목록. 없으면 null.</summary>
        internal static FlowList Of(Transform item) => item.parent == null ? null : Around(item.parent);

        /// <summary>이 오브젝트 바로 아래에 칸이 생기면 그 칸이 들 목록. 없으면 null.</summary>
        internal static FlowList Around(Transform parent)
        {
            Transform mask = null;
            FlowList fitting = null;
            for (Transform t = parent; t != null; t = t.parent)
            {
                // 화면을 꽉 채운 목록은 자를 것이 없어 마스크를 빼기도 한다.
                if (t.TryGetComponent(out ScrollRect scroll) && scroll.isActiveAndEnabled)
                {
                    Transform view = scroll.viewport != null ? scroll.viewport : t;
                    if (parent.IsChildOf(view))
                        return new FlowList(t.gameObject, view);
                    // 창 밖에 붙은 것이다 (Scrollbar)
                }
                else
                {
                    if (FlowTargetFinder.IsMask(t))
                        mask = t;
                    // 마스크보다 안쪽에서 끌기를 받는 것은 칸이다 (끌어다 놓는 아이템).
                    if (mask != null && ExecuteEvents.CanHandleEvent<IDragHandler>(t.gameObject))
                    {
                        var list = new FlowList(t.gameObject, mask);
                        if (list.IsOverflowing)
                            return list;
                        // 끌기도 받고 제 그림도 자르는 칸일 수 있다 (EventTrigger). 더 바깥에 목록이 없을 때만 이것으로 본다.
                        fitting ??= list;
                        mask = null;
                    }
                }
                if (FlowTargetFinder.IsSortedSeparately(t))
                    break;
            }
            return fitting;
        }

        /// <summary>끌기 · 휠을 받는 이 오브젝트가 움직이는 목록. 목록이 아니면 null (Slider).</summary>
        internal static FlowList HandledBy(GameObject handler)
        {
            if (handler.TryGetComponent(out ScrollRect scroll))
                return scroll.isActiveAndEnabled ? new FlowList(handler, scroll.viewport != null ? scroll.viewport : handler.transform) : null;
            foreach (RectTransform rt in handler.GetComponentsInChildren<RectTransform>())
            {
                if (FlowTargetFinder.IsMask(rt))
                    return new FlowList(handler, rt);
            }
            return null;
        }

        /// <summary>아직 켜져 있는가. 끄는 동안 창이 닫히거나 목록을 새로 만들 수 있다.</summary>
        internal bool IsAlive => Viewport != null && Viewport.gameObject.activeInHierarchy && Handler != null;

        /// <summary>화면에서 목록이 보이는 부분. 바깥 목록에 걸쳐 잘린 데는 뺀다.</summary>
        internal Rect Area
        {
            get
            {
                Rect area = Overlap(FlowTargetFinder.ScreenRect(Viewport), new Rect(Vector2.zero, FlowTargetFinder.ScreenSize));
                for (Transform t = Viewport; t.parent != null && !FlowTargetFinder.IsSortedSeparately(t);)
                {
                    t = t.parent;
                    if (FlowTargetFinder.IsMask(t))
                        area = Overlap(area, FlowTargetFinder.ScreenRect((RectTransform)t));
                }
                return area;
            }
        }

        private static Rect Overlap(Rect a, Rect b)
        {
            Vector2 min = Vector2.Max(a.min, b.min);
            return new Rect(min, Vector2.Max(Vector2.Min(a.max, b.max) - min, Vector2.zero));
        }

        /// <summary>내용이 더 많이 넘치는 쪽이 세로인가.</summary>
        internal bool IsVertical
        {
            get
            {
                if (Handler.TryGetComponent(out ScrollRect scroll) && scroll.vertical != scroll.horizontal)
                    return scroll.vertical;
                Vector2 view = FlowTargetFinder.ScreenRect(Viewport).size, content = ContentSize();
                return content.y / view.y >= content.x / view.x;
            }
        }

        private bool IsOverflowing
        {
            get
            {
                Vector2 over = ContentSize() - FlowTargetFinder.ScreenRect(Viewport).size;
                return Mathf.Max(over.x, over.y) > k_Tolerance;
            }
        }

        /// <summary>창과 내용 · 칸을 모두 담는 크기.</summary>
        private Vector2 ContentSize()
        {
            Rect view = FlowTargetFinder.ScreenRect(Viewport);
            Vector2 min = view.min, max = view.max;
            foreach (RectTransform t in Parts())
            {
                Rect rect = FlowTargetFinder.ScreenRect(t);
                min = Vector2.Min(min, rect.min);
                max = Vector2.Max(max, rect.max);
            }
            return max - min;
        }

        /// <summary>내용과 칸. 창 바로 아래와 그 아래까지 본다.</summary>
        private IEnumerable<RectTransform> Parts()
        {
            foreach (Transform content in Viewport)
            {
                if (!content.gameObject.activeSelf || !(content is RectTransform rt))
                    continue;
                yield return rt;
                foreach (Transform cell in content)
                {
                    if (cell.gameObject.activeSelf && cell is RectTransform cellRect)
                        yield return cellRect;
                }
            }
        }

        /// <summary>경로에 맞는 것 중 다 보이기까지 가장 조금 움직이면 되는 것. 없으면 null.</summary>
        internal RectTransform Find(FlowPath path)
        {
            RectTransform best = null;
            float least = float.MaxValue;
            bool vertical = IsVertical;
            foreach (RectTransform rt in Viewport.GetComponentsInChildren<RectTransform>())
            {
                if (rt == Viewport || !path.Matches(rt))
                    continue;
                float missing = Mathf.Abs(Missing(rt, vertical));
                if (missing >= least)
                    continue;
                least = missing;
                best = rt;
            }
            return best;
        }

        /// <summary>이 요소가 다 보이려면 내용이 움직여야 하는 거리. 목록보다 큰 것은 가운데가 보이면 된다. 이미 보이면 0.</summary>
        internal float Missing(RectTransform rt, bool vertical)
        {
            const float margin = 2f;
            Span(Area, vertical, out float low, out float high);
            Span(FlowTargetFinder.ScreenRect(rt), vertical, out float min, out float max);
            float room = high - low - (max - min);
            if (room < -k_Tolerance)
            {
                float center = (min + max) * 0.5f;
                return center >= low && center <= high ? 0f : (low + high) * 0.5f - center;
            }
            float inside = Mathf.Clamp(room * 0.5f, 0f, margin);
            if (min < low - k_Tolerance)
                return low - min + inside;
            return max > high + k_Tolerance ? high - max - inside : 0f;
        }

        internal bool IsCenterInside(RectTransform rt, bool vertical)
        {
            Span(Area, vertical, out float low, out float high);
            Span(FlowTargetFinder.ScreenRect(rt), vertical, out float min, out float max);
            float center = (min + max) * 0.5f;
            return center >= low && center <= high;
        }

        /// <summary>목록 안에 다 보이는 칸들. 내용이 <paramref name="sign"/> 쪽으로 움직일 때 새로 들어오는 끝에서 가까운 것부터.</summary>
        internal List<RectTransform> WholeCells(bool vertical, float sign)
        {
            var cells = new List<RectTransform>();
            Span(Area, vertical, out float low, out float high);
            foreach (Transform content in Viewport)
                CollectWhole(content, vertical, high - low, cells);
            float Distance(RectTransform cell)
            {
                Span(FlowTargetFinder.ScreenRect(cell), vertical, out float min, out float max);
                return sign > 0f ? min : -max;
            }
            cells.Sort((a, b) => Distance(a).CompareTo(Distance(b)));
            return cells;
        }

        private void CollectWhole(Transform parent, bool vertical, float room, List<RectTransform> cells)
        {
            foreach (Transform child in parent)
            {
                if (!child.gameObject.activeInHierarchy || !(child is RectTransform cell))
                    continue;
                Span(FlowTargetFinder.ScreenRect(cell), vertical, out float min, out float max);
                // 칸을 묶어 놓은 것 (목록보다 길거나, 크기 없이 자식만 담는다)
                if (max - min > room + k_Tolerance || max - min < k_Tolerance)
                    CollectWhole(cell, vertical, room, cells);
                else if (Missing(cell, vertical) == 0f && FlowTargetFinder.IsShown(cell))
                    cells.Add(cell);
            }
        }

        internal static void Span(Rect rect, bool vertical, out float min, out float max)
        {
            min = vertical ? rect.yMin : rect.xMin;
            max = vertical ? rect.yMax : rect.xMax;
        }

        /// <summary>
        /// 끌기 시작할 자리. 끄는 쪽의 반대 끝에서 가까운 데부터, 목록이 끌기를 직접 받는 곳을 찾는다 — 칸 안의 Slider나 안쪽 목록 위에서 시작하면 그것이 끌린다.
        /// 그런 데가 없으면 안쪽 것이 끌기를 넘겨주기도 하므로 거기라도 준다. 없으면 false와 이유.
        /// </summary>
        internal bool TryFindGrip(FlowTargetFinder finder, bool vertical, float sign, out Vector2 grip, out string reason)
        {
            Rect area = Area;
            Vector2 cell = area.size / k_GripCells;
            bool hasInner = false;
            GameObject other = null;
            grip = area.center;
            reason = null;
            for (int along = 0; along < k_GripCells; along++)
            {
                for (int across = 0; across < k_GripCells; across++)
                {
                    // 가로지르는 쪽은 가운데 칸부터 번갈아 바깥으로.
                    int side = k_GripCells / 2 + (across % 2 == 0 ? across / 2 : -(across + 1) / 2);
                    int back = sign > 0f ? along : k_GripCells - 1 - along;
                    var spot = new Vector2(((vertical ? side : back) + 0.5f) * cell.x, ((vertical ? back : side) + 0.5f) * cell.y) + area.min;
                    GameObject top = finder.TopHit(spot);
                    GameObject receiver = top == null ? null : ExecuteEvents.GetEventHandler<IDragHandler>(top);
                    if (receiver == Handler)
                    {
                        grip = spot;
                        return true;
                    }
                    if (receiver != null && receiver.transform.IsChildOf(Viewport))
                    {
                        if (!hasInner)
                            grip = spot;
                        hasInner = true;
                    }
                    else if (top != null)
                    {
                        other = top;
                    }
                }
            }
            if (!hasInner)
                reason = other == null ? $"목록에 끌 자리가 없다 (raycastTarget을 본다) — {FlowPath.Describe(Viewport)}" : $"목록이 다른 것에 가려졌다 — 맨 위: {FlowPath.Describe(other.transform)}";
            return hasInner;
        }

        // ───────────── 움직였는지 보기 ─────────────

        /// <summary>내용 · 칸이 목록 창에서 있는 자리. 창 자신은 화면에서 있는 자리로 넣는다 (창이 열리며 움직이는 동안은 멎은 것이 아니다).</summary>
        internal Dictionary<Transform, Vector2> Places()
        {
            Camera camera = FlowTargetFinder.CameraFor(Viewport);
            Vector2 origin = RectTransformUtility.WorldToScreenPoint(camera, Viewport.position);
            var places = new Dictionary<Transform, Vector2> { [Viewport] = origin };
            foreach (RectTransform t in Parts())
                places[t] = RectTransformUtility.WorldToScreenPoint(camera, t.position) - origin;
            return places;
        }

        internal static bool IsSame(Dictionary<Transform, Vector2> before, Dictionary<Transform, Vector2> after)
        {
            if (before.Count != after.Count)
                return false;
            foreach (KeyValuePair<Transform, Vector2> place in before)
            {
                if (!after.TryGetValue(place.Key, out Vector2 now) || (now - place.Value).sqrMagnitude > k_Tolerance * k_Tolerance)
                    return false;
            }
            return true;
        }

        /// <summary>그 사이 내용이 움직인 거리. 돌려쓰느라 멀리 옮긴 칸이 섞이므로 칸마다 잰 것의 가운데 값으로 본다.</summary>
        internal float Drift(Dictionary<Transform, Vector2> before, Dictionary<Transform, Vector2> after, bool vertical) =>
            Median(Moves(before, after, vertical));

        /// <summary>그 사이 칸이 조금이라도 움직였는가. 많이 지나간 사이를 보면 칸의 절반이 반대쪽으로 옮겨져 있기도 하므로 방향은 보지 않는다.</summary>
        internal bool HasMoved(Dictionary<Transform, Vector2> before, Dictionary<Transform, Vector2> after, bool vertical)
        {
            if (before.Count != after.Count)
                return true;
            foreach (Transform t in before.Keys)
            {
                if (!after.ContainsKey(t))
                    return true;
            }
            return Median(Moves(before, after, vertical).ConvertAll(Mathf.Abs)) > k_Tolerance;
        }

        private List<float> Moves(Dictionary<Transform, Vector2> before, Dictionary<Transform, Vector2> after, bool vertical)
        {
            var moves = new List<float>(before.Count);
            foreach (KeyValuePair<Transform, Vector2> place in before)
            {
                if (place.Key != Viewport && after.TryGetValue(place.Key, out Vector2 now))
                    moves.Add(vertical ? now.y - place.Value.y : now.x - place.Value.x);
            }
            return moves;
        }

        private static float Median(List<float> values)
        {
            if (values.Count == 0)
                return 0f;
            values.Sort();
            return values[values.Count / 2];
        }

        /// <summary>목록 안의 글자. 자리는 그대로 두고 내용만 갈아 끼우는 목록도 있어 자리와 함께 견준다.</summary>
        internal Dictionary<Transform, string> Texts()
        {
            var texts = new Dictionary<Transform, string>();
            foreach (Graphic graphic in Viewport.GetComponentsInChildren<Graphic>())
            {
                if (FlowTargetFinder.TryReadText(graphic.rectTransform, out string raw, out _))
                    texts[graphic.transform] = raw;
            }
            return texts;
        }

        /// <summary>글자가 바뀌었거나 새로 생긴 것.</summary>
        internal static HashSet<Transform> Changed(Dictionary<Transform, string> before, Dictionary<Transform, string> after)
        {
            var changed = new HashSet<Transform>();
            foreach (KeyValuePair<Transform, string> text in after)
            {
                if (!before.TryGetValue(text.Key, out string old) || old != text.Value)
                    changed.Add(text.Key);
            }
            return changed;
        }
    }
}
