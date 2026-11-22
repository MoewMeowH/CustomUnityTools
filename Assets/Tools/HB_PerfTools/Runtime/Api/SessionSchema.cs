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
        public const string TempSuffix = ".tmp";
        public const string ScreenshotExtension = ".rgb";

        /// <summary>스크린샷 원본 파일 머리 (리틀 엔디언): 매직 4바이트 · 판 · 폭 · 높이 · graphicsUVStartsAtTop · 형식(0 = RGB24)</summary>
        public const uint ScreenshotMagic = 0x42525048; // "HPRB"
        public const int ScreenshotHeaderBytes = 4 + 4 + 4 + 4 + 4 + 4;
        public const int ScreenshotFormatRgb24 = 0;

        public const string AbnormalBackgroundEnd = "backgroundEnd";
        public const string AbnormalForegroundAbnormal = "foregroundAbnormal";

        public const string CounterAttribution = "lastCompleted";

        public static string EventKindName(PerfEventKind kind) => s_KindNames[(int)kind];

        private static readonly string[] s_KindNames =
        {
            "mark", "scope_begin", "scope_end", "scope_unclosed", "scope_overflow", "scope_unmatched_end",
            "scene", "pause", "resume", "low_memory", "quality", "hlog", "hitch_chunk", "manual_save",
            "census", "census_skipped_busy", "signal_state", "drop_notice", "write_error", "storage_limit",
            "writer_lag", "previous_abnormal_exit", "screenshot", "session_end", "api_wrong_thread"
        };

        internal static int EventKindCount => s_KindNames.Length;
    }

    /// <summary>events.ndjson의 kind. 순서는 <see cref="SessionSchema"/>의 이름 표와 같다.</summary>
    internal enum PerfEventKind : byte
    {
        Mark, ScopeBegin, ScopeEnd, ScopeUnclosed, ScopeOverflow, ScopeUnmatchedEnd,
        Scene, Pause, Resume, LowMemory, Quality, HLog, HitchChunk, ManualSave,
        Census, CensusSkippedBusy, SignalState, DropNotice, WriteError, StorageLimit,
        WriterLag, PreviousAbnormalExit, Screenshot, SessionEnd, ApiWrongThread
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

        ExcludedFromJudgement = SelfCostCensus | SelfCostSnapshot | SelfCostScreenshot | AppResumed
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
