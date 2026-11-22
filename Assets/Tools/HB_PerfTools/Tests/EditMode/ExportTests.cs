using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HB.Perf.Editor;
using NUnit.Framework;
using UnityEngine;

namespace HB.Perf.Tests
{
    /// <summary>T8 · T8+: 단독 HTML · report.md 내보내기, .rgb → PNG 방향.</summary>
    public sealed class ExportTests
    {
        private const string ScriptBreak = "</script><script>alert(1)</script>";
        private const string ImgTag = "<img src=x onerror=alert(1)>";
        private static readonly string Nasty = ScriptBreak + " " + ImgTag + " a|b `code` & x" + (char)0x2028 + "y" + (char)0x2029 + "z";

        private string m_Root;

        [SetUp]
        public void SetUp() => m_Root = TempDir.Create("export");

        [TearDown]
        public void TearDown() => TempDir.Delete(m_Root);

        /// <summary>JSON 유니코드 이스케이프 글 (소스에 백슬래시-u 표기를 쓰지 않으려고 만든다).</summary>
        private static string U(int code) => "\\" + "u" + code.ToString("x4");

        private SessionFixture NastySession()
        {
            var f = new SessionFixture(m_Root, "20261122_120000_nasty1");
            f.Header(appId: "com.test.app", extra: ",\"note\":" + SessionFixture.Q(ScriptBreak));
            for (int s = 1; s <= 20; s++) f.Second(s * 1000.0, hitchN: s == 6 ? 1 : 0, max: s == 6 ? 120 : 20, dropped: s == 7 ? "{\"mark\":3}" : "{}");
            f.Event("scene", 500, Nasty, "loaded");
            f.Event("hlog", 5600, Nasty, "Error 2026-11-22T00:00:05Z", tid: 1);
            f.Event("mark", 5700, Nasty);
            f.Event("manual_save", 15000, Nasty, "accepted", 1);
            f.Event("manual_save", 15200, Nasty, "written", 1);
            f.Flush();
            f.Hitch(1, 0, 1000, 120, 50, Nasty);
            f.Manual(1, Nasty, 5000, 600, 16.7);
            return f;
        }

        private static string InlineData(string html)
        {
            const string open = "<script type=\"application/json\" id=\"hbperf-data\">";
            int start = html.IndexOf(open, StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0, "데이터 스크립트");
            start += open.Length;
            int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            return html.Substring(start, end - start);
        }

        [Test]
        public void Html_InlineJson_EscapesHtmlUnsafeCharsAsUnicode_NotEntities()
        {
            var f = NastySession();
            var data = PerfSessionReader.Read(f.Dir);
            string html = PerfHtmlExporter.Build(data, PerfSessionStats.Compute(data), out _);
            string json = InlineData(html);

            foreach (char c in new[] { '<', '>', '&', (char)0x2028, (char)0x2029 })
                Assert.AreEqual(-1, json.IndexOf(c), $"인라인 JSON에 U+{(int)c:X4} 원문이 없어야 함");
            foreach (int code in new[] { 0x3c, 0x3e, 0x26, 0x2028, 0x2029 })
                StringAssert.Contains(U(code), json, $"U+{code:X4}는 유니코드 이스케이프");
            StringAssert.DoesNotContain("&lt;", json, "HTML 엔티티가 아님");
            StringAssert.DoesNotContain("&amp;", json);

            StringAssert.Contains(U(0x3c) + "/script" + U(0x3e), json);
            // header.json 원문은 넣지 않는다 (손상 · 조작된 원문이 데이터 블록을 깨뜨리지 않게)
            StringAssert.DoesNotContain("\"note\"", json);
            StringAssert.DoesNotContain("\"header\"", json);

            // 이스케이프를 풀면 원래 글이 그대로
            string decoded = json.Replace(U(0x3c), "<").Replace(U(0x3e), ">").Replace(U(0x26), "&")
                .Replace(U(0x2028), ((char)0x2028).ToString()).Replace(U(0x2029), ((char)0x2029).ToString());
            StringAssert.Contains(ImgTag, decoded);
            StringAssert.Contains(ScriptBreak, decoded);
        }

