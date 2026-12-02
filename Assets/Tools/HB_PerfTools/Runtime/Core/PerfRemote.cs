using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Unity.Profiling.Memory;
using UnityEngine;

namespace HB.Perf
{
    /// <summary>
    /// 원격 명령 한 줄: <c>이름 [키=값 ...]</c>. 예: <c>save memo=boss_lag</c>, <c>census label=lobby</c>.
    /// 값은 영문 · 숫자 · <c>_ - .</c>만 받고, 처음 · 끝 글자는 <c>.</c>일 수 없다 (공백 · 경로 구분자 없음).
    /// </summary>
    internal sealed class PerfRemoteCommand
    {
        public const int MaxLineLength = 512;
        public const int MaxValueLength = 64;

        public static readonly string[] Names = { "status", "save", "census", "mark", "snapshot" };

        public string Name { get; private set; }
        public Dictionary<string, string> Args { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public string Get(string key, string fallback = null) => Args.TryGetValue(key, out string v) ? v : fallback;

        public static bool TryParse(string line, out PerfRemoteCommand command, out string error)
        {
            command = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                error = "empty command";
                return false;
            }
            if (line.Length > MaxLineLength)
            {
                error = $"line longer than {MaxLineLength}";
                return false;
            }

            string[] tokens = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            string name = tokens[0].ToLowerInvariant();
            if (Array.IndexOf(Names, name) < 0)
            {
                error = $"unknown command '{tokens[0]}'";
                return false;
            }

            var result = new PerfRemoteCommand { Name = name };
            for (int i = 1; i < tokens.Length; i++)
            {
                string token = tokens[i];
                int eq = token.IndexOf('=');
                if (eq <= 0 || eq == token.Length - 1)
                {
                    error = $"expected key=value, got '{token}'";
                    return false;
                }
                string key = token.Substring(0, eq).ToLowerInvariant();
                string value = token.Substring(eq + 1);
                if (!IsSafeValue(key) || !IsSafeValue(value))
                {
                    error = $"'{token}': only A-Z a-z 0-9 _ - . allowed (not first or last '.'), up to {MaxValueLength} chars";
                    return false;
                }
                result.Args[key] = value;
            }

            command = result;
            error = null;
            return true;
        }

