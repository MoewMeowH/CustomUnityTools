using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using HB.Perf.Editor;
using NUnit.Framework;

namespace HB.Perf.Tests
{
    /// <summary>3단계: 인구 조사(T9 논리 · T9+) · 기기 신호 폴링 · 파일 왕복 · 비교 · 내보내기.</summary>
    public sealed class CensusSignalTests
    {
        private string m_Root;

        [SetUp]
        public void SetUp() => m_Root = TempDir.Create("census");

        [TearDown]
        public void TearDown() => TempDir.Delete(m_Root);

        private sealed class FakeCensusOutput : ICensusOutput
        {
            public readonly List<CensusResult> Received = new List<CensusResult>();
            // 칸을 바로 돌려주면 내용이 지워지므로 받을 때 값을 떠 둔다
            public readonly List<(string label, string trigger, double delay)> Seen = new List<(string, string, double)>();
            public bool Hold;

            public void SubmitCensus(CensusResult result)
            {
                Received.Add(result);
                Seen.Add((result.Label, result.Trigger, result.DelaySeconds));
                if (!Hold) result.Release();
            }
        }

        private static HBPerfSettings Settings(Action<HBPerfSettings> edit = null)
        {
            var s = HBPerfSettings.CreateDefault();
            edit?.Invoke(s);
            return s;
        }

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

        private static CensusResult MakeResult(int topK, params (int track, string name, long bytes)[] items)
        {
            var r = new CensusResult();
            Assert.IsTrue(r.TryRent());
            r.Seq = 1;
            r.Label = "lobby";
            r.Trigger = PerfCensus.TriggerManual;
            r.TopK = topK;
            r.TrackedNames = new[] { "Texture2D", "Mesh" };
            r.ObjectCount = items.Length + 2;
            r.TypeNames.Add("UnityEngine.Texture2D");
            r.TypeCounts.Add(items.Count(i => i.track == 0));
            r.TypeNames.Add("UnityEngine.GameObject");
            r.TypeCounts.Add(2);
            foreach (var i in items) r.AddItem(i.track, i.name, i.bytes);
            return r;
        }

        private string WriteCensusFile(CensusResult r)
        {
            var j = new PerfJsonWriter(256);
            var sb = new StringBuilder();
            var writer = new StringWriter(sb);
            // 작은 조각 크기로 onChunk 경로도 돈다
            new CensusFileBuilder().Write(j, r, 64, chunk => chunk.WriteTo(writer));
            j.WriteTo(writer);
            string path = Path.Combine(m_Root, SessionSchema.CensusFileName(r.Seq));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }

        // ---- 파일 형식 (T9+) ----

        [Test]
        public void CensusFile_GroupsByName_SortsBySize_KeepsTopK_WithCutoffAndRest()
        {
            var r = MakeResult(2,
                (0, "atlas", 100), (0, "atlas", 100), (0, "atlas", 100),
                (0, "hero", 500),
                (0, "icon", 10), (0, "icon", 10),
                (1, "quad", 0));
            var rec = PerfSessionReader.ReadCensus(WriteCensusFile(r), new List<string>());
            Assert.NotNull(rec);
            Assert.AreEqual("lobby", rec.label);
            Assert.AreEqual("UnityEngine.Texture2D", rec.types[0].type, "전체 타입은 개수순");

            var tex = rec.tracked.Single(t => t.name == "Texture2D");
            Assert.IsTrue(tex.sizeKnown);
            Assert.AreEqual(SessionSchema.CensusSortedByBytes, tex.sortedBy);
            Assert.AreEqual(6, tex.objects);
            Assert.AreEqual(820, tex.bytes);
            Assert.AreEqual(3, tex.distinctNames);
            CollectionAssert.AreEqual(new[] { "hero", "atlas" }, tex.items.Select(i => i.name).ToArray());
            Assert.AreEqual(3, tex.items[1].count);
            Assert.IsTrue(tex.truncated);
            Assert.AreEqual(300, tex.cutoff, "K번째(atlas 3개 합 300)");
            Assert.AreEqual(2, tex.restObjects);
            Assert.AreEqual(20, tex.restBytes);
            Assert.AreEqual(1, tex.restNames);
        }

