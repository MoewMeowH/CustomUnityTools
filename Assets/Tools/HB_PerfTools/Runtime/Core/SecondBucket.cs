using System;

namespace HB.Perf
{
    /// <summary>summary_1s.ndjson 한 줄.</summary>
    internal struct SummaryData
    {
        /// <summary>버킷 시작 ActiveMs / 1000 (초)</summary>
        public double T;
        /// <summary>버킷을 닫은 시각 (RawMs)</summary>
        public double EndRawMs;
        public int N;
        public float WallAvg, WallMax, P1LowMs;
        public float CpuMainAvg, CpuMainMax, CpuRenderAvg, CpuRenderMax;
        public float GpuAvg, GpuMax;
        public int GpuValidN;
        public float DrawAvg, SetPassAvg;
        public long TotalMem, GcUsed, GcUsedDelta, Resident, RtBytes;
        public int GcCollectN;
        public float GcCollectMs;
        public int HitchN;
        public bool Paused;
        /// <summary>이 버킷 동안 다음 프레임으로 넘긴 Normal 이벤트 수 (프레임당 512건 상한)</summary>
        public int CarriedOverEvents;
        /// <summary>쓰기 스레드가 채운다: 직전 저널 flush와의 간격</summary>
        public float FlushLagMs;
        /// <summary>닫을 때의 기기 신호 마지막 값 (녹화 코어가 채운다)</summary>
        public DeviceSignalValues Signals;
    }

    /// <summary>
    /// 1초 버킷 (메인 스레드). 1% low = 구간 N프레임 WallDeltaMs를 느린 순으로 k = max(1, ceil(N × 0.01))개 평균.
    /// 느린 프레임은 위쪽 16개만 들고 있어 N ≤ 1600까지 정확하다 (할당 0).
    /// GPU 통계는 GPU 비트가 켜진 프레임만.
    /// </summary>
    internal sealed class SecondBucket
    {
        private const int TopSlow = 16;

        private readonly float[] m_Slowest = new float[TopSlow]; // 내림차순
        private int m_SlowCount;

        private double m_StartActive = -1;
        private int m_N, m_GpuN, m_DrawN, m_SetPassN, m_CpuMainN, m_CpuRenderN, m_GcCollectN, m_HitchN;
        private double m_WallSum, m_CpuMainSum, m_CpuRenderSum, m_GpuSum, m_DrawSum, m_SetPassSum, m_GcCollectMs;
        private float m_WallMax, m_CpuMainMax, m_CpuRenderMax, m_GpuMax;
        private long m_TotalMem, m_GcUsed, m_Resident, m_RtBytes;
        private bool m_HasGcUsed;
        private long m_PrevGcUsed;
        private bool m_HasPrevGcUsed;
        private long m_FirstGcUsed;
        private bool m_HasFirstGcUsed;

        public bool IsOpen => m_StartActive >= 0;
        public double StartActive => m_StartActive;
        public int Count => m_N;

        public void Open(double activeMs)
        {
            m_StartActive = activeMs;
            m_N = m_GpuN = m_DrawN = m_SetPassN = m_CpuMainN = m_CpuRenderN = m_GcCollectN = m_HitchN = 0;
            m_WallSum = m_CpuMainSum = m_CpuRenderSum = m_GpuSum = m_DrawSum = m_SetPassSum = m_GcCollectMs = 0;
            m_WallMax = m_CpuMainMax = m_CpuRenderMax = m_GpuMax = 0;
            m_SlowCount = 0;
            m_HasGcUsed = false;
            m_HasFirstGcUsed = false;
        }

        /// <summary>이 프레임을 넣고 나서 닫아야 하는지: 버킷 시작부터 1,000ms(Active)가 지났는지.</summary>
        public bool IsDue(double activeMs) => IsOpen && activeMs - m_StartActive >= 1000.0;

