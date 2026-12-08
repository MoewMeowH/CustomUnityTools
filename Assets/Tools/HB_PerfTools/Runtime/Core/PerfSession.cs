using System;
using System.IO;
using System.Threading;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf
{
    /// <summary>연동(HB.Perf.InGameConsole 등)이 세션 시작 · 끝에 받는 정보.</summary>
    internal sealed class PerfSessionInfo
    {
        public HBPerfSettings Settings;
        public string SessionDir;
        public int Generation;
    }

    /// <summary>
    /// 녹화 세션 수명주기. SubsystemRegistration에서 이전 세션을 정리하고 정적 상태를 초기화하며(Domain Reload를 끈 재진입 대비),
    /// BeforeSceneLoad에서 설정을 읽어 세션을 시작한다 (에디터는 RecordInEditorPlayMode가 켜졌을 때만).
    /// 종료는 Application.quitting (에디터에서는 Play Mode 종료 때도 온다).
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfSession
    {
        public const string PackageVersion = "1.2.0";
        public const int StopJoinTimeoutMs = 1000;

        private static PerfSessionRuntime s_Current;
        private static int s_MainThreadId;
        private static int s_Generation;

        /// <summary>세션 시작 뒤 (메인 스레드). 연동은 자기 SubsystemRegistration에서 -= 뒤 += 로 구독한다.</summary>
        internal static event Action<PerfSessionInfo> SessionStarted;
        /// <summary>세션 정리 직전 (메인 스레드). 연동은 여기서 구독을 푼다.</summary>
        internal static event Action<PerfSessionInfo> SessionEnding;

        public static PerfSessionRuntime Current => s_Current;
        public static int MainThreadId => s_MainThreadId;
        public static int Generation => Volatile.Read(ref s_Generation);
        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == s_MainThreadId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            Stop();
            s_MainThreadId = Thread.CurrentThread.ManagedThreadId;
            // 이전 Play의 PlayerLoop 단계가 남았으면 걷는다 (Domain Reload를 끈 재진입)
            PerfPlayerLoop.Remove();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void OnBeforeSceneLoad()
        {
            var settings = HBPerfSettings.LoadForSession();
            if (Application.isEditor && !settings.RecordInEditorPlayMode)
            {
                // 에셋이 없어 만든 기본값 객체는 쓰지 않으면 바로 지운다 (Play 진입마다 쌓이지 않게)
                if (settings.IsTransientDefault) Object.Destroy(settings);
                return;
            }
            Start(settings, DefaultRoot(), true, settings.IsTransientDefault);
        }

        public static string DefaultRoot() => Path.Combine(Application.persistentDataPath, SessionSchema.RootFolder);

        /// <summary>
        /// 세션 시작 (메인 스레드). installHooks = PlayerLoop 단계 · 훅 GameObject · Unity 이벤트 구독.
        /// ownsSettings면 세션 종료 때 설정 객체를 Destroy한다 (에셋이 없어 만든 기본값).
        /// </summary>
        internal static PerfSessionRuntime Start(HBPerfSettings settings, string root, bool installHooks, bool ownsSettings = false, int remotePortForTest = -1)
        {
            Stop();
            s_MainThreadId = Thread.CurrentThread.ManagedThreadId;
            int generation = Interlocked.Increment(ref s_Generation);
            PerfScopes.BeginGeneration();

            var runtime = new PerfSessionRuntime(settings, root, generation, installHooks, ownsSettings, remotePortForTest);
            s_Current = runtime;
            runtime.Begin();
            PerfBackendRegistry.Register(runtime.Backend);

            Invoke(SessionStarted, runtime.Info);
            return runtime;
        }

        /// <summary>세션 끝 (메인 스레드, 멱등).</summary>
        internal static void Stop()
        {
            var runtime = s_Current;
            if (runtime == null) return;
            s_Current = null;
            Invoke(SessionEnding, runtime.Info);
            runtime.Shutdown();
            // 백엔드는 Closed 상태로 등록을 남긴다 — 다음 세션이 바꿀 때까지 EndScope가 ATrace 구간을 닫을 수 있게
        }

        internal static PerfSessionRuntime StartForTest(HBPerfSettings settings, string outputRoot) =>
            Start(settings, outputRoot, Application.isPlaying);

        /// <summary>시험용: 설정 · 빌드 종류와 상관없이 원격 명령을 연다 (port 0 = 빈 포트).</summary>
        internal static PerfSessionRuntime StartWithRemoteForTest(HBPerfSettings settings, string outputRoot, int port = 0) =>
            Start(settings, outputRoot, Application.isPlaying, false, port);

        internal static void StopForTest() => Stop();

        /// <summary>연동이 이벤트를 넣는다 (아무 스레드).</summary>
        internal static bool Enqueue(bool high, PerfEventKind kind, string text, string text2 = null, double value = 0)
        {
            var runtime = s_Current;
            return runtime != null && runtime.Enqueue(high, kind, text, text2, value);
        }

        private static void Invoke(Action<PerfSessionInfo> handler, PerfSessionInfo info)
        {
            if (handler == null) return;
            foreach (Action<PerfSessionInfo> h in handler.GetInvocationList())
            {
                try { h(info); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }
    }

    /// <summary>PlayerLoop PostLateUpdate 끝 표본 단계.</summary>
    internal static class PerfPlayerLoop
    {
        internal struct PerfSampleStep { }

        public static void Install(PlayerLoopSystem.UpdateFunction step)
        {
            var root = PlayerLoop.GetCurrentPlayerLoop();
            RemoveFrom(ref root);
            var systems = root.subSystemList;
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i].type != typeof(PostLateUpdate)) continue;
                var subs = systems[i].subSystemList ?? Array.Empty<PlayerLoopSystem>();
                var list = new PlayerLoopSystem[subs.Length + 1];
                Array.Copy(subs, list, subs.Length);
                list[subs.Length] = new PlayerLoopSystem { type = typeof(PerfSampleStep), updateDelegate = step };
                systems[i].subSystemList = list;
                break;
            }
            PlayerLoop.SetPlayerLoop(root);
        }

        public static void Remove()
        {
            var root = PlayerLoop.GetCurrentPlayerLoop();
            if (RemoveFrom(ref root)) PlayerLoop.SetPlayerLoop(root);
        }

        /// <summary>설치된 표본 단계 수 (시험용).</summary>
        internal static int CountInstalled()
        {
            int count = 0;
            var root = PlayerLoop.GetCurrentPlayerLoop();
            if (root.subSystemList == null) return 0;
            foreach (var s in root.subSystemList)
            {
                if (s.subSystemList == null) continue;
                foreach (var sub in s.subSystemList)
                    if (sub.type == typeof(PerfSampleStep)) count++;
            }
            return count;
        }

        private static bool RemoveFrom(ref PlayerLoopSystem root)
        {
            bool removed = false;
            var systems = root.subSystemList;
            if (systems == null) return false;
            for (int i = 0; i < systems.Length; i++)
            {
                var subs = systems[i].subSystemList;
                if (subs == null) continue;
                int keep = 0;
                foreach (var s in subs)
                    if (s.type != typeof(PerfSampleStep)) keep++;
                if (keep == subs.Length) continue;

                var list = new PlayerLoopSystem[keep];
                int k = 0;
                foreach (var s in subs)
                    if (s.type != typeof(PerfSampleStep)) list[k++] = s;
                systems[i].subSystemList = list;
                removed = true;
            }
            return removed;
        }
    }

    /// <summary>세션 하나의 상태 (녹화 코어 · 쓰기 스레드 · 카운터 · 훅 · 스크린샷).</summary>
    internal sealed class PerfSessionRuntime
    {
        private struct CounterDef
        {
            public PerfCounter Id;
            public string Category, Name, Unit;
            public bool IsTime;

            public CounterDef(PerfCounter id, string category, string name, bool isTime)
            {
                Id = id;
                Category = category;
                Name = name;
                IsTime = isTime;
                Unit = isTime ? "ns" : name.EndsWith("Count") ? "count" : "bytes";
            }
        }

        // 릴리즈 플레이어에서 열리는 것을 실측으로 고른 목록 (PC D3D12 · Mono). 열 수 없는 것은 Valid=false로 헤더에 남는다
        private static readonly CounterDef[] s_Counters =
        {
            new CounterDef(PerfCounter.CpuMain, "Render", "CPU Main Thread Frame Time", true),
            new CounterDef(PerfCounter.CpuRender, "Render", "CPU Render Thread Frame Time", true),
            new CounterDef(PerfCounter.CpuTotal, "Render", "CPU Total Frame Time", true),
            new CounterDef(PerfCounter.Gpu, "Render", "GPU Frame Time", true),
            new CounterDef(PerfCounter.DrawCalls, "Render", "Draw Calls Count", false),
            new CounterDef(PerfCounter.Batches, "Render", "Batches Count", false),
            new CounterDef(PerfCounter.SetPassCalls, "Render", "SetPass Calls Count", false),
            new CounterDef(PerfCounter.Triangles, "Render", "Triangles Count", false),
            new CounterDef(PerfCounter.Vertices, "Render", "Vertices Count", false),
            new CounterDef(PerfCounter.TotalUsed, "Memory", "Total Used Memory", false),
            new CounterDef(PerfCounter.GcUsed, "Memory", "GC Used Memory", false),
            new CounterDef(PerfCounter.GcReserved, "Memory", "GC Reserved Memory", false),
            new CounterDef(PerfCounter.Resident, "Memory", "App Resident Memory", false),
            new CounterDef(PerfCounter.RenderTextures, "Render", "Render Textures Bytes", false),
            new CounterDef(PerfCounter.GcCollect, "GC", "GC.Collect", true),
            new CounterDef(PerfCounter.WaitForTargetFps, "VSync", "WaitForTargetFPS", true),
            new CounterDef(PerfCounter.WaitForPresent, "Render", "Gfx.WaitForPresentOnGfxThread", true),
        };

        private const float NsToMs = 1e-6f;

        private readonly HBPerfSettings m_Settings;
        private readonly int m_Generation;
        private readonly bool m_InstallHooks;
        private readonly bool m_OwnsSettings;
        private readonly PerfClock m_Clock = new PerfClock();
        private readonly PerfEventQueue m_Queue;
        private readonly PerfRecorder m_Recorder;
        private readonly SessionDiskWriter m_Writer;
        private readonly PerfBackend m_Backend;
        private readonly ProfilerRecorder[] m_Recorders = new ProfilerRecorder[s_Counters.Length];
        private readonly OpenScope[] m_OpenScopes = new OpenScope[FrameSnapshot.MaxOpenScopes];
        private readonly PerfScreenshot m_Screenshot;
        private readonly PerfCensus m_Census;
        private readonly IDeviceSignalSource m_SignalSource;
        private readonly PerfDeviceSignals m_Signals;
        private readonly PlayerLoopSystem.UpdateFunction m_Step;
        private readonly Func<int> m_FrameIndexForCapture;
        private readonly int m_SdkInt;
        private readonly PerfRemote m_Remote;
        private readonly string m_RemoteStatus;

        private GameObject m_HookObject;
        private bool m_Subscribed;
        private bool m_Shutdown;
        private int m_LastSampledUnityFrame = -1;
        private int m_WrongThreadWarned;
        private string m_WrongThreadApi;

        public PerfSessionRuntime(HBPerfSettings settings, string root, int generation, bool installHooks, bool ownsSettings, int remotePortForTest = -1)
        {
            m_Settings = settings;
            m_Generation = generation;
            m_InstallHooks = installHooks;
            m_OwnsSettings = ownsSettings;
            m_Queue = new PerfEventQueue(m_Clock);
            m_SdkInt = ReadSdkInt();
            PerfAndroidTrace.Initialize(settings.ExportAndroidTrace, m_SdkInt);

            OpenRecorders();
            m_SignalSource = PerfDeviceSignals.CreateSource(m_SdkInt);
            string sessionName = SessionDiskWriter.NewSessionName(DateTime.Now);
            m_RemoteStatus = remotePortForTest >= 0 ? null
                : PerfRemote.StatusFor(settings, Application.isEditor, Debug.isDebugBuild, Application.platform == RuntimePlatform.Android);
            if (m_RemoteStatus == null)
            {
                // 헤더에 상태를 적으려고 쓰기 준비 전에 연다 (PerfRemote는 세션 참조만 들고, 세션 폴더 · 녹화기는 명령을 받을 때 쓴다)
                int port = remotePortForTest >= 0 ? remotePortForTest : settings.RemotePort;
                try
                {
                    m_Remote = new PerfRemote(this, port);
                    m_RemoteStatus = "enabled (127.0.0.1:" + m_Remote.Port + ", logcat tag " + PerfRemote.LogcatTag + ")";
                }
                catch (Exception e)
                {
                    // 포트를 쓰고 있는 등 — 녹화는 그대로 하고 원격만 끈다 (헤더 features.remote · 경고 한 줄)
                    m_RemoteStatus = "failed (" + e.GetType().Name + ": " + e.Message + ")";
                    Debug.LogWarning("[HBPerf] Remote commands not started: " + e.GetType().Name + ": " + e.Message);
                }
            }
            try
            {
                m_Writer = new SessionDiskWriter(root, sessionName, BuildHeaderBody(sessionName), settings.MaxSessions,
                    (long)settings.MaxStorageMB * 1024 * 1024, m_Clock, m_Queue);
                m_Recorder = new PerfRecorder(PerfRecorderConfig.From(settings), m_Writer, m_Queue, m_Clock);
                m_FrameIndexForCapture = FrameIndexForCapture;
                m_Screenshot = new PerfScreenshot(settings, m_Recorder, m_Writer, generation, m_FrameIndexForCapture);
                m_Recorder.HitchGroupStarted = OnHitchGroupStarted;
                m_Census = new PerfCensus(settings, m_Recorder, m_Clock, m_Writer);
                m_Signals = new PerfDeviceSignals(m_SignalSource, m_Recorder);
                Info = new PerfSessionInfo { Settings = settings, SessionDir = m_Writer.SessionDir, Generation = generation };
                m_Backend = new PerfBackend(this);
                m_Step = Tick;

                m_Recorder.ManualScreenshotRequested = m_Screenshot.TryScheduleManual;
                if (m_Remote != null)
                {
                    m_Writer.ManualSaveWritten = m_Remote.OnManualSaveWritten;
                    m_Writer.ManualScreenshotWritten = m_Remote.OnManualScreenshot;
                    m_Writer.CensusWritten = m_Remote.OnCensusWritten;
                    m_Writer.LogcatTag = PerfRemote.LogcatTag;
                    m_Writer.LogcatFields = m_Remote.LogcatFields;
                    m_Screenshot.ManualShotFailed = m_Remote.OnManualScreenshot;
                }
            }
            catch
            {
                // 먼저 연 원격 소켓이 포트를 쥔 채 남지 않게
                m_Remote?.Dispose();
                throw;
            }
        }

        public PerfSessionInfo Info { get; }
        public PerfBackend Backend => m_Backend;
        public PerfRecorder Recorder => m_Recorder;
        public SessionDiskWriter Writer => m_Writer;
        internal PerfCensus Census => m_Census;
        internal PerfDeviceSignals Signals => m_Signals;
        public PerfEventQueue Queue => m_Queue;
        public PerfClock Clock => m_Clock;
        public int Generation => m_Generation;
        public bool IsShutdown => m_Shutdown;
        public string SessionDir => m_Writer.SessionDir;
        internal PerfRemote Remote => m_Remote;

        internal void Begin()
        {
            m_Writer.Start();
            if (!m_InstallHooks) return;

            PerfPlayerLoop.Install(m_Step);
            m_HookObject = new GameObject("HBPerf.Lifecycle") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(m_HookObject);
            m_HookObject.AddComponent<PerfLifecycleHook>().Owner = this;

            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            SceneManager.activeSceneChanged += OnActiveSceneChanged;
            Application.lowMemory += OnLowMemory;
            Application.quitting += OnQuitting;
            QualitySettings.activeQualityLevelChanged += OnQualityChanged;
            Application.logMessageReceivedThreaded += OnLogThreaded;
            m_Subscribed = true;
        }

        // ---- 프레임 ----

        /// <summary>PlayerLoop 단계 (시험은 직접 부른다).</summary>
        internal void Tick()
        {
            if (m_Shutdown) return;
            PerfAndroidTrace.RefreshEnabled();
            FlushWrongThreadWarning();
            m_Remote?.Tick();
            if (m_Recorder.Paused) return;

            var s = new FrameSample { RawMs = m_Clock.RawNow() };
            ReadCounters(ref s);
            m_Recorder.OnFrame(ref s);
            m_LastSampledUnityFrame = Time.frameCount;
            AfterFrame(s.ActiveMs);
        }

        /// <summary>표본 뒤: Census 예약 확인 → 기기 신호 폴링. 조사 비용은 다음 표본에 SelfCostCensus로 붙는다.</summary>
        private void AfterFrame(double activeMs)
        {
            m_Census.Tick(activeMs);
            m_Signals.Tick(activeMs);
        }

        /// <summary>시험용: 원시 시각을 정해 한 프레임 넣는다 (카운터는 읽지 않음).</summary>
        internal void TickForTest(double rawMs, float cpuMainMs = 0)
        {
            if (m_Shutdown) return;
            FlushWrongThreadWarning();
            var s = new FrameSample { RawMs = rawMs, CpuMainMs = cpuMainMs, ValidMask = 1u << (int)PerfCounter.CpuMain };
            m_Recorder.OnFrame(ref s);
            if (!m_Recorder.Paused) AfterFrame(s.ActiveMs);
        }

        /// <summary>Perf.Census (메인 스레드).</summary>
        internal void RunCensus(string label) => m_Census.Run(label, PerfCensus.TriggerManual);

        private void OnSceneEventForCensus() => m_Census.OnSceneEvent(m_Clock.ToActive(m_Clock.RawNow()));

        /// <summary>
        /// GPU 한 프레임 값(ns)이 표본인지. 0 이하는 결측(결과가 늦게 오는 프레임),
        /// 최근 <see cref="SessionSchema.GpuBoundFrames"/>프레임 동안 흐른 시간(windowMs)보다 크면 있을 수 없는 값.
        /// </summary>
        internal static bool IsGpuSample(long ns, double windowMs) => ns > 0 && ns * 1e-6 <= windowMs;

        /// <summary>
        /// 지금 프레임까지 최근 GpuBoundFrames프레임 동안 흐른 활성 시간 (일시정지 · 백그라운드 시간은 빼고 — 링은 일시정지에도 남는다).
        /// 링에 프레임이 모자라면 세션 시작부터.
        /// </summary>
        internal static double GpuWindowMs(FrameRing ring, double activeNowMs)
        {
            const int bound = SessionSchema.GpuBoundFrames;
            return ring.Count >= bound ? activeNowMs - ring.At(ring.Count - bound).ActiveMs : activeNowMs;
        }

        private void ReadCounters(ref FrameSample s)
        {
            uint mask = 0;
            var ring = m_Recorder.Ring;
            double gpuWindowMs = GpuWindowMs(ring, m_Clock.ToActive(s.RawMs));
            for (int i = 0; i < s_Counters.Length; i++)
            {
                ref var r = ref m_Recorders[i];
                if (!r.Valid) continue;
                long v = r.LastValue;
                var id = s_Counters[i].Id;
                if (id == PerfCounter.Gpu && !IsGpuSample(v, gpuWindowMs)) continue;
                mask |= 1u << (int)id;
                switch (id)
                {
                    case PerfCounter.CpuMain: s.CpuMainMs = v * NsToMs; break;
                    case PerfCounter.CpuRender: s.CpuRenderMs = v * NsToMs; break;
                    case PerfCounter.CpuTotal: s.CpuTotalMs = v * NsToMs; break;
                    case PerfCounter.Gpu: s.GpuMs = v * NsToMs; break;
                    case PerfCounter.DrawCalls: s.DrawCalls = (int)v; break;
                    case PerfCounter.Batches: s.Batches = (int)v; break;
                    case PerfCounter.SetPassCalls: s.SetPassCalls = (int)v; break;
                    case PerfCounter.Triangles: s.Triangles = v; break;
                    case PerfCounter.Vertices: s.Vertices = v; break;
                    case PerfCounter.TotalUsed: s.TotalUsedBytes = v; break;
                    case PerfCounter.GcUsed: s.GcUsedBytes = v; break;
                    case PerfCounter.GcReserved: s.GcReservedBytes = v; break;
                    case PerfCounter.Resident: s.ResidentBytes = v; break;
                    case PerfCounter.RenderTextures: s.RtBytes = v; break;
                    case PerfCounter.GcCollect: s.GcCollectMs = v * NsToMs; break;
                    case PerfCounter.WaitForTargetFps: s.WaitTargetFpsMs = v * NsToMs; break;
                    case PerfCounter.WaitForPresent: s.WaitPresentMs = v * NsToMs; break;
                }
            }
            s.ValidMask = mask;
        }

        private void OpenRecorders()
        {
            for (int i = 0; i < s_Counters.Length; i++)
            {
                try
                {
                    m_Recorders[i] = new ProfilerRecorder(s_Counters[i].Category, s_Counters[i].Name, 1, ProfilerRecorderOptions.Default);
                    m_Recorders[i].Start();
                }
                catch (Exception)
                {
                    m_Recorders[i] = default;
                }
            }
        }

        private int FrameIndexForCapture()
        {
            // 이번 Unity 프레임 표본을 이미 찍었으면 그 프레임, 아니면 곧 찍을 프레임
            long next = m_Recorder.FrameCount;
            return (int)(m_LastSampledUnityFrame == Time.frameCount ? next - 1 : next);
        }

        // ---- 이벤트 ----

        public bool Enqueue(bool high, PerfEventKind kind, string text, string text2, double value)
        {
            if (m_Shutdown) return false;
            return m_Queue.Enqueue(high, kind, text, text2, value);
        }

        private void OnHitchGroupStarted(int groupId, long frameIndex)
        {
            ref var latest = ref m_Recorder.Ring.Latest;
            m_Recorder.SetScreenshotState(m_Screenshot.TrySchedule(groupId, latest.ActiveMs));
        }

        internal void OnEndOfFrame()
        {
            if (!m_Shutdown) m_Screenshot.OnEndOfFrame();
        }

        internal void OnApplicationPause(bool paused)
        {
            if (m_Shutdown) return;
            double raw = m_Clock.RawNow();
            if (paused)
            {
                m_Recorder.Pause(raw);
            }
            else
            {
                m_Recorder.Resume(raw);
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            m_Recorder.AddEvent(PerfEventKind.Scene, scene.name, mode == LoadSceneMode.Additive ? "loaded_additive" : "loaded");
            m_Recorder.AddPendingFlags(PerfFrameFlags.SceneLoading);
            PerfAndroidTrace.Instant("HBPerf.Scene");
            OnSceneEventForCensus();
        }

        private void OnSceneUnloaded(Scene scene)
        {
            m_Recorder.AddEvent(PerfEventKind.Scene, scene.name, "unloaded");
            m_Recorder.AddPendingFlags(PerfFrameFlags.SceneLoading);
            OnSceneEventForCensus();
        }

        private void OnActiveSceneChanged(Scene previous, Scene next)
        {
            m_Recorder.AddEvent(PerfEventKind.Scene, next.name, "active");
            OnSceneEventForCensus();
        }

        private void OnLowMemory() => m_Recorder.AddEvent(PerfEventKind.LowMemory, null);

        private void OnQualityChanged(int previous, int current) =>
            m_Recorder.AddEvent(PerfEventKind.Quality, QualitySettings.names.Length > current && current >= 0 ? QualitySettings.names[current] : null, null, current);

        private void OnQuitting() => PerfSession.Stop();

        private static void OnLogThreaded(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Exception) PerfScopes.MarkExceptionOnCurrentThread();
        }

        // ---- 스레드 경고 ----

        internal void WarnWrongThread(string api)
        {
            if (Interlocked.CompareExchange(ref m_WrongThreadWarned, 1, 0) != 0) return;
            Volatile.Write(ref m_WrongThreadApi, api);
        }

        private void FlushWrongThreadWarning()
        {
            string api = Volatile.Read(ref m_WrongThreadApi);
            if (api == null) return;
            Volatile.Write(ref m_WrongThreadApi, null);
            Debug.LogWarning($"[HBPerf] Perf.{api} must be called on the main thread. Calls from other threads are ignored (warned once per session).");
            m_Recorder.AddEvent(PerfEventKind.ApiWrongThread, api);
        }

        // ---- 끝 ----

        /// <summary>
        /// 신규 기록 차단 → 백엔드 Closed → 진행 중 히치 확정 · 열린 스코프 기록 → 구독 · PlayerLoop · 카운터 · RT 해제 →
        /// 쓰기 스레드 종료 요청(최대 1초 대기) → header cleanExit · lock 삭제는 쓰기 스레드가. 멱등.
        /// </summary>
        internal void Shutdown()
        {
            if (m_Shutdown) return;
            m_Backend.Close();
            FlushWrongThreadWarning();

            int open = PerfScopes.CollectOpen(m_OpenScopes);
            for (int i = 0; i < open; i++)
            {
                ref var o = ref m_OpenScopes[i];
                m_Recorder.AddEvent(PerfEventKind.ScopeUnclosed, o.Name, o.ExceptionSeen ? "exception_seen" : null, o.ThreadId);
                o = default;
            }
            double raw = m_Clock.RawNow();
            try
            {
                m_Remote?.Dispose();
            }
            catch (Exception e)
            {
                // 녹화기 예외를 게임 코드로 던지지 않는다 — 나머지 종료(기록 마감 · 쓰기 스레드)는 이어 한다
                Debug.LogWarning("[HBPerf] Remote commands did not close cleanly: " + e.GetType().Name + ": " + e.Message);
            }
            m_Recorder.Close(raw, open);
            m_Shutdown = true;

            if (m_Subscribed)
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                SceneManager.sceneUnloaded -= OnSceneUnloaded;
                SceneManager.activeSceneChanged -= OnActiveSceneChanged;
                Application.lowMemory -= OnLowMemory;
                Application.quitting -= OnQuitting;
                QualitySettings.activeQualityLevelChanged -= OnQualityChanged;
                Application.logMessageReceivedThreaded -= OnLogThreaded;
                m_Subscribed = false;
            }
            if (m_InstallHooks) PerfPlayerLoop.Remove();
            for (int i = 0; i < m_Recorders.Length; i++)
            {
                m_Recorders[i].Dispose();
                m_Recorders[i] = default;
            }
            m_Screenshot.Dispose();
            m_Signals.Dispose();
            if (m_HookObject != null)
            {
                if (Application.isPlaying) Object.Destroy(m_HookObject);
                else Object.DestroyImmediate(m_HookObject);
                m_HookObject = null;
            }

            m_Writer.RequestStop(BuildFinalTail());
            m_Writer.Join(PerfSession.StopJoinTimeoutMs);
            m_Queue.Clear();

            if (m_OwnsSettings)
            {
                if (Application.isPlaying) Object.Destroy(m_Settings);
                else Object.DestroyImmediate(m_Settings);
            }
        }

        // ---- 헤더 ----

        private static int ReadSdkInt()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    return version.GetStatic<int>("SDK_INT");
            }
            catch (Exception)
            {
                return 0;
            }
