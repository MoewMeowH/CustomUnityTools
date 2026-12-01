using InGameConsoleSystem.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace InGameConsoleSystem.Tests
{
    /// <summary>
    /// 빌드 처리: USE_HLOG 빌드에만 임시 Resources 사본 (빈 UI 참조는 사본에만 패키지 기본값) · 빌드 뒤 삭제 · PlayerSettings는 안 건드림.
    /// 옛 Resources 설정 마이그레이션 (GUID 유지).
    /// </summary>
    public sealed class ConsoleBuildProcessorTests
    {
        private const string TestRoot = "Assets/HBInGameConsoleTestTemp";

        private bool m_CreatedSettings;
        private bool m_CreatedFolder;
        private bool m_CreatedEditorFolder;
        private const string SettingsFolder = "Assets/Editor/HBInGameConsole";

        [SetUp]
        public void SetUp()
        {
            m_CreatedEditorFolder = !AssetDatabase.IsValidFolder("Assets/Editor");
            m_CreatedFolder = !AssetDatabase.IsValidFolder(SettingsFolder);
            m_CreatedSettings = AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.EditorAssetPath) == null;
        }

        [TearDown]
        public void TearDown()
        {
            InGameConsoleBuildProcessor.DeleteBuildCopy();
            if (AssetDatabase.IsValidFolder(TestRoot)) AssetDatabase.DeleteAsset(TestRoot);
            if (m_CreatedSettings) AssetDatabase.DeleteAsset(InGameConsoleSettings.EditorAssetPath);
            if (m_CreatedFolder) AssetDatabase.DeleteAsset(SettingsFolder);
            if (m_CreatedEditorFolder) AssetDatabase.DeleteAsset("Assets/Editor");
            InGameConsoleSettings.ReloadInstance();
        }

        [Test]
        public void ShouldInclude_OnlyWithUseHLog()
        {
            Assert.IsTrue(InGameConsoleBuildProcessor.ShouldInclude(new[] { "USE_HLOG", "LIVE" }));
            Assert.IsFalse(InGameConsoleBuildProcessor.ShouldInclude(new[] { "HB_CHEAT" }), "USE_HLOG가 없으면 설정 · UI 에셋을 넣지 않음");
            Assert.IsFalse(InGameConsoleBuildProcessor.ShouldInclude(new string[0], null));
            Assert.IsTrue(InGameConsoleBuildProcessor.ShouldInclude(new string[0], "1"), "extraScriptingDefines로 넘기는 빌드용 환경 변수");
            Assert.IsTrue(InGameConsoleBuildProcessor.ShouldInclude(new string[0], "true"));
            Assert.IsFalse(InGameConsoleBuildProcessor.ShouldInclude(new string[0], "0"));
        }

        [Test]
        public void PackageDefaultUiAssets_FoundByGuid()
        {
            Assert.IsNotNull(InGameConsoleSettings.LoadPackageDefault<UnityEngine.UIElements.VisualTreeAsset>(InGameConsoleSettings.DefaultVisualTreeGuid));
            Assert.IsNotNull(InGameConsoleSettings.LoadPackageDefault<UnityEngine.UIElements.StyleSheet>(InGameConsoleSettings.DefaultStyleSheetGuid));
            Assert.IsNotNull(InGameConsoleSettings.LoadPackageDefault<UnityEngine.UIElements.ThemeStyleSheet>(InGameConsoleSettings.DefaultThemeGuid));
        }

        [Test]
        public void BuildCopy_FillsDefaultsOnCopyOnly_AndIsDeleted_WithoutTouchingPreloadedAssets()
        {
            var preloadedBefore = PlayerSettings.GetPreloadedAssets();
            var source = InGameConsoleSettingsMenu.CreateSettingsAsset();
            bool sourceHadTree = source.ConsoleVisualTree != null;

            Assert.IsTrue(InGameConsoleBuildProcessor.CreateBuildCopy());
            var copy = AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleBuildProcessor.TempAssetPath);
            Assert.IsNotNull(copy, "Resources 이름 " + InGameConsoleSettings.ResourcesName + "으로 사본");
            Assert.IsTrue(copy.HasAllUiAssets, "사본에는 UXML · USS · 테마가 채워짐 (빌드에 같이 들어가도록)");
            Assert.AreEqual(sourceHadTree, source.ConsoleVisualTree != null, "원본은 바꾸지 않음 (빈 참조 = 패키지 기본값)");
            CollectionAssert.AreEqual(preloadedBefore, PlayerSettings.GetPreloadedAssets(), "preloadedAssets 안 건드림");

            InGameConsoleBuildProcessor.DeleteBuildCopy();
            Assert.IsFalse(AssetDatabase.IsValidFolder(InGameConsoleBuildProcessor.TempRoot), "빌드 뒤 임시 폴더 삭제");
        }

        [Test]
        public void BuildCopy_CreatesSettingsWhenMissing()
        {
            if (!m_CreatedSettings) Assert.Ignore("이 프로젝트에 설정 원본이 이미 있음");
            Assert.IsTrue(InGameConsoleBuildProcessor.CreateBuildCopy());
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleSettings.EditorAssetPath), "USE_HLOG 빌드에 원본이 없으면 기본값으로 만듦");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(InGameConsoleBuildProcessor.TempAssetPath));
        }

        [Test]
        public void Migrate_MovesLegacyAsset_KeepingGuid()
        {
            string legacy = TestRoot + "/Resources/Old.asset";
            string target = TestRoot + "/New/Settings.asset";
            InGameConsoleSettingsMenu.EnsureFolder(TestRoot + "/Resources");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<InGameConsoleSettings>(), legacy);
            string guid = AssetDatabase.AssetPathToGUID(legacy);

            Assert.IsTrue(InGameConsoleSettingsMigration.Migrate(legacy, target));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(legacy));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(target), "MoveAsset이라 GUID 유지 → 참조가 안 깨짐");
        }

        [Test]
        public void Migrate_DoesNotOverwriteExisting()
        {
            string legacy = TestRoot + "/Resources/Old.asset";
            string target = TestRoot + "/New/Settings.asset";
            InGameConsoleSettingsMenu.EnsureFolder(TestRoot + "/Resources");
            InGameConsoleSettingsMenu.EnsureFolder(TestRoot + "/New");
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<InGameConsoleSettings>(), legacy);
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<InGameConsoleSettings>(), target);
            string targetGuid = AssetDatabase.AssetPathToGUID(target);

            Assert.IsFalse(InGameConsoleSettingsMigration.Migrate(legacy, target), "새 위치에 이미 있으면 옮기지 않음 (경고)");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<InGameConsoleSettings>(legacy));
            Assert.AreEqual(targetGuid, AssetDatabase.AssetPathToGUID(target));
        }

        [Test]
        public void Migrate_NoLegacy_DoesNothing()
        {
            Assert.IsFalse(InGameConsoleSettingsMigration.Migrate(TestRoot + "/Resources/None.asset", TestRoot + "/New/Settings.asset"));
            Assert.IsFalse(AssetDatabase.IsValidFolder(TestRoot + "/New"));
        }
    }
}
