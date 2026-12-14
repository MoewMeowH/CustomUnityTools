#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using UnityEngine.LowLevel;

/// <summary>
/// 인게임 콘솔 및 백엔드 로그 버퍼를 관리하는 코어 엔진 클래스입니다.
/// <para>
/// 동작 조건: <c>USE_HLOG</c> 심볼이 정의된 경우에만 수집·Watch·이벤트가 동작합니다(에디터 포함).
/// 심볼이 없으면 공개 API는 남지만 아무 동작도 하지 않고 빈 값을 돌려줍니다.
/// </para>
/// <para>
/// 스레드 규칙: 채널 가져오기(<see cref="GetChannel"/>) · 로그 출력 · 태그 등록(<see cref="RegisterTag"/>)과
/// 상태를 읽기만 하는 API(History, HistoryCount, GetLogTypeCounts, HasUntaggedLogs, Watches, WatchCount, KnownTags,
/// ChannelTags, IsChannelTag, IsLogEnabled 읽기, IsInitialized)는 어느 스레드에서나 호출할 수 있습니다 (읽기는 잠금 안에서 복사본을 돌려줌).
/// 상태를 바꾸는 공개 API(Watch 계열, Unwatch, Clear, IsLogEnabled 설정, Initialize, Shutdown, PollWatchGetters, FlushPendingLogs)는
/// 메인 스레드 전용이며, 다른 스레드에서 호출하면 처리하지 않고 API별로 처음 한 번만 에러 로그를 남깁니다.
/// </para>
/// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
[NoAutoStaticsCleanup]
#endif
public static class HLogCore
{
    public class LogEntry
    {
        public string Message { get; private set; }
        public string RawMessage { get; private set; }
        public string Tag { get; private set; }
        public string StackTrace { get; private set; }
        public LogType LogType { get; private set; }
        public DateTime Timestamp { get; private set; }

        // 목록을 스크롤할 때마다 다시 만들지 않도록 처음 쓸 때 한 번만 만든다 (여러 스레드가 동시에 만들어도 같은 값)
        private string m_TimeString;
        private string m_SingleLine;

        public string TimeString => m_TimeString ??= Timestamp.ToString("HH:mm:ss");

        /// <summary>목록 한 줄에 보일 메시지: 첫 줄만, 길면 자름 (전체는 Message)</summary>
        internal string SingleLineMessage => m_SingleLine ??= MakeSingleLine(Message);

        private const int MaxSingleLineLength = 300;

        internal static string MakeSingleLine(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            // 앞쪽 빈 줄 · 공백은 건너뛴다 ("\n=== Report ===" 같은 로그도 내용이 보이게)
            int start = 0;
            while (start < message.Length && char.IsWhiteSpace(message[start])) start++;
            if (start == message.Length) return string.Empty;

            // 한 줄짜리 큰 메시지(JSON 등)를 끝까지 훑지 않도록 보일 길이 안에서만 줄바꿈을 찾는다
            int scan = Math.Min(message.Length - start, MaxSingleLineLength + 1);
            int end = message.IndexOfAny(LineBreaks, start, scan);
            bool more;
            if (end >= 0)
            {
                more = true;
            }
            else
            {
                end = start + Math.Min(message.Length - start, MaxSingleLineLength);
                more = end < message.Length;
            }
            if (!more && start == 0) return message;
            string line = message.Substring(start, end - start).TrimEnd();
            return more ? line + " ..." : line;
        }

        private static readonly char[] LineBreaks = { '\r', '\n' };

        public LogEntry(string message, string stackTrace, LogType logType)
            : this(message, stackTrace, logType, DateTime.Now, null)
        {
        }

        /// <summary>
        /// 다른 스레드에서 들어온 로그는 수신 시각을, 채널 로그는 채널 태그를 그대로 쓰기 위한 생성자.
        /// explicitTag가 있으면 메시지에서 태그를 해석하지 않고, Logger가 붙인 "태그: " 접두사만 뗀다.
        /// </summary>
        internal LogEntry(string message, string stackTrace, LogType logType, DateTime timestamp, string explicitTag)
        {
            RawMessage = message ?? string.Empty;
            StackTrace = stackTrace ?? string.Empty;
            LogType = logType;
            Timestamp = timestamp;

            if (!string.IsNullOrEmpty(explicitTag))
            {
                Tag = explicitTag;
                Message = StripTagPrefix(RawMessage, explicitTag);
                return;
            }

            ParseTagAndMessage(RawMessage, logType, out string parsedTag, out string parsedMessage);
            Tag = parsedTag;
            Message = parsedMessage;
        }

        // Singleline: 여러 줄 메시지도 태그를 인식하도록 '.'이 줄바꿈까지 포함하게 한다
        private static readonly Regex TagRegex = new Regex(@"^#([^#]+)#\s*(.*)$", RegexOptions.Compiled | RegexOptions.Singleline);

        /// <summary> UnityEngine.Logger.Log(type, tag, message)는 "태그: 메시지"로 출력한다. 정확히 그 접두사일 때만 뗀다 </summary>
        private static string StripTagPrefix(string raw, string tag) =>
            HasTagPrefix(raw, tag) ? raw.Substring(tag.Length + 2) : raw;

        internal static bool HasTagPrefix(string raw, string tag) =>
            raw != null && raw.Length >= tag.Length + 2
            && raw.StartsWith(tag, StringComparison.Ordinal)
            && raw[tag.Length] == ':' && raw[tag.Length + 1] == ' ';

        private static void ParseTagAndMessage(string raw, LogType logType, out string tag, out string msg)
        {
            var matchSharp = TagRegex.Match(raw);
            if (matchSharp.Success)
            {
                tag = matchSharp.Groups[1].Value.Trim();
                msg = matchSharp.Groups[2].Value;
                return;
            }

            // "X: 메시지"는 X가 등록된 채널 태그일 때만 태그로 본다 (Debug.unityLogger.Log("Combat", …) 등).
            // 우연히 콜론이 들어간 일반 로그("Note: …")나 예외("NullReferenceException: …")가 태그를 만들지 않도록
            if (logType != LogType.Exception)
            {
                int colon = raw.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 0 && colon <= MaxColonTagLength)
                {
                    string candidate = raw.Substring(0, colon);
                    if (IsChannelTag(candidate))
                    {
                        tag = candidate;
                        msg = raw.Substring(colon + 2);
                        return;
                    }
                }
            }

