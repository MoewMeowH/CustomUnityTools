using System;
using System.IO;
using System.Linq;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HB.CustomBuild.Tests
{
    /// <summary> 표 등록 상태를 바꾸는 시험의 공통 준비: 임시 폴더 · 원래 등록 복원 </summary>
    public abstract class ToolDefineAssetFixture
    {
        protected const string ROOT = "Assets/__HBToolDefineTests";
        private bool m_HadKey;
        private UnityEngine.Object m_OriginalObject;
        private bool m_SkippedMissing;

        [SetUp]
        public void SetUpRegistration()
        {
            m_HadKey = Array.IndexOf(EditorBuildSettings.GetConfigObjectNames(), ToolDefineSettingsStore.ConfigKey) >= 0;
            EditorBuildSettings.TryGetConfigObject(ToolDefineSettingsStore.ConfigKey, out m_OriginalObject);
            // 키만 있고 에셋이 없는(Missing) 등록은 되살릴 수 없다 → 등록을 건드리기 전에 건너뛴다 (지우면 빌드가 조용히 옛 동작이 됨)
            m_SkippedMissing = m_HadKey && m_OriginalObject == null;
            if (m_SkippedMissing)
                Assert.Ignore($"The project's tool define table registration ({ToolDefineSettingsStore.ConfigKey}) is Missing. Fix it in Build Manager before running these tests.");
            ToolDefineSettingsStore.Unregister();
            AssetDatabase.DeleteAsset(ROOT);
            AssetDatabase.CreateFolder("Assets", "__HBToolDefineTests");
        }

        [TearDown]
        public void RestoreRegistration()
        {
            if (m_SkippedMissing) return;
            ToolDefineSettingsStore.Unregister();
            if (m_HadKey && m_OriginalObject != null)
                EditorBuildSettings.AddConfigObject(ToolDefineSettingsStore.ConfigKey, m_OriginalObject, true);
            AssetDatabase.DeleteAsset(ROOT);
        }

        protected static ToolDefineSettings NewTable(string name = "Table.asset") =>
            ToolDefineSettingsStore.CreateAndRegister($"{ROOT}/{name}");

        /// <summary> 브랜치 병합으로 생긴 중복 행 흉내 (직렬화 필드에 직접 넣는다) </summary>
        protected static void AddRawRow(ToolDefineSettings table, string toolId)
        {
            var so = new SerializedObject(table);
            var rows = so.FindProperty("m_Rows");
            rows.arraySize++;
            rows.GetArrayElementAtIndex(rows.arraySize - 1).FindPropertyRelative(nameof(ToolDefineSettings.Row.ToolId)).stringValue = toolId;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    public class ToolDefineStoreTests : ToolDefineAssetFixture
    {
        [TestCase("Assets/Table.asset", true)]
        [TestCase("Assets/Resources.asset", true)]          // 파일 이름은 보지 않는다
        [TestCase("Assets\\Sub\\Table.asset", true)]       // 역슬래시는 정규화
        [TestCase("Assets/a/Resources/x.asset", false)]
        [TestCase("Assets/a/resources/x.asset", false)]
        [TestCase("Assets/a/../Resources/x.asset", false)]
        [TestCase("Assets//x.asset", false)]
        [TestCase("Packages/com.x/x.asset", false)]
        [TestCase("Assets/x.json", false)]
        [TestCase("", false)]
        public void IsAllowedPath(string path, bool expected) =>
            Assert.AreEqual(expected, ToolDefineSettingsStore.IsAllowedPath(path, out _));

        [Test]
        public void States_Unregistered_Valid_Missing_InvalidLocation()
        {
            Assert.AreEqual(EToolDefineSettingsState.Unregistered, ToolDefineSettingsStore.Load(out _));

            var table = NewTable();
            Assert.AreEqual(EToolDefineSettingsState.Valid, ToolDefineSettingsStore.Load(out var loaded));
            Assert.AreSame(table, loaded);

            AssetDatabase.DeleteAsset($"{ROOT}/Table.asset");
            Assert.AreEqual(EToolDefineSettingsState.Missing, ToolDefineSettingsStore.Load(out _));

            AssetDatabase.CreateFolder(ROOT, "Resources");
            var inResources = ScriptableObject.CreateInstance<ToolDefineSettings>();
            AssetDatabase.CreateAsset(inResources, $"{ROOT}/Resources/T.asset");
            EditorBuildSettings.AddConfigObject(ToolDefineSettingsStore.ConfigKey, inResources, true);   // Register는 막으므로 직접
            Assert.AreEqual(EToolDefineSettingsState.InvalidLocation, ToolDefineSettingsStore.Load(out _));

            ToolDefineSettingsStore.Unregister();
            Assert.AreEqual(EToolDefineSettingsState.Unregistered, ToolDefineSettingsStore.Load(out _));
        }

        [Test]
        public void CreateAndRegister_SamePath_ReusesExistingTable_CreatesFolders()
        {
            var first = ToolDefineSettingsStore.CreateAndRegister($"{ROOT}/A/B/Table.asset");
            ToolDefineSettingsStore.Unregister();
            var second = ToolDefineSettingsStore.CreateAndRegister($"{ROOT}/A/B/Table.asset");
            Assert.AreSame(first, second);
        }

        [Test]
        public void CreateAndRegister_OtherTypeOrBrokenFile_NotOverwritten()
        {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<ProjectDefine>(), $"{ROOT}/Other.asset");
            Assert.Throws<InvalidOperationException>(() => ToolDefineSettingsStore.CreateAndRegister($"{ROOT}/Other.asset"));
            Assert.IsInstanceOf<ProjectDefine>(AssetDatabase.LoadMainAssetAtPath($"{ROOT}/Other.asset"));

            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;   // 깨진 파일 임포트 오류 로그
            File.WriteAllText($"{ROOT}/Broken.asset", "not yaml");
            AssetDatabase.ImportAsset($"{ROOT}/Broken.asset");
            Assert.Throws<InvalidOperationException>(() => ToolDefineSettingsStore.CreateAndRegister($"{ROOT}/Broken.asset"));
            Assert.AreEqual("not yaml", File.ReadAllText($"{ROOT}/Broken.asset"));
            Assert.AreEqual(EToolDefineSettingsState.Unregistered, ToolDefineSettingsStore.Load(out _));
        }

        [Test]
        public void Register_RejectsSubAsset_AndBadLocation()
        {
            var main = NewTable();
            ToolDefineSettingsStore.Unregister();
            var sub = ScriptableObject.CreateInstance<ToolDefineSettings>();
            AssetDatabase.AddObjectToAsset(sub, main);
            Assert.Throws<InvalidOperationException>(() => ToolDefineSettingsStore.Register(sub));

            AssetDatabase.CreateFolder(ROOT, "Resources");
            var inResources = ScriptableObject.CreateInstance<ToolDefineSettings>();
            AssetDatabase.CreateAsset(inResources, $"{ROOT}/Resources/T.asset");
            Assert.Throws<InvalidOperationException>(() => ToolDefineSettingsStore.Register(inResources));
            Assert.AreEqual(EToolDefineSettingsState.Unregistered, ToolDefineSettingsStore.Load(out _));
        }

        [Test]
        public void Rows_DuplicateAndEmpty_ValidateAndClean()
        {
            var table = NewTable();
            AddRawRow(table, "a.tool");
            AddRawRow(table, "a.tool");
            AddRawRow(table, "");
            Assert.AreEqual(2, table.ValidateRows().Count);
            Assert.IsTrue(table.RemoveInvalidRows());
            Assert.AreEqual(0, table.ValidateRows().Count);
            // 등록이 설치된 툴 행도 넣으므로 시험 행만 센다
            Assert.AreEqual(1, table.Rows.Count(r => r.ToolId == "a.tool" || string.IsNullOrEmpty(r.ToolId)));
        }

        [Test]
        public void SyncDeclarations_AddsDefaultRow_UpdatesOwnedSymbols_NoChangeWhenSame()
        {
            var table = NewTable();
            var tools = ToolDefineRegistry.Collect(new[] { typeof(FakeCheatProvider), typeof(FakePerfProvider) }, BuildTarget.Android).Tools;
            Assert.IsTrue(table.NeedsDeclarationSync(tools));
            Assert.IsTrue(table.SyncDeclarations(tools));
            Assert.IsTrue(EditorUtility.IsDirty(table));
            var cheat = table.FindRow("test.cheat");
            Assert.IsTrue(cheat.DevPc && cheat.DevMobile && cheat.QaPc && cheat.QaMobile);
            Assert.IsFalse(table.FindRow("test.perf").DevPc);
            CollectionAssert.AreEqual(new[] { "T_CHEAT", "T_CHEAT_EXTRA" }, cheat.LastOwnedSymbols);

            cheat.DevPc = false;   // 사용자가 끈 값은 다시 맞춰도 유지
            Assert.IsFalse(table.NeedsDeclarationSync(tools));
            Assert.IsFalse(table.SyncDeclarations(tools));
            Assert.IsFalse(table.FindRow("test.cheat").DevPc);
        }

        [TestCase(false, false, false, false, true)]
        [TestCase(true, false, false, false, false)]
        [TestCase(false, true, false, false, false)]
        [TestCase(false, false, true, false, false)]
        [TestCase(false, false, false, true, false)]
        public void CanAutoSyncNow(bool batch, bool compiling, bool updating, bool playMode, bool expected) =>
            Assert.AreEqual(expected, ToolDefineSettingsStore.CanAutoSyncNow(batch, compiling, updating, playMode));
    }
}