        [Test]
        public void Html_ScriptsCannotBeBrokenOut_AndJsUsesTextContentOnly()
        {
            var f = NastySession();
            var data = PerfSessionReader.Read(f.Dir);
            string html = PerfHtmlExporter.Build(data, PerfSessionStats.Compute(data), out _);

            Assert.AreEqual(2, Regex.Matches(html, "</script>").Count, "스크립트 태그는 데이터 · 코드 둘만 닫힘");
            Assert.AreEqual(2, Regex.Matches(html, "<script").Count);
            Assert.AreEqual(0, Regex.Matches(html, "<img", RegexOptions.IgnoreCase).Count, "페이지 HTML에 img 태그 원문이 없음 (그림은 JS가 만듦)");
            foreach (string sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function" })
                StringAssert.DoesNotContain(sink, html, sink + " 쓰지 않음");
            StringAssert.Contains("textContent", html);
            StringAssert.Contains("default-src 'none'", html, "외부 요청 막음 (CSP)");
            StringAssert.DoesNotContain("http://", html);
            StringAssert.DoesNotContain("https://", html);
        }

        [Test]
        public void Markdown_EscapesPipesBackticksNewlines_TablesKeepColumns()
        {
            var f = NastySession();
            var data = PerfSessionReader.Read(f.Dir);
            string md = PerfMarkdownExporter.Build(data, PerfSessionStats.Compute(data));

            int columns = -1;
            foreach (string line in md.Split('\n'))
            {
                if (!line.StartsWith("|", StringComparison.Ordinal))
                {
                    columns = -1;
                    continue;
                }
                int pipes = Regex.Matches(line, @"(?<!\\)\|").Count;
                if (columns < 0) columns = pipes;
                else Assert.AreEqual(columns, pipes, "표 줄의 칸 수가 머리와 같음: " + line);
            }
            Assert.AreEqual(-1, md.IndexOf((char)0x2028));
            Assert.AreEqual(-1, md.IndexOf((char)0x2029));
            StringAssert.Contains("a\\|b \\`code\\`", md, "표 안 | · ` 이스케이프");
            StringAssert.Contains("\\<img src=x onerror=alert(1)>", md, "< 앞 백슬래시 — HTML 태그로 읽히지 않음");
            StringAssert.DoesNotContain(ImgTag, md.Replace("\\<img", "#img"));
            StringAssert.Contains("Test\\|Phone", md, "header 문자열도 이스케이프");
        }

        [Test]
        public void Markdown_Cell_EscapesBackslashBeforePipe()
        {
            Assert.AreEqual("a\\\\\\|b", PerfMarkdownExporter.Cell("a\\|b"), "사용자 \\| 가 칸을 나누지 않음");
            Assert.AreEqual("-", PerfMarkdownExporter.Cell(""));
            Assert.AreEqual("x y", PerfMarkdownExporter.Cell("x\r\ny").Replace("  ", " "));
        }

        [Test]
        public void Markdown_Text_EscapesLinkAndImageSyntax()
        {
            Assert.AreEqual("\\!\\[x\\](http://evil/a.png) \\[here\\](http://evil)", PerfMarkdownExporter.Text("![x](http://evil/a.png) [here](http://evil)"),
                "사용자 글이 링크 · 원격 이미지로 렌더되지 않음");
        }

        [Test]
        public void Html_CorruptHeader_DoesNotBreakDataBlock()
        {
            var f = new SessionFixture(m_Root, "20261122_121000_badhdr");
            f.Second(1000);
            f.Event("mark", 500, "x");
            f.Flush();
            System.IO.File.WriteAllText(System.IO.Path.Combine(f.Dir, SessionSchema.HeaderFile), "{} ,\"banners\":[[\"info\",\"ok\"]],\"x\":{");
            var data = PerfSessionReader.Read(f.Dir);
            string json = InlineData(PerfHtmlExporter.Build(data, PerfSessionStats.Compute(data), out _));
            Assert.AreEqual(1, Regex.Matches(json, "\"banners\"").Count, "header 원문이 키를 덮어쓰지 못함");
            StringAssert.Contains("header.json", json, "읽기 경고는 배너로 남음");
        }

        [Test]
        public void Html_SelectEvents_KeepsImportantThenSnapshotRangesThenNewest()
        {
            var events = new System.Collections.Generic.List<PerfEventRecord>();
            for (int i = 0; i < 100; i++) events.Add(new PerfEventRecord { kind = "mark", raw = i * 10, seq = i });
            events.Add(new PerfEventRecord { kind = "scene", raw = 5, seq = 1000 });
            events.Sort((a, b) => a.raw.CompareTo(b.raw));
            var ranges = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<double, double>>
            {
                new System.Collections.Generic.KeyValuePair<double, double>(100, 140) // 마크 10~14
            };
            var r = new PerfHtmlExporter.Result();
            var kept = PerfHtmlExporter.SelectEvents(events, 20, ranges, r);
            Assert.AreEqual(20, kept.Count);
            Assert.IsTrue(kept.Any(e => e.kind == "scene"), "먼저 남길 것");
            Assert.AreEqual(5, kept.Count(e => e.raw >= 100 && e.raw <= 140), "히치 · 수동 저장 구간 안");
            Assert.IsTrue(kept.Any(e => e.raw == 990), "끝쪽(새것)부터");
            Assert.IsFalse(kept.Any(e => e.raw == 0 && e.kind == "mark"), "앞쪽 마크가 먼저 빠짐");
            Assert.AreEqual(0, r.OmittedFromMs);
        }

        [Test]
        public void Html_Notice_WhenBaseDataAloneExceedsBudget()
        {
            var r = new PerfHtmlExporter.Result { BaseBytes = 40L * 1024 * 1024 };
            Assert.IsTrue(r.Notices().Any(n => n.Contains("32MB") && n.Contains("40.0 MB")));
        }

        [Test]
        public void Html_Caps_50Hitches_30kEvents_KeepsImportantAndReportsOmitted()
        {
            var f = new SessionFixture(m_Root, "20261122_130000_caps01");
            f.Header();
            for (int s = 1; s <= 400; s++) f.Second(s * 1000.0, max: 80, hitchN: 1);
            int important = 0;
            for (int i = 0; i < 30000; i++)
            {
                double raw = 1000 + i * 13.0;
                if (i % 30 == 0)
                {
                    f.Event(i % 60 == 0 ? "scene" : "hlog", raw, "important " + i, i % 60 == 0 ? "loaded" : "Error x");
                    important++;
                }
                else f.Event("mark", raw, "m" + i);
            }
            f.Flush();
            var row = new byte[4 * 3];
            for (int g = 1; g <= 50; g++)
            {
                f.Hitch(g, 0, g * 7000.0, 20, 50);
                f.Rgb(g, 4, 4, true, Enumerable.Repeat(row, 4).SelectMany(x => x).ToArray());
            }

            var data = PerfSessionReader.Read(f.Dir);
            Assert.AreEqual(50, data.HitchGroups.Count);
            Assert.AreEqual(30000, data.Events.Count);
            string html = PerfHtmlExporter.Build(data, PerfSessionStats.Compute(data), out var r);

            Assert.AreEqual(30000, r.EventsTotal);
            Assert.AreEqual(PerfHtmlExporter.MaxEvents, r.EventsKept);
            Assert.AreEqual(20000, r.EventsOmitted);
            Assert.IsFalse(double.IsNaN(r.OmittedFromMs));
            Assert.LessOrEqual(r.OmittedFromMs, r.OmittedToMs);
            Assert.AreEqual(50, r.ScreenshotsTotal);
            Assert.AreEqual(PerfHtmlExporter.MaxScreenshots, r.ScreenshotsKept);
            Assert.AreEqual(0, r.HitchFramesOmitted);

            var kept = PerfHtmlExporter.SelectEvents(data.EventsByTime, PerfHtmlExporter.MaxEvents, null, new PerfHtmlExporter.Result());
            Assert.AreEqual(important, kept.Count(e => e.kind != "mark"), "오류 · 씬은 모두 남김");
            for (int i = 1; i < kept.Count; i++) Assert.LessOrEqual(kept[i - 1].raw, kept[i].raw, "남긴 이벤트는 시각 순");

            var notices = r.Notices();
            Assert.IsTrue(notices.Any(n => n.Contains("20,000") || n.Contains("20000")), "이벤트 생략 개수 표시");
            Assert.IsTrue(notices.Any(n => n.Contains("스크린샷 50장 중 20장")), "스크린샷 생략 표시");
            StringAssert.Contains("생략", InlineData(html), "맨 위 배너 데이터에 생략 알림");
            Assert.Less(r.Bytes, PerfHtmlExporter.BudgetBytes);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Rgb_ToPng_RowOrderFollowsHeader(bool uvStartsAtTop)
        {
            // 파일 첫 줄 빨강, 둘째 줄 파랑 (2×2)
            var rows = new byte[] { 255, 0, 0, 255, 0, 0, 0, 0, 255, 0, 0, 255 };
            var img = PerfScreenshotConverter.Parse(SessionFixture.RgbBytes(2, 2, uvStartsAtTop, rows), out string error);
            Assert.IsNotNull(img, error);
            var png = PerfScreenshotConverter.ToPng(img);

            var tex = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                Assert.IsTrue(tex.LoadImage(png));
                Color32 top = tex.GetPixel(0, 1), bottom = tex.GetPixel(0, 0); // Texture2D는 y=0이 아래
                if (uvStartsAtTop)
                {
                    Assert.AreEqual(255, top.r, "uvStartsAtTop=1: 파일 첫 줄이 화면 위 (D3D12 실측)");
                    Assert.AreEqual(255, bottom.b);
                }
                else
                {
                    Assert.AreEqual(255, top.b, "uvStartsAtTop=0: 파일 줄을 아래 → 위로 봄");
                    Assert.AreEqual(255, bottom.r);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void Rgb_BadHeaderOrTruncated_IsRejected()
        {
            var rows = new byte[2 * 2 * 3];
            Assert.IsNull(PerfScreenshotConverter.Parse(SessionFixture.RgbBytes(2, 2, true, rows, magic: 0x12345678), out string e1));
            StringAssert.Contains("magic", e1);
            var bytes = SessionFixture.RgbBytes(2, 2, true, rows);
            Array.Resize(ref bytes, bytes.Length - 1);
            Assert.IsNull(PerfScreenshotConverter.Parse(bytes, out string e2));
            StringAssert.Contains("truncated", e2);
        }

        [Test]
        public void ConvertSession_WritesPngNextToRgb_Once()
        {
            var f = new SessionFixture(m_Root, "20261122_140000_png001");
            f.Header();
            f.Flush();
            string rgb = f.Rgb(3, 2, 2, true, new byte[12]);
            Assert.AreEqual(1, PerfScreenshotConverter.ConvertSession(f.Dir, null));
            Assert.IsTrue(File.Exists(Path.ChangeExtension(rgb, ".png")));
            Assert.AreEqual(0, PerfScreenshotConverter.ConvertSession(f.Dir, null), "이미 있으면 다시 만들지 않음");
        }

        [Test]
        public void Save_WritesFilesIntoSessionFolder_AndAiTextHasBody()
        {
            var f = NastySession();
            var data = PerfSessionReader.Read(f.Dir);
            var stats = PerfSessionStats.Compute(data);
            string md = PerfMarkdownExporter.Save(data, stats);
            string html = PerfHtmlExporter.Save(data, stats, out _);
            Assert.AreEqual(Path.Combine(f.Dir, "report.md"), md);
            Assert.AreEqual(Path.Combine(f.Dir, "report.html"), html);
            string ai = PerfMarkdownExporter.BuildAiClipboardText(data, md);
            StringAssert.Contains("# HB_PerfTools 세션 리포트", ai);
            int begin = ai.IndexOf(PerfMarkdownExporter.ReportBegin, StringComparison.Ordinal);
            int body = ai.IndexOf("# HB_PerfTools 세션 리포트", StringComparison.Ordinal);
            int end = ai.LastIndexOf(PerfMarkdownExporter.ReportEnd, StringComparison.Ordinal);
            Assert.IsTrue(begin >= 0 && begin < body && body < end, "리포트 본문은 경계 표시 안");
            StringAssert.Contains(f.Name, ai);
            StringAssert.DoesNotContain(f.Dir, ai, "로컬 절대 경로를 넣지 않음");
        }
    }
}
