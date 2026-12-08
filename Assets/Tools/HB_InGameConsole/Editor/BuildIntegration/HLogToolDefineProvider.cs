using System;
using System.Collections.Generic;
using HB.CustomBuild.Editor;
using UnityEditor;

namespace InGameConsoleSystem.Editor
{
    /// <summary>
    /// HB_Build 1.2.0+ 툴 심볼 표에 USE_HLOG를 선언한다. LIVE는 프로필의 Live Tool 목록으로만 켠다 (진단 빌드, 경고).
    /// </summary>
    internal sealed class HLogToolDefineProvider : IToolDefineProvider
    {
        internal const string ToolId = "com.hb.ingameconsole";

        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = ToolId,
            DisplayName = "HB InGameConsole (HLog)",
            Symbol = LogChannelGeneratorSettings.ConditionalSymbol,
            AllCompanionSymbols = null,
            LivePolicy = EToolLivePolicy.AllowWithWarning,
            DefaultOnInDevQa = true
        };

        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) => Array.Empty<string>();

        [InitializeOnLoadMethod]
        private static void Link() // 대입이라 여러 번 불려도 하나
        {
            HLogBuildToolDefinesLink.OpenToolDefines = ProjectBuild.OpenToolDefines;
            HLogBuildToolDefinesLink.IsTableRegistered = () => ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid;
        }
    }
}
