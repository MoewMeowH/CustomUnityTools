namespace HB.Perf
{
    /// <summary>프레임 한 장의 표본. 비관리 고정 크기 — 링 · 스냅샷에 값으로 복사한다 (할당 0).</summary>
    internal struct FrameSample
    {
        public long FrameIndex;
        /// <summary>세션 시작 기준 원시 단조 시계(ms). 타임라인 X축.</summary>
        public double RawMs;
        /// <summary>RawMs − 누적 일시정지 시간. 링 창 · 히치 앞뒤 · 청크 · 1초 버킷은 이 값으로 센다.</summary>
        public double ActiveMs;
        /// <summary>지난 표본과 이번 표본의 시계 차 (timeScale 무관). 히치 판정은 이 값만 쓴다.</summary>
        public float WallDeltaMs;

        public float CpuMainMs, CpuRenderMs, CpuTotalMs, GpuMs, WaitTargetFpsMs, WaitPresentMs, GcCollectMs;
        public int DrawCalls, Batches, SetPassCalls;
        public long Triangles, Vertices;
        public long TotalUsedBytes, GcUsedBytes, GcReservedBytes, ResidentBytes, RtBytes;

        /// <summary>비트 = <see cref="PerfCounter"/>. 켜진 카운터만 값이 유효하다.</summary>
        public uint ValidMask;
        public ushort Flags;

        public bool Has(PerfFrameFlags flag) => (Flags & (ushort)flag) != 0;
        public bool IsValid(PerfCounter counter) => (ValidMask & (1u << (int)counter)) != 0;
    }
}