            tag = string.Empty;
            msg = raw;
        }
    }

    public class WatchEntry
    {
        public string Key { get; }
        public string Value { get; set; }
        public DateTime Timestamp { get; set; }

        public WatchEntry(string key, string value)
        {
            Key = key;
            Value = value;
            Timestamp = DateTime.Now;
        }

        internal WatchEntry Clone() => new WatchEntry(Key, Value) { Timestamp = Timestamp };
    }

    /// <summary>
    /// 구독 목록을 복사본 배열로 들고 있다가 구독자마다 예외를 격리해 호출한다.
    /// 호출 때마다 GetInvocationList로 배열을 만들지 않도록 추가·제거 때만 새 배열을 만든다.
    /// </summary>
    private sealed class EventList<T> where T : Delegate
    {
        private readonly object m_Gate = new object();
        private T[] m_Handlers = Array.Empty<T>();

        public T[] Snapshot => Volatile.Read(ref m_Handlers);

        public void Add(T handler)
        {
            if (handler == null) return;
            lock (m_Gate)
            {
                var next = new T[m_Handlers.Length + 1];
                Array.Copy(m_Handlers, next, m_Handlers.Length);
                next[m_Handlers.Length] = handler;
                Volatile.Write(ref m_Handlers, next);
            }
        }

        public void Remove(T handler)
        {
            if (handler == null) return;
            lock (m_Gate)
            {
                // 마지막으로 추가된 같은 핸들러부터 하나만 제거 (C# 이벤트의 -= 와 같은 규칙)
                int index = Array.LastIndexOf(m_Handlers, handler);
                if (index < 0) return;
                var next = new T[m_Handlers.Length - 1];
                Array.Copy(m_Handlers, 0, next, 0, index);
                Array.Copy(m_Handlers, index + 1, next, index, m_Handlers.Length - index - 1);
                Volatile.Write(ref m_Handlers, next);
            }
        }
    }

    private static readonly EventList<Action<LogEntry>> s_LogAdded = new EventList<Action<LogEntry>>();
    private static readonly EventList<Action> s_LogsCleared = new EventList<Action>();
    private static readonly EventList<Action<string, string>> s_WatchUpdated = new EventList<Action<string, string>>();
    private static readonly EventList<Action<string>> s_WatchRemoved = new EventList<Action<string>>();
    private static readonly EventList<Action<string>> s_TagDiscovered = new EventList<Action<string>>();
    private static readonly EventList<Action<bool>> s_LogEnableChanged = new EventList<Action<bool>>();

    /// <summary>로그가 기록될 때 (메인 스레드)</summary>
    public static event Action<LogEntry> OnLogAdded { add => s_LogAdded.Add(value); remove => s_LogAdded.Remove(value); }
    /// <summary>Clear 후 (메인 스레드)</summary>
    public static event Action OnLogsCleared { add => s_LogsCleared.Add(value); remove => s_LogsCleared.Remove(value); }
    /// <summary>Watch 값이 바뀔 때 (메인 스레드)</summary>
    public static event Action<string, string> OnWatchUpdated { add => s_WatchUpdated.Add(value); remove => s_WatchUpdated.Remove(value); }
    /// <summary>Watch 항목이 제거될 때 (메인 스레드)</summary>
    public static event Action<string> OnWatchRemoved { add => s_WatchRemoved.Add(value); remove => s_WatchRemoved.Remove(value); }
    /// <summary>새 채널 태그를 처음 알게 될 때 (메인 스레드)</summary>
    public static event Action<string> OnTagDiscovered { add => s_TagDiscovered.Add(value); remove => s_TagDiscovered.Remove(value); }
    /// <summary>IsLogEnabled가 바뀔 때 (메인 스레드)</summary>
    public static event Action<bool> OnLogEnableChanged { add => s_LogEnableChanged.Add(value); remove => s_LogEnableChanged.Remove(value); }

    private static readonly EventList<Action> s_HistoryReplaced = new EventList<Action>();
    /// <summary>기록 중간이 바뀌었을 때 (컴파일 메시지를 바꿔 끼움, 메인 스레드) — 목록을 History로 다시 채운다</summary>
    internal static event Action OnHistoryReplaced { add => s_HistoryReplaced.Add(value); remove => s_HistoryReplaced.Remove(value); }

    /// <summary>보관 로그 개수 기본값 (설정 에셋 Max Log Count의 기본값)</summary>
    public const int DefaultMaxLogCount = 10000;
    public const int MinMaxLogCount = 100;
    public const int MaxMaxLogCount = 20000;

    internal static int ClampMaxLogCount(int value) => Math.Max(MinMaxLogCount, Math.Min(MaxMaxLogCount, value));

    private static readonly ConcurrentDictionary<string, LogChannel> s_ChannelCache = new ConcurrentDictionary<string, LogChannel>(StringComparer.OrdinalIgnoreCase);

    // 코드로 선언된 채널 태그 (내장 · 생성 코드 HLog.X · 생성기 설정). 로그 문자열에서 해석한 태그(#Foo#)는 들어가지 않는다
    private static readonly ConcurrentDictionary<string, byte> s_DeclaredTags = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

    // "X: 메시지"에서 X로 볼 최대 길이 (긴 문장의 첫 콜론까지 잘라 조회하지 않도록)
    private const int MaxColonTagLength = 64;

    /// <summary>
    /// 채널 태그인지 (선언된 채널 또는 이미 만들어진 채널). 로그에서 해석한 태그는 채널이 아니다. 어느 스레드에서나.
    /// </summary>
    public static bool IsChannelTag(string tag) =>
        !string.IsNullOrEmpty(tag) && (s_DeclaredTags.ContainsKey(tag) || s_ChannelCache.ContainsKey(tag));

    /// <summary>
    /// 채널 태그 목록 (선언된 채널 + 만들어진 채널, 이름순). 채널 On/Off UI에 쓴다. 어느 스레드에서나.
    /// </summary>
    public static IReadOnlyList<string> ChannelTags
    {
        get
        {
            var tags = new SortedSet<string>(s_DeclaredTags.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var key in s_ChannelCache.Keys) tags.Add(key);
            return new List<string>(tags);
        }
    }

#if USE_HLOG
    // ---------------------------------------------------------------------------------------------
    // 상태 (메인 스레드에서만 바뀌는 것은 따로 표시)
    // ---------------------------------------------------------------------------------------------

    // 기록: 고정 크기 링 (콘솔 목록과 같은 버리기 규칙 — 에러는 가장 나중에). s_Lock 안에서만 바뀐다 (읽기 API가 다른 스레드에서 불릴 수 있으므로)
    private static readonly object s_Lock = new object();
    // 다른 스레드는 s_Capacity만 잠금 없이 읽는다
    private static readonly InGameConsoleSystem.LogRing s_Ring = new InGameConsoleSystem.LogRing(DefaultMaxLogCount);
    private static int s_Capacity = DefaultMaxLogCount;
    // 설정 에셋 값은 세션마다 처음 Initialize 때 한 번만 넣는다 (Shutdown 뒤 다시 시작해도 코드에서 바꾼 값을 유지)
    private static bool s_CapacityFromSettingsApplied;
    private static int s_InfoCount;
    private static int s_WarningCount;
    private static int s_ErrorCount;
    private static int s_UntaggedCount;
    private static readonly HashSet<string> s_KnownTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, WatchEntry> s_WatchMap = new Dictionary<string, WatchEntry>(StringComparer.OrdinalIgnoreCase);

    // 수집 입구: 실행 여부 · 세대 · 대기 로그를 한 잠금으로 묶는다.
    // Clear/Shutdown은 세대를 올려, 그 전에 접수된 로그(이미 큐에서 꺼낸 것 포함)가 나중에 기록되지 않게 한다.
    private readonly struct PendingLog
    {
        public readonly string Condition;
        public readonly string StackTrace;
        public readonly LogType Type;
        public readonly DateTime Timestamp;
        public readonly string ChannelTag;
        public readonly long Generation;

        public PendingLog(string condition, string stackTrace, LogType type, DateTime timestamp, string channelTag, long generation)
        {
            Condition = condition;
            StackTrace = stackTrace;
            Type = type;
            Timestamp = timestamp;
            ChannelTag = channelTag;
            Generation = generation;
        }
    }

    private static readonly object s_IngressGate = new object();
    private static readonly Queue<PendingLog> s_PendingLogs = new Queue<PendingLog>();
    private static long s_LogGeneration;
    private static bool s_IsRunning;

    // 다른 스레드에서 처음 발견된 태그: 문자열만 담아 메인 스레드에서 이벤트를 낸다
    private static readonly object s_TagGate = new object();
    private static readonly Queue<string> s_PendingTags = new Queue<string>();

    // 프레임당 처리 예산 (모든 Flush 진입점이 공유)
    private const int MaxFlushTagsPerFrame = 64;
    private static int s_BudgetKey = int.MinValue;
    private static int s_LogBudget;
    private static int s_TagBudget;
    private static bool s_IsFlushing;
#if UNITY_EDITOR
    private static int s_EditorTick;

    // 지금 컴파일 상태의 경고 · 오류 (에디트 모드). 기록에 넣은 항목을 들고 있다가 다음 컴파일 때 빼고 바꿔 끼운다. s_Lock
    private static LogEntry[] s_CompilerEntries = Array.Empty<LogEntry>();
    // 같은 글이 Unity 로그 콜백으로도 오므로 거른다. 다른 스레드가 읽으므로 고치지 않고 통째로 바꿔 끼운다
    private static HashSet<string> s_CompilerMessageTexts = new HashSet<string>(StringComparer.Ordinal);