        internal static bool IsSafeValue(string s)
        {
            if (s.Length == 0 || s.Length > MaxValueLength) return false;
            if (s[0] == '.' || s[s.Length - 1] == '.') return false;
            foreach (char c in s)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 127.0.0.1에만 바인딩하는 한 줄 명령 서버. PC는 <c>adb forward tcp:P tcp:P</c>로 붙는다.
    /// 연결 하나에 명령 한 줄 · 답 한 줄이다. 연결마다 스레드를 따로 쓰고 동시 연결은 <see cref="MaxClients"/>개까지라,
    /// 한 연결이 붙잡고 있어도 다른 연결은 막히지 않는다.
    /// 받은 줄은 큐에 넣고, 메인 스레드가 <see cref="Pump"/>에서 처리해 답을 채운다. 인증(토큰 검사)은 handler가 한다.
    /// </summary>
    internal sealed class PerfRemoteServer : IDisposable
    {
        internal sealed class Pending
        {
            public string Line;
            public string Reply;
            // Dispose하지 않는다 — 시간 초과 뒤에도 다른 스레드의 Complete가 Set할 수 있다 (명령 하나에 하나, GC가 거둠)
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            private int m_Completed;

            /// <summary>답이 정해졌는가 (처리 · 시간 초과 · 종료 중 먼저 온 것). 정해진 요청은 메인 스레드가 실행하지 않는다.</summary>
            public bool IsCompleted => Volatile.Read(ref m_Completed) != 0;

            /// <summary>먼저 온 답만 남긴다. 받았으면 true.</summary>
            public bool Complete(string reply)
            {
                if (Interlocked.Exchange(ref m_Completed, 1) != 0) return false;
                Reply = reply;
                Done.Set();
                return true;
            }
        }

        public const int MaxClients = 4;
        /// <summary>메인 스레드 답 대기 상한. 메모리 스냅샷 대기(<see cref="PerfRemote.SnapshotTimeoutMs"/>)보다 길게.</summary>
        private static readonly TimeSpan s_ReplyTimeout = TimeSpan.FromSeconds(300);
        /// <summary>연결한 뒤 명령 한 줄 전체가 와야 하는 시간 (조금씩 보내며 칸을 붙잡지 못하게)</summary>
        private const int ClientReadTimeoutMs = 5000;
        /// <summary>종료 때 답을 받은 연결이 쓰고 닫기를 기다리는 상한 (메인 스레드가 기다림)</summary>
        private const int CloseGraceMs = 500;

        private readonly TcpListener m_Listener;
        private readonly ConcurrentQueue<Pending> m_Queue = new ConcurrentQueue<Pending>();
        private readonly HashSet<Pending> m_Outstanding = new HashSet<Pending>();
        private readonly HashSet<TcpClient> m_Clients = new HashSet<TcpClient>();
        private readonly object m_Lock = new object();
        private readonly Thread m_Thread;
        private volatile bool m_Stopping;

        public int Port { get; }

        /// <param name="port">0이면 빈 포트를 고른다 (시험용).</param>
        public PerfRemoteServer(int port)
        {
            m_Listener = new TcpListener(IPAddress.Loopback, port);
            m_Listener.Start();
            Port = ((IPEndPoint)m_Listener.LocalEndpoint).Port;
            m_Thread = new Thread(AcceptLoop) { IsBackground = true, Name = "HBPerf.RemoteAccept" };
            m_Thread.Start();
        }

        /// <summary>메인 스레드에서 매 프레임 부른다. handler는 명령 줄과 답을 채울 콜백을 받는다 (나중에 불러도 된다).</summary>
        public void Pump(Action<string, Action<string>> handler)
        {
            while (m_Queue.TryDequeue(out Pending p))
            {
                // 이미 답이 정해진 요청(시간 초과 · 종료)은 실행하지 않는다 — PC는 실패로 받았다
                if (p.IsCompleted) continue;
                try
                {
                    handler(p.Line, reply => p.Complete(reply));
                }
                catch (Exception e)
                {
                    p.Complete(PerfRemote.ErrorJson(null, e.GetType().Name + ": " + e.Message));
                }
            }
        }

        private void AcceptLoop()
        {
            while (!m_Stopping)
            {
                TcpClient client;
                try
                {
                    client = m_Listener.AcceptTcpClient();
                }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }

                lock (m_Lock)
                {
                    if (m_Stopping || m_Clients.Count >= MaxClients)
                    {
                        client.Close();
                        continue;
                    }
                    m_Clients.Add(client);
                }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "HBPerf.RemoteClient" }.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                string line = ReadLimitedLine(client, stream);
                if (line == null) return;

                string reply;
                if (line.Length > PerfRemoteCommand.MaxLineLength)
                {
                    reply = PerfRemote.ErrorJson(null, $"line longer than {PerfRemoteCommand.MaxLineLength}");
                }
                else
                {
                    var pending = new Pending { Line = line };
                    lock (m_Lock)
                    {
                        if (m_Stopping) pending.Complete(PerfRemote.ErrorJson(null, "session stopped"));
                        else m_Outstanding.Add(pending);
                    }
                    if (!pending.IsCompleted) m_Queue.Enqueue(pending);
                    if (!pending.Done.Wait(s_ReplyTimeout)) pending.Complete(PerfRemote.ErrorJson(null, "timeout waiting for main thread"));
                    // 시간 초과와 처리가 겹쳐도 먼저 정해진 답 하나만 쓴다
                    pending.Done.Wait();
                    reply = pending.Reply;
                    lock (m_Lock) m_Outstanding.Remove(pending);
                }
                byte[] bytes = new UTF8Encoding(false).GetBytes(reply + "\n");
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                lock (m_Lock) m_Clients.Remove(client);
                client.Close();
            }
        }

