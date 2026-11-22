using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>PlayMode: 실제 PlayerLoop로 프레임이 쌓이고, Perf.Mark가 events에 들어가고, 인위 지연이 히치 파일이 된다.</summary>
    public sealed class FrameLoopPlayModeTests
    {
        private string m_Root;
        private HBPerfSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "HBPerfTests", "playmode_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            m_Settings = HBPerfSettings.CreateDefault();
            m_Settings.HitchPostSeconds = 0.5f;
        }

        [TearDown]
        public void TearDown()
        {
            PerfSession.StopForTest();
            UnityEngine.Object.DestroyImmediate(m_Settings);
            try { Directory.Delete(m_Root, true); } catch (IOException) { }
        }

        [UnityTest]
        public IEnumerator FramesMarkAndInducedHitch_AreWritten()
        {
            var runtime = PerfSession.StartForTest(m_Settings, m_Root);
            Assert.AreEqual(1, PerfPlayerLoop.CountInstalled());

            for (int i = 0; i < 90; i++) yield return null;
            Perf.Mark("before hitch");
            Perf.BeginScope("frame work");
            Perf.EndScope();
            yield return null;

            Thread.Sleep(150); // 이 프레임 WallDeltaMs > 50ms
            yield return null;
            float until = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < until) yield return null;

            long frames = runtime.Recorder.FrameCount;
            Assert.Greater(frames, 60);
            Assert.GreaterOrEqual(runtime.Recorder.HitchTotal, 1);
            string dir = runtime.SessionDir;
            PerfSession.StopForTest();
            Assert.AreEqual(0, PerfPlayerLoop.CountInstalled());

            Assert.IsTrue(Directory.GetFiles(Path.Combine(dir, SessionSchema.HitchFolder), "*.ndjson").Length >= 1, "히치 청크 파일");
            string events = File.ReadAllText(Path.Combine(dir, SessionSchema.EventsFile));
            StringAssert.Contains("\"kind\":\"mark\"", events);
            StringAssert.Contains("before hitch", events);
            StringAssert.Contains("\"kind\":\"scope_end\"", events);
            string header = File.ReadAllText(Path.Combine(dir, SessionSchema.HeaderFile));
            StringAssert.Contains("\"cleanExit\":true", header);
            var summaryLines = File.ReadAllLines(Path.Combine(dir, SessionSchema.SummaryFile));
            Assert.GreaterOrEqual(summaryLines.Length, 2);
            Assert.IsTrue(summaryLines.Any(l => !l.Contains("\"hitchN\":0")), "히치가 든 1초 요약 줄");
        }
    }
}
