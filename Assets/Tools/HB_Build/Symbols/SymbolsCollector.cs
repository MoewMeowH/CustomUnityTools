using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 산출물 옆에 Unity가 만든 &lt;산출물 이름&gt;-*.symbols.zip을 Symbols/&lt;산출물 이름&gt;/로 옮기고,
    /// 산출물 안 so의 BuildId를 manifest.json으로 남긴다 (스텝과 떼어 시험한다).
    /// </summary>
    internal static class SymbolsCollector
    {
        // APK: lib/<abi>/<name>.so, AAB: base/lib/<abi>/<name>.so
        private static readonly Regex s_LibEntry = new Regex(@"^(?:base/)?lib/([^/]+)/([^/]+\.so)$", RegexOptions.Compiled);

        /// <summary> 파일 시각 비교 여유 (파일 시스템 시각 단위 · 시계 차이) </summary>
        private static readonly TimeSpan s_TimeSlack = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 모은 폴더 경로. 이번 빌드가 만든 symbols.zip이 없으면 null (심볼 수준 None · Mono 등).
        /// manifest의 산출물 · zip · 라이브러리 · 시각 칸은 여기서 채운다.
        /// </summary>
        public static string Collect(string artifactPath, DateTime buildStartedUtc, SymbolsManifest manifest)
        {
            string outputDir = Path.GetDirectoryName(Path.GetFullPath(artifactPath));
            string baseName = Path.GetFileNameWithoutExtension(artifactPath);

            var zip = new DirectoryInfo(outputDir).GetFiles(baseName + "-*.symbols.zip")
                .Where(f => f.LastWriteTimeUtc >= buildStartedUtc - s_TimeSlack)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (zip == null)
                return null;

            string folder = GetUniqueFolder(Path.Combine(outputDir, SymbolsKeys.SYMBOLS_DIR, baseName));
            Directory.CreateDirectory(folder);
            File.Move(zip.FullName, Path.Combine(folder, zip.Name));

            manifest.artifact = Path.GetFileName(artifactPath);
            manifest.symbolsZip = zip.Name;
            manifest.createdUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            manifest.libraries = ReadLibraries(artifactPath);
            File.WriteAllText(Path.Combine(folder, SymbolsKeys.MANIFEST_FILE), JsonUtility.ToJson(manifest, true));
            return folder;
        }

        /// <summary> 산출물(.apk · .aab) 안 so마다 abi · 이름 · BuildId </summary>
        internal static List<SymbolsManifest.Library> ReadLibraries(string artifactPath)
        {
            var result = new List<SymbolsManifest.Library>();
            using var archive = ZipFile.OpenRead(artifactPath);
            foreach (var entry in archive.Entries)
            {
                var match = s_LibEntry.Match(entry.FullName);
                if (!match.Success) continue;

                // zip 항목 스트림은 Seek가 안 되고, 섹션 헤더는 파일 끝에 있어 통째로 읽는다
                using var buffer = new MemoryStream((int)entry.Length);
                using (var source = entry.Open())
                    source.CopyTo(buffer);

                result.Add(new SymbolsManifest.Library
                {
                    abi = match.Groups[1].Value,
                    name = match.Groups[2].Value,
                    buildId = ElfBuildId.Read(buffer) ?? string.Empty,
                });
            }
            return result.OrderBy(l => l.abi, StringComparer.Ordinal).ThenBy(l => l.name, StringComparer.Ordinal).ToList();
        }

        /// <summary> 같은 이름 폴더가 있으면 "&lt;이름&gt; (2)" … (같은 커밋을 다시 빌드한 경우, 앞 보관본을 덮지 않는다) </summary>
        internal static string GetUniqueFolder(string folder)
        {
            if (!Directory.Exists(folder)) return folder;
            for (int i = 2; ; i++)
            {
                string candidate = $"{folder} ({i})";
                if (!Directory.Exists(candidate)) return candidate;
            }
        }
    }
}
