using System;
using System.Collections.Generic;
using System.IO;
using HB.UIResolution.Editor;
using NUnit.Framework;
using UnityEngine;

namespace HB.UIResolution.Tests
{
    public sealed class ReviewLogicTests
    {
        private static CaptureResult Result(params ElementLayout[] elements) => new CaptureResult
        {
            runId = "r1",
            itemKey = "open_after_resize|-|Shop|tall",
            targetId = "Shop",
            status = ItemStatus.Captured,
            pngSha256 = "aaa",
            display = new DisplayObservation { width = 1080, height = 2400, safeArea = new Rect(0, 60, 1080, 2280) },
            elements = elements,
            hints = new Hint[0],
        };

        private static ElementLayout El(string key, float x, float y, float w = 100, float h = 50) =>
            new ElementLayout { key = key, visible = true, visibleRect = new Rect(x, y, w, h) };

        [Test]
        public void Fingerprint_IgnoresElementOrder()
        {
            string a = ReviewLogic.Fingerprint(Result(El("A", 0, 0), El("B", 10, 10)));
            string b = ReviewLogic.Fingerprint(Result(El("B", 10, 10), El("A", 0, 0)));
            Assert.That(a, Is.EqualTo(b));
        }

        [Test]
        public void Fingerprint_SubPixelSame_OnePixelDifferent()
        {
            string baseFp = ReviewLogic.Fingerprint(Result(El("A", 10f, 20f)));
            Assert.That(ReviewLogic.Fingerprint(Result(El("A", 10.3f, 19.8f))), Is.EqualTo(baseFp));
            Assert.That(ReviewLogic.Fingerprint(Result(El("A", 11f, 20f))), Is.Not.EqualTo(baseFp));
        }

        [Test]
        public void Fingerprint_HintDetailAndIgnoredHintsDoNotMatter_NewHintDoes()
        {
            CaptureResult r = Result(El("A", 0, 0));
            string none = ReviewLogic.Fingerprint(r);

            r.hints = new[] { new Hint { type = HintType.OffScreen, elementKey = "A", detail = "12px", ignored = true } };
            Assert.That(ReviewLogic.Fingerprint(r), Is.EqualTo(none), "무시된 힌트는 지문에 안 들어간다");

            r.hints[0].ignored = false;
            string withHint = ReviewLogic.Fingerprint(r);
            Assert.That(withHint, Is.Not.EqualTo(none), "무시되지 않은 힌트가 생기면 다르다");

            r.hints[0].detail = "13px";
            Assert.That(ReviewLogic.Fingerprint(r), Is.EqualTo(withHint), "detail 숫자는 무관");
        }

        [Test]
        public void Fingerprint_DisplayAndDeviceMatter()
        {
            CaptureResult r = Result(El("A", 0, 0));
            string fp = ReviewLogic.Fingerprint(r);
            r.display.safeArea = new Rect(0, 80, 1080, 2260);
            Assert.That(ReviewLogic.Fingerprint(r), Is.Not.EqualTo(fp));
            r = Result(El("A", 0, 0));
            r.deviceDefinitionHash = "changed";
            Assert.That(ReviewLogic.Fingerprint(r), Is.Not.EqualTo(fp));
        }

        [Test]
        public void ReapplyIgnoreRules_UsesCurrentRulesNotCaptureTime()
        {
            CaptureResult r = Result(El("A", 0, 0));
            r.hints = new[]
            {
                new Hint { type = HintType.OffScreen, elementKey = "A", ignored = true, ignoreReason = "옛 규칙" },
                new Hint { type = HintType.SafeArea, elementKey = "A" },
            };
            var rules = new List<UIResolutionProfile.IgnoreRule>
            {
                new UIResolutionProfile.IgnoreRule { targetId = "Shop", hintType = HintType.SafeArea, reason = "새 규칙" },
            };
            ReviewLogic.ReapplyIgnoreRules(r, rules);
            Assert.That(r.hints[0].ignored, Is.False, "지금 규칙에 없으면 풀린다");
            Assert.That(r.hints[1].ignored, Is.True);
            Assert.That(r.hints[1].ignoreReason, Is.EqualTo("새 규칙"));
        }

