using System.Collections.Generic;
using System.IO;
using HB.UIResolution.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace HB.UIResolution.Tests
{
    public sealed class DeviceSimulatorBridgeTests
    {
        /// <summary>Unity 버전이 바뀌어 Device Simulator internal 멤버가 없어지면 여기서 실패한다.</summary>
        [Test]
        public void ReflectionTargets_AllFound()
        {
            var missing = DeviceSimulatorBridge.FindMissingMembers();
            Assert.That(missing, Is.Empty, "못 찾은 멤버: " + string.Join(", ", missing));
        }
    }

    public sealed class CapturePlanTests
    {
        private UIResolutionProfile m_Profile;

        [SetUp]
        public void SetUp()
        {
            m_Profile = ScriptableObject.CreateInstance<UIResolutionProfile>();
            m_Profile.presets.Add(new UIResolutionProfile.Preset { id = "tall", width = 1080, height = 2400 });
            m_Profile.presets.Add(new UIResolutionProfile.Preset { id = "square", width = 2076, height = 2152 });
            m_Profile.presets.Add(new UIResolutionProfile.Preset { id = "cover", width = 1080, height = 2424 });
            m_Profile.transitions.Add(new UIResolutionProfile.Transition { id = "fold", fromPresetId = "cover", toPresetId = "square" });
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(m_Profile);

        private static List<UiTarget> Targets(params string[] ids)
        {
            var list = new List<UiTarget>();
            foreach (string id in ids)
                list.Add(new UiTarget(id));
            return list;
        }

        [Test]
        public void NoLocalePlans_AllPresetsThenTransitions_OrderedByScreen()
        {
            var errors = new List<string>();
            CapturePlan plan = CapturePlan.Build(m_Profile, Targets("A", "B"), DriverKind.GameView, false, errors);
            Assert.That(errors, Is.Empty);
            var keys = plan.Items.ConvertAll(i => i.Key);
            Assert.That(keys, Is.EqualTo(new[]
            {
                "open_after_resize|-|A|tall", "open_after_resize|-|B|tall",
                "open_after_resize|-|A|square", "open_after_resize|-|B|square",
                "open_after_resize|-|A|cover", "open_after_resize|-|B|cover",
                "resize_while_open|-|A|cover>square", "resize_while_open|-|B|cover>square",
            }));
            Assert.That(plan.Items[6].BaselineKey, Is.EqualTo("open_after_resize|-|A|square"));
        }

        [Test]
        public void LocalePlan_TransitionWithoutTargetPreset_AddsBaseline()
        {
            m_Profile.localePlans.Add(new UIResolutionProfile.LocalePlan { localeId = "en", presetIds = new List<string> { "tall" }, transitionIds = new List<string> { "fold" } });
            var errors = new List<string>();
            CapturePlan plan = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors);
            Assert.That(errors, Is.Empty);
            Assert.That(plan.Items.ConvertAll(i => i.Key), Is.EqualTo(new[]
            {
                "open_after_resize|en|A|tall", "open_after_resize|en|A|square", "resize_while_open|en|A|cover>square",
            }));
            Assert.That(plan.Items[1].AddedAsBaseline, Is.True);
            Assert.That(plan.Items[0].AddedAsBaseline, Is.False);
        }

        [Test]
        public void InputHash_ChangesWhenPresetSizeChanges_KeyStays()
        {
            var errors = new List<string>();
            CapturePlan a = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors);
            m_Profile.presets[0].height = 2340;
            CapturePlan b = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors);
            Assert.That(b.Items[0].Key, Is.EqualTo(a.Items[0].Key));
            Assert.That(b.Items[0].InputHash, Is.Not.EqualTo(a.Items[0].InputHash));
            Assert.That(b.Items[1].InputHash, Is.EqualTo(a.Items[1].InputHash));
            Assert.That(b.PlanHash, Is.Not.EqualTo(a.PlanHash));
        }

        [Test]
        public void Landscape_UnknownTarget_SimulatorWithoutDevice_AreErrors()
        {
            m_Profile.presets[0].width = 2400;
            m_Profile.presets[0].height = 1080;
            m_Profile.targetIds.Add("Missing");
            var errors = new List<string>();
            Assert.That(CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors), Is.Null);
            Assert.That(errors, Has.Some.Contains("가로"));
            Assert.That(errors, Has.Some.Contains("Missing"));

            errors.Clear();
            m_Profile.presets[0].width = 1080;
            m_Profile.presets[0].height = 2400;
            m_Profile.targetIds.Clear();
            Assert.That(CapturePlan.Build(m_Profile, Targets("A"), DriverKind.DeviceSimulator, false, errors), Is.Null);
            Assert.That(errors, Has.Some.Contains(".device"));
        }

        [Test]
        public void RatioSweep_OnlyGameView()
        {
            m_Profile.ratioSweepSizes.Add(new Vector2Int(1080, 1440));
            m_Profile.ratioSweepSizes.Add(new Vector2Int(1080, 1080));
            var errors = new List<string>();
            CapturePlan plan = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, true, errors);
            Assert.That(errors, Is.Empty);
            Assert.That(plan.Items.ConvertAll(i => i.To.PresetId), Is.EqualTo(new[] { "sweep_1080x1440", "sweep_1080x1080" }));
            Assert.That(CapturePlan.Build(m_Profile, Targets("A"), DriverKind.DeviceSimulator, true, errors), Is.Null);
        }

        [Test]
        public void HookType_ChangesInputHash()
        {
            var errors = new List<string>();
            CapturePlan a = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors, "HookA");
            CapturePlan b = CapturePlan.Build(m_Profile, Targets("A"), DriverKind.GameView, false, errors, "HookB");
            Assert.That(b.Items[0].Key, Is.EqualTo(a.Items[0].Key));
            Assert.That(b.Items[0].InputHash, Is.Not.EqualTo(a.Items[0].InputHash));
        }

        [Test]
        public void DuplicateHookTargetIds_AreErrors()
        {
            var errors = new List<string>();
            Assert.That(CapturePlan.Build(m_Profile, Targets("A", "A"), DriverKind.GameView, false, errors), Is.Null);
            Assert.That(errors, Has.Some.Contains("겹친다"));
        }
    }

    public sealed class HintEvaluatorTests
    {
        private static ElementLayout El(string key, float x, float y) => new ElementLayout
        {
            key = key,
            corners = new[] { new Vector2(x, y), new Vector2(x, y + 10), new Vector2(x + 10, y + 10), new Vector2(x + 10, y) },
        };

        [Test]
        public void OutsideBy_IgnoresSubPixelNoise()
        {
            var screen = new Rect(0, 0, 100, 200);
            Assert.That(HintEvaluator.OutsideBy(new Rect(-0.4f, 0, 10, 10), screen, out _), Is.False);
            Assert.That(HintEvaluator.OutsideBy(new Rect(-3f, 0, 10, 10), screen, out string d), Is.True);
            StringAssert.Contains("왼 3", d);
        }

        [Test]
        public void CompareResize_SkipsDuplicateAndMissingKeys()
        {
            ElementLayout[] opened = { El("a", 0, 0), El("dup", 0, 0), El("dup", 5, 5), El("only", 0, 0) };
            ElementLayout[] resized = { El("a", 4, 0), El("dup", 50, 50) };
            List<Hint> hints = HintEvaluator.CompareResize(opened, resized, safeAreaDiffers: true);
            Assert.That(hints.Count, Is.EqualTo(1));
            Assert.That(hints[0].elementKey, Is.EqualTo("a"));
            StringAssert.Contains("safe area", hints[0].detail);
            Assert.That(HintEvaluator.CompareResize(opened, new[] { El("a", 0.2f, 0) }, false), Is.Empty);
        }

        [Test]
        public void IgnoreRules_MarkButKeep()
        {
            var hints = new List<Hint>
            {
                new Hint { type = HintType.OffScreen, elementKey = "x" },
                new Hint { type = HintType.SafeArea, elementKey = "x" },
                new Hint { type = HintType.OffScreen, elementKey = "y" },
            };
            var rules = new List<UIResolutionProfile.IgnoreRule>
            {
                new UIResolutionProfile.IgnoreRule { targetId = "T", elementKey = "x", hintType = HintType.OffScreen, reason = "의도" },
                new UIResolutionProfile.IgnoreRule { targetId = "Other", hintType = HintType.OffScreen },
            };
            HintEvaluator.ApplyIgnoreRules(hints, "T", rules);
            Assert.That(hints.ConvertAll(h => h.ignored), Is.EqualTo(new[] { true, false, false }));
            Assert.That(hints[0].ignoreReason, Is.EqualTo("의도"));
        }

        [Test]
        public void PathKey_IndexesOnlyDuplicateSiblingNames()
        {
            var root = new GameObject("Root", typeof(RectTransform));
            try
            {
                var list = new GameObject("List", typeof(RectTransform));
                list.transform.SetParent(root.transform, false);
                var a = new GameObject("Slot", typeof(RectTransform));
                var b = new GameObject("Slot", typeof(RectTransform));
                var c = new GameObject("Title", typeof(RectTransform));
                a.transform.SetParent(list.transform, false);
                b.transform.SetParent(list.transform, false);
                c.transform.SetParent(list.transform, false);
                var rootRt = (RectTransform)root.transform;
                Assert.That(LayoutCollector.PathKey(rootRt, (RectTransform)b.transform, out bool indexed), Is.EqualTo("Root/List/Slot[1]"));
                Assert.That(indexed, Is.True);
                Assert.That(LayoutCollector.PathKey(rootRt, (RectTransform)c.transform, out indexed), Is.EqualTo("Root/List/Title"));
                Assert.That(indexed, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }

    public sealed class ResultWriterTests
    {
        private string m_Dir;
        private string m_Items;
        private string m_Shots;

        [SetUp]
        public void SetUp()
        {
            m_Dir = Path.Combine(Path.GetTempPath(), "hb_uires_" + System.Guid.NewGuid().ToString("N"));
            m_Items = Path.Combine(m_Dir, "items");
            m_Shots = Path.Combine(m_Dir, "shots");
            Directory.CreateDirectory(m_Dir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Dir))
                Directory.Delete(m_Dir, true);
        }

        private void WriteAll(params ResultWriter.Job[] jobs)
        {
            var writer = new ResultWriter(m_Dir, m_Items, m_Shots, maxPending: 8, retries: 0);
            foreach (ResultWriter.Job j in jobs)
                writer.Enqueue(j);
            Assert.That(writer.Drain(10000), Is.True);
            while (writer.TryDequeue(out ResultWriter.Outcome o))
                Assert.That(o.Error, Is.Null, o.Error?.ToString());
        }

        private static ResultWriter.Job Png(string key, string hash)
        {
            var pixels = new byte[4 * 4 * 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)i;
            return new ResultWriter.Job
            {
                Result = new CaptureResult { itemKey = key, inputHash = hash, status = ItemStatus.Captured },
                Pixels = pixels, Width = 4, Height = 4, Format = GraphicsFormat.R8G8B8A8_UNorm,
            };
        }

        private static ResultWriter.Job Plain(string key, string hash, string status) =>
            new ResultWriter.Job { Result = new CaptureResult { itemKey = key, inputHash = hash, status = status } };

        private static readonly string[] k_All = { "k|cap", "k|nodata", "k|fail" };

        [Test]
        public void WriterAppendsCheckpoint_FailedNotDone_CorruptPngRejected()
        {
            WriteAll(Png("k|cap", "h1"), Plain("k|nodata", "h2", ItemStatus.NoData), Plain("k|fail", "h3", ItemStatus.Failed));

            var rejected = new List<string>();
            Dictionary<string, string> done = Checkpoint.LoadVerified(m_Dir, m_Items, m_Shots, k_All, rejected);
            Assert.That(done.Keys, Is.EquivalentTo(new[] { "k|cap", "k|nodata" }));
            Assert.That(done["k|cap"], Is.EqualTo("h1"));
            Assert.That(rejected, Is.Empty);
            Assert.That(Directory.GetFiles(m_Shots, "*.tmp"), Is.Empty);

            File.WriteAllBytes(Directory.GetFiles(m_Shots, "*.png")[0], new byte[] { 1, 2, 3 });
            done = Checkpoint.LoadVerified(m_Dir, m_Items, m_Shots, k_All, rejected);
            Assert.That(done.Keys, Is.EquivalentTo(new[] { "k|nodata" }));
            Assert.That(rejected, Has.Some.Contains("k|cap"));
        }

        [Test]
        public void LaterFailure_CancelsEarlierSuccess_AndOnlyPlanKeysCount()
        {
            WriteAll(Plain("k|nodata", "h2", ItemStatus.NoData), Plain("k|other", "h9", ItemStatus.NoData));
            WriteAll(Plain("k|nodata", "h2", ItemStatus.Failed));
            Dictionary<string, string> done = Checkpoint.LoadVerified(m_Dir, m_Items, m_Shots, k_All, null);
            Assert.That(done, Is.Empty, "뒤의 실패가 앞의 완료를 지우고, 계획에 없는 키는 보지 않는다");
        }

        [Test]
        public void TamperedJson_IsRejected()
        {
            WriteAll(Plain("k|nodata", "h2", ItemStatus.NoData));
            string json = Directory.GetFiles(m_Items, "*.json")[0];
            File.WriteAllText(json, File.ReadAllText(json).Replace("\"h2\"", "\"other\""));
            var rejected = new List<string>();
            Assert.That(Checkpoint.LoadVerified(m_Dir, m_Items, m_Shots, k_All, rejected), Is.Empty);
            Assert.That(rejected, Has.Some.Contains("JSON"));
        }

        [Test]
        public void Busy_WhileWriterAlive_FreeAfterDrain()
        {
            var writer = new ResultWriter(m_Dir, m_Items, m_Shots, maxPending: 1, retries: 0);
            Assert.That(writer.CanAccept, Is.True);
            Assert.That(ResultWriter.IsBusy(m_Dir, Path.Combine(m_Dir, "elsewhere")), Is.True);
            Assert.That(writer.Drain(5000), Is.True);
            Assert.That(writer.CanAccept, Is.False, "Drain 뒤에는 새 작업을 받지 않는다");
            Assert.That(ResultWriter.IsBusy(m_Dir, Path.Combine(m_Dir, "elsewhere")), Is.False);
        }

        [Test]
        public void FileStem_IsSafeAndStable()
        {
            string a = ResultPaths.FileStem("open_after_resize|ko|Mail/Popup:1|cover>inner");
            Assert.That(a, Does.Not.Contain("|").And.Not.Contain("/").And.Not.Contain(":").And.Not.Contain(">"));
            Assert.That(a, Is.EqualTo(ResultPaths.FileStem("open_after_resize|ko|Mail/Popup:1|cover>inner")));
            Assert.That(a, Is.Not.EqualTo(ResultPaths.FileStem("open_after_resize|ko|Mail/Popup:1|cover>inneR")));
        }

        [Test]
        public void DeviceFile_ReadsScreensAndPortraitSafeArea_WithoutSimulator()
        {
            string path = Path.Combine(m_Dir, "x.device");
            File.WriteAllText(path, "{\"friendlyName\":\"X\",\"screens\":[" +
                "{\"width\":1080,\"height\":2424,\"orientations\":[{\"orientation\":3,\"safeArea\":{\"x\":1,\"y\":2,\"width\":3,\"height\":4}}," +
                "{\"orientation\":1,\"safeArea\":{\"serializedVersion\":\"2\",\"x\":0,\"y\":59,\"width\":1080,\"height\":2213}}]}," +
                "{\"width\":2076,\"height\":2152}]}");
            Assert.That(DeviceFile.TryRead(path, out string name, out SimulatorScreenInfo[] screens, out string error), Is.True, error);
            Assert.That(name, Is.EqualTo("X"));
            Assert.That(screens.Length, Is.EqualTo(2));
            Assert.That(screens[0].HasPortraitSafeArea, Is.True);
            Assert.That(screens[0].PortraitSafeArea, Is.EqualTo(new Rect(0, 59, 1080, 2213)));
            Assert.That(screens[1].HasPortraitSafeArea, Is.False);
            Assert.That(screens[1].Width, Is.EqualTo(2076));
        }
    }
}
