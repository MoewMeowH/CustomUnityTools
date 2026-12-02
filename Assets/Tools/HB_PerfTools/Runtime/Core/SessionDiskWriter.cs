using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf
{
    internal enum WriteKind
    {
        Summary,
        Events,
        HitchChunk,
        Manual,
        Screenshot,
        Census,
        Header,
        Count
    }

    /// <summary>
    /// 세션 파일 쓰기 전용 백그라운드 스레드 하나. 메인 스레드는 제어 채널 · 1초 묶음 큐에 넣기만 하고 기다리지 않는다 (종료 때만 최대 1초).
    /// <list type="bullet">
    /// <item>시작 때(이 스레드): 이전 세션 비정상 종료 표시 → 보관 정리(현재 세션 제외, 세션 폴더 단위) → 세션 폴더 · lock · header.</item>
    /// <item>루프마다 1초 저널(summary · events)을 먼저 쓰고 flush. 큰 파일은 256KB 조각으로 쓰고 조각 사이에 대기 중인 저널부터 쓴다.</item>
    /// <item>쓰기 예외는 앱으로 던지지 않는다. 파일 종류별로 연속 3번 실패하면 그 종류를 세션 동안 끈다.</item>
    /// <item>저장 한도는 예산을 나눈다: 큰 파일(히치 · 수동 저장 · 스크린샷) 바이트가 MaxStorageMB를 넘으면 큰 파일만 멈춘다.
    /// 저널 바이트가 MaxStorageMB를 넘으면 Mark · 스코프 이벤트부터 버리고 누락 수만 남긴다 (1초 요약은 계속).</item>
    /// <item>칸(스냅샷 · 스크린샷 · 묶음)은 성공 · 실패 · 종료 어느 경우든 finally로 반환한다.</item>
    /// </list>
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal sealed class SessionDiskWriter : IRecorderOutput, ICensusOutput
    {
        public const int ChunkChars = 256 * 1024;
        public const int FailuresToDisable = 3;
        private const int BatchQueueCapacity = 64;
        private const int ControlCapacity = 16;

        private enum ControlType : byte
        {
            Snapshot,
            Screenshot,
            Census
        }

        private struct ControlItem
        {
            public ControlType Type;
            public object Payload;
        }

        private static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false);

        // 아직 도는 쓰기 스레드의 세션 폴더. 종료 대기가 시간을 넘긴 앞 세션을 새 세션이 복구 · 정리하지 않게 한다 (Domain Reload를 끈 재진입)
        private static readonly object s_LiveGate = new object();
        private static readonly HashSet<string> s_LiveSessionDirs = new HashSet<string>(StringComparer.Ordinal);

        private readonly string m_Root;
        private readonly string m_SessionName;
        private readonly string m_SessionDir;
        private readonly string m_HeaderBody;
        private readonly int m_MaxSessions;
        private readonly long m_MaxStorageBytes;
        private readonly PerfClock m_Clock;
        private readonly PerfEventQueue m_Seq;

        private readonly object m_Gate = new object();
        private readonly SecondBatch[] m_Batches = new SecondBatch[BatchQueueCapacity];
        private int m_BatchHead, m_BatchCount;
        private readonly ControlItem[] m_Control = new ControlItem[ControlCapacity];
        private int m_ControlHead, m_ControlCount;
        private int m_PendingBatches;
        private int m_FlushRequested;
        private int m_StopRequested;
        private volatile bool m_Dead;
        private string m_FinalTail;

        private readonly AutoResetEvent m_Signal = new AutoResetEvent(false);
        private Thread m_Thread;

        // 쓰기 스레드 전용
        private readonly PerfJsonWriter m_Json = new PerfJsonWriter();
        private readonly PerfJsonWriter m_JournalJson = new PerfJsonWriter(16 * 1024);
        private readonly int[] m_Failures = new int[(int)WriteKind.Count];
        private readonly bool[] m_Disabled = new bool[(int)WriteKind.Count];
        private StreamWriter m_Summary, m_Events;
        // 큰 파일(히치 · 수동 저장 · 스크린샷)과 저널(summary · events)은 MaxStorageMB 예산을 따로 쓴다
        private long m_BigBytes;
        private long m_JournalBytes;
        private bool m_StorageLimitHit;
        private bool m_JournalLimitHit;
        private bool m_SummaryUnflushed, m_EventsUnflushed;
        private double m_LastFlushRaw = -1;
        private string m_PreviousSessionJson;
        private string m_PreviousAbnormalId;
        private string m_PreviousAbnormalKind;
        private byte[] m_Rgb;
        private bool m_InBigWrite;
        private CensusFileBuilder m_CensusBuilder;
        private PerfJsonWriter m_LogcatJson;

        // 원격 명령 (PerfRemote) — 쓰기 스레드에서 부른다. 시작 전에 정한다
        /// <summary>수동 저장 파일 결과 (requestId, "written" · "failed:…")</summary>
        internal Action<int, string> ManualSaveWritten;
        /// <summary>수동 저장 스크린샷 결과 (requestId, "written" · "skipped:…" · "failed:…")</summary>
        internal Action<int, string> ManualScreenshotWritten;
        /// <summary>인구 조사 파일 결과 (seq, "written" · "skipped:…" · "failed:…")</summary>
        internal Action<int, string> CensusWritten;
        /// <summary>null이 아니면 1초 요약마다 logcat(LogcatTag)에 {LogcatFields,"s":{요약}} 한 줄 (Android만)</summary>
        internal string LogcatFields;
        internal string LogcatTag;

        // 시험용 (internal)
        /// <summary>true를 돌려주면 그 쓰기에서 IOException을 던진다.</summary>
        internal Func<WriteKind, bool> FailInjector;
        /// <summary>true를 돌려주면 그 저널의 Flush에서 IOException을 던진다.</summary>
        internal Func<WriteKind, bool> FlushFailInjector;
        /// <summary>큰 파일 조각마다 쉬는 시간(ms)</summary>
        internal int SlowChunkMs;

        public SessionDiskWriter(string root, string sessionName, string headerBody, int maxSessions, long maxStorageBytes,
            PerfClock clock, PerfEventQueue seqSource)
        {
            m_Root = root;
            m_SessionName = sessionName;
            m_SessionDir = Path.Combine(root, sessionName);
            m_HeaderBody = headerBody;
            m_MaxSessions = Math.Max(1, maxSessions);
            m_MaxStorageBytes = Math.Max(1, maxStorageBytes);
            m_Clock = clock;
            m_Seq = seqSource;
        }

        public string SessionDir => m_SessionDir;
        public bool IsRunning => m_Thread != null && m_Thread.IsAlive;
        internal bool IsDisabled(WriteKind kind) => Volatile.Read(ref m_Disabled[(int)kind]);
        internal long BigBytesWritten => Interlocked.Read(ref m_BigBytes);
        internal long JournalBytesWritten => Interlocked.Read(ref m_JournalBytes);
        internal bool StorageLimitHit => Volatile.Read(ref m_StorageLimitHit);
        internal bool JournalLimitHit => Volatile.Read(ref m_JournalLimitHit);
        internal int Failures(WriteKind kind) => Volatile.Read(ref m_Failures[(int)kind]);

        public static string NewSessionName(DateTime localNow)
        {
            return localNow.ToString(SessionSchema.SessionFolderTimeFormat, System.Globalization.CultureInfo.InvariantCulture) + "_" +
                   Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        public void Start()
        {
            lock (s_LiveGate) s_LiveSessionDirs.Add(m_SessionDir);
            m_Thread = new Thread(Run) { IsBackground = true, Name = "HBPerf.Writer" };
            m_Thread.Start();
        }

        // ---- IRecorderOutput (메인 스레드) ----

        public int PendingBatchCount => Volatile.Read(ref m_PendingBatches);

        public void SubmitBatch(SecondBatch batch)
        {
            if (m_Dead)
            {
                // 쓰기 스레드가 시작부터 실패해 끝났다 — 칸을 바로 돌려준다
                batch.Release();
                return;
            }
            lock (m_Gate)
            {
                // 묶음 풀(32)이 큐 용량(64)보다 작아 넘치지 않는다
                m_Batches[(m_BatchHead + m_BatchCount) % BatchQueueCapacity] = batch;
                m_BatchCount++;
            }
            Interlocked.Increment(ref m_PendingBatches);
            m_Signal.Set();
        }

        public void SubmitSnapshot(FrameSnapshot snapshot) => SubmitControl(ControlType.Snapshot, snapshot);

        public void SubmitScreenshot(ScreenshotBuffer buffer) => SubmitControl(ControlType.Screenshot, buffer);

        public void SubmitCensus(CensusResult result) => SubmitControl(ControlType.Census, result);

        private void SubmitControl(ControlType type, object payload)
        {
            if (m_Dead)
            {
                ReleasePayload(new ControlItem { Type = type, Payload = payload });
                return;
            }
            lock (m_Gate)
            {
                // 칸 수(히치 2 · 수동 1 · 스크린샷 1 · Census 1)가 정해져 있어 넘치지 않는다
                m_Control[(m_ControlHead + m_ControlCount) % ControlCapacity] = new ControlItem { Type = type, Payload = payload };
                m_ControlCount++;
            }
            m_Signal.Set();
        }

        public void RequestFlush()
        {
            Interlocked.Exchange(ref m_FlushRequested, 1);
            m_Signal.Set();
        }

        /// <summary>종료 요청 (메인 스레드). finalTail = 헤더 끝에 덧붙일 JSON 필드들 (앞 쉼표 없이).</summary>
        public void RequestStop(string finalTail)
        {
            Volatile.Write(ref m_FinalTail, finalTail);
            Interlocked.Exchange(ref m_StopRequested, 1);
            m_Signal.Set();
        }

        public bool Join(int timeoutMs) => m_Thread == null || m_Thread.Join(timeoutMs);

        // ---- 쓰기 스레드 ----

        private void Run()
        {
            try
            {
                Initialize();
                while (true)
                {
                    m_Signal.WaitOne(250);
                    if (Volatile.Read(ref m_StopRequested) != 0) break;
                    WritePendingJournal();
                    while (TryTakeControl(out var item))
                    {
                        WriteControl(item);
                        WritePendingJournal();
                        if (Volatile.Read(ref m_StopRequested) != 0) break;
                    }
                    if (Volatile.Read(ref m_StopRequested) != 0) break;
                    if (Interlocked.Exchange(ref m_FlushRequested, 0) != 0) FlushJournal();
                }
                Finish();
            }
            catch (Exception e)
            {
                // 앱으로 던지지 않는다. 남은 칸은 반환해 메인 스레드가 막히지 않게
                m_Dead = true;
                SafeWriteError(WriteKind.Header, e);
                ReleaseAllQueued();
                // 세션 폴더를 못 만들었으면 위 기록도 남지 않는다 — 녹화가 멈춘 것을 콘솔 · logcat에 한 번은 알린다
                try { UnityEngine.Debug.LogWarning($"[HBPerf] Recording writer stopped ({e.GetType().Name}: {e.Message}). Session: {m_SessionDir}"); }
                catch (Exception) { }
            }
            finally
            {
                CloseStreams();
                lock (s_LiveGate) s_LiveSessionDirs.Remove(m_SessionDir);
            }
        }

        private bool TryTakeBatch(out SecondBatch batch)
        {
            lock (m_Gate)
            {
                if (m_BatchCount == 0)
                {
                    batch = null;
                    return false;
                }
                batch = m_Batches[m_BatchHead];
                m_Batches[m_BatchHead] = null;
                m_BatchHead = (m_BatchHead + 1) % BatchQueueCapacity;
                m_BatchCount--;
                return true;
            }
        }

        private bool TryTakeControl(out ControlItem item)
        {
            lock (m_Gate)
            {
                if (m_ControlCount == 0)
                {
                    item = default;
                    return false;
                }
                item = m_Control[m_ControlHead];
                m_Control[m_ControlHead] = default;
                m_ControlHead = (m_ControlHead + 1) % ControlCapacity;
                m_ControlCount--;
                return true;
            }
        }

        private void ReleaseAllQueued()
        {
            while (TryTakeBatch(out var b))
            {
                b.Release();
                Interlocked.Decrement(ref m_PendingBatches);
            }
            while (TryTakeControl(out var c)) ReleasePayload(c);
        }

        private static void ReleasePayload(ControlItem item)
        {
            if (item.Payload is FrameSnapshot s) s.Release();
            else if (item.Payload is ScreenshotBuffer sb) sb.Release();
            else if (item.Payload is CensusResult c) c.Release();
        }

        // ---- 시작 ----

        private void Initialize()
        {
            Directory.CreateDirectory(m_Root);
            MarkPreviousSessions();
            ApplyRetention();

            Directory.CreateDirectory(m_SessionDir);
            File.WriteAllBytes(Path.Combine(m_SessionDir, SessionSchema.LockFile), Array.Empty<byte>());
            WriteHeader(false);
            OpenStreams();

            if (m_PreviousAbnormalId != null)
                WriteWriterEvent(PerfEventKind.PreviousAbnormalExit, m_PreviousAbnormalId, m_PreviousAbnormalKind, 0);
        }

        private List<string> ListOtherSessions()
        {
            var result = new List<string>();
            foreach (var dir in Directory.GetDirectories(m_Root))
            {
                string name = Path.GetFileName(dir);
                if (name == m_SessionName || !LooksLikeSession(name)) continue;
                bool live;
                lock (s_LiveGate) live = s_LiveSessionDirs.Contains(Path.Combine(m_Root, name));
                if (live) continue;
                result.Add(dir);
            }
            // 이름 앞부분이 시작 시각이라 이름순 = 시간순
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        internal static bool LooksLikeSession(string name)
        {
            // yyyyMMdd_HHmmss_xxxxxx
            if (name.Length < 16 || name[8] != '_') return false;
            for (int i = 0; i < 15; i++)
            {
                if (i == 8) continue;
                if (name[i] < '0' || name[i] > '9') return false;
            }
            return true;
        }

        /// <summary>
        /// 이전 세션 폴더에 session.lock이 남아 있으면 비정상 종료 — abnormal_exit.json을 쓰고 lock을 지운다.
        /// summary 마지막 줄이 paused: true면 backgroundEnd(일시정지 중 종료), 아니면 foregroundAbnormal.
        /// </summary>
        private void MarkPreviousSessions()
        {
            var sessions = ListOtherSessions();
            for (int i = 0; i < sessions.Count; i++)
            {
                string dir = sessions[i];
                string lockPath = Path.Combine(dir, SessionSchema.LockFile);
                bool isLatest = i == sessions.Count - 1;
                if (!File.Exists(lockPath))
                {
                    if (isLatest) m_PreviousSessionJson = "{\"id\":\"" + Path.GetFileName(dir) + "\",\"abnormalExit\":false}";
                    continue;
                }

                try
                {
                    ReadLastSummary(Path.Combine(dir, SessionSchema.SummaryFile), out string lastT, out bool paused);
                    string kind = paused ? SessionSchema.AbnormalBackgroundEnd : SessionSchema.AbnormalForegroundAbnormal;
                    var j = new PerfJsonWriter(512);
                    j.BeginObject()
                        .Field("schemaVersion", SessionSchema.SchemaVersion)
                        .Field("kind", kind);
                    j.Field("detectedAtUtc", DateTime.UtcNow.ToString("o"));
                    j.Field("detectedBySession", m_SessionName);
                    // summary가 없으면 -1
                    j.Key("lastFlushT").RawJson(lastT ?? "-1");
                    j.EndObject().EndLine();
                    WriteAllAtomic(Path.Combine(dir, SessionSchema.AbnormalExitFile), j.ToString());
                    File.Delete(lockPath);
                    if (isLatest)
                    {
                        m_PreviousAbnormalId = Path.GetFileName(dir);
                        m_PreviousAbnormalKind = kind;
                        m_PreviousSessionJson = "{\"id\":\"" + m_PreviousAbnormalId + "\",\"abnormalExit\":true,\"kind\":\"" + kind + "\"}";
                    }
                }
                catch (Exception)
                {
                    // 다음 실행에서 다시 본다
                }
            }
        }

        /// <summary>summary 마지막 완전한 줄의 t 값(원문)과 paused를 읽는다. 잘린 마지막 줄은 건너뛴다.</summary>
        internal static void ReadLastSummary(string path, out string lastT, out bool paused)
        {
            lastT = null;
            paused = false;
            if (!File.Exists(path)) return;

            string tail;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long start = Math.Max(0, fs.Length - 8192);
                fs.Seek(start, SeekOrigin.Begin);
                var bytes = new byte[fs.Length - start];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = fs.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                tail = s_Utf8.GetString(bytes, 0, read);
            }

            var lines = tail.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length < 2 || line[0] != '{' || line[line.Length - 1] != '}') continue;
                paused = line.Contains("\"paused\":true");
                int k = line.IndexOf("\"t\":", StringComparison.Ordinal);
                if (k >= 0)
                {
                    int s = k + 4, e = s;
                    while (e < line.Length && line[e] != ',' && line[e] != '}') e++;
                    lastT = line.Substring(s, e - s);
                }
                return;
            }
        }

        /// <summary>현재 세션을 빼고 오래된 세션 폴더부터 지워 MaxSessions · MaxStorageMB를 맞춘다.</summary>
        private void ApplyRetention()
        {
            var sessions = ListOtherSessions();
            var sizes = new long[sessions.Count];
            long total = 0;
            for (int i = 0; i < sessions.Count; i++)
            {
                sizes[i] = DirectorySize(sessions[i]);
                total += sizes[i];
            }

            int keepMax = m_MaxSessions - 1; // 현재 세션 자리
            int index = 0;
            while (index < sessions.Count && (sessions.Count - index > keepMax || total > m_MaxStorageBytes))
            {
                try
                {
                    Directory.Delete(sessions[index], true);
                    total -= sizes[index];
                }
                catch (Exception)
                {
                    // 지울 수 없는 폴더는 남긴다
                }
                index++;
            }
        }

        /// <summary>세션 폴더 크기. 원격 메모리 스냅샷(memory/)은 세지 않는다 — 수백 MB라 세면 스냅샷 한 번에 이전 세션이 모두 지워진다
        /// (스냅샷은 세션 폴더와 함께 Max Sessions로 지워진다).</summary>
        internal static long DirectorySize(string dir)
        {
            long size = 0;
            try
            {
                string memory = Path.Combine(dir, SessionSchema.MemorySnapshotFolder) + Path.DirectorySeparatorChar;
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (f.StartsWith(memory, StringComparison.Ordinal)) continue;
                    try { size += new FileInfo(f).Length; }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return size;
        }

        private void OpenStreams()
        {
            m_Summary = OpenAppend(SessionSchema.SummaryFile);
            m_Events = OpenAppend(SessionSchema.EventsFile);
        }

        private StreamWriter OpenAppend(string file)
        {
            var fs = new FileStream(Path.Combine(m_SessionDir, file), FileMode.Append, FileAccess.Write, FileShare.Read);
            return new StreamWriter(fs, s_Utf8, 16 * 1024);
        }

        private void CloseStreams()
        {
            try { m_Summary?.Dispose(); } catch (Exception) { }
            try { m_Events?.Dispose(); } catch (Exception) { }
            m_Summary = m_Events = null;
        }

        // ---- 헤더 ----

        private bool WriteHeader(bool final)
        {
            var j = m_Json;
            j.Clear();
            j.RawJson("{").RawJson(m_HeaderBody);
            if (m_PreviousSessionJson != null) j.RawJson(",\"previousSession\":").RawJson(m_PreviousSessionJson);
            if (final)
            {
                string tail = Volatile.Read(ref m_FinalTail);
                if (!string.IsNullOrEmpty(tail)) j.RawJson(",").RawJson(tail);
                j.RawJson(",\"storageLimitHit\":").RawJson(m_StorageLimitHit ? "true" : "false");
                j.RawJson(",\"journalLimitHit\":").RawJson(m_JournalLimitHit ? "true" : "false");
                j.RawJson(",\"disabledWrites\":[");
                bool first = true;
                for (int k = 0; k < (int)WriteKind.Count; k++)
                {
                    if (!m_Disabled[k]) continue;
                    j.RawJson(first ? "\"" : ",\"").RawJson(((WriteKind)k).ToString()).RawJson("\"");
                    first = false;
                }
                j.RawJson("]");
            }
            j.RawJson(final ? ",\"cleanExit\":true}" : ",\"cleanExit\":false}").EndLine();

            string path = Path.Combine(m_SessionDir, SessionSchema.HeaderFile);
            try
            {
                CheckInjected(WriteKind.Header);
                string tmp = path + SessionSchema.TempSuffix;
                using (var w = new StreamWriter(tmp, false, s_Utf8)) j.WriteTo(w);
                ReplaceFile(tmp, path);
                OnWriteSuccess(WriteKind.Header);
                return true;
            }
            catch (Exception e)
            {
                j.Clear();
                OnWriteFailure(WriteKind.Header, e);
                return false;
            }
        }

        /// <summary>덮어쓰기 교체. File.Replace가 안 되는 플랫폼이면 지우고 옮긴다.</summary>
        private static void ReplaceFile(string tmp, string path)
        {
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                return;
            }
            try
            {
                File.Replace(tmp, path, null);
            }
            catch (PlatformNotSupportedException)
            {
                File.Delete(path);
                File.Move(tmp, path);
            }
        }

        private void WriteAllAtomic(string path, string text)
        {
            string tmp = path + SessionSchema.TempSuffix;
            File.WriteAllText(tmp, text, s_Utf8);
            ReplaceFile(tmp, path);
        }

        // ---- 끝 ----

        /// <summary>
        /// 종료: 저널 → header(cleanExit) · lock 삭제를 먼저 하고, 남은 큰 파일은 그 뒤에 쓴다.
        /// 메인 스레드의 종료 대기(1초)가 큰 파일 때문에 넘어가도 정상 종료가 비정상으로 표시되지 않게.
        /// </summary>
        private void Finish()
        {
            WritePendingJournal();
            FlushJournal();
            // 헤더 교체가 성공했을 때만 lock을 지운다 — 실패하면 다음 실행이 비정상 종료로 본다
            if (WriteHeader(true))
            {
                try { File.Delete(Path.Combine(m_SessionDir, SessionSchema.LockFile)); }
                catch (Exception e) { OnWriteFailure(WriteKind.Header, e); }
            }
            while (TryTakeControl(out var item)) WriteControl(item);
            WritePendingJournal();
            FlushJournal();
        }

        // ---- 저널 ----

        private void WritePendingJournal()
        {
            bool wrote = false;
            while (TryTakeBatch(out var batch))
            {
                try
                {
                    WriteBatch(batch);
                }
                finally
                {
                    batch.Release();
                    Interlocked.Decrement(ref m_PendingBatches);
                }
                wrote = true;
            }
            if (wrote) FlushJournal();
        }

        private void WriteBatch(SecondBatch batch)
        {
            double now = m_Clock.RealNow();
            float lag = m_LastFlushRaw < 0 ? 0f : (float)(now - m_LastFlushRaw);

            if (!IsDisabled(WriteKind.Summary))
            {
                try
                {
                    CheckInjected(WriteKind.Summary);
                    EnsureStream(ref m_Summary, SessionSchema.SummaryFile);
                    var j = m_JournalJson;
                    j.Clear();
                    for (int i = 0; i < batch.SummaryCount; i++)
                    {
                        ref var d = ref batch.Summaries[i];
                        d.FlushLagMs = lag;
                        AppendSummary(j, ref d, batch.Dropped[i]);
                    }
                    WriteCounted(j, m_Summary, false);
                    // 성공 처리는 Flush까지 된 뒤 (버퍼에만 들어간 것은 성공이 아니다)
                    m_SummaryUnflushed = true;
                }
                catch (Exception e)
                {
                    DropStream(ref m_Summary);
                    OnWriteFailure(WriteKind.Summary, e);
                }
            }

            // logcat 줄(원격 토큰이 실리는 유일한 길)은 요약 파일 쓰기가 실패 · 꺼져도 나간다
            if (LogcatFields != null)
            {
                for (int i = 0; i < batch.SummaryCount; i++) WriteLogcatSummary(ref batch.Summaries[i], batch.Dropped[i]);
            }

            if (!IsDisabled(WriteKind.Events) && batch.EventCount > 0)
            {
                try
                {
                    CheckInjected(WriteKind.Events);
                    EnsureStream(ref m_Events, SessionSchema.EventsFile);
                    var j = m_JournalJson;
                    j.Clear();
                    int journalDropped = 0;
                    bool limitReached = false;
                    for (int i = 0; i < batch.EventCount; i++)
                    {
                        ref var e = ref batch.Events[i];
                        // 저널 예산을 넘으면 Mark · 스코프부터 버린다 (오류 · 씬 · 히치 · 수동 저장 등은 계속)
                        if (IsJournalDroppable(e.Kind) && Interlocked.Read(ref m_JournalBytes) + j.Length > m_MaxStorageBytes)
                        {
                            journalDropped++;
                            limitReached = true;
                            continue;
                        }
                        AppendEvent(j, ref e);
                        if (j.Length >= ChunkChars) WriteCounted(j, m_Events, false);
                    }
                    WriteCounted(j, m_Events, false);
                    m_EventsUnflushed = true;
                    if (limitReached && !m_JournalLimitHit)
                    {
                        m_JournalLimitHit = true;
                        WriteWriterEvent(PerfEventKind.StorageLimit, "journal", null, m_MaxStorageBytes);
                    }
                    if (journalDropped > 0) WriteWriterEvent(PerfEventKind.DropNotice, "journal_limit", null, journalDropped);
                }
                catch (Exception e)
                {
                    DropStream(ref m_Events);
                    OnWriteFailure(WriteKind.Events, e);
                }
            }
        }

        internal static bool IsJournalDroppable(PerfEventKind kind) =>
            kind == PerfEventKind.Mark || kind == PerfEventKind.ScopeBegin || kind == PerfEventKind.ScopeEnd;

        private void FlushJournal()
        {
            bool summaryOk = FlushOne(ref m_Summary, WriteKind.Summary, ref m_SummaryUnflushed);
            FlushOne(ref m_Events, WriteKind.Events, ref m_EventsUnflushed);
            // flushLagMs 기준은 마지막으로 성공한 요약 flush
            if (summaryOk) m_LastFlushRaw = m_Clock.RealNow();
        }

        private bool FlushOne(ref StreamWriter stream, WriteKind kind, ref bool unflushed)
        {
            if (stream == null) return false;
            try
            {
                var injector = FlushFailInjector;
                if (injector != null && injector(kind)) throw new IOException("HBPerf test: injected flush failure (" + kind + ")");
                stream.Flush();
                if (unflushed) OnWriteSuccess(kind);
                return true;
            }
            catch (Exception e)
            {
                DropStream(ref stream);
                OnWriteFailure(kind, e);
                return false;
            }
            finally
            {
                unflushed = false;
            }
        }

        private void EnsureStream(ref StreamWriter stream, string file)
        {
            if (stream == null) stream = OpenAppend(file);
        }

        private static void DropStream(ref StreamWriter stream)
        {
            try { stream?.Dispose(); } catch (Exception) { }
            stream = null;
        }

        private void WriteCounted(PerfJsonWriter j, TextWriter w, bool bigFile)
        {
            // 대부분 ASCII — 문자 수로 센다
            if (bigFile) Interlocked.Add(ref m_BigBytes, j.Length);
            else Interlocked.Add(ref m_JournalBytes, j.Length);
            j.WriteTo(w);
        }

        private static void AppendSummary(PerfJsonWriter j, ref SummaryData d, long[] dropped)
        {
            AppendSummaryObject(j, ref d, dropped);
            j.EndLine();
        }

        /// <summary>요약 줄을 logcat에도 쓴다 (원격 명령이 켜졌을 때). 토큰은 이 줄에만 실린다.</summary>
        private void WriteLogcatSummary(ref SummaryData d, long[] dropped)
        {
            try
            {
                if (m_LogcatJson == null) m_LogcatJson = new PerfJsonWriter(2 * 1024);
                var j = m_LogcatJson;
                j.Clear();
                j.BeginObject().RawJson(LogcatFields).Key("s");
                AppendSummaryObject(j, ref d, dropped);
                j.EndObject();
                PerfLogcat.Info(LogcatTag, j.ToString());
            }
            catch (Exception)
            {
                // logcat 한 줄 실패는 녹화에 영향을 주지 않는다
            }
        }

        private static void AppendSummaryObject(PerfJsonWriter j, ref SummaryData d, long[] dropped)
        {
            j.BeginObject()
                .Field("t", d.T)
                .Field("endRaw", d.EndRawMs)
                .Field("n", d.N)
                .Field("wallAvg", d.WallAvg)
                .Field("wallMax", d.WallMax)
                .Field("p1LowMs", d.P1LowMs)
                .Field("cpuMainAvg", d.CpuMainAvg)
                .Field("cpuMainMax", d.CpuMainMax)
                .Field("cpuRenderAvg", d.CpuRenderAvg)
                .Field("cpuRenderMax", d.CpuRenderMax)
                .Field("gpuAvg", d.GpuAvg)
                .Field("gpuMax", d.GpuMax)
                .Field("gpuValidN", d.GpuValidN)
                .Field("drawAvg", d.DrawAvg, 1)
                .Field("setPassAvg", d.SetPassAvg, 1)
                .Field("totalMem", d.TotalMem)
                .Field("gcUsed", d.GcUsed)
                .Field("gcUsedDelta", d.GcUsedDelta)
                .Field("gcCollectN", d.GcCollectN)
                .Field("gcCollectMs", d.GcCollectMs)
                .Field("resident", d.Resident)
                .Field("rtBytes", d.RtBytes)
                .Field("hitchN", d.HitchN)
                .Field("carriedOverEvents", d.CarriedOverEvents)
                .Field("flushLagMs", d.FlushLagMs, 1)
                .Field("paused", d.Paused);
            // 기기 신호 (-1 = 값 없음)
            ref var g = ref d.Signals;
            j.Field("thermalStatus", g.ThermalStatus)
                .Field("headroom", g.Headroom)
                .Field("availMem", g.AvailMem)
                .Field("memThreshold", g.MemThreshold)
                .Field("lowMemory", g.LowMemory)
                .Field("trimLevel", g.TrimLevel)
                .Field("importance", g.Importance)
                .Field("battery", g.Battery)
                .Field("batteryStatus", g.BatteryStatus);
            AppendDropped(j, "dropped", dropped);
            j.EndObject();
        }

        /// <summary>0이 아닌 누락만 {kind: n}로.</summary>
        private static void AppendDropped(PerfJsonWriter j, string name, long[] dropped)
        {
            j.BeginObject(name);
            if (dropped != null)
            {
                for (int k = 0; k < dropped.Length; k++)
                {
                    if (dropped[k] == 0) continue;
                    j.Field(GapName(k), dropped[k]);
                }
            }
            j.EndObject();
        }

        internal static string GapName(int index)
        {
            if (index < SessionSchema.EventKindCount) return SessionSchema.EventKindName((PerfEventKind)index);
            return index == PerfRecorder.GapHitchChunks ? "hitch_chunk_no_slot" : "writer_lag";
        }

        private static void AppendEvent(PerfJsonWriter j, ref PerfEvent e)
        {
            j.BeginObject()
                .Field("kind", SessionSchema.EventKindName(e.Kind));
            j.Field("seq", e.Seq)
                .Field("raw", e.RawMs)
                .Field("act", e.ActiveMs)
                .Field("tid", e.ThreadId);
            if (e.Text != null && j.Field("text", e.Text, PerfJsonWriter.MaxTextChars)) j.Field("truncated", true);
            if (e.Text2 != null) j.Field("text2", e.Text2, PerfJsonWriter.MaxTextChars);
            if (e.Value != 0) j.Field("value", e.Value);
            j.EndObject().EndLine();
        }

        /// <summary>쓰기 스레드가 만든 이벤트 (write_error · storage_limit · manual_save 결과 · previous_abnormal_exit). act는 없다.</summary>
        private void WriteWriterEvent(PerfEventKind kind, string text, string text2, double value)
        {
            if (IsDisabled(WriteKind.Events)) return;
            try
            {
                EnsureStream(ref m_Events, SessionSchema.EventsFile);
                var j = m_JournalJson;
                j.Clear();
                j.BeginObject()
                    .Field("kind", SessionSchema.EventKindName(kind));
                j.Field("seq", m_Seq.NextSeq())
                    .Field("raw", m_Clock.RawNow())
                    .Field("tid", Thread.CurrentThread.ManagedThreadId);
                if (text != null) j.Field("text", text, PerfJsonWriter.MaxTextChars);
                if (text2 != null) j.Field("text2", text2, PerfJsonWriter.MaxTextChars);
                if (value != 0) j.Field("value", value);
                j.EndObject().EndLine();
                WriteCounted(j, m_Events, false);
                if (!m_InBigWrite) m_Events.Flush();
            }
            catch (Exception)
            {
                DropStream(ref m_Events);
            }
        }

        // ---- 큰 파일 ----

        private void WriteControl(ControlItem item)
        {
            try
            {
                if (item.Payload is FrameSnapshot snapshot) WriteSnapshot(snapshot);
                else if (item.Payload is ScreenshotBuffer shot) WriteScreenshot(shot);
                else if (item.Payload is CensusResult census) WriteCensus(census);
            }
            finally
            {
                ReleasePayload(item);
            }
        }

        private bool BigWriteAllowed(WriteKind kind, out string reason)
        {
            reason = null;
            if (IsDisabled(kind)) reason = "disabled";
            else if (m_StorageLimitHit) reason = "storage_limit";
            else if (Interlocked.Read(ref m_BigBytes) > m_MaxStorageBytes)
            {
                m_StorageLimitHit = true;
                WriteWriterEvent(PerfEventKind.StorageLimit, null, null, m_MaxStorageBytes);
                reason = "storage_limit";
            }
            return reason == null;
        }

        private void WriteSnapshot(FrameSnapshot s)
        {
            var kind = s.Kind == SnapshotKind.HitchChunk ? WriteKind.HitchChunk : WriteKind.Manual;
            bool manual = kind == WriteKind.Manual;
            if (!BigWriteAllowed(kind, out string reason))
            {
                if (manual)
                {
                    WriteWriterEvent(PerfEventKind.ManualSave, s.Memo, "failed:" + reason, s.RequestId);
                    ManualSaveWritten?.Invoke(s.RequestId, "failed:" + reason);
                }
                else WriteWriterEvent(PerfEventKind.HitchChunk, null, "skipped:" + reason, s.GroupId);
                return;
            }

            string folder = Path.Combine(m_SessionDir, manual ? SessionSchema.ManualFolder : SessionSchema.HitchFolder);
            string file = manual
                ? s.RequestId.ToString("D4") + ".ndjson"
                : s.GroupId.ToString("D4") + "_" + s.ChunkIndex.ToString("D2") + ".ndjson";
            string path = Path.Combine(folder, file);
            string tmp = path + SessionSchema.TempSuffix;

            try
            {
                CheckInjected(kind);
                Directory.CreateDirectory(folder);
                m_InBigWrite = true;
                using (var w = new StreamWriter(tmp, false, s_Utf8, 64 * 1024))
                {
                    var j = m_Json;
                    j.Clear();
                    AppendSnapshotMeta(j, s);
                    for (int i = 0; i < s.Count; i++)
                    {
                        AppendFrame(j, ref s.Frames[i]);
                        if (j.Length >= ChunkChars)
                        {
                            WriteCounted(j, w, true);
                            if (SlowChunkMs > 0) Thread.Sleep(SlowChunkMs);
                            CheckInjected(kind);
                            // 큰 파일 조각 사이에 1초 저널이 밀리지 않게
                            WritePendingJournal();
                        }
                    }
                    WriteCounted(j, w, true);
                    if (SlowChunkMs > 0) Thread.Sleep(SlowChunkMs);
                }
                m_InBigWrite = false;
                ReplaceFile(tmp, path);
                OnWriteSuccess(kind);
                if (manual)
                {
                    WriteWriterEvent(PerfEventKind.ManualSave, s.Memo, "written", s.RequestId);
                    ManualSaveWritten?.Invoke(s.RequestId, "written");
                }
            }
            catch (Exception e)
            {
                m_InBigWrite = false;
                m_Json.Clear();
                TryDelete(tmp);
                OnWriteFailure(kind, e);
                if (manual)
                {
                    WriteWriterEvent(PerfEventKind.ManualSave, s.Memo, "failed:" + e.GetType().Name, s.RequestId);
                    ManualSaveWritten?.Invoke(s.RequestId, "failed:" + e.GetType().Name);
                }
            }
        }

        private static void AppendSnapshotMeta(PerfJsonWriter j, FrameSnapshot s)
        {
            j.BeginObject().Field("meta", true);
            if (s.Kind == SnapshotKind.HitchChunk)
            {
                j.Field("groupId", s.GroupId)
                    .Field("chunkIndex", s.ChunkIndex)
                    .Field("isContinued", s.IsContinued);
                j.Field("endedBy", s.EndedBy);
                j.Field("screenshot", s.Screenshot);
                j.Field("captureFrameIndex", s.CaptureFrameIndex)
                    .Field("captureCpuMs", s.CaptureCpuMs);
            }
            else
            {
                j.Field("requestId", s.RequestId);
                j.Field("memo", s.Memo, PerfJsonWriter.MaxTextChars);
                if (s.Screenshot != null) j.Field("screenshot", s.Screenshot);
                j.Field("requestedAtMs", s.RequestedAtRawMs)
                    .Field("coveredSec", s.CoveredSeconds);
            }
            j.Field("startMs", s.StartRawMs)
                .Field("endMs", s.EndRawMs)
                .Field("frameCount", s.Count);

            j.BeginArray("openScopes");
            for (int i = 0; i < s.OpenScopeCount; i++)
            {
                ref var o = ref s.OpenScopes[i];
                j.NextElement().BeginObject();
                j.Field("name", o.Name, PerfJsonWriter.MaxTextChars);
                j.Field("startMs", o.StartRawMs)
                    .Field("tid", o.ThreadId)
                    .Field("depth", o.Depth)
                    .Field("exceptionSeen", o.ExceptionSeen);
                j.EndObject();
            }
            j.EndArray();
            AppendDropped(j, "gaps", s.Gaps);
            j.EndObject().EndLine();
        }

        private static void AppendFrame(PerfJsonWriter j, ref FrameSample f)
        {
            j.BeginObject()
                .Field("f", f.FrameIndex)
                .Field("raw", f.RawMs)
                .Field("act", f.ActiveMs)
                .Field("wall", f.WallDeltaMs)
                .Field("cpuMain", f.CpuMainMs)
                .Field("cpuRender", f.CpuRenderMs)
                .Field("cpuTotal", f.CpuTotalMs)
                .Field("gpu", f.GpuMs)
                .Field("waitFps", f.WaitTargetFpsMs)
                .Field("waitPresent", f.WaitPresentMs)
                .Field("gcMs", f.GcCollectMs)
                .Field("draw", f.DrawCalls)
                .Field("batches", f.Batches)
                .Field("setPass", f.SetPassCalls)
                .Field("tris", f.Triangles)
                .Field("verts", f.Vertices)
                .Field("total", f.TotalUsedBytes)
                .Field("gcUsed", f.GcUsedBytes)
                .Field("gcRes", f.GcReservedBytes)
                .Field("resident", f.ResidentBytes)
                .Field("rt", f.RtBytes)
                .Field("valid", f.ValidMask)
                .Field("flags", f.Flags)
                .EndObject().EndLine();
        }

        /// <summary>RGBA32 → RGB24로 줄여 머리 + 원본을 hitches/&lt;groupId&gt;.rgb(수동 저장은 manual/&lt;id&gt;.rgb)에 쓴다 (기기에서 인코딩하지 않음).</summary>
        private void WriteScreenshot(ScreenshotBuffer shot)
        {
            // 이벤트 text: 히치는 null(1.0 형식 그대로), 수동 저장은 "manual"
            string shotText = shot.Manual ? "manual" : null;
            if (!BigWriteAllowed(WriteKind.Screenshot, out string reason))
            {
                WriteWriterEvent(PerfEventKind.Screenshot, shotText, "skipped:" + reason, shot.GroupId);
                if (shot.Manual) ManualScreenshotWritten?.Invoke(shot.GroupId, "skipped:" + reason);
                return;
            }

            string folder = Path.Combine(m_SessionDir, shot.Manual ? SessionSchema.ManualFolder : SessionSchema.HitchFolder);
            string path = Path.Combine(folder, shot.GroupId.ToString("D4") + SessionSchema.ScreenshotExtension);
            string tmp = path + SessionSchema.TempSuffix;
            try
            {
                CheckInjected(WriteKind.Screenshot);
                Directory.CreateDirectory(folder);
                int pixels = shot.Width * shot.Height;
                int size = SessionSchema.ScreenshotHeaderBytes + pixels * 3;
                if (m_Rgb == null || m_Rgb.Length < size) m_Rgb = new byte[size];

                int o = 0;
                PutInt(m_Rgb, ref o, unchecked((int)SessionSchema.ScreenshotMagic));
                PutInt(m_Rgb, ref o, 1);
                PutInt(m_Rgb, ref o, shot.Width);
                PutInt(m_Rgb, ref o, shot.Height);
                PutInt(m_Rgb, ref o, shot.UvStartsAtTop ? 1 : 0);
                PutInt(m_Rgb, ref o, SessionSchema.ScreenshotFormatRgb24);
                var src = shot.Rgba;
                for (int p = 0, s = 0; p < pixels; p++, s += 4)
                {
                    m_Rgb[o++] = src[s];
                    m_Rgb[o++] = src[s + 1];
                    m_Rgb[o++] = src[s + 2];
                }

                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    for (int off = 0; off < size; off += ChunkChars)
                    {
                        int n = Math.Min(ChunkChars, size - off);
                        fs.Write(m_Rgb, off, n);
                        Interlocked.Add(ref m_BigBytes, n);
                        if (SlowChunkMs > 0) Thread.Sleep(SlowChunkMs);
                        m_InBigWrite = true;
                        WritePendingJournal();
                        m_InBigWrite = false;
                    }
                }
                ReplaceFile(tmp, path);
                OnWriteSuccess(WriteKind.Screenshot);
                WriteWriterEvent(PerfEventKind.Screenshot, shotText, "written", shot.GroupId);
                if (shot.Manual) ManualScreenshotWritten?.Invoke(shot.GroupId, "written");
            }
            catch (Exception e)
            {
                m_InBigWrite = false;
                TryDelete(tmp);
                OnWriteFailure(WriteKind.Screenshot, e);
                if (shot.Manual) ManualScreenshotWritten?.Invoke(shot.GroupId, "failed:" + e.GetType().Name);
            }
        }

        /// <summary>census/&lt;seq&gt;.json — 256KB 조각마다 대기 중인 저널을 먼저 쓴다.</summary>
        private void WriteCensus(CensusResult r)
        {
            if (!BigWriteAllowed(WriteKind.Census, out string reason))
            {
                WriteWriterEvent(PerfEventKind.Census, r.Label, "skipped:" + reason, r.Seq);
                CensusWritten?.Invoke(r.Seq, "skipped:" + reason);
                return;
            }

            string folder = Path.Combine(m_SessionDir, SessionSchema.CensusFolder);
            string path = Path.Combine(folder, SessionSchema.CensusFileName(r.Seq));
            string tmp = path + SessionSchema.TempSuffix;
            try
            {
                CheckInjected(WriteKind.Census);
                Directory.CreateDirectory(folder);
                if (m_CensusBuilder == null) m_CensusBuilder = new CensusFileBuilder();
                m_InBigWrite = true;
                using (var w = new StreamWriter(tmp, false, s_Utf8, 64 * 1024))
                {
                    var j = m_Json;
                    j.Clear();
                    m_CensusBuilder.Write(j, r, ChunkChars, chunk =>
                    {
                        WriteCounted(chunk, w, true);
                        if (SlowChunkMs > 0) Thread.Sleep(SlowChunkMs);
                        CheckInjected(WriteKind.Census);
                        WritePendingJournal();
                    });
                    WriteCounted(j, w, true);
                }
                m_InBigWrite = false;
                ReplaceFile(tmp, path);
                OnWriteSuccess(WriteKind.Census);
                CensusWritten?.Invoke(r.Seq, "written");
            }
            catch (Exception e)
            {
                m_InBigWrite = false;
                m_Json.Clear();
                TryDelete(tmp);
                OnWriteFailure(WriteKind.Census, e);
                WriteWriterEvent(PerfEventKind.Census, r.Label, "failed:" + e.GetType().Name, r.Seq);
                CensusWritten?.Invoke(r.Seq, "failed:" + e.GetType().Name);
            }
        }

        private static void PutInt(byte[] b, ref int o, int v)
        {
            b[o++] = (byte)v;
            b[o++] = (byte)(v >> 8);
            b[o++] = (byte)(v >> 16);
            b[o++] = (byte)(v >> 24);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception) { }
        }

        // ---- 실패 ----

        private void CheckInjected(WriteKind kind)
        {
            var injector = FailInjector;
            if (injector != null && injector(kind)) throw new IOException("HBPerf test: injected write failure (" + kind + ")");
        }

        private void OnWriteSuccess(WriteKind kind) => Volatile.Write(ref m_Failures[(int)kind], 0);

        private void OnWriteFailure(WriteKind kind, Exception e)
        {
            int n = Interlocked.Increment(ref m_Failures[(int)kind]);
            bool disable = n >= FailuresToDisable && !m_Disabled[(int)kind];
            if (disable) Volatile.Write(ref m_Disabled[(int)kind], true);
            if (kind != WriteKind.Events) WriteWriterEvent(PerfEventKind.WriteError, kind.ToString(), disable ? "disabled" : e.GetType().Name, n);
        }

        private void SafeWriteError(WriteKind kind, Exception e)
        {
            try { OnWriteFailure(kind, e); }
            catch (Exception) { }
        }
    }
}
