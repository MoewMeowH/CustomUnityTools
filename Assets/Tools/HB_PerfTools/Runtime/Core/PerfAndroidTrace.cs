using System;
using System.Runtime.InteropServices;

#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf
{
    /// <summary>
    /// Android NDK ATrace (libandroid) 직접 호출 — JNI 아님, 어느 스레드든 부른 스레드에서 바로 (Perfetto · AGI에 원래 스레드로 보임).
    /// API 23+ beginSection/endSection/isEnabled, 29+ setCounter. 트레이스가 켜졌는지는 메인 스레드가 프레임마다 한 번 갱신하고
    /// 마크 · 스코프는 그 값만 본다 (꺼져 있으면 네이티브 호출 · 인코딩 없음). 이름은 스택 버퍼에 UTF-8 127바이트 이하 + NUL (할당 0).
    /// Android 플레이어가 아니면 모든 호출이 아무것도 하지 않는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfAndroidTrace
    {
        public const int MaxUtf8Bytes = 127;

        private static volatile bool s_Section;
        private static volatile bool s_Counter;
        private static volatile bool s_TraceOn;

        /// <summary>헤더에 적을 상태 문자열</summary>
        public static string Status { get; private set; } = "unsupported (not Android player)";
        public static bool CounterSupported => s_Counter;
        /// <summary>마지막으로 본 트레이스 켜짐 상태 (메인 스레드가 프레임마다 갱신)</summary>
        public static bool TraceOn => s_TraceOn;

#if UNITY_ANDROID && !UNITY_EDITOR
        [DllImport("android")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool ATrace_isEnabled();
        [DllImport("android")] private static extern void ATrace_beginSection(ref byte sectionName);
        [DllImport("android")] private static extern void ATrace_endSection();
        [DllImport("android")] private static extern void ATrace_setCounter(ref byte counterName, long counterValue);
#endif

        /// <summary>세션 시작 (메인 스레드). sdkInt는 Build.VERSION.SDK_INT.</summary>
        public static void Initialize(bool enabled, int sdkInt)
        {
            s_Section = s_Counter = s_TraceOn = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled) { Status = "disabled (settings)"; return; }
            if (sdkInt < 23) { Status = $"unsupported (API < 23, API {sdkInt})"; return; }
            try
            {
                s_TraceOn = ATrace_isEnabled();
                s_Section = true;
                s_Counter = sdkInt >= 29;
                Status = s_Counter ? "enabled" : $"enabled (counter unsupported: API < 29, API {sdkInt})";
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Status = "unsupported (" + e.GetType().Name + ")";
            }
#else
            Status = enabled ? "unsupported (not Android player)" : "disabled (settings)";
#endif
        }

        public static void Shutdown()
        {
            s_Section = s_Counter = s_TraceOn = false;
        }

        /// <summary>메인 스레드가 프레임마다 한 번.</summary>
        public static void RefreshEnabled()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!s_Section) return;
            try { s_TraceOn = ATrace_isEnabled(); }
            catch (Exception) { s_Section = s_Counter = s_TraceOn = false; Status = "disabled (isEnabled failed)"; }
#endif
        }

        /// <summary>구간을 열었으면 true — 그때만 <see cref="End"/>를 부른다.</summary>
        public static bool TryBegin(string name)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!s_Section || !s_TraceOn || string.IsNullOrEmpty(name)) return false;
            Span<byte> buffer = stackalloc byte[MaxUtf8Bytes + 1];
            Utf8Truncate(name, buffer);
            try { ATrace_beginSection(ref buffer[0]); }
            catch (Exception) { s_Section = s_Counter = false; return false; }
            return true;
#else
            return false;
#endif
        }

        public static void End()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try { ATrace_endSection(); }
            catch (Exception) { s_Section = s_Counter = false; }
#endif
        }

        /// <summary>즉시 시작 · 끝 (Mark · 히치 · 씬 전환 · SaveNow).</summary>
        public static void Instant(string name)
        {
            if (TryBegin(name)) End();
        }

        public static void SetCounter(string name, long value)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!s_Counter || !s_TraceOn) return;
            Span<byte> buffer = stackalloc byte[MaxUtf8Bytes + 1];
            Utf8Truncate(name, buffer);
            try { ATrace_setCounter(ref buffer[0], value); }
            catch (Exception) { s_Counter = false; }
#endif
        }

        /// <summary>
        /// UTF-8로 최대 <see cref="MaxUtf8Bytes"/>바이트, 문자 경계를 지켜 자르고 NUL로 끝낸다 (buffer 길이 ≥ MaxUtf8Bytes + 1).
        /// 짝이 안 맞는 서로게이트는 '?'로 쓴다. 쓴 바이트 수(NUL 제외).
        /// </summary>
        internal static int Utf8Truncate(string text, Span<byte> buffer)
        {
            int limit = Math.Min(MaxUtf8Bytes, buffer.Length - 1);
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                int cp = text[i];
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    cp = char.ConvertToUtf32(text[i], text[i + 1]);
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    cp = '?';
                }

                int need = cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
                if (n + need > limit) break;
                switch (need)
                {
                    case 1:
                        buffer[n++] = (byte)cp;
                        break;
                    case 2:
                        buffer[n++] = (byte)(0xC0 | (cp >> 6));
                        buffer[n++] = (byte)(0x80 | (cp & 0x3F));
                        break;
                    case 3:
                        buffer[n++] = (byte)(0xE0 | (cp >> 12));
                        buffer[n++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                        buffer[n++] = (byte)(0x80 | (cp & 0x3F));
                        break;
                    default:
                        buffer[n++] = (byte)(0xF0 | (cp >> 18));
                        buffer[n++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                        buffer[n++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                        buffer[n++] = (byte)(0x80 | (cp & 0x3F));
                        break;
                }
            }
            buffer[n] = 0;
            return n;
        }
    }
}
