using System;
using System.Linq;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.CustomBuild.Tests
{
    public class ToolDefineRegistryTests
    {
        private static ToolDefineSnapshot Collect(BuildTarget target, params Type[] types) => ToolDefineRegistry.Collect(types, target);

        [Test]
        public void ValidProviders_SortedById_OwnedSymbolsAndCompanionsByTarget()
        {
            var s = Collect(BuildTarget.Android, typeof(FakePerfProvider), typeof(FakeCheatProvider));
            CollectionAssert.IsEmpty(s.Errors);
            CollectionAssert.AreEqual(new[] { "test.cheat", "test.perf" }, s.Tools.Select(t => t.ToolId));
            CollectionAssert.AreEqual(new[] { "T_CHEAT", "T_CHEAT_EXTRA" }, s.Tools[0].OwnedSymbols);
            CollectionAssert.AreEqual(new[] { "T_CHEAT_EXTRA" }, s.ActiveCompanions["test.cheat"]);
            CollectionAssert.IsEmpty(s.ActiveCompanions["test.perf"]);   // null 반환은 빈 목록
            CollectionAssert.AreEquivalent(new[] { "T_CHEAT", "T_CHEAT_EXTRA" }, s.ForbiddenSymbols);

            var pc = Collect(BuildTarget.StandaloneWindows64, typeof(FakeCheatProvider));
            CollectionAssert.IsEmpty(pc.ActiveCompanions["test.cheat"]);
        }

        [Test]
        public void ConstructorThrows_NullDeclaration_BadValues_AreErrors()
        {
            var s = Collect(BuildTarget.StandaloneWindows64, typeof(ThrowingCtorProvider), typeof(NullDeclarationProvider),
                typeof(BadIdProvider), typeof(BadSymbolProvider), typeof(FakePerfProvider));
            CollectionAssert.AreEqual(new[] { "test.perf" }, s.Tools.Select(t => t.ToolId));
            Assert.AreEqual(4, s.Errors.Count, string.Join("\n", s.Errors));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("boom")));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("Declaration is null")));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("ToolId")));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("'1BAD'")));
        }

        [Test]
        public void DuplicateToolId_ExcludesBoth()
        {
            var s = Collect(BuildTarget.StandaloneWindows64, typeof(FakePerfProvider), typeof(DuplicateIdProvider), typeof(FakeCheatProvider));
            CollectionAssert.AreEqual(new[] { "test.cheat" }, s.Tools.Select(t => t.ToolId));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("Duplicate ToolId 'test.perf'")));
        }

        [Test]
        public void OwnedSymbolConflict_ExcludesBoth_ForbiddenSymbolsKept()
        {
            var s = Collect(BuildTarget.StandaloneWindows64, typeof(FakeCheatProvider), typeof(ConflictingProvider), typeof(FakePerfProvider));
            CollectionAssert.AreEqual(new[] { "test.perf" }, s.Tools.Select(t => t.ToolId));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("'T_CHEAT_EXTRA'")));
            // 충돌로 빠진 Forbidden 선언도 LIVE 금지 검사에는 남는다
            CollectionAssert.IsSupersetOf(s.ForbiddenSymbols, new[] { "T_CHEAT", "T_CHEAT_EXTRA" });
        }

        [Test]
        public void Companions_OutsideDeclared_OrCoreSymbol_OrThrow_AreErrors()
        {
            var s = Collect(BuildTarget.StandaloneWindows64, typeof(CompanionOutsideProvider), typeof(CompanionReturnsCoreProvider),
                typeof(CompanionThrowsProvider), typeof(FakePerfProvider));
            CollectionAssert.AreEqual(new[] { "test.perf" }, s.Tools.Select(t => t.ToolId));
            Assert.AreEqual(3, s.Errors.Count, string.Join("\n", s.Errors));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("T_OUT_B")));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("test.core") && e.Contains("T_CORE")));
            Assert.IsTrue(s.Errors.Any(e => e.Contains("nope")));
        }

        [Test]
        public void DuplicateCompanions_Collapsed_BlankDisplayName_UsesToolId()
        {
            var s = Collect(BuildTarget.StandaloneWindows64, typeof(CompanionDuplicatesProvider));
            CollectionAssert.IsEmpty(s.Errors);
            var t = s.Tools.Single();
            Assert.AreEqual("test.dup", t.DisplayName);
            CollectionAssert.AreEqual(new[] { "T_DUP", "T_DUP_A" }, t.OwnedSymbols);
            CollectionAssert.AreEqual(new[] { "T_DUP_A" }, s.ActiveCompanions["test.dup"]);
        }

        [Test]
        public void Reload_SkipsTestProviders_AndAbstractTypes()
        {
            ToolDefineRegistry.Reload();
            Assert.IsFalse(ToolDefineRegistry.Tools.Any(t => t.ToolId.StartsWith("test.")), "test providers leaked into the real registry");
            Assert.IsFalse(ToolDefineRegistry.Errors.Any(e => e.Contains(nameof(AbstractProvider)) || e.Contains("HB.CustomBuild.Tests")),
                string.Join("\n", ToolDefineRegistry.Errors));
        }

        [TestCase("HB_PERF", true)]
        [TestCase("_x1", true)]
        [TestCase("1ABC", false)]
        [TestCase("A-B", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("HB_PERF\n", false)]
        public void IsValidSymbol(string symbol, bool expected) => Assert.AreEqual(expected, ToolDefineRegistry.IsValidSymbol(symbol));

        [TestCase("com.hb.perftools", true)]
        [TestCase("com.hb.perftools\n", false)]
        [TestCase("a b", false)]
        public void IsValidToolId(string id, bool expected) => Assert.AreEqual(expected, ToolDefineRegistry.IsValidToolId(id));
    }
}
