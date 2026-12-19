using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;

namespace HB.CrashSymbolicator.Editor
{
    /// <summary> 주소 하나를 푼 결과. 인라인된 함수가 있으면 안쪽부터 여러 개 </summary>
    internal sealed class SymbolizedAddress
    {
        public readonly List<(string Function, string Location)> Frames = new List<(string, string)>();

        public bool Resolved => Frames.Count > 0 && Frames[0].Function != "??";
    }

    /// <summary> NDK llvm-symbolizer를 라이브러리마다 한 번 띄워 주소를 stdin으로 몰아 넣는다 </summary>
    internal static class Symbolizer
    {
        private const int TIMEOUT_MS = 60_000;

        /// <summary> NDK 안 llvm-symbolizer 경로. Android 설정의 NDK → 이 에디터에 설치된 NDK 순. 없으면 null </summary>
        public static string FindTool()
        {
            foreach (string ndk in CandidateNdkRoots())
            {
                if (string.IsNullOrEmpty(ndk)) continue;
                string path = Path.Combine(ndk, "toolchains", "llvm", "prebuilt", HostTag(), "bin", "llvm-symbolizer" + (IsWindows ? ".exe" : string.Empty));
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static string HostTag() =>
            IsWindows ? "windows-x86_64" : Directory.Exists("/Applications") ? "darwin-x86_64" : "linux-x86_64";

        private static IEnumerable<string> CandidateNdkRoots()
        {
            // Android 모듈 어셈블리라 리플렉션으로 읽는다 (모듈이 없는 에디터에서도 컴파일되게)
            var settings = Type.GetType("UnityEditor.Android.AndroidExternalToolsSettings, UnityEditor.Android.Extensions");
            yield return settings?.GetProperty("ndkRootPath", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string;
            // Windows · Linux: <에디터>/Data/PlaybackEngines, macOS: Unity.app 옆 PlaybackEngines
            string contents = EditorApplication.applicationContentsPath;
            yield return Path.Combine(contents, "PlaybackEngines", "AndroidPlayer", "NDK");
            yield return Path.GetFullPath(Path.Combine(contents, "..", "..", "PlaybackEngines", "AndroidPlayer", "NDK"));
        }

        public static List<SymbolizedAddress> Run(string tool, string symbolFile, IList<string> addresses)
        {
            var start = new ProcessStartInfo
            {
                FileName = tool,
                Arguments = $"--obj=\"{symbolFile}\" --functions=linkage --demangle --inlines",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var process = Process.Start(start);
            // 주소를 쓰는 동안 출력 파이프가 차면 서로 기다리게 되므로, stdout · stderr 읽기를 먼저 시작한다
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            foreach (string address in addresses)
                process.StandardInput.WriteLine("0x" + address);
            process.StandardInput.Close();
            if (!process.WaitForExit(TIMEOUT_MS))
            {
                process.Kill();
                throw new TimeoutException($"llvm-symbolizer did not finish in {TIMEOUT_MS / 1000} s ({addresses.Count} addresses).");
            }
            process.WaitForExit(); // 비동기 읽기가 끝날 때까지
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"llvm-symbolizer exited with {process.ExitCode}: {stderr.Result}");
            return ParseOutput(stdout.Result, addresses.Count);
        }

        /// <summary> 주소마다 "함수\n파일:줄:열\n"(인라인이면 여러 쌍) 뒤 빈 줄 </summary>
        internal static List<SymbolizedAddress> ParseOutput(string stdout, int count)
        {
            var result = new List<SymbolizedAddress>();
            var current = new SymbolizedAddress();
            string[] lines = stdout.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0)
                {
                    if (current.Frames.Count > 0)
                    {
                        result.Add(current);
                        current = new SymbolizedAddress();
                    }
                    continue;
                }
                string location = i + 1 < lines.Length ? lines[i + 1] : string.Empty;
                current.Frames.Add((lines[i], location));
                i++;
            }
            if (current.Frames.Count > 0)
                result.Add(current);
            if (result.Count != count)
                throw new InvalidOperationException($"llvm-symbolizer returned {result.Count} result(s) for {count} address(es).");
            return result;
        }

        /// <summary> "func (file:line)" · 인라인은 " ← "로 잇는다. 파일을 모르면 함수만 </summary>
        public static string Describe(SymbolizedAddress address) =>
            string.Join(" ← ", address.Frames.Select(f =>
                f.Location.StartsWith("??") ? f.Function : $"{f.Function} ({TrimLocation(f.Location)})"));

        /// <summary> 모르는 열 · 줄 번호 ":0"은 뗀다 (줄 정보가 없는 SymbolTable 심볼은 "파일:0:0") </summary>
        private static string TrimLocation(string location)
        {
            while (location.EndsWith(":0"))
                location = location.Substring(0, location.Length - 2);
            return location;
        }
    }
}
