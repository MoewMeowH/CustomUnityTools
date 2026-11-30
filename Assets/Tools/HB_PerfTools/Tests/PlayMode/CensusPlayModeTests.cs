using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>T9: 실제 세션에서 씬 전환 3번 → 자동 인구 조사 1번, census 파일 하나.</summary>
    public sealed class CensusPlayModeTests
    {
        private string m_Root;
        private HBPerfSettings m_Settings;
        private readonly List<Scene> m_Scenes = new List<Scene>();

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "HBPerfTests", "census_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            m_Settings = HBPerfSettings.CreateDefault();
            m_Settings.CensusDelaySeconds = 0.5f;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            PerfSession.StopForTest();
            foreach (var scene in m_Scenes)
                if (scene.IsValid() && scene.isLoaded) yield return SceneManager.UnloadSceneAsync(scene);
            m_Scenes.Clear();
            UnityEngine.Object.DestroyImmediate(m_Settings);
            try { Directory.Delete(m_Root, true); } catch (IOException) { }
        }

        [UnityTest]
        public IEnumerator ThreeSceneChanges_RunOneAutoCensus()
        {
            var runtime = PerfSession.StartForTest(m_Settings, m_Root);
            for (int i = 0; i < 10; i++) yield return null;
            int before = runtime.Census.Count;

            for (int i = 0; i < 3; i++)
            {
                var scene = SceneManager.CreateScene("HBPerfCensus" + i);
                m_Scenes.Add(scene);
                SceneManager.SetActiveScene(scene);
                yield return null;
            }
            float until = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < until) yield return null;

            Assert.AreEqual(before + 1, runtime.Census.Count, "연속 전환은 한 번으로 합쳐짐");
            string dir = runtime.SessionDir;
            // 씬을 내리기 전에 세션을 끝낸다 (언로드가 예약을 다시 잡지 않게)
            PerfSession.StopForTest();

            var files = Directory.GetFiles(Path.Combine(dir, SessionSchema.CensusFolder), "*.json");
            Assert.AreEqual(before + 1, files.Length);
            string text = File.ReadAllText(files[files.Length - 1]);
            StringAssert.Contains("\"label\":\"auto:HBPerfCensus2\"", text);
            StringAssert.Contains("\"trigger\":\"auto\"", text);
            StringAssert.Contains("\"timing\":{", text);
            StringAssert.Contains("\"name\":\"Texture2D\"", text);
            string events = File.ReadAllText(Path.Combine(dir, SessionSchema.EventsFile));
            StringAssert.Contains("\"kind\":\"census\"", events);
        }
    }
}
