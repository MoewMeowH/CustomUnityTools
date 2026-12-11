using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace HB.CustomBuild.Tests
{
    /// <summary> 빌드 플래그: -buildFlags 해석 · 정의 검사 · 값 계산 · 심볼 적용 · 시작 / 직전 검사 · 되돌리기 등록 · Jenkinsfile 조각 </summary>
    public class BuildFlagTests
    {
        private static readonly NamedBuildTarget s_Standalone = NamedBuildTarget.Standalone;
        private string[] m_OriginalDefines;
        // 인스턴스 필드 (Unity 7은 정적 필드에 AutoStaticsCleanup 표시를 요구함)
        private readonly System.Reflection.FieldInfo m_ArgsField = typeof(BuildHelper).GetField("s_Args", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        private object m_SavedArgs;
        private readonly List<UnityEngine.Object> m_Created = new List<UnityEngine.Object>();

        [SetUp]
        public void SaveState()
        {
            PlayerSettings.GetScriptingDefineSymbols(s_Standalone, out m_OriginalDefines);
            Assert.IsNotNull(m_ArgsField, "BuildHelper.s_Args not found (renamed?)");
            m_SavedArgs = m_ArgsField.GetValue(null);
        }

        [TearDown]
        public void RestoreState()
        {
            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, m_OriginalDefines);
            m_ArgsField.SetValue(null, m_SavedArgs);
            foreach (var o in m_Created)
                if (o != null) UnityEngine.Object.DestroyImmediate(o);
            m_Created.Clear();
        }

        private static HBBuildFlagSettings.Flag F(string name, string symbol = null) =>
            new HBBuildFlagSettings.Flag { Name = name, Symbol = symbol };

        private static HBBuildProfile.BuildFlagValue V(string name, bool value) =>
            new HBBuildProfile.BuildFlagValue { Name = name, Value = value };

        private static BuildContext Context(EBuildType type, ProjectDefine container = null, params HBBuildProfile.BuildFlagValue[] values)
        {
            var c = new BuildContext { Target = BuildTarget.StandaloneWindows64, TargetGroup = BuildTargetGroup.Standalone, BuildType = type };
            if (container != null) c.SetCustomData("ProjectDefine", container);
            c.ProfileFlagValues.AddRange(values);
            return c;
        }

        private ProjectDefine Container(EBuildType type, params string[] defines)
        {
            var d = ScriptableObject.CreateInstance<ProjectDefine>();
            m_Created.Add(d);
            d.SetDefineArray(type, EPlatformType.PC, defines);
            return d;
        }

        private static void AssertFails(Action action, string contains)
        {
            var ex = Assert.Throws<JenkinsBuildException>(() => action());
            StringAssert.Contains(contains, ex.Message);
        }

        private static string[] CurrentDefines()
        {
            PlayerSettings.GetScriptingDefineSymbols(s_Standalone, out string[] d);
            return d;
        }

        // ---- -buildFlags 해석 ----

        [Test]
        public void ParseCli_ReadsNameValuePairs()
        {
            Assert.IsTrue(BuildFlagResolver.TryParseCli(" BuiltInTable=true , Foo=False,", out var v, out _));
            Assert.AreEqual(2, v.Count);
            Assert.IsTrue(v["builtintable"]);
            Assert.IsFalse(v["Foo"]);
        }

        [TestCase("BuiltInTable", "Name=true")]
        [TestCase("BuiltInTable=yes", "true or false")]
        [TestCase("1Bad=true", "not a valid flag name")]
        [TestCase("A=true,a=false", "more than once")]
        [TestCase("=true", "Name=true")]
        public void ParseCli_RejectsBadInput(string raw, string contains)
        {
            Assert.IsFalse(BuildFlagResolver.TryParseCli(raw, out var v, out string error));
            Assert.AreEqual(0, v.Count);
            StringAssert.Contains(contains, error);
        }

        // ---- 정의 검사 ----

        [Test]
        public void ValidateDefinitions_FindsBadNamesSymbolsDuplicatesAndToolSymbols()
        {
            var errors = HBBuildFlagSettings.ValidateDefinitions(new[]
            {
                F("Good", "GOOD"), F("good"), F("9Bad"), F("Sym", "BAD-SYM"), F("Dup", "GOOD"), F("Tool", "HB_CHEAT"), F("NoSymbol", ""),
            }, new[] { "HB_CHEAT" });
            Assert.AreEqual(5, errors.Count, string.Join("\n", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("duplicate name")));
            Assert.IsTrue(errors.Any(e => e.Contains("'9Bad'")));
            Assert.IsTrue(errors.Any(e => e.Contains("BAD-SYM")));
            Assert.IsTrue(errors.Any(e => e.Contains("used by another flag")));
            Assert.IsTrue(errors.Any(e => e.Contains("belongs to a tool")));
        }

        // ---- 값 계산 ----

        private static readonly HBBuildFlagSettings.Flag[] s_Defs = { F("BuiltInTable", "BUILT_IN_TABLE"), F("Verbose") };

        [Test]
        public void Resolve_DefaultsFalse_ProfileThenCli()
        {
            var r = BuildFlagResolver.Resolve(s_Defs, new[] { V("builtintable", true) },
                new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["Verbose"] = true, ["BuiltInTable"] = false }, false, false);
            Assert.IsEmpty(r.Errors);
            Assert.IsEmpty(r.Warnings);
            Assert.IsFalse(r.Values["BuiltInTable"]);
            Assert.IsTrue(r.Values["Verbose"]);
            Assert.IsTrue(r.Logs.Any(l => l.Contains("Flag BuiltInTable: true -> false")));
        }

        [Test]
        public void Resolve_UnknownProfileName_WarnsLocally_FailsStrict()
        {
            var local = BuildFlagResolver.Resolve(s_Defs, new[] { V("Old", true) }, null, false, false);
            Assert.IsEmpty(local.Errors);
            Assert.AreEqual(1, local.Warnings.Count);

            var strict = BuildFlagResolver.Resolve(s_Defs, new[] { V("Old", true) }, null, true, false);
            Assert.AreEqual(1, strict.Errors.Count);
            StringAssert.Contains("Old", strict.Errors[0]);
        }

        [Test]
        public void Resolve_DuplicateProfileName_And_UnknownCliName_Fail()
        {
            var dup = BuildFlagResolver.Resolve(s_Defs, new[] { V("Verbose", true), V("VERBOSE", false) }, null, false, false);
            Assert.IsTrue(dup.Errors.Any(e => e.Contains("more than once")));

            var cli = BuildFlagResolver.Resolve(s_Defs, null, new Dictionary<string, bool> { ["Nope"] = true }, false, false);
            Assert.IsTrue(cli.Errors.Any(e => e.Contains("'Nope'")));
        }

        [Test]
        public void Resolve_LiveOverrideThatChangesValue_Warns()
        {
            var same = BuildFlagResolver.Resolve(s_Defs, new[] { V("Verbose", true) }, new Dictionary<string, bool> { ["Verbose"] = true }, true, true);
            Assert.IsEmpty(same.Warnings);

            var changed = BuildFlagResolver.Resolve(s_Defs, new[] { V("Verbose", true) }, new Dictionary<string, bool> { ["Verbose"] = false }, true, true);
            Assert.AreEqual(1, changed.Warnings.Count);
            StringAssert.Contains("LIVE", changed.Warnings[0]);
        }

        // ---- 심볼 계산 ----

        [Test]
        public void ApplySymbols_RemovesFlagSymbols_AddsOnes()
        {
            var defs = new[] { F("A", "SYM_A"), F("B", "SYM_B"), F("C") };
            var values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["A"] = false, ["B"] = true, ["C"] = true };
            CollectionAssert.AreEqual(new[] { "GAME", "OTHER", "SYM_B" },
                BuildFlagResolver.ApplySymbols(new[] { "GAME", "SYM_A", "OTHER", "GAME", " " }, defs, values));
        }

        // ---- 시작 검사 · 심볼 스텝 · 직전 검사 ----

        [Test]
        public void ValidateStart_CliWithoutDefinitions_Fails()
        {
            var c = Context(EBuildType.DEV);
            c.FlagOverrides = new Dictionary<string, bool> { ["BuiltInTable"] = true };
            AssertFails(() => BuildFlagBuildValidation.ValidateStart(c, Array.Empty<HBBuildFlagSettings.Flag>(), Array.Empty<string>(), true), "no build flags are defined");
        }

        [Test]
        public void ValidateStart_InvalidDefinitions_Fail()
        {
            AssertFails(() => BuildFlagBuildValidation.ValidateStart(Context(EBuildType.DEV), new[] { F("Tool", "HB_PERF") }, new[] { "HB_PERF" }, false), "belongs to a tool");
        }

        [Test]
        public void ValidateStart_DefineStepDisabled_WithSymbolFlagOn_Fails_OffIsFine()
        {
            var on = Context(EBuildType.QA, null, V("BuiltInTable", true));
            on.DisabledStepIds.Add(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            AssertFails(() => BuildFlagBuildValidation.ValidateStart(on, s_Defs, Array.Empty<string>(), false), "BUILT_IN_TABLE");

            var off = Context(EBuildType.QA, null, V("Verbose", true));
            off.DisabledStepIds.Add(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            BuildFlagBuildValidation.ValidateStart(off, s_Defs, Array.Empty<string>(), false);
            Assert.IsTrue(off.GetFlag("Verbose"));
        }

        [Test]
        public void GetFlag_AfterStart_ReadsResolvedValues_UnknownThrows()
        {
            var c = Context(EBuildType.DEV, null, V("BuiltInTable", true));
            c.FlagOverrides = new Dictionary<string, bool> { ["Verbose"] = true };
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), true);
            Assert.IsTrue(c.GetFlag("BuiltInTable"));
            Assert.IsTrue(c.GetFlag("verbose"));
            Assert.Throws<KeyNotFoundException>(() => c.GetFlag("BuiltinTabel"));
        }

        [Test]
        public void DefineStep_AppliesFlagSymbols_OverContainer_AndWarns()
        {
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME", "BUILT_IN_TABLE"), V("BuiltInTable", false));
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            CollectionAssert.AreEqual(new[] { "GAME" }, CurrentDefines());
            Assert.IsTrue(c.Warnings.Any(w => w.Contains("BUILT_IN_TABLE")));
            BuildFlagBuildValidation.ValidateBeforeBuildPlayer(c);

            var on = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME"), V("BuiltInTable", true));
            BuildFlagBuildValidation.ValidateStart(on, s_Defs, Array.Empty<string>(), false);
            new PreBuildStep_ConfigDefines().OnPreBuild(on);
            CollectionAssert.AreEqual(new[] { "GAME", "BUILT_IN_TABLE" }, CurrentDefines());
            Assert.IsEmpty(on.Warnings);
            BuildFlagBuildValidation.ValidateBeforeBuildPlayer(on);
        }

        [Test]
        public void DefineStep_WithoutContainer_StillAppliesFlagSymbols()
        {
            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, new[] { "EDITOR_ONLY" });
            var c = Context(EBuildType.DEV, null, V("BuiltInTable", true));
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            CollectionAssert.AreEqual(new[] { "EDITOR_ONLY", "BUILT_IN_TABLE" }, CurrentDefines());
        }

        [Test]
        public void BeforeBuildPlayer_LaterStepChangedFlagSymbols_Fails()
        {
            var c = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME"), V("BuiltInTable", true));
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            new PreBuildStep_ConfigDefines().OnPreBuild(c);
            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, new[] { "GAME" });
            AssertFails(() => BuildFlagBuildValidation.ValidateBeforeBuildPlayer(c), "BUILT_IN_TABLE");

            var off = Context(EBuildType.DEV, Container(EBuildType.DEV, "GAME"));
            BuildFlagBuildValidation.ValidateStart(off, s_Defs, Array.Empty<string>(), false);
            new PreBuildStep_ConfigDefines().OnPreBuild(off);
            off.PlayerOptions.extraScriptingDefines = new[] { "BUILT_IN_TABLE" };
            AssertFails(() => BuildFlagBuildValidation.ValidateBeforeBuildPlayer(off), "extraScriptingDefines");
        }

        [Test]
        public void BeforeBuildPlayer_StepThatSkippedBase_Fails()
        {
            var c = Context(EBuildType.DEV, null, V("BuiltInTable", true));
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            AssertFails(() => BuildFlagBuildValidation.ValidateBeforeBuildPlayer(c), "did not apply");
        }

        [Test]
        public void DefineStepDisabled_OffFlagSymbolLeftInPlayerSettings_Warns()
        {
            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, new[] { "GAME", "BUILT_IN_TABLE" });
            var c = Context(EBuildType.QA, null, V("BuiltInTable", false));
            c.DisabledStepIds.Add(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            Assert.IsTrue(c.Warnings.Any(w => w.Contains("BUILT_IN_TABLE")));

            PlayerSettings.SetScriptingDefineSymbols(s_Standalone, new[] { "GAME" });
            var clean = Context(EBuildType.QA, null, V("BuiltInTable", false));
            clean.DisabledStepIds.Add(PreBuildStep_ConfigDefines.FIXED_STEP_ID);
            BuildFlagBuildValidation.ValidateStart(clean, s_Defs, Array.Empty<string>(), false);
            Assert.IsEmpty(clean.Warnings);
        }

        [Test]
        public void ToolSymbols_IncludeToolTableLastOwnedSymbols()
        {
            var table = ScriptableObject.CreateInstance<ToolDefineSettings>();
            m_Created.Add(table);
            var so = new SerializedObject(table);
            var rows = so.FindProperty("m_Rows");
            rows.arraySize = 1;
            var owned = rows.GetArrayElementAtIndex(0).FindPropertyRelative(nameof(ToolDefineSettings.Row.LastOwnedSymbols));
            owned.arraySize = 1;
            owned.GetArrayElementAtIndex(0).stringValue = "OLD_TOOL";
            so.ApplyModifiedPropertiesWithoutUndo();

            var symbols = BuildFlagBuildValidation.ToolSymbols(null, table);
            CollectionAssert.Contains(symbols, "OLD_TOOL");
            var errors = HBBuildFlagSettings.ValidateDefinitions(new[] { F("Old", "OLD_TOOL") }, symbols);
            Assert.IsTrue(errors.Any(e => e.Contains("belongs to a tool")));
        }

        [Test]
        public void Flags_AreReadOnlyCopy()
        {
            var c = Context(EBuildType.DEV, null, V("Verbose", true));
            BuildFlagBuildValidation.ValidateStart(c, s_Defs, Array.Empty<string>(), false);
            Assert.IsNotInstanceOf<Dictionary<string, bool>>(c.Flags);
        }

        // ---- CLI → 컨텍스트 ----

        [Test]
        public void CommandLine_BuildFlags_ReachContext_BadValueFails()
        {
            m_ArgsField.SetValue(null, new List<string> { "Unity.exe", "-buildFlags", "BuiltInTable=true,Verbose=false" });
            var c = Context(EBuildType.DEV);
            AbsBuild.ApplyCommandLineOverrides(c);
            Assert.IsTrue(c.FlagOverrides["builtintable"]);
            Assert.IsFalse(c.FlagOverrides["Verbose"]);

            m_ArgsField.SetValue(null, new List<string> { "Unity.exe", "-buildFlags", "BuiltInTable=yes" });
            AssertFails(() => AbsBuild.ApplyCommandLineOverrides(Context(EBuildType.DEV)), "-buildFlags");

            m_ArgsField.SetValue(null, new List<string> { "Unity.exe", "-buildFlags", "-devBuild", "true" });
            var empty = Context(EBuildType.DEV);
            AbsBuild.ApplyCommandLineOverrides(empty);
            Assert.IsNull(empty.FlagOverrides);
        }

        // ---- 되돌리기 등록 ----

        [Test]
        public void RegisteredRestores_RunInReverse_ContinueAfterFailure_ThenClose()
        {
            var c = new BuildContext();
            var order = new List<string>();
            c.RegisterRestore("first", () => order.Add("first"));
            c.RegisterRestore("broken", () => throw new InvalidOperationException("boom"));
            c.RegisterRestore("last", () => order.Add("last"));

            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("boom"));
            string error = c.RunRegisteredRestores();

            CollectionAssert.AreEqual(new[] { "last", "first" }, order);
            StringAssert.Contains("broken", error);
            Assert.Throws<InvalidOperationException>(() => c.RegisterRestore("late", () => { }));
        }

        [Test]
        public void RegisteredRestores_NoneOrAllSucceed_ReturnNull()
        {
            Assert.IsNull(new BuildContext().RunRegisteredRestores());
            var c = new BuildContext();
            c.RegisterRestore("ok", () => { });
            Assert.IsNull(c.RunRegisteredRestores());
        }

        // ---- Jenkinsfile 조각 ----

        [Test]
        public void Jenkinsfile_HasFlagParameters_AndBuildFlagsOverride()
        {
            var defs = new[] { F("BuiltInTable", "BUILT_IN_TABLE"), F("Verbose") };
            var parameters = new StringBuilder();
            ProjectBuild.AppendBuildFlagParameters(parameters, defs);
            StringAssert.Contains("choice(name: 'FLAG_BuiltInTable', choices: ['(profile)', 'true', 'false']", parameters.ToString());
            StringAssert.Contains("FLAG_Verbose", parameters.ToString());

            var body = new StringBuilder();
            ProjectBuild.AppendBuildFlagOverrides(body, defs);
            string text = body.ToString();
            StringAssert.Contains("if (params.FLAG_BuiltInTable && params.FLAG_BuiltInTable != '(profile)') flagOverrides << \"BuiltInTable=${params.FLAG_BuiltInTable}\"", text);
            StringAssert.Contains("if (!(params.FLAG_BuiltInTable in [null, '(profile)', 'true', 'false'])) error(", text);
            StringAssert.Contains("if (flagOverrides) overrides << \"-buildFlags \\\"${flagOverrides.join(',')}\\\"\"", text);

            var none = new StringBuilder();
            ProjectBuild.AppendBuildFlagOverrides(none, Array.Empty<HBBuildFlagSettings.Flag>());
            Assert.AreEqual(0, none.Length);
        }

        // ---- 프로필 ----

        [Test]
        public void Profile_CopiesFlagValues_AndOldProfilesHaveNone()
        {
            var p = ScriptableObject.CreateInstance<HBBuildProfile>();
            try
            {
                p.Scenes = new List<string> { "Assets/Fake.unity" };
                Assert.AreEqual(0, p.ToBuildContext().ProfileFlagValues.Count);
                p.FlagValues.Add(V("BuiltInTable", true));
                var c = p.ToBuildContext();
                Assert.AreEqual(1, c.ProfileFlagValues.Count);
                Assert.IsTrue(c.ProfileFlagValues[0].Value);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(p);
            }
        }
    }
}
