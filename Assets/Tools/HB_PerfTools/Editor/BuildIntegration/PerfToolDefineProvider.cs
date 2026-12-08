using System;
using System.Collections.Generic;
using HB.CustomBuild.Editor;
using UnityEditor;

namespace HB.Perf.Editor
{
    /// <summary>
    /// HB_Build 1.2.0+ 툴 심볼 표에 HB_PERF를 선언한다. LIVE는 프로필의 Live Tool 목록으로만 켠다 (진단 빌드, 경고).
    /// 콘솔이 Assets 설치면 versionDefines가 동작하지 않으므로 HB_PERF_HAS_HLOG를 같이 넣는다.
    /// </summary>
    internal sealed class PerfToolDefineProvider : IToolDefineProvider
    {
        internal const string ToolId = "com.hb.perftools";
        private static readonly string[] s_Companions = { PerfDefines.HLogDefine };

        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = ToolId,
            DisplayName = "HB PerfTools",
            Symbol = PerfDefines.CoreDefine,
            AllCompanionSymbols = s_Companions,
            LivePolicy = EToolLivePolicy.AllowWithWarning,
            DefaultOnInDevQa = true
        };

        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) =>
            PerfDefines.NeedsManualHLogDefine() ? s_Companions : Array.Empty<string>();

        [InitializeOnLoadMethod]
        private static void Link() // 대입이라 여러 번 불려도 하나
        {
            PerfBuildToolDefinesLink.OpenToolDefines = ProjectBuild.OpenToolDefines;
            PerfBuildToolDefinesLink.IsTableRegistered = () => ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid;
        }
    }
}
