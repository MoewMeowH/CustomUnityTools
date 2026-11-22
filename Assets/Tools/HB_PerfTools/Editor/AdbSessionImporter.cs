using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>
    /// adb 프로세스 하나. 에디터를 멈추지 않게 출력은 비동기로 받고, 끝났는지는 에디터 Update에서 <see cref="Poll"/>로 본다.
    /// <see cref="Cancel"/> · 시간 초과면 프로세스를 끝낸다.
    /// </summary>
    internal sealed class AdbJob
    {
        private readonly object m_Lock = new object();
        private readonly StringBuilder m_Out = new StringBuilder();
        private readonly StringBuilder m_Err = new StringBuilder();
        private readonly Stopwatch m_Clock = Stopwatch.StartNew();
        private readonly int m_TimeoutMs;
        private Process m_Process;
        private volatile bool m_OutEof, m_ErrEof;
        private long m_ExitSeenMs = -1;

        /// <summary>프로세스가 끝난 뒤 출력 파이프 EOF를 기다리는 상한 — 파이프를 물려받은 자식(adb 서버 등)이 있으면 EOF가 늦거나 안 온다.</summary>
        private const int OutputDrainMs = 2000;

        public readonly string Label;
        public bool Done { get; private set; }
        public bool Canceled { get; private set; }
        public bool TimedOut { get; private set; }
        public int ExitCode { get; private set; } = -1;
        public string Stdout { get; private set; } = "";
        public string Stderr { get; private set; } = "";
        public bool Succeeded => Done && !Canceled && !TimedOut && ExitCode == 0;
        public double ElapsedSeconds => m_Clock.Elapsed.TotalSeconds;

        private AdbJob(string label, int timeoutMs)
        {
            Label = label;
            m_TimeoutMs = timeoutMs;
        }

        public static AdbJob Start(string exe, string arguments, string label, int timeoutMs)
        {
            var job = new AdbJob(label, timeoutMs);
            try
            {
                var psi = new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                var p = new Process { StartInfo = psi };
                p.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) job.m_OutEof = true;
                    else job.Append(job.m_Out, e.Data);
                };
                p.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data == null) job.m_ErrEof = true;
                    else job.Append(job.m_Err, e.Data);
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                job.m_Process = p;
            }
            catch (Exception e) when (e is Win32Exception || e is InvalidOperationException || e is FileNotFoundException)
            {
                job.Stderr = "adb를 실행하지 못함: " + e.Message;
                job.Done = true;
            }
            return job;
        }

        private void Append(StringBuilder sb, string line)
        {
            lock (m_Lock) sb.AppendLine(line);
        }

        /// <summary>이번에 끝났으면 true (한 번만). 메인 스레드에서 기다리지 않는다.</summary>
        public bool Poll()
        {
            if (Done) return false;
            if (m_Process.HasExited)
            {
                // 출력이 다 들어올 때까지(EOF) 다음 Poll로 미루되, 끝난 뒤 상한이 지나면 받은 만큼으로 끝낸다
                if (m_ExitSeenMs < 0) m_ExitSeenMs = m_Clock.ElapsedMilliseconds;
                if (!(m_OutEof && m_ErrEof) && m_Clock.ElapsedMilliseconds - m_ExitSeenMs < OutputDrainMs) return false;
                ExitCode = m_Process.ExitCode;
                Finish();
                return true;
            }
            if (m_TimeoutMs > 0 && m_Clock.ElapsedMilliseconds > m_TimeoutMs)
            {
                TimedOut = true;
                Kill();
                Finish();
                return true;
            }
            return false;
        }

        public void Cancel()
        {
            if (Done) return;
            Canceled = true;
            Kill();
            Finish();
        }

        private void Kill()
        {
            try
            {
                if (!m_Process.HasExited) m_Process.Kill();
            }
            catch (InvalidOperationException) { /* 이미 끝남 */ }
            catch (Win32Exception) { /* 끝내는 중 */ }
        }

        private void Finish()
        {
            lock (m_Lock)
            {
                Stdout = m_Out.ToString();
                Stderr = m_Err.ToString();
            }
            m_Process.Dispose();
            Done = true;
        }
    }

    internal struct AdbDevice
    {
        public string Serial, State, Model;
        public override string ToString() => string.IsNullOrEmpty(Model) ? $"{Serial} ({State})" : $"{Model} · {Serial} ({State})";
    }

    /// <summary>
    /// adb 찾기 · 명령 인자 · 출력 해석. 기기 경로에 들어가는 앱 id · 세션 이름 · 기기 serial은 기기 셸로 가므로 문자 집합을 검사한다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class AdbSessionImporter
    {
        private const string AdbPathPrefKey = "HB.Perf.AdbPath";

        private static readonly Regex s_AppId = new Regex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$");
        // 런타임이 만드는 세션 폴더 이름: yyyyMMdd_HHmmss_<짧은 id> — 이 모양만 받는다 (가져오기가 같은 이름의 로컬 폴더를 바꿔 넣으므로)
        private static readonly Regex s_SessionName = new Regex(@"^[0-9]{8}_[0-9]{6}_[A-Za-z0-9]{1,32}$");
        private static readonly Regex s_Serial = new Regex(@"^[A-Za-z0-9._:\-]+$");
        private static readonly Regex s_Filter = new Regex(@"^[A-Za-z0-9._]*$");

        /// <summary>직접 지정한 adb (이 PC · 사용자 설정). 비어 있으면 자동으로 찾는다.</summary>
        public static string ManualAdbPath
        {
            get => EditorPrefs.GetString(AdbPathPrefKey, "");
            set => EditorPrefs.SetString(AdbPathPrefKey, value ?? "");
        }

        public static string AdbFileName => Environment.OSVersion.Platform == PlatformID.Win32NT ? "adb.exe" : "adb";

        /// <summary>
        /// 직접 지정한 경로가 있으면 그것, 없으면 Unity Android SDK → PATH 순. 못 찾으면 null.
        /// </summary>
        public static string FindAdb(out string source)
        {
            string manual = ManualAdbPath;
            if (!string.IsNullOrEmpty(manual))
            {
                if (File.Exists(manual))
                {
                    source = "직접 지정";
                    return manual;
                }
                source = "직접 지정한 파일 없음: " + manual + " — [지정…]으로 다시 고르거나 [자동]";
                return null;
            }

            string sdk = UnitySdkRoot();
            if (!string.IsNullOrEmpty(sdk))
            {
                string path = Path.Combine(sdk, "platform-tools", AdbFileName);
                if (File.Exists(path))
                {
                    source = "Unity Android SDK";
                    return path;
                }
            }

            string onPath = FindOnPath(AdbFileName);
            source = onPath != null ? "PATH" : "없음";
            return onPath;
        }

        /// <summary>Unity가 쓰는 Android SDK 루트. Android 모듈이 없으면 null.</summary>
        private static string UnitySdkRoot()
        {
            // UnityEditor.Android.Extensions는 Android 모듈이 있을 때만 있어 리플렉션으로 읽는다
            var type = Type.GetType("UnityEditor.Android.AndroidExternalToolsSettings, UnityEditor.Android.Extensions");
            var prop = type?.GetProperty("sdkRootPath", BindingFlags.Public | BindingFlags.Static);
            if (prop != null)
            {
                try
                {
                    if (prop.GetValue(null) is string p && !string.IsNullOrEmpty(p)) return p;
                }
                catch (TargetInvocationException) { /* 모듈 초기화 전 */ }
            }
            string pref = EditorPrefs.GetString("AndroidSdkRoot", "");
            return string.IsNullOrEmpty(pref) ? null : pref;
        }

        private static string FindOnPath(string file)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), file);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { /* PATH의 잘못된 칸 */ }
            }
            return null;
        }

        public static bool IsValidAppId(string id) => !string.IsNullOrEmpty(id) && id.Length <= 255 && s_AppId.IsMatch(id);
        public static bool IsValidSessionName(string name) => !string.IsNullOrEmpty(name) && name.Length <= 128 && s_SessionName.IsMatch(name);
        public static bool IsValidSerial(string serial) => !string.IsNullOrEmpty(serial) && serial.Length <= 128 && s_Serial.IsMatch(serial);
        public static bool IsValidFilter(string filter) => filter != null && filter.Length <= 255 && s_Filter.IsMatch(filter);

        /// <summary>기기의 세션 부모 폴더 (persistentDataPath = /sdcard/Android/data/&lt;id&gt;/files).</summary>
        public static string RemoteRoot(string appId) => "/sdcard/Android/data/" + appId + "/files/" + SessionSchema.RootFolder;

        /// <summary>Windows 명령줄 인자 하나로 (공백 · 따옴표가 있을 때만 감쌈).</summary>
        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        public static string DevicesArgs() => "devices -l";
        public static string PackagesArgs(string serial, string filter) => $"-s {serial} shell pm list packages {filter}".TrimEnd();
        public static string ListSessionsArgs(string serial, string appId) => $"-s {serial} shell ls -1 {RemoteRoot(appId)}";
        public static string PullArgs(string serial, string appId, string session, string localParent) =>
            $"-s {serial} pull {RemoteRoot(appId)}/{session} {Quote(localParent)}";

        /// <summary>`adb devices -l` 출력 → 기기 목록 (머리줄 · 데몬 알림 줄은 건너뜀).</summary>
        public static List<AdbDevice> ParseDevices(string stdout)
        {
            var list = new List<AdbDevice>();
            foreach (string raw in SplitLines(stdout))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal)) continue;
                string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !IsValidSerial(parts[0])) continue;
                var d = new AdbDevice { Serial = parts[0], State = parts[1] };
                foreach (string p in parts)
                    if (p.StartsWith("model:", StringComparison.Ordinal)) d.Model = p.Substring(6);
                list.Add(d);
            }
            return list;
        }

        /// <summary>`pm list packages` 출력 → 앱 id 목록 (정렬).</summary>
        public static List<string> ParsePackages(string stdout)
        {
            var list = new List<string>();
            foreach (string raw in SplitLines(stdout))
            {
                string line = raw.Trim();
                if (!line.StartsWith("package:", StringComparison.Ordinal)) continue;
                string id = line.Substring(8).Trim();
                if (IsValidAppId(id)) list.Add(id);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        /// <summary>`ls -1` 출력 → 세션 폴더 이름 (새것부터). 이름 규칙에 안 맞는 줄은 버린다.</summary>
        public static List<string> ParseSessionList(string stdout)
        {
            var list = new List<string>();
            foreach (string raw in SplitLines(stdout))
            {
                string name = raw.Trim().TrimEnd('/');
                if (IsValidSessionName(name)) list.Add(name);
            }
            list.Sort((a, b) => string.CompareOrdinal(b, a));
            return list;
        }

        /// <summary>
        /// 받은 세션 폴더(pulled)를 target 자리에 넣는다. target이 이미 있으면 세션 폴더 모양일 때만 바꾸고(아니면 건드리지 않고 실패),
        /// 먼저 숨은 백업 이름으로 옮긴 뒤 넣는다 — 넣다 실패하면 백업을 되돌린다. 성공하면 백업을 지운다.
        /// </summary>
        public static bool ReplaceSessionFolder(string pulled, string target, out string error)
        {
            error = null;
            if (!Directory.Exists(pulled))
            {
                error = "받은 폴더가 없음: " + pulled;
                return false;
            }
            string backup = null;
            try
            {
                if (Directory.Exists(target))
                {
                    if (!PerfSessionStore.LooksLikeSession(target))
                    {
                        error = "같은 이름의 폴더가 세션 폴더가 아니라 바꾸지 않음: " + target;
                        return false;
                    }
                    backup = Path.Combine(Path.GetDirectoryName(target), "." + Path.GetFileName(target) + ".old");
                    if (Directory.Exists(backup))
                    {
                        if (!PerfSessionStore.LooksLikeSession(backup))
                        {
                            error = "백업 자리에 세션이 아닌 폴더가 있어 바꾸지 않음: " + backup;
                            return false;
                        }
                        Directory.Delete(backup, true);
                    }
                    Directory.Move(target, backup);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = "기존 세션 폴더를 옮기지 못함 (" + e.Message + ")";
                return false;
            }

            try
            {
                Directory.Move(pulled, target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                error = "받은 폴더를 옮기지 못함 (" + e.Message + ")";
                if (backup != null)
                {
                    try
                    {
                        Directory.Move(backup, target);
                    }
                    catch (Exception e2) when (e2 is IOException || e2 is UnauthorizedAccessException)
                    {
                        error += " — 원래 폴더는 " + backup + " 에 남음";
                    }
                }
                return false;
            }

            if (backup != null)
            {
                try
                {
                    Directory.Delete(backup, true);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    error = "새 세션은 넣었으나 이전 폴더 백업을 지우지 못함: " + backup;
                }
            }
            return true;
        }

        /// <summary>실패 이유를 사람이 읽을 글로.</summary>
        public static string ExplainFailure(AdbJob job)
        {
            if (job.Canceled) return "취소함";
            if (job.TimedOut) return $"시간 초과 ({job.ElapsedSeconds:0} s) — 기기 연결 · 잠금 화면을 확인하세요";
            string all = (job.Stderr ?? "") + "\n" + (job.Stdout ?? "");
            if (Contains(all, "adb를 실행하지 못함")) return job.Stderr.Trim();
            if (Contains(all, "unauthorized")) return "기기가 이 PC를 허용하지 않음 — 기기 화면에서 USB 디버깅 허용을 누르세요";
            if (Contains(all, "more than one device")) return "기기가 여럿 연결됨 — 기기를 고르세요";
            if (Contains(all, "no devices") || Contains(all, "device not found") || Contains(all, "device offline")) return "기기 연결 없음 · 끊김";
            if (Contains(all, "Permission denied")) return "권한 없음 — 이 기기(Android 11+ 등)에서 /sdcard/Android/data 접근이 막혔을 수 있습니다";
            if (Contains(all, "No such file") || Contains(all, "does not exist")) return "경로 없음 — 앱 id가 맞는지, 앱이 HB_PERF로 한 번이라도 녹화했는지 확인하세요";
            string first = FirstLine(job.Stderr);
            return $"adb 종료 코드 {job.ExitCode}" + (first != null ? ": " + first : "");
        }

        private static bool Contains(string s, string what) => s.IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string FirstLine(string s)
        {
            foreach (string line in SplitLines(s))
                if (line.Trim().Length > 0) return line.Trim();
            return null;
        }

        private static IEnumerable<string> SplitLines(string s) => (s ?? "").Replace("\r", "").Split('\n');
    }
}
