using System;
using System.Collections.Generic;
using System.Linq;

namespace HB.CrashSymbolicator.Editor
{
    /// <summary>
    /// 로그의 스택 줄마다 보관본을 찾아 주소를 풀고, 원래 로그에 결과를 덧붙인 글을 만든다.
    /// 스택이 아닌 줄은 그대로 둔다. 창과 떼어 시험한다 (runner = Symbolizer.Run).
    /// </summary>
    internal static class CrashSymbolication
    {
        public delegate List<SymbolizedAddress> Runner(string symbolFile, IList<string> addresses);

        public sealed class Result
        {
            public string Text;
            public int Frames;
            public int Resolved;
            /// <summary> 보관본을 못 찾은 BuildId (라이브러리 이름 → BuildId) </summary>
            public readonly SortedDictionary<string, string> MissingBuildIds = new SortedDictionary<string, string>(StringComparer.Ordinal);
        }

        /// <param name="fallback">로그 줄에 BuildId가 없을 때 쓸 보관본 (사람이 고름, 없으면 null)</param>
        public static Result Symbolicate(string log, IReadOnlyList<SymbolArchive> archives, SymbolArchive fallback, string cacheRoot, Runner runner)
        {
            var result = new Result();
            var frames = CrashLogParser.Parse(log);
            result.Frames = frames.Count;
            var notes = new Dictionary<int, string>();

            // 같은 심볼 파일의 주소는 한 번에 푼다
            var groups = new Dictionary<string, List<CrashFrame>>(StringComparer.OrdinalIgnoreCase);
            foreach (var frame in frames)
            {
                SymbolArchive archive;
                SymbolsManifest.Library library;
                if (frame.BuildId != null)
                {
                    (archive, library) = SymbolArchive.FindByBuildId(archives, frame.BuildId);
                    if (archive == null)
                    {
                        // 시스템 라이브러리(libc.so 등)도 여기로 온다. 보관본에 없는 이름이면 표시하지 않는다
                        if (archives.Any(a => a.Manifest.libraries?.Any(l => l.name == frame.Library) == true))
                        {
                            notes[frame.LineIndex] = "[이 BuildId의 보관본 없음]";
                            result.MissingBuildIds[frame.Library] = frame.BuildId;
                        }
                        continue;
                    }
                }
                else
                {
                    archive = fallback;
                    var candidates = fallback?.FindLibraries(frame.Library, frame.Abi);
                    if (candidates == null || candidates.Count == 0) continue;
                    if (candidates.Count > 1)
                    {
                        // ABI를 모르는데 보관본에 여러 ABI가 있으면 다른 아키텍처 주소로 틀린 함수를 낼 수 있어 풀지 않는다
                        notes[frame.LineIndex] = $"[ABI를 몰라 고를 수 없음: {string.Join(", ", candidates.Select(l => l.abi))}]";
                        continue;
                    }
                    library = candidates[0];
                }

                string symbolFile = archive.ExtractSymbolFile(library, cacheRoot);
                if (symbolFile == null)
                {
                    notes[frame.LineIndex] = $"[{archive.Manifest.symbolsZip}에 {library.abi}/{library.name} 심볼 없음]";
                    continue;
                }
                if (!groups.TryGetValue(symbolFile, out var list))
                    groups[symbolFile] = list = new List<CrashFrame>();
                list.Add(frame);
            }

            foreach (var pair in groups)
            {
                var symbolized = runner(pair.Key, pair.Value.Select(f => f.Address).ToList());
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    if (!symbolized[i].Resolved) continue;
                    notes[pair.Value[i].LineIndex] = Symbolizer.Describe(symbolized[i]);
                    result.Resolved++;
                }
            }

            string[] lines = CrashLogParser.SplitLines(log ?? string.Empty);
            for (int i = 0; i < lines.Length; i++)
            {
                if (notes.TryGetValue(i, out string note))
                    lines[i] = lines[i].TrimEnd() + "    => " + note;
            }
            result.Text = string.Join("\n", lines);
            return result;
        }
    }
}
