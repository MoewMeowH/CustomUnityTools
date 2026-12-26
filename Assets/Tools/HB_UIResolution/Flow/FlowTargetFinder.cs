using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace HB.UIResolution.Flow
{
    /// <summary>경로로 uGUI 요소를 찾고, 지금 보이는지 · 누를 수 있는지 본다.</summary>
    internal sealed class FlowTargetFinder
    {
        private const int k_MaxListed = 5;
        /// <summary>플로우 파일의 경로에 적을 수 없는 글자.</summary>
        private static readonly char[] s_Unwritable = { '"', '\r', '\n' };

        private readonly List<RectTransform> m_Rects = new List<RectTransform>(256);
        private readonly List<RectTransform> m_Found = new List<RectTransform>(4);
        private readonly List<RaycastResult> m_Hits = new List<RaycastResult>(16);
        private readonly Vector3[] m_World = new Vector3[4];

        /// <summary>경로에 맞고 지금 화면에 보이는 요소. 돌려준 목록은 다음 호출에서 다시 쓴다.</summary>
        internal IReadOnlyList<RectTransform> FindShown(FlowPath path)
        {
            m_Found.Clear();
            CollectRects(false);
            foreach (RectTransform rt in m_Rects)
            {
                if (path.Matches(rt) && IsShown(rt))
                    m_Found.Add(rt);
            }
            return m_Found;
        }

        /// <summary>보이는 요소가 정확히 하나면 그것. 아니면 null과 이유.</summary>
        internal RectTransform FindOne(FlowPath path, out string reason)
        {
            IReadOnlyList<RectTransform> found = FindShown(path);
            reason = null;
            if (found.Count == 1)
                return found[0];
            reason = found.Count == 0 ? "화면에 없다" : $"{found.Count}개가 맞는다 — 경로를 더 길게 적거나 이름[n]으로 고른다: {List(found)}";
            return null;
        }

        /// <summary>
        /// 지금 화면에서 이 요소 하나만 맞는 가장 짧은 경로. 알아보기 쉽게 부모 이름까지는 늘 넣고, 순번은 없으면 안 될 때만 붙인다.
        /// 하나로 고를 수 없으면 null.
        /// </summary>
        internal string ShortestPath(RectTransform rt)
        {
            CollectRects(false);
            return ShortestPath(rt, FlowPath.Names(rt, false)) ?? ShortestPath(rt, FlowPath.Names(rt, true));
        }

        private string ShortestPath(RectTransform rt, List<string> names)
        {
            for (int start = Mathf.Max(0, names.Count - 2); start >= 0; start--)
            {
                string text = string.Join("/", names.GetRange(start, names.Count - start));
                if (text.IndexOfAny(s_Unwritable) >= 0)
                    return null;
                FlowPath path = FlowPath.Parse(text);
                if (path != null && IsOnlyMatch(path, rt))
                    return text;
            }
            return null;
        }

        private bool IsOnlyMatch(FlowPath path, RectTransform rt)
        {
            if (!path.Matches(rt) || !IsShown(rt))
                return false;
            foreach (RectTransform other in m_Rects)
            {
                if (other != rt && path.Matches(other) && IsShown(other))
                    return false;
            }
            return true;
        }

        /// <summary>화면에 없던 까닭을 비활성 요소까지 훑어 설명한다. 느려서 실패했을 때만 부른다.</summary>
        internal string ExplainMissing(FlowPath path)
        {
            CollectRects(true);
            m_Found.Clear();
            foreach (RectTransform rt in m_Rects)
            {
                if (path.Matches(rt))
                    m_Found.Add(rt);
            }
            if (m_Found.Count > 0)
            {
                RectTransform rt = m_Found[0];
                for (Transform t = rt; t != null; t = t.parent)
                {
                    if (!t.gameObject.activeSelf)
                        return $"화면에 없다 — {FlowPath.Describe(t)}가 꺼져 있다";
                    if (t.TryGetComponent(out Canvas canvas) && !canvas.enabled)
                        return $"화면에 없다 — {FlowPath.Describe(t)}의 Canvas가 꺼져 있다";
                }
                return $"화면에 없다 — {FlowPath.Describe(rt)}는 켜져 있지만 투명하거나, 화면 · 스크롤 영역 밖이거나, 크기가 0이다";
            }

            foreach (RectTransform rt in m_Rects)
            {
                if (path.MatchesLastName(rt))
                    m_Found.Add(rt);
            }
            return m_Found.Count == 0 ? "화면에 없다 — 그런 이름이 없다" : $"화면에 없다 — 마지막 이름만 같은 것: {List(m_Found)}";
        }

        /// <summary>글자 요소면 그 글자. TMP는 태그를 뗀 글자도 <paramref name="plain"/>으로 준다.</summary>
        internal static bool TryReadText(RectTransform rt, out string raw, out string plain)
        {
            raw = plain = null;
            if (rt.TryGetComponent(out TMP_Text tmp))
            {
                raw = tmp.text ?? string.Empty;
                plain = tmp.GetParsedText();
                return true;
            }
            if (rt.TryGetComponent(out Text text))
            {
                raw = plain = text.text ?? string.Empty;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 가운데를 눌렀을 때 이 요소가 눌리는가. 눌리면 누를 화면 좌표와 눌림을 받는 오브젝트를 준다.
        /// </summary>
        internal bool CanTap(RectTransform rt, out Vector2 position, out GameObject handler, out string reason)
        {
            position = ScreenRect(rt).center;
            handler = HandlerOf(rt.gameObject);
            reason = null;
            if (handler == null)
            {
                reason = "누를 수 있는 것이 아니다 (클릭을 받는 컴포넌트가 없다)";
                return false;
            }
            if (handler.TryGetComponent(out Selectable selectable) && !selectable.IsInteractable())
            {
                reason = "버튼이 막혀 있다 (interactable 꺼짐)";
                return false;
            }
            if (position.x < 0f || position.y < 0f || position.x >= Screen.width || position.y >= Screen.height)
            {
                reason = $"가운데가 화면 밖이다 ({position.x:0}, {position.y:0}, 화면 {Screen.width}x{Screen.height})";
                return false;
            }
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
            {
                reason = "EventSystem이 없다";
                return false;
            }
            if (!(eventSystem.currentInputModule is InputSystemUIInputModule))
            {
                reason = "EventSystem이 InputSystemUIInputModule을 쓰지 않는다 (새 Input System만 지원)";
                return false;
            }

            GameObject top = TopHit(position);
            if (top == null)
            {
                reason = "그 자리에 눌리는 UI가 없다 (raycastTarget · CanvasGroup blocksRaycasts · 스크롤 밖을 본다)";
                return false;
            }
            if (HandlerOf(top) != handler)
            {
                reason = $"다른 것에 가려졌다 — 맨 위: {FlowPath.Describe(top.transform)}";
                return false;
            }
            return true;
        }

        /// <summary>이 자리를 누르면 맨 위에서 맞는 것 (<paramref name="except"/>는 없는 셈 친다). 없으면 null.</summary>
        internal GameObject TopHit(Vector2 position, GameObject except = null)
        {
            m_Hits.Clear();
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
                return null;
            eventSystem.RaycastAll(new PointerEventData(eventSystem) { position = position }, m_Hits);
            foreach (RaycastResult hit in m_Hits)
            {
                if (hit.gameObject != except)
                    return hit.gameObject;
            }
            return null;
        }

        /// <summary>
        /// 이 자리에 그려진 것 중 맨 위. 글자는 raycastTarget이 꺼진 것이 많아 <see cref="TopHit"/>로는 못 찾는다.
        /// <paramref name="textOnly"/>면 글자가 있는 TMP_Text · Text만 본다. 없으면 null.
        /// </summary>
        internal RectTransform TopDrawn(Vector2 position, bool textOnly)
        {
            CollectRects(false);
            var point = new Rect(position, Vector2.one);
            Graphic top = null;
            foreach (RectTransform rt in m_Rects)
            {
                if (!rt.TryGetComponent(out Graphic graphic) || !graphic.isActiveAndEnabled || graphic.canvas == null)
                    continue;
                if (textOnly && !(TryReadText(rt, out _, out string text) && !string.IsNullOrWhiteSpace(text)))
                    continue;
                if (DrawnAlpha(rt) > 0.001f && ScreenRect(rt).Contains(position) && IsShown(rt, point) && (top == null || IsDrawnAbove(graphic, top)))
                    top = graphic;
            }
            return top == null ? null : top.rectTransform;
        }

        /// <summary><paramref name="cover"/>가 이 요소보다 위에 불투명하게 그려지는가. 그림 속의 투명한 부분은 알 수 없다.</summary>
        internal static bool IsCovered(RectTransform rt, GameObject cover) =>
            cover != null && cover.TryGetComponent(out Graphic above) && rt.TryGetComponent(out Graphic graphic) &&
            DrawnAlpha(above.rectTransform) > 0.99f && IsDrawnAbove(above, graphic);

        /// <summary>EventSystem이 맞은 것을 줄 세우는 차례와 같다.</summary>
        private static bool IsDrawnAbove(Graphic a, Graphic b)
        {
            Canvas rootA = a.canvas.rootCanvas, rootB = b.canvas.rootCanvas;
            bool overlay = rootA.renderMode == RenderMode.ScreenSpaceOverlay;
            if (overlay != (rootB.renderMode == RenderMode.ScreenSpaceOverlay))
                return overlay;
            int order = 0;
            if (!overlay && rootA.worldCamera != null && rootB.worldCamera != null)
                order = rootA.worldCamera.depth.CompareTo(rootB.worldCamera.depth);
            if (order == 0)
                order = SortingLayer.GetLayerValueFromID(a.canvas.sortingLayerID).CompareTo(SortingLayer.GetLayerValueFromID(b.canvas.sortingLayerID));
            if (order == 0)
                order = a.canvas.sortingOrder.CompareTo(b.canvas.sortingOrder);
            if (order == 0)
                order = rootA.renderOrder.CompareTo(rootB.renderOrder);
            if (order == 0)
                order = a.depth.CompareTo(b.depth);
            return order > 0;
        }

        internal static GameObject HandlerOf(GameObject go)
        {
            GameObject click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(go);
            return click != null ? click : ExecuteEvents.GetEventHandler<IPointerDownHandler>(go);
        }

        /// <summary>지금 켜진 UI 요소의 화면 사각형과 투명도를 모두 섞은 값. 두 번 재서 같으면 움직임 · 페이드가 멎은 것으로 본다.</summary>
        internal int LayoutHash()
        {
            CollectRects(false);
            int hash = 17;
            foreach (RectTransform rt in m_Rects)
            {
                Rect r = ScreenRect(rt);
                hash = unchecked(hash * 31 + Mathf.RoundToInt(r.x));
                hash = unchecked(hash * 31 + Mathf.RoundToInt(r.y));
                hash = unchecked(hash * 31 + Mathf.RoundToInt(r.width));
                hash = unchecked(hash * 31 + Mathf.RoundToInt(r.height));
                hash = unchecked(hash * 31 + Mathf.RoundToInt(DrawnAlpha(rt) * 255f));
            }
            return hash;
        }

        /// <summary>그려지는 투명도: 색 × CrossFadeAlpha × CanvasGroup. 그리지 않는 요소는 1.</summary>
        private static float DrawnAlpha(RectTransform rt)
        {
            if (!rt.TryGetComponent(out CanvasRenderer renderer))
                return 1f;
            float alpha = renderer.GetAlpha() * renderer.GetInheritedAlpha();
            return rt.TryGetComponent(out Graphic graphic) ? alpha * graphic.color.a : alpha;
        }

        private void CollectRects(bool includeInactive)
        {
            m_Rects.Clear();
            Canvas[] canvases = Object.FindObjectsByType<Canvas>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var part = new List<RectTransform>(256);
            foreach (Canvas canvas in canvases)
            {
                Transform parent = canvas.transform.parent;
                if (parent != null && parent.GetComponentInParent<Canvas>(true) != null)
                    continue; // 위 Canvas에서 같이 모은다
                canvas.GetComponentsInChildren(includeInactive, part);
                m_Rects.AddRange(part);
            }
        }

        private bool IsShown(RectTransform rt) => IsShown(rt, ScreenRect(rt));

        /// <summary><paramref name="screen"/>은 이 요소에서 볼 화면 자리 (전체 또는 한 점).</summary>
        private bool IsShown(RectTransform rt, Rect screen)
        {
            float alpha = 1f;
            bool useGroups = true;
            // 크기 없이 자식만 담는 부모는 마스크로 자를 것이 없다.
            bool useMasks = rt.rect.width > 0f && rt.rect.height > 0f;
            for (Transform t = rt; t != null; t = t.parent)
            {
                if (useMasks && t != rt && IsMask(t) && !ScreenRect((RectTransform)t).Overlaps(screen))
                    return false;
                if (t.TryGetComponent(out Canvas canvas))
                {
                    if (!canvas.enabled)
                        return false;
                    // 따로 정렬하는 Canvas 안은 그 위의 마스크에 잘리지 않는다.
                    if (canvas.overrideSorting)
                        useMasks = false;
                }
                if (useGroups && t.TryGetComponent(out CanvasGroup group) && group.enabled)
                {
                    alpha *= group.alpha;
                    useGroups = !group.ignoreParentGroups;
                }
            }
            if (alpha <= 0.001f)
                return false;

            // 스케일을 0으로 줄여 숨긴 창 (한 축만 줄여도 안 보인다). 크기 없이 자식만 담는 부모는 보이는 것으로 친다.
            Vector3 scale = rt.lossyScale;
            if (scale.x == 0f || scale.y == 0f)
                return false;
            return screen.xMax > 0f && screen.yMax > 0f && screen.xMin < Screen.width && screen.yMin < Screen.height;
        }

        private static bool IsMask(Transform t) =>
            (t.TryGetComponent(out RectMask2D rectMask) && rectMask.isActiveAndEnabled) || (t.TryGetComponent(out Mask mask) && mask.MaskEnabled());

        private Rect ScreenRect(RectTransform rt)
        {
            rt.GetWorldCorners(m_World);
            Camera cam = CameraFor(rt);
            Vector2 min = RectTransformUtility.WorldToScreenPoint(cam, m_World[0]);
            Vector2 max = min;
            for (int i = 1; i < 4; i++)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, m_World[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static Camera CameraFor(RectTransform rt)
        {
            var canvas = rt.GetComponentInParent<Canvas>(true);
            if (canvas == null)
                return null;
            Canvas root = canvas.rootCanvas;
            if (root.renderMode == RenderMode.ScreenSpaceOverlay)
                return null;
            if (root.worldCamera != null)
                return root.worldCamera;
            return root.renderMode == RenderMode.WorldSpace ? Camera.main : null;
        }

        private static string List(IReadOnlyList<RectTransform> rects)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < rects.Count && i < k_MaxListed; i++)
                sb.Append(i == 0 ? string.Empty : ", ").Append(FlowPath.Describe(rects[i]));
            if (rects.Count > k_MaxListed)
                sb.Append($" 외 {rects.Count - k_MaxListed}개");
            return sb.ToString();
        }
    }
}
