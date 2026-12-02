using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>원격 명령: 파서 · 토큰 · 켜는 조건 · 소켓 왕복(status · mark · save · census) · 포트 사용 중.</summary>
    public sealed class RemoteCommandTests
    {
        private string m_Dir;
        private HBPerfSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_Dir = TempDir.Create("remote");
            m_Settings = HBPerfSettings.CreateDefault();
            m_Settings.CaptureHitchScreenshot = false;
            m_Settings.AutoCensusOnSceneChange = false;
        }

        [TearDown]
        public void TearDown()
        {
            PerfSession.StopForTest();
            UnityEngine.Object.DestroyImmediate(m_Settings);
            TempDir.Delete(m_Dir);
        }

        // ---- 파서 · 토큰 · 조건 ----

        [Test]
        public void Parse_AcceptsKnownCommandsAndSafeValues()
        {
            Assert.IsTrue(PerfRemoteCommand.TryParse("SAVE memo=boss_lag.1 token=abc", out var cmd, out _));
            Assert.AreEqual("save", cmd.Name);
            Assert.AreEqual("boss_lag.1", cmd.Get("memo"));
            Assert.AreEqual("abc", cmd.Get("token"));
            Assert.IsNull(cmd.Get("label"));
        }

        [TestCase("")]
        [TestCase("capture")]
        [TestCase("drop name=x")]
        [TestCase("save memo")]
        [TestCase("save memo=")]
        [TestCase("save memo=a/b")]
        [TestCase("save memo=.a")]
        [TestCase("save memo=a.")]
        [TestCase("census label=한글")]
        public void Parse_RejectsBadLines(string line)
        {
            Assert.IsFalse(PerfRemoteCommand.TryParse(line, out _, out string error), line);
            Assert.IsNotNull(error);
        }

        [Test]
        public void Parse_RejectsLongLineAndValue()
        {
            Assert.IsFalse(PerfRemoteCommand.TryParse("status " + new string('a', PerfRemoteCommand.MaxLineLength), out _, out _));
            Assert.IsFalse(PerfRemoteCommand.TryParse("mark name=" + new string('a', PerfRemoteCommand.MaxValueLength + 1), out _, out _));
            Assert.IsTrue(PerfRemoteCommand.TryParse("mark name=" + new string('a', PerfRemoteCommand.MaxValueLength), out _, out _));
        }

        [Test]
        public void TokenEquals_ComparesWholeString()
        {
            Assert.IsTrue(PerfRemote.TokenEquals("abc", "abc"));
            Assert.IsFalse(PerfRemote.TokenEquals("abc", "abd"));
            Assert.IsFalse(PerfRemote.TokenEquals("abc", "ab"));
            Assert.IsFalse(PerfRemote.TokenEquals(null, "abc"));
        }

        [Test]
        public void StatusFor_FollowsModeAndBuild()
        {
            m_Settings.RemoteCommands = RemoteCommandMode.DevelopmentBuildsOnly;
            Assert.IsNull(PerfRemote.StatusFor(m_Settings, false, true, true));
            StringAssert.Contains("not a development build", PerfRemote.StatusFor(m_Settings, false, false, true));
            StringAssert.Contains("editor", PerfRemote.StatusFor(m_Settings, true, true, true));
            StringAssert.Contains("not Android", PerfRemote.StatusFor(m_Settings, false, true, false));
            m_Settings.RemoteCommands = RemoteCommandMode.AllBuilds;
            Assert.IsNull(PerfRemote.StatusFor(m_Settings, false, false, true));
            m_Settings.RemotePort = 0;
            StringAssert.Contains("RemotePort", PerfRemote.StatusFor(m_Settings, false, true, true));
            m_Settings.RemotePort = 70000;
            StringAssert.Contains("RemotePort", PerfRemote.StatusFor(m_Settings, false, true, true));
            m_Settings.RemotePort = 34990;
            m_Settings.RemoteCommands = RemoteCommandMode.Off;
            StringAssert.Contains("settings", PerfRemote.StatusFor(m_Settings, false, true, true));
        }

        [Test]
        public void SessionSize_DoesNotCountMemorySnapshots()
        {
            string session = Path.Combine(m_Dir, "20261202_101500_abc123");
            Directory.CreateDirectory(Path.Combine(session, SessionSchema.MemorySnapshotFolder));
            File.WriteAllBytes(Path.Combine(session, SessionSchema.SummaryFile), new byte[100]);
            File.WriteAllBytes(Path.Combine(session, SessionSchema.MemorySnapshotFolder, "0001.snap"), new byte[5000]);
            Assert.AreEqual(100, SessionDiskWriter.DirectorySize(session), "스냅샷 한 번에 이전 세션이 정리되지 않게");
        }

        [Test]
        public void Unauthorized_IsLoggedOnlyFirstFew()
        {
            var runtime = StartRemote();
            for (int i = 0; i < PerfRemote.UnauthorizedEventsLogged + 5; i++) StringAssert.Contains("unauthorized", Send(runtime, "status token=x"));
            StringAssert.Contains("\"unauthorized\":" + (PerfRemote.UnauthorizedEventsLogged + 5), Send(runtime, "status token=" + runtime.Remote.Token));
            PerfSession.StopForTest();
            string events = File.ReadAllText(Path.Combine(runtime.SessionDir, SessionSchema.EventsFile));
            Assert.AreEqual(PerfRemote.UnauthorizedEventsLogged, Regex.Matches(events, "\"text2\":\"unauthorized\"").Count);
        }

        [Test]
        public void SlowSender_IsCutWithinDeadline_AndOverlongLineRejectedWithoutNewline()
        {
            var runtime = StartRemote();
            int port = runtime.Remote.Port;
            // 1바이트씩 보내며 칸을 붙잡는 연결은 마감 시간(5초)에 끊긴다
            using (var slow = new TcpClient())
            {
                slow.Connect(IPAddress.Loopback, port);
                var stream = slow.GetStream();
                var sw = Stopwatch.StartNew();
                bool closed = false;
                while (sw.ElapsedMilliseconds < 9000)
                {
                    try
                    {
                        stream.WriteByte((byte)'a');
                        if (slow.Client.Poll(0, SelectMode.SelectRead) && slow.Client.Available == 0)
                        {
                            closed = true;
                            break;
                        }
                    }
                    catch (IOException)
                    {
                        closed = true;
                        break;
                    }
                    Thread.Sleep(500);
                }
                Assert.IsTrue(closed, "마감 시간이 지나도 연결이 남음");
                Assert.Less(sw.ElapsedMilliseconds, 8000);
            }
            // 줄바꿈 없이 상한을 넘으면 더 읽지 않고 바로 거절한다
            using (var big = new TcpClient())
            {
                big.Connect(IPAddress.Loopback, port);
                big.ReceiveTimeout = 3000;
                var stream = big.GetStream();
                byte[] bytes = Encoding.UTF8.GetBytes(new string('a', PerfRemoteCommand.MaxLineLength + 10));
                stream.Write(bytes, 0, bytes.Length);
                using (var reader = new StreamReader(stream, Encoding.UTF8)) StringAssert.Contains("line longer", reader.ReadLine());
            }
        }

        [Test]
        public void Pending_FirstReplyWins()
        {
            // 시간 초과로 답이 정해진 요청은 Pump가 건너뛰고(IsCompleted), 늦은 처리의 Complete는 아무것도 하지 않는다
            var p = new PerfRemoteServer.Pending { Line = "status" };
            Assert.IsFalse(p.IsCompleted);
            Assert.IsTrue(p.Complete("timeout"));
            Assert.IsFalse(p.Complete("late"), "먼저 정해진 답만");
            Assert.AreEqual("timeout", p.Reply);
            Assert.IsTrue(p.IsCompleted);
        }

        [Test]
        public void ErrorJson_EscapesQuotesAndControls()
        {
            Assert.AreEqual("{\"ok\":false,\"cmd\":\"x\",\"error\":\"a\\\"b\\\\c d\"}", PerfRemote.ErrorJson("x", "a\"b\\c\nd"));
        }

        [Test]
        public void SessionWithoutRemote_HasNoSocket()
        {
            // 에디터에서는 설정이 켜져 있어도 열지 않는다
            var runtime = PerfSession.StartForTest(m_Settings, m_Dir);
            Assert.IsNull(runtime.Remote);
        }

        // ---- 소켓 왕복 ----

        [Test]
        public void Status_WithToken_ReturnsSession_AndWithoutToken_IsRejected()
        {
            var runtime = StartRemote();
            var remote = runtime.Remote;

            string reply = Send(runtime, "status token=" + remote.Token);
            StringAssert.Contains("\"ok\":true", reply);
            StringAssert.Contains("\"session\":\"" + Path.GetFileName(runtime.SessionDir) + "\"", reply);
            StringAssert.Contains("\"pid\":" + remote.Pid, reply);

            StringAssert.Contains("unauthorized", Send(runtime, "status"));
            StringAssert.Contains("unauthorized", Send(runtime, "status token=" + new string('0', remote.Token.Length)));
            StringAssert.Contains("unknown command", Send(runtime, "drop name=x token=" + remote.Token));
        }

        [Test]
        public void LogcatFields_CarryTokenPidAndSession()
        {
            var runtime = StartRemote();
            string fields = runtime.Remote.LogcatFields;
            StringAssert.Contains("\"token\":\"" + runtime.Remote.Token + "\"", fields);
            StringAssert.Contains("\"session\":\"" + Path.GetFileName(runtime.SessionDir) + "\"", fields);
            Assert.AreEqual(32, runtime.Remote.Token.Length);
        }

        [Test]
        public void Mark_IsRecorded()
        {
            var runtime = StartRemote();
            StringAssert.Contains("\"ok\":true", Send(runtime, "mark name=boss_start token=" + runtime.Remote.Token));
            PerfSession.StopForTest();
            StringAssert.Contains("\"text\":\"boss_start\"", File.ReadAllText(Path.Combine(runtime.SessionDir, SessionSchema.EventsFile)));
        }

        [Test]
        public void Save_RepliesAfterFileIsWritten()
        {
            var runtime = StartRemote();
            string reply = Send(runtime, "save memo=lag_1 token=" + runtime.Remote.Token);
            StringAssert.Contains("\"ok\":true", reply);
            StringAssert.Contains("\"file\":\"manual/0001.ndjson\"", reply);
            StringAssert.DoesNotContain("screenshotFile", reply, "스크린샷 꺼짐");
            StringAssert.Contains("\"screenshot\":\"disabled\"", reply, "찍지 않은 이유도 답에");
            string file = Path.Combine(runtime.SessionDir, "manual", "0001.ndjson");
            Assert.IsTrue(File.Exists(file), "답이 오면 파일이 있다");
            StringAssert.Contains("\"screenshot\":\"disabled\"", File.ReadAllLines(file)[0], "메타에 스크린샷 상태");

            StringAssert.Contains("\"file\":\"manual/0002.ndjson\"", Send(runtime, "save token=" + runtime.Remote.Token), "번호가 이어짐");
        }

        [Test]
        public void Census_RepliesAfterFileIsWritten()
        {
            var runtime = StartRemote();
            string reply = Send(runtime, "census label=lobby token=" + runtime.Remote.Token);
            StringAssert.Contains("\"ok\":true", reply);
            StringAssert.Contains("\"label\":\"lobby\"", reply);
            StringAssert.Contains("\"file\":\"census/0001.json\"", reply);
            Assert.IsTrue(File.Exists(Path.Combine(runtime.SessionDir, "census", "0001.json")));
        }

        [Test]
        public void Save_WhileSlotBusy_IsRejected()
        {
            var runtime = StartRemote();
            // 쓰기 중인 칸을 흉내 낸다 (게임 쪽 SaveNow가 넘긴 뒤 쓰기 스레드가 아직 돌려주지 않은 상태)
            Assert.IsTrue(runtime.Recorder.ManualSlot.TryRent());
            try
            {
                StringAssert.Contains("busy", Send(runtime, "save token=" + runtime.Remote.Token));
            }
            finally
            {
                runtime.Recorder.ManualSlot.Release();
            }
        }

        [Test]
        public void PortInUse_RecordsWithoutRemote()
        {
            var blocker = new TcpListener(IPAddress.Loopback, 0);
            blocker.Start();
            try
            {
                int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
                LogAssert.Expect(LogType.Warning, new Regex(@"\[HBPerf\] Remote commands not started"));
                var runtime = PerfSession.StartWithRemoteForTest(m_Settings, m_Dir, port);
                Assert.IsNull(runtime.Remote);
                runtime.TickForTest(0);
                Assert.IsFalse(runtime.IsShutdown, "녹화는 그대로");
            }
            finally
            {
                blocker.Stop();
            }
        }

        [Test]
        public void Stop_AnswersWaitingClient()
        {
            var runtime = StartRemote();
            string token = runtime.Remote.Token;
            int port = runtime.Remote.Port;
            string reply = null;
            // 메인 스레드가 Tick하지 않는 동안 붙어 있는 연결 → 세션 종료가 답을 채운다
            var t = new Thread(() => reply = SendRaw(port, "status token=" + token));
            t.Start();
            Thread.Sleep(200);
            PerfSession.StopForTest();
            Assert.IsTrue(t.Join(5000));
            StringAssert.Contains("session stopped", reply);
        }

        // ---- 도우미 ----

        private PerfSessionRuntime StartRemote()
        {
            var runtime = PerfSession.StartWithRemoteForTest(m_Settings, m_Dir);
            Assert.IsNotNull(runtime.Remote);
            for (int i = 0; i < 30; i++) runtime.TickForTest(i * 16.0);
            return runtime;
        }

        /// <summary>다른 스레드에서 보내고, 답이 올 때까지 메인 스레드에서 Remote.Tick을 돌린다.</summary>
        private static string Send(PerfSessionRuntime runtime, string line)
        {
            string reply = null;
            int port = runtime.Remote.Port;
            var t = new Thread(() => reply = SendRaw(port, line));
            t.Start();
            var sw = Stopwatch.StartNew();
            while (t.IsAlive && sw.ElapsedMilliseconds < 15000)
            {
                runtime.Remote.Tick();
                Thread.Sleep(5);
            }
            Assert.IsTrue(t.Join(1000), "답이 오지 않음: " + line);
            return reply;
        }

        private static string SendRaw(int port, string line)
        {
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 20000;
                var stream = client.GetStream();
                byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
                stream.Write(bytes, 0, bytes.Length);
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadLine();
            }
        }
    }
}
