using System;
using System.Linq;
using NUnit.Framework;

namespace HB.Perf.Tests
{
    /// <summary>T3 · T3+ · T4 · T4+: 링 · 중앙값 · 히치 · 1% low · GPU 결측 · 일시정지 시계 · 히치 그룹 청크 (가상 시계, Unity API 없음).</summary>
    public sealed class RecorderLogicTests
    {
        // ---- T3 링 ----

        [TestCase(30)]
        [TestCase(120)]
        [TestCase(240)]
        public void Ring_KeepsTimeWindow_AndWrapsAtCapacity(int fps)
        {
            var rig = new RecorderRig();
            rig.Run(fps, 70);

            var ring = rig.Recorder.Ring;
            Assert.AreEqual(7200, ring.Capacity, "기본 용량 = 60초 × 120fps");
            int expected = Math.Min(ring.Capacity, fps * 70);
            Assert.AreEqual(expected, ring.Count);

            double latest = ring.Latest.ActiveMs;
            int start = ring.FirstIndexAtOrAfter(latest - 60000);
            double covered = (latest - ring.At(start).ActiveMs) / 1000.0;
            if (fps * 60 <= ring.Capacity) Assert.That(covered, Is.EqualTo(60).Within(1.0 / fps + 1e-6), "60초 창이 다 담김");
            else Assert.Less(covered, 59, "예상보다 높은 FPS에서는 60초를 못 담는다 (담긴 초를 기록해야 함)");

            // 감김 뒤에도 순서가 단조 증가
            for (int i = 1; i < ring.Count; i++) Assert.Less(ring.At(i - 1).FrameIndex, ring.At(i).FrameIndex);
        }

        [Test]
        public void Ring_CapacityIsClamped()
        {
            Assert.AreEqual(1800, FrameRing.CapacityFor(10, 30));
            Assert.AreEqual(14400, FrameRing.CapacityFor(120, 240));
            Assert.AreEqual(7200, FrameRing.CapacityFor(60, 120));
        }

        [Test]
        public void FrameLoop_AllocatesNothing_AfterWarmup()
        {
            var rig = new RecorderRig();
            rig.Output.Record = false;
            rig.Run(60, 5); // 워밍업: 묶음 풀 · 정렬 경로

            // GC.GetAllocatedBytesForCurrentThread는 Unity Mono에서 늘 0이라 쓰지 않는다 — Test Framework의 GC.Alloc 제약으로 잰다
            // (Constraints 네임스페이스의 Is는 NUnit Is와 이름이 겹쳐 제약을 직접 만든다 = Is.Not.AllocatingGCMemory())
            Assert.That(() => rig.Run(60, 30),
                new NUnit.Framework.Constraints.NotConstraint(new UnityEngine.TestTools.Constraints.AllocatingGCMemoryConstraint()),
                "프레임 루프(링 · 중앙값 · 1초 버킷 · 큐 비우기) 할당 0");
        }

        [Test]
        public void FirstFrame_HasZeroWallDelta_AndIsExcluded()
        {
            var rig = new RecorderRig();
            var first = rig.Frame(3000); // 세션 시작부터 첫 씬 로드까지 3초 걸린 첫 표본
            Assert.AreEqual(0, first.WallDeltaMs, "앞 프레임이 없으므로 0");
            Assert.IsTrue(first.Has(PerfFrameFlags.AppResumed));
            rig.Run(60, 1.2);
            Assert.Less(rig.Output.Summaries[0].WallMax, 20, "첫 1초 요약에 시작 지연이 들어가지 않음");
        }

