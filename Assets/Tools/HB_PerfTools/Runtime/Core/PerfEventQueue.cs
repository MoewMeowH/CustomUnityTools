using System;
using System.Threading;

namespace HB.Perf
{
    /// <summary>events.ndjson 한 줄. 문자열은 참조만 들고, 자르기 · 이스케이프는 쓰기 스레드가 한다.</summary>
    internal struct PerfEvent
    {
        public PerfEventKind Kind;
        public double RawMs;
        public double ActiveMs;
        public int ThreadId;
        public long Seq;
        public string Text;
        /// <summary>보조 문자열 (상태 · 로그 원래 시각 등)</summary>
        public string Text2;
        public double Value;
    }

    internal interface IPerfEventSink
    {
        void Accept(ref PerfEvent e);
    }

    /// <summary>
    /// 아무 스레드 → 메인 스레드 이벤트 큐. High(256) · Normal(2,048) 고정 배열 두 벌 + 짧은 lock.
    /// 가득 차면 기다리지 않고 버리고 종류별 누락 수를 센다. 메인 스레드는 lock 안에서 배열만 맞바꾼다 (O(1)).
    /// Normal은 한 프레임에 최대 <see cref="NormalPerFrame"/>건만 넘기고 나머지는 다음 프레임으로 — 그동안은 맞바꾸지 않는다.
    /// </summary>
    internal sealed class PerfEventQueue
    {
        public const int HighCapacity = 256;
        public const int NormalCapacity = 2048;
        public const int NormalPerFrame = 512;

        private sealed class Lane
        {
            private readonly object m_Gate = new object();
            private PerfEvent[] m_Write;
            private int m_WriteCount;
            private PerfEvent[] m_Read;
            private int m_ReadStart, m_ReadCount;

            public Lane(int capacity)
            {
                m_Write = new PerfEvent[capacity];
                m_Read = new PerfEvent[capacity];
            }

            public bool TryAdd(ref PerfEvent e)
            {
                lock (m_Gate)
                {
                    if (m_WriteCount == m_Write.Length) return false;
                    m_Write[m_WriteCount++] = e;
                    return true;
                }
            }

            /// <summary>최대 max건을 sink로 넘긴다 (메인 스레드). 남은 수를 돌려준다.</summary>
            public int Drain(int max, IPerfEventSink sink)
            {
                if (m_ReadCount == 0)
                {
                    lock (m_Gate)
                    {
                        var t = m_Read;
                        m_Read = m_Write;
                        m_Write = t;
                        m_ReadCount = m_WriteCount;
                        m_WriteCount = 0;
                    }
                    m_ReadStart = 0;
                }

                int n = Math.Min(max, m_ReadCount);
                for (int i = 0; i < n; i++)
                {
                    ref var e = ref m_Read[m_ReadStart + i];
                    sink.Accept(ref e);
                    e = default; // 문자열 참조를 놓는다
                }
                m_ReadStart += n;
                m_ReadCount -= n;
                return m_ReadCount;
            }

            /// <summary>남은 것을 모두 버린다 (세션 종료 뒤).</summary>
            public void Clear()
            {
                lock (m_Gate)
                {
                    Array.Clear(m_Write, 0, m_WriteCount);
                    m_WriteCount = 0;
                }
                Array.Clear(m_Read, 0, m_Read.Length);
                m_ReadStart = m_ReadCount = 0;
            }
        }

        private readonly Lane m_High = new Lane(HighCapacity);
        private readonly Lane m_Normal = new Lane(NormalCapacity);
        private readonly long[] m_Dropped = new long[SessionSchema.EventKindCount];
        private readonly PerfClock m_Clock;
        private long m_Seq;

        public PerfEventQueue(PerfClock clock)
        {
            m_Clock = clock;
        }

        public long NextSeq() => Interlocked.Increment(ref m_Seq);

        /// <summary>아무 스레드. 가득 차면 false (누락 수에 더함).</summary>
        public bool Enqueue(bool high, PerfEventKind kind, string text, string text2 = null, double value = 0)
        {
            var e = new PerfEvent
            {
                Kind = kind,
                RawMs = m_Clock.RawNow(),
                ThreadId = Thread.CurrentThread.ManagedThreadId,
                Seq = NextSeq(),
                Text = text,
                Text2 = text2,
                Value = value
            };
            if ((high ? m_High : m_Normal).TryAdd(ref e)) return true;
            Interlocked.Increment(ref m_Dropped[(int)kind]);
            return false;
        }

        /// <summary>누적 누락 수 (종류별). 메인 스레드가 1초마다 앞 값과 비교한다.</summary>
        public long DroppedOf(int kind) => Interlocked.Read(ref m_Dropped[kind]);

        /// <summary>High는 전부, Normal은 최대 512건 (메인 스레드). 다음 프레임으로 넘긴 Normal 수를 돌려준다.</summary>
        public int Drain(IPerfEventSink sink)
        {
            while (m_High.Drain(HighCapacity, sink) > 0) { }
            return m_Normal.Drain(NormalPerFrame, sink);
        }

        /// <summary>종료 때 남은 것을 상한 없이 비운다.</summary>
        public void DrainAll(IPerfEventSink sink)
        {
            while (m_High.Drain(HighCapacity, sink) > 0) { }
            while (m_Normal.Drain(NormalCapacity, sink) > 0) { }
            // 맞바꾼 뒤 쓰기 쪽에 새로 들어온 것까지
            m_High.Drain(HighCapacity, sink);
            m_Normal.Drain(NormalCapacity, sink);
        }

        public void Clear()
        {
            m_High.Clear();
            m_Normal.Clear();
        }
    }
}
