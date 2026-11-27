using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 자동 힌트 — 판정이 아니라 사람이 볼 곳을 짚는 표시다. 화면 밖 · safe area · TMP는 캡처 한 장에서, ①·② 차이는 같은 실행의 두 결과에서 계산한다.
    /// 마스크 · 스크롤 밖으로 다 가려진 요소는 화면 밖 · safe area 검사에서 뺀다 (마스크 잘림 자체는 힌트로 만들지 않는다).
    /// </summary>
    internal static class HintEvaluator
    {
        /// <summary>좌표 비교의 부동소수 잡음 한도 (픽셀). 이보다 큰 차이만 "밖" · "다름"으로 본다.</summary>
        internal const float PixelEpsilon = 0.5f;

        internal static List<Hint> Evaluate(List<LayoutCollector.Item> items, in DisplayObservation display, bool checkSafeArea)
        {
            var hints = new List<Hint>();
            Rect screen = new Rect(0, 0, display.width, display.height);
            for (int i = 0; i < items.Count; i++)
            {
                LayoutCollector.Item item = items[i];
                ElementLayout l = item.Layout;

                if (item.Tmp != null && l.visible && string.IsNullOrEmpty(l.excluded))
                    AddTmpHints(item.Tmp, l.key, hints);

                if (!string.IsNullOrEmpty(l.excluded))
                    continue;

                if (l.visible && OutsideBy(l.visibleRect, screen, out string offDetail))
                    hints.Add(new Hint { type = HintType.OffScreen, elementKey = l.key, detail = offDetail });

                if (checkSafeArea && (item.IsSelectable || item.IsText) && OutsideBy(l.visibleRect, display.safeArea, out string safeDetail))
                    hints.Add(new Hint { type = HintType.SafeArea, elementKey = l.key, detail = safeDetail });
            }
            return hints;
        }

        private static void AddTmpHints(TMP_Text tmp, string key, List<Hint> hints)
        {
            // 6000.3 실측: Ellipsis 모드는 isTextOverflowing=false, isTextTruncated=true.
            if (tmp.isTextOverflowing)
                hints.Add(new Hint { type = HintType.TmpOverflow, elementKey = key, detail = tmp.overflowMode.ToString() });
            if (tmp.isTextTruncated)
                hints.Add(new Hint { type = HintType.TmpTruncated, elementKey = key, detail = tmp.overflowMode.ToString() });
            if (tmp.enableAutoSizing && tmp.fontSize <= tmp.fontSizeMin + 0.01f)
                hints.Add(new Hint { type = HintType.TmpMinAutoSize, elementKey = key, detail = $"fontSize {tmp.fontSize} = min {tmp.fontSizeMin}" });
        }

        /// <summary><paramref name="inner"/>가 <paramref name="outer"/> 밖으로 나간 픽셀 (위 · 아래 · 왼 · 오른쪽).</summary>
        internal static bool OutsideBy(Rect inner, Rect outer, out string detail)
        {
            float left = outer.xMin - inner.xMin;
            float right = inner.xMax - outer.xMax;
            float bottom = outer.yMin - inner.yMin;
            float top = inner.yMax - outer.yMax;
            if (left > PixelEpsilon || right > PixelEpsilon || bottom > PixelEpsilon || top > PixelEpsilon)
            {
                detail = $"밖으로 나감 px: 위 {Mathf.Max(0, top):0.#} 아래 {Mathf.Max(0, bottom):0.#} 왼 {Mathf.Max(0, left):0.#} 오른 {Mathf.Max(0, right):0.#}";
                return true;
            }
            detail = null;
            return false;
        }

        /// <summary>
        /// ① 바꾸고 열기와 ② 열고 바꾸기의 같은 요소 꼭짓점 차이. 키가 한쪽에만 있거나 어느 쪽에서든 겹치는 키는 비교하지 않는다.
        /// 원인을 단정하지 않는다 — safe area가 달랐으면 detail에 적는다.
        /// </summary>
        internal static List<Hint> CompareResize(ElementLayout[] opened, ElementLayout[] resized, bool safeAreaDiffers)
        {
            var hints = new List<Hint>();
            Dictionary<string, ElementLayout> a = UniqueByKey(opened);
            Dictionary<string, ElementLayout> b = UniqueByKey(resized);
            foreach (KeyValuePair<string, ElementLayout> pair in a)
            {
                if (!b.TryGetValue(pair.Key, out ElementLayout other) || pair.Value == null || other == null)
                    continue;
                float max = MaxCornerDelta(pair.Value.corners, other.corners);
                if (max > PixelEpsilon)
                {
                    hints.Add(new Hint
                    {
                        type = HintType.ResizeDiff,
                        elementKey = pair.Key,
                        detail = $"꼭짓점 최대 차이 {max:0.#}px" + (safeAreaDiffers ? " (두 시작 화면의 safe area가 다름)" : ""),
                    });
                }
            }
            return hints;
        }

        internal static float MaxCornerDelta(Vector2[] a, Vector2[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return float.PositiveInfinity;
            float max = 0f;
            for (int i = 0; i < a.Length; i++)
                max = Mathf.Max(max, Vector2.Distance(a[i], b[i]));
            return max;
        }

        private static Dictionary<string, ElementLayout> UniqueByKey(ElementLayout[] elements)
        {
            var map = new Dictionary<string, ElementLayout>();
            var dup = new HashSet<string>();
            if (elements == null)
                return map;
            foreach (ElementLayout e in elements)
            {
                if (e == null || string.IsNullOrEmpty(e.key))
                    continue;
                if (!map.TryAdd(e.key, e))
                    dup.Add(e.key);
            }
            foreach (string key in dup)
                map.Remove(key);
            return map;
        }

        /// <summary>프로필 무시 규칙을 표시만 한다 (힌트는 지우지 않는다).</summary>
        internal static void ApplyIgnoreRules(List<Hint> hints, string targetId, List<UIResolutionProfile.IgnoreRule> rules)
        {
            if (rules == null || rules.Count == 0)
                return;
            foreach (Hint hint in hints)
            {
                foreach (UIResolutionProfile.IgnoreRule rule in rules)
                {
                    if (rule == null || rule.targetId != targetId)
                        continue;
                    if (!string.IsNullOrEmpty(rule.hintType) && rule.hintType != hint.type)
                        continue;
                    if (!string.IsNullOrEmpty(rule.elementKey) && rule.elementKey != hint.elementKey)
                        continue;
                    hint.ignored = true;
                    hint.ignoreReason = rule.reason;
                    break;
                }
            }
        }
    }
}
