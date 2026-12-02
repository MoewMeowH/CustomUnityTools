using System;
using System.Threading;

namespace HB.Perf
{
    /// <summary>녹화 코어 설정 (설정 에셋에서 한 번 계산).</summary>
    internal sealed class PerfRecorderConfig
    {
        public float HitchAbsoluteMs = 50f;
        public float HitchMultiplier = 2f;
        public float RingSeconds = 60f;
        public int ExpectedMaxFps = 120;
        public float HitchPreSeconds = 5f;
        public float HitchPostSeconds = 3f;
        public float HitchMaxChunkSeconds = 30f;

        public int RingCapacity => FrameRing.CapacityFor(RingSeconds, ExpectedMaxFps);

        /// <summary>히치 스냅샷 칸 용량 = ceil((앞 + 청크 최대) × 예상 FPS), 링 용량 이하. 앞 구간 프레임도 센다.</summary>
        public int ChunkCapacity => (int)Math.Min(RingCapacity, Math.Ceiling((HitchPreSeconds + HitchMaxChunkSeconds) * (double)Math.Max(1, ExpectedMaxFps)));

        /// <summary>설정 에셋 값은 사람이 넣은 것이라 범위를 맞춘다 (음수 · 0이면 칸 용량이 깨진다).</summary>
        public static PerfRecorderConfig From(HBPerfSettings s) => new PerfRecorderConfig
        {
            HitchAbsoluteMs = Math.Max(1f, s.HitchAbsoluteMs),
            HitchMultiplier = Math.Max(1f, s.HitchMultiplier),
            RingSeconds = Math.Max(1f, s.RingSeconds),
            ExpectedMaxFps = Math.Min(1000, Math.Max(1, s.ExpectedMaxFps)),
            HitchPreSeconds = Math.Max(0f, s.HitchPreSeconds),
            HitchPostSeconds = Math.Max(0f, s.HitchPostSeconds),
            HitchMaxChunkSeconds = Math.Max(1f, s.HitchMaxChunkSeconds)
        };
    }

    /// <summary>
    /// 녹화 코어 (메인 스레드 전용, Unity API를 쓰지 않음 — 시험은 가상 시계로 프레임을 넣는다).
    /// 프레임마다: 시각 · 표식 → 히치 판정 → 링 → 1초 버킷 → 히치 그룹 → 이벤트 큐 비우기 → 1초가 차면 묶음 제출.
    /// 녹화기가 큰 일(스냅샷 복사 · 스크린샷 · 인구 조사)을 하면 그 비용이 들어갈 다음 표본에 SelfCost* 표식을 단다.
    /// </summary>
    internal sealed class PerfRecorder : IPerfEventSink
    {
        public const int MaxQueuedBatches = 30;
        public const int HitchSlotCount = 2;
        private const int BatchPoolSize = MaxQueuedBatches + 2;

        /// <summary>Gaps · 누락 행에서 히치 청크 누락 칸</summary>
        public static int GapHitchChunks => SessionSchema.EventKindCount;
        /// <summary>Gaps · 누락 행에서 쓰기 지연으로 버린 이벤트 칸</summary>
        public static int GapWriterLag => SessionSchema.EventKindCount + 1;

        public const string EndedByPostElapsed = "post_elapsed";
        public const string EndedByChunkLimit = "chunk_limit";
        public const string EndedByPause = "pause";
        public const string EndedByQuit = "quit";

        private readonly PerfRecorderConfig m_Config;
        private readonly IRecorderOutput m_Output;
        private readonly PerfEventQueue m_Queue;
        private readonly PerfClock m_Clock;

