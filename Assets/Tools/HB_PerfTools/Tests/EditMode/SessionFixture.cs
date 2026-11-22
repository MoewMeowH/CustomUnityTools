using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace HB.Perf.Tests
{
    /// <summary>뷰어 · 내보내기 시험용 세션 폴더를 쓰기 스레드와 같은 형식으로 직접 만든다.</summary>
    internal sealed class SessionFixture
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly StringBuilder m_Summary = new StringBuilder();
        private readonly StringBuilder m_Events = new StringBuilder();
        private long m_Seq;

        public readonly string Dir;
        public readonly string Name;

        public SessionFixture(string root, string name)
        {
            Name = name;
            Dir = Path.Combine(root, name);
            Directory.CreateDirectory(Dir);
        }

        /// <summary>쓰기 스레드처럼 " · \ · 제어 문자 · U+2028 · U+2029만 이스케이프 (&lt; &gt; &amp;는 그대로 — 파일에는 원문이 들어간다).</summary>
        public static string Q(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append('\\').Append('"');
                else if (c == '\\') sb.Append('\\').Append('\\');
                else if (c == '\n') sb.Append('\\').Append('n');
                else if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029) sb.Append('\\').Append('u').Append(((int)c).ToString("x4", Inv));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        private static string N(double v) => v.ToString("0.###", Inv);

        public void Header(string appId = "com.test.app", bool cleanExit = true, string extra = "")
        {
            string json = "{\"schemaVersion\":1,\"packageVersion\":\"0.1.0\",\"sessionId\":" + Q(Name) + ",\"startedAtUtc\":\"2026-11-22T00:00:00Z\"," +
                          "\"unityVersion\":\"6000.3.0f1\",\"appId\":" + Q(appId) + ",\"appVersion\":\"1.0\",\"platform\":\"Android\",\"isEditor\":false,\"developmentBuild\":false," +
                          "\"device\":{\"model\":\"Test|Phone\",\"os\":\"Android 14\",\"apiLevel\":34,\"graphicsApi\":\"Vulkan\",\"graphicsDevice\":\"Mali\",\"screenWidth\":1080,\"screenHeight\":2400,\"uvStartsAtTop\":true}," +
                          "\"counters\":[{\"id\":\"CpuMain\",\"category\":\"Internal\",\"name\":\"CPU Main Thread Frame Time\",\"unit\":\"ns\",\"valid\":true},{\"id\":\"Gpu\",\"category\":\"Render\",\"name\":\"GPU Frame Time\",\"unit\":\"ns\",\"valid\":false}]," +
                          "\"features\":{\"androidTrace\":\"enabled\",\"screenshot\":\"enabled\",\"asyncGpuReadback\":true}" + extra +
                          (cleanExit ? ",\"endedAtUtc\":\"2026-11-22T00:10:00Z\",\"frames\":600,\"hitches\":1,\"dropTotals\":{\"mark\":5}" : "") +
                          ",\"cleanExit\":" + (cleanExit ? "true" : "false") + "}";
            File.WriteAllText(Path.Combine(Dir, SessionSchema.HeaderFile), json, new UTF8Encoding(false));
        }

        public void Second(double endRaw, int n = 60, float avg = 16.7f, float max = 20f, string dropped = "{}", bool paused = false, int hitchN = 0, int gpuValidN = 0)
        {
            m_Summary.Append("{\"t\":").Append(N((endRaw - 1000) / 1000)).Append(",\"endRaw\":").Append(N(endRaw)).Append(",\"n\":").Append(n)
                .Append(",\"wallAvg\":").Append(N(avg)).Append(",\"wallMax\":").Append(N(max)).Append(",\"p1LowMs\":").Append(N(max))
                .Append(",\"cpuMainAvg\":").Append(N(avg)).Append(",\"gpuAvg\":").Append(N(avg / 2)).Append(",\"gpuValidN\":").Append(gpuValidN)
                .Append(",\"totalMem\":104857600,\"gcUsed\":10485760,\"resident\":209715200,\"hitchN\":").Append(hitchN)
                .Append(",\"flushLagMs\":1000,\"paused\":").Append(paused ? "true" : "false").Append(",\"dropped\":").Append(dropped).Append("}\n");
        }

        public void Event(string kind, double raw, string text = null, string text2 = null, double value = 0, int tid = 1)
        {
            m_Events.Append("{\"kind\":").Append(Q(kind)).Append(",\"seq\":").Append(++m_Seq).Append(",\"raw\":").Append(N(raw)).Append(",\"act\":").Append(N(raw))
                .Append(",\"tid\":").Append(tid);
            if (text != null) m_Events.Append(",\"text\":").Append(Q(text));
            if (text2 != null) m_Events.Append(",\"text2\":").Append(Q(text2));
            if (value != 0) m_Events.Append(",\"value\":").Append(N(value));
            m_Events.Append("}\n");
        }

        private static string Frames(double startRaw, int frames, double dt, float hitchWall)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < frames; i++)
            {
                bool hitch = i == frames / 2;
                sb.Append("{\"f\":").Append(i + 1).Append(",\"raw\":").Append(N(startRaw + i * dt)).Append(",\"act\":").Append(N(startRaw + i * dt))
                    .Append(",\"wall\":").Append(N(hitch ? hitchWall : dt)).Append(",\"cpuMain\":").Append(N(dt)).Append(",\"gpu\":0,\"draw\":100,\"valid\":1,\"flags\":")
                    .Append(hitch ? (int)PerfFrameFlags.Hitch : 0).Append("}\n");
            }
            return sb.ToString();
        }

        public string Hitch(int group, int chunk, double startRaw, int frames, double dt, string openScopeName = "Load", float hitchWall = 120)
        {
            string folder = Path.Combine(Dir, SessionSchema.HitchFolder);
            Directory.CreateDirectory(folder);
            double endRaw = startRaw + (frames - 1) * dt;
            string meta = "{\"meta\":true,\"groupId\":" + group + ",\"chunkIndex\":" + chunk + ",\"isContinued\":" + (chunk > 0 ? "true" : "false") +
                          ",\"endedBy\":\"post_elapsed\",\"screenshot\":\"written\",\"captureFrameIndex\":5,\"captureCpuMs\":0.5,\"startMs\":" + N(startRaw) +
                          ",\"endMs\":" + N(endRaw) + ",\"frameCount\":" + frames +
                          ",\"openScopes\":[{\"name\":" + Q(openScopeName) + ",\"startMs\":1,\"tid\":3,\"depth\":1,\"exceptionSeen\":true}],\"gaps\":{\"mark\":2}}\n";
            string path = Path.Combine(folder, group.ToString("D4") + "_" + chunk.ToString("D2") + ".ndjson");
            File.WriteAllText(path, meta + Frames(startRaw, frames, dt, hitchWall), new UTF8Encoding(false));
            return path;
        }

        public string Manual(int id, string memo, double startRaw, int frames, double dt)
        {
            string folder = Path.Combine(Dir, SessionSchema.ManualFolder);
            Directory.CreateDirectory(folder);
            double endRaw = startRaw + (frames - 1) * dt;
            string meta = "{\"meta\":true,\"requestId\":" + id + ",\"memo\":" + Q(memo) + ",\"requestedAtMs\":" + N(endRaw) + ",\"coveredSec\":" + N((endRaw - startRaw) / 1000) +
                          ",\"startMs\":" + N(startRaw) + ",\"endMs\":" + N(endRaw) + ",\"frameCount\":" + frames + ",\"openScopes\":[],\"gaps\":{}}\n";
            string path = Path.Combine(folder, id.ToString("D4") + ".ndjson");
            File.WriteAllText(path, meta + Frames(startRaw, frames, dt, 30), new UTF8Encoding(false));
            return path;
        }

        /// <summary>.rgb 원본. rows는 파일에 들어가는 줄 순서 그대로 (줄마다 RGB24).</summary>
        public static byte[] RgbBytes(int w, int h, bool uvStartsAtTop, byte[] rowsInFileOrder, uint magic = SessionSchema.ScreenshotMagic)
        {
            var bytes = new byte[SessionSchema.ScreenshotHeaderBytes + rowsInFileOrder.Length];
            int o = 0;
            void Put(int v)
            {
                bytes[o++] = (byte)v;
                bytes[o++] = (byte)(v >> 8);
                bytes[o++] = (byte)(v >> 16);
                bytes[o++] = (byte)(v >> 24);
            }
            Put(unchecked((int)magic));
            Put(1);
            Put(w);
            Put(h);
            Put(uvStartsAtTop ? 1 : 0);
            Put(SessionSchema.ScreenshotFormatRgb24);
            Buffer.BlockCopy(rowsInFileOrder, 0, bytes, o, rowsInFileOrder.Length);
            return bytes;
        }

        public string Rgb(int group, int w, int h, bool uvStartsAtTop, byte[] rowsInFileOrder)
        {
            string folder = Path.Combine(Dir, SessionSchema.HitchFolder);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, group.ToString("D4") + SessionSchema.ScreenshotExtension);
            File.WriteAllBytes(path, RgbBytes(w, h, uvStartsAtTop, rowsInFileOrder));
            return path;
        }

        public void Flush()
        {
            File.WriteAllText(Path.Combine(Dir, SessionSchema.SummaryFile), m_Summary.ToString(), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(Dir, SessionSchema.EventsFile), m_Events.ToString(), new UTF8Encoding(false));
        }
    }
}
