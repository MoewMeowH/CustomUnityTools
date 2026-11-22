using System;
using System.Collections.Generic;
using System.Threading;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf
{
    /// <summary>열린 스코프 하나 (SaveNow · 히치 스냅샷 · 종료 때 모은다).</summary>
    internal struct OpenScope
    {
        public string Name;
        public double StartRawMs;
        public int ThreadId;
        public int Depth;
        public bool ExceptionSeen;
    }

    internal enum ScopeBeginResult
    {
        Pushed,
        /// <summary>깊이 32 초과 — 이 스택에서 처음 넘었다 (scope_overflow 이벤트 한 번)</summary>
        OverflowFirst,
        Overflow
    }

    internal enum ScopeEndResult
    {
        Popped,
        /// <summary>넘친 깊이를 줄였다 (상위 스코프는 그대로)</summary>
        OverflowUnwound,
        /// <summary>빈 스택에서 End</summary>
        Unmatched
    }

    /// <summary>스레드 하나의 스코프 스택. push/pop과 다른 스레드의 읽기는 <see cref="Gate"/>로 묶는다 — 평소엔 그 스레드만 잡아 경합이 거의 없다.</summary>
    internal sealed class ScopeStack
    {
        public const int MaxDepth = 32;

        public readonly object Gate = new object();
        public readonly int ThreadId;
        public readonly string[] Names = new string[MaxDepth];
        public readonly double[] StartRaw = new double[MaxDepth];
        public readonly bool[] EmittedToTrace = new bool[MaxDepth];
        public int Depth;
        public int OverflowDepth;
        public int Generation;
        public bool ExceptionSeen;
        public bool OverflowReported;

        public ScopeStack(int threadId, int generation)
        {
            ThreadId = threadId;
            Generation = generation;
        }
    }

    /// <summary>
    /// 스레드별 스코프 스택 ([ThreadStatic]) + 세션 세대. 세대가 바뀌면(새 세션) 다음 접근 때 그 스레드에서 비우고 다시 등록한다 —
    /// Domain Reload를 끈 재진입에서 앞 세션 스코프를 이어받지 않는다. 비울 때 ATrace로 연 구간은 그 스레드에서 닫는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfScopes
    {
        [ThreadStatic] private static ScopeStack t_Stack;

        private static readonly object s_RegistryGate = new object();
        private static readonly List<WeakReference<ScopeStack>> s_Registry = new List<WeakReference<ScopeStack>>();
        private static int s_Generation;

        public static int Generation => Volatile.Read(ref s_Generation);

        /// <summary>새 세션 (메인 스레드). 레지스트리를 비우고 세대를 올린다.</summary>
        public static void BeginGeneration()
        {
            lock (s_RegistryGate)
            {
                s_Registry.Clear();
                Interlocked.Increment(ref s_Generation);
            }
        }

        private static ScopeStack Current()
        {
            var stack = t_Stack;
            int generation = Generation;
            if (stack == null)
            {
                stack = new ScopeStack(Thread.CurrentThread.ManagedThreadId, generation);
                t_Stack = stack;
                Register(stack);
                return stack;
            }
            if (stack.Generation != generation)
            {
                lock (stack.Gate)
                {
                    for (int i = stack.Depth - 1; i >= 0; i--)
                        if (stack.EmittedToTrace[i]) PerfAndroidTrace.End();
                    ClearLocked(stack);
                    stack.Generation = generation;
                }
                Register(stack);
            }
            return stack;
        }

        private static void ClearLocked(ScopeStack stack)
        {
            Array.Clear(stack.Names, 0, ScopeStack.MaxDepth);
            Array.Clear(stack.EmittedToTrace, 0, ScopeStack.MaxDepth);
            stack.Depth = 0;
            stack.OverflowDepth = 0;
            stack.ExceptionSeen = false;
            stack.OverflowReported = false;
        }

        private static void Register(ScopeStack stack)
        {
            lock (s_RegistryGate)
            {
                for (int i = s_Registry.Count - 1; i >= 0; i--)
                    if (!s_Registry[i].TryGetTarget(out _)) s_Registry.RemoveAt(i);
                s_Registry.Add(new WeakReference<ScopeStack>(stack));
            }
        }

        public static ScopeBeginResult Begin(string name, double rawMs, bool exportTrace)
        {
            var stack = Current();
            lock (stack.Gate)
            {
                if (stack.Depth >= ScopeStack.MaxDepth || stack.OverflowDepth > 0)
                {
                    stack.OverflowDepth++;
                    if (stack.OverflowReported) return ScopeBeginResult.Overflow;
                    stack.OverflowReported = true;
                    return ScopeBeginResult.OverflowFirst;
                }
                int d = stack.Depth++;
                stack.Names[d] = name;
                stack.StartRaw[d] = rawMs;
                stack.EmittedToTrace[d] = exportTrace && PerfAndroidTrace.TryBegin(name);
                return ScopeBeginResult.Pushed;
            }
        }

        public static ScopeEndResult End(out string name, out double startRawMs)
        {
            name = null;
            startRawMs = 0;
            var stack = Current();
            lock (stack.Gate)
            {
                if (stack.OverflowDepth > 0)
                {
                    stack.OverflowDepth--;
                    return ScopeEndResult.OverflowUnwound;
                }
                if (stack.Depth == 0) return ScopeEndResult.Unmatched;

                int d = --stack.Depth;
                name = stack.Names[d];
                startRawMs = stack.StartRaw[d];
                if (stack.EmittedToTrace[d]) PerfAndroidTrace.End();
                stack.Names[d] = null;
                stack.EmittedToTrace[d] = false;
                if (stack.Depth == 0) stack.ExceptionSeen = false;
                return ScopeEndResult.Popped;
            }
        }

        /// <summary>예외 로그를 낸 스레드에서 부른다 (logMessageReceivedThreaded). 열린 스코프가 있으면 표시.</summary>
        public static void MarkExceptionOnCurrentThread()
        {
            var stack = t_Stack;
            if (stack == null || stack.Generation != Generation) return;
            lock (stack.Gate)
            {
                if (stack.Depth > 0) stack.ExceptionSeen = true;
            }
        }

        /// <summary>이번 세대의 열린 스코프를 buffer에 모은다 (아무 스레드, 보통 메인). 모은 수 — buffer보다 많으면 잘린다.</summary>
        public static int CollectOpen(OpenScope[] buffer)
        {
            int count = 0;
            int generation = Generation;
            lock (s_RegistryGate)
            {
                for (int r = 0; r < s_Registry.Count; r++)
                {
                    if (!s_Registry[r].TryGetTarget(out var stack)) continue;
                    lock (stack.Gate)
                    {
                        if (stack.Generation != generation) continue;
                        for (int i = 0; i < stack.Depth; i++)
                        {
                            if (count == buffer.Length) return count;
                            buffer[count++] = new OpenScope
                            {
                                Name = stack.Names[i],
                                StartRawMs = stack.StartRaw[i],
                                ThreadId = stack.ThreadId,
                                Depth = i,
                                ExceptionSeen = stack.ExceptionSeen
                            };
                        }
                    }
                }
            }
            return count;
        }
    }
}
