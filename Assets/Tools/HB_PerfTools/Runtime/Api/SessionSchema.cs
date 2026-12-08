using System;

namespace HB.Perf
{
    /// <summary>
    /// 세션 파일 형식 상수. 쓰기(HB.Perf.Runtime)와 읽기(HB.Perf.Editor)가 같이 쓴다 — Editor는 Runtime을 참조하지 않으므로 여기에 둔다.
    /// </summary>
    internal static class SessionSchema
    {
        public const int SchemaVersion = 1;

        /// <summary>persistentDataPath 아래 세션 폴더들의 부모</summary>
        public const string RootFolder = "HBPerf";
        public const string SessionFolderTimeFormat = "yyyyMMdd_HHmmss";

        public const string LockFile = "session.lock";
        public const string HeaderFile = "header.json";
        public const string SummaryFile = "summary_1s.ndjson";
        public const string EventsFile = "events.ndjson";
        public const string AbnormalExitFile = "abnormal_exit.json";
        public const string HitchFolder = "hitches";
        public const string ManualFolder = "manual";
        public const string CensusFolder = "census";
        /// <summary>원격 snapshot 명령의 메모리 스냅샷 (memory/&lt;seq 4자리&gt;.snap, Memory Profiler 패키지로 연다)</summary>
        public const string MemorySnapshotFolder = "memory";
        public const string MemorySnapshotExtension = ".snap";
        public const string TempSuffix = ".tmp";
        public const string ScreenshotExtension = ".rgb";

        /// <summary>스크린샷 원본 파일 머리 (리틀 엔디언): 매직 4바이트 · 판 · 폭 · 높이 · graphicsUVStartsAtTop · 형식(0 = RGB24)</summary>
        public const uint ScreenshotMagic = 0x42525048; // "HPRB"
        public const int ScreenshotHeaderBytes = 4 + 4 + 4 + 4 + 4 + 4;
        public const int ScreenshotFormatRgb24 = 0;

        public const string AbnormalBackgroundEnd = "backgroundEnd";
        public const string AbnormalForegroundAbnormal = "foregroundAbnormal";

        public const string CounterAttribution = "lastCompleted";

        /// <summary>
        /// GPU 한 프레임 값이 최근 이만큼 프레임의 벽시계 합보다 크면 있을 수 없는 값으로 본다 (값이 몇 프레임 늦게 와도 그 안에 끝났어야 함).
        /// 기기에서 long.MaxValue ns · 수 초~수백 초가 한 프레임만 튀었다. 녹화(런타임)와 이전 세션 읽기(Editor)가 같이 쓴다.
        /// </summary>
        public const int GpuBoundFrames = 16;

        /// <summary>census/&lt;seq 4자리&gt;.json</summary>
        public static string CensusFileName(int seq) => seq.ToString("D4") + ".json";

        /// <summary>census 추적 타입의 정렬 기준: 크기가 0 아닌 항목이 있으면 bytes, 전부 0이면 count</summary>
        public const string CensusSortedByBytes = "bytes";
        public const string CensusSortedByCount = "count";

        /// <summary>Android PowerManager THERMAL_STATUS_* 이름 (0~6), 그 밖은 unknown</summary>
        public static string ThermalName(int status)
        {
            switch (status)
            {
                case 0: return "none";
                case 1: return "light";
                case 2: return "moderate";
                case 3: return "severe";
                case 4: return "critical";
                case 5: return "emergency";
                case 6: return "shutdown";
                default: return "unknown";
            }
        }

        public static string EventKindName(PerfEventKind kind) => s_KindNames[(int)kind];

        private static readonly string[] s_KindNames =
        {
            "mark", "scope_begin", "scope_end", "scope_unclosed", "scope_overflow", "scope_unmatched_end",
            "scene", "pause", "resume", "low_memory", "quality", "hlog", "hitch_chunk", "manual_save",
            "census", "census_skipped_busy", "signal_state", "drop_notice", "write_error", "storage_limit",
            "writer_lag", "previous_abnormal_exit", "screenshot", "session_end", "api_wrong_thread", "remote"
        };

        internal static int EventKindCount => s_KindNames.Length;
    }

    /// <summary>events.ndjson의 kind. 순서는 <see cref="SessionSchema"/>의 이름 표와 같다.</summary>
    internal enum PerfEventKind : byte
    {
        Mark, ScopeBegin, ScopeEnd, ScopeUnclosed, ScopeOverflow, ScopeUnmatchedEnd,
        Scene, Pause, Resume, LowMemory, Quality, HLog, HitchChunk, ManualSave,
        Census, CensusSkippedBusy, SignalState, DropNotice, WriteError, StorageLimit,
        WriterLag, PreviousAbnormalExit, Screenshot, SessionEnd, ApiWrongThread, Remote
    }

    /// <summary>프레임 표식. 녹화기 자체 비용(SelfCost*) · 복귀 첫 프레임은 히치 판정 · 중앙값에서 빠진다.</summary>
    [Flags]
    internal enum PerfFrameFlags : ushort
    {
        None = 0,
        SelfCostCensus = 1 << 0,
        SelfCostSnapshot = 1 << 1,
        SelfCostScreenshot = 1 << 2,
        AppResumed = 1 << 3,
        SceneLoading = 1 << 4,
        GcCollected = 1 << 5,
        Hitch = 1 << 6,
        /// <summary>기기 신호 폴링(binder IPC)이 기준보다 오래 걸림</summary>
        SelfCostSignals = 1 << 7,

        ExcludedFromJudgement = SelfCostCensus | SelfCostSnapshot | SelfCostScreenshot | AppResumed | SelfCostSignals
    }

    /// <summary>카운터 번호 = ValidMask 비트 위치. 헤더의 counters 배열도 이 순서.</summary>
    internal enum PerfCounter
    {
        CpuMain, CpuRender, CpuTotal, Gpu,
        DrawCalls, Batches, SetPassCalls, Triangles, Vertices,
        TotalUsed, GcUsed, GcReserved, Resident, RenderTextures,
        GcCollect, WaitForTargetFps, WaitForPresent,
        Count
    }
}
