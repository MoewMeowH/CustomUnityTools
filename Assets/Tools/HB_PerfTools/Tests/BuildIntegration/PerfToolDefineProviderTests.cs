using System.Linq;
using HB.CustomBuild.Editor;
using HB.Perf.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.Perf.Tests
{
    /// <summary>HB_Build 1.2.0+ 툴 심볼 표 연동: 선언 값 · 짝 심볼 조건 · 레지스트리 수집 · 창 바로가기 대입</summary>
    public class PerfToolDefineProviderTests
    {
        [Test]
        public void Declaration_MatchesPerfDefines()
        {
            var d = new PerfToolDefineProvider().Declaration;
            Assert.AreEqual("com.hb.perftools", d.ToolId);
            Assert.AreEqual(PerfDefines.CoreDefine, d.Symbol);
            CollectionAssert.AreEqual(new[] { PerfDefines.HLogDefine }, d.AllCompanionSymbols);
            Assert.AreEqual(EToolLivePolicy.AllowWithWarning, d.LivePolicy);
            Assert.IsTrue(d.DefaultOnInDevQa);
        }

        [Test]
        public void CompanionSymbols_FollowConsoleInstallKind()
        {
            var companions = new PerfToolDefineProvider().GetCompanionSymbols(BuildTarget.Android);
            if (PerfDefines.NeedsManualHLogDefine())
                CollectionAssert.AreEqual(new[] { PerfDefines.HLogDefine }, companions);
            else
                CollectionAssert.IsEmpty(companions);
        }

        [Test]
        public void Registry_FindsInternalProvider()
        {
            ToolDefineRegistry.Reload();
            var entry = ToolDefineRegistry.Tools.FirstOrDefault(t => t.ToolId == "com.hb.perftools");
            Assert.IsNotNull(entry, "TypeCache가 internal 공급자를 찾아야 한다. 오류: " + string.Join("; ", ToolDefineRegistry.Errors));
            Assert.AreEqual(EToolLivePolicy.AllowWithWarning, entry.LivePolicy);
        }

        [Test]
        public void Link_IsAssignedOnLoad()
        {
            Assert.IsTrue(PerfBuildToolDefinesLink.IsLinked);
            Assert.IsNotNull(PerfBuildToolDefinesLink.IsTableRegistered);
            Assert.IsTrue(PerfBuildToolDefinesLink.HasBuildManager);
            Assert.AreEqual(
                ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid,
                PerfBuildToolDefinesLink.QueryTableRegistered());
        }
    }
}
