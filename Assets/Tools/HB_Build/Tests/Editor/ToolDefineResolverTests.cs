using System.Collections.Generic;
using System.Linq;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.CustomBuild.Tests
{
    public class ToolDefineResolverTests
    {
        private static ToolDefineResolveInput Input(EBuildType type, EPlatformType platform, string[] baseSymbols, bool fromContainer,
            BuildTarget target = BuildTarget.StandaloneWindows64, IReadOnlyList<ToolDefineSettings.Row> rows = null, params string[] liveIds)
        {
            var s = ToolDefineRegistry.Collect(new[] { typeof(FakeCheatProvider), typeof(FakePerfProvider) }, target);
            Assert.IsEmpty(s.Errors);
            return new ToolDefineResolveInput
            {
                BuildType = type, Platform = platform, BaseSymbols = baseSymbols, BaseFromContainer = fromContainer,
                Tools = s.Tools, ActiveCompanions = s.ActiveCompanions,
                Rows = rows ?? new List<ToolDefineSettings.Row>(), LiveToolIds = liveIds,
            };
        }

        private static ToolDefineSettings.Row Row(string id, bool devPc, bool devMobile, bool qaPc, bool qaMobile, params string[] lastOwned) =>
            new ToolDefineSettings.Row { ToolId = id, DevPc = devPc, DevMobile = devMobile, QaPc = qaPc, QaMobile = qaMobile, LastOwnedSymbols = lastOwned.ToList() };

        [Test]
        public void NoRows_UsesDefaults()
        {
            // Fake Cheat 기본 켬, Fake Perf 기본 끔
            var r = ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.PC, new[] { "GAME" }, true));
            CollectionAssert.AreEqual(new[] { "GAME", "T_CHEAT" }, r.Final);
            CollectionAssert.IsEmpty(r.Warnings);
        }

        [Test]
        public void FourCells_SelectByBuildTypeAndPlatform()
        {
            var rows = new[] { Row("test.cheat", true, false, false, true), Row("test.perf", false, true, true, false) };
            CollectionAssert.AreEqual(new[] { "T_CHEAT" }, ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.PC, new string[0], true, rows: rows)).Final);
            CollectionAssert.AreEqual(new[] { "T_PERF" }, ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.MOBILE, new string[0], true, rows: rows)).Final);
            CollectionAssert.AreEqual(new[] { "T_PERF" }, ToolDefineResolver.Resolve(Input(EBuildType.QA, EPlatformType.PC, new string[0], true, rows: rows)).Final);
            CollectionAssert.AreEqual(new[] { "T_CHEAT" }, ToolDefineResolver.Resolve(Input(EBuildType.QA, EPlatformType.MOBILE, new string[0], true, rows: rows)).Final);
        }

        [Test]
        public void ContainerBase_ManagedSymbols_RemovedWithWarning_SavedOffStaysOff()
        {
            var rows = new[] { Row("test.cheat", false, false, false, false) };
            var r = ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.PC, new[] { "A", "T_CHEAT", "B", "A" }, true, rows: rows));
            CollectionAssert.AreEqual(new[] { "A", "B" }, r.Final);   // 순서 유지 · 중복 제거
            Assert.AreEqual(1, r.Warnings.Count);
            StringAssert.Contains("T_CHEAT", r.Warnings[0]);
        }

        [Test]
        public void PlayerSettingsBase_ManagedSymbols_RemovedSilently()
        {
            var r = ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.PC, new[] { "T_PERF", "X" }, false));
            CollectionAssert.AreEqual(new[] { "X", "T_CHEAT" }, r.Final);
            CollectionAssert.IsEmpty(r.Warnings);
        }

        [Test]
        public void UninstalledToolRow_LastOwnedSymbols_RemovedAndNotReadded()
        {
            var rows = new[] { Row("gone.tool", true, true, true, true, "OLD_TOOL", "OLD_TOOL_X") };
            var r = ToolDefineResolver.Resolve(Input(EBuildType.QA, EPlatformType.PC, new[] { "OLD_TOOL", "KEEP" }, false, rows: rows));
            CollectionAssert.AreEqual(new[] { "KEEP", "T_CHEAT" }, r.Final);
            Assert.IsTrue(r.Managed.Contains("OLD_TOOL_X"));
        }

        [Test]
        public void Companion_AddedOnlyWhenProviderReturnsIt()
        {
            var android = ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.MOBILE, new string[0], true, BuildTarget.Android));
            CollectionAssert.AreEqual(new[] { "T_CHEAT", "T_CHEAT_EXTRA" }, android.Final);
            var pc = ToolDefineResolver.Resolve(Input(EBuildType.DEV, EPlatformType.PC, new[] { "T_CHEAT_EXTRA" }, false));
            CollectionAssert.AreEqual(new[] { "T_CHEAT" }, pc.Final);   // 이번 대상에서 안 쓰는 짝 심볼은 바탕에 있어도 뺀다
        }

        [Test]
        public void Live_OnlyAllowWithWarningInLiveToolIds()
        {
            var none = ToolDefineResolver.Resolve(Input(EBuildType.LIVE, EPlatformType.PC, new[] { "LIVE" }, true));
            CollectionAssert.AreEqual(new[] { "LIVE" }, none.Final);
            // Forbidden 툴은 목록에 있어도 켜지지 않는다 (목록 검사는 시작 검사가 실패시킨다)
            var withPerf = ToolDefineResolver.Resolve(Input(EBuildType.LIVE, EPlatformType.PC, new[] { "LIVE" }, true, liveIds: new[] { "test.perf", "test.cheat" }));
            CollectionAssert.AreEqual(new[] { "LIVE", "T_PERF" }, withPerf.Final);
        }

        [Test]
        public void Live_ContainerForbiddenSymbol_IsError_AllowedSymbol_IsWarning()
        {
            var r = ToolDefineResolver.Resolve(Input(EBuildType.LIVE, EPlatformType.PC, new[] { "T_CHEAT", "T_PERF" }, true));
            Assert.AreEqual(1, r.Errors.Count);
            StringAssert.Contains("T_CHEAT", r.Errors[0]);
            Assert.AreEqual(1, r.Warnings.Count);
            StringAssert.Contains("T_PERF", r.Warnings[0]);
        }

        [Test]
        public void FindUnexpected_OnlyManagedOutsideExpected()
        {
            var managed = new[] { "T_CHEAT", "T_PERF" };
            var expected = new[] { "T_CHEAT" };
            CollectionAssert.AreEqual(new[] { "T_PERF" }, ToolDefineResolver.FindUnexpected(new[] { "OTHER", "T_CHEAT", " T_PERF ", "T_PERF" }, managed, expected));
            CollectionAssert.IsEmpty(ToolDefineResolver.FindUnexpected(null, managed, expected));
        }
    }
}
