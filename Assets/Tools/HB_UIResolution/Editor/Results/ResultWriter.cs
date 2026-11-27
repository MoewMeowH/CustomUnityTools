using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// PNG 인코딩 · 결과 JSON · 체크포인트 줄 쓰기를 작업 스레드 하나에서 차례로 한다 (메인 스레드는 파일을 기다리지 않는다).
    /// 메인 스레드는 텍스처에서 복사한 바이트만 넘긴다 (Unity 객체는 넘기지 않는다).
    /// 대기 건수 상한을 넘으면 <see cref="CanAccept"/>가 false — 러너는 다음 캡처를 미룬다. 픽셀 없는 기록(실패 · 데이터 없음)도 같은 상한을 따른다.
    /// 6000.3 실측: <c>ImageConversion.EncodeArrayToPNG</c>는 작업 스레드에서 동작했다 (2076×2152 약 100ms).
    /// </summary>
    internal sealed class ResultWriter
    {
        internal sealed class Job
        {
            public CaptureResult Result;
            public byte[] Pixels;
            public int Width;
            public int Height;
            public GraphicsFormat Format;
        }

        internal sealed class Outcome
        {
            public CaptureResult Result;
            public CheckpointLine Line;
            public Exception Error;
        }

        /// <summary>시간 초과로 버려졌지만 아직 끝나지 않은 쓰기 스레드 — 같은 폴더에 새 실행을 시작하지 못하게 한다.</summary>
        private static readonly List<ResultWriter> s_Live = new List<ResultWriter>();

        private readonly string m_RunFolder;
        private readonly string m_JsonFolder;
        private readonly string m_ScreenshotFolder;
        private readonly int m_MaxPending;
        private readonly int m_Retries;
        private readonly BlockingCollection<Job> m_Jobs = new BlockingCollection<Job>();
        private readonly ConcurrentQueue<Outcome> m_Outcomes = new ConcurrentQueue<Outcome>();
        private readonly Thread m_Thread;
        private int m_Pending;
        private long m_LastProgressTicks;

        internal ResultWriter(string runFolder, string jsonFolder, string screenshotFolder, int maxPending, int retries)
        {
            m_RunFolder = runFolder;
            m_JsonFolder = jsonFolder;
            m_ScreenshotFolder = screenshotFolder;
            m_MaxPending = Math.Max(1, maxPending);
            m_Retries = Math.Max(0, retries);
            Directory.CreateDirectory(m_JsonFolder);
            Directory.CreateDirectory(m_ScreenshotFolder);
            Touch();
            m_Thread = new Thread(Run) { IsBackground = true, Name = "HB_UIResolution writer" };
            lock (s_Live)
                s_Live.Add(this);
            m_Thread.Start();
        }

        internal int Pending => Volatile.Read(ref m_Pending);
        internal bool CanAccept => Pending < m_MaxPending && !m_Jobs.IsAddingCompleted;
        internal bool IsAlive => m_Thread.IsAlive;

        /// <summary>마지막으로 작업을 받거나 끝낸 뒤 지난 초. 대기 중인 작업이 없으면 0.</summary>
        internal double SecondsSinceProgress => Pending == 0 ? 0 : (DateTime.UtcNow.Ticks - Interlocked.Read(ref m_LastProgressTicks)) / (double)TimeSpan.TicksPerSecond;

        /// <summary>이 실행 폴더나 스크린샷 폴더에 아직 쓰고 있는 이전 쓰기 스레드가 있는가.</summary>
        internal static bool IsBusy(string runFolder, string screenshotFolder)
        {
            lock (s_Live)
            {
                s_Live.RemoveAll(w => !w.IsAlive);
                foreach (ResultWriter w in s_Live)
                {
                    if (SamePath(w.m_RunFolder, runFolder) || SamePath(w.m_ScreenshotFolder, screenshotFolder))
                        return true;
                }
            }
            return false;
        }

        internal void Enqueue(Job job)
        {
            if (!CanAccept)
                throw new InvalidOperationException("쓰기 대기열이 가득 찼다.");
            Interlocked.Increment(ref m_Pending);
            Touch();
            m_Jobs.Add(job);
        }

        internal bool TryDequeue(out Outcome outcome) => m_Outcomes.TryDequeue(out outcome);

        /// <summary>새 작업을 막고 남은 쓰기를 <paramref name="timeoutMs"/>까지 기다린다. 다 끝났으면 true (아니면 스레드는 계속 돌고 IsBusy가 막는다).</summary>
        internal bool Drain(int timeoutMs)
        {
            if (!m_Jobs.IsAddingCompleted)
                m_Jobs.CompleteAdding();
            return m_Thread.Join(timeoutMs);
        }

        private void Touch() => Interlocked.Exchange(ref m_LastProgressTicks, DateTime.UtcNow.Ticks);

        private void Run()
        {
            foreach (Job job in m_Jobs.GetConsumingEnumerable())
            {
                var outcome = new Outcome { Result = job.Result };
                try
                {
                    outcome.Line = WriteWithRetry(job);
                }
                catch (Exception e)
                {
                    outcome.Error = e;
                }
                finally
                {
                    job.Pixels = null;
                    Interlocked.Decrement(ref m_Pending);
                    Touch();
                }
                m_Outcomes.Enqueue(outcome);
            }
        }

        private CheckpointLine WriteWithRetry(Job job)
        {
            byte[] png = null;
            if (job.Pixels != null)
            {
                // 인코딩은 한 번만 — 재시도는 파일 쓰기부터 한다.
                png = ImageConversion.EncodeArrayToPNG(job.Pixels, job.Format, (uint)job.Width, (uint)job.Height);
                job.Pixels = null;
            }
            bool pngWritten = false;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return Write(job, png, ref pngWritten);
                }
                catch (IOException) when (attempt < m_Retries)
                {
                    Thread.Sleep(500 * (attempt + 1));
                }
            }
        }

        private CheckpointLine Write(Job job, byte[] png, ref bool pngWritten)
        {
            CaptureResult r = job.Result;
            string baseName = ResultPaths.FileStem(r.itemKey);
            if (png != null && !pngWritten)
            {
                r.screenshotFile = baseName + ".png";
                r.pngWidth = job.Width;
                r.pngHeight = job.Height;
                r.pngBytes = png.Length;
                r.pngSha256 = Sha256(png);
                WriteAtomic(Path.Combine(m_ScreenshotFolder, r.screenshotFile), png);
                pngWritten = true;
            }
            string jsonFile = baseName + ".json";
            WriteAtomic(Path.Combine(m_JsonFolder, jsonFile), Encoding.UTF8.GetBytes(JsonUtility.ToJson(r, true)));
            var line = new CheckpointLine
            {
                itemKey = r.itemKey,
                inputHash = r.inputHash,
                status = r.status,
                jsonFile = jsonFile,
                screenshotFile = r.screenshotFile,
                pngBytes = r.pngBytes,
                pngSha256 = r.pngSha256,
                completedAtUtc = DateTime.UtcNow.ToString("o"),
            };
            // 결과 파일을 다 쓴 뒤에만 체크포인트에 적는다 (이 스레드만 쓰므로 순서가 보장된다).
            Checkpoint.Append(m_RunFolder, line);
            return line;
        }

        /// <summary>임시 파일에 쓰고 닫은 뒤 바꿔 넣는다. 끊긴 쓰기는 .tmp로만 남고 완료 근거가 되지 않는다.</summary>
        internal static void WriteAtomic(string path, byte[] bytes)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }

        internal static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(bytes));
        }

        internal static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text ?? string.Empty));

        internal static string Hex(byte[] hash)
        {
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
            && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }

    internal static class ResultPaths
    {
        /// <summary>항목 키에서 파일 이름 줄기를 만든다 — 읽을 수 있는 앞부분 40자 + 키 해시 12자 (경로 길이 · 금지 문자 회피).</summary>
        internal static string FileStem(string itemKey)
        {
            var sb = new StringBuilder();
            foreach (char c in itemKey)
            {
                if (sb.Length >= 40)
                    break;
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            return sb + "_" + ResultWriter.Sha256(itemKey).Substring(0, 12);
        }
    }

    /// <summary>checkpoint.jsonl — 검증된 완료 항목. 이어 하기는 여기서 키 · 입력 해시 · 파일이 모두 맞는 것만 건너뛴다.</summary>
    internal static class Checkpoint
    {
        internal const string FileName = "checkpoint.jsonl";

        internal static void Append(string runFolder, CheckpointLine line)
        {
            string path = Path.Combine(runFolder, FileName);
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.WriteLine(JsonUtility.ToJson(line));
                w.Flush();
                fs.Flush(true);
            }
        }

        /// <summary>
        /// 완료로 인정할 항목 키 → 입력 해시. 같은 키는 마지막 줄이 이긴다 (뒤의 실패 기록은 앞의 완료를 지운다).
        /// <paramref name="candidates"/>(지금 계획의 키)에 있는 것만 본다. JSON을 읽어 키 · 입력 해시 · 상태가 줄과 같은지,
        /// 캡처 항목이면 PNG가 있고 크기가 같은지 확인한다 (PNG 전체 해시는 다시 계산하지 않는다 — 끊긴 쓰기는 .tmp로만 남는다).
        /// </summary>
        internal static Dictionary<string, string> LoadVerified(string runFolder, string jsonFolder, string screenshotFolder,
            ICollection<string> candidates, List<string> rejected)
        {
            var latest = new Dictionary<string, CheckpointLine>();
            string path = Path.Combine(runFolder, FileName);
            if (!File.Exists(path))
                return new Dictionary<string, string>();
            foreach (string raw in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                CheckpointLine line;
                try
                {
                    line = JsonUtility.FromJson<CheckpointLine>(raw);
                }
                catch (Exception)
                {
                    rejected?.Add("깨진 줄: " + Truncate(raw));
                    continue;
                }
                if (line == null || string.IsNullOrEmpty(line.itemKey))
                    continue;
                if (candidates != null && !candidates.Contains(line.itemKey))
                    continue;
                latest[line.itemKey] = line;
            }

            var done = new Dictionary<string, string>();
            foreach (CheckpointLine line in latest.Values)
            {
                // 실패 항목은 이어 하기 때 다시 찍는다.
                if (line.status == ItemStatus.Failed)
                    continue;
                if (!JsonMatches(Path.Combine(jsonFolder, line.jsonFile ?? string.Empty), line))
                {
                    rejected?.Add($"{line.itemKey}: JSON 없음 · 다름");
                    continue;
                }
                if (line.status == ItemStatus.Captured)
                {
                    string png = Path.Combine(screenshotFolder, line.screenshotFile ?? string.Empty);
                    if (string.IsNullOrEmpty(line.screenshotFile) || !File.Exists(png) || new FileInfo(png).Length != line.pngBytes)
                    {
                        rejected?.Add($"{line.itemKey}: PNG 없음 · 크기 다름");
                        continue;
                    }
                }
                done[line.itemKey] = line.inputHash;
            }
            return done;
        }

        private static bool JsonMatches(string path, CheckpointLine line)
        {
            if (!File.Exists(path))
                return false;
            try
            {
                var r = JsonUtility.FromJson<CaptureResult>(File.ReadAllText(path));
                return r != null && r.itemKey == line.itemKey && r.inputHash == line.inputHash && r.status == line.status
                       && r.pngBytes == line.pngBytes && r.pngSha256 == line.pngSha256;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Truncate(string s) => s.Length <= 80 ? s : s.Substring(0, 80) + "…";
    }
}
