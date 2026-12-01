using UnityEngine;
using UnityEngine.Scripting;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

// 아무 어셈블리도 이 어셈블리를 참조하지 않는다. IL2CPP 코드 스트리핑이 통째로 지우지 않게 한다
[assembly: AlwaysLinkAssembly]

namespace HB.Perf.Integration
{
    /// <summary>
    /// HLog 경고 · 오류를 성능 세션 이벤트(hlog)로 남긴다. Error · Exception · Assert는 High 큐, Warning은 Normal 큐.
    /// 콜백(메인 스레드)에서는 큐에 넣기만 한다. 타임라인 X축은 받은 시각이고, 로그 원래 시각(벽시계)은 text2에 문자열로 남긴다 —
    /// 로그는 메인 스레드에서 늦게 전달될 수 있다. HLogCore는 고치지 않는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfHLogBridge
    {
        private static readonly string[] s_TypeNames = { "Error", "Assert", "Warning", "Log", "Exception" };
        private static bool s_Subscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            // Domain Reload를 끈 재진입에서도 한 번만 구독한다
            PerfSession.SessionStarted -= OnSessionStarted;
            PerfSession.SessionEnding -= OnSessionEnding;
            PerfSession.SessionStarted += OnSessionStarted;
            PerfSession.SessionEnding += OnSessionEnding;
            Unsubscribe();
        }

        private static void OnSessionStarted(PerfSessionInfo info)
        {
            if (!info.Settings.RecordHLogWarningsAndErrors) return;
            Unsubscribe();
            HLogCore.OnLogAdded += OnLogAdded;
            s_Subscribed = true;
        }

        private static void OnSessionEnding(PerfSessionInfo info) => Unsubscribe();

        private static void Unsubscribe()
        {
            if (!s_Subscribed) return;
            HLogCore.OnLogAdded -= OnLogAdded;
            s_Subscribed = false;
        }

        private static void OnLogAdded(HLogCore.LogEntry entry)
        {
            if (entry == null || entry.LogType == LogType.Log) return;
            bool high = entry.LogType != LogType.Warning;
            int type = (int)entry.LogType;
            string typeName = type >= 0 && type < s_TypeNames.Length ? s_TypeNames[type] : entry.LogType.ToString();
            PerfSession.Enqueue(high, PerfEventKind.HLog, entry.Message, typeName + " " + entry.Timestamp.ToString("o"));
        }
    }
}