        [Test]
        public void Evaluate_Table()
        {
            CaptureResult r = Result(El("A", 0, 0));
            string fp = ReviewLogic.Fingerprint(r);
            ReviewEntry Entry(string status, string f, string png) => new ReviewEntry { itemKey = r.itemKey, status = status, layoutFingerprint = f, pngSha256 = png };

            Assert.That(ReviewLogic.Evaluate(r, null, fp).State, Is.EqualTo(ReviewState.Unreviewed));

            EffectiveReview ok = ReviewLogic.Evaluate(r, Entry(ReviewStatus.Ok, fp, "aaa"), fp);
            Assert.That(ok.State, Is.EqualTo(ReviewState.Ok));
            Assert.That(ok.ContentChanged, Is.False);

            EffectiveReview okChanged = ReviewLogic.Evaluate(r, Entry(ReviewStatus.Ok, fp, "bbb"), fp);
            Assert.That(okChanged.State, Is.EqualTo(ReviewState.Ok));
            Assert.That(okChanged.ContentChanged, Is.True);

            EffectiveReview okStale = ReviewLogic.Evaluate(r, Entry(ReviewStatus.Ok, "old", "aaa"), fp);
            Assert.That(okStale.State, Is.EqualTo(ReviewState.Unreviewed));
            Assert.That(okStale.PreviousStatus, Is.EqualTo(ReviewStatus.Ok));

            Assert.That(ReviewLogic.Evaluate(r, Entry(ReviewStatus.Problem, fp, "zzz"), fp).State, Is.EqualTo(ReviewState.Problem));

            EffectiveReview problemStale = ReviewLogic.Evaluate(r, Entry(ReviewStatus.Problem, "old", "aaa"), fp);
            Assert.That(problemStale.State, Is.EqualTo(ReviewState.Unreviewed));
            Assert.That(problemStale.PreviousStatus, Is.EqualTo(ReviewStatus.Problem));

            r.status = ItemStatus.NoData;
            Assert.That(ReviewLogic.Evaluate(r, Entry(ReviewStatus.Ok, fp, "aaa"), fp).State, Is.EqualTo(ReviewState.NoData));
            r.status = ItemStatus.Failed;
            Assert.That(ReviewLogic.Evaluate(r, null, fp).State, Is.EqualTo(ReviewState.Failed));
        }
    }

    public sealed class ReviewStoreTests
    {
        private string m_Folder;

        [SetUp]
        public void SetUp()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "HBUIResReview_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Folder))
                Directory.Delete(m_Folder, true);
        }

        private static ReviewEntry E(string key, string status, string memo = "") =>
            new ReviewEntry { itemKey = key, status = status, memo = memo, layoutFingerprint = "fp", pngSha256 = "png" };

        [Test]
        public void FileName_SafeIdsKept_OthersHashed()
        {
            Assert.That(ReviewStore.FileNameFor("Shop_Main-2"), Is.EqualTo("Shop_Main-2.json"));
            string a = ReviewStore.FileNameFor("Shop/Main");
            string b = ReviewStore.FileNameFor("Shop_Main");
            Assert.That(a, Is.Not.EqualTo(b), "바꾼 이름이 다른 id와 겹치지 않는다");
            Assert.That(a, Does.StartWith("Shop_Main_"));
            Assert.That(ReviewStore.FileNameFor(".."), Is.Not.EqualTo("...json"));
            Assert.That(ReviewStore.FileNameFor(""), Does.EndWith(".json"));
        }

        [Test]
        public void SaveLoad_RoundTrip_SortedAndStable()
        {
            ReviewStore.Save(m_Folder, "Shop", new[] { E("b", ReviewStatus.Ok), E("a", ReviewStatus.Problem, "글자 잘림") }, null);
            ReviewFile loaded = ReviewStore.Load(m_Folder, "Shop", out string error);
            Assert.That(error, Is.Null);
            Assert.That(loaded.entries.ConvertAll(x => x.itemKey), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(loaded.Find("a").memo, Is.EqualTo("글자 잘림"));

            string text1 = File.ReadAllText(Path.Combine(m_Folder, "Shop.json"));
            Assert.That(text1, Does.Not.Contain("\r\n"));
            ReviewStore.Save(m_Folder, "Shop", new[] { E("a", ReviewStatus.Problem, "글자 잘림") }, null);
            Assert.That(File.ReadAllText(Path.Combine(m_Folder, "Shop.json")), Is.EqualTo(text1), "같은 내용이면 같은 글");
        }

        [Test]
        public void Save_MergesWithDiskAndRemoves()
        {
            ReviewStore.Save(m_Folder, "Shop", new[] { E("a", ReviewStatus.Ok), E("b", ReviewStatus.Ok) }, null);
            // 다른 사람이 c를 더한 것처럼 디스크에 직접 쓴다
            ReviewFile disk = ReviewStore.Load(m_Folder, "Shop", out _);
            disk.entries.Add(E("c", ReviewStatus.Problem));
            File.WriteAllText(Path.Combine(m_Folder, "Shop.json"), ReviewStore.Serialize(disk));

            ReviewFile merged = ReviewStore.Save(m_Folder, "Shop", new[] { E("a", ReviewStatus.Problem) }, new[] { "b" });
            Assert.That(merged.entries.ConvertAll(x => x.itemKey), Is.EqualTo(new[] { "a", "c" }));
            Assert.That(merged.Find("a").status, Is.EqualTo(ReviewStatus.Problem));

            ReviewStore.Save(m_Folder, "Shop", null, new[] { "a", "c" });
            Assert.That(File.Exists(Path.Combine(m_Folder, "Shop.json")), Is.False, "모두 미확인이면 파일을 지운다");
        }

        [Test]
        public void Load_RefusesUnknownSchemaAndWrongTarget_SaveDoesNotOverwrite()
        {
            string path = Path.Combine(m_Folder, "Shop.json");
            File.WriteAllText(path, "{\"schemaVersion\":99,\"targetId\":\"Shop\",\"entries\":[]}");
            Assert.That(ReviewStore.Load(m_Folder, "Shop", out string error), Is.Null);
            Assert.That(error, Does.Contain("99"));
            Assert.Throws<InvalidOperationException>(() => ReviewStore.Save(m_Folder, "Shop", new[] { E("a", ReviewStatus.Ok) }, null));
            Assert.That(File.ReadAllText(path), Does.Contain("99"), "모르는 형식 파일은 덮지 않는다");

            File.WriteAllText(path, "{\"schemaVersion\":1,\"targetId\":\"Other\",\"entries\":[]}");
            Assert.That(ReviewStore.Load(m_Folder, "Shop", out error), Is.Null);
        }
    }