        [Test]
        public void CensusFile_AllSizesZero_SortsByCount()
        {
            var r = MakeResult(1, (1, "a", 0), (1, "b", 0), (1, "b", 0), (1, "c", 0));
            var rec = PerfSessionReader.ReadCensus(WriteCensusFile(r), new List<string>());
            var mesh = rec.tracked.Single(t => t.name == "Mesh");
            Assert.IsFalse(mesh.sizeKnown);
            Assert.AreEqual(SessionSchema.CensusSortedByCount, mesh.sortedBy);
            Assert.AreEqual("b", mesh.items.Single().name);
            Assert.AreEqual(2, mesh.cutoff, "개수순 K번째 값");
            Assert.AreEqual(2, mesh.restObjects);
            var tex = rec.tracked.Single(t => t.name == "Texture2D");
            Assert.AreEqual(0, tex.objects);
            Assert.IsFalse(tex.truncated);
        }

        // ---- 비교 ----

        private static PerfCensusRecord Rec(int seq, bool truncated, long cutoff, params (string name, int count, long bytes)[] items)
        {
            return new PerfCensusRecord
            {
                seq = seq,
                label = "lobby",
                objectCount = 100 + seq,
                hasMemory = true,
                memory = new PerfCensusMemoryRecord { resident = 100L * seq * 1024 * 1024, totalMem = -1, gcUsed = 10 },
                types = new[] { new PerfCensusTypeRecord { type = "UnityEngine.Texture2D", count = items.Sum(i => i.count) } },
                tracked = new[]
                {
                    new PerfCensusTrackedRecord
                    {
                        name = "Texture2D", sortedBy = SessionSchema.CensusSortedByBytes, sizeKnown = true, truncated = truncated, cutoff = cutoff,
                        objects = items.Sum(i => i.count), bytes = items.Sum(i => i.bytes),
                        items = items.Select(i => new PerfCensusItemRecord { name = i.name, count = i.count, bytes = i.bytes }).ToArray()
                    }
                }
            };
        }

        [Test]
        public void CensusDiff_FindsIncreased_AndMarksTruncationBoundary()
        {
            // 앞 조사는 잘림(기준 50바이트). small(40)은 기준 이하라 앞에도 있었을 수 있음 → 경계, big(900)은 기준보다 커서 새로 생긴 것
            var before = Rec(1, true, 50, ("atlas", 1, 100), ("shared", 2, 200));
            var after = Rec(2, false, 0, ("atlas", 3, 300), ("shared", 2, 200), ("small", 1, 40), ("big", 1, 900));
            var d = PerfCensusDiff.Compute(before, after);

            Assert.AreEqual(1, d.ObjectDelta);
            var names = d.Increased.Select(x => x.Name).ToList();
            CollectionAssert.AreEqual(new[] { "big", "atlas", "small" }, names, "크기 변화가 큰 순, 안 바뀐 shared는 빠짐");
            Assert.IsFalse(d.Increased.Single(x => x.Name == "big").Boundary);
            Assert.IsTrue(d.Increased.Single(x => x.Name == "small").Boundary);
            Assert.AreEqual(2, d.Increased.Single(x => x.Name == "atlas").CountDelta);
            Assert.AreEqual(100L * 1024 * 1024, PerfCensusDiff.MemDelta(before.memory.resident, after.memory.resident));
            Assert.AreEqual(long.MinValue, PerfCensusDiff.MemDelta(before.memory.totalMem, after.memory.totalMem), "-1은 모름");
            Assert.AreEqual(4, d.Types.Single().Delta);
        }

        [Test]
        public void CensusDiff_PreviousSameLabel_SkipsOtherLabels()
        {
            var list = new List<PerfCensusEntry>
            {
                new PerfCensusEntry { Seq = 1, Label = "auto:Lobby" },
                new PerfCensusEntry { Seq = 2, Label = "auto:Battle" },
                new PerfCensusEntry { Seq = 3, Label = "auto:Lobby" },
            };
            Assert.AreEqual(0, PerfCensusDiff.PreviousSameLabel(list, 2));
            Assert.AreEqual(-1, PerfCensusDiff.PreviousSameLabel(list, 1));
        }

