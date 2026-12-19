using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Tests
{
    /// <summary> Android 크래시 심볼: ELF BuildId · 모으기 · manifest · 서비스 계정 JWT · Drive resumable 업로드 · 사전 스텝 · Jenkinsfile </summary>
    public class SymbolsTests
    {
        string m_Root;

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "HBBuildSymbols_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Root)) Directory.Delete(m_Root, true);
        }

        // ---------- ELF ----------

        /// <summary> 섹션 헤더 2개(null + SHT_NOTE)짜리 최소 ELF. buildId가 null이면 노트 없이 PROGBITS </summary>
        internal static byte[] MakeElf(bool is64, byte[] buildId)
        {
            int headerSize = is64 ? 64 : 52, shentsize = is64 ? 64 : 40;
            var note = new MemoryStream();
            var nw = new BinaryWriter(note);
            byte[] desc = buildId ?? new byte[0];
            nw.Write(4); nw.Write(desc.Length); nw.Write(3);
            nw.Write(Encoding.ASCII.GetBytes("GNU\0"));
            nw.Write(desc);
            while (note.Length % 4 != 0) nw.Write((byte)0);
            byte[] noteBytes = note.ToArray();
            long shoff = headerSize + noteBytes.Length;

            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new byte[] { 0x7f, (byte)'E', (byte)'L', (byte)'F', (byte)(is64 ? 2 : 1), 1, 1, 0 });
            w.Write(new byte[8]);
            w.Write((ushort)3); w.Write((ushort)(is64 ? 183 : 40)); w.Write(1);
            if (is64) { w.Write(0L); w.Write(0L); w.Write(shoff); }
            else { w.Write(0); w.Write(0); w.Write((int)shoff); }
            w.Write(0); w.Write((ushort)headerSize); w.Write((ushort)0); w.Write((ushort)0);
            w.Write((ushort)shentsize); w.Write((ushort)2); w.Write((ushort)0);
            Assert.AreEqual(headerSize, ms.Length);
            w.Write(noteBytes);
            w.Write(new byte[shentsize]); // null 섹션
            uint type = buildId == null ? 1u : 7u;
            if (is64)
            {
                w.Write(0); w.Write(type); w.Write(0L); w.Write(0L);
                w.Write((long)headerSize); w.Write((long)noteBytes.Length);
                w.Write(0); w.Write(0); w.Write(4L); w.Write(0L);
            }
            else
            {
                w.Write(0); w.Write(type); w.Write(0); w.Write(0);
                w.Write(headerSize); w.Write(noteBytes.Length);
                w.Write(0); w.Write(0); w.Write(4); w.Write(0);
            }
            return ms.ToArray();
        }

        static readonly byte[] s_Id = { 0x0c, 0x07, 0x43, 0x5d, 0x1b, 0xcd, 0xdc, 0x75 };

        [TestCase(true)]
        [TestCase(false)]
        public void ElfBuildId_ReadsGnuNote(bool is64)
        {
            Assert.AreEqual("0c07435d1bcddc75", ElfBuildId.Read(new MemoryStream(MakeElf(is64, s_Id))));
        }

        [Test]
        public void ElfBuildId_NoNoteOrNotElf_ReturnsNull()
        {
            Assert.IsNull(ElfBuildId.Read(new MemoryStream(MakeElf(true, null))));
            Assert.IsNull(ElfBuildId.Read(new MemoryStream(Encoding.ASCII.GetBytes(new string('x', 128)))));
            Assert.IsNull(ElfBuildId.Read(new MemoryStream(new byte[10])));
        }

        // ---------- 모으기 · manifest ----------

        string MakeArtifact(string name, params (string Entry, byte[] Bytes)[] entries)
        {
            string path = Path.Combine(m_Root, name);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var (entryName, bytes) in entries)
                {
                    using var s = zip.CreateEntry(entryName).Open();
                    s.Write(bytes, 0, bytes.Length);
                }
            }
            return path;
        }

        [Test]
        public void ReadLibraries_ApkAndAab()
        {
            string apk = MakeArtifact("game.apk", ("lib/arm64-v8a/libil2cpp.so", MakeElf(true, s_Id)), ("lib/armeabi-v7a/libmain.so", MakeElf(false, null)), ("assets/bin/data.unity3d", new byte[3]));
            var libs = SymbolsCollector.ReadLibraries(apk);
            Assert.AreEqual(2, libs.Count);
            Assert.AreEqual("arm64-v8a", libs[0].abi);
            Assert.AreEqual("libil2cpp.so", libs[0].name);
            Assert.AreEqual("0c07435d1bcddc75", libs[0].buildId);
            Assert.AreEqual("armeabi-v7a", libs[1].abi);
            Assert.AreEqual(string.Empty, libs[1].buildId);

            string aab = MakeArtifact("game.aab", ("base/lib/arm64-v8a/libunity.so", MakeElf(true, s_Id)));
            Assert.AreEqual("libunity.so", SymbolsCollector.ReadLibraries(aab).Single().name);
        }

        [Test]
        public void Collect_MovesZipAndWritesManifest()
        {
            string apk = MakeArtifact("Game_1.0_v3.apk", ("lib/arm64-v8a/libil2cpp.so", MakeElf(true, s_Id)));
            string zip = Path.Combine(m_Root, "Game_1.0_v3-1.0-v3-IL2CPP.symbols.zip");
            File.WriteAllBytes(zip, new byte[] { 1, 2, 3 });

            var manifest = new SymbolsManifest { version = "1.0", versionCode = "3", symbolLevel = "SymbolTable" };
            string folder = SymbolsCollector.Collect(apk, DateTime.UtcNow.AddMinutes(-1), manifest);

            Assert.AreEqual(Path.Combine(m_Root, "Symbols", "Game_1.0_v3"), folder);
            Assert.IsFalse(File.Exists(zip), "zip should be moved");
            Assert.IsTrue(File.Exists(Path.Combine(folder, "Game_1.0_v3-1.0-v3-IL2CPP.symbols.zip")));
            var read = JsonUtility.FromJson<SymbolsManifest>(File.ReadAllText(Path.Combine(folder, SymbolsKeys.MANIFEST_FILE)));
            Assert.AreEqual(SymbolsManifest.FORMAT_ID, read.format);
            Assert.AreEqual("Game_1.0_v3.apk", read.artifact);
            Assert.AreEqual("Game_1.0_v3-1.0-v3-IL2CPP.symbols.zip", read.symbolsZip);
            Assert.AreEqual("0c07435d1bcddc75", read.libraries.Single().buildId);
            Assert.AreEqual("SymbolTable", read.symbolLevel);
        }

        [Test]
        public void Collect_NoZipOrStaleZip_ReturnsNull()
        {
            string apk = MakeArtifact("Game.apk", ("lib/arm64-v8a/libil2cpp.so", MakeElf(true, s_Id)));
            Assert.IsNull(SymbolsCollector.Collect(apk, DateTime.UtcNow.AddMinutes(-1), new SymbolsManifest()));

            string stale = Path.Combine(m_Root, "Game-1.0-v1-IL2CPP.symbols.zip");
            File.WriteAllBytes(stale, new byte[1]);
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));
            Assert.IsNull(SymbolsCollector.Collect(apk, DateTime.UtcNow.AddMinutes(-1), new SymbolsManifest()));
            Assert.IsTrue(File.Exists(stale), "a zip from an earlier build should stay");
        }

        [Test]
        public void Collect_SameNameTwice_KeepsBothFolders()
        {
            string apk = MakeArtifact("Game.apk", ("lib/arm64-v8a/libil2cpp.so", MakeElf(true, s_Id)));
            File.WriteAllBytes(Path.Combine(m_Root, "Game-1-v1-IL2CPP.symbols.zip"), new byte[1]);
            string first = SymbolsCollector.Collect(apk, DateTime.UtcNow.AddMinutes(-1), new SymbolsManifest());
            File.WriteAllBytes(Path.Combine(m_Root, "Game-1-v1-IL2CPP.symbols.zip"), new byte[1]);
            string second = SymbolsCollector.Collect(apk, DateTime.UtcNow.AddMinutes(-1), new SymbolsManifest());
            Assert.AreEqual(first + " (2)", second);
        }

        [Test]
        public void CopyDirectory_CopiesAllFiles()
        {
            string src = Path.Combine(m_Root, "src");
            Directory.CreateDirectory(src);
            File.WriteAllText(Path.Combine(src, SymbolsKeys.MANIFEST_FILE), "{}");
            File.WriteAllBytes(Path.Combine(src, "a.symbols.zip"), new byte[5]);
            string dst = Path.Combine(m_Root, "dst", "src");
            PostBuildStep_SymbolsCopyToFolder.CopyDirectory(src, dst);
            CollectionAssert.AreEquivalent(new[] { "a.symbols.zip", SymbolsKeys.MANIFEST_FILE }, Directory.GetFiles(dst).Select(Path.GetFileName));
        }

        // ---------- 서비스 계정 JWT ----------

        /// <summary> RSA 키를 PKCS#8 PEM으로 (시험마다 새 키 — 저장소에 키를 두지 않는다) </summary>
        static string ToPkcs8Pem(RSAParameters p)
        {
            byte[] rsaKey = Seq(Int(new byte[] { 0 }), Int(p.Modulus), Int(p.Exponent), Int(p.D), Int(p.P), Int(p.Q), Int(p.DP), Int(p.DQ), Int(p.InverseQ));
            byte[] algorithm = Seq(new byte[] { 0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 }, new byte[] { 0x05, 0x00 });
            byte[] info = Seq(Int(new byte[] { 0 }), algorithm, Tlv(0x04, rsaKey));
            return "-----BEGIN PRIVATE KEY-----\n" + Convert.ToBase64String(info, Base64FormattingOptions.InsertLineBreaks) + "\n-----END PRIVATE KEY-----\n";

            static byte[] Int(byte[] v) => Tlv(0x02, (v[0] & 0x80) != 0 ? new byte[] { 0 }.Concat(v).ToArray() : v);
            static byte[] Seq(params byte[][] parts) => Tlv(0x30, parts.SelectMany(x => x).ToArray());
            static byte[] Tlv(byte tag, byte[] value)
            {
                var len = value.Length < 0x80 ? new[] { (byte)value.Length }
                    : value.Length < 0x100 ? new byte[] { 0x81, (byte)value.Length }
                    : new byte[] { 0x82, (byte)(value.Length >> 8), (byte)value.Length };
                return new[] { tag }.Concat(len).Concat(value).ToArray();
            }
        }

        static byte[] FromBase64Url(string s)
        {
            s = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
        }

        [Test]
        public void Jwt_SignsWithPkcs8KeyAndVerifies()
        {
            using var rsa = RSA.Create(2048);
            var key = new ServiceAccountKey { type = "service_account", client_email = "builder@proj.iam.gserviceaccount.com", private_key = ToPkcs8Pem(rsa.ExportParameters(true)) };
            var parsed = ServiceAccountJwt.ParseKey(JsonUtility.ToJson(key));
            Assert.AreEqual("https://oauth2.googleapis.com/token", parsed.token_uri);

            var now = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);
            string jwt = ServiceAccountJwt.CreateAssertion(parsed, ServiceAccountJwt.DRIVE_SCOPE, now);
            string[] parts = jwt.Split('.');
            Assert.AreEqual(3, parts.Length);

            Assert.IsTrue(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            StringAssert.Contains("\"alg\":\"RS256\"", Encoding.UTF8.GetString(FromBase64Url(parts[0])));
            string claims = Encoding.UTF8.GetString(FromBase64Url(parts[1]));
            StringAssert.Contains("\"iss\":\"builder@proj.iam.gserviceaccount.com\"", claims);
            StringAssert.Contains("\"aud\":\"https://oauth2.googleapis.com/token\"", claims);
            StringAssert.Contains("\"scope\":\"https://www.googleapis.com/auth/drive\"", claims);
            long iat = new DateTimeOffset(now).ToUnixTimeSeconds();
            StringAssert.Contains($"\"iat\":{iat}", claims);
            StringAssert.Contains($"\"exp\":{iat + 3600}", claims);
        }

        [Test]
        public void ParseKey_RejectsNonServiceAccount()
        {
            Assert.Throws<FormatException>(() => ServiceAccountJwt.ParseKey("{\"type\":\"authorized_user\",\"client_email\":\"a\",\"private_key\":\"b\"}"));
            Assert.Throws<FormatException>(() => ServiceAccountJwt.ImportPkcs8Pem("-----BEGIN RSA PRIVATE KEY-----\nAAAA\n-----END RSA PRIVATE KEY-----"));
        }

        // ---------- Drive resumable 업로드 ----------

        sealed class FakeHandler : HttpMessageHandler
        {
            public readonly List<string> Log = new List<string>();
            public Func<HttpRequestMessage, HttpResponseMessage> Respond;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string range = request.Content?.Headers.ContentRange?.ToString();
                string body = request.Content != null && request.Method == HttpMethod.Post ? await request.Content.ReadAsStringAsync() : null;
                Log.Add($"{request.Method} {request.RequestUri.AbsolutePath}{(range != null ? " " + range : "")}{(body != null && body.StartsWith("{") ? " " + body : "")}");
                if (request.RequestUri.Host != "oauth2.googleapis.com")
                    Assert.AreEqual("Bearer tok", request.Headers.Authorization?.ToString());
                return Respond(request);
            }
        }

        static HttpResponseMessage Json(HttpStatusCode code, string json) => new HttpResponseMessage(code) { Content = new StringContent(json) };

        static HttpResponseMessage Resume(long end)
        {
            var r = new HttpResponseMessage((HttpStatusCode)308);
            Assert.IsTrue(r.Headers.TryAddWithoutValidation("Range", $"bytes=0-{end}"));
            return r;
        }

        [Test]
        public void Upload_ResumesAfterServerErrorAndUploadsManifestLast()
        {
            string folder = Path.Combine(m_Root, "Game_1.0_v3");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "Game.symbols.zip"), new byte[600 * 1024]);
            File.WriteAllText(Path.Combine(folder, SymbolsKeys.MANIFEST_FILE), "{}");

            int zipPuts = 0;
            var handler = new FakeHandler();
            handler.Respond = req =>
            {
                string path = req.RequestUri.AbsolutePath;
                if (req.RequestUri.Host == "oauth2.googleapis.com") return Json(HttpStatusCode.OK, "{\"access_token\":\"tok\"}");
                if (path == "/drive/v3/files") return Json(HttpStatusCode.OK, "{\"id\":\"folder1\"}");
                if (path == "/upload/drive/v3/files")
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK);
                    r.Headers.Location = new Uri(req.Content.ReadAsStringAsync().Result.Contains("manifest") ? "https://www.googleapis.com/upload/s/manifest" : "https://www.googleapis.com/upload/s/zip");
                    return r;
                }
                if (path == "/upload/s/manifest") return Json(HttpStatusCode.Created, "{\"id\":\"m1\"}");
                string range = req.Content.Headers.ContentRange.ToString();
                switch (++zipPuts)
                {
                    case 1: return Resume(262143);                                   // 첫 조각 받음
                    case 2: return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable); // 둘째 조각 실패
                    case 3: Assert.AreEqual("bytes */614400", range); return Resume(262143); // 받은 위치 묻기
                    case 4: return Resume(524287);
                    case 5: return Json(HttpStatusCode.OK, "{\"id\":\"z1\"}");
                    default: Assert.Fail("too many PUTs"); return null;
                }
            };

            var key = new ServiceAccountKey { type = "service_account", client_email = "b@p", token_uri = "https://oauth2.googleapis.com/token" };
            using (var rsa = RSA.Create(2048)) { key.private_key = ToPkcs8Pem(rsa.ExportParameters(true)); }

            using var client = new GDriveClient(handler, null) { ChunkSize = 256 * 1024, Backoff = _ => TimeSpan.Zero };
            client.AuthorizeAsync(key, DateTime.UtcNow).GetAwaiter().GetResult();
            Assert.AreEqual("folder1", client.UploadFolderAsync(folder, "parent").GetAwaiter().GetResult());

            var puts = handler.Log.Where(l => l.StartsWith("PUT /upload/s/zip")).Select(l => l.Substring("PUT /upload/s/zip ".Length)).ToArray();
            CollectionAssert.AreEqual(new[]
            {
                "bytes 0-262143/614400", "bytes 262144-524287/614400", "bytes */614400", "bytes 262144-524287/614400", "bytes 524288-614399/614400",
            }, puts);
            StringAssert.Contains("\"mimeType\":\"application/vnd.google-apps.folder\"", handler.Log.First(l => l.StartsWith("POST /drive/v3/files")));
            StringAssert.Contains("\"parents\":[\"parent\"]", handler.Log.First(l => l.StartsWith("POST /drive/v3/files")));
            int lastZip = handler.Log.FindLastIndex(l => l.Contains("/upload/s/zip"));
            int firstManifest = handler.Log.FindIndex(l => l.Contains("manifest"));
            Assert.Less(lastZip, firstManifest, "manifest.json must be uploaded after the symbols zip");
            StringAssert.DoesNotContain("mimeType", handler.Log.First(l => l.StartsWith("POST /upload/drive/v3/files")));
        }

        [Test]
        public void Upload_GivesUpAfterMaxRetries()
        {
            string file = Path.Combine(m_Root, "a.bin");
            File.WriteAllBytes(file, new byte[10]);
            var handler = new FakeHandler();
            handler.Respond = req =>
            {
                if (req.RequestUri.Host == "oauth2.googleapis.com") return Json(HttpStatusCode.OK, "{\"access_token\":\"tok\"}");
                if (req.RequestUri.AbsolutePath == "/upload/drive/v3/files")
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK);
                    r.Headers.Location = new Uri("https://www.googleapis.com/upload/s/a");
                    return r;
                }
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            };
            var key = new ServiceAccountKey { type = "service_account", client_email = "b@p", token_uri = "https://oauth2.googleapis.com/token" };
            using (var rsa = RSA.Create(2048)) { key.private_key = ToPkcs8Pem(rsa.ExportParameters(true)); }

            using var client = new GDriveClient(handler, null) { MaxRetries = 2, Backoff = _ => TimeSpan.Zero };
            client.AuthorizeAsync(key, DateTime.UtcNow).GetAwaiter().GetResult();
            var ex = Assert.Throws<InvalidOperationException>(() => client.UploadFileAsync(file, "p").GetAwaiter().GetResult());
            StringAssert.Contains("after 2 retries", ex.Message);
        }

        static FakeHandler SessionHandler(Func<HttpRequestMessage, HttpResponseMessage> onPut)
        {
            var handler = new FakeHandler();
            handler.Respond = req =>
            {
                if (req.RequestUri.Host == "oauth2.googleapis.com") return Json(HttpStatusCode.OK, "{\"access_token\":\"tok\"}");
                if (req.RequestUri.AbsolutePath == "/upload/drive/v3/files")
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK);
                    r.Headers.Location = new Uri("https://www.googleapis.com/upload/s/a");
                    return r;
                }
                return onPut(req);
            };
            return handler;
        }

        static GDriveClient AuthorizedClient(FakeHandler handler, int maxRetries = 5)
        {
            var key = new ServiceAccountKey { type = "service_account", client_email = "b@p", token_uri = "https://oauth2.googleapis.com/token" };
            using (var rsa = RSA.Create(2048)) { key.private_key = ToPkcs8Pem(rsa.ExportParameters(true)); }
            var client = new GDriveClient(handler, null) { ChunkSize = 256 * 1024, MaxRetries = maxRetries, Backoff = _ => TimeSpan.Zero };
            client.AuthorizeAsync(key, DateTime.UtcNow).GetAwaiter().GetResult();
            return client;
        }

        [Test]
        public void Upload_308WithoutProgressCountsAsFailure()
        {
            string file = Path.Combine(m_Root, "a.bin");
            File.WriteAllBytes(file, new byte[300 * 1024]);
            // 첫 조각도 받지 못한 308(Range 없음)만 되풀이하는 서버
            var handler = SessionHandler(_ => new HttpResponseMessage((HttpStatusCode)308));

            using var client = AuthorizedClient(handler, maxRetries: 2);
            var ex = Assert.Throws<InvalidOperationException>(() => client.UploadFileAsync(file, "p").GetAwaiter().GetResult());
            StringAssert.Contains("after 2 retries", ex.Message);
            // 조각 → 위치 묻기를 재시도 횟수만큼 되풀이한 뒤 마지막 조각에서 멈춘다
            Assert.AreEqual(5, handler.Log.Count(l => l.StartsWith("PUT")));
        }

        [Test]
        public void Upload_EmptyFileFinishesWithZeroRange()
        {
            string file = Path.Combine(m_Root, "empty.txt");
            File.WriteAllBytes(file, new byte[0]);
            var handler = SessionHandler(req =>
            {
                Assert.AreEqual("bytes */0", req.Content.Headers.ContentRange.ToString());
                return Json(HttpStatusCode.Created, "{\"id\":\"e1\"}");
            });

            using var client = AuthorizedClient(handler);
            Assert.AreEqual("e1", client.UploadFileAsync(file, "p").GetAwaiter().GetResult());
        }

        /// <summary> 실제 소켓: 기본 핸들러가 308을 따라가지 않고, 응답의 Range 헤더를 읽을 수 있는지 </summary>
        [Test]
        public void DefaultHandler_Reads308RangeFromRealServer()
        {
            int port;
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            var serve = Task.Run(() =>
            {
                var ctx = listener.GetContext();
                ctx.Response.StatusCode = 308;
                ctx.Response.AddHeader("Range", "bytes=0-99");
                ctx.Response.Close();
            });

            using var http = new HttpClient(GDriveClient.CreateDefaultHandler());
            using var response = http.PutAsync($"http://localhost:{port}/s", new ByteArrayContent(new byte[1])).GetAwaiter().GetResult();
            Assert.IsTrue(serve.Wait(5000));
            Assert.AreEqual(308, (int)response.StatusCode);
            Assert.AreEqual(100, GDriveClient.ParseRangeEnd(response));
        }

        // ---------- 사전 스텝 · 프로필 · Jenkinsfile ----------

        [Test]
        public void PreBuildStep_SetsLevelAndZipThenRestores()
        {
            Assume.That(AndroidDebugSymbols.IsAvailable, "Android Build Support module is not installed");
            string level = AndroidDebugSymbols.Level, format = AndroidDebugSymbols.Format;
            try
            {
                // 프로젝트가 켜 둔 IncludeInBundle(.aab 안 심볼)은 남기고 Zip만 더한다
                AndroidDebugSymbols.Format = "IncludeInBundle";
                var context = new BuildContext { Target = BuildTarget.Android, AndroidSymbolLevel = EAndroidSymbolLevel.Full };
                try
                {
                    new PreBuildStep_AndroidSymbols().OnPreBuild(context);
                    Assert.AreEqual("Full", AndroidDebugSymbols.Level);
                    Assert.AreEqual("Zip, IncludeInBundle", AndroidDebugSymbols.Format);
                }
                finally
                {
                    Assert.IsNull(context.RunRegisteredRestores());
                }
                Assert.AreEqual(level, AndroidDebugSymbols.Level);
                Assert.AreEqual("IncludeInBundle", AndroidDebugSymbols.Format);
            }
            finally
            {
                AndroidDebugSymbols.Level = level;
                AndroidDebugSymbols.Format = format;
            }
        }

        [Test]
        public void Profile_PassesSymbolLevelAndReservesFolderKey()
        {
            var profile = ScriptableObject.CreateInstance<HBBuildProfile>();
            try
            {
                profile.TargetPlatform = ProjectBuild.ESelfBuildPlatform.Android;
                profile.VersionCode = "1";
                profile.Scenes = new List<string> { "Assets/A.unity" };
                Assert.AreEqual(EAndroidSymbolLevel.SymbolTable, profile.ToBuildContext().AndroidSymbolLevel, "default is SymbolTable");
                profile.AndroidSymbolLevel = EAndroidSymbolLevel.Full;
                Assert.AreEqual(EAndroidSymbolLevel.Full, profile.ToBuildContext().AndroidSymbolLevel);

                profile.CustomEntries.Add(new HBBuildProfile.CustomStringEntry { Key = SymbolsKeys.FOLDER, Value = "x" });
                Assert.Throws<JenkinsBuildException>(() => profile.ToBuildContext());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void Jenkinsfile_ExcludesSymbolsByDefault()
        {
            var profile = ScriptableObject.CreateInstance<HBBuildProfile>();
            var window = ScriptableObject.CreateInstance<ProjectBuild>();
            try
            {
                profile.TargetPlatform = ProjectBuild.ESelfBuildPlatform.Android;
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(ProjectBuild).GetField("m_SelectedProfile", flags).SetValue(window, profile);
                var build = typeof(ProjectBuild).GetMethod("BuildJenkinsfileText", flags);

                StringAssert.Contains("archiveArtifacts artifacts: 'BuildOutput/**', excludes: 'BuildOutput/*/Symbols/**', allowEmptyArchive: true", (string)build.Invoke(window, null));
                typeof(ProjectBuild).GetField("m_JenkinsExcludeSymbols", flags).SetValue(window, false);
                StringAssert.Contains("archiveArtifacts artifacts: 'BuildOutput/**', allowEmptyArchive: true", (string)build.Invoke(window, null));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }
    }
}
