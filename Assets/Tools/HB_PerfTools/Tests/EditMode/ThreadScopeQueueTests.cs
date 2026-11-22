using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>T5 · T5+ · T5++ · T5+++: 아무 스레드 Mark · 스코프, 큐 누락 · 보존, 스코프 깊이 · 짝, 메인 전용 API 경고.</summary>
    public sealed class ThreadScopeQueueTests
    {
        private sealed class CountingSink : IPerfEventSink
        {
            public int Count;
            public readonly Dictionary<PerfEventKind, int> ByKind = new Dictionary<PerfEventKind, int>();

            public void Accept(ref PerfEvent e)
            {
                Count++;
                ByKind.TryGetValue(e.Kind, out int n);
                ByKind[e.Kind] = n + 1;
            }
        }

        private string m_Dir;
        private HBPerfSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_Dir = TempDir.Create("scope");
            m_Settings = HBPerfSettings.CreateDefault();
            m_Settings.CaptureHitchScreenshot = false;
        }

        [TearDown]
        public void TearDown()
        {
            PerfSession.StopForTest();
            UnityEngine.Object.DestroyImmediate(m_Settings);
            TempDir.Delete(m_Dir);
        }

        // ---- 큐 ----

        [Test]
        public void Queue_HighKept_NormalDropCountExact()
        {
            var queue = new PerfEventQueue(new PerfClock());
            for (int i = 0; i < PerfEventQueue.HighCapacity; i++) Assert.IsTrue(queue.Enqueue(true, PerfEventKind.HLog, "e"));
            for (int i = 0; i < 3000; i++) queue.Enqueue(false, PerfEventKind.Mark, "m");

            Assert.AreEqual(3000 - PerfEventQueue.NormalCapacity, queue.DroppedOf((int)PerfEventKind.Mark), "Normal 누락 수 정확");
            Assert.AreEqual(0, queue.DroppedOf((int)PerfEventKind.HLog), "High는 용량 안에서 보존");

            var sink = new CountingSink();
            queue.DrainAll(sink);
            Assert.AreEqual(PerfEventQueue.HighCapacity, sink.ByKind[PerfEventKind.HLog]);
            Assert.AreEqual(PerfEventQueue.NormalCapacity, sink.ByKind[PerfEventKind.Mark]);
        }

        [Test]
        public void Queue_DrainMovesAtMost512NormalPerFrame_AndCarriesTheRest()
        {
            var queue = new PerfEventQueue(new PerfClock());
            for (int i = 0; i < 1500; i++) queue.Enqueue(false, PerfEventKind.Mark, "m");
            for (int i = 0; i < 10; i++) queue.Enqueue(true, PerfEventKind.Scene, "s");

            var sink = new CountingSink();
            int carried = queue.Drain(sink);
            Assert.AreEqual(10, sink.ByKind[PerfEventKind.Scene], "High는 전부");
            Assert.AreEqual(PerfEventQueue.NormalPerFrame, sink.ByKind[PerfEventKind.Mark]);
            Assert.AreEqual(1500 - 512, carried);

            // 넘긴 것을 처리하는 동안 새로 들어온 것은 다음 맞바꿈까지 기다린다
            queue.Enqueue(false, PerfEventKind.Mark, "late");
            carried = queue.Drain(sink);
            Assert.AreEqual(1500 - 1024, carried);
            carried = queue.Drain(sink);
            Assert.AreEqual(0, carried);
            queue.Drain(sink);
            Assert.AreEqual(1501, sink.ByKind[PerfEventKind.Mark]);
        }

        [Test]
        public void WorkerFlood_MainDrainNeverBlocks_AndDropsAreCounted()
        {
            var queue = new PerfEventQueue(new PerfClock());
            var sink = new CountingSink();
            int stop = 0;
            long produced = 0;
            var workers = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    queue.Enqueue(false, PerfEventKind.Mark, "w");
                    Interlocked.Increment(ref produced);
                }
            })).ToList();
            workers.ForEach(t => t.Start());

            double maxDrainMs = 0;
            var sw = new Stopwatch();
            for (int frame = 0; frame < 200; frame++)
            {
                sw.Restart();
                queue.Drain(sink);
                sw.Stop();
                maxDrainMs = Math.Max(maxDrainMs, sw.Elapsed.TotalMilliseconds);
                Thread.Sleep(1);
            }
            Volatile.Write(ref stop, 1);
            workers.ForEach(t => t.Join());
            queue.DrainAll(sink);

            Assert.AreEqual(Interlocked.Read(ref produced), sink.Count + queue.DroppedOf((int)PerfEventKind.Mark), "받은 수 + 누락 수 = 넣은 수");
            Assert.Less(maxDrainMs, 50, "메인 스레드 비우기가 생산자 때문에 오래 막히지 않음");
        }

        // ---- 스코프 ----

        [Test]
        public void Scope_DepthOverflow_UnmatchedEnd()
        {
            PerfScopes.BeginGeneration();
            for (int i = 0; i < ScopeStack.MaxDepth; i++) Assert.AreEqual(ScopeBeginResult.Pushed, PerfScopes.Begin("s" + i, i, false));
            Assert.AreEqual(ScopeBeginResult.OverflowFirst, PerfScopes.Begin("over", 0, false));
            Assert.AreEqual(ScopeBeginResult.Overflow, PerfScopes.Begin("over2", 0, false));

            Assert.AreEqual(ScopeEndResult.OverflowUnwound, PerfScopes.End(out _, out _));
            Assert.AreEqual(ScopeEndResult.OverflowUnwound, PerfScopes.End(out _, out _));
            for (int i = ScopeStack.MaxDepth - 1; i >= 0; i--)
            {
                Assert.AreEqual(ScopeEndResult.Popped, PerfScopes.End(out string name, out double start));
                Assert.AreEqual("s" + i, name, "넘친 깊이가 상위 스코프를 잘못 닫지 않음");
                Assert.AreEqual(i, start);
            }
            Assert.AreEqual(ScopeEndResult.Unmatched, PerfScopes.End(out _, out _));
        }

        [Test]
        public void Scope_ExceptionInsideOpenScope_IsMarked()
        {
            PerfScopes.BeginGeneration();
            PerfScopes.Begin("load", 1, false);
            PerfScopes.MarkExceptionOnCurrentThread();
            var buffer = new OpenScope[8];
            int n = PerfScopes.CollectOpen(buffer);
            Assert.AreEqual(1, n);
            Assert.AreEqual("load", buffer[0].Name);
            Assert.IsTrue(buffer[0].ExceptionSeen);
            PerfScopes.End(out _, out _);
            Assert.AreEqual(0, PerfScopes.CollectOpen(buffer));
        }

        [Test]
        public void Scope_NewGeneration_DoesNotInheritPreviousSession()
        {
            var first = PerfSession.StartForTest(m_Settings, m_Dir);
            Perf.BeginScope("old");
            var buffer = new OpenScope[8];
            Assert.AreEqual(1, PerfScopes.CollectOpen(buffer));
            PerfSession.StopForTest();
            Assert.IsTrue(first.Backend.IsClosed);

            PerfSession.StartForTest(m_Settings, m_Dir);
            Assert.AreEqual(0, PerfScopes.CollectOpen(buffer), "새 세션은 앞 세션의 열린 스코프를 보지 않음");
            Assert.AreEqual(ScopeEndResult.Unmatched, PerfScopes.End(out _, out _), "앞 세대 스택은 다음 접근 때 비워짐");
        }

        [Test]
        public void ClosedBackend_EndScopeStillPops_ButRecordsNothing()
        {
            var runtime = PerfSession.StartForTest(m_Settings, m_Dir);
            Perf.BeginScope("a");
            PerfSession.StopForTest();
            // 등록은 Closed 백엔드로 남는다 (다음 세션이 바꿀 때까지)
            Assert.AreSame(runtime.Backend, PerfBackendRegistry.Current);
            Perf.EndScope();
            var buffer = new OpenScope[4];
            Assert.AreEqual(0, PerfScopes.CollectOpen(buffer), "Closed에서도 EndScope가 그 스레드 스택을 닫음");
            Perf.Mark("after");
            Assert.IsFalse(runtime.Enqueue(false, PerfEventKind.Mark, "x", null, 0), "끝난 세션은 기록하지 않음");
        }

        [Test]
        public void WorkersScopes_WhileMainSavesNow_OpenScopePairsStayConsistent()
        {
            var runtime = PerfSession.StartForTest(m_Settings, m_Dir);
            runtime.Clock.ManualRawMs = double.NaN;
            for (int i = 0; i < 120; i++) runtime.TickForTest(i * 16.0);

            const int Workers = 4, Depth = 6;
            var names = new string[Workers, Depth];
            for (int w = 0; w < Workers; w++)
            for (int d = 0; d < Depth; d++)
                names[w, d] = "w" + w + "_d" + d;

            var threadIds = new int[Workers];
            int stop = 0;
            var threads = Enumerable.Range(0, Workers).Select(w => new Thread(() =>
            {
                threadIds[w] = Thread.CurrentThread.ManagedThreadId;
                while (Volatile.Read(ref stop) == 0)
                {
                    for (int d = 0; d < Depth; d++) Perf.BeginScope(names[w, d]);
                    for (int d = 0; d < Depth; d++) Perf.EndScope();
                }
            })).ToList();
            threads.ForEach(t => t.Start());

            var buffer = new OpenScope[FrameSnapshot.MaxOpenScopes];
            int saves = 0;
            for (int i = 0; i < 1000; i++)
            {
                // SaveNow와 같은 경로로 열린 스코프를 모은다 (칸은 쓰기 스레드가 돌려주므로 거절될 수 있음)
                Perf.SaveNow("s" + i);
                saves++;
                int n = PerfScopes.CollectOpen(buffer);
                for (int k = 0; k < n; k++)
                {
                    var o = buffer[k];
                    Assert.IsNotNull(o.Name);
                    int w = Array.IndexOf(threadIds, o.ThreadId);
                    Assert.GreaterOrEqual(w, 0, "스레드 id가 일꾼 것");
                    Assert.AreEqual(names[w, o.Depth], o.Name, "이름 · 깊이 · 스레드 쌍이 깨지지 않음");
                    Assert.Greater(o.StartRawMs, 0);
                }
            }
            Volatile.Write(ref stop, 1);
            threads.ForEach(t => t.Join());
            Assert.AreEqual(1000, saves);
        }

        // ---- 메인 전용 API ----

        [Test]
        public void WorkerCensusAndSaveNow_AreIgnored_WithOneWarning()
        {
            var runtime = PerfSession.StartForTest(m_Settings, m_Dir);
            for (int i = 0; i < 10; i++) runtime.TickForTest(i * 16.0);

            var t = new Thread(() =>
            {
                Perf.SaveNow("from worker");
                Perf.Census("from worker");
                Perf.SaveNow("again");
            });
            t.Start();
            t.Join();

            LogAssert.Expect(LogType.Warning, new Regex(@"\[HBPerf\] Perf\.SaveNow must be called on the main thread"));
            runtime.TickForTest(200);
            runtime.TickForTest(216);
            LogAssert.NoUnexpectedReceived();
            Assert.IsFalse(runtime.Recorder.ManualSlot.InUse, "워커 SaveNow는 무시됨");
        }

        // ---- T5+ 오류 폭주 직후 SaveNow · 히치 ----

        [Test]
        public void ErrorFlood_ThenSaveNowAndHitch_StillSubmitted_SlotsReturn()
        {
            var rig = new RecorderRig();
            rig.Run(60, 6);
            for (int i = 0; i < 500; i++) rig.Queue.Enqueue(true, PerfEventKind.HLog, "error " + i);
            Assert.AreEqual(500 - PerfEventQueue.HighCapacity, rig.Queue.DroppedOf((int)PerfEventKind.HLog));

            Assert.IsTrue(rig.Recorder.SaveNow("after flood", rig.Raw));
            rig.Frame(16.7); // SaveNow 비용 표식이 붙는 프레임
            rig.Frame(200);
            rig.Run(60, 4);

            Assert.IsTrue(rig.Output.Snapshots.Any(s => s.Kind == SnapshotKind.Manual));
            Assert.IsTrue(rig.Output.Snapshots.Any(s => s.Kind == SnapshotKind.HitchChunk));
            Assert.IsFalse(rig.Recorder.ManualSlot.InUse, "풀 칸이 다시 쓰임");
            Assert.IsTrue(rig.Recorder.SaveNow("again", rig.Raw));
        }
    }
}
