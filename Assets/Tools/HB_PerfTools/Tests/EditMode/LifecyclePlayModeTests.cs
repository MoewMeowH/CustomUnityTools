using System.Collections;
using System.Collections.Generic;
using System.IO;
using HB.Perf.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.Perf.Tests
{
    /// <summary>
    /// T7: 수명주기. Play Mode를 실제로 들어갔다 나온다 (EditMode 시험에서 EnterPlayMode — Domain Reload를 끈 재진입을 만들려고).
    /// RecordInEditorPlayMode=false면 세션 없음, 켜고 Domain Reload 끈 채 5번 → PlayerLoop 단계 · 훅 · 쓰기 스레드가 하나씩, 늦은 기록은 새 세션에 안 들어감.
    /// </summary>
    public sealed class LifecyclePlayModeTests
    {
        private bool m_CreatedSettings;
        private bool m_CreatedFolder;
        private bool m_CreatedEditorFolder;
        private bool m_OldRecord;
        private bool m_OldOptionsEnabled;
        private EnterPlayModeOptions m_OldOptions;
        private readonly List<string> m_SessionDirs = new List<string>();

        [SetUp]
        public void SetUp()
        {
            m_CreatedEditorFolder = !AssetDatabase.IsValidFolder("Assets/Editor");
            m_CreatedFolder = !AssetDatabase.IsValidFolder("Assets/Editor/HBPerfTools");
            m_CreatedSettings = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath) == null;
            var settings = PerfSettingsWindow.CreateSettingsAsset();
            m_OldRecord = settings.RecordInEditorPlayMode;
            m_OldOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            m_OldOptions = EditorSettings.enterPlayModeOptions;
        }

        [TearDown]
        public void TearDown()
        {
            EditorSettings.enterPlayModeOptionsEnabled = m_OldOptionsEnabled;
            EditorSettings.enterPlayModeOptions = m_OldOptions;
            var settings = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath);
            if (settings != null)
            {
                settings.RecordInEditorPlayMode = m_OldRecord;
                EditorUtility.SetDirty(settings);
            }
            if (m_CreatedSettings) AssetDatabase.DeleteAsset(HBPerfSettings.EditorAssetPath);
            if (m_CreatedFolder) AssetDatabase.DeleteAsset("Assets/Editor/HBPerfTools");
            if (m_CreatedEditorFolder) AssetDatabase.DeleteAsset("Assets/Editor");
            foreach (var dir in m_SessionDirs) TempDir.Delete(dir);
        }

        private static void SetRecord(bool on)
        {
            var settings = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath);
            settings.RecordInEditorPlayMode = on;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        [UnityTest]
        public IEnumerator RecordInEditorPlayModeOff_NoSession()
        {
            SetRecord(false);
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;

            yield return new EnterPlayMode();
            yield return null;
            Assert.IsNull(PerfSession.Current, "기본(끔)이면 에디터 Play Mode에서 녹화하지 않음");
            Assert.AreEqual(0, PerfPlayerLoop.CountInstalled());
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator FivePlayModeEntries_WithoutDomainReload_SingleLoopStepHookAndWriter()
        {
            SetRecord(true);
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;

            var previous = new List<PerfSessionRuntime>();
            for (int round = 0; round < 5; round++)
            {
                yield return new EnterPlayMode();
                var current = PerfSession.Current;
                Assert.IsNotNull(current, $"{round}번째: 세션 시작");
                // EditMode 시험의 yield는 에디터 업데이트 단위라 플레이어 프레임보다 먼저 돌 수 있다 — 실제 시간으로 기다린다
                double until = EditorApplication.timeSinceStartup + 5;
                while (current.Recorder.FrameCount < 10 && EditorApplication.timeSinceStartup < until) yield return null;
                m_SessionDirs.Add(current.SessionDir);
                Assert.AreEqual(1, PerfPlayerLoop.CountInstalled(), $"{round}번째: PlayerLoop 단계 하나");
                Assert.AreEqual(1, Resources.FindObjectsOfTypeAll<PerfLifecycleHook>().Length, $"{round}번째: 훅 하나");
                Assert.IsTrue(current.Writer.IsRunning);
                Assert.Greater(current.Recorder.FrameCount, 0, "프레임 루프가 돈다");
                Assert.AreSame(current.Backend, PerfBackendRegistry.Current);

                foreach (var old in previous)
                {
                    Assert.IsTrue(old.IsShutdown);
                    Assert.IsFalse(old.Writer.IsRunning, "앞 세션 쓰기 스레드는 끝남");
                    // 늦게 온 기록은 끝난 세션이 받지 않고, 새 세션에도 섞이지 않는다
                    Assert.IsFalse(old.Enqueue(true, PerfEventKind.Mark, "late", null, 0));
                    old.Backend.Mark("late");
                }

                Perf.Mark("round " + round);
                yield return null;
                previous.Add(current);
                yield return new ExitPlayMode();

                Assert.IsNull(PerfSession.Current, "Play Mode 종료 = 세션 종료");
                Assert.AreEqual(0, PerfPlayerLoop.CountInstalled(), "종료 때 PlayerLoop 단계를 걷음");
                Assert.IsTrue(File.Exists(Path.Combine(current.SessionDir, SessionSchema.HeaderFile)));
                Assert.IsFalse(File.Exists(Path.Combine(current.SessionDir, SessionSchema.LockFile)), "정상 종료면 lock 삭제");
            }

            var data = PerfSessionReader.Read(m_SessionDirs[m_SessionDirs.Count - 1]);
            Assert.IsTrue(data.Header.cleanExit);
            Assert.IsTrue(data.Events.Exists(e => e.kind == "mark" && e.text == "round 4"));
            Assert.IsFalse(data.Events.Exists(e => e.text == "late"));
        }
    }
}