        private readonly FrameRing m_Ring;
        private readonly HitchJudge m_Judge;
        private readonly SecondBucket m_Bucket = new SecondBucket();
        private readonly FrameSnapshot[] m_HitchSlots = new FrameSnapshot[HitchSlotCount];
        private readonly FrameSnapshot m_ManualSlot;
        private readonly SecondBatch[] m_Batches = new SecondBatch[BatchPoolSize];
        private readonly long[] m_LastDropped = new long[SessionSchema.EventKindCount + 2];
        private readonly long[] m_DropTotals = new long[SessionSchema.EventKindCount + 2];
        private readonly int m_ChunkCapacity;

        private SecondBatch m_Batch;
        private long m_FrameIndex;
        private double m_LastFrameRaw;
        private bool m_FirstFrame = true;
        private bool m_ResumePending;
        private PerfFrameFlags m_PendingFlags;
        private int m_CarriedOverMax;
        private bool m_Paused;
        private bool m_Closed;

        // 히치 그룹
        private bool m_InGroup;
        private int m_GroupId;
        private int m_ChunkIndex;
        private bool m_ChunkStartPending;
        private long m_ChunkStartFrame;
        private double m_ChunkStartActive;
        private double m_GroupEndActive;
        private string m_ScreenshotState;
        private long m_CaptureFrameIndex = -1;
        private float m_CaptureCpuMs;
        private long m_HitchTotal;
        private long m_DroppedHitchChunks;

        // 쓰기 지연
        private long m_WriterLagDropped;
        private long m_WriterLagDroppedReported;

        private int m_RequestId;

        /// <summary>새 히치 그룹이 시작될 때 (groupId, frameIndex). 세션이 스크린샷을 예약하고 <see cref="SetScreenshotState"/>를 부른다.</summary>
        public Action<int, long> HitchGroupStarted;

        /// <summary>수동 저장을 받을 때 (requestId, activeMs). 세션이 스크린샷을 예약하고 상태 글을 돌려준다 (수동 저장 메타 screenshot 칸).</summary>
        public Func<int, double, string> ManualScreenshotRequested;

        /// <summary>기기 신호 마지막 값 — 1초 요약을 닫을 때 그대로 넣는다 (<see cref="PerfDeviceSignals"/>가 갱신).</summary>
        public DeviceSignalValues Signals = DeviceSignalValues.Unknown;

        public PerfRecorder(PerfRecorderConfig config, IRecorderOutput output, PerfEventQueue queue, PerfClock clock)
        {
            m_Config = config;
            m_Output = output;
            m_Queue = queue;
            m_Clock = clock;
            m_Ring = new FrameRing(config.RingCapacity);
            m_Judge = new HitchJudge(config.HitchAbsoluteMs, config.HitchMultiplier);
            m_ChunkCapacity = config.ChunkCapacity;
            for (int i = 0; i < HitchSlotCount; i++) m_HitchSlots[i] = new FrameSnapshot(SnapshotKind.HitchChunk, m_ChunkCapacity);
            m_ManualSlot = new FrameSnapshot(SnapshotKind.Manual, m_Ring.Capacity);
            m_Batch = RentBatch();
        }

        public FrameRing Ring => m_Ring;
        public HitchJudge Judge => m_Judge;
        public int ChunkCapacity => m_ChunkCapacity;
        public long FrameCount => m_FrameIndex;
        public long HitchTotal => m_HitchTotal;
        public long DroppedHitchChunks => m_DroppedHitchChunks;
        public bool InHitchGroup => m_InGroup;
        public int CurrentGroupId => m_GroupId;
        public bool Paused => m_Paused;
        public bool Closed => m_Closed;
        public FrameSnapshot ManualSlot => m_ManualSlot;
        /// <summary>마지막으로 받은 수동 저장 번호 (0 = 아직 없음). 다음 저장은 이 값 + 1.</summary>
        public int LastManualRequestId => m_RequestId;
        /// <summary>마지막으로 받은 수동 저장의 스크린샷 상태 (예약 콜백이 없으면 null).</summary>
        public string LastManualScreenshot { get; private set; }

