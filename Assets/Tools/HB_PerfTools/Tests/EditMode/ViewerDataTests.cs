using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using HB.Perf.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>2단계 읽기 확장 · 세션 수치 · 보관소 · adb 출력 해석 · adb 프로세스 취소.</summary>
    public sealed class ViewerDataTests
    {
        private static readonly string Nasty = "</script><img src=x onerror=alert(1)> a|b `c` " + (char)0x2028 + "end";

        private string m_Root;

        [SetUp]
        public void SetUp() => m_Root = TempDir.Create("viewer");

        [TearDown]
        public void TearDown() => TempDir.Delete(m_Root);

        private static bool WaitUntil(Func<bool> condition, int timeoutMs = 10000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                Thread.Sleep(10);
            }
            return condition();
        }

        // ---- 키 가변 객체 ----

        [Test]
        public void ReadCounts_ReadsTopLevelObject_IgnoresStringsNestedAndTruncated()
        {
            var counts = PerfJsonScan.ReadCounts("{\"t\":1,\"dropped\":{\"mark\":3,\"writer_lag\":2},\"text\":\"x\"}", "dropped");
            Assert.AreEqual(2, counts.Length);
            Assert.AreEqual("mark", counts[0].Kind);
            Assert.AreEqual(3, counts[0].Count);
            Assert.AreEqual("writer_lag", counts[1].Kind);
            Assert.AreEqual(2, counts[1].Count);

            Assert.IsEmpty(PerfJsonScan.ReadCounts("{\"text\":\"\\\"dropped\\\":{\\\"mark\\\":9}\",\"dropped\":{}}", "dropped"), "문자열 안은 무시");
            Assert.IsEmpty(PerfJsonScan.ReadCounts("{\"o\":{\"dropped\":{\"z\":1}}}", "dropped"), "중첩 객체의 같은 키는 무시");
            Assert.IsEmpty(PerfJsonScan.ReadCounts("{\"dropped\":{\"a\":1", "dropped"), "잘린 줄");
            Assert.IsEmpty(PerfJsonScan.ReadCounts(null, "dropped"));
        }

        // ---- 실제 쓰기 스레드 출력 → 읽기 · 인덱스 · 내보내기 ----

        [Test]
        public void RealWriterSession_IndexesHitchAndManual_AndExportsEscaped()
        {
            const string name = "20261122_150000_e2e001";
            var clock = new PerfClock { ManualRawMs = 0 };
            var queue = new PerfEventQueue(clock);
            var writer = new SessionDiskWriter(m_Root, name, "\"schemaVersion\":1,\"sessionId\":\"" + name + "\"", 20, 200L * 1024 * 1024, clock, queue);
            var recorder = new PerfRecorder(new PerfRecorderConfig(), writer, queue, clock);
            writer.Start();
            double raw = 0;
            void Frame(double dt)
            {
                raw += dt;
                clock.ManualRawMs = raw;
                var s = new FrameSample { RawMs = raw, CpuMainMs = (float)dt, ValidMask = 1u << (int)PerfCounter.CpuMain };
                recorder.OnFrame(ref s);
            }
            void Run(double seconds)
            {
                for (int i = 0; i < (int)(seconds * 60); i++) Frame(1000.0 / 60);
            }

            try
            {
                Run(8);
                recorder.AddEvent(PerfEventKind.Scene, Nasty, "loaded");
                queue.Enqueue(false, PerfEventKind.Mark, Nasty);
                Run(1);
                Frame(200); // 히치
                Run(5);
                Assert.IsTrue(WaitUntil(() => writer.PendingBatchCount == 0));
                Assert.IsTrue(recorder.SaveNow(Nasty, raw));
                Run(2);
                Assert.IsTrue(WaitUntil(() => !recorder.ManualSlot.InUse && writer.PendingBatchCount == 0));
            }
            finally
            {
                recorder.Close(raw, 0);
                writer.RequestStop("\"endedAtUtc\":\"test\"");
                Assert.IsTrue(writer.Join(10000), "쓰기 스레드 종료");
            }

            var data = PerfSessionReader.Read(Path.Combine(m_Root, name));
            Assert.IsEmpty(data.Warnings, string.Join("\n", data.Warnings));
            Assert.AreEqual(1, data.HitchGroups.Count);
            var group = data.HitchGroups[0];
            Assert.IsNotNull(group.Chunks[0].Meta);
            Assert.Less(group.StartMs, group.EndMs);
            var snap = PerfSessionReader.ReadSnapshot(group.Chunks[0].Path);
            Assert.AreEqual(group.Chunks[0].Meta.frameCount, snap.Frames.Count, "첫 줄 메타만 읽은 인덱스와 전체 읽기가 같음");
            Assert.IsTrue(snap.Frames.Any(f => (f.flags & (int)PerfFrameFlags.Hitch) != 0));

            Assert.AreEqual(1, data.ManualSaves.Count);
            Assert.AreEqual(Nasty, data.ManualSaves[0].Meta.memo, "U+2028 · < · | 포함 메모 왕복");

            data.EventRange(group.StartMs, group.EndMs, out int from, out int to);
            Assert.IsTrue(Enumerable.Range(from, to - from).Any(i => data.EventsByTime[i].kind == "mark" && data.EventsByTime[i].text == Nasty), "히치 구간 이벤트를 시간으로 맞춤");

            var stats = PerfSessionStats.Compute(data);
            Assert.Greater(stats.Frames, 900);
            Assert.GreaterOrEqual(stats.WallMaxMs, 199);

            string html = PerfHtmlExporter.Build(data, stats, out var result);
            Assert.AreEqual(1, result.HitchGroups);
            string md = PerfMarkdownExporter.Build(data, stats);
            StringAssert.Contains("a\\|b", md);
            int dataStart = html.IndexOf("id=\"hbperf-data\">", StringComparison.Ordinal);
            string json = html.Substring(dataStart + 17, html.IndexOf("</script>", dataStart, StringComparison.Ordinal) - dataStart - 17);
            Assert.AreEqual(-1, json.IndexOf('<'));
            Assert.AreEqual(-1, json.IndexOf((char)0x2028));
        }

        // ---- 세션 수치 · 범위 ----

        private static PerfSummaryRecord Sec(double endRaw, int n, float max, int gpuValidN = 0, bool paused = false, params PerfCount[] dropped) =>
            new PerfSummaryRecord { endRaw = endRaw, n = n, wallAvg = 10, wallMax = max, gpuAvg = 5, gpuMax = 6, gpuValidN = gpuValidN, paused = paused, dropped = dropped, resident = 100 };

        private static PerfHitchGroup Group(int id, double startMs, double endMs) =>
            new PerfHitchGroup
            {
                GroupId = id,
                Chunks = { new PerfSnapshotEntry { Meta = new PerfSnapshotMetaRecord { meta = true, groupId = id, startMs = startMs, endMs = endMs } } }
            };

        [Test]
        public void GroupMaxWall_OverlappingPreWindow_DoesNotReusePreviousGroupHitch()
        {
            // 1초 요약: 5초에 300ms (그룹 1의 히치), 9초에 120ms (그룹 2의 히치)
            var data = new PerfSessionData();
            for (int s = 1; s <= 14; s++) data.Summaries.Add(Sec(s * 1000.0, 100, s == 5 ? 300f : s == 9 ? 120f : 10f));
            // 그룹 2의 앞 창(4.0 s~)이 그룹 1의 히치(5 s)를 담는다
            data.HitchGroups.Add(Group(1, 0, 8000));
            data.HitchGroups.Add(Group(2, 4000, 12000));

            Assert.AreEqual(300f, PerfSessionStats.GroupMaxWall(data, 0));
            Assert.AreEqual(120f, PerfSessionStats.GroupMaxWall(data, 1));
            Assert.AreEqual(300f, PerfSessionStats.MaxWallInRange(data.Summaries, 4000, 12000), "창 전체 최대는 그대로");
        }

        [Test]
        public void Stats_OnePercentLow_IsMeanOfSlowestSecondMaxima()
        {
            var data = new PerfSessionData();
            for (int s = 1; s <= 10; s++) data.Summaries.Add(Sec(s * 1000.0, 100, s * 10f, gpuValidN: 50));
            data.Summaries.Add(Sec(11000, 0, 0, paused: true));

            var stats = PerfSessionStats.Compute(data);
            Assert.AreEqual(1000, stats.Frames);
            Assert.AreEqual(10, stats.P1LowK, "k = ceil(1000 × 0.01)");
            Assert.AreEqual(55.0, stats.P1LowApproxMs, 1e-6);
            Assert.AreEqual(100.0, stats.WallMaxMs, 1e-6);
            Assert.AreEqual(11, stats.SummaryLines);
            Assert.AreEqual(500, stats.GpuValidFrames);
            Assert.AreEqual(5.0, stats.GpuAvgMs, 1e-6);

            var few = new PerfSessionData();
            few.Summaries.Add(Sec(1000, 60, 30));
            few.Summaries.Add(Sec(2000, 60, 90));
            var fewStats = PerfSessionStats.Compute(few);
            Assert.AreEqual(2, fewStats.P1LowK, "k는 초 수를 넘지 않음");
            Assert.AreEqual(60.0, fewStats.P1LowApproxMs, 1e-6);
        }

        [Test]
        public void PauseIntervals_ComeFromPauseResumeEvents_NotSummaryLines()
        {
            // 런타임처럼: 10초에 일시정지(paused 요약 한 줄), 정지 중엔 요약 없음, 70초에 재개, 다시 90초에 일시정지한 채 끝남
            var data = new PerfSessionData();
            for (int s = 1; s <= 9; s++) data.Summaries.Add(Sec(s * 1000.0, 60, 20));
            data.Summaries.Add(Sec(10000, 30, 20, paused: true));
            for (int s = 71; s <= 89; s++) data.Summaries.Add(Sec(s * 1000.0, 60, 20));
            data.Summaries.Add(Sec(90000, 30, 20, paused: true));
            data.Events.Add(new PerfEventRecord { kind = "pause", raw = 10000, seq = 1 });
            data.Events.Add(new PerfEventRecord { kind = "resume", raw = 70000, seq = 2, value = 60000 });
            data.Events.Add(new PerfEventRecord { kind = "pause", raw = 90000, seq = 3 });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 95000, seq = 4 }); // 정지 뒤 늦게 비워진 이벤트

            var pauses = data.PauseIntervals();
            Assert.AreEqual(2, pauses.Count);
            Assert.AreEqual(10000, pauses[0].Start);
            Assert.AreEqual(70000, pauses[0].End);
            Assert.IsFalse(pauses[0].Open);
            Assert.AreEqual(90000, pauses[1].Start);
            Assert.AreEqual(95000, pauses[1].End, "재개 없으면 마지막으로 알 수 있는 시각까지");
            Assert.IsTrue(pauses[1].Open);

            var stats = PerfSessionStats.Compute(data);
            Assert.AreEqual(95000, stats.DurationMs, 1e-6, "기록 길이는 요약 줄 수가 아니라 RawMs 범위");
            Assert.AreEqual(65000, stats.PausedMs, 1e-6);
            Assert.IsTrue(stats.PauseOpenAtEnd);
            StringAssert.Contains("95.0 s (일시정지 65.0 s", stats.DurationText());
        }

        [Test]
        public void CounterValidity_ShowsUnmeasured()
        {
            var f = new SessionFixture(m_Root, "20261122_160200_cnt001");
            f.Header();
            f.Second(1000);
            f.Flush();
            var data = PerfSessionReader.Read(f.Dir);
            Assert.AreEqual(true, data.CounterValid(PerfCounter.CpuMain));
            Assert.AreEqual(false, data.CounterValid(PerfCounter.Gpu));
            Assert.IsNull(data.CounterValid(PerfCounter.DrawCalls), "헤더에 없는 카운터는 모름");
            Assert.AreEqual("측정 안 됨", PerfSessionStats.IfMeasured(data, PerfCounter.Gpu, "0"));
            Assert.AreEqual("0", PerfSessionStats.IfMeasured(data, PerfCounter.DrawCalls, "0"));
        }

        [Test]
        public void EventRange_AndDroppedInRange_UseRawAxis()
        {
            var data = new PerfSessionData();
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 300, seq = 3 });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 100, seq = 1 });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 200, seq = 2 });
            data.Events.Add(new PerfEventRecord { kind = "scene", raw = 200, seq = 4 });
            data.EventRange(150, 300, out int from, out int to);
            Assert.AreEqual(3, to - from);
            Assert.AreEqual(2, data.EventsByTime[from].seq, "같은 시각은 seq 순");
            Assert.AreEqual(300, data.EventsByTime[to - 1].raw);

            data.Summaries.Add(Sec(2000, 60, 20, dropped: new PerfCount("writer_lag", 4)));
            data.Summaries.Add(Sec(3000, 60, 20));
            var hit = data.DroppedInRange(1200, 1500);
            Assert.AreEqual(4, hit["writer_lag"]);
            Assert.IsEmpty(data.DroppedInRange(2500, 2600));
        }

        [Test]
        public void Reader_DropTotals_AbnormalFlags_FromFixture()
        {
            var clean = new SessionFixture(m_Root, "20261122_160000_clean1");
            clean.Header();
            clean.Second(1000, dropped: "{\"mark\":1}");
            clean.Flush();
            var c = PerfSessionReader.Read(clean.Dir);
            Assert.IsFalse(c.IsAbnormalExit);
            Assert.AreEqual(5, c.DropTotals()["mark"], "정상 종료면 header dropTotals");
            Assert.AreEqual("Vulkan", c.Header.device.graphicsApi);
            Assert.AreEqual(2, c.Header.counters.Length);
            Assert.IsFalse(c.Header.counters[1].valid);

            var crashed = new SessionFixture(m_Root, "20261122_160100_crash1");
            crashed.Header(cleanExit: false);
            crashed.Second(1000, dropped: "{\"mark\":1}");
            crashed.Second(2000, dropped: "{\"mark\":2,\"writer_lag\":7}");
            crashed.Flush();
            File.WriteAllText(Path.Combine(crashed.Dir, SessionSchema.LockFile), "");
            var a = PerfSessionReader.Read(crashed.Dir);
            Assert.IsTrue(a.IsAbnormalExit);
            Assert.IsTrue(a.LockPresent);
            Assert.AreEqual(3, a.DropTotals()["mark"], "비정상이면 1초 요약 합");
            Assert.AreEqual(7, a.DropTotals()["writer_lag"]);
        }

        [Test]
        public void SessionStore_ListsSessionFoldersNewestFirst()
        {
            Directory.CreateDirectory(Path.Combine(m_Root, "20261122_100000_aaaaaa"));
            File.WriteAllText(Path.Combine(m_Root, "20261122_100000_aaaaaa", SessionSchema.HeaderFile), "{}");
            Directory.CreateDirectory(Path.Combine(m_Root, "20261123_100000_bbbbbb"));
            File.WriteAllText(Path.Combine(m_Root, "20261123_100000_bbbbbb", SessionSchema.SummaryFile), "");
            Directory.CreateDirectory(Path.Combine(m_Root, "notes"));
            Directory.CreateDirectory(Path.Combine(m_Root, ".hbperf_pull"));

            var list = PerfSessionStore.ListSessions(m_Root).Select(Path.GetFileName).ToArray();
            CollectionAssert.AreEqual(new[] { "20261123_100000_bbbbbb", "20261122_100000_aaaaaa" }, list);
            Assert.IsEmpty(PerfSessionStore.ListSessions(Path.Combine(m_Root, "missing")));
        }

        // ---- adb ----

        [Test]
        public void Adb_ParsesDevicesPackagesSessions_AndRejectsUnsafeNames()
        {
            string devices = "List of devices attached\r\n* daemon not running; starting now at tcp:5037\r\n* daemon started successfully\r\n" +
                             "R5CT12345\tdevice usb:1-1 product:dm3qksx model:SM_S918N device:dm3q transport_id:1\r\n" +
                             "emulator-5554\tunauthorized transport_id:2\r\n\r\n";
            var list = AdbSessionImporter.ParseDevices(devices);
            Assert.AreEqual(2, list.Count);
            Assert.AreEqual("R5CT12345", list[0].Serial);
            Assert.AreEqual("device", list[0].State);
            Assert.AreEqual("SM_S918N", list[0].Model);
            Assert.AreEqual("unauthorized", list[1].State);

            CollectionAssert.AreEqual(new[] { "com.a.b", "com.a.b.qa" },
                AdbSessionImporter.ParsePackages("package:com.a.b.qa\npackage:com.a.b\npackage:bad;rm\nnot a package\n"));

            CollectionAssert.AreEqual(new[] { "20261123_090000_def456", "20261122_100000_abc123" },
                AdbSessionImporter.ParseSessionList("20261122_100000_abc123\n20261123_090000_def456/\nfoo;rm -rf /\n$(reboot)\nAssets\nLibrary\n..\n\n"));
            Assert.IsFalse(AdbSessionImporter.IsValidSessionName("Assets"), "세션 이름 형식만 받음 (같은 이름 로컬 폴더를 바꿔 넣으므로)");
            Assert.IsFalse(AdbSessionImporter.IsValidSessionName("20261122_100000_ab/../x"));

            Assert.IsTrue(AdbSessionImporter.IsValidAppId("com.company.game"));
            Assert.IsTrue(AdbSessionImporter.IsValidAppId("com.company.game.qa"));
            Assert.IsFalse(AdbSessionImporter.IsValidAppId("com.x;ls"));
            Assert.IsFalse(AdbSessionImporter.IsValidAppId("nodot"));
            Assert.IsFalse(AdbSessionImporter.IsValidAppId("com.x y"));
            Assert.IsFalse(AdbSessionImporter.IsValidFilter("a b"));
            Assert.IsFalse(AdbSessionImporter.IsValidSerial("abc;reboot"));

            string args = AdbSessionImporter.PullArgs("R5CT12345", "com.a.b", "20261122_100000_abc123", @"C:\My Sessions\.hbperf_pull");
            Assert.AreEqual("-s R5CT12345 pull /sdcard/Android/data/com.a.b/files/HBPerf/20261122_100000_abc123 \"C:\\My Sessions\\.hbperf_pull\"", args);
        }

        [Test]
        public void ReplaceSessionFolder_ReplacesOnlySessionFolders_AndKeepsOldOnFailure()
        {
            string root = Path.Combine(m_Root, "import");
            Directory.CreateDirectory(root);
            string pulled = Path.Combine(m_Root, "pulled", "20261122_100000_aaaaaa");
            Directory.CreateDirectory(pulled);
            File.WriteAllText(Path.Combine(pulled, SessionSchema.HeaderFile), "new");

            // 이미 가져온 세션 → 바꿔 넣고 백업은 남기지 않음
            string target = Path.Combine(root, "20261122_100000_aaaaaa");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, SessionSchema.HeaderFile), "old");
            File.WriteAllText(Path.Combine(target, "report.md"), "local");
            Assert.IsTrue(AdbSessionImporter.ReplaceSessionFolder(pulled, target, out string error), error);
            Assert.AreEqual("new", File.ReadAllText(Path.Combine(target, SessionSchema.HeaderFile)));
            Assert.AreEqual(1, Directory.GetDirectories(root).Length, "백업 폴더가 남지 않음");

            // 같은 이름이지만 세션이 아닌 폴더 → 건드리지 않음
            string notSession = Path.Combine(root, "20261122_110000_bbbbbb");
            Directory.CreateDirectory(notSession);
            File.WriteAllText(Path.Combine(notSession, "keep.txt"), "user");
            string pulled2 = Path.Combine(m_Root, "pulled", "20261122_110000_bbbbbb");
            Directory.CreateDirectory(pulled2);
            Assert.IsFalse(AdbSessionImporter.ReplaceSessionFolder(pulled2, notSession, out error));
            StringAssert.Contains("세션 폴더가 아니라", error);
            Assert.IsTrue(File.Exists(Path.Combine(notSession, "keep.txt")));

            // 받은 폴더가 없음 → 기존 세션은 그대로
            Assert.IsFalse(AdbSessionImporter.ReplaceSessionFolder(Path.Combine(m_Root, "pulled", "missing"), target, out error));
            Assert.AreEqual("new", File.ReadAllText(Path.Combine(target, SessionSchema.HeaderFile)));
        }

        private static void PollUntilDone(AdbJob job, int timeoutMs = 15000)
        {
            var sw = Stopwatch.StartNew();
            while (!job.Done && sw.ElapsedMilliseconds < timeoutMs)
            {
                job.Poll();
                Thread.Sleep(20);
            }
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void AdbJob_RunsInBackground_CollectsOutput_AndExplainsFailure()
        {
            var ok = AdbJob.Start("cmd.exe", "/c echo hello", "echo", 15000);
            PollUntilDone(ok);
            Assert.IsTrue(ok.Succeeded, ok.Stderr);
            StringAssert.Contains("hello", ok.Stdout);

            var fail = AdbJob.Start("cmd.exe", "/c echo error: more than one device/emulator 1>&2 & exit /b 1", "fail", 15000);
            PollUntilDone(fail);
            Assert.IsFalse(fail.Succeeded);
            StringAssert.Contains("여럿", AdbSessionImporter.ExplainFailure(fail));

            var missing = AdbJob.Start(Path.Combine(m_Root, "no_such_adb.exe"), "devices", "missing", 1000);
            Assert.IsTrue(missing.Done);
            Assert.IsFalse(missing.Succeeded);
            StringAssert.Contains("adb를 실행하지 못함", AdbSessionImporter.ExplainFailure(missing));
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void AdbJob_Cancel_KillsWithoutWaiting()
        {
            var job = AdbJob.Start("ping.exe", "-n 30 127.0.0.1", "ping", 60000);
            Assert.IsFalse(job.Poll(), "아직 도는 중");
            var sw = Stopwatch.StartNew();
            job.Cancel();
            Assert.Less(sw.ElapsedMilliseconds, 2000, "취소는 기다리지 않음");
            Assert.IsTrue(job.Done);
            Assert.IsTrue(job.Canceled);
            Assert.IsFalse(job.Succeeded);
            Assert.AreEqual("취소함", AdbSessionImporter.ExplainFailure(job));

            var timeout = AdbJob.Start("ping.exe", "-n 30 127.0.0.1", "ping", 300);
            PollUntilDone(timeout, 5000);
            Assert.IsTrue(timeout.TimedOut, "시간 초과면 끝냄");
        }
    }
}