        public void Add(in FrameSample s, bool hitch)
        {
            m_N++;
            m_WallSum += s.WallDeltaMs;
            if (s.WallDeltaMs > m_WallMax) m_WallMax = s.WallDeltaMs;
            InsertSlow(s.WallDeltaMs);
            if (hitch) m_HitchN++;

            if (s.IsValid(PerfCounter.CpuMain)) { m_CpuMainN++; m_CpuMainSum += s.CpuMainMs; if (s.CpuMainMs > m_CpuMainMax) m_CpuMainMax = s.CpuMainMs; }
            if (s.IsValid(PerfCounter.CpuRender)) { m_CpuRenderN++; m_CpuRenderSum += s.CpuRenderMs; if (s.CpuRenderMs > m_CpuRenderMax) m_CpuRenderMax = s.CpuRenderMs; }
            if (s.IsValid(PerfCounter.Gpu)) { m_GpuN++; m_GpuSum += s.GpuMs; if (s.GpuMs > m_GpuMax) m_GpuMax = s.GpuMs; }
            if (s.IsValid(PerfCounter.DrawCalls)) { m_DrawN++; m_DrawSum += s.DrawCalls; }
            if (s.IsValid(PerfCounter.SetPassCalls)) { m_SetPassN++; m_SetPassSum += s.SetPassCalls; }
            if (s.IsValid(PerfCounter.GcCollect) && s.GcCollectMs > 0) { m_GcCollectN++; m_GcCollectMs += s.GcCollectMs; }

            if (s.IsValid(PerfCounter.TotalUsed)) m_TotalMem = s.TotalUsedBytes;
            if (s.IsValid(PerfCounter.Resident)) m_Resident = s.ResidentBytes;
            if (s.IsValid(PerfCounter.RenderTextures)) m_RtBytes = s.RtBytes;
            if (s.IsValid(PerfCounter.GcUsed))
            {
                m_GcUsed = s.GcUsedBytes;
                m_HasGcUsed = true;
                if (!m_HasFirstGcUsed) { m_FirstGcUsed = s.GcUsedBytes; m_HasFirstGcUsed = true; }
            }
        }

        /// <summary>버킷을 닫아 요약을 만든다. 닫은 뒤에는 다시 Open 해야 한다.</summary>
        public void Close(double endRawMs, bool paused, int carriedOver, out SummaryData d)
        {
            d = default;
            d.T = m_StartActive / 1000.0;
            d.EndRawMs = endRawMs;
            d.N = m_N;
            d.Paused = paused;
            d.CarriedOverEvents = carriedOver;
            d.HitchN = m_HitchN;
            if (m_N > 0)
            {
                d.WallAvg = (float)(m_WallSum / m_N);
                d.WallMax = m_WallMax;
                d.P1LowMs = OnePercentLow(m_N);
            }
            if (m_CpuMainN > 0) { d.CpuMainAvg = (float)(m_CpuMainSum / m_CpuMainN); d.CpuMainMax = m_CpuMainMax; }
            if (m_CpuRenderN > 0) { d.CpuRenderAvg = (float)(m_CpuRenderSum / m_CpuRenderN); d.CpuRenderMax = m_CpuRenderMax; }
            d.GpuValidN = m_GpuN;
            if (m_GpuN > 0) { d.GpuAvg = (float)(m_GpuSum / m_GpuN); d.GpuMax = m_GpuMax; }
            if (m_DrawN > 0) d.DrawAvg = (float)(m_DrawSum / m_DrawN);
            if (m_SetPassN > 0) d.SetPassAvg = (float)(m_SetPassSum / m_SetPassN);
            d.GcCollectN = m_GcCollectN;
            d.GcCollectMs = (float)m_GcCollectMs;
            d.TotalMem = m_TotalMem;
            d.Resident = m_Resident;
            d.RtBytes = m_RtBytes;
            if (m_HasGcUsed)
            {
                d.GcUsed = m_GcUsed;
                // 관리 힙 사용량 순증감 (할당량 아님 — 수거와 겹치면 0 · 음수)
                d.GcUsedDelta = m_GcUsed - (m_HasPrevGcUsed ? m_PrevGcUsed : m_FirstGcUsed);
                m_PrevGcUsed = m_GcUsed;
                m_HasPrevGcUsed = true;
            }
            m_StartActive = -1;
        }

        private void InsertSlow(float value)
        {
            if (m_SlowCount == TopSlow && value <= m_Slowest[TopSlow - 1]) return;
            int i = m_SlowCount < TopSlow ? m_SlowCount++ : TopSlow - 1;
            while (i > 0 && m_Slowest[i - 1] < value)
            {
                m_Slowest[i] = m_Slowest[i - 1];
                i--;
            }
            m_Slowest[i] = value;
        }

        internal static int SlowCountFor(int n) => Math.Max(1, (int)Math.Ceiling(n * 0.01));

        private float OnePercentLow(int n)
        {
            int k = Math.Min(SlowCountFor(n), m_SlowCount);
            double sum = 0;
            for (int i = 0; i < k; i++) sum += m_Slowest[i];
            return (float)(sum / k);
        }
    }
}