        [Test]
        public void Config_ClampsInvalidSettings()
        {
            var settings = HBPerfSettings.CreateDefault();
            try
            {
                settings.HitchPreSeconds = 0;
                settings.HitchMaxChunkSeconds = -1;
                settings.ExpectedMaxFps = 0;
                settings.RingSeconds = -5;
                var config = PerfRecorderConfig.From(settings);
                Assert.Greater(config.ChunkCapacity, 0);
                Assert.DoesNotThrow(() => new RecorderRig(config).Run(60, 3));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void Pause_SubmitsPausedLine_UpToOneExtraBatch()
        {
            var rig = new RecorderRig();
            rig.Run(60, 2);
            int before = rig.Output.BatchCount;
            rig.Output.FakePending = PerfRecorder.MaxQueuedBatches; // 쓰기가 30묶음 밀림
            rig.Pause(1000);
            Assert.AreEqual(before + 1, rig.Output.BatchCount, "일시정지 줄은 한 칸 더 써서 보낸다");
            Assert.IsTrue(rig.Output.Summaries.Last().Paused);

            rig.Run(60, 2);
            int afterResume = rig.Output.BatchCount;
            rig.Output.FakePending = PerfRecorder.MaxQueuedBatches + 1;
            rig.Pause(1000);
            Assert.AreEqual(afterResume, rig.Output.BatchCount, "풀 여유가 없으면 보내지 않고 다음 묶음에 이어 쌓음");
            Assert.DoesNotThrow(() => rig.Recorder.Close(rig.Raw, 0), "종료는 다음 묶음을 빌리지 않아 풀이 차도 보냄");
            Assert.AreEqual(afterResume + 1, rig.Output.BatchCount);
        }

        // ---- T3 히치 판정 ----

        [Test]
        public void Hitch_UnderThirtyFrames_UsesAbsoluteOnly()
        {
            var judge = new HitchJudge(50, 2);
            for (int i = 0; i < 29; i++) Assert.IsFalse(judge.Evaluate(30, PerfFrameFlags.None));
            Assert.IsFalse(judge.HasMedian);
            Assert.IsFalse(judge.Evaluate(50f, PerfFrameFlags.None), "정확히 50ms는 히치 아님 (초과만)");
            Assert.IsTrue(new HitchJudge(50, 2).Evaluate(50.01f, PerfFrameFlags.None));
        }

        [Test]
        public void Hitch_MedianTimesMultiplier_AboveAbsolute()
        {
            var judge = new HitchJudge(50, 2);
            for (int i = 0; i < 60; i++) judge.Evaluate(30, PerfFrameFlags.None);
            Assert.AreEqual(30, judge.Median, 1e-4);
            Assert.AreEqual(60, judge.Threshold, 1e-4);
            Assert.IsFalse(judge.Evaluate(60f, PerfFrameFlags.None), "정확히 기준은 히치 아님");
            Assert.IsTrue(judge.Evaluate(60.01f, PerfFrameFlags.None));
        }

        [Test]
        public void Hitch_SelfCostAndResumedFrames_AreExcluded_SceneLoadingIsNot()
        {
            var rig = new RecorderRig();
            rig.Run(60, 2);

            rig.Recorder.AddPendingFlags(PerfFrameFlags.SelfCostSnapshot);
            var a = rig.Frame(200);
            Assert.IsFalse(a.Has(PerfFrameFlags.Hitch), "SelfCost 프레임은 판정에서 빠짐");

            rig.Pause(5000);
            var b = rig.Frame(200);
            Assert.IsTrue(b.Has(PerfFrameFlags.AppResumed));
            Assert.IsFalse(b.Has(PerfFrameFlags.Hitch), "복귀 첫 프레임은 판정에서 빠짐");

            rig.Recorder.AddPendingFlags(PerfFrameFlags.SceneLoading);
            var c = rig.Frame(200);
            Assert.IsTrue(c.Has(PerfFrameFlags.SceneLoading));
            Assert.IsTrue(c.Has(PerfFrameFlags.Hitch), "씬 로드 프레임은 유예하지 않음");
        }

        [Test]
        public void Hitch_ExcludedFrames_DoNotEnterMedianWindow()
        {
            var judge = new HitchJudge(50, 2);
            for (int i = 0; i < 60; i++) judge.Evaluate(10, PerfFrameFlags.None);
            for (int i = 0; i < 200; i++) judge.Evaluate(500, PerfFrameFlags.SelfCostCensus);
            for (int i = 0; i < 30; i++) judge.Evaluate(10, PerfFrameFlags.None);
            Assert.AreEqual(10, judge.Median, 1e-4);
        }

        // ---- T3 1% low · GPU ----

        [Test]
        public void SecondSummary_OnePercentLow_AndGpuMissing()
        {
            var rig = new RecorderRig();
            // 1초: 59프레임 중 GPU 값이 있는 것은 짝수 번째만, 하나는 100ms
            for (int i = 0; i < 59; i++)
            {
                bool gpu = i % 2 == 0;
                rig.Frame(i == 30 ? 100 : 15, gpu, gpu ? 4f : 0f);
            }
            rig.Run(60, 1.1); // 다음 버킷으로 넘겨 첫 버킷을 닫는다

            var first = rig.Output.Summaries[0];
            Assert.AreEqual(1, SecondBucket.SlowCountFor(first.N), "N ≤ 100이면 k = 1");
            Assert.AreEqual(100, first.P1LowMs, 1e-3);
            Assert.AreEqual(100, first.WallMax, 1e-3);
            Assert.AreEqual(30, first.GpuValidN, "GPU 결측 프레임은 빠짐");
            Assert.AreEqual(4, first.GpuAvg, 1e-4);
            Assert.AreEqual(2, SecondBucket.SlowCountFor(150));
        }

        [Test]
        public void GpuSample_RejectsMissingAndImpossibleValues()
        {
            const double window = 16 * 16.7; // 최근 16프레임 벽시계 합
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(0, window), "0은 결측");
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(-5, window));
            Assert.IsTrue(PerfSessionRuntime.IsGpuSample(12_000_000, window), "12ms");
            Assert.IsTrue(PerfSessionRuntime.IsGpuSample(100_000_000, window), "100ms (실제로 막힌 프레임)도 창 안이면 표본");
            Assert.IsTrue(PerfSessionRuntime.IsGpuSample((long)(window * 1e6), window), "경계는 표본");
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample((long)(window * 1e6) + 1000, window));
            // 기기에서 나온 이상값: long.MaxValue ns, 8.9초 · 706초
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(long.MaxValue, window));
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(8_939_306_000, window));
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(706_827_875_000, window));
        }

        [Test]
        public void GpuWindow_UsesActiveTime_NotBackgroundTime()
        {
            // 16ms 프레임 10개 → 60초 백그라운드 → 16ms 프레임 10개 → 그다음 프레임. 링은 일시정지에도 남는다
            var ring = new FrameRing(64);
            double raw = 0, active = 0;
            for (int i = 0; i < 20; i++)
            {
                if (i == 10) raw += 60_000;
                raw += 16;
                active += 16;
                ring.Add(new FrameSample { RawMs = raw, ActiveMs = active });
            }
            // 창 시작(16프레임 전)은 백그라운드 앞 프레임 — RawMs로 재면 60초가 더해진다
            Assert.AreEqual(16 * 16, PerfSessionRuntime.GpuWindowMs(ring, active + 16), 1e-9, "최근 16프레임의 활성 시간");
            Assert.IsFalse(PerfSessionRuntime.IsGpuSample(8_939_306_000, PerfSessionRuntime.GpuWindowMs(ring, active + 16)),
                "복귀 직후에도 수 초 값은 거름");

            var few = new FrameRing(64);
            few.Add(new FrameSample { RawMs = 16, ActiveMs = 16 });
            Assert.AreEqual(32, PerfSessionRuntime.GpuWindowMs(few, 32), 1e-9, "프레임이 모자라면 세션 시작부터");
        }

        // ---- T3+ 가상 시계: 30초 → 120초 일시정지 → 5초 ----

        [Test]
        public void PauseClock_ExcludesBackgroundTime()
        {
            var rig = new RecorderRig();
            rig.Run(60, 30);
            double pausedAtRaw = rig.Raw;
            rig.Pause(120000);
            var firstBack = rig.Frame(16.667);
            rig.Run(60, 5);

            Assert.Less(firstBack.WallDeltaMs, 20, "복귀 첫 프레임 WallDeltaMs에 일시정지 120초가 없음");
            Assert.That(firstBack.ActiveMs, Is.EqualTo(pausedAtRaw + 16.667).Within(0.01), "ActiveMs는 일시정지를 뺀다");
            Assert.That(firstBack.RawMs, Is.EqualTo(pausedAtRaw + 120000 + 16.667).Within(0.01), "RawMs는 원시 시계");

            foreach (var s in rig.Output.Summaries)
            {
                Assert.Less(s.WallMax, 100, "1초 요약 wallMax에 일시정지가 안 들어감");
                Assert.Less(s.P1LowMs, 100);
            }
            Assert.IsTrue(rig.Output.Summaries.Any(s => s.Paused), "일시정지 때 paused 요약 줄");

            Assert.IsTrue(rig.Recorder.SaveNow("memo", rig.Raw));
            var manual = rig.Output.Snapshots.Single(x => x.Kind == SnapshotKind.Manual);
            Assert.That(manual.Count, Is.EqualTo(35 * 60 + 1).Within(2), "SaveNow에 35초 프레임이 다 들어감");
            Assert.That(manual.CoveredSeconds, Is.EqualTo(35).Within(0.1));

            // 프레임 · 이벤트가 같은 RawMs 축
            var resume = rig.Output.Events.Single(e => e.Kind == PerfEventKind.Resume);
            Assert.That(resume.RawMs, Is.EqualTo(pausedAtRaw + 120000).Within(0.01));
            Assert.AreEqual(120000, resume.Value, 0.01, "재개 이벤트에 일시정지 길이");
        }

        // ---- T4 히치 그룹 · 청크 ----

        /// <summary>0.5초마다 200ms 히치가 seconds초 동안 이어진다 (그 사이는 60fps).</summary>
        private static void RunHitchy(RecorderRig rig, double seconds, double fps = 60)
        {
            double dt = 1000.0 / fps;
            double end = rig.Raw + seconds * 1000;
            double nextHitch = rig.Raw;
            while (rig.Raw < end)
            {
                if (rig.Raw >= nextHitch)
                {
                    rig.Frame(200);
                    nextHitch = rig.Raw + 500;
                }
                else
                {
                    rig.Frame(dt);
                }
            }
        }

        [Test]
        public void ContinuousHitches_SplitInto30sChunks_SameGroup()
        {
            var rig = new RecorderRig();
            rig.Run(60, 10);
            RunHitchy(rig, 70);
            rig.Run(60, 5); // 히치 뒤 3초가 지나 그룹이 닫힘

            var chunks = rig.Output.Snapshots.Where(s => s.Kind == SnapshotKind.HitchChunk).ToList();
            Assert.GreaterOrEqual(chunks.Count, 3, "70초 연속 히치 → 30초 청크 여러 개");
            Assert.IsTrue(chunks.All(c => c.GroupId == chunks[0].GroupId), "같은 groupId로 이어짐");
            for (int i = 0; i < chunks.Count; i++)
            {
                Assert.AreEqual(i, chunks[i].ChunkIndex);
                Assert.AreEqual(i > 0, chunks[i].IsContinued);
                Assert.LessOrEqual((chunks[i].LastActive - chunks[i].FirstActive) / 1000.0, 30.0 + 0.3, "청크 길이 ≤ 30초 (ActiveMs)");
                if (i > 0) Assert.AreEqual(chunks[i - 1].LastFrame + 1, chunks[i].FirstFrame, "청크 사이 프레임이 빠지지 않음");
            }
            Assert.AreEqual(PerfRecorder.EndedByChunkLimit, chunks[0].EndedBy);
            Assert.AreEqual(PerfRecorder.EndedByPostElapsed, chunks[chunks.Count - 1].EndedBy);
            // 첫 히치 프레임은 10초 + 200ms에 끝난다
            Assert.That(chunks[0].FirstActive, Is.EqualTo(10200 - 5000).Within(20), "첫 청크는 앞 5초 포함");
            Assert.IsFalse(rig.Recorder.InHitchGroup);
        }

        [Test]
        public void NoFreeSlot_DropsChunkWithoutWaiting()
        {
            var rig = new RecorderRig();
            rig.Output.ReleaseSnapshots = false; // 쓰기가 칸을 안 돌려줌
            rig.Run(60, 10);
            RunHitchy(rig, 100);

            Assert.AreEqual(PerfRecorder.HitchSlotCount, rig.Output.Held.Count);
            Assert.GreaterOrEqual(rig.Recorder.DroppedHitchChunks, 1);
            Assert.IsTrue(rig.Output.Events.Any(e => e.Kind == PerfEventKind.HitchChunk && e.Text2 == "dropped_no_slot"));

            rig.Output.ReleaseHeld();
            rig.Output.ReleaseSnapshots = true;
            int before = rig.Output.Snapshots.Count;
            rig.Run(60, 5);
            Assert.Greater(rig.Output.Snapshots.Count, before, "칸이 돌아오면 다음 청크를 다시 넘긴다");
        }

        [Test]
        public void PauseAndQuit_FinalizePartialChunk()
        {
            var rig = new RecorderRig();
            rig.Run(60, 10);
            rig.Frame(200);
            rig.Run(60, 1);
            rig.Pause(1000);
            var paused = rig.Output.Snapshots.Single();
            Assert.AreEqual(PerfRecorder.EndedByPause, paused.EndedBy);

            rig.Run(60, 2);
            rig.Frame(200);
            rig.Run(60, 1);
            rig.Recorder.Close(rig.Raw, 0);
            var quit = rig.Output.Snapshots.Last();
            Assert.AreEqual(PerfRecorder.EndedByQuit, quit.EndedBy);
            Assert.AreNotEqual(paused.GroupId, quit.GroupId);
            Assert.IsTrue(rig.Recorder.Closed);
        }

        // ---- T4+ 120 · 240fps, 비기본 설정 ----

        [TestCase(120)]
        [TestCase(240)]
        public void HighFps_NonDefaultSettings_ChunksStayWithinSlotCapacity(int fps)
        {
            var config = new PerfRecorderConfig { HitchPreSeconds = 10, HitchMaxChunkSeconds = 40, ExpectedMaxFps = 120, RingSeconds = 60 };
            var rig = new RecorderRig(config);
            Assert.AreEqual(Math.Min(config.RingCapacity, 50 * 120), rig.Recorder.ChunkCapacity);

            rig.Run(fps, 15);
            Assert.DoesNotThrow(() => RunHitchy(rig, 90, fps));
            rig.Run(fps, 5);

            var chunks = rig.Output.Snapshots.Where(s => s.Kind == SnapshotKind.HitchChunk).ToList();
            Assert.IsNotEmpty(chunks);
            foreach (var c in chunks) Assert.LessOrEqual(c.Count, rig.Recorder.ChunkCapacity, "앞 구간 포함 청크가 칸 용량을 넘지 않음");
            for (int i = 1; i < chunks.Count; i++) Assert.AreEqual(chunks[i - 1].LastFrame + 1, chunks[i].FirstFrame);
        }

        // ---- SaveNow 바쁨 ----

        [Test]
        public void SaveNow_WhileSlotBusy_IsRejected()
        {
            var rig = new RecorderRig();
            rig.Output.ReleaseSnapshots = false;
            rig.Run(60, 3);
            Assert.IsTrue(rig.Recorder.SaveNow("a", rig.Raw));
            Assert.IsFalse(rig.Recorder.SaveNow("b", rig.Raw));
            rig.Run(60, 1.2);
            Assert.IsTrue(rig.Output.Events.Any(e => e.Kind == PerfEventKind.ManualSave && e.Text2 == "rejected_busy" && e.Text == "b"));
            rig.Output.ReleaseHeld();
            Assert.IsTrue(rig.Recorder.SaveNow("c", rig.Raw), "칸이 돌아오면 다시 받음");
        }
    }
}