        /// <summary>세션 전체 누락 합계 (종류별 + 히치 청크 + 쓰기 지연). 종료 헤더에 쓴다.</summary>
        public long[] DropTotals
        {
            get
            {
                RefreshDropTotals();
                return m_DropTotals;
            }
        }

        public void AddPendingFlags(PerfFrameFlags flags) => m_PendingFlags |= flags;

        /// <summary>한 프레임 (메인 스레드). sample에는 카운터 값과 RawMs만 채워 넘긴다.</summary>
        public void OnFrame(ref FrameSample s)
        {
            if (m_Closed || m_Paused) return;

            s.FrameIndex = m_FrameIndex++;
            s.ActiveMs = m_Clock.ToActive(s.RawMs);
            // 세션 첫 표본은 앞 프레임이 없다 — 세션 시작(첫 씬 로드 전)부터의 간격을 넣으면 첫 1초 요약 · 링이 오염된다
            double delta = m_FirstFrame ? 0 : s.RawMs - m_LastFrameRaw;
            s.WallDeltaMs = delta > 0 ? (float)delta : 0f;
            m_LastFrameRaw = s.RawMs;

            var flags = (PerfFrameFlags)s.Flags | m_PendingFlags;
            m_PendingFlags = PerfFrameFlags.None;
            // 세션 첫 프레임(첫 씬 로드 포함)과 복귀 첫 프레임은 판정 · 중앙값에서 뺀다
            if (m_FirstFrame || m_ResumePending) flags |= PerfFrameFlags.AppResumed;
            m_FirstFrame = false;
            m_ResumePending = false;
            if (s.IsValid(PerfCounter.GcCollect) && s.GcCollectMs > 0) flags |= PerfFrameFlags.GcCollected;

            bool hitch = m_Judge.Evaluate(s.WallDeltaMs, flags);
            if (hitch)
            {
                flags |= PerfFrameFlags.Hitch;
                m_HitchTotal++;
            }
            s.Flags = (ushort)flags;

            m_Ring.Add(s);
            if (!m_Bucket.IsOpen) m_Bucket.Open(s.ActiveMs);
            m_Bucket.Add(s, hitch);

            UpdateHitchGroup(hitch, in s);

            int carried = m_Queue.Drain(this);
            if (carried > m_CarriedOverMax) m_CarriedOverMax = carried;

            if (m_Bucket.IsDue(s.ActiveMs)) CloseSecond(s.RawMs, false, CloseMode.Normal);
        }

        // ---- 이벤트 ----

        void IPerfEventSink.Accept(ref PerfEvent e)
        {
            e.ActiveMs = m_Clock.ToActive(e.RawMs);
            m_Batch.Add(ref e);
        }

        /// <summary>메인 스레드에서 생긴 이벤트는 큐를 거치지 않고 묶음에 바로 넣는다 (버리지 않음).</summary>
        public void AddEvent(PerfEventKind kind, string text, string text2 = null, double value = 0)
        {
            if (m_Closed) return;
            double raw = m_Clock.RawNow();
            var e = new PerfEvent
            {
                Kind = kind,
                RawMs = raw,
                ActiveMs = m_Clock.ToActive(raw),
                ThreadId = Thread.CurrentThread.ManagedThreadId,
                Seq = m_Queue.NextSeq(),
                Text = text,
                Text2 = text2,
                Value = value
            };
            m_Batch.Add(ref e);
        }

        // ---- 수명주기 ----

        public void Pause(double raw)
        {
            if (m_Closed || m_Paused) return;
            AddEvent(PerfEventKind.Pause, null);
            m_Queue.Drain(this);
            if (m_InGroup) FinalizeChunk(EndedByPause, true, m_Ring.Count > 0 ? m_Ring.Latest.FrameIndex : -1);
            // 일시정지 중 종료(백그라운드에서 끝남)를 다음 실행이 알아보도록 paused 줄을 늘 남긴다
            if (!m_Bucket.IsOpen) m_Bucket.Open(m_Clock.ToActive(raw));
            CloseSecond(raw, true, CloseMode.Pause);
            m_Clock.BeginPause(raw);
            m_Paused = true;
            m_Output.RequestFlush();
        }

