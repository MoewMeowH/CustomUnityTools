using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HB.CrashSymbolicator.Editor;
using NUnit.Framework;
using UnityEngine;

namespace HB.CrashSymbolicator.Tests
{
    /// <summary> 크래시 로그 해석 · 보관본 찾기 · 심볼 꺼내기 · llvm-symbolizer 출력 해석 · 결과 글 </summary>
    public class CrashSymbolicatorTests
    {
        const string IL2CPP_ID = "0c07435d1bcddc756caafa1087a5afa292f72b23";
        const string UNITY_ID = "53a2b585e11c4bfd";

        string m_Root;

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "HBCrashSym_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Root)) Directory.Delete(m_Root, true);
        }

        // ---------- 로그 해석 ----------

        [Test]
        public void Parse_TombstoneLogcatAndPlayConsoleLines()
        {
            string log = string.Join("\n",
                "ABI: 'arm64'",
                "signal 11 (SIGSEGV), code 1 (SEGV_MAPERR), fault addr 0x0",
                "      #00 pc 0000000001a7173c  /data/app/~~x==/com.a.b-y==/lib/arm64/libil2cpp.so (BuildId: 0C07435D1BCDDC756CAAFA1087A5AFA292F72B23)",
                "#01 pc 0x00000000007c602c /data/app/com.a.b/lib/arm/libunity.so (JNI_OnLoad+12) (BuildId: 53a2b585e11c4bfd)",
                "  #02  pc 0x0000000000052a10  /apex/com.android.runtime/lib64/bionic/libc.so (abort+164)",
                "    #03 pc 00000000000123ab  /data/app/com.a.b/base.apk!libmain.so (offset 0x1000)",
                "not a frame #04 pc");
            var frames = CrashLogParser.Parse(log);

            Assert.AreEqual(4, frames.Count);
            Assert.AreEqual(2, frames[0].LineIndex);
            Assert.AreEqual("1a7173c".PadLeft(16, '0'), frames[0].Address);
            Assert.AreEqual("libil2cpp.so", frames[0].Library);
            Assert.AreEqual(IL2CPP_ID, frames[0].BuildId, "BuildId is lower-cased");
            Assert.AreEqual("arm64-v8a", frames[0].Abi);

            Assert.AreEqual("00000000007c602c", frames[1].Address, "0x prefix is dropped");
            Assert.AreEqual(UNITY_ID, frames[1].BuildId);
            Assert.AreEqual("armeabi-v7a", frames[1].Abi, "path abi wins over the ABI line");

            Assert.AreEqual("libc.so", frames[2].Library);
            Assert.IsNull(frames[2].BuildId);
            Assert.AreEqual("arm64-v8a", frames[2].Abi, "falls back to the ABI line");

            Assert.AreEqual("libmain.so", frames[3].Library, "library inside the apk (base.apk!libmain.so)");
        }

        // ---------- 보관본 ----------

        string MakeArchive(string name, string createdUtc, params (string Abi, string Lib, string BuildId, string ZipEntry)[] libs)
        {
            string folder = Path.Combine(m_Root, "Symbols", name);
            Directory.CreateDirectory(folder);
            string zipName = name + "-1.0-v1-IL2CPP.symbols.zip";
            using (var zip = ZipFile.Open(Path.Combine(folder, zipName), ZipArchiveMode.Create))
            {
                foreach (var lib in libs.Where(l => l.ZipEntry != null))
                {
                    using var w = new StreamWriter(zip.CreateEntry(lib.ZipEntry).Open());
                    w.Write("dbg:" + lib.Lib);
                }
            }
            var manifest = new SymbolsManifest
            {
                format = SymbolsManifest.FORMAT_ID, formatVersion = 1, productName = "Game", version = "1.0", versionCode = "1",
                buildType = "QA", sourceRevision = "abc1234", symbolsZip = zipName, createdUtc = createdUtc,
                libraries = libs.Select(l => new SymbolsManifest.Library { abi = l.Abi, name = l.Lib, buildId = l.BuildId }).ToList(),
            };
            File.WriteAllText(Path.Combine(folder, SymbolArchive.MANIFEST_FILE), JsonUtility.ToJson(manifest, true));
            return folder;
        }

        [Test]
        public void Scan_ReadsOwnManifestsNewestFirstAndSkipsOthers()
        {
            MakeArchive("Old", "2026-12-01T00:00:00Z", ("arm64-v8a", "libil2cpp.so", "aa", null));
            MakeArchive("New", "2026-12-19T00:00:00Z", ("arm64-v8a", "libil2cpp.so", IL2CPP_ID, null));
            Directory.CreateDirectory(Path.Combine(m_Root, "Other"));
            File.WriteAllText(Path.Combine(m_Root, "Other", "manifest.json"), "{\"name\":\"something else\"}");
            Directory.CreateDirectory(Path.Combine(m_Root, "Future"));
            File.WriteAllText(Path.Combine(m_Root, "Future", "manifest.json"), "{\"format\":\"hb-android-symbols\",\"formatVersion\":99}");

            var errors = new List<string>();
            var archives = SymbolArchive.Scan(new[] { m_Root, Path.Combine(m_Root, "missing") }, errors);

            CollectionAssert.AreEqual(new[] { "New", "Old" }, archives.Select(a => Path.GetFileName(a.Folder)));
            Assert.AreEqual(2, errors.Count, string.Join("\n", errors));
            Assert.AreEqual("New", Path.GetFileName(SymbolArchive.FindByBuildId(archives, IL2CPP_ID.ToUpperInvariant()).Archive.Folder));
            Assert.IsNull(SymbolArchive.FindByBuildId(archives, "ffff").Archive);
        }

