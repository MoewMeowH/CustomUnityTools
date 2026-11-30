using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>레이아웃 지문과 실효 상태 — 파일 · 에디터에 기대지 않는 순수 계산.</summary>
    internal static class ReviewLogic
    {
        /// <summary>
        /// 지금 프로필 무시 규칙으로 힌트를 다시 표시한다. 찍을 때 규칙이 아니라 지금 규칙이 기준이다
        /// (규칙을 더하거나 지워도 다시 찍지 않아도 되게).
        /// </summary>
        internal static void ReapplyIgnoreRules(CaptureResult r, List<UIResolutionProfile.IgnoreRule> rules)
        {
            if (r?.hints == null)
                return;
            foreach (Hint h in r.hints)
            {
                h.ignored = false;
                h.ignoreReason = null;
            }
            HintEvaluator.ApplyIgnoreRules(new List<Hint>(r.hints), r.targetId, rules);
        }

        /// <summary>
        /// 레이아웃 지문: 요소(키 · 보임 · 제외 이유 · 보이는 사각형 1px 반올림) + 화면(크기 · safe area · 기기 정의) + 무시되지 않은 힌트(종류 · 요소).
        /// 힌트 detail은 숫자가 흔들릴 수 있어 넣지 않는다. 무시 규칙은 먼저 <see cref="ReapplyIgnoreRules"/>로 맞춰 둔다.
        /// </summary>
        internal static string Fingerprint(CaptureResult r)
        {
            if (r == null)
                return string.Empty;
            var lines = new List<string>();
            if (r.elements != null)
            {
                foreach (ElementLayout e in r.elements)
                {
                    if (e == null)
                        continue;
                    lines.Add("e|" + e.key + "|" + (e.visible ? "1" : "0") + "|" + (e.excluded ?? string.Empty) + "|" + RectText(e.visibleRect));
                }
            }
            if (r.hints != null)
            {
                foreach (Hint h in r.hints)
                {
                    if (h != null && !h.ignored)
                        lines.Add("h|" + h.type + "|" + (h.elementKey ?? string.Empty));
                }
            }
            lines.Sort(StringComparer.Ordinal);

            var sb = new StringBuilder();
            sb.Append("d|").Append(r.display.width).Append('x').Append(r.display.height)
              .Append('|').Append(RectText(r.display.safeArea))
              .Append('|').Append(r.deviceDefinitionHash ?? string.Empty);
            foreach (string line in lines)
                sb.Append('\n').Append(line);
            return ResultWriter.Sha256(sb.ToString());
        }

        private static string RectText(Rect r) => string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}",
            Round(r.x), Round(r.y), Round(r.width), Round(r.height));

        private static int Round(float v) => float.IsNaN(v) || float.IsInfinity(v) ? int.MinValue : Mathf.RoundToInt(v);

        /// <summary>결과 하나 + 확인 기록 → 실효 상태. 지문은 미리 계산해 넘긴다.</summary>
        internal static EffectiveReview Evaluate(CaptureResult r, ReviewEntry entry, string fingerprint)
        {
            var eff = new EffectiveReview { Entry = entry, Fingerprint = fingerprint };
            if (r == null || r.status == ItemStatus.Failed)
            {
                eff.State = ReviewState.Failed;
                return eff;
            }
            if (r.status == ItemStatus.NoData)
            {
                eff.State = ReviewState.NoData;
                return eff;
            }
            if (entry == null || (entry.status != ReviewStatus.Ok && entry.status != ReviewStatus.Problem))
            {
                eff.State = ReviewState.Unreviewed;
                return eff;
            }
            if (entry.layoutFingerprint != fingerprint)
            {
                eff.State = ReviewState.Unreviewed;
                eff.PreviousStatus = entry.status;
                return eff;
            }
            eff.State = entry.status == ReviewStatus.Ok ? ReviewState.Ok : ReviewState.Problem;
            eff.ContentChanged = !string.Equals(entry.pngSha256 ?? string.Empty, r.pngSha256 ?? string.Empty, StringComparison.Ordinal);
            return eff;
        }

        /// <summary>지금 결과를 보고 사람이 누른 상태로 기록을 만든다.</summary>
        internal static ReviewEntry MakeEntry(CaptureResult r, string fingerprint, string status, string memo, string reviewer, DateTime utcNow) =>
            new ReviewEntry
            {
                itemKey = r.itemKey,
                status = status,
                memo = memo ?? string.Empty,
                reviewer = reviewer ?? string.Empty,
                reviewedAtUtc = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                runId = r.runId,
                layoutFingerprint = fingerprint,
                pngSha256 = r.pngSha256,
            };
    }
}