        public void Resume(double raw)
        {
            if (m_Closed || !m_Paused) return;
            double length = m_Clock.EndPause(raw);
            m_Paused = false;
            // 복귀 첫 프레임 WallDeltaMs에 백그라운드 시간이 들어가지 않게
            m_LastFrameRaw = raw;
            m_ResumePending = true;
            AddEvent(PerfEventKind.Resume, null, null, length);
        }

        /// <summary>종료: 남은 이벤트를 비우고, 진행 중 히치 · 1초 버킷을 확정해 마지막 묶음을 보낸다. 그 뒤 기록하지 않는다.</summary>
        public void Close(double raw, int openScopeCount)
        {
            if (m_Closed) return;
            m_Queue.DrainAll(this);
            if (m_InGroup && !m_Paused) FinalizeChunk(EndedByQuit, true, m_Ring.Count > 0 ? m_Ring.Latest.FrameIndex : -1);
            AddEvent(PerfEventKind.SessionEnd, null, null, openScopeCount);
            if (!m_Bucket.IsOpen) m_Bucket.Open(m_Clock.ToActive(raw));
            CloseSecond(raw, m_Paused, CloseMode.Final);
            m_Closed = true;
        }

        // ---- 1초 묶음 ----

        private SecondBatch RentBatch()
        {
            for (int i = 0; i < m_Batches.Length; i++)
            {
                var b = m_Batches[i] ?? (m_Batches[i] = new SecondBatch());
                if (b.TryRent()) return b;
            }
            // 대기 최대 31(일시정지) + 지금 1 = 풀 32를 넘는 일은 없다 (CloseSecond의 상한)
            throw new InvalidOperationException("HBPerf: second batch pool exhausted");
        }

        private enum CloseMode
        {
            Normal,
            Pause,
            Final
        }

        private void CloseSecond(double raw, bool paused, CloseMode mode)
        {
            var batch = m_Batch;
            if (batch.SummaryCount == SecondBatch.MaxSummaries) batch.SummaryCount--; // 쓰기가 아주 오래 막힘 — 마지막 줄을 덮는다

            int row = batch.SummaryCount;
            m_Bucket.Close(raw, paused, m_CarriedOverMax, out batch.Summaries[row]);
            batch.Summaries[row].Signals = Signals;
            m_CarriedOverMax = 0;

            if (batch.EventsOverflowed > 0)
            {
                m_WriterLagDropped += batch.EventsOverflowed;
                batch.EventsOverflowed = 0;
            }

            var dropped = batch.DroppedRow(row);
            long newDrops = FillDropDeltas(dropped);
            batch.SummaryCount++;
            if (newDrops > 0) AddEvent(PerfEventKind.DropNotice, null, null, newDrops);

            PerfAndroidTrace.SetCounter("HBPerf.FrameTimeUs", (long)(batch.Summaries[row].WallAvg * 1000f));
            PerfAndroidTrace.SetCounter("HBPerf.ResidentKB", batch.Summaries[row].Resident / 1024);
            PerfAndroidTrace.SetCounter("HBPerf.Hitches", m_HitchTotal);

            // 보통은 대기 30에서 멈춘다. 일시정지는 paused 줄이 꼭 나가야 해서 한 칸 더(31) 쓴다 — 지금 묶음 1 + 대기 31 = 풀 32.
            // 종료(final)는 다음 묶음을 빌리지 않으므로 늘 보낸다
            int limit = mode == CloseMode.Pause ? MaxQueuedBatches + 1 : MaxQueuedBatches;
            if (mode != CloseMode.Final && m_Output.PendingBatchCount >= limit)
            {
                // 쓰기가 밀렸다: 이 묶음의 이벤트를 버리고 요약 줄만 남긴 채 다음 1초를 같은 묶음에 이어 쌓는다
                m_WriterLagDropped += batch.EventCount;
                batch.ClearEvents();
                return;
            }

            if (m_WriterLagDropped > m_WriterLagDroppedReported)
            {
                AddEvent(PerfEventKind.WriterLag, null, null, m_WriterLagDropped - m_WriterLagDroppedReported);
                m_WriterLagDroppedReported = m_WriterLagDropped;
            }

            m_Output.SubmitBatch(batch);
            m_Batch = mode == CloseMode.Final ? null : RentBatch();
        }