#else
            return 0;
#endif
        }

        private string BuildHeaderBody(string sessionName)
        {
            var j = new PerfJsonWriter(8 * 1024);
            var utcNow = DateTime.UtcNow;
            j.BeginObject();
            j.Field("schemaVersion", SessionSchema.SchemaVersion);
            j.Field("packageVersion", PerfSession.PackageVersion);
            j.Field("sessionId", sessionName);
            j.Field("startedAtUtc", utcNow.ToString("o"));
            j.Field("unityVersion", Application.unityVersion);
            j.Field("appId", Application.identifier);
            j.Field("appVersion", Application.version);
            j.Field("platform", Application.platform.ToString());
            j.Field("isEditor", Application.isEditor);
            j.Field("developmentBuild", Debug.isDebugBuild);

            j.BeginObject("device");
            j.Field("model", SystemInfo.deviceModel);
            j.Field("os", SystemInfo.operatingSystem);
            j.Field("apiLevel", m_SdkInt);
            j.Field("graphicsApi", SystemInfo.graphicsDeviceType.ToString());
            j.Field("graphicsDevice", SystemInfo.graphicsDeviceName);
            j.Field("graphicsVersion", SystemInfo.graphicsDeviceVersion);
            j.Field("systemMemoryMB", SystemInfo.systemMemorySize);
            j.Field("processor", SystemInfo.processorType);
            j.Field("processorCount", SystemInfo.processorCount);
            j.Field("screenWidth", Screen.width);
            j.Field("screenHeight", Screen.height);
            j.Field("uvStartsAtTop", SystemInfo.graphicsUVStartsAtTop);
            j.EndObject();

            j.BeginObject("clock");
            j.Field("stopwatchStartTicks", m_Clock.StartTimestamp);
            j.Field("stopwatchFrequency", System.Diagnostics.Stopwatch.Frequency);
            j.Field("utcAtStart", utcNow.ToString("o"));
            j.EndObject();

            j.Field("counterAttribution", SessionSchema.CounterAttribution);
            var config = PerfRecorderConfig.From(m_Settings);
            j.Field("ringCapacity", config.RingCapacity);
            j.Field("hitchChunkCapacity", config.ChunkCapacity);

            j.Key("settings").RawJson(JsonUtility.ToJson(m_Settings));

            j.BeginArray("counters");
            for (int i = 0; i < s_Counters.Length; i++)
            {
                j.NextElement().BeginObject();
                j.Field("id", s_Counters[i].Id.ToString());
                j.Field("category", s_Counters[i].Category);
                j.Field("name", s_Counters[i].Name);
                j.Field("unit", s_Counters[i].Unit);
                j.Field("valid", m_Recorders[i].Valid);
                j.EndObject();
            }
            j.EndArray();

            j.BeginObject("features");
            j.Field("androidTrace", PerfAndroidTrace.Status);
            j.Field("asyncGpuReadback", SystemInfo.supportsAsyncGPUReadback);
            j.Field("screenshot", PerfScreenshot.StatusFor(m_Settings));
            j.Field("thermal", m_SignalSource.ThermalStatusText);
            j.Field("thermalHeadroom", m_SignalSource.HeadroomStatusText);
            j.Field("memorySignals", m_SignalSource.MemoryStatusText);
            j.Field("battery", "enabled (SystemInfo)");
            j.Field("census", PerfCensus.StatusFor(m_Settings));
            j.Field("remote", m_RemoteStatus);
            j.EndObject();
            j.EndObject();

            // 바깥 { } 를 뗀 본문만 넘긴다 (쓰기 스레드가 previousSession · cleanExit를 덧붙인다)
            string json = j.ToString();
            return json.Substring(1, json.Length - 2);
        }

        private string BuildFinalTail()
        {
            var j = new PerfJsonWriter(2 * 1024);
            j.BeginObject();
            j.Field("endedAtUtc", DateTime.UtcNow.ToString("o"));
            j.Field("frames", m_Recorder.FrameCount);
            j.Field("hitches", m_Recorder.HitchTotal);
            j.Field("pausedMs", m_Clock.TotalPausedMs);
            j.BeginObject("dropTotals");
            var totals = m_Recorder.DropTotals;
            for (int k = 0; k < totals.Length; k++)
                if (totals[k] != 0) j.Field(SessionDiskWriter.GapName(k), totals[k]);
            j.EndObject();
            j.EndObject();
            string json = j.ToString();
            return json.Substring(1, json.Length - 2);
        }
    }

    /// <summary>
    /// Perf API 백엔드. Mark · 스코프는 아무 스레드, Census · SaveNow는 메인 스레드만.
    /// Closed(세션 종료 뒤)에서는 기록하지 않고 EndScope만 그 스레드의 ATrace 구간을 닫는다.
    /// </summary>
    internal sealed class PerfBackend : IPerfBackend
    {
        private readonly PerfSessionRuntime m_Session;
        private readonly bool m_ExportTrace;
        private volatile bool m_Closed;

        public PerfBackend(PerfSessionRuntime session)
        {
            m_Session = session;
            m_ExportTrace = session.Info.Settings.ExportAndroidTrace;
        }

        public bool IsClosed => m_Closed;

        public void Close() => m_Closed = true;

        public void Mark(string name)
        {
            if (m_Closed) return;
            if (m_ExportTrace) PerfAndroidTrace.Instant(name);
            m_Session.Enqueue(false, PerfEventKind.Mark, name, null, 0);
        }

        public void BeginScope(string name)
        {
            if (m_Closed) return;
            double raw = m_Session.Clock.RawNow();
            switch (PerfScopes.Begin(name, raw, m_ExportTrace))
            {
                case ScopeBeginResult.Pushed:
                    m_Session.Enqueue(false, PerfEventKind.ScopeBegin, name, null, 0);
                    break;
                case ScopeBeginResult.OverflowFirst:
                    m_Session.Enqueue(true, PerfEventKind.ScopeOverflow, name, null, ScopeStack.MaxDepth);
                    break;
            }
        }

        public void EndScope()
        {
            var result = PerfScopes.End(out string name, out double startRaw);
            if (m_Closed) return;
            switch (result)
            {
                case ScopeEndResult.Popped:
                    m_Session.Enqueue(false, PerfEventKind.ScopeEnd, name, null, m_Session.Clock.RawNow() - startRaw);
                    break;
                case ScopeEndResult.Unmatched:
                    m_Session.Enqueue(true, PerfEventKind.ScopeUnmatchedEnd, null, null, 0);
                    break;
            }
        }

        public void Census(string label)
        {
            if (m_Closed) return;
            if (!PerfSession.IsMainThread)
            {
                m_Session.WarnWrongThread(nameof(Census));
                return;
            }
            m_Session.RunCensus(label);
        }

        public void SaveNow(string memo)
        {
            if (m_Closed) return;
            if (!PerfSession.IsMainThread)
            {
                m_Session.WarnWrongThread(nameof(SaveNow));
                return;
            }
            m_Session.Recorder.SaveNow(memo, m_Session.Clock.RawNow());
        }
    }
}
