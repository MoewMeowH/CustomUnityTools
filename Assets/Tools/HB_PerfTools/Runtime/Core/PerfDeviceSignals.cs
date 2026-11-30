using System;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Scripting;

namespace HB.Perf
{
    /// <summary>1초 요약에 같이 쓰는 기기 신호의 마지막 값. -1 = 값 없음 (미지원 · 아직 안 읽음 · NaN).</summary>
    internal struct DeviceSignalValues
    {
        /// <summary>PowerManager THERMAL_STATUS_* (0 NONE … 6 SHUTDOWN)</summary>
        public int ThermalStatus;
        /// <summary>getThermalHeadroom(10) — 1.0이면 스로틀 시작 수준</summary>
        public float Headroom;
        public long AvailMem, MemThreshold;
        /// <summary>MemoryInfo.lowMemory: 1 · 0</summary>
        public int LowMemory;
        public int TrimLevel, Importance;
        /// <summary>SystemInfo.batteryLevel (0~1)</summary>
        public float Battery;
        /// <summary>UnityEngine.BatteryStatus 값 (0 Unknown)</summary>
        public int BatteryStatus;

        public static DeviceSignalValues Unknown => new DeviceSignalValues
        {
            ThermalStatus = -1, Headroom = -1, AvailMem = -1, MemThreshold = -1, LowMemory = -1,
            TrimLevel = -1, Importance = -1, Battery = -1, BatteryStatus = -1
        };
    }

    /// <summary>신호를 실제로 읽는 쪽 (Android 플레이어 · 그 밖 · 시험 가짜). Read*는 메인 스레드에서 부르고 실패하면 던진다.</summary>
    internal interface IDeviceSignalSource : IDisposable
    {
        string ThermalStatusText { get; }
        string HeadroomStatusText { get; }
        string MemoryStatusText { get; }
        bool HasThermal { get; }
        bool HasHeadroom { get; }
        bool HasMemory { get; }
        /// <summary>리스너가 받은(또는 시작 때 읽은) 마지막 발열 상태. 아무 스레드에서 갱신된다. -1 = 없음</summary>
        int LatestThermal { get; }
        float ReadHeadroom();
        void ReadMemory(ref DeviceSignalValues v);
        void ReadBattery(ref DeviceSignalValues v);
        /// <summary>그 신호를 세션 동안 끌 오류인지 (메서드 · 클래스 없음 등). 아니면 주기를 늘려 다시 시도한다.</summary>
        bool IsPermanent(Exception e);
    }

    /// <summary>
    /// 기기 신호 폴링 (메인 스레드, 표본 뒤 프레임마다). 시각은 활성 시간(ActiveMs)으로 센다.
    /// <list type="bullet">
    /// <item>발열 상태: 리스너 값이 바뀌면 signal_state 이벤트.</item>
    /// <item>발열 여유: 10초. NaN이면 값 없음 + 이벤트, 3번 연속이면 세션 동안 중단. 0은 값 그대로.</item>
    /// <item>메모리: 5초 (availMem · threshold · lowMemory · lastTrimLevel · importance). lowMemory · trim이 바뀌면 이벤트.</item>
    /// <item>배터리: 10초.</item>
    /// <item>오류: 영구 오류면 그 신호만 끄고, 일시 오류면 주기를 두 배로 (최대 8배).</item>
    /// </list>
    /// </summary>
    internal sealed class PerfDeviceSignals : IDisposable
    {
        public const double HeadroomIntervalMs = 10000;
        public const double MemoryIntervalMs = 5000;
        public const double BatteryIntervalMs = 10000;
        public const int MaxBackoff = 8;
        public const int NanLimit = 3;
        /// <summary>폴링(binder IPC)이 이보다 오래 걸린 프레임은 다음 표본을 히치 판정에서 뺀다</summary>
        public const double SelfCostThresholdMs = 2.0;

        private struct Poll
        {
            public double Base, Interval, Next;
            public bool Off;
            public int Errors;

            public Poll(double interval, bool on)
            {
                Base = Interval = interval;
                Next = 0;
                Off = !on;
                Errors = 0;
            }
        }

        private readonly IDeviceSignalSource m_Source;
        private readonly PerfRecorder m_Recorder;
        private DeviceSignalValues m_Values = DeviceSignalValues.Unknown;
        private Poll m_Headroom, m_Memory, m_Battery;
        private int m_NanStreak;
        private bool m_Disposed;

        public PerfDeviceSignals(IDeviceSignalSource source, PerfRecorder recorder)
        {
            m_Source = source;
            m_Recorder = recorder;
            m_Headroom = new Poll(HeadroomIntervalMs, source.HasHeadroom);
            m_Memory = new Poll(MemoryIntervalMs, source.HasMemory);
            m_Battery = new Poll(BatteryIntervalMs, true);
            m_Recorder.Signals = m_Values;
        }