        private long FillDropDeltas(long[] row)
        {
            long total = 0;
            for (int k = 0; k < SessionSchema.EventKindCount; k++)
            {
                long now = m_Queue.DroppedOf(k);
                row[k] = now - m_LastDropped[k];
                m_LastDropped[k] = now;
                total += row[k];
            }
            row[GapHitchChunks] = m_DroppedHitchChunks - m_LastDropped[GapHitchChunks];
            m_LastDropped[GapHitchChunks] = m_DroppedHitchChunks;
            row[GapWriterLag] = m_WriterLagDropped - m_LastDropped[GapWriterLag];
            m_LastDropped[GapWriterLag] = m_WriterLagDropped;
            return total + row[GapHitchChunks] + row[GapWriterLag];
        }

        private void RefreshDropTotals()
        {
            for (int k = 0; k < SessionSchema.EventKindCount; k++) m_DropTotals[k] = m_Queue.DroppedOf(k);
            m_DropTotals[GapHitchChunks] = m_DroppedHitchChunks;
            m_DropTotals[GapWriterLag] = m_WriterLagDropped;
        }

        // ---- 히치 그룹 ----

        public void SetScreenshotState(string state) => m_ScreenshotState = state;

        public void SetCaptureResult(int groupId, long frameIndex, float cpuMs)
        {
            if (groupId != m_GroupId) return;
            m_CaptureFrameIndex = frameIndex;
            m_CaptureCpuMs = cpuMs;
        }

        private void UpdateHitchGroup(bool hitch, in FrameSample s)
        {
            if (!m_InGroup)
            {
                if (!hitch) return;
                m_InGroup = true;
                m_GroupId++;
                m_ChunkIndex = 0;
                m_ChunkStartPending = false;
                // 첫 청크는 앞 HitchPreSeconds초를 링에서 참조한다. 칸 용량을 넘지 않게 앞쪽을 줄인다 (현재 프레임 포함)
                int start = m_Ring.FirstIndexAtOrAfter(s.ActiveMs - m_Config.HitchPreSeconds * 1000.0);
                int minStart = m_Ring.Count - m_ChunkCapacity;
                if (start < minStart) start = minStart;
                m_ChunkStartFrame = m_Ring.At(start).FrameIndex;
                m_ChunkStartActive = m_Ring.At(start).ActiveMs;
                m_GroupEndActive = s.ActiveMs + m_Config.HitchPostSeconds * 1000.0;
                m_ScreenshotState = null;
                m_CaptureFrameIndex = -1;
                m_CaptureCpuMs = 0;
                PerfAndroidTrace.Instant("HBPerf.Hitch");
                HitchGroupStarted?.Invoke(m_GroupId, s.FrameIndex);
            }
            else
            {
                if (m_ChunkStartPending)
                {
                    m_ChunkStartPending = false;
                    m_ChunkStartFrame = s.FrameIndex;
                    m_ChunkStartActive = s.ActiveMs;
                }
                if (hitch)
                {
                    m_GroupEndActive = s.ActiveMs + m_Config.HitchPostSeconds * 1000.0;
                    PerfAndroidTrace.Instant("HBPerf.Hitch");
                }
            }

            if (!hitch && s.ActiveMs >= m_GroupEndActive)
            {
                FinalizeChunk(EndedByPostElapsed, true, s.FrameIndex);
                return;
            }

            long framesInChunk = s.FrameIndex - m_ChunkStartFrame + 1;
            if (s.ActiveMs - m_ChunkStartActive >= m_Config.HitchMaxChunkSeconds * 1000.0 || framesInChunk >= m_ChunkCapacity)
                FinalizeChunk(EndedByChunkLimit, false, s.FrameIndex);
        }