#endif

    /// <summary> 값 형식 · string 게터: 이전 값과 같으면 박싱 · 문자열 변환 없이 끝낸다 (Watch&lt;T&gt;) </summary>
    private interface ITypedWatchSource
    {
        /// <summary> 값이 바뀌었으면 true와 박싱한 값 </summary>
        bool ReadIfChanged(out object boxed);
        /// <summary> 다음 읽기에서 값이 같아도 다시 변환하게 한다 (에러 표시 뒤 등) </summary>
        void Invalidate();
    }

    private sealed class TypedWatchSource<T> : ITypedWatchSource
    {
        private readonly Func<T> m_Getter;
        private bool m_HasLast;
        private T m_Last;

        public TypedWatchSource(Func<T> getter) => m_Getter = getter;

        public bool ReadIfChanged(out object boxed)
        {
            T value = m_Getter();
            if (m_HasLast && EqualityComparer<T>.Default.Equals(value, m_Last))
            {
                boxed = null;
                return false;
            }
            m_HasLast = true;
            m_Last = value;
            boxed = value;
            return true;
        }

        public void Invalidate() => m_HasLast = false;
    }

    // Watch 게터 (메인 스레드 전용)
    private sealed class GetterRegistration
    {
        public Func<object> Getter;
        public ITypedWatchSource Typed;
        public UnityEngine.Object Owner;
        public bool HasOwner;
        public bool HasLastRaw;
        public object LastRaw;

        // 등록형 조건 감시 (Condition이 있으면 값 게터 대신 조건으로 평가)
        public Func<bool> Condition;
        public WatchConditionKind Kind;
        public string Message;
        public string ChannelTag;
        public bool Once;
        public bool LastResult;
        public bool Disarmed;
        public int HitCount;
        public DateTime LastHitTime;
        public bool HasShownState;
        public bool ShownResult;
        public int ShownHitCount;
        public bool ShownDisarmed;
    }

    private static readonly Dictionary<string, GetterRegistration> s_WatchGetters = new Dictionary<string, GetterRegistration>(StringComparer.OrdinalIgnoreCase);
    private static readonly List<KeyValuePair<string, GetterRegistration>> s_GetterPollBuffer = new List<KeyValuePair<string, GetterRegistration>>();
    private static int s_LastPolledFrame = -1;
    private static bool s_IsPolling;

    private static bool s_IsLogEnabled = true;

    // 스레드 검사
    private static int s_MainThreadId;
    private static readonly int[] s_ThreadViolationReported = new int[(int)MainThreadApi.Count];

    // 구독자 예외를 로그로 보고할 때 그 로그를 다시 수집하지 않도록 (재귀 방지)
    [ThreadStatic] private static bool s_SuppressCoreCapture;

    // 채널 Exception 호출 동안의 채널 태그 (같은 스레드에서 동기로 들어오는 로그 콜백이 읽는다)
    [ThreadStatic] private static string s_CurrentChannelTag;

    /// <summary>
    /// PlayerLoop에 끼워 넣는 처리 시스템의 식별 타입
    /// </summary>
    private struct HLogTick { }
#endif

    /// <summary>등록형 조건 감시가 발동했을 때 하는 일</summary>
    public enum WatchConditionKind
    {
        /// <summary>에러 로그 + 에디터 일시정지 (빌드는 에러 로그만)</summary>
        Break,
        /// <summary>리포트 파일 + 에러 로그 + 에디터 일시정지 (빌드는 에러 로그만)</summary>
        Report,
    }

    internal enum MainThreadApi
    {
        Initialize,
        Shutdown,
        Clear,
        SetLogEnabled,
        Watch,
        Unwatch,
        PollWatchGetters,
        FlushPendingLogs,
        ConsoleUI,
        AddExternalEntry,
        SetMaxLogCount,
        SetCompilerMessages,
        Count
    }

    // ---------------------------------------------------------------------------------------------
    // 공개 상태
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// 전역 로그 활성화/비활성화. false면 로그 기록과 콘솔 출력이 멈춥니다. 설정은 메인 스레드 전용.
    /// </summary>
    public static bool IsLogEnabled
    {
#if USE_HLOG
        get => Volatile.Read(ref s_IsLogEnabled);
        set
        {
            if (!RequireMainThread(MainThreadApi.SetLogEnabled)) return;
            if (s_IsLogEnabled == value) return;
            Volatile.Write(ref s_IsLogEnabled, value);
            foreach (var handler in s_LogEnableChanged.Snapshot)
            {
                try { handler(value); }
                catch (Exception ex) { ReportSubscriberException(ex); }
            }
        }
#else
        get => false;
        set { }
#endif
    }

    /// <summary>로그 수집 중인지 여부</summary>
    public static bool IsInitialized
    {
#if USE_HLOG
        get { lock (s_IngressGate) return s_IsRunning; }
#else
        get => false;
#endif
    }

    public static IReadOnlyList<LogEntry> History
    {
        get
        {
#if USE_HLOG
            lock (s_Lock)
            {
                var copy = new LogEntry[s_Ring.Count];
                for (int i = 0; i < copy.Length; i++)
                {
                    copy[i] = s_Ring[i];
                }
                return copy;
            }
#else
            return Array.Empty<LogEntry>();
#endif
        }
    }

    /// <summary>
    /// 보관하는 로그 최대 개수 (<see cref="MinMaxLogCount"/>~<see cref="MaxMaxLogCount"/>). 넘치면 가장 오래된 Info · Warning부터 버리고, 모두 에러일 때만 가장 오래된 에러를 버립니다.
    /// 처음 값은 설정 에셋의 Max Log Count (세션의 첫 Initialize 때 — 그 전에 코드로 넣었으면 코드 값). 줄이면 종류와 상관없이 오래된 로그부터 버립니다 (이벤트 없음 — 콘솔 UI는 다음 로그 · 다시 열 때 맞춤).
    /// 읽기는 어느 스레드에서나, 설정은 메인 스레드 전용. USE_HLOG가 없으면 0이고 설정해도 아무것도 하지 않습니다.
    /// </summary>
    public static int MaxLogCount
    {
#if USE_HLOG
        get => Volatile.Read(ref s_Capacity);
        set
        {
            if (!RequireMainThread(MainThreadApi.SetMaxLogCount)) return;
            // 코드에서 넣은 값이 이긴다: 그 뒤 첫 Initialize가 설정 에셋 값으로 덮지 않게
            s_CapacityFromSettingsApplied = true;
            SetCapacity(ClampMaxLogCount(value));
        }
#else
        get => 0;
        set { }
#endif
    }

    /// <summary>
    /// 현재 보관 중인 로그 개수 (History와 달리 배열을 복사하지 않음)
    /// </summary>
    public static int HistoryCount
    {
        get
        {
#if USE_HLOG
            lock (s_Lock) return s_Ring.Count;
#else
            return 0;
#endif
        }
    }

    /// <summary>
    /// 로그 종류별 개수. error에는 Error/Assert/Exception이 포함됩니다.
    /// </summary>
    public static void GetLogTypeCounts(out int info, out int warning, out int error)
    {
#if USE_HLOG
        lock (s_Lock)
        {
            info = s_InfoCount;
            warning = s_WarningCount;
            error = s_ErrorCount;
        }
#else
        info = 0;
        warning = 0;
        error = 0;
#endif
    }

    /// <summary>
    /// 태그가 없는 로그가 하나라도 있는지 여부
    /// </summary>
    public static bool HasUntaggedLogs
    {
        get
        {
#if USE_HLOG
            lock (s_Lock) return s_UntaggedCount > 0;
#else
            return false;
#endif
        }
    }

    private static readonly IReadOnlyDictionary<string, WatchEntry> s_EmptyWatches =
        new ReadOnlyDictionary<string, WatchEntry>(new Dictionary<string, WatchEntry>());

    /// <summary>
    /// Watch 항목의 복사본 (반환값을 바꿔도 내부 상태는 바뀌지 않음). 개수만 필요하면 <see cref="WatchCount"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, WatchEntry> Watches
    {
        get
        {
#if USE_HLOG
            lock (s_Lock)
            {
                if (s_WatchMap.Count == 0) return s_EmptyWatches;
                var copy = new Dictionary<string, WatchEntry>(s_WatchMap.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in s_WatchMap)
                {
                    copy[kvp.Key] = kvp.Value.Clone();
                }
                return copy;
            }
#else
            return s_EmptyWatches;
#endif
        }
    }

    /// <summary>Watch 항목 개수 (복사 없음)</summary>
    public static int WatchCount
    {
        get
        {
#if USE_HLOG
            lock (s_Lock) return s_WatchMap.Count;
#else
            return 0;
#endif
        }
    }

    public static IReadOnlyCollection<string> KnownTags
    {
        get
        {
#if USE_HLOG
            lock (s_Lock) return new List<string>(s_KnownTags);
#else
            return Array.Empty<string>();
#endif
        }
    }

    // ---------------------------------------------------------------------------------------------
    // 수명주기
    // ---------------------------------------------------------------------------------------------