        public DeviceSignalValues Values => m_Values;
        internal bool HeadroomOff => m_Headroom.Off;
        internal bool MemoryOff => m_Memory.Off;
        internal double MemoryInterval => m_Memory.Interval;

        public void Tick(double activeNow)
        {
            if (m_Disposed) return;
            bool changed = false;
            long pollStart = 0;
            bool polled = false;

            if (m_Source.HasThermal)
            {
                int t = m_Source.LatestThermal;
                if (t != m_Values.ThermalStatus)
                {
                    m_Values.ThermalStatus = t;
                    m_Recorder.AddEvent(PerfEventKind.SignalState, "thermal", SessionSchema.ThermalName(t), t);
                    changed = true;
                }
            }

            if (Due(ref m_Headroom, activeNow))
            {
                BeginPoll(ref polled, ref pollStart);
                try
                {
                    float h = m_Source.ReadHeadroom();
                    Succeeded(ref m_Headroom, activeNow);
                    if (float.IsNaN(h))
                    {
                        m_Values.Headroom = -1;
                        m_NanStreak++;
                        bool stop = m_NanStreak >= NanLimit;
                        m_Recorder.AddEvent(PerfEventKind.SignalState, "headroom", stop ? "disabled:nan" : "nan", m_NanStreak);
                        if (stop) m_Headroom.Off = true;
                    }
                    else
                    {
                        m_NanStreak = 0;
                        m_Values.Headroom = h;
                    }
                    changed = true;
                }
                catch (Exception e)
                {
                    OnError(ref m_Headroom, "headroom", e, activeNow);
                    m_Values.Headroom = -1;
                    changed = true;
                }
            }

            if (Due(ref m_Memory, activeNow))
            {
                BeginPoll(ref polled, ref pollStart);
                int low = m_Values.LowMemory, trim = m_Values.TrimLevel;
                try
                {
                    // 지역 사본에 읽고 다 읽었을 때만 반영한다 (중간에 던지면 반쪽 값이 남지 않게)
                    var read = m_Values;
                    m_Source.ReadMemory(ref read);
                    m_Values.AvailMem = read.AvailMem;
                    m_Values.MemThreshold = read.MemThreshold;
                    m_Values.LowMemory = read.LowMemory;
                    m_Values.TrimLevel = read.TrimLevel;
                    m_Values.Importance = read.Importance;
                    Succeeded(ref m_Memory, activeNow);
                    // 첫 값은 바뀐 것이 아니다 — 처음부터 나쁜 상태(lowMemory · trim 수준 > 0)일 때만 남긴다
                    if (m_Values.LowMemory != low && (low >= 0 || m_Values.LowMemory == 1))
                        m_Recorder.AddEvent(PerfEventKind.SignalState, "lowMemory", m_Values.LowMemory == 1 ? "true" : "false", m_Values.AvailMem);
                    if (m_Values.TrimLevel != trim && (trim >= 0 || m_Values.TrimLevel > 0))
                        m_Recorder.AddEvent(PerfEventKind.SignalState, "trim", TrimName(m_Values.TrimLevel), m_Values.TrimLevel);
                }
                catch (Exception e)
                {
                    OnError(ref m_Memory, "memory", e, activeNow);
                    // 옛 값을 지금 값처럼 쓰지 않는다 — 다음 성공까지 값 없음
                    m_Values.AvailMem = m_Values.MemThreshold = -1;
                    m_Values.LowMemory = m_Values.TrimLevel = m_Values.Importance = -1;
                }
                changed = true;
            }

            if (Due(ref m_Battery, activeNow))
            {
                try
                {
                    var read = m_Values;
                    m_Source.ReadBattery(ref read);
                    m_Values.Battery = read.Battery;
                    m_Values.BatteryStatus = read.BatteryStatus;
                    Succeeded(ref m_Battery, activeNow);
                }
                catch (Exception e)
                {
                    OnError(ref m_Battery, "battery", e, activeNow);
                    m_Values.Battery = -1;
                    m_Values.BatteryStatus = -1;
                }
                changed = true;
            }

            if (changed) m_Recorder.Signals = m_Values;
            if (polled)
            {
                double ms = (Stopwatch.GetTimestamp() - pollStart) * 1000.0 / Stopwatch.Frequency;
                LastPollMs = ms;
                if (ms > SelfCostThresholdMs) m_Recorder.AddPendingFlags(PerfFrameFlags.SelfCostSignals);
            }
        }

