using System;

namespace HB.Perf
{
    /// <summary>
    /// 최근 프레임 고정 배열 링 (메인 스레드 전용). 용량 = Clamp(RingSeconds × ExpectedMaxFps, 1800, 14400).
    /// 시간 창(ActiveMs)으로 읽는다. FPS가 예상보다 높으면 창보다 짧게 담긴다 — 복사 결과에 실제 담긴 범위를 적는다.
    /// </summary>
    internal sealed class FrameRing
    {
        public const int MinCapacity = 1800;
        public const int MaxCapacity = 14400;

        private readonly FrameSample[] m_Frames;
        private int m_Next;  // 다음에 쓸 칸
        private int m_Count;

        public FrameRing(int capacity)
        {
            m_Frames = new FrameSample[capacity];
        }

        public static int CapacityFor(float ringSeconds, int expectedMaxFps)
        {
            double wanted = Math.Ceiling(ringSeconds * (double)Math.Max(1, expectedMaxFps));
            return (int)Math.Max(MinCapacity, Math.Min(MaxCapacity, wanted));
        }

        public int Capacity => m_Frames.Length;
        public int Count => m_Count;

        public void Add(in FrameSample sample)
        {
            m_Frames[m_Next] = sample;
            m_Next = (m_Next + 1) % m_Frames.Length;
            if (m_Count < m_Frames.Length) m_Count++;
        }

        /// <summary>가장 최근 프레임 (Count &gt; 0일 때만).</summary>
        public ref FrameSample Latest => ref m_Frames[(m_Next - 1 + m_Frames.Length) % m_Frames.Length];

        /// <summary>오래된 쪽부터 i번째 (0 ≤ i &lt; Count).</summary>
        public ref FrameSample At(int i) => ref m_Frames[(m_Next - m_Count + i + m_Frames.Length * 2) % m_Frames.Length];

        /// <summary>ActiveMs ≥ fromActiveMs 인 가장 오래된 프레임의 순번 (없으면 Count).</summary>
        public int FirstIndexAtOrAfter(double fromActiveMs)
        {
            // ActiveMs는 단조 증가 — 이분 탐색
            int lo = 0, hi = m_Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (At(mid).ActiveMs < fromActiveMs) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>FrameIndex ≥ frameIndex 인 가장 오래된 프레임의 순번 (없으면 Count).</summary>
        public int FirstIndexOfFrame(long frameIndex)
        {
            int lo = 0, hi = m_Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (At(mid).FrameIndex < frameIndex) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>순번 [start, Count)를 dest 앞부터 복사한다 (최대 dest.Length — 넘치면 오래된 쪽을 버린다). 복사한 수.</summary>
        public int CopyFrom(int start, FrameSample[] dest)
        {
            int n = m_Count - start;
            if (n <= 0) return 0;
            if (n > dest.Length)
            {
                start += n - dest.Length;
                n = dest.Length;
            }

            int physical = (m_Next - m_Count + start + m_Frames.Length * 2) % m_Frames.Length;
            int first = Math.Min(n, m_Frames.Length - physical);
            Array.Copy(m_Frames, physical, dest, 0, first);
            if (n > first) Array.Copy(m_Frames, 0, dest, first, n - first);
            return n;
        }

        public void Clear()
        {
            m_Next = 0;
            m_Count = 0;
        }
    }
}