    public sealed class HtmlExporterTests
    {
        private static HtmlExporter.Entry Entry(string target, ReviewState state, string memo = null, string png = null) => new HtmlExporter.Entry
        {
            Result = new CaptureResult
            {
                itemKey = "open_after_resize|-|" + target + "|tall",
                targetId = target,
                presetId = "tall",
                mode = CaptureMode.OpenAfterResize,
                status = ItemStatus.Captured,
                pngWidth = 100,
                pngHeight = 200,
                elements = new[] { new ElementLayout { key = "Btn", visibleRect = new Rect(10, 20, 30, 40) } },
                hints = new[] { new Hint { type = HintType.OffScreen, elementKey = "Btn" } },
            },
            Review = new EffectiveReview { State = state, Entry = memo == null ? null : new ReviewEntry { memo = memo } },
            SourcePng = png,
        };

        [Test]
        public void Scope_FiltersStates()
        {
            var entries = new[]
            {
                Entry("A", ReviewState.Problem), Entry("B", ReviewState.Unreviewed), Entry("C", ReviewState.Ok),
                Entry("D", ReviewState.NoData), Entry("E", ReviewState.Failed),
            };
            Assert.That(HtmlExporter.Build("t", entries, ExportScope.Problem).Count, Is.EqualTo(1));
            Assert.That(HtmlExporter.Build("t", entries, ExportScope.ProblemAndUnreviewed).Count, Is.EqualTo(2));
            Assert.That(HtmlExporter.Build("t", entries, ExportScope.All).Count, Is.EqualTo(3));
        }

        [Test]
        public void Html_EscapesText()
        {
            var output = HtmlExporter.Build("<b>제목</b>", new[] { Entry("<script>", ReviewState.Problem, "<img src=x onerror=alert(1)>") }, ExportScope.Problem);
            Assert.That(output.Html, Does.Not.Contain("<script>"));
            Assert.That(output.Html, Does.Not.Contain("<img src=x"));
            Assert.That(output.Html, Does.Contain("&lt;script&gt;"));
            Assert.That(output.Html, Does.Not.Contain("<b>제목"));
        }

        [Test]
        public void Images_CopiedOnlyWhenPresent_BoxFlipsY()
        {
            string png = Path.Combine(Path.GetTempPath(), "HBUIResExport_" + Guid.NewGuid().ToString("N") + ".png");
            File.WriteAllBytes(png, new byte[] { 1, 2, 3 });
            try
            {
                var output = HtmlExporter.Build("t", new[] { Entry("A", ReviewState.Problem, null, png), Entry("B", ReviewState.Problem, null, png + ".missing") }, ExportScope.Problem);
                Assert.That(output.Copies.Count, Is.EqualTo(1));
                Assert.That(output.Html, Does.Contain("그림 없음"));
                // y=20, h=40, 높이 200 → 위에서 (200-60)/200 = 70%
                Assert.That(output.Html, Does.Contain("left:10%;top:70%;width:30%;height:20%"));
            }
            finally
            {
                File.Delete(png);
            }
        }
    }
}
