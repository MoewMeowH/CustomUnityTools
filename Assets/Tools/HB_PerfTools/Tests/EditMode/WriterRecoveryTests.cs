using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using HB.Perf.Editor;
using NUnit.Framework;

namespace HB.Perf.Tests
{
    /// <summary>T6 · T6+ · T6++: 저장 · 복구 (임시 폴더, 실제 쓰기 스레드).</summary>
    public sealed class WriterRecoveryTests
    {
        private string m_Root;

        [SetUp]
        public void SetUp() => m_Root = TempDir.Create("writer");

        [TearDown]
        public void TearDown() => TempDir.Delete(m_Root);

        private sealed class Rig : IDisposable
        {
            public readonly PerfClock Clock = new PerfClock();
            public readonly PerfEventQueue Queue;
            public readonly SessionDiskWriter Writer;
            public readonly PerfRecorder Recorder;
            public double Raw;

            public Rig(string root, string name, long maxStorageBytes = 200L * 1024 * 1024, int maxSessions = 20,
                Func<WriteKind, bool> fail = null, int slowChunkMs = 0, Func<WriteKind, bool> flushFail = null, bool start = true)
            {
                Clock.ManualRawMs = 0;
                Queue = new PerfEventQueue(Clock);
                Writer = new SessionDiskWriter(root, name, "\"schemaVersion\":1,\"sessionId\":\"" + name + "\"", maxSessions, maxStorageBytes, Clock, Queue)
                {
                    FailInjector = fail,
                    FlushFailInjector = flushFail,
                    SlowChunkMs = slowChunkMs
                };
                Recorder = new PerfRecorder(new PerfRecorderConfig(), Writer, Queue, Clock);
                if (start) Writer.Start();
            }

            public void Run(double fps, double seconds)
            {
                int n = (int)Math.Round(fps * seconds);
                for (int i = 0; i < n; i++) Frame(1000.0 / fps);
            }

            public void Frame(double dt)
            {
                Raw += dt;
                Clock.ManualRawMs = Raw;
                var s = new FrameSample { RawMs = Raw, CpuMainMs = (float)dt, ValidMask = 1u << (int)PerfCounter.CpuMain };
                Recorder.OnFrame(ref s);
            }

            public void Stop()
            {
                Recorder.Close(Raw, 0);
                Writer.RequestStop("\"endedAtUtc\":\"test\"");
                Assert.IsTrue(Writer.Join(10000), "쓰기 스레드 종료");
            }

            public void Dispose()
            {
                if (Writer.IsRunning) Stop();
            }
        }

        private static string Dir(string root, string name) => Path.Combine(root, name);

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

        // ---- T6 ----

        [Test]
        public void SaveNow_WritesLast60sWithMemo_WithoutHitch_AndRejectsWhenBusy()
        {
            const string name = "20261122_100000_aaaaaa";
            using (var rig = new Rig(m_Root, name, slowChunkMs: 150))
            {
                rig.Run(60, 70);
                // 가상 70초를 한꺼번에 넣었으므로 쓰기가 따라잡을 때까지 기다린다 (30묶음 넘게 밀리면 설계대로 그 1초 이벤트를 버림)
                Assert.IsTrue(WaitUntil(() => rig.Writer.PendingBatchCount == 0));
                Assert.IsTrue(rig.Recorder.SaveNow("QA: 상점 열 때 끊김", rig.Raw));
                Assert.IsFalse(rig.Recorder.SaveNow("두 번째", rig.Raw), "쓰는 중이면 거절");
                rig.Run(60, 2);
                rig.Stop();
            }

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.AreEqual(1, session.ManualFiles.Count);
            Assert.IsEmpty(session.HitchFiles, "히치 없이 동작");
            var snap = PerfSessionReader.ReadSnapshot(session.ManualFiles[0]);
            Assert.AreEqual("QA: 상점 열 때 끊김", snap.Meta.memo);
            Assert.That(snap.Meta.coveredSec, Is.EqualTo(60).Within(0.1), "링의 최근 60초 전부");
            Assert.AreEqual(snap.Meta.frameCount, snap.Frames.Count);

            Assert.IsTrue(session.Events.Any(e => e.kind == "manual_save" && e.text2 == "rejected_busy" && e.text == "두 번째"));
            Assert.IsTrue(session.Events.Any(e => e.kind == "manual_save" && e.text2 == "accepted"));
            Assert.IsTrue(session.Events.Any(e => e.kind == "manual_save" && e.text2 == "written"), "파일 확정 뒤 written");
            Assert.IsTrue(session.Header.cleanExit);
            Assert.IsFalse(session.IsAbnormalExit);
        }