#if USE_HLOG
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        CaptureMainThreadId();
        for (int i = 0; i < s_ThreadViolationReported.Length; i++)
        {
            Volatile.Write(ref s_ThreadViolationReported[i], 0);
        }

        Application.logMessageReceivedThreaded -= HandleUnityLogThreaded;
        lock (s_IngressGate)
        {
            s_IsRunning = false;
            s_LogGeneration++;
            s_PendingLogs.Clear();
        }
        lock (s_TagGate)
        {
            s_PendingTags.Clear();
        }
        lock (s_Lock)
        {
            ClearRingLocked();
            s_WatchMap.Clear();
            s_KnownTags.Clear();
#if UNITY_EDITOR
            s_CompilerEntries = Array.Empty<LogEntry>();
#endif
        }
#if UNITY_EDITOR
        Volatile.Write(ref s_CompilerMessageTexts, new HashSet<string>(StringComparer.Ordinal));
#endif
        s_WatchGetters.Clear();
        // 채널 캐시는 비우지 않는다: 생성 코드의 정적 채널(HLog.Common.Channel 등)은 [NoAutoStaticsCleanup]이라
        // 플레이 사이에 살아 있으므로, 캐시를 비우면 HLog.Get("Common")이 다른 인스턴스를 만들어 채널 On/Off가 어긋난다.
        // 대신 상태를 처음 값으로 되돌리고 태그를 다시 등록한다.
        foreach (var kvp in s_ChannelCache)
        {
            kvp.Value.ResetToDefaults();
            lock (s_Lock)
            {
                s_KnownTags.Add(kvp.Value.Tag);
            }
        }
        s_LastPolledFrame = -1;
        s_BudgetKey = int.MinValue;
        s_IsFlushing = false;
        s_IsPolling = false;
        s_CapacityFromSettingsApplied = false;
        // 도메인 리로드를 꺼도 플레이마다 같은 시작 상태가 되도록
        Volatile.Write(ref s_IsLogEnabled, true);
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    private static void InitEditorPolling()
    {
        CaptureMainThreadId();
        UnityEditor.EditorApplication.update -= EditorUpdate;
        UnityEditor.EditorApplication.update += EditorUpdate;
        UnityEditor.EditorApplication.playModeStateChanged -= OnEditorPlayModeChanged;
        UnityEditor.EditorApplication.playModeStateChanged += OnEditorPlayModeChanged;

        // HLog 창이 닫혀 있어도 에디트 모드 로그를 모은다. Play 진입(리로드 포함)은 AutoInitialize가 맡는다.
        // batchmode(CI 빌드 · 명령줄 시험)는 볼 사람이 없으므로 모으지 않는다
        if (!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode && !Application.isBatchMode)
        {
            InitializeCore(deferAssetReads: true);
        }
    }

    private static void EditorUpdate()
    {
        // 플레이 중에는 PlayerLoop 시스템이 처리한다. 비플레이 중에는 대기 로그·태그만 처리 (게터는 평가하지 않음)
        if (UnityEditor.EditorApplication.isPlaying) return;
        s_EditorTick++;
        FlushInternal();
    }

    private static void OnEditorPlayModeChanged(UnityEditor.PlayModeStateChange state)
    {
        if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
        {
            s_WatchGetters.Clear();
        }
    }
#endif
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void AutoInitialize()
    {
#if USE_HLOG
        Initialize();
#endif
    }

    /// <summary>
    /// 로그 수집을 시작합니다. 메인 스레드 전용.
    /// </summary>
    public static void Initialize()
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Initialize)) return;

        InitializeCore(deferAssetReads: false);
#endif
    }

#if USE_HLOG
    /// <param name="deferAssetReads">
    /// 에디터 리로드 도중([InitializeOnLoad])에는 에셋이 아직 안 읽혀 설정 에셋이 기본값 인스턴스로 굳을 수 있다 →
    /// 채널 설정 · 설정 에셋 읽기는 리로드 뒤(delayCall)로 미루고 수집만 바로 시작한다.
    /// </param>
    private static void InitializeCore(bool deferAssetReads)
    {
#if UNITY_EDITOR
        if (deferAssetReads)
        {
            UnityEditor.EditorApplication.delayCall += () =>
            {
                DiscoverAllChannels();
                ApplyCapacityFromSettings();
            };
        }
        else
#endif
        {
            DiscoverAllChannels();
        }
        InstallTickIntoPlayerLoop();

        lock (s_IngressGate)
        {
            if (s_IsRunning) return;
            s_IsRunning = true;
        }

        if (!deferAssetReads) ApplyCapacityFromSettings();

#if UNITY_EDITOR
        if (Application.GetStackTraceLogType(LogType.Log) == StackTraceLogType.None)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.ScriptOnly);
        }
        if (Application.GetStackTraceLogType(LogType.Warning) == StackTraceLogType.None)
        {
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.ScriptOnly);
        }
#endif
        // Threaded 이벤트는 메인 스레드 로그를 포함한 모든 스레드의 로그를 받는다
        Application.logMessageReceivedThreaded -= HandleUnityLogThreaded;
        Application.logMessageReceivedThreaded += HandleUnityLogThreaded;
    }

    private static void ApplyCapacityFromSettings()
    {
        if (s_CapacityFromSettingsApplied) return;
        s_CapacityFromSettingsApplied = true;
        var settings = InGameConsoleSystem.InGameConsoleSettings.Instance;
        SetCapacity(ClampMaxLogCount(settings != null ? settings.MaxLogCount : DefaultMaxLogCount));
    }
#endif

    /// <summary>
    /// 로그 수집 · Watch 평가 · 대기 로그 처리를 모두 멈춥니다. 대기 중인 다른 스레드 로그는 버립니다. 메인 스레드 전용.
    /// 기록과 Watch 값은 남습니다. 다시 시작하려면 Initialize.
    /// </summary>
    public static void Shutdown()
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Shutdown)) return;

        lock (s_IngressGate)
        {
            if (!s_IsRunning) return;
            s_IsRunning = false;
            s_LogGeneration++;
            s_PendingLogs.Clear();
        }
        Application.logMessageReceivedThreaded -= HandleUnityLogThreaded;