        [TestCase("arm64-v8a/libil2cpp.so.dbg")]
        [TestCase("arm64-v8a/libil2cpp.so.sym")]
        [TestCase("arm64-v8a/libil2cpp.sym.so")]
        public void ExtractSymbolFile_FindsUnityNamesAndCaches(string entry)
        {
            MakeArchive("A", "2026-12-19T00:00:00Z", ("arm64-v8a", "libil2cpp.so", IL2CPP_ID, entry));
            var archive = SymbolArchive.Scan(new[] { m_Root }, new List<string>()).Single();
            string cache = Path.Combine(m_Root, "cache");

            string path = archive.ExtractSymbolFile(archive.Manifest.libraries[0], cache);
            Assert.AreEqual(Path.Combine(cache, IL2CPP_ID, "arm64-v8a", Path.GetFileName(entry)), path);
            Assert.AreEqual("dbg:libil2cpp.so", File.ReadAllText(path));
            DateTime first = File.GetLastWriteTimeUtc(path);
            Assert.AreEqual(path, archive.ExtractSymbolFile(archive.Manifest.libraries[0], cache));
            Assert.AreEqual(first, File.GetLastWriteTimeUtc(path), "already extracted file is reused");
        }

        [TestCase("{0}", "../../../Assets/Plugins", "aa", "abi")]
        [TestCase("\\\\\\\\evil\\\\s\\\\a.zip", "arm64-v8a", "aa", "symbolsZip")]
        [TestCase("../x.zip", "arm64-v8a", "aa", "symbolsZip")]
        [TestCase("{0}", "arm64-v8a", "..", "BuildId")]
        public void Scan_SkipsManifestsWhosePathFieldsLeaveTheArchive(string zip, string abi, string buildId, string expectedField)
        {
            string folder = MakeArchive("Evil", "2026-12-19T00:00:00Z", ("arm64-v8a", "libunity.so", "aa", "arm64-v8a/libunity.so.dbg"));
            string manifestPath = Path.Combine(folder, SymbolArchive.MANIFEST_FILE);
            var manifest = JsonUtility.FromJson<SymbolsManifest>(File.ReadAllText(manifestPath));
            manifest.symbolsZip = string.Format(zip, manifest.symbolsZip).Replace("\\\\", "\\");
            manifest.libraries[0].abi = abi;
            manifest.libraries[0].buildId = buildId;
            File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest));

            var errors = new List<string>();
            Assert.IsEmpty(SymbolArchive.Scan(new[] { m_Root }, errors));
            Assert.AreEqual(1, errors.Count);
            StringAssert.Contains(expectedField, errors[0]);
        }

        [Test]
        public void ExtractSymbolFile_NeverWritesOutsideTheCache()
        {
            // Scan을 거치지 않은 보관본이어도 캐시 밖 경로는 거절한다
            string folder = MakeArchive("A", "2026-12-19T00:00:00Z", ("../../outside", "libunity.so", "aa", "../../outside/libunity.so.dbg"));
            var archive = new SymbolArchive
            {
                Folder = folder,
                Manifest = JsonUtility.FromJson<SymbolsManifest>(File.ReadAllText(Path.Combine(folder, SymbolArchive.MANIFEST_FILE))),
            };
            string cache = Path.Combine(m_Root, "cache", "inner");

            Assert.Throws<InvalidOperationException>(() => archive.ExtractSymbolFile(archive.Manifest.libraries[0], cache));
            Assert.IsFalse(Directory.Exists(Path.Combine(m_Root, "cache", "outside")));
        }

        // ---------- llvm-symbolizer 출력 ----------

        [Test]
        public void ParseOutput_InlinesAndUnknown()
        {
            string stdout = "inner()\nC:/src/a.cpp:10:5\nouter()\nC:/src/b.cpp:20:0\n\n??\n??:0:0\n\nMethod_m1\nCoreModule.cpp:0:0\n\n";
            var result = Symbolizer.ParseOutput(stdout, 3);
            Assert.AreEqual(2, result[0].Frames.Count);
            Assert.IsTrue(result[0].Resolved);
            Assert.AreEqual("inner() (C:/src/a.cpp:10:5) ← outer() (C:/src/b.cpp:20)", Symbolizer.Describe(result[0]));
            Assert.IsFalse(result[1].Resolved);
            Assert.AreEqual("Method_m1 (CoreModule.cpp)", Symbolizer.Describe(result[2]));
            Assert.Throws<InvalidOperationException>(() => Symbolizer.ParseOutput(stdout, 4));
        }

        // ---------- 결과 글 ----------

        [Test]
        public void Symbolicate_AnnotatesFoundFramesAndReportsMissingBuildIds()
        {
            MakeArchive("Build1", "2026-12-19T00:00:00Z",
                ("arm64-v8a", "libil2cpp.so", IL2CPP_ID, "arm64-v8a/libil2cpp.so.dbg"),
                ("arm64-v8a", "libunity.so", UNITY_ID, "arm64-v8a/libunity.so.dbg"),
                ("arm64-v8a", "libmain.so", "cc", "arm64-v8a/libmain.so.dbg"));
            var archives = SymbolArchive.Scan(new[] { m_Root }, new List<string>());
            string log = string.Join("\n",
                "header line",
                $"#00 pc 0000000001a7173c /data/app/x/lib/arm64/libil2cpp.so (BuildId: {IL2CPP_ID})",
                $"#01 pc 0000000001a71000 /data/app/x/lib/arm64/libil2cpp.so (BuildId: {IL2CPP_ID})",
                "#02 pc 00000000007c602c /data/app/x/lib/arm64/libunity.so (BuildId: 1111)",
                "#03 pc 0000000000052a10 /apex/lib64/bionic/libc.so (BuildId: 2222)",
                "#04 pc 0000000000001000 /data/app/x/lib/arm64/libmain.so");

            var calls = new List<(string File, string[] Addresses)>();
            var result = CrashSymbolication.Symbolicate(log, archives, archives[0], Path.Combine(m_Root, "cache"), (file, addresses) =>
            {
                calls.Add((Path.GetFileName(file), addresses.ToArray()));
                return addresses.Select(a =>
                {
                    var s = new SymbolizedAddress();
                    s.Frames.Add(($"fn_{a.TrimStart('0')}", "x.cpp:1:0"));
                    return s;
                }).ToList();
            });

            Assert.AreEqual(5, result.Frames);
            Assert.AreEqual(3, result.Resolved);
            Assert.AreEqual(2, calls.Count, "one symbolizer run per symbol file");
            CollectionAssert.AreEqual(new[] { "0000000001a7173c", "0000000001a71000" }, calls.Single(c => c.File == "libil2cpp.so.dbg").Addresses);

            string[] lines = result.Text.Split('\n');
            Assert.AreEqual("header line", lines[0]);
            StringAssert.EndsWith("=> fn_1a7173c (x.cpp:1)", lines[1]);
            StringAssert.EndsWith("=> [이 BuildId의 보관본 없음]", lines[3]);
            Assert.AreEqual("#03 pc 0000000000052a10 /apex/lib64/bionic/libc.so (BuildId: 2222)", lines[4], "system library line stays as-is");
            StringAssert.EndsWith("=> fn_1000 (x.cpp:1)", lines[5], "no BuildId: uses the chosen archive by name");
            CollectionAssert.AreEqual(new[] { "libunity.so" }, result.MissingBuildIds.Keys);
        }

        [Test]
        public void Symbolicate_LeavesLineWhenAbiIsUnknownAndArchiveHasSeveral()
        {
            MakeArchive("Multi", "2026-12-19T00:00:00Z",
                ("arm64-v8a", "libmain.so", "cc", "arm64-v8a/libmain.so.dbg"),
                ("armeabi-v7a", "libmain.so", "dd", "armeabi-v7a/libmain.so.dbg"));
            var archives = SymbolArchive.Scan(new[] { m_Root }, new List<string>());

            var result = CrashSymbolication.Symbolicate("#00 pc 0000000000001000 libmain.so", archives, archives[0], Path.Combine(m_Root, "cache"),
                (file, addresses) => { Assert.Fail("must not guess an ABI"); return null; });

            Assert.AreEqual(0, result.Resolved);
            StringAssert.EndsWith("=> [ABI를 몰라 고를 수 없음: arm64-v8a, armeabi-v7a]", result.Text);
        }

        /// <summary> 실제 llvm-symbolizer에 주소를 많이 넣어도 출력 파이프에서 서로 기다리지 않는지 (심볼 없는 파일이라 결과는 ??) </summary>
        [Test]
        public void Run_ManyAddressesDoesNotDeadlock()
        {
            string tool = Symbolizer.FindTool();
            Assume.That(tool != null, "NDK llvm-symbolizer is not installed");
            var addresses = Enumerable.Range(0, 3000).Select(i => (0x1000 + i * 4).ToString("x")).ToList();

            var result = Symbolizer.Run(tool, tool, addresses);

            Assert.AreEqual(addresses.Count, result.Count);
        }

        [Test]
        public void FindTool_FindsNdkSymbolizerWhenAndroidIsInstalled()
        {
            Assume.That(Type.GetType("UnityEditor.Android.AndroidExternalToolsSettings, UnityEditor.Android.Extensions") != null, "Android Build Support module is not installed");
            string tool = Symbolizer.FindTool();
            Assert.IsNotNull(tool);
            StringAssert.Contains("llvm-symbolizer", Path.GetFileName(tool));
        }
    }
}