        /// <summary>
        /// 한 줄(UTF-8)을 읽는다. 연결 뒤 <see cref="ClientReadTimeoutMs"/> 안에 줄이 끝나야 한다 (넘으면 IOException으로 끊김).
        /// 상한을 넘으면 더 읽지 않고 상한+1 길이로 돌려줘 호출부가 거절하게 한다. 아무것도 못 읽고 연결이 끝나면 null.
        /// </summary>
        private static string ReadLimitedLine(TcpClient client, Stream stream)
        {
            var bytes = new List<byte>(128);
            bool any = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                long left = ClientReadTimeoutMs - clock.ElapsedMilliseconds;
                if (left <= 0) throw new IOException("line not received in time");
                client.ReceiveTimeout = (int)left;
                int b = stream.ReadByte();
                if (b < 0)
                {
                    if (!any) return null;
                    break;
                }
                any = true;
                if (b == '\n') break;
                if (b == '\r') continue;
                bytes.Add((byte)b);
                if (bytes.Count > PerfRemoteCommand.MaxLineLength) break;
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public void Dispose()
        {
            List<Pending> pending;
            lock (m_Lock)
            {
                if (m_Stopping) return;
                m_Stopping = true;
                pending = new List<Pending>(m_Outstanding);
            }
            m_Listener.Stop();
            // 큐에 있든 메인 스레드가 이미 꺼냈든(저장 · 스냅샷 대기 중) 모두 채워 소켓 스레드를 풀어 준다
            foreach (Pending p in pending) p.Complete(PerfRemote.ErrorJson(null, "session stopped"));
            // 답을 받은 연결은 스스로 쓰고 닫는다. 바로 닫으면 그 답이 나가기 전에 끊기므로 잠깐 기다린 뒤 남은 것(읽는 중인 연결)만 닫는다
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < CloseGraceMs)
            {
                lock (m_Lock)
                {
                    if (m_Clients.Count == 0) break;
                }
                Thread.Sleep(5);
            }
            List<TcpClient> clients;
            lock (m_Lock) clients = new List<TcpClient>(m_Clients);
            foreach (TcpClient c in clients) c.Close();
            m_Thread.Join(1000);
        }
    }

    /// <summary>Android logcat 한 줄 (liblog, JNI 없이 아무 스레드에서나). 다른 플랫폼에서는 아무것도 하지 않는다.</summary>
    internal static class PerfLogcat
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private const int AndroidLogInfo = 4;

        [DllImport("log", CharSet = CharSet.Ansi)]
        private static extern int __android_log_write(int prio, string tag, string text);

