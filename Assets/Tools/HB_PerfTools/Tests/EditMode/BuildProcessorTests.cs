using HB.Perf.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.Perf.Tests
{
    /// <summary>T2: 빌드 처리 — LIVE 경고 조건, HB_PERF 빌드에만 임시 Resources 사본 · 빌드 뒤 삭제 (PlayerSettings는 안 건드림).</summary>
    public sealed class BuildProcessorTests
    {
        private bool m_CreatedSettings;
        private bool m_CreatedFolder;
        private bool m_CreatedEditorFolder;

        [SetUp]
        public void SetUp()
        {
            m_CreatedEditorFolder = !AssetDatabase.IsValidFolder("Assets/Editor");
            m_CreatedFolder = !AssetDatabase.IsValidFolder("Assets/Editor/HBPerfTools");
            m_CreatedSettings = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath) == null;
        }

        [TearDown]
        public void TearDown()
        {
            PerfBuildProcessor.DeleteBuildCopy();
            if (m_CreatedSettings) AssetDatabase.DeleteAsset(HBPerfSettings.EditorAssetPath);
            if (m_CreatedFolder) AssetDatabase.DeleteAsset("Assets/Editor/HBPerfTools");
            if (m_CreatedEditorFolder) AssetDatabase.DeleteAsset("Assets/Editor");
        }

        [Test]
        public void Decide_NoWarningWithoutLive_EvenForNonDevelopment()
        {
            var d = PerfBuildProcessor.Decide(new[] { "HB_PERF" });
            Assert.IsTrue(d.IncludeSettings);
            Assert.IsFalse(d.WarnLive, "Development가 아닌 것만으로는 경고하지 않음 (QA 릴리즈)");
        }

        [Test]
        public void Decide_WarnsOnlyWhenPerfAndLive()
        {
            Assert.IsTrue(PerfBuildProcessor.Decide(new[] { "HB_PERF", "LIVE" }).WarnLive);
            var noPerf = PerfBuildProcessor.Decide(new[] { "LIVE" });
            Assert.IsFalse(noPerf.WarnLive);
            Assert.IsFalse(noPerf.IncludeSettings, "HB_PERF가 없는 빌드에는 설정을 넣지 않음");
        }

        [Test]
        public void BuildCopy_CreatedFromOriginal_AndDeleted_WithoutTouchingPreloadedAssets()
        {
            var preloadedBefore = PlayerSettings.GetPreloadedAssets();
            PerfSettingsWindow.CreateSettingsAsset();

            Assert.IsTrue(PerfBuildProcessor.CreateBuildCopy());
            var copy = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(PerfBuildProcessor.TempAssetPath);
            Assert.IsNotNull(copy, "Resources 이름 " + HBPerfSettings.ResourcesName + "으로 사본");
            CollectionAssert.AreEqual(preloadedBefore, PlayerSettings.GetPreloadedAssets(), "preloadedAssets 안 건드림");

            PerfBuildProcessor.DeleteBuildCopy();
            Assert.IsFalse(AssetDatabase.IsValidFolder(PerfBuildProcessor.TempRoot), "빌드 뒤 임시 폴더 삭제");
        }

        [Test]
        public void BuildCopy_RemoteOff_ForLiveBuild_KeepsOriginal()
        {
            PerfSettingsWindow.CreateSettingsAsset();
            var original = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(HBPerfSettings.EditorAssetPath);
            var before = original.RemoteCommands;
            original.RemoteCommands = RemoteCommandMode.AllBuilds;
            try
            {
                Assert.IsTrue(PerfBuildProcessor.CreateBuildCopy(remoteOff: true));
                var copy = AssetDatabase.LoadAssetAtPath<HBPerfSettings>(PerfBuildProcessor.TempAssetPath);
                Assert.AreEqual(RemoteCommandMode.Off, copy.RemoteCommands, "출시(LIVE) 빌드 사본은 원격을 끔");
                Assert.AreEqual(RemoteCommandMode.AllBuilds, original.RemoteCommands, "원본은 그대로");
            }
            finally
            {
                original.RemoteCommands = before;
                PerfBuildProcessor.DeleteBuildCopy();
            }
        }

        [Test]
        public void BuildCopy_NotCreatedWithoutOriginal()
        {
            if (!m_CreatedSettings) Assert.Ignore("이 프로젝트에 설정 원본이 이미 있음");
            Assert.IsFalse(PerfBuildProcessor.CreateBuildCopy(), "원본이 없으면 사본을 만들지 않음 (플레이어는 코드 기본값)");
            Assert.IsFalse(AssetDatabase.IsValidFolder(PerfBuildProcessor.TempRoot));
        }
    }
}
