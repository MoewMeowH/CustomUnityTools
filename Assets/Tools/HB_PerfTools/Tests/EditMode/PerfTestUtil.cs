using System;
using System.Collections.Generic;
using System.IO;

namespace HB.Perf.Tests
{
    /// <summary>녹화 코어 출구 가짜: 받은 것을 기록하고, 정해진 대로 칸을 바로 돌려주거나 붙잡는다.</summary>
    internal sealed class FakeOutput : IRecorderOutput
    {
        public struct SnapshotInfo
        {
            public SnapshotKind Kind;
            public int GroupId, ChunkIndex, Count, RequestId, OpenScopeCount;
            public bool IsContinued;
            public string EndedBy, Memo;
            public double CoveredSeconds, FirstActive, LastActive;
            public long FirstFrame, LastFrame;
        }

        public readonly List<SummaryData> Summaries = new List<SummaryData>();
        public readonly List<PerfEvent> Events = new List<PerfEvent>();
        public readonly List<SnapshotInfo> Snapshots = new List<SnapshotInfo>();
        public readonly List<FrameSnapshot> Held = new List<FrameSnapshot>();
        public int BatchCount, FlushRequests, Screenshots;
        /// <summary>false면 스냅샷 칸을 돌려주지 않고 붙잡는다 (쓰기가 밀린 상황)</summary>
        public bool ReleaseSnapshots = true;
        /// <summary>false면 받은 것을 기록하지 않는다 (할당 측정용)</summary>
        public bool Record = true;
        public int FakePending;

        public int PendingBatchCount => FakePending;

        public void SubmitBatch(SecondBatch batch)
        {
            BatchCount++;
            if (Record)
            {
                for (int i = 0; i < batch.SummaryCount; i++) Summaries.Add(batch.Summaries[i]);
                for (int i = 0; i < batch.EventCount; i++) Events.Add(batch.Events[i]);
            }
            batch.Release();
        }

        public void SubmitSnapshot(FrameSnapshot s)
        {
            if (Record)
            {
                Snapshots.Add(new SnapshotInfo
                {
                    Kind = s.Kind,
                    GroupId = s.GroupId,
                    ChunkIndex = s.ChunkIndex,
                    Count = s.Count,
                    RequestId = s.RequestId,
                    OpenScopeCount = s.OpenScopeCount,
                    IsContinued = s.IsContinued,
                    EndedBy = s.EndedBy,
                    Memo = s.Memo,
                    CoveredSeconds = s.CoveredSeconds,
                    FirstActive = s.Count > 0 ? s.Frames[0].ActiveMs : 0,
                    LastActive = s.Count > 0 ? s.Frames[s.Count - 1].ActiveMs : 0,
                    FirstFrame = s.Count > 0 ? s.Frames[0].FrameIndex : -1,
                    LastFrame = s.Count > 0 ? s.Frames[s.Count - 1].FrameIndex : -1
                });
            }
            if (ReleaseSnapshots) s.Release();
            else Held.Add(s);
        }

        public void SubmitScreenshot(ScreenshotBuffer buffer)
        {
            Screenshots++;
            buffer.Release();
        }

        public void RequestFlush() => FlushRequests++;

        public void ReleaseHeld()
        {
            foreach (var s in Held) s.Release();
            Held.Clear();
        }
    }

    /// <summary>가상 시계로 녹화 코어에 프레임을 넣는다.</summary>
    internal sealed class RecorderRig
    {
        public readonly PerfClock Clock = new PerfClock();
        public readonly PerfEventQueue Queue;
        public readonly FakeOutput Output = new FakeOutput();
        public readonly PerfRecorder Recorder;
        public double Raw;

        public RecorderRig(PerfRecorderConfig config = null)
        {
            Clock.ManualRawMs = 0;
            Queue = new PerfEventQueue(Clock);
            Recorder = new PerfRecorder(config ?? new PerfRecorderConfig(), Output, Queue, Clock);
        }

        /// <summary>한 프레임: raw를 deltaMs만큼 진행하고 표본을 넣는다. gpuValid면 GPU 비트를 켠다.</summary>
        public FrameSample Frame(double deltaMs, bool gpuValid = false, float gpuMs = 0)
        {
            Raw += deltaMs;
            Clock.ManualRawMs = Raw;
            var s = new FrameSample { RawMs = Raw, GpuMs = gpuMs, CpuMainMs = (float)deltaMs };
            s.ValidMask = 1u << (int)PerfCounter.CpuMain;
            if (gpuValid) s.ValidMask |= 1u << (int)PerfCounter.Gpu;
            Recorder.OnFrame(ref s);
            return s;
        }

        /// <summary>fps로 seconds초 동안 고른 프레임.</summary>
        public void Run(double fps, double seconds)
        {
            int n = (int)Math.Round(fps * seconds);
            double dt = 1000.0 / fps;
            for (int i = 0; i < n; i++) Frame(dt);
        }

        public void Pause(double lengthMs)
        {
            Clock.ManualRawMs = Raw;
            Recorder.Pause(Raw);
            Raw += lengthMs;
            Clock.ManualRawMs = Raw;
            Recorder.Resume(Raw);
        }
    }

    internal static class TempDir
    {
        public static string Create(string name)
        {
            string dir = Path.Combine(Path.GetTempPath(), "HBPerfTests", name + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void Delete(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (IOException) { }
        }
    }
}
