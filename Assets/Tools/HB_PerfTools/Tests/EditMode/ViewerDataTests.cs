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

        // ---- 1.2.0 전 세션의 GPU 이상값 ----

        [Test]
        public void DropImpossibleGpu_Summaries_DropsOnlyImpossibleSeconds()
        {
            // 상한 = n × wallAvg + 16 × wallMax = 60 × 10 + 16 × 20 = 920
            var ok = Sec(1000, 60, 20, gpuValidN: 50);
            ok.gpuMax = 900;
            var sentinel = Sec(2000, 60, 20, gpuValidN: 60);
            sentinel.gpuAvg = 153722863616f;
            sentinel.gpuMax = 9223372013568f;
            var seconds = Sec(3000, 60, 20, gpuValidN: 53);
            seconds.gpuAvg = 302.283f;
            seconds.gpuMax = 15406.202f;
            var data = new PerfSessionData();
            data.Summaries.AddRange(new[] { ok, sentinel, seconds });

            PerfSessionReader.DropImpossibleGpu(data.Summaries, data.Warnings);
            Assert.AreEqual(50, ok.gpuValidN);
            Assert.AreEqual(0, sentinel.gpuValidN);
            Assert.AreEqual(0, seconds.gpuValidN);
            Assert.AreEqual(0f, seconds.gpuMax);
            Assert.AreEqual(1, data.Warnings.Count);
            StringAssert.Contains("초 2개", data.Warnings[0]);

            var stats = PerfSessionStats.Compute(data);
            Assert.AreEqual(5.0, stats.GpuAvgMs, 1e-6);
            Assert.AreEqual(900.0, stats.GpuMaxMs, 1e-6);
        }

        [Test]
        public void DropImpossibleGpu_Frames_UsesRecentWallWindow()
        {
            const uint gpuBit = 1u << (int)PerfCounter.Gpu;
            var frames = new System.Collections.Generic.List<PerfFrameRecord>();
            for (int i = 0; i < 40; i++) frames.Add(new PerfFrameRecord { f = i, wall = 16, gpu = 12, valid = gpuBit });
            frames[0].gpu = 40;              // 앞 프레임이 없어도 있는 프레임 평균으로 늘려 잡음 (16 × 16 = 256)
            frames[10].gpu = 9223372013568f; // long.MaxValue ns
            frames[20].gpu = 300;            // 최근 16프레임 합 256보다 큼
            frames[30].gpu = 0;
            frames[30].valid = 0;            // 원래 결측은 세지 않음

            var warnings = new System.Collections.Generic.List<string>();
            PerfSessionReader.DropImpossibleGpu(frames, warnings, "0001.ndjson");
            Assert.AreNotEqual(0u, frames[0].valid & gpuBit);
            Assert.AreEqual(0u, frames[10].valid & gpuBit);
            Assert.AreEqual(0f, frames[10].gpu);
            Assert.AreEqual(0u, frames[20].valid & gpuBit);
            Assert.AreNotEqual(0u, frames[21].valid & gpuBit);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("0001.ndjson: GPU 시간이 있을 수 없는 값인 프레임 2개", warnings[0]);

            // 세션 첫 프레임(벽시계 0)이 파일 맨 앞이면 판정할 근거가 없음 — 버리지 않고, 뒤 프레임은 벽시계가 있는 프레임으로 늘려 잡음
            var first = new System.Collections.Generic.List<PerfFrameRecord>
            {
                new PerfFrameRecord { f = 0, wall = 0, gpu = 12, valid = gpuBit },
                new PerfFrameRecord { f = 1, wall = 16, gpu = 200, valid = gpuBit }
            };
            warnings.Clear();
            PerfSessionReader.DropImpossibleGpu(first, warnings, "0002.ndjson");
            Assert.AreNotEqual(0u, first[0].valid & gpuBit);
            Assert.AreNotEqual(0u, first[1].valid & gpuBit, "16 × 16 = 256 안");
            Assert.AreEqual(0, warnings.Count);
        }

        [Test]
        public void GpuFilter_OnlyForSessionsBeforeRecorderFiltered()
        {
            Assert.IsTrue(new PerfSessionData().RecordedBeforeGpuFilter, "헤더 없음");
            Assert.IsTrue(new PerfSessionData { Header = new PerfHeaderRecord { packageVersion = "1.1.0" } }.RecordedBeforeGpuFilter);
            Assert.IsFalse(new PerfSessionData { Header = new PerfHeaderRecord { packageVersion = "1.2.0" } }.RecordedBeforeGpuFilter);
            Assert.IsFalse(new PerfSessionData { Header = new PerfHeaderRecord { packageVersion = "1.10.0" } }.RecordedBeforeGpuFilter);
        }

        // ---- Mark 구간 ----

        /// <summary>패키지의 Tools~/tests/segments_fixture (Python 시험과 같은 자료). 이 소스 파일 자리에서 찾는다.</summary>
        private static string SegmentsFixtureDir([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "") =>
            Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(thisFile))), "Tools~", "tests", "segments_fixture");

        [Test]
        public void Segments_MatchSharedFixture_WithPythonScript()
        {
            string dir = SegmentsFixtureDir();
            Assert.IsTrue(File.Exists(Path.Combine(dir, "expected_rows.tsv")), dir);
            var data = PerfSessionReader.Read(dir);
            var rows = PerfSegmentStats.Rows(data, PerfSegmentStats.Compute(data, 3, ""));
            var expected = File.ReadAllLines(Path.Combine(dir, "expected_rows.tsv")).Where(l => l.Length > 0).Select(l => l.Split('\t')).ToList();
            Assert.AreEqual(expected.Count, rows.Count);
            for (int i = 0; i < rows.Count; i++) CollectionAssert.AreEqual(expected[i], rows[i], "줄 " + i);
        }

        [Test]
        public void Segments_PrefixSkipsOtherMarks_AndWarmupMovesStart()
        {
            var data = new PerfSessionData();
            for (int s = 1; s <= 10; s++) data.Summaries.Add(Sec(s * 1000.0, 60, 20));
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 0, seq = 1, text = "cond_a" });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 0.5, seq = 2, text = "aux" });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 5000, seq = 3, text = "cond_b" });

            var all = PerfSegmentStats.Compute(data, 0, "");
            Assert.AreEqual(new[] { "cond_a", "aux", "cond_b" }, all.Select(g => g.Name).ToArray());
            Assert.AreEqual(0, all[0].Seconds, "같은 순간 다음 mark가 끊은 구간");

            var cond = PerfSegmentStats.Compute(data, 0, "cond_");
            Assert.AreEqual(2, cond.Count);
            Assert.AreEqual(5, cond[0].Seconds, "endRaw 1000~5000");
            Assert.AreEqual(5, cond[1].Seconds, "endRaw 6000~10000 (끝은 마지막 요약)");

            var warm = PerfSegmentStats.Compute(data, 2, "cond_");
            Assert.AreEqual(3, warm[0].Seconds, "시작 2000 → endRaw 3000~5000");
            Assert.AreEqual("0", PerfSegmentStats.Rows(data, all)[0][1]);
            Assert.AreEqual("-", PerfSegmentStats.Rows(data, all)[0][2]);
        }

        [Test]
        public void Segments_LongSummaryLine_StartsBeforeWarmupEnd_AndUnmeasuredCountersAreDash()
        {
            // mark 0, 워밍업 3초: endRaw 4200 줄은 3.4초 로드 프레임을 품어 실제로 4200 − 3500 = 700부터 → 뺀다
            var data = new PerfSessionData();
            var load = Sec(4200, 2, 3400);
            load.wallAvg = 1750;
            data.Summaries.AddRange(new[] { load, Sec(5200, 60, 20), Sec(6200, 60, 20) });
            data.Events.Add(new PerfEventRecord { kind = "mark", raw = 0, seq = 1, text = "a" });
            var g = PerfSegmentStats.Compute(data, 3, "")[0];
            Assert.AreEqual(2, g.Seconds);
            Assert.AreEqual(20.0, g.WallMaxMs, 1e-6);

            data.Header = new PerfHeaderRecord
            {
                counters = new[] { new PerfCounterDefRecord { id = "CpuRender", valid = false }, new PerfCounterDefRecord { id = "DrawCalls", valid = true } }
            };
            var row = PerfSegmentStats.Rows(data, new System.Collections.Generic.List<PerfSegment> { g })[0];
            Assert.AreEqual("-", row[Array.IndexOf(PerfSegmentStats.Head, "CPU 렌더")]);
            Assert.AreNotEqual("-", row[Array.IndexOf(PerfSegmentStats.Head, "드로우")]);
        }

        // ---- CPU 카운터 늦음 ----

        private static System.Collections.Generic.List<PerfFrameRecord> LaggedFrames(int count, int lag, int gapAt = -1)
        {
            const uint cpuTotalBit = 1u << (int)PerfCounter.CpuTotal;
            var walls = new float[count];
            uint x = 12345;
            for (int i = 0; i < count; i++)
            {
                x = x * 1103515245 + 12345;
                walls[i] = 12 + (x >> 16) % 20 + (i % 37 == 0 ? 80 : 0); // 12~31ms + 가끔 히치
            }
            var frames = new System.Collections.Generic.List<PerfFrameRecord>();
            for (int i = 0; i < count; i++)
            {
                if (i == gapAt) continue;
                frames.Add(new PerfFrameRecord { f = 1000 + i, wall = walls[i], cpuTotal = i >= lag ? walls[i - lag] * 0.9f : 10, valid = cpuTotalBit });
            }
            return frames;
        }

        [Test]
        public void CounterLag_FindsShift_OrUnknownWhenUncorrelated()
        {
            Assert.AreEqual(5, PerfCounterLag.Estimate(LaggedFrames(300, 5), out double r));
            Assert.Greater(r, 0.99);
            Assert.AreEqual(0, PerfCounterLag.Estimate(LaggedFrames(300, 0), out _));
            Assert.AreEqual(5, PerfCounterLag.Estimate(LaggedFrames(300, 5, gapAt: 150), out _), "빠진 프레임 앞뒤는 짝짓지 않음");

            var flat = LaggedFrames(300, 5);
            foreach (var f in flat) f.cpuTotal = 10;
            Assert.AreEqual(PerfCounterLag.LowCorrelation, PerfCounterLag.Estimate(flat, out _), "상관이 없으면 모름");
            Assert.AreEqual(PerfCounterLag.TooFewPairs, PerfCounterLag.Estimate(LaggedFrames(20, 5), out _), "짝이 적으면 모름");
        }

        [Test]
        public void CounterLag_SessionTakesMostCommon()
        {
            var files = new[] { LaggedFrames(300, 5), LaggedFrames(300, 4), LaggedFrames(300, 5), LaggedFrames(10, 5) };
            int lag = PerfCounterLag.EstimateSession(files, out double r, out int agree, out int total);
            Assert.AreEqual(5, lag);
            Assert.AreEqual(2, agree);
            Assert.AreEqual(4, total);
            StringAssert.StartsWith("5프레임 (상관 ", PerfCounterLag.Describe(lag, r, agree, total));
            StringAssert.Contains("2/4", PerfCounterLag.Describe(lag, r, agree, total));
            StringAssert.StartsWith("알 수 없음", PerfCounterLag.Describe(-1, 0, 0, 0));

            // 모를 때 이유: 파일이 모두 짧으면 짝 부족, 하나라도 짝이 되면 상관 부족
            var shortOnly = new[] { LaggedFrames(10, 5), LaggedFrames(20, 5) };
            int none = PerfCounterLag.EstimateSession(shortOnly, out r, out agree, out total);
            Assert.AreEqual(PerfCounterLag.TooFewPairs, none);
            StringAssert.Contains("짝이 30개 미만", PerfCounterLag.Describe(none, r, agree, total));
            var flat = LaggedFrames(300, 5);
            foreach (var f in flat) f.cpuTotal = 10;
            int low = PerfCounterLag.EstimateSession(new[] { flat, LaggedFrames(10, 5) }, out r, out agree, out total);
            Assert.AreEqual(PerfCounterLag.LowCorrelation, low);
            StringAssert.Contains("상관이 0.8 미만", PerfCounterLag.Describe(low, r, agree, total));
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