        /// <summary>마지막으로 신호를 읽은 프레임의 폴링 시간 (시험 · 진단용)</summary>
        internal double LastPollMs { get; private set; }

        /// <summary>시험용: 폴링 시간을 흉내 낸다 (0이면 없음)</summary>
        internal int FakePollDelayMs;

        // 발열 여유 · 메모리는 기기에서 binder IPC라 오래 걸릴 수 있다 (배터리는 SystemInfo라 재지 않는다)
        private void BeginPoll(ref bool polled, ref long start)
        {
            if (polled) return;
            polled = true;
            start = Stopwatch.GetTimestamp();
            if (FakePollDelayMs > 0) System.Threading.Thread.Sleep(FakePollDelayMs);
        }

        private static bool Due(ref Poll p, double now) => !p.Off && now >= p.Next;

        private static void Succeeded(ref Poll p, double now)
        {
            p.Errors = 0;
            p.Interval = p.Base;
            p.Next = now + p.Interval;
        }

        private void OnError(ref Poll p, string signal, Exception e, double now)
        {
            p.Errors++;
            if (m_Source.IsPermanent(e))
            {
                p.Off = true;
                m_Recorder.AddEvent(PerfEventKind.SignalState, signal, "disabled:" + e.GetType().Name, p.Errors);
                return;
            }
            // 일시 오류: 다음 시도까지 주기를 두 배로 (기본의 8배까지). 연속 오류의 첫 번만 이벤트
            p.Interval = Math.Min(p.Base * MaxBackoff, p.Interval * 2);
            p.Next = now + p.Interval;
            if (p.Errors == 1) m_Recorder.AddEvent(PerfEventKind.SignalState, signal, "error:" + e.GetType().Name, p.Errors);
        }

        public static string TrimName(int level)
        {
            switch (level)
            {
                case 0: return "none";
                case 5: return "running_moderate";
                case 10: return "running_low";
                case 15: return "running_critical";
                case 20: return "ui_hidden";
                case 40: return "background";
                case 60: return "moderate";
                case 80: return "complete";
                default: return "level_" + level;
            }
        }

        public void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            m_Source.Dispose();
        }