        [Test]
        public void Reader_DropsTruncatedLastLine_KeepsEarlierRecords()
        {
            const string name = "20261122_100100_bbbbbb";
            using (var rig = new Rig(m_Root, name))
            {
                rig.Run(60, 5.5);
                rig.Stop();
            }
            string summary = Path.Combine(Dir(m_Root, name), SessionSchema.SummaryFile);
            int full = File.ReadAllLines(summary).Length;
            File.AppendAllText(summary, "{\"t\":99,\"n\":60,\"wallAvg\":16.6", new UTF8Encoding(false));

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.AreEqual(full, session.Summaries.Count, "앞 레코드는 모두 읽음");
            Assert.IsTrue(session.Warnings.Any(w => w.Contains("마지막 줄")), "잘린 마지막 줄 경고");
        }

        [Test]
        public void Reader_MiddleCorruption_ReportsTimeRange()
        {
            const string name = "20261122_100200_cccccc";
            using (var rig = new Rig(m_Root, name))
            {
                rig.Run(60, 5.5);
                rig.Stop();
            }
            string summary = Path.Combine(Dir(m_Root, name), SessionSchema.SummaryFile);
            var lines = File.ReadAllLines(summary).ToList();
            lines[2] = "{garbage";
            File.WriteAllLines(summary, lines);

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.AreEqual(lines.Count - 1, session.Summaries.Count);
            Assert.IsTrue(session.Warnings.Any(w => w.Contains("3번째 줄") && w.Contains("앞") && w.Contains("뒤")));
        }

        [TestCase(true, SessionSchema.AbnormalBackgroundEnd)]
        [TestCase(false, SessionSchema.AbnormalForegroundAbnormal)]
        public void LeftoverLock_MarksPreviousSessionAbnormal(bool pausedLast, string expectedKind)
        {
            const string old = "20261122_090000_dddddd";
            string oldDir = Dir(m_Root, old);
            Directory.CreateDirectory(oldDir);
            File.WriteAllText(Path.Combine(oldDir, SessionSchema.LockFile), "");
            File.WriteAllText(Path.Combine(oldDir, SessionSchema.HeaderFile), "{\"schemaVersion\":1,\"cleanExit\":false}\n");
            File.WriteAllText(Path.Combine(oldDir, SessionSchema.SummaryFile),
                "{\"t\":10,\"n\":60,\"paused\":false}\n{\"t\":11.5,\"n\":30,\"paused\":" + (pausedLast ? "true" : "false") + "}\n{\"t\":12,\"n\"");

            const string name = "20261122_100300_eeeeee";
            using (var rig = new Rig(m_Root, name))
            {
                rig.Run(60, 1.5);
                rig.Stop();
            }

            Assert.IsFalse(File.Exists(Path.Combine(oldDir, SessionSchema.LockFile)), "lock을 지움");
            var previous = PerfSessionReader.Read(oldDir);
            Assert.IsTrue(previous.IsAbnormalExit);
            Assert.AreEqual(expectedKind, previous.AbnormalKind);
            Assert.AreEqual(11.5, previous.AbnormalExit.lastFlushT, 1e-9, "마지막 완전한 줄의 t");

            var current = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.AreEqual(old, current.Header.previousSession.id);
            Assert.IsTrue(current.Header.previousSession.abnormalExit);
            Assert.AreEqual("previous_abnormal_exit", current.Events[0].kind, "events 첫 줄");
        }

        [Test]
        public void WriteFailures_DoNotThrow_DisableKindAfterThree_AndReturnSlots()
        {
            const string name = "20261122_100400_ffffff";
            using (var rig = new Rig(m_Root, name, fail: k => k == WriteKind.Manual))
            {
                rig.Run(60, 3);
                for (int i = 0; i < 4; i++)
                {
                    Assert.IsTrue(WaitUntil(() => !rig.Recorder.ManualSlot.InUse), "실패해도 칸이 돌아옴");
                    Assert.DoesNotThrow(() => rig.Recorder.SaveNow("m" + i, rig.Raw));
                    rig.Run(60, 0.2);
                }
                Assert.IsTrue(WaitUntil(() => rig.Writer.IsDisabled(WriteKind.Manual)), "연속 3번 실패 → 그 종류 끔");
                Assert.IsFalse(rig.Writer.IsDisabled(WriteKind.Summary), "다른 종류는 계속");
                rig.Run(60, 1.5);
                rig.Stop();
            }

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.IsEmpty(session.ManualFiles);
            Assert.IsTrue(session.Events.Any(e => e.kind == "write_error" && e.text == "Manual" && e.text2 == "disabled"));
            Assert.IsTrue(session.Events.Any(e => e.kind == "manual_save" && e.text2 == "failed:disabled"));
            Assert.IsNotEmpty(session.Summaries, "저널은 계속");
            Assert.IsTrue(session.HeaderJson.Contains("\"disabledWrites\":[\"Manual\"]"));
        }