        private void FinalizeChunk(string endedBy, bool groupEnds, long lastFrameIndex)
        {
            if (m_ChunkStartPending || lastFrameIndex < m_ChunkStartFrame)
            {
                // 이어진 청크에 아직 프레임이 없다
                if (groupEnds) m_InGroup = false;
                return;
            }

            FrameSnapshot slot = null;
            for (int i = 0; i < HitchSlotCount; i++)
            {
                if (m_HitchSlots[i].TryRent())
                {
                    slot = m_HitchSlots[i];
                    break;
                }
            }

            if (slot == null)
            {
                // 기다리지 않는다: 두 칸 모두 쓰는 중
                m_DroppedHitchChunks++;
                AddEvent(PerfEventKind.HitchChunk, endedBy, "dropped_no_slot", m_GroupId);
            }
            else
            {
                int start = m_Ring.FirstIndexOfFrame(m_ChunkStartFrame);
                slot.Count = m_Ring.CopyFrom(start, slot.Frames);
                slot.GroupId = m_GroupId;
                slot.ChunkIndex = m_ChunkIndex;
                slot.IsContinued = m_ChunkIndex > 0;
                slot.EndedBy = endedBy;
                slot.Screenshot = m_ScreenshotState;
                slot.CaptureFrameIndex = m_CaptureFrameIndex;
                slot.CaptureCpuMs = m_CaptureCpuMs;
                FillCommon(slot);
                m_Output.SubmitSnapshot(slot);
                m_PendingFlags |= PerfFrameFlags.SelfCostSnapshot;
                AddEvent(PerfEventKind.HitchChunk, endedBy, "submitted", m_GroupId);
            }

            if (groupEnds)
            {
                m_InGroup = false;
            }
            else
            {
                m_ChunkIndex++;
                m_ChunkStartPending = true;
            }
        }

        private void FillCommon(FrameSnapshot slot)
        {
            slot.OpenScopeCount = PerfScopes.CollectOpen(slot.OpenScopes);
            RefreshDropTotals();
            Array.Copy(m_DropTotals, slot.Gaps, slot.Gaps.Length);
        }

        // ---- SaveNow ----

        /// <summary>링의 최근 RingSeconds초 전부 + 메모를 수동 저장 칸에 복사해 넘긴다. 칸이 쓰는 중이면 거절 (기다리지 않음).</summary>
        public bool SaveNow(string memo, double raw)
        {
            if (m_Closed) return false;
            if (!m_ManualSlot.TryRent())
            {
                AddEvent(PerfEventKind.ManualSave, memo, "rejected_busy");
                return false;
            }

            int id = ++m_RequestId;
            double nowActive = m_Clock.ToActive(raw);
            int start = m_Ring.FirstIndexAtOrAfter(nowActive - m_Config.RingSeconds * 1000.0);
            m_ManualSlot.Count = m_Ring.CopyFrom(start, m_ManualSlot.Frames);
            m_ManualSlot.RequestId = id;
            m_ManualSlot.Memo = memo;
            m_ManualSlot.RequestedAtRawMs = raw;
            LastManualScreenshot = ManualScreenshotRequested?.Invoke(id, nowActive);
            m_ManualSlot.Screenshot = LastManualScreenshot;
            FillCommon(m_ManualSlot);
            m_Output.SubmitSnapshot(m_ManualSlot);
            m_PendingFlags |= PerfFrameFlags.SelfCostSnapshot;
            AddEvent(PerfEventKind.ManualSave, memo, "accepted", id);
            PerfAndroidTrace.Instant("HBPerf.SaveNow");
            return true;
        }
    }
}
