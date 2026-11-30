using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace HB.UIResolution.Editor
{
    internal enum ExportScope
    {
        /// <summary>문제만 (기본 — 아트 공유용)</summary>
        Problem,
        ProblemAndUnreviewed,
        All,
    }

    /// <summary>
    /// 확인 결과를 HTML 한 장 + img/ 그림 사본으로 내보낸다. 그림을 base64로 넣지 않는다 (수백 장이면 HTML이 너무 커진다).
    /// 스크립트 · 외부 파일 없이 열리고, 힌트 상자는 CSS 절대 위치로 그린다.
    /// </summary>
    internal static class HtmlExporter
    {
        internal sealed class Entry
        {
            public CaptureResult Result;
            public EffectiveReview Review;
            /// <summary>원본 PNG 경로 (없으면 그림 없이)</summary>
            public string SourcePng;
        }

        internal sealed class Output
        {
            public string Html;
            /// <summary>(원본 경로, img/ 아래 파일 이름)</summary>
            public readonly List<KeyValuePair<string, string>> Copies = new List<KeyValuePair<string, string>>();
            public int Count;
        }

        internal static bool InScope(EffectiveReview r, ExportScope scope)
        {
            switch (scope)
            {
                case ExportScope.Problem: return r.State == ReviewState.Problem;
                case ExportScope.ProblemAndUnreviewed: return r.State == ReviewState.Problem || r.State == ReviewState.Unreviewed;
                default: return r.State == ReviewState.Problem || r.State == ReviewState.Unreviewed || r.State == ReviewState.Ok;
            }
        }

        internal static Output Build(string title, IEnumerable<Entry> entries, ExportScope scope)
        {
            var picked = new List<Entry>();
            foreach (Entry e in entries)
            {
                if (e?.Result != null && InScope(e.Review, scope))
                    picked.Add(e);
            }
            // UI → 언어 → 모드 → 화면 순서
            picked.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Result.targetId, b.Result.targetId);
                if (c == 0) c = string.CompareOrdinal(a.Result.locale ?? string.Empty, b.Result.locale ?? string.Empty);
                if (c == 0) c = string.CompareOrdinal(a.Result.mode, b.Result.mode);
                if (c == 0) c = string.CompareOrdinal(a.Result.itemKey, b.Result.itemKey);
                return c;
            });

            var output = new Output { Count = picked.Count };
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"ko\"><head><meta charset=\"utf-8\">\n<title>").Append(E(title)).Append("</title>\n<style>\n")
              .Append("body{font-family:sans-serif;margin:16px;background:#f4f4f4;color:#222}\n")
              .Append("h1{font-size:20px}h2{font-size:17px;margin-top:28px;border-bottom:1px solid #ccc}\n")
              .Append(".grid{display:flex;flex-wrap:wrap;gap:16px}\n")
              .Append(".card{background:#fff;border:1px solid #ddd;border-radius:6px;padding:8px;width:340px}\n")
              .Append(".shot{position:relative;width:100%;line-height:0;background:#ddd}\n.shot img{width:100%;height:auto}\n")
              .Append(".box{position:absolute;border:2px solid #e53935;box-sizing:border-box}\n")
              .Append(".safe{position:absolute;border:1px dashed #1e88e5;box-sizing:border-box}\n")
              .Append(".st{display:inline-block;padding:1px 6px;border-radius:3px;color:#fff;font-size:12px}\n")
              .Append(".problem{background:#e53935}.unreviewed{background:#757575}.ok{background:#43a047}\n")
              .Append(".meta{font-size:12px;color:#555;margin:4px 0}.memo{white-space:pre-wrap;font-size:13px;margin:4px 0}\n")
              .Append("ul{margin:4px 0 0 18px;padding:0;font-size:12px}.nopng{padding:40px 0;text-align:center;line-height:1.4;color:#777}\n")
              .Append("</style></head><body>\n<h1>").Append(E(title)).Append("</h1>\n<p class=\"meta\">")
              .Append(E(ScopeText(scope))).Append(" · ").Append(picked.Count.ToString(CultureInfo.InvariantCulture)).Append("개</p>\n");

            string currentTarget = null;
            foreach (Entry e in picked)
            {
                CaptureResult r = e.Result;
                if (r.targetId != currentTarget)
                {
                    if (currentTarget != null)
                        sb.Append("</div>\n");
                    currentTarget = r.targetId;
                    sb.Append("<h2>").Append(E(r.targetId)).Append("</h2>\n<div class=\"grid\">\n");
                }
                sb.Append("<div class=\"card\">\n");

                string imgName = null;
                if (!string.IsNullOrEmpty(e.SourcePng) && File.Exists(e.SourcePng))
                {
                    imgName = UniqueName(ResultPaths.FileStem(r.itemKey) + ".png", usedNames);
                    output.Copies.Add(new KeyValuePair<string, string>(e.SourcePng, imgName));
                }
                sb.Append("<div class=\"shot\">");
                if (imgName != null && r.pngWidth > 0 && r.pngHeight > 0)
                {
                    sb.Append("<img src=\"img/").Append(E(imgName)).Append("\" alt=\"\">");
                    if (r.safeAreaCheck == "checked")
                        AppendBox(sb, "safe", r.display.safeArea.x, r.display.safeArea.y, r.display.safeArea.width, r.display.safeArea.height, r.pngWidth, r.pngHeight);
                    foreach (Hint h in Shown(r))
                    {
                        ElementLayout el = FindElement(r, h.elementKey);
                        if (el != null)
                            AppendBox(sb, "box", el.visibleRect.x, el.visibleRect.y, el.visibleRect.width, el.visibleRect.height, r.pngWidth, r.pngHeight);
                    }
                }
                else
                {
                    sb.Append("<div class=\"nopng\">그림 없음</div>");
                }
                sb.Append("</div>\n");

                string stClass = e.Review.State == ReviewState.Problem ? "problem" : e.Review.State == ReviewState.Ok ? "ok" : "unreviewed";
                sb.Append("<div><span class=\"st ").Append(stClass).Append("\">").Append(E(StateText(e.Review))).Append("</span></div>\n");
                sb.Append("<div class=\"meta\">").Append(E(Describe(r))).Append("</div>\n");
                if (!string.IsNullOrEmpty(e.Review.Entry?.memo))
                    sb.Append("<div class=\"memo\">").Append(E(e.Review.Entry.memo)).Append("</div>\n");
                var hints = Shown(r);
                if (hints.Count > 0)
                {
                    sb.Append("<ul>");
                    foreach (Hint h in hints)
                        sb.Append("<li>").Append(E(h.type)).Append(" — ").Append(E(h.elementKey)).Append(string.IsNullOrEmpty(h.detail) ? "" : " (" + E(h.detail) + ")").Append("</li>");
                    sb.Append("</ul>\n");
                }
                sb.Append("</div>\n");
            }
            if (currentTarget != null)
                sb.Append("</div>\n");
            sb.Append("</body></html>\n");
            output.Html = sb.ToString();
            return output;
        }

        /// <summary>폴더에 index.html과 img/를 쓴다. 쓴 개수를 돌려준다.</summary>
        internal static int Export(string folder, string title, IEnumerable<Entry> entries, ExportScope scope, out List<string> warnings)
        {
            warnings = new List<string>();
            Output output = Build(title, entries, scope);
            string img = Path.Combine(folder, "img");
            Directory.CreateDirectory(img);
            foreach (KeyValuePair<string, string> copy in output.Copies)
            {
                try
                {
                    File.Copy(copy.Key, Path.Combine(img, copy.Value), true);
                }
                catch (Exception ex)
                {
                    warnings.Add($"{copy.Key}: {ex.Message}");
                }
            }
            ResultWriter.WriteAtomic(Path.Combine(folder, "index.html"), Encoding.UTF8.GetBytes(output.Html));
            return output.Count;
        }

        internal static string Describe(CaptureResult r)
        {
            string screen = string.IsNullOrEmpty(r.fromPresetId) ? r.presetId : r.fromPresetId + " → " + r.presetId;
            string mode = r.mode == CaptureMode.ResizeWhileOpen ? "② 열고 바꾸기" : "① 바꾸고 열기";
            string locale = string.IsNullOrEmpty(r.locale) ? "" : " · " + r.locale;
            return $"{screen} · {mode}{locale} · {r.display.width}×{r.display.height}";
        }

        internal static string StateText(EffectiveReview r)
        {
            switch (r.State)
            {
                case ReviewState.Ok: return r.ContentChanged ? "OK (내용만 바뀜)" : "OK";
                case ReviewState.Problem: return r.ContentChanged ? "문제 (내용만 바뀜)" : "문제";
                case ReviewState.NoData: return "데이터 없음";
                case ReviewState.Failed: return "실패";
                default:
                    return r.PreviousStatus == ReviewStatus.Ok ? "미확인 (지난번 OK)"
                        : r.PreviousStatus == ReviewStatus.Problem ? "미확인 (지난번 문제)" : "미확인";
            }
        }

        private static string ScopeText(ExportScope scope) =>
            scope == ExportScope.Problem ? "문제만" : scope == ExportScope.ProblemAndUnreviewed ? "문제 + 미확인" : "전체 (확인 대상 — 데이터 없음 · 실패 제외)";

        private static List<Hint> Shown(CaptureResult r)
        {
            var list = new List<Hint>();
            if (r.hints != null)
            {
                foreach (Hint h in r.hints)
                {
                    if (h != null && !h.ignored)
                        list.Add(h);
                }
            }
            return list;
        }

        internal static ElementLayout FindElement(CaptureResult r, string key)
        {
            if (r.elements == null || string.IsNullOrEmpty(key))
                return null;
            foreach (ElementLayout e in r.elements)
            {
                if (e != null && e.key == key)
                    return e;
            }
            return null;
        }

        /// <summary>화면 좌표(왼아래 원점) 사각형을 그림 위 % 상자로.</summary>
        private static void AppendBox(StringBuilder sb, string cls, float x, float y, float w, float h, int pngW, int pngH)
        {
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(w) || float.IsNaN(h) || w <= 0 || h <= 0)
                return;
            float left = Clamp01(x / pngW), right = Clamp01((x + w) / pngW);
            float top = Clamp01((pngH - (y + h)) / pngH), bottom = Clamp01((pngH - y) / pngH);
            if (right <= left || bottom <= top)
                return;
            sb.Append("<div class=\"").Append(cls).Append("\" style=\"left:").Append(P(left)).Append("%;top:").Append(P(top))
              .Append("%;width:").Append(P(right - left)).Append("%;height:").Append(P(bottom - top)).Append("%\"></div>");
        }

        private static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
        private static string P(float v) => (v * 100f).ToString("0.###", CultureInfo.InvariantCulture);

        private static string UniqueName(string name, HashSet<string> used)
        {
            string candidate = name;
            for (int i = 2; !used.Add(candidate); i++)
                candidate = Path.GetFileNameWithoutExtension(name) + "_" + i + Path.GetExtension(name);
            return candidate;
        }

        internal static string E(string s) => WebUtility.HtmlEncode(s ?? string.Empty);
    }
}
