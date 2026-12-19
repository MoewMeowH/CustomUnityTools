using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HB.CrashSymbolicator.Editor
{
    /// <summary>
    /// HB_Build가 빌드마다 남기는 심볼 폴더의 manifest.json (JsonUtility). HB_Build의 SymbolsManifest와 같은 필드 이름 — 이 패키지는 HB_Build에 의존하지 않는다.
    /// </summary>
    [Serializable]
    internal class SymbolsManifest
    {
        public const string FORMAT_ID = "hb-android-symbols";
        public const int FORMAT_VERSION = 1;

        [Serializable]
        public class Library
        {
            public string abi;
            public string name;
            public string buildId;
        }

        public string format;
        public int formatVersion;
        public string productName;
        public string version;
        public string versionCode;
        public string buildType;
        public string sourceRevision;
        public string jenkinsBuildNumber;
        public string unityVersion;
        public string symbolLevel;
        public string artifact;
        public string symbolsZip;
        public string createdUtc;
        public List<Library> libraries = new List<Library>();
    }

    /// <summary> 보관본 하나 (manifest.json이 있는 폴더) </summary>
    internal sealed class SymbolArchive
    {
        public const string MANIFEST_FILE = "manifest.json";

        public string Folder;
        public SymbolsManifest Manifest;

        public string Label =>
            $"{Manifest.productName} {Manifest.version} ({Manifest.versionCode}) {Manifest.buildType} {Manifest.sourceRevision}" +
            (string.IsNullOrEmpty(Manifest.jenkinsBuildNumber) ? string.Empty : $" #{Manifest.jenkinsBuildNumber}") +
            $" · {Manifest.createdUtc}";

        /// <summary> 검색 폴더들 아래(하위 폴더 포함)의 manifest.json을 읽는다. 읽지 못한 파일은 errors에 남기고 건너뛴다. 최근 것이 먼저 </summary>
        public static List<SymbolArchive> Scan(IEnumerable<string> roots, List<string> errors)
        {
            var result = new List<SymbolArchive>();
            foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct())
            {
                if (!Directory.Exists(root))
                {
                    errors.Add($"Folder not found: {root}");
                    continue;
                }
                IEnumerable<string> manifests;
                try
                {
                    // 하위 폴더 하나가 막혀도(System Volume Information 등) 나머지는 찾는다
                    manifests = Directory.EnumerateFiles(root, MANIFEST_FILE, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    errors.Add($"{root}: {ex.Message}");
                    continue;
                }
                foreach (string path in manifests)
                {
                    try
                    {
                        var manifest = JsonUtility.FromJson<SymbolsManifest>(File.ReadAllText(path));
                        // 다른 도구의 manifest.json은 조용히 건너뛴다
                        if (manifest == null || manifest.format != SymbolsManifest.FORMAT_ID) continue;
                        if (manifest.formatVersion > SymbolsManifest.FORMAT_VERSION)
                        {
                            errors.Add($"{path}: format version {manifest.formatVersion} is newer than this tool ({SymbolsManifest.FORMAT_VERSION}). Update HB_CrashSymbolicator.");
                            continue;
                        }
                        string invalid = Validate(manifest);
                        if (invalid != null)
                        {
                            errors.Add($"{path}: {invalid} Skipped.");
                            continue;
                        }
                        result.Add(new SymbolArchive { Folder = Path.GetDirectoryName(path), Manifest = manifest });
                    }
                    catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
                    {
                        errors.Add($"{path}: {ex.Message}");
                    }
                }
            }
            return result.OrderByDescending(a => a.Manifest.createdUtc, StringComparer.Ordinal).ToList();
        }

        private static readonly HashSet<string> s_Abis = new HashSet<string>(StringComparer.Ordinal) { "arm64-v8a", "armeabi-v7a", "x86", "x86_64" };
        private static readonly Regex s_Hex = new Regex("^[0-9a-fA-F]*$", RegexOptions.Compiled);

        /// <summary>
        /// 검색 폴더는 공유 폴더일 수 있어 manifest 값이 경로가 되는 칸을 거른다 (zip · 캐시 경로가 보관본 · 캐시 밖으로 나가지 않게).
        /// 문제가 없으면 null
        /// </summary>
        private static string Validate(SymbolsManifest manifest)
        {
            if (!IsPlainFileName(manifest.symbolsZip))
                return $"symbolsZip '{manifest.symbolsZip}' must be a file name.";
            foreach (var library in manifest.libraries ?? new List<SymbolsManifest.Library>())
            {
                if (library.abi == null || !s_Abis.Contains(library.abi))
                    return $"Unknown abi '{library.abi}'.";
                if (!IsPlainFileName(library.name))
                    return $"Library name '{library.name}' must be a file name.";
                if (library.buildId == null || !s_Hex.IsMatch(library.buildId))
                    return $"BuildId '{library.buildId}' must be hex.";
            }
            return null;
        }

        private static bool IsPlainFileName(string name) =>
            !string.IsNullOrEmpty(name) && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            name.IndexOf('/') < 0 && name.IndexOf('\\') < 0 && name.IndexOf(':') < 0;

        /// <summary> BuildId가 같은 라이브러리가 있는 보관본 </summary>
        public static (SymbolArchive Archive, SymbolsManifest.Library Library) FindByBuildId(IEnumerable<SymbolArchive> archives, string buildId)
        {
            foreach (var archive in archives)
            {
                var library = archive.Manifest.libraries?.FirstOrDefault(l => string.Equals(l.buildId, buildId, StringComparison.OrdinalIgnoreCase));
                if (library != null) return (archive, library);
            }
            return (null, null);
        }

        /// <summary>
        /// 이름 · abi로 라이브러리 후보 (로그에 BuildId가 없어 사람이 보관본을 고른 경우). abi를 모르면 이름만 보므로 ABI마다 하나씩 여럿일 수 있다
        /// </summary>
        public List<SymbolsManifest.Library> FindLibraries(string name, string abi) =>
            (Manifest.libraries ?? new List<SymbolsManifest.Library>()).Where(l => l.name == name && (abi == null || l.abi == abi)).ToList();

        // Unity가 symbols.zip에 쓰는 이름 (수준 · 판에 따라 다름). 앞에 있는 것을 고른다
        private static readonly string[] s_SymbolSuffixes = { ".so.dbg", ".dbg.so", ".so.sym", ".sym.so", ".so" };

        /// <summary> symbols.zip에서 그 라이브러리의 심볼 파일을 캐시 폴더로 꺼낸다 (이미 꺼냈으면 그대로). 없으면 null </summary>
        public string ExtractSymbolFile(SymbolsManifest.Library library, string cacheRoot)
        {
            string zipPath = Path.Combine(Folder, Manifest.symbolsZip ?? string.Empty);
            if (!File.Exists(zipPath)) return null;

            string baseName = library.name.EndsWith(".so") ? library.name.Substring(0, library.name.Length - 3) : library.name;
            using var zip = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry entry = null;
            foreach (string suffix in s_SymbolSuffixes)
            {
                entry = zip.GetEntry($"{library.abi}/{baseName}{suffix}");
                if (entry != null) break;
            }
            if (entry == null) return null;

            string key = string.IsNullOrEmpty(library.buildId) ? Path.GetFileName(Folder) : library.buildId;
            string root = Path.GetFullPath(cacheRoot);
            string target = Path.GetFullPath(Path.Combine(root, Sanitize(key), library.abi, entry.Name));
            // Scan이 manifest 칸을 걸렀어도 캐시 밖에는 쓰지 않는다
            if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Symbol cache path '{target}' is outside '{root}'.");
            if (File.Exists(target) && new FileInfo(target).Length == entry.Length)
                return target;

            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = target + ".part";
            entry.ExtractToFile(temp, true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
            return target;
        }

        private static string Sanitize(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
    }
}
