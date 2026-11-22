using System;

namespace HB.Perf
{
    /// <summary>
    /// 히치 판정: WallDeltaMs &gt; max(HitchAbsoluteMs, 최근 유효 프레임 120개 중앙값 × HitchMultiplier).
    /// 중앙값 창에는 SelfCost* · AppResumed 프레임을 넣지 않는다. 히치 프레임은 넣는다 — 계속 느려지면 기준이 따라 올라가
    /// 히치가 그치는 것이 의도다 (지속 저하는 1초 요약으로 본다). 절대 기준은 그대로라 그것을 넘는 프레임은 늘 히치.
    /// 30개 미만이면 중앙값 없이 절대 기준만. 30프레임마다 미리 만든 배열에 복사해 삽입 정렬한다 (할당 0).
    /// </summary>
    internal sealed class HitchJudge
    {
        public const int Window = 120;
        public const int MinForMedian = 30;
        public const int RefreshEvery = 30;

        private readonly float m_AbsoluteMs;
        private readonly float m_Multiplier;
        private readonly float[] m_Recent = new float[Window];
        private readonly float[] m_Sorted = new float[Window];
        private int m_Next;
        private int m_Count;
        private int m_SinceRefresh;
        private float m_Median; // 0 = 아직 없음

        public HitchJudge(float absoluteMs, float multiplier)
        {
            m_AbsoluteMs = absoluteMs;
            m_Multiplier = multiplier;
        }

        public float Median => m_Median;
        public bool HasMedian => m_Median > 0;

        public float Threshold => HasMedian ? Math.Max(m_AbsoluteMs, m_Median * m_Multiplier) : m_AbsoluteMs;

        /// <summary>이 프레임이 히치인지 판정하고, 유효 프레임이면 중앙값 창에 넣는다 (판정은 넣기 전 기준).</summary>
        public bool Evaluate(float wallDeltaMs, PerfFrameFlags flags)
        {
            if ((flags & PerfFrameFlags.ExcludedFromJudgement) != 0) return false;

            bool hitch = wallDeltaMs > Threshold;
            Push(wallDeltaMs);
            return hitch;
        }

        private void Push(float value)
        {
            m_Recent[m_Next] = value;
            m_Next = (m_Next + 1) % Window;
            if (m_Count < Window) m_Count++;

            m_SinceRefresh++;
            if (m_Count < MinForMedian) return;
            if (m_Median > 0 && m_SinceRefresh < RefreshEvery) return;

            m_SinceRefresh = 0;
            Array.Copy(m_Recent, m_Sorted, m_Count);
            // Array.Sort(float[], int, int)는 Unity Mono에서 할당이 생긴다 — 120개뿐이라 삽입 정렬로 (30프레임마다)
            for (int i = 1; i < m_Count; i++)
            {
                float v = m_Sorted[i];
                int k = i - 1;
                while (k >= 0 && m_Sorted[k] > v)
                {
                    m_Sorted[k + 1] = m_Sorted[k];
                    k--;
                }
                m_Sorted[k + 1] = v;
            }
            int mid = m_Count >> 1;
            m_Median = (m_Count & 1) == 1 ? m_Sorted[mid] : (m_Sorted[mid - 1] + m_Sorted[mid]) * 0.5f;
        }
    }
}