#endif
    }

    /// <summary>
    /// 기록을 비웁니다. 아직 처리되지 않은 다른 스레드 대기 로그도 버립니다. 태그와 Watch는 남습니다. 메인 스레드 전용.
    /// 에디터에서는 Unity 콘솔처럼 지금 남아 있는 컴파일 오류는 지우지 않습니다 (컴파일 경고는 지움).
    /// </summary>
    public static void Clear()
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Clear)) return;

        lock (s_IngressGate)
        {
            s_LogGeneration++;
            s_PendingLogs.Clear();
        }
        lock (s_Lock)
        {
            ClearRingLocked();
#if UNITY_EDITOR
            if (Volatile.Read(ref s_IsLogEnabled))
            {
                foreach (var entry in s_CompilerEntries)
                {
                    if (entry.LogType == LogType.Error) PushLocked(entry);
                }
            }
#endif
        }

        foreach (var handler in s_LogsCleared.Snapshot)
        {
            try { handler(); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
#endif
    }

    // ---------------------------------------------------------------------------------------------
    // 채널 · 태그 (어느 스레드에서나)
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// 새로운 채널 태그를 등록합니다. 이미 등록되어 있다면 무시됩니다. 어느 스레드에서나 호출할 수 있으며 이벤트는 메인 스레드에서 발생합니다.
    /// </summary>
    public static void RegisterTag(string tag)
    {
#if USE_HLOG
        if (string.IsNullOrWhiteSpace(tag)) return;
        tag = tag.Trim();

        bool newTag;
        lock (s_Lock)
        {
            newTag = s_KnownTags.Add(tag);
        }
        if (!newTag) return;

        if (IsMainThread)
        {
            RaiseTagDiscovered(tag);
        }
        else
        {
            lock (s_TagGate)
            {
                s_PendingTags.Enqueue(tag);
            }
        }
#endif
    }

    /// <summary>
    /// 현재 프로젝트에 정의된 모든 채널(내장, HLog 정적 클래스, 설정 에셋)을 검색하여 태그 목록에 사전 등록합니다.
    /// 로그가 한 번도 찍히지 않아도 필터 탭에 즉시 표시됩니다.
    /// </summary>
    public static void DiscoverAllChannels()
    {
#if USE_HLOG
        RegisterDeclaredTag("Common");

        // 1. Reflection을 통한 HLog 중첩 클래스 스캔 (모든 어셈블리 순회 지원)
        try
        {
            Type hlogType = Type.GetType("HLog, Assembly-CSharp") ?? Type.GetType("HLog");
            if (hlogType == null)
            {
#if UNITY_6000_4_OR_NEWER
                var assemblies = UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
                for (int i = 0; i < assemblies.Count; i++)
                {
                    var t = assemblies[i].GetType("HLog");
                    if (t != null)
                    {
                        hlogType = t;
                        break;
                    }
                }
#else
#pragma warning disable UAC0005
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    var t = assemblies[i].GetType("HLog");
                    if (t != null)
                    {
                        hlogType = t;
                        break;
                    }
                }
#pragma warning restore UAC0005
#endif
            }

            if (hlogType != null)
            {
                var nestedTypes = hlogType.GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                foreach (var nt in nestedTypes)
                {
                    if (nt.Name == "Core") continue;
                    // 생성 코드는 클래스 이름과 태그가 다를 수 있다 → Channel 필드의 실제 태그를 쓴다 (없으면 클래스 이름).
                    // 필드를 읽으면 그 클래스의 정적 초기화가 돈다 → 한 클래스가 실패해도 나머지는 계속 등록한다
                    string declared = nt.Name;
                    try
                    {
                        var channelField = nt.GetField("Channel", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        if (channelField?.GetValue(null) is LogChannel ch) declared = ch.Tag;
                    }
                    catch (Exception ex)
                    {
                        WarnDiscoveryFailedOnce(ex);
                    }
                    RegisterDeclaredTag(declared);
                }
            }
        }
        catch (Exception ex)
        {
            WarnDiscoveryFailedOnce(ex);
        }

        // 2. 에디터 설정 에셋 채널 스캔
#if UNITY_EDITOR
        try
        {
            string[] guids = UnityEditor.AssetDatabase.FindAssets("t:LogChannelGeneratorSettings");
            if (guids != null && guids.Length > 0)
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
                var settings = UnityEditor.AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
                if (settings != null)
                {
                    var prop = settings.GetType().GetProperty("Channels");
                    if (prop?.GetValue(settings) is System.Collections.IEnumerable list)
                    {
                        foreach (var item in list)
                        {
                            var fVar = item.GetType().GetField("varName");
                            var fTag = item.GetType().GetField("tagName");
                            string t = fTag?.GetValue(item) as string;
                            if (string.IsNullOrEmpty(t)) t = fVar?.GetValue(item) as string;
                            if (!string.IsNullOrEmpty(t)) RegisterDeclaredTag(t);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            WarnDiscoveryFailedOnce(ex);
        }
#endif
#endif
    }

    private static void RegisterDeclaredTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        s_DeclaredTags.TryAdd(tag.Trim(), 0);
        RegisterTag(tag);
    }

    /// <summary>
    /// 지정된 태그명의 LogChannel 인스턴스를 캐싱하여 반환합니다. 어느 스레드에서나 호출할 수 있습니다.
    /// 정적 코드 생성 없이도 동적으로 HLog.Get("채널명").Log(...) 형태의 호출을 지원합니다.
    /// USE_HLOG가 없으면 아무 동작도 하지 않는 채널을 돌려줍니다.
    /// </summary>
    public static LogChannel GetChannel(string tagName)
    {
        if (string.IsNullOrEmpty(tagName)) tagName = "Common";
        // LogChannel 생성자가 자신을 캐시에 등록하므로, GetOrAdd가 만든 인스턴스와 캐시 값은 같다
        return s_ChannelCache.GetOrAdd(tagName, static tag => new LogChannel(tag));
    }

    /// <summary>
    /// 직접 생성한 채널(new LogChannel)도 같은 태그의 GetChannel과 같은 인스턴스가 되도록 캐시에 등록한다.
    /// 같은 태그가 이미 있으면 먼저 등록된 것을 유지한다.
    /// </summary>
    internal static void RegisterChannelInstance(LogChannel channel)
    {
        if (channel == null || string.IsNullOrEmpty(channel.Tag)) return;
        s_ChannelCache.TryAdd(channel.Tag, channel);
    }

    // ---------------------------------------------------------------------------------------------
    // Watch (메인 스레드 전용)
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// 변수나 프로퍼티를 람다(게터)로 등록해 매 프레임 평가하고, 값이 바뀌면 Watch 목록에 반영합니다. 메인 스레드 전용. Watch API는 이것 하나입니다.
    /// 같은 키로 다시 부르면 게터를 바꿉니다. owner를 넘기면 owner가 파괴될 때 자동으로 해제되고, 넘기지 않으면 Unwatch로 직접 해제해야 합니다.
    /// 값 형식 · string은 이전 값과 같으면 박싱 · 문자열 변환을 하지 않습니다 (IEquatable&lt;T&gt; 구현 형식은 할당 없음).
    /// 예: HLog.Common.Watch("Player/Hp", () => m_Hp, this);
    /// </summary>
    [Conditional("USE_HLOG")]
    [HideInCallstack]
    public static void Watch<T>(string key, Func<T> getter, UnityEngine.Object owner = null)
    {
#if USE_HLOG
        if (getter == null) return;
        // 참조 형식은 내부가 바뀔 수 있어 매번 변환해야 하므로 기존 경로
        if (typeof(T).IsValueType || typeof(T) == typeof(string))
            RegisterGetter(key, null, new TypedWatchSource<T>(getter), owner);
        else
            RegisterGetter(key, () => getter(), null, owner);
#endif
    }

#if USE_HLOG
    private static void RegisterGetter(string key, Func<object> getter, ITypedWatchSource typed, UnityEngine.Object owner)
    {
        if (!RequireMainThread(MainThreadApi.Watch)) return;
        if (string.IsNullOrEmpty(key)) return;

        var registration = new GetterRegistration
        {
            Getter = getter,
            Typed = typed,
            Owner = owner,
            HasOwner = !ReferenceEquals(owner, null),
        };
        s_WatchGetters[key] = registration;

        // 실행 중이면 등록 직후 한 번 평가 (Shutdown 상태면 등록만 두고, 다시 Initialize된 뒤 PlayerLoop 폴링이 평가)
        EvaluateRegistrationIfRunning(key, registration);
    }
#endif

    /// <summary>
    /// Watch 항목(값/게터)을 제거합니다. 메인 스레드 전용.
    /// </summary>
    [Conditional("USE_HLOG")]
    public static void Unwatch(string key)
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Unwatch)) return;
        RemoveWatch(key);
#endif
    }

    /// <summary>
    /// 조건을 등록해 매 프레임 평가하고, 거짓에서 참으로 바뀌는 순간 발동합니다 (메인 스레드 전용).
    /// Watch와 같은 키 공간이라 Watch 목록에 함께 보이고 <see cref="Unwatch"/>로 해제됩니다. owner가 파괴되면 자동 해제.
    /// 발동: 채널 에러 로그 + 에디터 일시정지(Report는 리포트 파일도). 빌드는 에러 로그만.
    /// once면 한 번 발동한 뒤 멈추며 <see cref="ResetCondition"/>으로 다시 대기시킬 수 있습니다.
    /// 조건 평가 중 예외가 나면 에러 로그를 한 번 남기고 해제합니다.
    /// </summary>
    [Conditional("USE_HLOG")]
    public static void WatchCondition(string key, Func<bool> condition, WatchConditionKind kind, string message,
        UnityEngine.Object owner = null, bool once = true, string channelTag = null)
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Watch)) return;
        if (string.IsNullOrEmpty(key) || condition == null) return;

        var registration = new GetterRegistration
        {
            Condition = condition,
            Kind = kind,
            Message = message ?? string.Empty,
            ChannelTag = string.IsNullOrEmpty(channelTag) ? "Common" : channelTag,
            Once = once,
            Owner = owner,
            HasOwner = !ReferenceEquals(owner, null),
        };
        s_WatchGetters[key] = registration;
        EvaluateRegistrationIfRunning(key, registration);