        public static void Info(string tag, string text)
        {
            try { __android_log_write(AndroidLogInfo, tag, text); }
            catch (Exception) { }
        }
#else
        public static void Info(string tag, string text) { }
#endif
    }

    /// <summary>
    /// 원격 명령 (메인 스레드). 세션마다 하나, 설정 RemoteCommands가 허락하는 플레이어 빌드에서만 만든다.
    /// <list type="bullet">
    /// <item>명령에는 <c>token=&lt;토큰&gt;</c>이 있어야 한다. 토큰은 세션 시작 때 만들고 logcat 요약 줄(태그 HBPerf)에만 싣는다 —
    /// Android에서 127.0.0.1은 같은 기기의 다른 앱도 붙을 수 있지만, 다른 앱은 남의 logcat을 읽지 못한다.</item>
    /// <item>save · census는 쓰기 스레드가 파일을 다 쓴 뒤(save는 스크린샷까지) 답한다. 쓰기 스레드 알림은 잠금 아래 결과만 적고,
    /// 답은 <see cref="Tick"/>(메인 스레드)에서 보낸다. m_Ops를 바꾸는 것은 메인 스레드뿐이고 늘 m_Lock 아래서 한다 (알림은 잠금 아래 읽기만).</item>
    /// </list>
    /// </summary>
    internal sealed class PerfRemote : IDisposable
    {
        public const string LogcatTag = "HBPerf";
        /// <summary>save · census 파일 쓰기를 기다리는 상한 (ms, 활성 시간 아님)</summary>
        public const double WriteTimeoutMs = 60000;
        /// <summary>save 파일을 다 쓴 뒤 스크린샷을 더 기다리는 상한 (ms)</summary>
        public const double ScreenshotWaitMs = 5000;
        /// <summary>메모리 스냅샷 콜백 대기 상한 (ms). 서버 답 대기(300초)보다 짧게.</summary>
        public const double SnapshotTimeoutMs = 240000;
        /// <summary>토큰이 틀린 명령은 세션마다 처음 이만큼만 이벤트로 남기고, 그 뒤는 개수만 묶어 남긴다</summary>
        public const int UnauthorizedEventsLogged = 3;
        private const double UnauthorizedReportIntervalMs = 10000;

        private enum OpKind
        {
            Save,
            Census,
            Snapshot
        }

        private sealed class Op
        {
            public OpKind Kind;
            public int Id;
            public string Label;
            public Action<string> Reply;
            public double StartedRaw;
            public bool ShotExpected;
            /// <summary>SaveNow가 정한 스크린샷 상태 (scheduled · disabled · skipped(…), 예약 콜백이 없으면 null)</summary>
            public string ShotState;
            // 아래는 쓰기 스레드 · 콜백이 m_Lock 아래 채운다
            public string FileResult;
            public double FileDoneRaw;
            public string ShotResult;
        }

        private readonly PerfSessionRuntime m_Session;
        private readonly PerfRemoteServer m_Server;
        private readonly Action<string, Action<string>> m_Handler;
        private readonly string m_Token;
        private readonly int m_Pid;
        private readonly object m_Lock = new object();
        private readonly List<Op> m_Ops = new List<Op>();
        private int m_SnapshotSeq;
        // 콜백이 올 때까지 (시간 초과로 답한 뒤에도) 켜 둔다 — 스냅샷이 겹치지 않게
        private bool m_SnapshotBusy;
        private bool m_Disposed;
        private int m_Unauthorized;
        private int m_UnauthorizedReported;
        private double m_UnauthorizedReportedRaw;

        /// <summary>소켓을 연다 (실패할 수 있는 것을 먼저 만들고 소켓은 마지막에). 포트를 쓰고 있으면 SocketException.</summary>
        public PerfRemote(PerfSessionRuntime session, int port)
        {
            m_Session = session;
            m_Handler = HandleCommand;
            m_Token = NewToken();
            m_Pid = CurrentPid();
            m_Server = new PerfRemoteServer(port);
        }

        public int Port => m_Server.Port;
        internal string Token => m_Token;
        internal int Pid => m_Pid;

        /// <summary>logcat 요약 줄 앞에 붙는 필드 (중괄호 없이). 쓰기 스레드가 읽는다.</summary>
        internal string LogcatFields =>
            "\"token\":\"" + m_Token + "\",\"pid\":" + m_Pid.ToString(CultureInfo.InvariantCulture) + ",\"session\":\"" + Path.GetFileName(m_Session.SessionDir) + "\"";

        /// <summary>원격을 열지 않을 까닭 (열면 null). 토큰을 logcat으로만 내보내므로 Android 플레이어에서만 연다.</summary>
        public static string StatusFor(HBPerfSettings settings, bool isEditor, bool developmentBuild, bool android)
        {
            if (settings.RemoteCommands == RemoteCommandMode.Off) return "disabled (settings)";
            if (isEditor) return "disabled (editor)";
            if (!android) return "disabled (not Android)";
            if (settings.RemoteCommands == RemoteCommandMode.DevelopmentBuildsOnly && !developmentBuild) return "disabled (not a development build)";
            if (settings.RemotePort < 1 || settings.RemotePort > 65535) return "disabled (RemotePort out of range)";
            return null;
        }

        // ---- 메인 스레드 ----

        /// <summary>프레임마다 (일시정지 중 포함). 받은 명령을 처리하고, 끝난 저장 · 조사 · 스냅샷에 답한다.</summary>
        public void Tick()
        {
            if (m_Disposed) return;
            m_Server.Pump(m_Handler);
            ReportUnauthorized();
            if (m_Ops.Count == 0) return;

            double now = m_Session.Clock.RawNow();
            for (int i = m_Ops.Count - 1; i >= 0; i--)
            {
                Op op = m_Ops[i];
                string file, shot;
                double fileDone;
                lock (m_Lock)
                {
                    file = op.FileResult;
                    shot = op.ShotResult;
                    fileDone = op.FileDoneRaw;
                }

                string reply = null;
                bool ok = false;
                switch (op.Kind)
                {
                    case OpKind.Save:
                        if (file == null)
                        {
                            if (now - op.StartedRaw > WriteTimeoutMs) reply = ErrorJson("save", "timeout waiting for writer");
                        }
                        else if (file != "written") reply = ErrorJson("save", "manual save " + file);
                        else if (!op.ShotExpected || shot != null || now - fileDone > ScreenshotWaitMs)
                        {
                            reply = SaveReply(op.Id, op.Label, op.ShotExpected ? shot ?? "timeout" : op.ShotState);
                            ok = true;
                        }
                        break;
                    case OpKind.Census:
                        if (file == null)
                        {
                            if (now - op.StartedRaw > WriteTimeoutMs) reply = ErrorJson("census", "timeout waiting for writer");
                        }
                        else if (file != "written") reply = ErrorJson("census", "census " + file);
                        else
                        {
                            reply = FileReply("census", op.Id, op.Label, SessionSchema.CensusFolder + "/" + SessionSchema.CensusFileName(op.Id));
                            ok = true;
                        }
                        break;
                    case OpKind.Snapshot:
                        if (file == null)
                        {
                            if (now - op.StartedRaw > SnapshotTimeoutMs)
                                reply = ErrorJson("snapshot", $"snapshot did not finish in {SnapshotTimeoutMs / 1000:0} s (still busy until it ends)");
                        }
                        else if (file == "written")
                        {
                            reply = FileReply("snapshot", op.Id, null, SnapshotRelativePath(op.Id));
                            ok = true;
                        }
                        else reply = ErrorJson("snapshot", file);
                        break;
                }
                if (reply == null) continue;

                lock (m_Lock) m_Ops.RemoveAt(i);
                m_Session.Recorder.AddEvent(PerfEventKind.Remote, KindName(op.Kind), ok ? "ok" : "error", op.Id);
                op.Reply(reply);
            }
        }

        private void HandleCommand(string line, Action<string> reply)
        {
            if (!PerfRemoteCommand.TryParse(line, out PerfRemoteCommand cmd, out string error))
            {
                reply(ErrorJson(null, error));
                return;
            }
            if (!TokenEquals(cmd.Get("token"), m_Token))
            {
                // 같은 기기의 다른 앱이 되풀이해도 기록이 불어나지 않게 처음 몇 건만, 나머지는 ReportUnauthorized가 개수로
                if (++m_Unauthorized <= UnauthorizedEventsLogged)
                {
                    m_UnauthorizedReported = m_Unauthorized;
                    m_Session.Recorder.AddEvent(PerfEventKind.Remote, cmd.Name, "unauthorized");
                }
                reply(ErrorJson(cmd.Name, "unauthorized: token missing or wrong (read it from logcat tag " + LogcatTag + ")"));
                return;
            }

            switch (cmd.Name)
            {
                case "status":
                    reply(Status());
                    return;
                case "mark":
                {
                    string name = cmd.Get("name");
                    if (name == null)
                    {
                        reply(ErrorJson(cmd.Name, "usage: mark name=<name>"));
                        return;
                    }
                    m_Session.Backend.Mark(name);
                    reply(OkJson(cmd.Name).Append(",\"name\":\"").Append(name).Append("\"}").ToString());
                    return;
                }
                case "save":
                    StartSave(cmd.Get("memo", "remote"), reply);
                    return;
                case "census":
                    StartCensus(cmd.Get("label", "remote"), reply);
                    return;
                case "snapshot":
                    StartSnapshot(reply);
                    return;
            }
        }

        private void StartSave(string memo, Action<string> reply)
        {
            var recorder = m_Session.Recorder;
            // 쓰기 스레드 알림이 SaveNow 안에서 넘긴 뒤 바로 올 수 있으므로 번호를 미리 알고 먼저 등록한다
            var op = new Op { Kind = OpKind.Save, Id = recorder.LastManualRequestId + 1, Label = memo, Reply = reply, StartedRaw = m_Session.Clock.RawNow() };
            lock (m_Lock) m_Ops.Add(op);
            if (!recorder.SaveNow(memo, op.StartedRaw))
            {
                lock (m_Lock) m_Ops.Remove(op);
                reply(ErrorJson("save", recorder.Closed ? "session closed" : "busy: previous manual save is still being written"));
                return;
            }
            op.ShotState = recorder.LastManualScreenshot;
            op.ShotExpected = op.ShotState == PerfScreenshot.StateScheduled;
        }

        /// <summary>기록하지 않은 인증 실패를 10초에 한 번 개수로 남긴다.</summary>
        private void ReportUnauthorized()
        {
            if (m_Unauthorized == m_UnauthorizedReported) return;
            double now = m_Session.Clock.RawNow();
            if (now - m_UnauthorizedReportedRaw < UnauthorizedReportIntervalMs) return;
            m_Session.Recorder.AddEvent(PerfEventKind.Remote, "unauthorized", "count", m_Unauthorized - m_UnauthorizedReported);
            m_UnauthorizedReported = m_Unauthorized;
            m_UnauthorizedReportedRaw = now;
        }

        private void StartCensus(string label, Action<string> reply)
        {
            var census = m_Session.Census;
            var op = new Op { Kind = OpKind.Census, Id = census.Count + 1, Label = label, Reply = reply, StartedRaw = m_Session.Clock.RawNow() };
            lock (m_Lock) m_Ops.Add(op);
            if (!census.Run(label, PerfCensus.TriggerManual))
            {
                lock (m_Lock) m_Ops.Remove(op);
                reply(ErrorJson("census", "busy or failed (see events census / census_skipped_busy)"));
            }
        }

        private void StartSnapshot(Action<string> reply)
        {
            if (m_SnapshotBusy)
            {
                reply(ErrorJson("snapshot", "busy: another memory snapshot in progress"));
                return;
            }
            int id = ++m_SnapshotSeq;
            var op = new Op { Kind = OpKind.Snapshot, Id = id, Reply = reply, StartedRaw = m_Session.Clock.RawNow() };
            string path = Path.Combine(m_Session.SessionDir, SnapshotRelativePath(id));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                m_SnapshotBusy = true;
                lock (m_Lock) m_Ops.Add(op);
                // 콜백은 메인 스레드에서 온다. 늦게 온 콜백(시간 초과로 이미 답함 · 세션이 끝남)은 결과만 적고 버려진다.
                // 캡처 정지가 요청 프레임 뒤에 올 수 있어 끝난 프레임에도 녹화기 비용 표식을 단다
                MemoryProfiler.TakeSnapshot(path, (p, ok) =>
                {
                    lock (m_Lock) op.FileResult = ok ? "written" : "failed";
                    m_SnapshotBusy = false;
                    if (!m_Disposed) m_Session.Recorder.AddPendingFlags(PerfFrameFlags.SelfCostSnapshot);
                });
                m_Session.Recorder.AddPendingFlags(PerfFrameFlags.SelfCostSnapshot);
            }
            catch (Exception e)
            {
                m_SnapshotBusy = false;
                lock (m_Lock) m_Ops.Remove(op);
                reply(ErrorJson("snapshot", e.GetType().Name + ": " + e.Message));
            }
        }

        // ---- 쓰기 스레드 · 스크린샷 알림 (아무 스레드) ----

        internal void OnManualSaveWritten(int requestId, string result) => SetResult(OpKind.Save, requestId, result, false);

        internal void OnManualScreenshot(int requestId, string result) => SetResult(OpKind.Save, requestId, result, true);

        internal void OnCensusWritten(int seq, string result) => SetResult(OpKind.Census, seq, result, false);

        private void SetResult(OpKind kind, int id, string result, bool shot)
        {
            double now = m_Session.Clock.RawNow();
            lock (m_Lock)
            {
                foreach (Op op in m_Ops)
                {
                    if (op.Kind != kind || op.Id != id) continue;
                    if (shot)
                    {
                        if (op.ShotResult == null) op.ShotResult = result;
                    }
                    else if (op.FileResult == null)
                    {
                        op.FileResult = result;
                        op.FileDoneRaw = now;
                    }
                    return;
                }
            }
        }

        // ---- 답 ----

        private string Status()
        {
            var recorder = m_Session.Recorder;
            var j = new PerfJsonWriter(1024);
            j.BeginObject()
                .Field("ok", true);
            j.Field("cmd", "status");
            j.Field("app", Application.identifier);
            j.Field("appVersion", Application.version);
            j.Field("unity", Application.unityVersion);
            j.Field("packageVersion", PerfSession.PackageVersion);
            j.Field("device", SystemInfo.deviceModel);
            j.Field("pid", m_Pid);
            j.Field("port", Port);
            j.Field("session", Path.GetFileName(m_Session.SessionDir));
            j.Field("dir", m_Session.SessionDir.Replace('\\', '/'));
            j.Field("unauthorized", m_Unauthorized);
            j.Field("frames", recorder.FrameCount)
                .Field("hitches", recorder.HitchTotal)
                .Field("censusCount", m_Session.Census.Count)
                .Field("manualSaves", recorder.LastManualRequestId)
                .Field("paused", recorder.Paused)
                .Field("snapshotBusy", m_SnapshotBusy)
                .Field("pendingOps", m_Ops.Count)
                .EndObject();
            return j.ToString();
        }

        private string SaveReply(int id, string memo, string screenshot)
        {
            string file = SessionSchema.ManualFolder + "/" + id.ToString("D4") + ".ndjson";
            var sb = OkJson("save");
            sb.Append(",\"id\":").Append(id.ToString(CultureInfo.InvariantCulture))
                .Append(",\"memo\":\"").Append(memo).Append('"')
                .Append(",\"file\":\"").Append(file).Append('"');
            if (screenshot != null)
            {
                sb.Append(",\"screenshot\":\"").Append(screenshot).Append('"');
                if (screenshot == "written")
                    sb.Append(",\"screenshotFile\":\"").Append(SessionSchema.ManualFolder).Append('/').Append(id.ToString("D4")).Append(SessionSchema.ScreenshotExtension).Append('"');
            }
            AppendSessionTail(sb);
            return sb.ToString();
        }

        private string FileReply(string cmd, int id, string label, string file)
        {
            var sb = OkJson(cmd);
            sb.Append(",\"id\":").Append(id.ToString(CultureInfo.InvariantCulture));
            if (label != null) sb.Append(",\"label\":\"").Append(label).Append('"');
            sb.Append(",\"file\":\"").Append(file).Append('"');
            AppendSessionTail(sb);
            return sb.ToString();
        }

        private void AppendSessionTail(StringBuilder sb)
        {
            // 세션 경로는 앱이 만든 것이라 따옴표 · 역슬래시가 없지만, PC는 그래도 이름 형식을 검사한다
            sb.Append(",\"session\":\"").Append(Path.GetFileName(m_Session.SessionDir)).Append('"')
                .Append(",\"dir\":\"").Append(m_Session.SessionDir.Replace('\\', '/')).Append("\"}");
        }

        private static StringBuilder OkJson(string cmd) => new StringBuilder(256).Append("{\"ok\":true,\"cmd\":\"").Append(cmd).Append('"');

        /// <summary>오류 답 (cmd가 null이면 생략). 메시지의 따옴표 · 역슬래시 · 제어 문자는 바꾼다.</summary>
        internal static string ErrorJson(string cmd, string message)
        {
            var sb = new StringBuilder(128).Append("{\"ok\":false");
            if (cmd != null) sb.Append(",\"cmd\":\"").Append(cmd).Append('"');
            sb.Append(",\"error\":\"");
            foreach (char c in message ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append(' ');
                else sb.Append(c);
            }
            return sb.Append("\"}").ToString();
        }

        internal static string SnapshotRelativePath(int id) =>
            SessionSchema.MemorySnapshotFolder + "/" + id.ToString("D4") + SessionSchema.MemorySnapshotExtension;

        private static string KindName(OpKind kind) => kind == OpKind.Save ? "save" : kind == OpKind.Census ? "census" : "snapshot";

        private static string NewToken()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(32);
            foreach (byte b in bytes) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static int CurrentPid()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var process = new AndroidJavaClass("android.os.Process")) return process.CallStatic<int>("myPid");
            }
            catch (Exception)
            {
                return 0;
            }
#else
            return System.Diagnostics.Process.GetCurrentProcess().Id;
#endif
        }

        /// <summary>길이가 다르면 바로 false, 같으면 끝까지 비교한다 (응답 시간으로 토큰을 한 글자씩 맞히지 못하게).</summary>
        internal static bool TokenEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        /// <summary>소켓을 닫는다. 기다리던 명령은 "session stopped"로 답한다 (멱등, 메인 스레드).</summary>
        public void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            m_Server.Dispose();
            lock (m_Lock) m_Ops.Clear();
        }
    }
}