        // ---- 수집 · 예약 (T9 논리) ----

        [Test]
        public void Census_Run_CollectsTypesAndTrackedNames_AndFlagsNextSample()
        {
            var rig = new RecorderRig();
            rig.Run(60, 0.5);
            var output = new FakeCensusOutput { Hold = true };
            var settings = Settings();
            try
            {
                var census = new PerfCensus(settings, rig.Recorder, rig.Clock, output);
                Assert.IsTrue(census.Run("manual test", PerfCensus.TriggerManual));
                var r = output.Received.Single();
                Assert.Greater(r.ObjectCount, 0);
                Assert.AreEqual(r.ObjectCount, r.TypeCounts.Sum(), "전체 타입 개수 합 = 객체 수");
                Assert.That(r.TypeNames, Has.Some.EqualTo("UnityEngine.Texture2D"));
                Assert.Greater(r.ItemCount, 0, "추적 타입(Texture2D 등) 이름 · 크기");
                Assert.IsTrue(r.HasMemory);
                Assert.GreaterOrEqual(r.TotalMs, r.EnumerateMs);

                var next = rig.Frame(16.7);
                Assert.IsTrue(next.Has(PerfFrameFlags.SelfCostCensus), "조사 비용이 들어간 표본은 판정에서 빠진다");

                // 결과 칸이 아직 쓰기 대기 중 → 건너뜀
                Assert.IsFalse(census.Run("second", PerfCensus.TriggerManual));
                r.Release();
                Assert.IsTrue(census.Run("third", PerfCensus.TriggerManual));
                Assert.AreEqual(2, output.Received.Count);
                output.Received[1].Release();

                rig.Run(60, 1.5);
                var kinds = rig.Output.Events.Select(e => e.Kind).ToList();
                Assert.AreEqual(2, kinds.Count(k => k == PerfEventKind.Census));
                Assert.AreEqual(1, kinds.Count(k => k == PerfEventKind.CensusSkippedBusy));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void Census_AutoSchedule_CoalescesSceneEvents()
        {
            var rig = new RecorderRig();
            rig.Run(60, 0.2);
            var output = new FakeCensusOutput();
            var settings = Settings(s => s.CensusDelaySeconds = 3);
            try
            {
                var census = new PerfCensus(settings, rig.Recorder, rig.Clock, output);
                census.OnSceneEvent(0);
                census.OnSceneEvent(1000);
                census.OnSceneEvent(2000);
                census.Tick(4999);
                Assert.AreEqual(0, output.Received.Count, "마지막 씬 이벤트부터 3초 전");
                census.Tick(5000);
                Assert.AreEqual(1, output.Received.Count, "세 번 전환 → 한 번");
                StringAssert.StartsWith(PerfCensus.AutoLabelPrefix, output.Seen[0].label);
                Assert.AreEqual(PerfCensus.TriggerAuto, output.Seen[0].trigger);
                Assert.That(output.Seen[0].delay, Is.EqualTo(3).Within(1e-6));
                census.Tick(9000);
                Assert.AreEqual(1, output.Received.Count);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void Census_AutoOff_IgnoresSceneEvents()
        {
            var rig = new RecorderRig();
            var output = new FakeCensusOutput();
            var settings = Settings(s => s.AutoCensusOnSceneChange = false);
            try
            {
                var census = new PerfCensus(settings, rig.Recorder, rig.Clock, output);
                census.OnSceneEvent(0);
                census.Tick(100000);
                Assert.IsFalse(census.HasPending);
                Assert.AreEqual(0, output.Received.Count);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        // ---- 쓰기 스레드 왕복 ----

        [Test]
        public void Writer_WritesCensusFile_AndReaderIndexesItByEvent()
        {
            var clock = new PerfClock { ManualRawMs = 0 };
            var queue = new PerfEventQueue(clock);
            string name = "20261129_120000_cens01";
            var writer = new SessionDiskWriter(m_Root, name, "\"schemaVersion\":1,\"sessionId\":\"" + name + "\"", 20, 200L * 1024 * 1024, clock, queue);
            var recorder = new PerfRecorder(new PerfRecorderConfig(), writer, queue, clock);
            var settings = Settings(s => s.CensusTopKPerType = 3);
            try
            {
                writer.Start();
                double raw = 0;
                void Frames(int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        raw += 16.7;
                        clock.ManualRawMs = raw;
                        var s = new FrameSample { RawMs = raw, ValidMask = 1u << (int)PerfCounter.CpuMain };
                        recorder.OnFrame(ref s);
                    }
                }
                Frames(30);
                var census = new PerfCensus(settings, recorder, clock, writer);
                Assert.IsTrue(census.Run("lobby", PerfCensus.TriggerManual));
                Frames(120);
                string file = Path.Combine(m_Root, name, SessionSchema.CensusFolder, SessionSchema.CensusFileName(1));
                Assert.IsTrue(WaitUntil(() => File.Exists(file) && !census.Slot.InUse), "census/0001.json");
                recorder.Close(raw, 0);
                writer.RequestStop("\"frames\":1");
                Assert.IsTrue(writer.Join(5000));

                var data = PerfSessionReader.Read(Path.Combine(m_Root, name));
                var entry = data.Censuses.Single();
                Assert.AreEqual(1, entry.Seq);
                Assert.AreEqual("lobby", entry.Label, "라벨은 census 이벤트에서");
                Assert.AreEqual("manual", entry.Trigger);
                var rec = entry.Load(data.Warnings);
                Assert.NotNull(rec);
                Assert.Greater(rec.objectCount, 0);
                Assert.That(rec.tracked.Select(t => t.name), Has.Some.EqualTo("Texture2D"));
                Assert.That(rec.tracked.All(t => t.items.Length <= 3), "상위 K=3");
                Assert.Greater(writer.BigBytesWritten, 0, "Census는 큰 파일 예산에 센다");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
                if (writer.IsRunning)
                {
                    writer.RequestStop(null);
                    writer.Join(5000);
                }
            }
        }

        [Test]
        public void Writer_SummaryCarriesSignals_AndOldLinesReadAsUnknown()
        {
            var clock = new PerfClock { ManualRawMs = 0 };
            var queue = new PerfEventQueue(clock);
            string name = "20261129_120000_sig001";
            var writer = new SessionDiskWriter(m_Root, name, "\"schemaVersion\":1,\"sessionId\":\"" + name + "\"", 20, 200L * 1024 * 1024, clock, queue);
            var recorder = new PerfRecorder(new PerfRecorderConfig(), writer, queue, clock);
            writer.Start();
            var values = DeviceSignalValues.Unknown;
            values.ThermalStatus = 2;
            values.Headroom = 0.85f;
            values.AvailMem = 1024L * 1024 * 1024;
            values.LowMemory = 1;
            values.Battery = 0.5f;
            recorder.Signals = values;
            double raw = 0;
            for (int i = 0; i < 70; i++)
            {
                raw += 16.7;
                clock.ManualRawMs = raw;
                var s = new FrameSample { RawMs = raw, ValidMask = 1u << (int)PerfCounter.CpuMain };
                recorder.OnFrame(ref s);
            }
            recorder.Close(raw, 0);
            writer.RequestStop("\"frames\":70");
            Assert.IsTrue(writer.Join(5000));

            var data = PerfSessionReader.Read(Path.Combine(m_Root, name));
            var first = data.Summaries[0];
            Assert.AreEqual(2, first.thermalStatus);
            Assert.That(first.headroom, Is.EqualTo(0.85f).Within(1e-3));
            Assert.AreEqual(1024L * 1024 * 1024, first.availMem);
            Assert.AreEqual(1, first.lowMemory);
            Assert.AreEqual(-1, first.trimLevel, "값 없음은 -1 그대로");
            var stats = PerfSignalStats.Compute(data);
            Assert.AreEqual(2, stats.ThermalMax);
            Assert.Greater(stats.LowMemorySeconds, 0);

            // 2단계 판 세션(신호 키 없음)은 -1로 읽혀 신호가 없다고 본다
            var fx = new SessionFixture(m_Root, "20261122_000000_old001");
            fx.Header();
            fx.Second(1000);
            fx.Second(2000);
            fx.Flush();
            var old = PerfSessionReader.Read(fx.Dir);
            Assert.AreEqual(-1, old.Summaries[0].thermalStatus);
            Assert.AreEqual(-1f, old.Summaries[0].headroom);
            Assert.AreEqual(-1, old.Summaries[0].availMem);
            Assert.IsFalse(PerfSignalStats.Compute(old).Any);
        }

        // ---- 기기 신호 폴링 ----

        private sealed class FakeSignals : IDeviceSignalSource
        {
            public int Thermal = -1;
            public readonly Queue<float> Headrooms = new Queue<float>();
            public Exception MemoryError;
            public bool MemoryErrorPermanent;
            public int MemoryReads, HeadroomReads;
            public long Avail = 2000;
            public int Low;
            public bool Disposed;

            public string ThermalStatusText => "fake";
            public string HeadroomStatusText => "fake";
            public string MemoryStatusText => "fake";
            public bool HasThermal => true;
            public bool HasHeadroom => true;
            public bool HasMemory => true;
            public int LatestThermal => Volatile.Read(ref Thermal);

            public float ReadHeadroom()
            {
                HeadroomReads++;
                return Headrooms.Count > 0 ? Headrooms.Dequeue() : 0.5f;
            }

            public void ReadMemory(ref DeviceSignalValues v)
            {
                MemoryReads++;
                if (MemoryError != null) throw MemoryError;
                v.AvailMem = Avail;
                v.MemThreshold = 100;
                v.LowMemory = Low;
                v.TrimLevel = 0;
                v.Importance = 100;
            }

            public void ReadBattery(ref DeviceSignalValues v)
            {
                v.Battery = 0.9f;
                v.BatteryStatus = 2;
            }

            public bool IsPermanent(Exception e) => MemoryErrorPermanent;
            public void Dispose() => Disposed = true;
        }

        private static List<PerfEvent> SignalEvents(RecorderRig rig)
        {
            rig.Run(60, 1.5);
            return rig.Output.Events.Where(e => e.Kind == PerfEventKind.SignalState).ToList();
        }

        [Test]
        public void Signals_HeadroomNaN_ThreeTimesInARow_StopsForSession()
        {
            var rig = new RecorderRig();
            var src = new FakeSignals();
            src.Headrooms.Enqueue(float.NaN);
            src.Headrooms.Enqueue(float.NaN);
            src.Headrooms.Enqueue(float.NaN);
            var signals = new PerfDeviceSignals(src, rig.Recorder);
            for (int t = 0; t <= 40000; t += 1000) signals.Tick(t);
            Assert.AreEqual(3, src.HeadroomReads, "10초마다 읽다 NaN 3번 연속이면 멈춤");
            Assert.IsTrue(signals.HeadroomOff);
            Assert.AreEqual(-1f, signals.Values.Headroom);
            var events = SignalEvents(rig).Where(e => e.Text == "headroom").Select(e => e.Text2).ToList();
            CollectionAssert.AreEqual(new[] { "nan", "nan", "disabled:nan" }, events);
        }

        [Test]
        public void Signals_TransientError_DoublesInterval_PermanentError_Disables()
        {
            var rig = new RecorderRig();
            var src = new FakeSignals { MemoryError = new InvalidOperationException("busy") };
            var signals = new PerfDeviceSignals(src, rig.Recorder);
            signals.Tick(0);
            Assert.AreEqual(1, src.MemoryReads);
            Assert.AreEqual(PerfDeviceSignals.MemoryIntervalMs * 2, signals.MemoryInterval);
            signals.Tick(5000);
            Assert.AreEqual(1, src.MemoryReads, "다음 시도는 10초 뒤");
            signals.Tick(10000);
            Assert.AreEqual(2, src.MemoryReads);
            Assert.AreEqual(PerfDeviceSignals.MemoryIntervalMs * 4, signals.MemoryInterval);

            src.MemoryError = null;
            signals.Tick(30000);
            Assert.AreEqual(3, src.MemoryReads);
            Assert.AreEqual(PerfDeviceSignals.MemoryIntervalMs, signals.MemoryInterval, "성공하면 원래 주기");
            Assert.AreEqual(2000, signals.Values.AvailMem);

            src.MemoryError = new InvalidOperationException("java.lang.NoSuchMethodError");
            src.MemoryErrorPermanent = true;
            signals.Tick(35000);
            Assert.IsTrue(signals.MemoryOff);
            signals.Tick(100000);
            Assert.AreEqual(4, src.MemoryReads);

            var texts = SignalEvents(rig).Where(e => e.Text == "memory").Select(e => e.Text2).ToList();
            CollectionAssert.AreEqual(new[] { "error:InvalidOperationException", "disabled:InvalidOperationException" }, texts, "연속 일시 오류는 첫 번만 이벤트");
            signals.Dispose();
            Assert.IsTrue(src.Disposed);
        }

        [Test]
        public void Signals_ThermalAndLowMemoryChanges_EmitEvents_AndGoIntoSummary()
        {
            var rig = new RecorderRig();
            var src = new FakeSignals();
            var signals = new PerfDeviceSignals(src, rig.Recorder);
            signals.Tick(0);
            src.Thermal = 3; // 리스너(다른 스레드)가 바꾼 값
            src.Low = 1;
            signals.Tick(5000);
            rig.Run(60, 1.2);

            var events = rig.Output.Events.Where(e => e.Kind == PerfEventKind.SignalState).ToList();
            Assert.IsTrue(events.Any(e => e.Text == "thermal" && e.Text2 == "severe" && e.Value == 3));
            Assert.IsTrue(events.Any(e => e.Text == "lowMemory" && e.Text2 == "true"));
            var last = rig.Output.Summaries.Last().Signals;
            Assert.AreEqual(3, last.ThermalStatus);
            Assert.AreEqual(1, last.LowMemory);
            Assert.That(last.Battery, Is.EqualTo(0.9f).Within(1e-6));
        }

        // ---- 내보내기 ----

        private SessionFixture CensusSession()
        {
            var fx = new SessionFixture(m_Root, "20261129_130000_exp001");
            fx.Header(extra: "");
            for (int i = 1; i <= 10; i++) fx.Second(i * 1000);
            fx.Event("census", 2000, "auto:Lobby", "auto", 1);
            fx.Event("census", 8000, "auto:Lobby", "auto", 2);
            fx.Event("signal_state", 5000, "thermal", "moderate", 2);
            fx.Flush();
            string folder = Path.Combine(fx.Dir, SessionSchema.CensusFolder);
            Directory.CreateDirectory(folder);
            var before = Rec(1, false, 0, ("atlas", 1, 100));
            before.raw = 2000;
            var after = Rec(2, false, 0, ("atlas", 1, 100), ("<img src=x onerror=alert(1)>|leak", 4, 4096));
            after.raw = 8000;
            File.WriteAllText(Path.Combine(folder, SessionSchema.CensusFileName(1)), UnityEngine.JsonUtility.ToJson(before));
            File.WriteAllText(Path.Combine(folder, SessionSchema.CensusFileName(2)), UnityEngine.JsonUtility.ToJson(after));
            return fx;
        }

        [Test]
        public void Markdown_HasCensusDiffAndSignalChanges()
        {
            var fx = CensusSession();
            var data = PerfSessionReader.Read(fx.Dir);
            Assert.AreEqual(2, data.Censuses.Count);
            string md = PerfMarkdownExporter.Build(data, PerfSessionStats.Compute(data));
            StringAssert.Contains("## 메모리 인구 조사 (Census) 증감", md);
            StringAssert.Contains("auto:Lobby: #0001", md);
            StringAssert.Contains("\\|leak", md, "표 칸 안 | 이스케이프");
            StringAssert.Contains("\\<img", md, "< 앞에 백슬래시 (HTML 태그로 읽히지 않게)");
            StringAssert.Contains("발열 상태 → moderate", md);
        }

        [Test]
        public void Html_CensusRowsAreDataOnly()
        {
            var fx = CensusSession();
            var data = PerfSessionReader.Read(fx.Dir);
            string html = PerfHtmlExporter.Build(data, PerfSessionStats.Compute(data), out _);
            StringAssert.Contains("\"censusDiffs\":[{", html);
            StringAssert.DoesNotContain("<img src=x", html, "인라인 JSON의 < 는 유니코드 이스케이프");
            StringAssert.Contains("Census · 기기 신호", html);
        }

        // ---- 리뷰 반영: 실패 경로 · 분류 ----

        private sealed class WriterRig : IDisposable
        {
            public readonly PerfClock Clock = new PerfClock { ManualRawMs = 0 };
            public readonly PerfEventQueue Queue;
            public readonly SessionDiskWriter Writer;
            public readonly PerfRecorder Recorder;
            public readonly string Dir;
            private double m_Raw;

            public WriterRig(string root, string name, long maxStorageBytes = 200L * 1024 * 1024, Func<WriteKind, bool> fail = null)
            {
                Queue = new PerfEventQueue(Clock);
                Writer = new SessionDiskWriter(root, name, "\"schemaVersion\":1,\"sessionId\":\"" + name + "\"", 20, maxStorageBytes, Clock, Queue)
                {
                    FailInjector = fail
                };
                Recorder = new PerfRecorder(new PerfRecorderConfig(), Writer, Queue, Clock);
                Dir = Path.Combine(root, name);
                Writer.Start();
            }

            public void Frames(int n)
            {
                for (int i = 0; i < n; i++)
                {
                    m_Raw += 16.7;
                    Clock.ManualRawMs = m_Raw;
                    var s = new FrameSample { RawMs = m_Raw, ValidMask = 1u << (int)PerfCounter.CpuMain };
                    Recorder.OnFrame(ref s);
                }
            }

            public PerfSessionData Stop()
            {
                Recorder.Close(m_Raw, 0);
                Writer.RequestStop("\"frames\":1");
                Assert.IsTrue(Writer.Join(5000));
                return PerfSessionReader.Read(Dir);
            }

            public void Dispose()
            {
                if (!Writer.IsRunning) return;
                Writer.RequestStop(null);
                Writer.Join(5000);
            }
        }

        [Test]
        public void Census_WriteFailure_ReturnsSlot_AndLogsFailed()
        {
            var settings = Settings();
            using (var rig = new WriterRig(m_Root, "20261130_100000_fail01", fail: k => k == WriteKind.Census))
            {
                try
                {
                    rig.Frames(30);
                    var census = new PerfCensus(settings, rig.Recorder, rig.Clock, rig.Writer);
                    Assert.IsTrue(census.Run("a", PerfCensus.TriggerManual));
                    Assert.IsTrue(WaitUntil(() => !census.Slot.InUse), "쓰기 실패여도 칸이 돌아온다");
                    Assert.IsTrue(census.Run("b", PerfCensus.TriggerManual), "칸이 돌아와 다음 조사가 된다");
                    Assert.IsTrue(WaitUntil(() => !census.Slot.InUse));
                    rig.Frames(90);
                    var data = rig.Stop();
                    Assert.AreEqual(0, data.Censuses.Count);
                    Assert.AreEqual(2, data.Events.Count(e => e.kind == "census" && e.text2 != null && e.text2.StartsWith("failed:")));
                    Assert.IsTrue(data.Events.Any(e => e.kind == "write_error" && e.text == "Census"));
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(settings);
                }
            }
        }

        [Test]
        public void Census_StorageLimit_SkipsAndReturnsSlot()
        {
            var settings = Settings();
            // 첫 조사 파일만으로 큰 파일 예산(1KB)을 넘긴다 → 두 번째는 건너뜀
            using (var rig = new WriterRig(m_Root, "20261130_100000_lim001", maxStorageBytes: 1024))
            {
                try
                {
                    rig.Frames(30);
                    var census = new PerfCensus(settings, rig.Recorder, rig.Clock, rig.Writer);
                    Assert.IsTrue(census.Run("a", PerfCensus.TriggerManual));
                    Assert.IsTrue(WaitUntil(() => !census.Slot.InUse));
                    Assert.IsTrue(census.Run("b", PerfCensus.TriggerManual));
                    Assert.IsTrue(WaitUntil(() => !census.Slot.InUse), "건너뛰어도 칸이 돌아온다");
                    rig.Frames(90);
                    var data = rig.Stop();
                    Assert.AreEqual(1, data.Censuses.Count);
                    Assert.IsTrue(data.Events.Any(e => e.kind == "census" && e.text2 == "skipped:storage_limit"));
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(settings);
                }
            }
        }

        [Test]
        public void Census_CollectThrows_ReturnsSlot_DoesNotThrow()
        {
            var rig = new RecorderRig();
            rig.Run(60, 0.3);
            var output = new FakeCensusOutput();
            var settings = Settings();
            try
            {
                var census = new PerfCensus(settings, rig.Recorder, rig.Clock, output) { ThrowInCollectForTest = true };
                Assert.IsFalse(census.Run("boom", PerfCensus.TriggerManual), "예외를 게임 코드로 던지지 않는다");
                Assert.IsFalse(census.Slot.InUse, "넘기기 전 실패는 그 자리에서 칸 반환");
                census.ThrowInCollectForTest = false;
                Assert.IsTrue(census.Run("ok", PerfCensus.TriggerManual));
                rig.Run(60, 1.5);
                Assert.IsTrue(rig.Output.Events.Any(e => e.Kind == PerfEventKind.Census && e.Text2 == "failed:InvalidOperationException"));
                Assert.AreEqual(1, output.Received.Count);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void Signals_MemoryError_ClearsValues_AndSlowPollFlagsNextSample()
        {
            var rig = new RecorderRig();
            var src = new FakeSignals();
            var signals = new PerfDeviceSignals(src, rig.Recorder);
            signals.Tick(0);
            Assert.AreEqual(2000, signals.Values.AvailMem);

            src.MemoryError = new InvalidOperationException("busy");
            signals.Tick(5000);
            Assert.AreEqual(-1, signals.Values.AvailMem, "실패하면 옛 값을 쓰지 않는다");
            Assert.AreEqual(-1, signals.Values.LowMemory);

            // 폴링이 기준(2ms)보다 오래 걸리면 다음 표본이 판정에서 빠진다
            signals.FakePollDelayMs = 5;
            signals.Tick(20000);
            Assert.Greater(signals.LastPollMs, PerfDeviceSignals.SelfCostThresholdMs);
            var next = rig.Frame(16.7);
            Assert.IsTrue(next.Has(PerfFrameFlags.SelfCostSignals));
            Assert.IsTrue((PerfFrameFlags.ExcludedFromJudgement & PerfFrameFlags.SelfCostSignals) != 0);
        }

        [Test]
        public void CensusDiff_CountUpSizeDown_IsIncreased_AndRowsArePerType()
        {
            var before = Rec(1, false, 0, ("pool", 2, 1000));
            var after = Rec(2, false, 0, ("pool", 5, 500));
            var d = PerfCensusDiff.Compute(before, after);
            Assert.AreEqual("pool", d.Increased.Single().Name, "개수가 늘었으면 크기가 줄어도 누수 후보");

            // 같은 이름이 파일에 두 번(256자 절단) → 합친다
            var dup = Rec(3, false, 0, ("long", 1, 10), ("long", 2, 20));
            var d2 = PerfCensusDiff.Compute(before, dup);
            var x = d2.Increased.Single(i => i.Name == "long");
            Assert.AreEqual(3, x.AfterCount);
            Assert.AreEqual(30, x.AfterBytes);

            // 타입마다 상위 N
            var many = new PerfCensusDiff();
            for (int i = 0; i < 4; i++) many.Increased.Add(new PerfCensusDiff.ItemDelta { Tracked = "Texture2D", Name = "t" + i, AfterCount = 1, AfterBytes = 1000 - i });
            many.Increased.Add(new PerfCensusDiff.ItemDelta { Tracked = "Mesh", Name = "m", AfterCount = 500 });
            var rows = PerfCensusReport.IncreasedRows(many, 2);
            CollectionAssert.AreEqual(new[] { "t0", "t1", "m" }, rows.Select(r => r[1]).ToArray());
        }
    }
}
