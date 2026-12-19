using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace HB.CrashSymbolicator.Editor
{
    /// <summary> 크래시 로그의 네이티브 스택 한 줄 ("#00 pc 0000… /…/libil2cpp.so (…) (BuildId: …)") </summary>
    internal sealed class CrashFrame
    {
        /// <summary> 로그 안 줄 번호 (0부터) </summary>
        public int LineIndex;
        public string Original;
        /// <summary> 라이브러리 안 주소 hex (0x 없이) </summary>
        public string Address;
        /// <summary> 예: libil2cpp.so </summary>
        public string Library;
        /// <summary> 줄에 있으면 소문자 hex, 없으면 null </summary>
        public string BuildId;
        /// <summary> 경로(/lib/arm64/) 또는 로그의 "ABI: 'arm64'"에서 얻은 abi (예: arm64-v8a), 모르면 null </summary>
        public string Abi;
    }

    /// <summary> logcat · tombstone · Play Console 형식의 네이티브 스택을 읽는다 (앞 공백 · 0x 유무 · 전체 경로 · BuildId 유무) </summary>
    internal static class CrashLogParser
    {
        private static readonly Regex s_Frame = new Regex(@"#\d+\s+pc\s+(?:0x)?([0-9a-fA-F]+)\s+(\S+?\.so)(?=\s|$)(.*)$", RegexOptions.Compiled);
        private static readonly Regex s_BuildId = new Regex(@"\(BuildId:\s*([0-9a-fA-F]+)\)", RegexOptions.Compiled);
        private static readonly Regex s_PathAbi = new Regex(@"/lib/(arm64-v8a|armeabi-v7a|arm64|arm|x86_64|x86)/", RegexOptions.Compiled);
        private static readonly Regex s_LogAbi = new Regex(@"ABI:\s*'(\w+)'", RegexOptions.Compiled);

        public static List<CrashFrame> Parse(string log)
        {
            var frames = new List<CrashFrame>();
            if (string.IsNullOrEmpty(log)) return frames;

            string[] lines = SplitLines(log);
            string logAbi = null;
            foreach (string line in lines)
            {
                var m = s_LogAbi.Match(line);
                if (m.Success) { logAbi = NormalizeAbi(m.Groups[1].Value); break; }
            }

            for (int i = 0; i < lines.Length; i++)
            {
                var m = s_Frame.Match(lines[i]);
                if (!m.Success) continue;

                string path = m.Groups[2].Value;
                int cut = path.LastIndexOfAny(new[] { '/', '!' });
                var buildId = s_BuildId.Match(m.Groups[3].Value);
                var pathAbi = s_PathAbi.Match(path);
                frames.Add(new CrashFrame
                {
                    LineIndex = i,
                    Original = lines[i],
                    Address = m.Groups[1].Value.ToLowerInvariant(),
                    Library = cut >= 0 ? path.Substring(cut + 1) : path,
                    BuildId = buildId.Success ? buildId.Groups[1].Value.ToLowerInvariant() : null,
                    Abi = pathAbi.Success ? NormalizeAbi(pathAbi.Groups[1].Value) : logAbi,
                });
            }
            return frames;
        }

        public static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');

        internal static string NormalizeAbi(string abi) => abi switch
        {
            "arm64" => "arm64-v8a",
            "arm" => "armeabi-v7a",
            _ => abi,
        };
    }
}
