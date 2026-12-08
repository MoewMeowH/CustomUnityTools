using System;
using System.Collections.Generic;
using HB.CustomBuild.Editor;
using UnityEditor;

namespace HB.CustomBuild.Tests
{
    // 시험용 가짜 공급자. [ToolDefineTestProvider]라 실제 수집(Reload)에는 들어가지 않고, 시험이 Collect에 직접 넘긴다

    [ToolDefineTestProvider]
    internal sealed class FakeCheatProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = "test.cheat", DisplayName = "Fake Cheat", Symbol = "T_CHEAT", AllCompanionSymbols = new[] { "T_CHEAT_EXTRA" },
            LivePolicy = EToolLivePolicy.Forbidden, DefaultOnInDevQa = true
        };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) =>
            target == BuildTarget.Android ? new[] { "T_CHEAT_EXTRA" } : Array.Empty<string>();
    }

    [ToolDefineTestProvider]
    internal sealed class FakePerfProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = "test.perf", DisplayName = "Fake Perf", Symbol = "T_PERF", AllCompanionSymbols = null,
            LivePolicy = EToolLivePolicy.AllowWithWarning, DefaultOnInDevQa = false
        };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class ThrowingCtorProvider : IToolDefineProvider
    {
        public ThrowingCtorProvider() => throw new InvalidOperationException("boom");
        public ToolDefineDeclaration Declaration => null;
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class NullDeclarationProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => null;
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class BadIdProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "bad id", Symbol = "T_BADID" };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class BadSymbolProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "test.badsymbol", Symbol = "1BAD" };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class DuplicateIdProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "test.perf", Symbol = "T_OTHER" };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    /// <summary> Fake Cheat의 짝 심볼을 자기 것이라고 선언 (소유 충돌) </summary>
    [ToolDefineTestProvider]
    internal sealed class ConflictingProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = "test.conflict", Symbol = "T_CHEAT_EXTRA", LivePolicy = EToolLivePolicy.AllowWithWarning
        };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }

    [ToolDefineTestProvider]
    internal sealed class CompanionOutsideProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "test.outside", Symbol = "T_OUT", AllCompanionSymbols = new[] { "T_OUT_A" } };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => new[] { "T_OUT_B" };
    }

    [ToolDefineTestProvider]
    internal sealed class CompanionReturnsCoreProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "test.core", Symbol = "T_CORE", AllCompanionSymbols = new[] { "T_CORE_A" } };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => new[] { "T_CORE" };
    }

    [ToolDefineTestProvider]
    internal sealed class CompanionDuplicatesProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = "test.dup", DisplayName = " ", Symbol = "T_DUP", AllCompanionSymbols = new[] { "T_DUP_A", "T_DUP_A" }
        };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => new[] { "T_DUP_A", "T_DUP_A" };
    }

    [ToolDefineTestProvider]
    internal sealed class CompanionThrowsProvider : IToolDefineProvider
    {
        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration { ToolId = "test.throws", Symbol = "T_THROWS" };
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => throw new InvalidOperationException("nope");
    }

    // 특성 없이 둔다: Reload가 추상 타입을 따로 거르는지 본다
    internal abstract class AbstractProvider : IToolDefineProvider
    {
        public abstract ToolDefineDeclaration Declaration { get; }
        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => null;
    }
}
