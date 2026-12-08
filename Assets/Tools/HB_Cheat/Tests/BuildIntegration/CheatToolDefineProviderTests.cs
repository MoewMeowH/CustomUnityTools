using System.Linq;
using HB.Cheat.Editor;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.Cheat.Tests
{
    /// <summary>HB_Build 1.2.0+ 툴 심볼 표 연동: 선언 값 · 짝 심볼 조건 · 레지스트리 수집 · 창 바로가기 대입</summary>
    public class CheatToolDefineProviderTests
    {
        [Test]
        public void Declaration_MatchesCheatDefines()
        {
            var d = new CheatToolDefineProvider().Declaration;
            Assert.AreEqual("com.hb.cheat", d.ToolId);
            Assert.AreEqual(CheatDefines.CoreDefine, d.Symbol);
            CollectionAssert.AreEqual(new[] { CheatDefines.ConsoleDefine }, d.AllCompanionSymbols);
            Assert.AreEqual(EToolLivePolicy.Forbidden, d.LivePolicy);
            Assert.IsTrue(d.DefaultOnInDevQa);
        }

        [Test]
        public void CompanionSymbols_FollowConsoleInstallKind()
        {
            var companions = new CheatToolDefineProvider().GetCompanionSymbols(BuildTarget.StandaloneWindows64);
            if (CheatDefines.NeedsManualConsoleDefine())
                CollectionAssert.AreEqual(new[] { CheatDefines.ConsoleDefine }, companions);
            else
                CollectionAssert.IsEmpty(companions);
        }

        [Test]
        public void Registry_FindsInternalProvider()
        {
            ToolDefineRegistry.Reload();
            var entry = ToolDefineRegistry.Tools.FirstOrDefault(t => t.ToolId == "com.hb.cheat");
            Assert.IsNotNull(entry, "TypeCache가 internal 공급자를 찾아야 한다. 오류: " + string.Join("; ", ToolDefineRegistry.Errors));
            Assert.AreEqual(CheatDefines.CoreDefine, entry.Symbol);
        }

        [Test]
        public void Link_IsAssignedOnLoad()
        {
            Assert.IsTrue(CheatBuildToolDefinesLink.IsLinked);
            Assert.IsNotNull(CheatBuildToolDefinesLink.IsTableRegistered);
            Assert.IsTrue(CheatBuildToolDefinesLink.HasBuildManager);
            Assert.AreEqual(
                ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid,
                CheatBuildToolDefinesLink.QueryTableRegistered());
        }
    }
}
