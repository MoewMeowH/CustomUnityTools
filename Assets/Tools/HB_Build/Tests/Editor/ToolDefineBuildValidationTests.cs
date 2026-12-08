using System;
using System.Linq;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace HB.CustomBuild.Tests
{
    /// <summary> 4절 실패 · 경고 표: 빌드 시작 검사 · 심볼 스텝 · BuildPlayer 직전 검사 (BuildContext를 직접 만들어 부른다) </summary>
    public class ToolDefineBuildValidationTests : ToolDefineAssetFixture
    {
        private static readonly NamedBuildTarget s_Standalone = NamedBuildTarget.Standalone;
        private string[] m_OriginalDefines;

        [SetUp]
        public void SaveDefines() => PlayerSettings.GetScriptingDefineSymbols(s_Standalone, out m_OriginalDefines);

        [TearDown]
        public void RestoreDefines() => PlayerSettings.SetScriptingDefineSymbols(s_Standalone, m_OriginalDefines);

        private static ToolDefineSnapshot Fakes(params Type[] extra) =>
            ToolDefineRegistry.Collect(new[] { typeof(FakeCheatProvider), typeof(FakePerfProvider) }.Concat(extra), BuildTarget.StandaloneWindows64);

        private static BuildContext Context(EBuildType type, ProjectDefine container = null, params string[] liveToolIds)
        {
            var c = new BuildContext { Target = BuildTarget.StandaloneWindows64, TargetGroup = BuildTargetGroup.Standalone, BuildType = type };
            if (container != null) c.SetCustomData("ProjectDefine", container);
            foreach (string id in liveToolIds) c.LiveToolIds.Add(id);
            return c;
        }

        private static ProjectDefine Container(EBuildType type, params string[] defines)
        {
            var d = ScriptableObject.CreateInstance<ProjectDefine>();
            d.SetDefineArray(type, EPlatformType.PC, defines);
            return d;
        }

        private static void AssertFails(Action action, string contains)
        {
            var ex = Assert.Throws<JenkinsBuildException>(() => action());
            StringAssert.Contains(contains, ex.Message);
        }

        [Test]
        public void Missing_And_InvalidLocation_FailEveryBuild()
        {
            NewTable();
            AssetDatabase.DeleteAsset($"{ROOT}/Table.asset");
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.DEV), Fakes()), "missing");

            AssetDatabase.CreateFolder(ROOT, "Resources");
            var t = ScriptableObject.CreateInstance<ToolDefineSettings>();
            AssetDatabase.CreateAsset(t, $"{ROOT}/Resources/T.asset");
            EditorBuildSettings.AddConfigObject(ToolDefineSettingsStore.ConfigKey, t, true);
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.QA), Fakes()), "Resources");
        }

        [Test]
        public void Unregistered_DevBuild_NotApplied_DeclarationErrorsIgnored()
        {
            var c = Context(EBuildType.DEV);
            ToolDefineBuildValidation.ValidateStart(c, Fakes(typeof(NullDeclarationProvider)));
            Assert.IsFalse(c.ToolDefines.Apply);
            CollectionAssert.IsEmpty(c.Warnings);
        }

        [Test]
        public void Unregistered_LiveToolIds_Fails()
        {
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE), "test.perf"), Fakes()), "registered tool define table");
        }

        [Test]
        public void LiveContainerForbiddenSymbol_FailsEvenUnregistered_AndWhenDeclarationConflicts()
        {
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE, "LIVE", "T_CHEAT")), Fakes()), "T_CHEAT");
            // 다른 선언과 충돌해 Fake Cheat가 빠져도 막는다
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE, "T_CHEAT_EXTRA")), Fakes(typeof(ConflictingProvider))), "T_CHEAT_EXTRA");
            // 허용 툴 심볼은 시작 검사에서 막지 않는다
            ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE, "T_PERF")), Fakes());
        }

        [Test]
        public void Valid_RowErrors_Fail_StepDisabled_WarnsOnly()
        {
            var table = NewTable();
            AddRawRow(table, "a.tool");
            AddRawRow(table, "a.tool");
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.DEV), Fakes()), "rows are invalid");

            var disabled = Context(EBuildType.QA);
            disabled.DisabledStepIds.Add(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            ToolDefineBuildValidation.ValidateStart(disabled, Fakes());
            Assert.IsFalse(disabled.ToolDefines.Apply);
            Assert.AreEqual(1, disabled.Warnings.Count);
        }

        [Test]
        public void Valid_DeclarationErrors_Fail()
        {
            NewTable();
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.DEV), Fakes(typeof(NullDeclarationProvider))), "declarations are invalid");
        }

        [Test]
        public void Live_InvalidLiveToolIds_Fail()
        {
            NewTable();
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE), "test.unknown"), Fakes()), "not an installed tool");
            AssertFails(() => ToolDefineBuildValidation.ValidateStart(Context(EBuildType.LIVE, Container(EBuildType.LIVE), "test.cheat"), Fakes()), "must never ship");
            var ok = Context(EBuildType.LIVE, Container(EBuildType.LIVE), "test.perf");
            ToolDefineBuildValidation.ValidateStart(ok, Fakes());
            Assert.IsTrue(ok.IsLiveToolBuild);
        }

        [Test]
        public void ConfigDefinesStep_AppliesTable_ThenBeforeBuildPlayerPasses()
        {
            NewTable();
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME", "T_PERF"));
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            new PreBuildStep_ConfigDefines().OnPreBuild(c);

            PlayerSettings.GetScriptingDefineSymbols(s_Standalone, out string[] applied);
            CollectionAssert.AreEqual(new[] { "GAME", "T_CHEAT" }, applied);   // Perf 기본 끔, 컨테이너의 T_PERF는 빼고 경고
            Assert.AreEqual(1, c.Warnings.Count);
            ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c);
        }

        [Test]
        public void ConfigDefinesStep_Unregistered_AppliesContainerAsBefore()
        {
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME", "T_PERF"));
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            PlayerSettings.GetScriptingDefineSymbols(s_Standalone, out string[] applied);
            CollectionAssert.AreEqual(new[] { "GAME", "T_PERF" }, applied);
            ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c);
        }

        [Test]
        public void BeforeBuildPlayer_StepChangedLiveToolIdsOrBuildType_Fails_EvenUnregistered()
        {
            var c = Context(EBuildType.LIVE, Container(EBuildType.LIVE));
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            c.LiveToolIds.Add("test.perf");
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c), "Live Tool list");

            var d = Context(EBuildType.DEV);
            ToolDefineBuildValidation.ValidateStart(d, Fakes());
            d.BuildType = EBuildType.QA;
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(d), "build type");
        }

        [Test]
        public void BeforeBuildPlayer_TableNotApplied_Fails()
        {
            NewTable();
            var c = Context(EBuildType.DEV);
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c), "did not apply");
        }

        [Test]
        public void BeforeBuildPlayer_LaterStepChangedSymbols_Fails()
        {
            NewTable();
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME"));
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, new[] { "GAME", "T_PERF" });   // 뒤 스텝이 켬 + T_CHEAT 뺌
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c), "T_PERF");
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c), "T_CHEAT");
        }

        [Test]
        public void BeforeBuildPlayer_ExtraScriptingDefinesTurnOnOffTool_Fails_OnTool_Passes()
        {
            NewTable();
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV));
            ToolDefineBuildValidation.ValidateStart(c, Fakes());
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            c.PlayerOptions.extraScriptingDefines = new[] { "T_CHEAT", "UNRELATED" };
            ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c);   // 표에서 켠 심볼 · 관리 밖 심볼은 통과
            c.PlayerOptions.extraScriptingDefines = new[] { "T_PERF" };
            AssertFails(() => ToolDefineBuildValidation.ValidateBeforeBuildPlayer(c), "extraScriptingDefines");
        }
    }
}
