using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 캡처 프레임 끝에서 UI 루트 아래 요소의 화면 좌표 · 보이는 영역을 한 번에 모은다. 대기 중에는 부르지 않는다.
    /// 렌더 뒤라 레이아웃 · TMP 메쉬를 강제로 갱신하지 않는다 (찍힌 픽셀과 JSON이 어긋나지 않게).
    /// </summary>
    internal sealed class LayoutCollector
    {
        private readonly List<RectTransform> m_Rects = new List<RectTransform>(256);
        private readonly Vector3[] m_World = new Vector3[4];
        private readonly Vector2[] m_ClipCorners = new Vector2[4];
        private readonly HashSet<RectTransform> m_SeenRoots = new HashSet<RectTransform>();
        private int m_KeyErrors;
        private string m_FirstKeyError;

        internal struct Item
        {
            public ElementLayout Layout;
            public TMP_Text Tmp;
            public bool IsText;
            public bool IsSelectable;
        }

        /// <summary><paramref name="roots"/>가 비면 씬의 활성 루트 Canvas 전부.</summary>
        internal List<Item> Collect(IReadOnlyList<RectTransform> roots, IUIResolutionHook hook, UiTarget target)
        {
            var items = new List<Item>(128);
            m_SeenRoots.Clear();
            m_KeyErrors = 0;
            m_FirstKeyError = null;
            if (roots != null && roots.Count > 0)
            {
                for (int i = 0; i < roots.Count; i++)
                {
                    if (roots[i] != null)
                        CollectRoot(roots[i], hook, target, items);
                }
            }
            else
            {
                Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None);
                for (int i = 0; i < canvases.Length; i++)
                {
                    Canvas c = canvases[i];
                    if (c != null && c.isActiveAndEnabled && c.isRootCanvas)
                        CollectRoot((RectTransform)c.transform, hook, target, items);
                }
            }
            if (m_KeyErrors > 0)
                Debug.LogWarning($"[HB_UIResolution] ResolveElementKey 예외 {m_KeyErrors}건 — 경로 키를 썼다. 첫 예외: {m_FirstKeyError}");
            return items;
        }

        private void CollectRoot(RectTransform root, IUIResolutionHook hook, UiTarget target, List<Item> items)
        {
            // 루트가 겹쳐 주어져도(부모 · 자식) 한 번만 센다.
            for (Transform t = root; t != null; t = t.parent)
            {
                if (t is RectTransform rt && m_SeenRoots.Contains(rt))
                    return;
            }
            m_SeenRoots.Add(root);

            m_Rects.Clear();
            root.GetComponentsInChildren(false, m_Rects);
            for (int i = 0; i < m_Rects.Count; i++)
            {
                RectTransform rt = m_Rects[i];
                var graphic = rt.GetComponent<Graphic>();
                var selectable = rt.GetComponent<Selectable>();
                if (graphic == null && selectable == null)
                    continue;
                Canvas canvas = graphic != null ? graphic.canvas : rt.GetComponentInParent<Canvas>();
                if (canvas == null)
                    continue;
                // 카메라가 없는 World Space UI는 화면 좌표를 알 수 없어 뺀다 (그대로 두면 월드 좌표가 픽셀로 읽혀 거짓 힌트가 나온다).
                bool noCamera = canvas.rootCanvas.renderMode == RenderMode.WorldSpace && CameraFor(canvas) == null;

                var layout = new ElementLayout
                {
                    corners = new Vector2[4],
                };
                ScreenCorners(rt, canvas, layout.corners);
                Rect bounds = Bounds(layout.corners);
                // maskable=false인 그래픽은 부모 마스크에 잘리지 않는다.
                bool maskable = !(graphic is MaskableGraphic mg) || mg.maskable;
                layout.visibleRect = maskable && ClipRect(rt, canvas, out Rect clip, out layout.clipApprox) ? Intersect(bounds, clip) : bounds;

                bool isText = graphic is TMP_Text || graphic is Text;
                layout.kind = isText ? "text" : selectable != null ? "selectable" : "graphic";
                layout.visible = graphic != null && IsGraphicVisible(graphic);
                if (noCamera)
                    layout.excluded = "no_camera";
                else if (layout.visibleRect.width <= 0f || layout.visibleRect.height <= 0f)
                    layout.excluded = "clipped";
                else if (selectable != null && !layout.visible && !HasVisibleTargetGraphic(selectable))
                    layout.excluded = "transparent_selectable";
                else if (selectable == null && !layout.visible)
                    layout.excluded = "invisible";

                string hookKey = hook == null ? null : SafeKey(hook, rt, target);
                if (!string.IsNullOrEmpty(hookKey))
                {
                    layout.key = hookKey;
                    layout.keyKind = "hook";
                }
                else
                {
                    layout.key = PathKey(root, rt, out bool indexed);
                    layout.keyKind = indexed ? "path_index" : "path";
                }

                items.Add(new Item
                {
                    Layout = layout,
                    Tmp = graphic as TMP_Text,
                    IsText = isText,
                    IsSelectable = selectable != null,
                });
            }
        }

        private string SafeKey(IUIResolutionHook hook, RectTransform rt, UiTarget target)
        {
            try
            {
                return hook.ResolveElementKey(rt, target);
            }
            catch (System.Exception e)
            {
                if (m_KeyErrors++ == 0)
                    m_FirstKeyError = e.Message;
                return null;
            }
        }

        private void ScreenCorners(RectTransform rt, Canvas canvas, Vector2[] result)
        {
            rt.GetWorldCorners(m_World);
            Camera cam = CameraFor(canvas);
            for (int i = 0; i < 4; i++)
                result[i] = RectTransformUtility.WorldToScreenPoint(cam, m_World[i]);
        }

        /// <summary>
        /// 부모의 RectMask2D · Mask 영역을 겹친 화면 사각형. 마스크가 없으면 false.
        /// (무한 사각형은 쓰지 않는다 — Rect.MinMaxRect(-∞, …, ∞)는 xMax가 NaN이 된다)
        /// </summary>
        private bool ClipRect(RectTransform rt, Canvas canvas, out Rect clip, out bool approx)
        {
            approx = false;
            clip = default;
            bool any = false;
            for (Transform t = rt.parent; t != null; t = t.parent)
            {
                var rect2D = t.GetComponent<RectMask2D>();
                var mask = t.GetComponent<Mask>();
                bool rectMask = rect2D != null && rect2D.isActiveAndEnabled;
                bool spriteMask = mask != null && mask.isActiveAndEnabled;
                if (rectMask || spriteMask)
                {
                    ScreenCorners((RectTransform)t, canvas, m_ClipCorners);
                    Rect r = Bounds(m_ClipCorners);
                    clip = any ? Intersect(clip, r) : r;
                    any = true;
                    if (spriteMask && !rectMask)
                        approx = true;
                }
                if (t == canvas.rootCanvas.transform)
                    break;
            }
            return any;
        }

        /// <summary>
        /// 화면 좌표로 바꿀 카메라. Overlay는 null. Camera · World Space는 worldCamera, World Space에서 비었으면 Camera.main
        /// (worldCamera는 World Space에서 이벤트용 선택 값이라 흔히 비어 있다).
        /// </summary>
        private static Camera CameraFor(Canvas canvas)
        {
            Canvas root = canvas.rootCanvas;
            if (root.renderMode == RenderMode.ScreenSpaceOverlay)
                return null;
            if (root.worldCamera != null)
                return root.worldCamera;
            return root.renderMode == RenderMode.WorldSpace ? Camera.main : null;
        }

        internal static bool IsGraphicVisible(Graphic graphic)
        {
            if (!graphic.isActiveAndEnabled)
                return false;
            CanvasRenderer cr = graphic.canvasRenderer;
            if (cr == null || cr.cull)
                return false;
            return graphic.color.a * cr.GetInheritedAlpha() > 0.001f;
        }

        private static bool HasVisibleTargetGraphic(Selectable selectable)
        {
            Graphic g = selectable.targetGraphic;
            return g != null && IsGraphicVisible(g);
        }

        internal static string PathKey(RectTransform root, RectTransform rt, out bool indexed)
        {
            indexed = false;
            var parts = new List<string>(8);
            for (Transform t = rt; t != null && t != root.parent; t = t.parent)
            {
                string name = t.name;
                Transform parent = t.parent;
                if (parent != null && t != root)
                {
                    int same = 0, mine = 0;
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        Transform c = parent.GetChild(i);
                        if (c.name != name)
                            continue;
                        if (c == t)
                            mine = same;
                        same++;
                    }
                    if (same > 1)
                    {
                        name += "[" + mine + "]";
                        indexed = true;
                    }
                }
                parts.Add(name);
                if (t == root)
                    break;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        internal static Rect Bounds(Vector2[] corners)
        {
            float xMin = corners[0].x, xMax = corners[0].x, yMin = corners[0].y, yMax = corners[0].y;
            for (int i = 1; i < corners.Length; i++)
            {
                xMin = Mathf.Min(xMin, corners[i].x);
                xMax = Mathf.Max(xMax, corners[i].x);
                yMin = Mathf.Min(yMin, corners[i].y);
                yMax = Mathf.Max(yMax, corners[i].y);
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        internal static Rect Intersect(Rect a, Rect b)
        {
            float xMin = Mathf.Max(a.xMin, b.xMin), yMin = Mathf.Max(a.yMin, b.yMin);
            float xMax = Mathf.Min(a.xMax, b.xMax), yMax = Mathf.Min(a.yMax, b.yMax);
            if (xMax <= xMin || yMax <= yMin)
                return Rect.zero;
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }
    }
}
