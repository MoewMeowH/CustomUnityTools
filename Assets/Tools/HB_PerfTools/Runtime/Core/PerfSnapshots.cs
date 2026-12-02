using System;
using System.Threading;

namespace HB.Perf
{
    internal enum SnapshotKind
    {
        HitchChunk,
        Manual
    }

    /// <summary>
    /// 히치 청크 · SaveNow 스냅샷 칸. 메인 스레드가 채워 제어 채널로 넘기고, 쓰기 스레드가 다 쓰면(성공 · 실패 · 종료 모두) 반환한다.
    /// </summary>
    internal sealed class FrameSnapshot
    {
        public const int MaxOpenScopes = 128;

        public readonly SnapshotKind Kind;
        public readonly FrameSample[] Frames;
        public readonly OpenScope[] OpenScopes = new OpenScope[MaxOpenScopes];
        /// <summary>찍은 순간까지의 누적 누락 (종류별 이벤트 · 히치 청크 · 쓰기 지연)</summary>
        public readonly long[] Gaps = new long[SessionSchema.EventKindCount + 2];
        private int m_InUse;

        public int Count;
        public int OpenScopeCount;

        // 히치 청크
        public int GroupId, ChunkIndex;
        public bool IsContinued;
        public string EndedBy;
        public string Screenshot;
        public long CaptureFrameIndex = -1;
        public float CaptureCpuMs;

        // SaveNow
        public int RequestId;
        public string Memo;
        public double RequestedAtRawMs;

        public FrameSnapshot(SnapshotKind kind, int capacity)
        {
            Kind = kind;
            Frames = new FrameSample[capacity];
        }

        public bool TryRent() => Interlocked.CompareExchange(ref m_InUse, 1, 0) == 0;

        /// <summary>쓰기 스레드가 다 쓰면 (finally).</summary>
        public void Release()
        {
            Memo = null;
            EndedBy = null;
            Screenshot = null;
            Array.Clear(OpenScopes, 0, OpenScopeCount);
            OpenScopeCount = 0;
            Volatile.Write(ref m_InUse, 0);
        }

        public bool InUse => Volatile.Read(ref m_InUse) != 0;

        /// <summary>찍힌 프레임의 첫 · 마지막 RawMs, 담긴 활성 시간(초).</summary>
        public double StartRawMs => Count > 0 ? Frames[0].RawMs : 0;
        public double EndRawMs => Count > 0 ? Frames[Count - 1].RawMs : 0;
        public double CoveredSeconds => Count > 1 ? (Frames[Count - 1].ActiveMs - Frames[0].ActiveMs) / 1000.0 : 0;
    }

    /// <summary>히치 스크린샷 버퍼 한 칸 (RGBA32로 받아 쓰기 스레드가 RGB24로 줄여 쓴다).</summary>
    internal sealed class ScreenshotBuffer
    {
        public readonly byte[] Rgba;
        /// <summary>히치 그룹 번호, Manual이면 수동 저장 번호</summary>
        public int Width, Height, GroupId;
        public bool UvStartsAtTop;
        /// <summary>수동 저장 스크린샷 (manual/&lt;id&gt;.rgb). 아니면 히치 (hitches/&lt;group&gt;.rgb)</summary>
        public bool Manual;
        private int m_InUse;

        public ScreenshotBuffer(int maxPixels)
        {
            Rgba = new byte[maxPixels * 4];
        }

        public bool TryRent() => Interlocked.CompareExchange(ref m_InUse, 1, 0) == 0;
        public void Release() => Volatile.Write(ref m_InUse, 0);
        public bool InUse => Volatile.Read(ref m_InUse) != 0;
    }

    /// <summary>1초 묶음: 요약(쓰기 지연으로 앞 묶음을 못 보냈으면 여러 줄) + 그동안의 이벤트.</summary>
    internal sealed class SecondBatch
    {
        public const int MaxSummaries = 64;
        public const int InitialEvents = 256;
        public const int MaxEvents = 16384;

        public readonly SummaryData[] Summaries = new SummaryData[MaxSummaries];
        /// <summary>Summaries[i]의 종류별 누락 (그 1초 동안 새로 생긴 것)</summary>
        public readonly long[][] Dropped = new long[MaxSummaries][];
        public int SummaryCount;
        public PerfEvent[] Events = new PerfEvent[InitialEvents];
        public int EventCount;
        /// <summary>묶음이 가득 차 버린 이벤트 수</summary>
        public int EventsOverflowed;
        private int m_InUse;

        public bool TryRent() => Interlocked.CompareExchange(ref m_InUse, 1, 0) == 0;
        public bool InUse => Volatile.Read(ref m_InUse) != 0;

        public long[] DroppedRow(int index)
        {
            return Dropped[index] ?? (Dropped[index] = new long[SessionSchema.EventKindCount + 2]);
        }

        public void Add(ref PerfEvent e)
        {
            if (EventCount == Events.Length)
            {
                if (Events.Length >= MaxEvents)
                {
                    EventsOverflowed++;
                    return;
                }
                Array.Resize(ref Events, Events.Length * 2);
            }
            Events[EventCount++] = e;
        }

        public void ClearEvents()
        {
            Array.Clear(Events, 0, EventCount);
            EventCount = 0;
        }

        /// <summary>쓰기 스레드가 다 쓰면 (finally).</summary>
        public void Release()
        {
            ClearEvents();
            EventsOverflowed = 0;
            SummaryCount = 0;
            Volatile.Write(ref m_InUse, 0);
        }
    }

    /// <summary>
    /// 녹화 코어가 쓰기 쪽으로 넘기는 출구. 실제는 <see cref="SessionDiskWriter"/>, 시험은 가짜.
    /// 칸은 모두 풀에서 나와 개수가 정해져 있으므로 버리지 않는다.
    /// </summary>
    internal interface IRecorderOutput
    {
        /// <summary>쓰기 대기 중인 1초 묶음 수 (상한 <see cref="PerfRecorder.MaxQueuedBatches"/>).</summary>
        int PendingBatchCount { get; }
        void SubmitBatch(SecondBatch batch);
        void SubmitSnapshot(FrameSnapshot snapshot);
        void SubmitScreenshot(ScreenshotBuffer buffer);
        /// <summary>일시정지 때 — 저널을 바로 flush (메인 스레드는 기다리지 않는다)</summary>
        void RequestFlush();
    }
}