        /// <summary>플랫폼에 맞는 읽기 쪽 (메인 스레드, 세션 시작 때).</summary>
        public static IDeviceSignalSource CreateSource(int sdkInt)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return new AndroidSignalSource(sdkInt);
#else
            return new CommonSignalSource();
#endif
        }
    }

    /// <summary>Android 플레이어가 아닐 때: 배터리만 (iOS 발열 · 메모리는 범위 밖).</summary>
    internal class CommonSignalSource : IDeviceSignalSource
    {
        public virtual string ThermalStatusText => "unsupported (not Android player)";
        public virtual string HeadroomStatusText => "unsupported (not Android player)";
        public virtual string MemoryStatusText => "unsupported (not Android player)";
        public virtual bool HasThermal => false;
        public virtual bool HasHeadroom => false;
        public virtual bool HasMemory => false;
        public virtual int LatestThermal => -1;
        public virtual float ReadHeadroom() => float.NaN;
        public virtual void ReadMemory(ref DeviceSignalValues v) { }

        public void ReadBattery(ref DeviceSignalValues v)
        {
            v.Battery = SystemInfo.batteryLevel;
            v.BatteryStatus = (int)SystemInfo.batteryStatus;
        }

        public virtual bool IsPermanent(Exception e) => true;
        public virtual void Dispose() { }
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    /// <summary>
    /// Android 신호 (AndroidJavaObject 직접 호출, 메인 스레드). API 레벨은 시작 때 한 번 읽은 값으로 나눈다 (minSdk 가정 안 함).
    /// 발열 리스너 콜백은 Android 메인(UI) 스레드에서 오며 값만 갱신한다.
    /// </summary>
    internal sealed class AndroidSignalSource : CommonSignalSource
    {
        private const int ThermalApi = 29;
        private const int HeadroomApi = 30;
        private const int HeadroomForecastSeconds = 10;

        private readonly AndroidJavaObject m_Power;
        private readonly AndroidJavaObject m_Activity;
        private readonly AndroidJavaClass m_ActivityClass;
        private readonly AndroidJavaObject m_MemoryInfo;
        private readonly AndroidJavaObject m_ProcessInfo;
        private readonly ThermalProxy m_Proxy;
        private readonly bool m_HasThermal, m_HasHeadroom, m_HasMemory;
        private readonly string m_ThermalText, m_HeadroomText, m_MemoryText;
        private bool m_Disposed;

        public AndroidSignalSource(int sdkInt)
        {
            AndroidJavaObject context = null;
            try { context = UnityEngine.Android.AndroidApplication.currentContext; }
            catch (Exception) { }

            if (context != null && sdkInt >= ThermalApi)
            {
                try
                {
                    m_Power = context.Call<AndroidJavaObject>("getSystemService", "power");
                    m_Proxy = new ThermalProxy();
                    m_Proxy.Set(m_Power.Call<int>("getCurrentThermalStatus"));
                    m_Power.Call("addThermalStatusListener", m_Proxy);
                    m_HasThermal = true;
                    m_ThermalText = "enabled";
                }
                catch (Exception e)
                {
                    m_Proxy?.Detach();
                    m_Proxy = null;
                    m_ThermalText = "unsupported (" + e.GetType().Name + ")";
                }
            }
            else
            {
                m_ThermalText = context == null ? "unsupported (no context)" : $"unsupported (API < {ThermalApi}, API {sdkInt})";
            }

            if (m_Power != null && sdkInt >= HeadroomApi)
            {
                m_HasHeadroom = true;
                m_HeadroomText = "enabled";
            }
            else
            {
                m_HeadroomText = m_Power == null ? "unsupported (no PowerManager)" : $"unsupported (API < {HeadroomApi}, API {sdkInt})";
            }

            if (context != null)
            {
                try
                {
                    m_Activity = context.Call<AndroidJavaObject>("getSystemService", "activity");
                    m_ActivityClass = new AndroidJavaClass("android.app.ActivityManager");
                    m_MemoryInfo = new AndroidJavaObject("android.app.ActivityManager$MemoryInfo");
                    m_ProcessInfo = new AndroidJavaObject("android.app.ActivityManager$RunningAppProcessInfo");
                    m_HasMemory = true;
                    m_MemoryText = "enabled";
                }
                catch (Exception e)
                {
                    m_MemoryText = "unsupported (" + e.GetType().Name + ")";
                }
            }
            else
            {
                m_MemoryText = "unsupported (no context)";
            }
        }

        public override string ThermalStatusText => m_ThermalText;
        public override string HeadroomStatusText => m_HeadroomText;
        public override string MemoryStatusText => m_MemoryText;
        public override bool HasThermal => m_HasThermal;
        public override bool HasHeadroom => m_HasHeadroom;
        public override bool HasMemory => m_HasMemory;
        public override int LatestThermal => m_Proxy != null ? m_Proxy.Latest : -1;

        public override float ReadHeadroom() => m_Power.Call<float>("getThermalHeadroom", HeadroomForecastSeconds);

        public override void ReadMemory(ref DeviceSignalValues v)
        {
            m_Activity.Call("getMemoryInfo", m_MemoryInfo);
            v.AvailMem = m_MemoryInfo.Get<long>("availMem");
            v.MemThreshold = m_MemoryInfo.Get<long>("threshold");
            v.LowMemory = m_MemoryInfo.Get<bool>("lowMemory") ? 1 : 0;
            m_ActivityClass.CallStatic("getMyMemoryState", m_ProcessInfo);
            v.TrimLevel = m_ProcessInfo.Get<int>("lastTrimLevel");
            v.Importance = m_ProcessInfo.Get<int>("importance");
        }

        public override bool IsPermanent(Exception e)
        {
            string m = e.Message ?? "";
            return m.Contains("NoSuchMethodError") || m.Contains("NoSuchFieldError") || m.Contains("ClassNotFoundException") ||
                   m.Contains("SecurityException");
        }

        public override void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            if (m_Proxy != null)
            {
                m_Proxy.Detach();
                try { m_Power?.Call("removeThermalStatusListener", m_Proxy); }
                catch (Exception) { }
            }
            m_Power?.Dispose();
            m_Activity?.Dispose();
            m_ActivityClass?.Dispose();
            m_MemoryInfo?.Dispose();
            m_ProcessInfo?.Dispose();
        }

        /// <summary>PowerManager.OnThermalStatusChangedListener. 콜백은 Android 메인 스레드 — 해제 뒤면 무시하고 값만 바꾼다.</summary>
        [Preserve]
        private sealed class ThermalProxy : AndroidJavaProxy
        {
            private volatile int m_Latest = -1;
            private volatile bool m_Disposed;

            [Preserve]
            public ThermalProxy() : base("android.os.PowerManager$OnThermalStatusChangedListener") { }

            public int Latest => m_Latest;
            public void Set(int status) => m_Latest = status;
            public void Detach() => m_Disposed = true;

            // 자바 메서드 이름 그대로 (AndroidJavaProxy가 이름으로 찾는다)
            [Preserve]
            public void onThermalStatusChanged(int status)
            {
                if (m_Disposed) return;
                m_Latest = status;
            }
        }
    }
#endif
}
