using System.Diagnostics;
using System.Threading;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf
{
    /// <summary>
    /// 성능 블랙박스 공개 API. <c>HB_PERF</c> 심볼이 없으면 호출과 인자 계산이 모두 컴파일에서 빠진다.
    /// <para>
    /// 스레드: <see cref="Mark"/> · <see cref="BeginScope"/> · <see cref="EndScope"/>는 아무 스레드에서나 부를 수 있다.
    /// <see cref="Census"/> · <see cref="SaveNow"/>는 메인 스레드 전용 — 다른 스레드에서 부르면 무시하고 세션에 한 번 경고한다.
    /// </para>
    /// <para>
    /// 문자열 인자는 상수 문자열을 권장한다. 보간 문자열(<c>$"..."</c>)은 HB_PERF가 켜진 빌드에서 호출하는 쪽에 할당을 만든다.
    /// 녹화가 시작되기 전(첫 씬 로드 전)에 부른 것은 기록되지 않는다.
    /// </para>
    /// </summary>
    public static class Perf
    {
        /// <summary>이름 붙은 순간 표시. Android에서는 ATrace 구간(시작 즉시 끝)으로도 나간다.</summary>
        [Conditional("HB_PERF")]
        public static void Mark(string name) => PerfBackendRegistry.Current?.Mark(name);

        /// <summary>
        /// 같은 스레드에서 <see cref="EndScope"/>와 짝을 맞춘다. 깊이 32까지. 예외가 날 수 있는 구간은 try/finally로 닫는다 —
        /// 닫히지 않은 스코프는 회수되지 않아, 같은 스레드에서 32개 쌓이면 그 세션 동안 그 스레드의 스코프가 기록되지 않는다.
        /// </summary>
        [Conditional("HB_PERF")]
        public static void BeginScope(string name) => PerfBackendRegistry.Current?.BeginScope(name);

        /// <summary>이 스레드에서 마지막으로 연 스코프를 닫는다.</summary>
        [Conditional("HB_PERF")]
        public static void EndScope() => PerfBackendRegistry.Current?.EndScope();

        /// <summary>
        /// 메모리 인구 조사 (메인 스레드). 그 프레임에 메모리의 Unity 객체를 세어 census/&lt;seq&gt;.json으로 남긴다.
        /// 같은 라벨끼리 비교하므로 같은 지점에서 같은 라벨로 부른다. 앞 조사를 쓰는 중이면 건너뛴다.
        /// </summary>
        [Conditional("HB_PERF")]
        public static void Census(string label) => PerfBackendRegistry.Current?.Census(label);

        /// <summary>
        /// 링의 최근 60초 전 해상도 프레임과 메모를 파일로 남긴다 (메인 스레드, 히치가 없어도 동작).
        /// 앞 요청을 쓰는 중이면 거절된다. 결과(written / failed / rejected_busy)는 세션 events 기록에 남는다.
        /// </summary>
        [Conditional("HB_PERF")]
        public static void SaveNow(string memo) => PerfBackendRegistry.Current?.SaveNow(memo);
    }

    internal interface IPerfBackend
    {
        void Mark(string name);
        void BeginScope(string name);
        void EndScope();
        void Census(string label);
        void SaveNow(string memo);
    }

    /// <summary>녹화기(HB.Perf.Runtime)가 세션 시작 때 자신을 등록한다. Api는 Runtime을 참조하지 않는다.</summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfBackendRegistry
    {
        private static IPerfBackend s_Backend;

        // C# 인터페이스라 ?. 가 안전하다 (UnityEngine.Object 아님)
        internal static IPerfBackend Current => Volatile.Read(ref s_Backend);

        internal static void Register(IPerfBackend backend) => Volatile.Write(ref s_Backend, backend);

        internal static void Unregister(IPerfBackend backend) => Interlocked.CompareExchange(ref s_Backend, null, backend);
    }
}