        [Test]
        public void Retention_DeletesOldestSessionFolders_ExcludingCurrent()
        {
            for (int i = 0; i < 5; i++)
            {
                string d = Dir(m_Root, "20261121_00000" + i + "_old00" + i);
                Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(d, SessionSchema.HeaderFile), "{\"cleanExit\":true}");
            }
            Directory.CreateDirectory(Dir(m_Root, "not_a_session"));

            const string name = "20261122_100500_gggggg";
            using (var rig = new Rig(m_Root, name, maxSessions: 3))
            {
                rig.Run(60, 1.2);
                rig.Stop();
            }

            var left = Directory.GetDirectories(m_Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "20261121_000003_old003", "20261121_000004_old004", name, "not_a_session" }, left);
        }

        [Test]
        public void FlushFailures_CountAsFailures_AndDisableAfterThree()
        {
            const string name = "20261122_100700_iiiiii";
            using (var rig = new Rig(m_Root, name, flushFail: k => k == WriteKind.Summary))
            {
                // 1초 묶음이 따로따로 도착해야 flush도 따로 일어난다 (한꺼번에 오면 한 번에 flush)
                for (int s = 0; s < 6; s++)
                {
                    rig.Run(60, 1);
                    Thread.Sleep(300);
                }
                Assert.IsTrue(WaitUntil(() => rig.Writer.IsDisabled(WriteKind.Summary)), "버퍼 기록이 성공해도 Flush가 계속 실패하면 끔");
                Assert.IsFalse(rig.Writer.IsDisabled(WriteKind.Events));
                rig.Stop();
            }
            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.IsTrue(session.Events.Any(e => e.kind == "write_error" && e.text == "Summary" && e.text2 == "disabled"));
        }

        [Test]
        public void LiveWriterSession_IsNotMarkedOrDeletedByNewSession()
        {
            const string first = "20261122_100800_jjjjjj";
            const string second = "20261122_100801_kkkkkk";
            var a = new Rig(m_Root, first, maxSessions: 1);
            try
            {
                a.Run(60, 1.2);
                Assert.IsTrue(WaitUntil(() => File.Exists(Path.Combine(Dir(m_Root, first), SessionSchema.HeaderFile))));
                // 앞 세션 쓰기 스레드가 아직 도는 중에 새 세션 시작 (Domain Reload 끈 재진입에서 종료 대기가 시간을 넘긴 경우)
                using (var b = new Rig(m_Root, second, maxSessions: 1))
                {
                    b.Run(60, 1.2);
                    b.Stop();
                }
                Assert.IsTrue(Directory.Exists(Dir(m_Root, first)), "살아 있는 세션 폴더는 보관 정리에서 빠짐");
                Assert.IsTrue(File.Exists(Path.Combine(Dir(m_Root, first), SessionSchema.LockFile)), "살아 있는 세션 lock은 건드리지 않음");
                Assert.IsFalse(File.Exists(Path.Combine(Dir(m_Root, first), SessionSchema.AbnormalExitFile)));
            }
            finally
            {
                a.Dispose();
            }
            Assert.IsTrue(PerfSessionReader.Read(Dir(m_Root, first)).Header.cleanExit);
        }

        [Test]
        public void Stop_WritesHeaderAndRemovesLock_BeforePendingBigFiles()
        {
            const string name = "20261122_100900_llllll";
            var rig = new Rig(m_Root, name, slowChunkMs: 400, start: false);
            rig.Run(60, 61);
            Assert.IsTrue(rig.Recorder.SaveNow("pending at quit", rig.Raw)); // 약 3,600프레임 — 조각 여러 개 × 400ms
            rig.Recorder.Close(rig.Raw, 0);
            rig.Writer.RequestStop("\"endedAtUtc\":\"test\"");
            rig.Writer.Start(); // 큐에 큰 파일이 남은 채 종료 요청이 먼저 와 있는 상태

            string lockPath = Path.Combine(Dir(m_Root, name), SessionSchema.LockFile);
            Assert.IsTrue(WaitUntil(() => !File.Exists(lockPath) && File.Exists(Path.Combine(Dir(m_Root, name), SessionSchema.HeaderFile)), 1000),
                "종료 대기 1초 안에 header · lock을 먼저 처리");
            Assert.IsTrue(rig.Writer.IsRunning, "큰 파일은 그 뒤에 쓰는 중");
            Assert.IsTrue(rig.Writer.Join(20000));
            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.IsTrue(session.Header.cleanExit);
            Assert.AreEqual(1, session.ManualFiles.Count, "남은 큰 파일도 끝까지 씀");
        }

        [Test]
        public void JournalLimit_DropsMarksAndScopes_KeepsSummaryAndBigFiles()
        {
            const string name = "20261122_101000_mmmmmm";
            using (var rig = new Rig(m_Root, name, maxStorageBytes: 40 * 1024))
            {
                for (int s = 0; s < 20; s++)
                {
                    for (int i = 0; i < 300; i++) rig.Queue.Enqueue(false, PerfEventKind.Mark, "mark");
                    rig.Queue.Enqueue(true, PerfEventKind.Scene, "scene" + s);
                    rig.Run(60, 1);
                }
                Assert.IsTrue(rig.Recorder.SaveNow("after journal limit", rig.Raw));
                rig.Run(60, 2);
                Assert.IsTrue(WaitUntil(() => !rig.Recorder.ManualSlot.InUse));
                rig.Stop();
                Assert.IsTrue(rig.Writer.JournalLimitHit);
                Assert.IsFalse(rig.Writer.StorageLimitHit, "저널이 큰 파일 예산을 먹지 않음");
            }

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            Assert.IsTrue(session.Events.Any(e => e.kind == "storage_limit" && e.text == "journal"));
            Assert.IsTrue(session.Events.Any(e => e.kind == "drop_notice" && e.text == "journal_limit"));
            Assert.AreEqual(20, session.Events.Count(e => e.kind == "scene"), "Normal이 아닌 이벤트는 한도 뒤에도 기록");
            Assert.Less(session.Events.Count(e => e.kind == "mark"), 20 * 300, "Mark는 한도 뒤 버림");
            Assert.GreaterOrEqual(session.Summaries.Count, 20, "1초 요약은 계속");
            Assert.AreEqual(1, session.ManualFiles.Count, "큰 파일은 큰 파일 예산으로 판단");
            StringAssert.Contains("\"journalLimitHit\":true", session.HeaderJson);
        }

        // ---- T6+ ----

        [Test]
        public void SlowBigWrites_JournalKeepsFlushing_StorageLimitStopsOnlyBigFiles()
        {
            const string name = "20261122_100600_hhhhhh";
            var lags = new System.Collections.Generic.List<float>();
            using (var rig = new Rig(m_Root, name, maxStorageBytes: 1024 * 1024, slowChunkMs: 120))
            {
                rig.Run(60, 61);
                rig.Recorder.SaveNow("big", rig.Raw); // 약 3,600프레임 → 256KB 조각 여러 개 (이것만으로 한도를 넘음)
                rig.Frame(1000.0 / 60);                // SaveNow 비용 표식이 붙는 프레임
                rig.Frame(250);                        // 히치 → 청크는 한도 뒤라 막힘
                // 실제 시간으로 1초 묶음을 100ms마다 낸다 (가상 1초 = 실제 100ms)
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 4000)
                {
                    rig.Run(60, 1);
                    Thread.Sleep(100);
                }
                rig.Recorder.SaveNow("over limit", rig.Raw);
                rig.Run(60, 2);
                Thread.Sleep(500);
                rig.Run(60, 2);
                rig.Stop();
            }

            var session = PerfSessionReader.Read(Dir(m_Root, name));
            lags.AddRange(session.Summaries.Select(s => s.flushLagMs));
            Assert.Less(lags.Max(), 1000, "큰 파일 쓰기 중에도 저널 flush 간격이 1초 근처 아래 (실제 ms)");
            Assert.IsTrue(session.Events.Any(e => e.kind == "storage_limit"), "현재 세션이 한도를 넘으면 storage_limit");
            Assert.IsTrue(session.Events.Any(e => e.kind == "manual_save" && e.text2 == "failed:storage_limit"));
            double lastT = session.Summaries.Last().t;
            Assert.Greater(lastT, 64, "한도 뒤에도 저널은 계속");
            Assert.IsTrue(session.Header.cleanExit, "header.json 덮어쓰기 교체 성공");
            Assert.IsFalse(File.Exists(Path.Combine(Dir(m_Root, name), SessionSchema.LockFile)));
        }
    }
}
