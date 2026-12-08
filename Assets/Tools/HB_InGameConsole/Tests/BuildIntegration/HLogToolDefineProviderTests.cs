using System.Linq;
using HB.CustomBuild.Editor;
using InGameConsoleSystem.Editor;
using NUnit.Framework;
using UnityEditor;

namespace InGameConsoleSystem.Tests
{
    /// <summary>HB_Build 1.2.0+ 툴 심볼 표 연동: 선언 값 · 레지스트리 수집 · 창 바로가기 대입</summary>
    public class HLogToolDefineProviderTests
    {
        [Test]
        public void Declaration_MatchesConditionalSymbol()
        {
            var provider = new HLogToolDefineProvider();
            var d = provider.Declaration;
            Assert.AreEqual("com.hb.ingameconsole", d.ToolId);
            Assert.AreEqual(LogChannelGeneratorSettings.ConditionalSymbol, d.Symbol);
            Assert.IsTrue(d.AllCompanionSymbols == null || d.AllCompanionSymbols.Count == 0);
            Assert.AreEqual(EToolLivePolicy.AllowWithWarning, d.LivePolicy);
            Assert.IsTrue(d.DefaultOnInDevQa);
            CollectionAssert.IsEmpty(provider.GetCompanionSymbols(BuildTarget.StandaloneWindows64));
        }

        [Test]
        public void Registry_FindsInternalProvider()
        {
            ToolDefineRegistry.Reload();
            var entry = ToolDefineRegistry.Tools.FirstOrDefault(t => t.ToolId == "com.hb.ingameconsole");
            Assert.IsNotNull(entry, "TypeCache가 internal 공급자를 찾아야 한다. 오류: " + string.Join("; ", ToolDefineRegistry.Errors));
            Assert.AreEqual(LogChannelGeneratorSettings.ConditionalSymbol, entry.Symbol);
        }

        [Test]
        public void Link_IsAssignedOnLoad()
        {
            Assert.IsTrue(HLogBuildToolDefinesLink.IsLinked);
            Assert.IsNotNull(HLogBuildToolDefinesLink.IsTableRegistered);
            Assert.IsTrue(HLogBuildToolDefinesLink.HasBuildManager);
            Assert.AreEqual(
                ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid,
                HLogBuildToolDefinesLink.QueryTableRegistered());
        }
    }
}
