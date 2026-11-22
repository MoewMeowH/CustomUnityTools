using System.Diagnostics;

namespace HB.Perf
{
    /// <summary>
    /// 세션 시계. 모든 기록은 원시 단조 시계 RawMs(Stopwatch) 하나로 찍고, 일시정지 구간 표로 ActiveMs를 계산한다.
    /// RawNow는 아무 스레드, 일시정지 표(Begin/EndPause · ToActive)는 메인 스레드만 쓴다.
    /// </summary>
    internal sealed class PerfClock
    {
        private const int PauseHistory = 32;

        private struct PauseSpan
        {
            public double Start, End, PausedBefore;
        }

        private readonly long m_StartTimestamp;
        private readonly double m_MsPerTick;
        private readonly PauseSpan[] m_Pauses = new PauseSpan[PauseHistory];
        private int m_PauseCount; // 담긴 수 (최대 PauseHistory, 오래된 것부터 덮음)
        private int m_PauseNext;
        private double m_TotalPausedMs;
        private bool m_InPause;
        private double m_PauseStartRaw;

        public PerfClock() : this(Stopwatch.GetTimestamp()) { }

        public PerfClock(long startTimestamp)
        {
            m_StartTimestamp = startTimestamp;
            m_MsPerTick = 1000.0 / Stopwatch.Frequency;
        }

        public long StartTimestamp => m_StartTimestamp;
        public double TotalPausedMs => m_TotalPausedMs;
        public bool InPause => m_InPause;

        /// <summary>시험용 가상 시계: NaN이 아니면 RawNow가 이 값을 돌려준다.</summary>
        internal double ManualRawMs = double.NaN;

        public double RawNow() => double.IsNaN(ManualRawMs) ? RealNow() : ManualRawMs;

        /// <summary>가상 시계와 상관없는 실제 경과(ms) — 쓰기 지연 측정용.</summary>
        public double RealNow() => (Stopwatch.GetTimestamp() - m_StartTimestamp) * m_MsPerTick;

        public double ToRaw(long timestamp) => (timestamp - m_StartTimestamp) * m_MsPerTick;

        public void BeginPause(double raw)
        {
            if (m_InPause) return;
            m_InPause = true;
            m_PauseStartRaw = raw;
        }

        /// <summary>일시정지 길이(ms)를 돌려준다. 일시정지 중이 아니면 0.</summary>
        public double EndPause(double raw)
        {
            if (!m_InPause) return 0;
            m_InPause = false;
            double length = raw > m_PauseStartRaw ? raw - m_PauseStartRaw : 0;
            m_Pauses[m_PauseNext] = new PauseSpan { Start = m_PauseStartRaw, End = m_PauseStartRaw + length, PausedBefore = m_TotalPausedMs };
            m_PauseNext = (m_PauseNext + 1) % PauseHistory;
            if (m_PauseCount < PauseHistory) m_PauseCount++;
            m_TotalPausedMs += length;
            return length;
        }

        /// <summary>
        /// 원시 시각을 활성 시각으로. 일시정지 안에 찍힌 시각은 그 일시정지 시작 시각으로 접는다.
        /// 기억하는 일시정지(최근 32개)보다 오래된 시각은 가장 오래된 기록 기준으로 계산한다.
        /// </summary>
        public double ToActive(double raw)
        {
            if (m_InPause && raw >= m_PauseStartRaw) return m_PauseStartRaw - m_TotalPausedMs;

            double pausedBefore = m_TotalPausedMs;
            for (int i = 0; i < m_PauseCount; i++)
            {
                int index = (m_PauseNext - 1 - i + PauseHistory) % PauseHistory;
                ref var p = ref m_Pauses[index];
                if (raw >= p.End) break;
                if (raw >= p.Start) return p.Start - p.PausedBefore;
                pausedBefore = p.PausedBefore;
            }
            return raw - pausedBefore;
        }
    }
}
