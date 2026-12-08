using System.IO;
using HB.Cheat.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace HB.Cheat.Tests
{
    /// <summary>치트 심볼 하나로 합치기: 옛 프로젝트 심볼 정리 (Player Settings · HB_Build DefineContainer)</summary>
    public class CheatDefineMergeTests
    {
        // ── 옛 심볼 정리 ──

        [Test]
        public void WithoutLegacy_RemovesOnlyWhenCoreIsAlsoOn()
        {
            CollectionAssert.AreEqual(new[] { "A", "HB_CHEAT" }, CheatDefineMigration.WithoutLegacy(new[] { "A", "DEV_CHEAT", "HB_CHEAT" }, "DEV_CHEAT"));
            Assert.IsNull(CheatDefineMigration.WithoutLegacy(new[] { "A", "DEV_CHEAT" }, "DEV_CHEAT"), "HB_CHEAT 없이 쓰는 옛 이름은 치트 밖 용도일 수 있다");
            Assert.IsNull(CheatDefineMigration.WithoutLegacy(new[] { "HB_CHEAT" }, "DEV_CHEAT"));
            Assert.IsNull(CheatDefineMigration.WithoutLegacy(null, "DEV_CHEAT"));
            Assert.IsNull(CheatDefineMigration.WithoutLegacy(new[] { "HB_CHEAT", "DEV_CHEAT" }, null));
        }

        [TestCase("#if DEV_CHEAT", true)]
        [TestCase("  #if DEV_CHEAT && UNITY_EDITOR", true)]
        [TestCase("#elif !DEV_CHEAT", true)]
        [TestCase("# if (DEV_CHEAT)", true)]
        [TestCase("#if DEV_CHEATX", false)]
        [TestCase("#if MY_DEV_CHEAT", false)]
        [TestCase("// #if DEV_CHEAT", false)]
        [TestCase("var s = \"DEV_CHEAT\";", false)]
        [TestCase("#endif // DEV_CHEAT", false)]
        public void IsGuardLine_MatchesWholeSymbolInIfOrElif(string line, bool expected)
        {
            Assert.AreEqual(expected, CheatDefineMigration.IsGuardLine(line, "DEV_CHEAT"));
        }

        [TestCase("[Conditional(\"DEV_CHEAT\")]", true)]
        [TestCase("[System.Diagnostics.Conditional( \"DEV_CHEAT\" )]", true)]
        [TestCase("[ConditionalAttribute(\"DEV_CHEAT\")]", true)]
        [TestCase("[Conditional(\"DEV_CHEATX\")]", false)]
        [TestCase("[Conditional(\"UNITY_EDITOR\")]", false)]
        public void IsConditionalLine_MatchesConditionalAttribute(string line, bool expected)
        {
            Assert.AreEqual(expected, CheatDefineMigration.IsConditionalLine(line, "DEV_CHEAT"));
        }

        [Test]
        public void AsmdefRequires_ChecksDefineConstraintsOnly()
        {
            Assert.IsTrue(CheatDefineMigration.AsmdefRequires("{\"defineConstraints\":[\"HB_CHEAT || DEV_CHEAT\"]}", "DEV_CHEAT"), "식 안의 이름");
            Assert.IsFalse(CheatDefineMigration.AsmdefRequires("{\"defineConstraints\":[\"HB_CHEAT || DEV_CHEATX\"]}", "DEV_CHEAT"));
            Assert.IsTrue(CheatDefineMigration.AsmdefRequires("{\"defineConstraints\":[\"HB_CHEAT\",\" DEV_CHEAT \"]}", "DEV_CHEAT"));
            Assert.IsFalse(CheatDefineMigration.AsmdefRequires("{\"defineConstraints\":[\"!DEV_CHEAT\"]}", "DEV_CHEAT"));
            Assert.IsFalse(CheatDefineMigration.AsmdefRequires("{\"versionDefines\":[{\"define\":\"DEV_CHEAT\"}]}", "DEV_CHEAT"));
            Assert.IsFalse(CheatDefineMigration.AsmdefRequires("not json", "DEV_CHEAT"));
        }

        // ── 실제 ProjectDefine 에셋 (HB_Build가 있을 때만) ──

        private const string TempFolder = "Assets/__HBCheatMergeTestTmp";

        // 앞 실행이 비정상 종료돼 남은 폴더가 있으면 CreateFolder가 다른 이름을 만든다 → 시작 전에도 지운다
        [SetUp]
        public void SetUp() => DeleteTempFolder();

        [TearDown]
        public void TearDown() => DeleteTempFolder();

        private static void DeleteTempFolder()
        {
            if (AssetDatabase.IsValidFolder(TempFolder)) AssetDatabase.DeleteAsset(TempFolder);
        }

        [Test]
        public void RewriteEntries_ReadsAndWritesProjectDefineAsset()
        {
            var type = CheatDefineMigration.ProjectDefineType;
            if (type == null) Assert.Ignore("HB_Build (ProjectDefine) is not in this project.");

            AssetDatabase.CreateFolder("Assets", Path.GetFileName(TempFolder));
            string path = TempFolder + "/DefineContainer.asset";
            var asset = ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(asset, path);

            using (var so = new SerializedObject(asset))
            {
                var list = so.FindProperty("m_DefineContainer");
                list.arraySize = 2;
                SetEntry(list.GetArrayElementAtIndex(0), "DEV", "PC", "A", "DEV_CHEAT", "HB_CHEAT");
                SetEntry(list.GetArrayElementAtIndex(1), "LIVE", "MOBILE", "DEV_CHEAT", "B");
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            // 다른 DefineContainer 에셋은 건드리지 않도록 이 경로만 옛 심볼 정리 규칙을 적용한다
            var seen = new System.Collections.Generic.List<string>();
            int changed = CheatDefineMigration.RewriteEntries((p, buildType, platformType, defines) =>
            {
                if (p != path) return null;
                seen.Add($"{buildType}/{platformType}");
                return CheatDefineMigration.WithoutLegacy(defines, "DEV_CHEAT");
            });

            Assert.AreEqual(1, changed, "HB_CHEAT와 함께 있는 항목만 고친다");
            CollectionAssert.AreEqual(new[] { "DEV/PC", "LIVE/MOBILE" }, seen, "항목의 BuildType · PlatformType 이름을 넘긴다");

            using (var so = new SerializedObject(AssetDatabase.LoadAssetAtPath(path, type)))
            {
                var list = so.FindProperty("m_DefineContainer");
                CollectionAssert.AreEqual(new[] { "A", "HB_CHEAT" }, ReadEntry(list.GetArrayElementAtIndex(0)));
                CollectionAssert.AreEqual(new[] { "DEV_CHEAT", "B" }, ReadEntry(list.GetArrayElementAtIndex(1)));
            }
        }

        private static void SetEntry(SerializedProperty entry, string buildType, string platformType, params string[] defines)
        {
            var bt = entry.FindPropertyRelative("BuildType");
            bt.enumValueIndex = System.Array.IndexOf(bt.enumNames, buildType);
            var pt = entry.FindPropertyRelative("PlatformType");
            pt.enumValueIndex = System.Array.IndexOf(pt.enumNames, platformType);
            var arr = entry.FindPropertyRelative("DefineArr");
            arr.arraySize = defines.Length;
            for (int i = 0; i < defines.Length; i++) arr.GetArrayElementAtIndex(i).stringValue = defines[i];
        }

        private static string[] ReadEntry(SerializedProperty entry)
        {
            var arr = entry.FindPropertyRelative("DefineArr");
            var result = new string[arr.arraySize];
            for (int i = 0; i < result.Length; i++) result[i] = arr.GetArrayElementAtIndex(i).stringValue;
            return result;
        }
    }
}