#endif
    }

    /// <summary>
    /// 발동해서 멈춘(once) 조건을 다시 대기 상태로 돌립니다. 조건이 지금 참이면 다음 평가에서 다시 발동합니다. 메인 스레드 전용.
    /// </summary>
    [Conditional("USE_HLOG")]
    public static void ResetCondition(string key)
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.Watch)) return;
        if (string.IsNullOrEmpty(key) || !s_WatchGetters.TryGetValue(key, out var registration) || registration.Condition == null) return;

        registration.Disarmed = false;
        registration.LastResult = false;
        registration.HasShownState = false;
        EvaluateRegistrationIfRunning(key, registration);
#endif
    }

    /// <summary>
    /// 등록된 게터를 평가해 값이 바뀌었으면 반영합니다. 프레임당 한 번만 평가합니다. 메인 스레드 전용.
    /// (PlayerLoop에서 자동 호출. 인게임 UI도 PlayerLoop 시스템이 빠진 경우를 대비해 호출)
    /// </summary>
    public static void PollWatchGetters()
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.PollWatchGetters)) return;
        PollInternal();
#endif
    }

    /// <summary>
    /// 다른 스레드에서 들어온 대기 로그와 태그 이벤트를 처리합니다. 프레임당 처리량에 상한이 있습니다. 메인 스레드 전용.
    /// </summary>
    public static void FlushPendingLogs()
    {
#if USE_HLOG
        if (!RequireMainThread(MainThreadApi.FlushPendingLogs)) return;
        FlushInternal();
#endif
    }

    public static string FilterStackTrace(string stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace)) return string.Empty;

        var lines = stackTrace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();

        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("UnityEngine.Debug") ||
                trimmed.StartsWith("UnityEngine.Logger") ||
                trimmed.StartsWith("UnityEngine.StackTraceUtility") ||
                trimmed.StartsWith("UnityEngine.Application") ||
                trimmed.StartsWith("HLog.") ||
                trimmed.StartsWith("HLog:") ||
                trimmed.StartsWith("LogChannel:") ||
                trimmed.StartsWith("LogChannel.") ||
                trimmed.StartsWith("HB_Log:") ||
                trimmed.StartsWith("HB_Log.") ||
                trimmed.Contains("HLogCore.cs") ||
                trimmed.Contains("LogChannel.cs"))
            {
                continue;
            }

            sb.AppendLine(line);
        }

        string result = sb.ToString().TrimEnd();
        return string.IsNullOrEmpty(result) ? stackTrace : result;
    }

    // ---------------------------------------------------------------------------------------------
    // 내부: 스레드 검사 (패키지 내부 · InGameConsole에서 사용)
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// 메인 스레드면 true. 아니면 처리하지 않도록 false를 돌려주고 API별로 처음 한 번만 에러 로그를 남긴다.
    /// </summary>
    internal static bool RequireMainThread(MainThreadApi api)
    {
#if USE_HLOG
        if (IsMainThread) return true;

        if (Interlocked.CompareExchange(ref s_ThreadViolationReported[(int)api], 1, 0) == 0)
        {
            UnityEngine.Debug.LogError($"[HLog] {api}: 메인 스레드에서만 호출할 수 있습니다. 이 호출은 처리되지 않았습니다. (같은 API의 이후 위반은 다시 알리지 않습니다)");
        }
        return false;
#else
        return true;
#endif
    }

#if USE_HLOG
    private static bool IsMainThread
    {
        get
        {
            int mainThreadId = Volatile.Read(ref s_MainThreadId);
            if (mainThreadId == 0)
            {
                // 초기화 지점보다 먼저 불린 경우: Unity 메인 스레드에만 있는 SynchronizationContext로 판별해 확정한다.
                // 다른 스레드를 메인으로 등록하지 않도록 확신할 수 없으면 false.
                var context = SynchronizationContext.Current;
                if (context == null || context.GetType().Name != "UnitySynchronizationContext") return false;
                CaptureMainThreadId();
                return true;
            }
            return Thread.CurrentThread.ManagedThreadId == mainThreadId;
        }
    }

    private static void CaptureMainThreadId()
    {
        Volatile.Write(ref s_MainThreadId, Thread.CurrentThread.ManagedThreadId);
    }

    private static int s_DiscoveryWarned;

    private static void WarnDiscoveryFailedOnce(Exception ex)
    {
#if UNITY_EDITOR
        if (Interlocked.Exchange(ref s_DiscoveryWarned, 1) == 0)
        {
            UnityEngine.Debug.LogWarning($"[HLog] 채널 목록을 찾는 중 문제가 생겨 일부 채널이 필터에 미리 표시되지 않을 수 있습니다: {ex.Message}");
        }
#endif
    }

    // ---------------------------------------------------------------------------------------------
    // 내부: 채널 Exception 태그
    // ---------------------------------------------------------------------------------------------

    internal static string PushChannelTag(string tag)
    {
        string previous = s_CurrentChannelTag;
        s_CurrentChannelTag = tag;
        return previous;
    }

    internal static void PopChannelTag(string previous)
    {
        s_CurrentChannelTag = previous;
    }

    // ---------------------------------------------------------------------------------------------
    // 내부: 로그 수집
    // ---------------------------------------------------------------------------------------------

    private static void HandleUnityLogThreaded(string condition, string stackTrace, LogType type)
    {
        if (s_SuppressCoreCapture) return;
        if (!Volatile.Read(ref s_IsLogEnabled)) return;
#if UNITY_EDITOR
        // 컴파일 메시지는 SetCompilerMessages가 넣는다 (콜백은 컴파일이 끝난 뒤 같은 글로 또 온다)
        if ((type == LogType.Error || type == LogType.Warning) && Volatile.Read(ref s_CompilerMessageTexts).Contains(condition)) return;
#endif

        DateTime receivedAt = DateTime.Now;
        // 채널 로그 호출 중이면 그 채널 태그 (LogChannel이 출력하는 동안만 이 스레드에 설정됨 — 문자열에서 다시 해석하지 않는다).
        // 그 사이 같은 스레드에서 동기로 나온 다른 로그(메시지 ToString 안의 Debug.Log, 다른 로그 구독자가 남기는 로그 등)에
        // 붙지 않도록, 예외가 아니면 Logger 형식("태그: …")으로 시작할 때만 쓴다. 예외는 Logger가 접두사를 붙이지 않는다
        string channelTag = s_CurrentChannelTag;
        if (channelTag != null && type != LogType.Exception && !LogEntry.HasTagPrefix(condition, channelTag))
            channelTag = null;

        if (IsMainThread)
        {
            long generation;
            lock (s_IngressGate)
            {
                if (!s_IsRunning) return;
                generation = s_LogGeneration;
            }

            if (string.IsNullOrEmpty(stackTrace))
            {
#if UNITY_EDITOR
                stackTrace = StackTraceUtility.ExtractStackTrace();
#endif
            }
            AddEntry(new LogEntry(condition, stackTrace, type, receivedAt, channelTag), generation);
            return;
        }

        lock (s_IngressGate)
        {
            if (!s_IsRunning) return;

            // 처리 시스템이 빠진 경우에도 무한히 커지지 않도록 가장 오래된 것부터 버린다
            if (s_PendingLogs.Count >= Volatile.Read(ref s_Capacity))
            {
                s_PendingLogs.Dequeue();
            }
            s_PendingLogs.Enqueue(new PendingLog(condition, stackTrace, type, receivedAt, channelTag, s_LogGeneration));
        }
    }

    /// <summary>
    /// Unity 로그 콜백을 거치지 않은 기록을 넣는다 (시험용). 메인 스레드 전용.
    /// Unity 콘솔에는 다시 찍지 않는다.
    /// </summary>
    internal static void AddExternalEntry(string message, LogType type)
    {
        if (!RequireMainThread(MainThreadApi.AddExternalEntry)) return;
        if (!Volatile.Read(ref s_IsLogEnabled)) return;

        AddEntry(new LogEntry(message, string.Empty, type), Volatile.Read(ref s_LogGeneration));
    }

#if UNITY_EDITOR
    /// <summary>
    /// 지금 컴파일 상태의 경고 · 오류로 바꿔 끼운다 (에디트 모드, 컴파일이 끝날 때 · 리로드 뒤). 메인 스레드 전용.
    /// 예전 컴파일 메시지 중 없어진 것과, 같은 글로 콜백을 통해 먼저 들어온 항목을 기록에서 빼고, 기록에 없는 것만 뒤에 붙인 뒤 <see cref="OnHistoryReplaced"/>를 낸다.
    /// 예전과 (글, 종류)가 같은 메시지는 그 항목을 그대로 둔다 (기록 속 자리 · 창의 선택이 컴파일마다 풀리지 않게).
    /// </summary>
    internal static void SetCompilerMessages(IReadOnlyList<KeyValuePair<string, LogType>> messages)
    {
        if (!RequireMainThread(MainThreadApi.SetCompilerMessages)) return;

        var texts = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < messages.Count; i++) texts.Add(messages[i].Key);

        var previousTexts = Volatile.Read(ref s_CompilerMessageTexts);
        Volatile.Write(ref s_CompilerMessageTexts, texts);
        bool enabled = Volatile.Read(ref s_IsLogEnabled);

        lock (s_Lock)
        {
            var previousEntries = new HashSet<LogEntry>(s_CompilerEntries);
            var reusable = new List<LogEntry>(s_CompilerEntries);
            var entries = new LogEntry[messages.Count];
            for (int i = 0; i < messages.Count; i++)
            {
                int found = -1;
                for (int j = 0; j < reusable.Count; j++)
                {
                    if (reusable[j].LogType == messages[i].Value && string.Equals(reusable[j].RawMessage, messages[i].Key, StringComparison.Ordinal))
                    {
                        found = j;
                        break;
                    }
                }
                if (found >= 0)
                {
                    entries[i] = reusable[found];
                    reusable.RemoveAt(found);
                }
                else
                {
                    entries[i] = new LogEntry(messages[i].Key, string.Empty, messages[i].Value);
                }
            }

            var keep = new HashSet<LogEntry>(entries);
            var inRing = new HashSet<LogEntry>();
            s_Ring.RemoveWhereNot(entry =>
            {
                if (keep.Contains(entry))
                {
                    inRing.Add(entry);
                    return true;
                }
                bool remove = previousEntries.Contains(entry)
                              || ((entry.LogType == LogType.Error || entry.LogType == LogType.Warning)
                                  && (texts.Contains(entry.RawMessage) || previousTexts.Contains(entry.RawMessage)));
                if (remove) UpdateLogCountsLocked(entry, -1);
                return !remove;
            });

            s_CompilerEntries = entries;
            if (enabled)
            {
                // 그대로 둔 항목이라도 Clear(경고) · 상한으로 기록에서 빠졌으면 다시 넣는다
                foreach (var entry in entries)
                {
                    if (!inRing.Contains(entry)) PushLocked(entry);
                }
            }
        }

        foreach (var handler in s_HistoryReplaced.Snapshot)
        {
            try { handler(); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
    }
#endif

    /// <summary>링에 넣고 개수를 맞춘다 (밀려난 것은 빼고). s_Lock 안에서</summary>
    private static void PushLocked(LogEntry entry)
    {
        var evicted = s_Ring.Push(entry);
        if (evicted != null) UpdateLogCountsLocked(evicted, -1);
        UpdateLogCountsLocked(entry, 1);
    }

    private static void AddEntry(LogEntry entry, long generation)
    {
        bool newTagFound = false;

        lock (s_Lock)
        {
            // Clear/Shutdown 이후에 도착한 이전 세대 로그는 기록하지 않는다
            if (generation != Volatile.Read(ref s_LogGeneration)) return;

            PushLocked(entry);

            if (!string.IsNullOrEmpty(entry.Tag) && s_KnownTags.Add(entry.Tag))
            {
                newTagFound = true;
            }
        }

        if (newTagFound)
        {
            RaiseTagDiscovered(entry.Tag);
        }

        foreach (var handler in s_LogAdded.Snapshot)
        {
            try { handler(entry); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
    }

    private static void ClearRingLocked()
    {
        s_Ring.Clear();
        s_InfoCount = 0;
        s_WarningCount = 0;
        s_ErrorCount = 0;
        s_UntaggedCount = 0;
    }

    /// <summary>링 버퍼 크기를 바꾼다. 최신 로그부터 새 크기만큼 남긴다. 메인 스레드.</summary>
    private static void SetCapacity(int capacity)
    {
        lock (s_Lock)
        {
            if (capacity == s_Ring.Capacity) return;

            int drop = Math.Max(0, s_Ring.Count - capacity);
            for (int i = 0; i < drop; i++)
            {
                UpdateLogCountsLocked(s_Ring[i], -1);
            }
            s_Ring.Resize(capacity);
            Volatile.Write(ref s_Capacity, capacity);
        }
    }

    private static void UpdateLogCountsLocked(LogEntry entry, int delta)
    {
        switch (entry.LogType)
        {
            case LogType.Log: s_InfoCount += delta; break;
            case LogType.Warning: s_WarningCount += delta; break;
            default: s_ErrorCount += delta; break;
        }

        if (string.IsNullOrEmpty(entry.Tag))
            s_UntaggedCount += delta;
    }

    // ---------------------------------------------------------------------------------------------
    // 내부: 프레임 처리 (PlayerLoop · 에디터 업데이트 · UI 폴백)
    // ---------------------------------------------------------------------------------------------

    private static void InstallTickIntoPlayerLoop()
    {
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        if (loop.subSystemList == null) return;

        for (int i = 0; i < loop.subSystemList.Length; i++)
        {
            ref var phase = ref loop.subSystemList[i];
            if (phase.type != typeof(UnityEngine.PlayerLoop.Update)) continue;

            var systems = phase.subSystemList ?? Array.Empty<PlayerLoopSystem>();
            if (Array.Exists(systems, s => s.type == typeof(HLogTick)))
                return;

            var newSystems = new PlayerLoopSystem[systems.Length + 1];
            newSystems[0] = new PlayerLoopSystem
            {
                type = typeof(HLogTick),
                updateDelegate = TickRuntime
            };
            Array.Copy(systems, 0, newSystems, 1, systems.Length);
            phase.subSystemList = newSystems;

            PlayerLoop.SetPlayerLoop(loop);
            return;
        }

        UnityEngine.Debug.LogWarning("[HLogCore] PlayerLoop Update not found. Logs from other threads and Watch getters are processed only while the in-game console UI is updating.");
    }

    private static void TickRuntime()
    {
        FlushInternal();
        PollInternal();
    }

    private static void RefreshBudget()
    {
        int key;
#if UNITY_EDITOR
        key = Application.isPlaying ? Time.frameCount : unchecked(int.MinValue + s_EditorTick);
#else
        key = Time.frameCount;
#endif
        if (key == s_BudgetKey) return;
        s_BudgetKey = key;
        s_LogBudget = Volatile.Read(ref s_Capacity);
        s_TagBudget = MaxFlushTagsPerFrame;
    }

    private static void FlushInternal()
    {
        if (s_IsFlushing) return;

        lock (s_IngressGate)
        {
            if (!s_IsRunning) return;
        }

        s_IsFlushing = true;
        try
        {
            RefreshBudget();

            while (s_TagBudget > 0)
            {
                string tag;
                lock (s_TagGate)
                {
                    if (s_PendingTags.Count == 0) break;
                    tag = s_PendingTags.Dequeue();
                }
                s_TagBudget--;
                RaiseTagDiscovered(tag);
            }

            while (s_LogBudget > 0)
            {
                PendingLog log;
                lock (s_IngressGate)
                {
                    if (!s_IsRunning || s_PendingLogs.Count == 0) break;
                    log = s_PendingLogs.Dequeue();
                }
                s_LogBudget--;

                // 다른 스레드 로그는 스택을 메인 스레드에서 다시 뽑으면 엉뚱한 스택이 되므로 받은 그대로 기록
                AddEntry(new LogEntry(log.Condition, log.StackTrace, log.Type, log.Timestamp, log.ChannelTag), log.Generation);
            }
        }
        finally
        {
            s_IsFlushing = false;
        }
    }

    private static void RaiseTagDiscovered(string tag)
    {
        foreach (var handler in s_TagDiscovered.Snapshot)
        {
            try { handler(tag); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
    }

    /// <summary>
    /// 구독자 예외를 알린다. 이 로그를 다시 수집하면 같은 구독자가 또 불려 재귀할 수 있으므로 수집하지 않는다.
    /// </summary>
    private static void ReportSubscriberException(Exception ex)
    {
        bool previous = s_SuppressCoreCapture;
        s_SuppressCoreCapture = true;
        try
        {
            UnityEngine.Debug.LogException(ex);
        }
        catch
        {
            // 출력 핸들러 자체의 예외는 다시 보고하지 않는다
        }
        finally
        {
            s_SuppressCoreCapture = previous;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // 내부: Watch
    // ---------------------------------------------------------------------------------------------

    private static void PollInternal()
    {
        if (s_IsPolling || s_WatchGetters.Count == 0) return;

        lock (s_IngressGate)
        {
            if (!s_IsRunning) return;
        }

        // PlayerLoop와 UI 폴백이 같은 프레임에 불러도 한 번만 평가
        int frame = Time.frameCount;
        if (frame == s_LastPolledFrame) return;
        s_LastPolledFrame = frame;

        s_IsPolling = true;
        try
        {
            s_GetterPollBuffer.Clear();
            foreach (var kvp in s_WatchGetters)
            {
                s_GetterPollBuffer.Add(kvp);
            }

            for (int i = 0; i < s_GetterPollBuffer.Count; i++)
            {
                // 게터·구독자가 Shutdown을 부르면 남은 평가도 멈춘다
                lock (s_IngressGate)
                {
                    if (!s_IsRunning) break;
                }

                var kvp = s_GetterPollBuffer[i];
                EvaluateRegistration(kvp.Key, kvp.Value);
            }
        }
        finally
        {
            s_GetterPollBuffer.Clear();
            s_IsPolling = false;
        }
    }

    /// <summary>등록이 아직 그 키의 현재 등록인지 (게터·구독자가 평가 중에 해제·교체했으면 false)</summary>
    private static bool IsCurrentRegistration(string key, GetterRegistration registration)
    {
        return s_WatchGetters.TryGetValue(key, out var current) && ReferenceEquals(current, registration);
    }

    /// <summary>Shutdown은 Watch 평가도 멈춘다 — 실행 중이 아니면 등록만 두고 PollWatchGetters가 평가하게 한다</summary>
    private static void EvaluateRegistrationIfRunning(string key, GetterRegistration registration)
    {
        lock (s_IngressGate)
        {
            if (!s_IsRunning) return;
        }
        EvaluateRegistration(key, registration);
    }

    private static void EvaluateRegistration(string key, GetterRegistration registration)
    {
        if (!IsCurrentRegistration(key, registration)) return;

        // 소유자가 파괴되면, 파괴된 오브젝트를 캡처한 람다가 계속 실행되지 않도록 자동 해제
        if (registration.HasOwner && registration.Owner == null)
        {
            RemoveWatch(key);
            return;
        }

        if (registration.Condition != null)
        {
            EvaluateCondition(key, registration);
            return;
        }

        object value;
        string text;
        try
        {
            if (registration.Typed != null)
            {
                // 형식 있는 게터: 값이 같으면 박싱 · 변환 없이 끝 (매 프레임 할당 없음)
                if (!registration.Typed.ReadIfChanged(out value)) return;
            }
            else
            {
                value = registration.Getter();
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentRegistration(key, registration))
            {
                registration.HasLastRaw = false;
                registration.Typed?.Invalidate();
                SetWatchValue(key, $"<Error: {ex.Message}>");
            }
            return;
        }

        if (!IsCurrentRegistration(key, registration)) return;

        // 값 형식 · string은 값이 같으면 문자열 변환과 비교를 건너뛴다 (참조 형식은 내부가 바뀔 수 있어 매번 변환)
        // 형식 있는 게터는 위에서 이미 비교했다
        bool comparable = registration.Typed == null && (value is string || value is ValueType);
        if (comparable && registration.HasLastRaw && Equals(registration.LastRaw, value)) return;

        try
        {
            text = ConvertWatchValue(value);
        }
        catch (Exception ex)
        {
            text = $"<Error: {ex.Message}>";
        }

        // ToString 안에서 재진입해 해제·교체했을 수 있다
        if (!IsCurrentRegistration(key, registration)) return;

        registration.HasLastRaw = comparable;
        registration.LastRaw = comparable ? value : null;
        SetWatchValue(key, text);
    }

    private static void EvaluateCondition(string key, GetterRegistration registration)
    {
        bool result;
        try
        {
            result = registration.Condition();
        }
        catch (Exception ex)
        {
            // 매 프레임 같은 예외가 반복되지 않도록 한 번 알리고 해제
            if (IsCurrentRegistration(key, registration))
            {
                UnityEngine.Debug.LogError($"[HLog] 조건 '{key}' 평가 중 예외가 나서 해제했습니다: {ex.GetType().Name}: {ex.Message}");
                RemoveWatch(key);
            }
            return;
        }

        // 조건 안에서 해제·교체했을 수 있다
        if (!IsCurrentRegistration(key, registration)) return;

        bool rising = result && !registration.LastResult;
        registration.LastResult = result;

        // 꺼진 채널은 발동하지 않는다 (횟수 · once 해제도 하지 않음 → 다시 켜면 다음 거짓→참에서 발동)
        if (rising && !registration.Disarmed && GetChannel(registration.ChannelTag).IsActive)
        {
            registration.HitCount++;
            registration.LastHitTime = DateTime.Now;
            if (registration.Once) registration.Disarmed = true;

            UpdateConditionText(key, registration);
            FireCondition(key, registration);
            return;
        }

        UpdateConditionText(key, registration);
    }

    /// <summary>표시 문자열은 상태가 바뀔 때만 만든다 (매 프레임 할당하지 않도록)</summary>
    private static void UpdateConditionText(string key, GetterRegistration registration)
    {
        if (registration.HasShownState
            && registration.ShownResult == registration.LastResult
            && registration.ShownHitCount == registration.HitCount
            && registration.ShownDisarmed == registration.Disarmed)
        {
            return;
        }

        registration.HasShownState = true;
        registration.ShownResult = registration.LastResult;
        registration.ShownHitCount = registration.HitCount;
        registration.ShownDisarmed = registration.Disarmed;

        string text = $"[{registration.Kind}] {(registration.LastResult ? "True" : "False")}";
        if (registration.HitCount > 0)
        {
            text += $" · Hit {registration.HitCount}회 (마지막 {registration.LastHitTime:HH:mm:ss})";
        }
        if (registration.Disarmed)
        {
            text += " · 완료";
        }
        SetWatchValue(key, text);
    }

    private static void FireCondition(string key, GetterRegistration registration)
    {
        var channel = GetChannel(registration.ChannelTag);
#if UNITY_EDITOR
        if (registration.Kind == WatchConditionKind.Report)
        {
            // 리포트 파일 + 에러 로그 + 일시정지 (ReportIf와 같은 동작)
            channel.ReportIf(true, $"{key}: {registration.Message}");
            return;
        }
        channel.Error($"[BreakWhen Hit] {key}: {registration.Message}");
        UnityEngine.Debug.Break();
#else
        channel.Error($"[{registration.Kind}When Hit] {key}: {registration.Message}");
#endif
    }

    private static string ConvertWatchValue(object value)
    {
        if (value == null) return "null";

        if (value is UnityEngine.Object uObj)
        {
            if (uObj == null) return "null";
            return string.IsNullOrEmpty(uObj.name) ? uObj.GetType().Name : $"{uObj.name} ({uObj.GetType().Name})";
        }

        return value.ToString() ?? "null";
    }

    private static void SetWatchValue(string key, string text)
    {
        bool changed = false;
        lock (s_Lock)
        {
            if (s_WatchMap.TryGetValue(key, out var entry))
            {
                if (!string.Equals(entry.Value, text, StringComparison.Ordinal))
                {
                    entry.Value = text;
                    entry.Timestamp = DateTime.Now;
                    changed = true;
                }
            }
            else
            {
                s_WatchMap[key] = new WatchEntry(key, text);
                changed = true;
            }
        }

        if (!changed) return;

        foreach (var handler in s_WatchUpdated.Snapshot)
        {
            try { handler(key, text); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
    }

    private static void RemoveWatch(string key)
    {
        if (string.IsNullOrEmpty(key)) return;

        bool removedGetter = s_WatchGetters.Remove(key);
        bool removedEntry;
        lock (s_Lock)
        {
            removedEntry = s_WatchMap.Remove(key);
        }

        if (!removedGetter && !removedEntry) return;

        foreach (var handler in s_WatchRemoved.Snapshot)
        {
            try { handler(key); }
            catch (Exception ex) { ReportSubscriberException(ex); }
        }
    }
#endif
}
