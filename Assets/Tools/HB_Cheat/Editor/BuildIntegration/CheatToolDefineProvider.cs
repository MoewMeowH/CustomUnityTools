using System;
using System.Collections.Generic;
using HB.CustomBuild.Editor;
using UnityEditor;

namespace HB.Cheat.Editor
{
    /// <summary>
    /// HB_Build 1.2.0+ 툴 심볼 표에 HB_CHEAT를 선언한다. LIVE에는 넣을 수 없다 (Forbidden).
    /// 콘솔이 Assets 설치면 versionDefines가 동작하지 않으므로 HB_CHEAT_HAS_CONSOLE을 같이 넣는다.
    /// </summary>
    internal sealed class CheatToolDefineProvider : IToolDefineProvider
    {
        internal const string ToolId = "com.hb.cheat";
        private static readonly string[] s_Companions = { CheatDefines.ConsoleDefine };

        public ToolDefineDeclaration Declaration => new ToolDefineDeclaration
        {
            ToolId = ToolId,
            DisplayName = "HB Cheat",
            Symbol = CheatDefines.CoreDefine,
            AllCompanionSymbols = s_Companions,
            LivePolicy = EToolLivePolicy.Forbidden,
            DefaultOnInDevQa = true
        };

        public IReadOnlyList<string> GetCompanionSymbols(BuildTarget target) =>
            CheatDefines.NeedsManualConsoleDefine() ? s_Companions : Array.Empty<string>();

        [InitializeOnLoadMethod]
        private static void Link() // 대입이라 여러 번 불려도 하나
        {
            CheatBuildToolDefinesLink.OpenToolDefines = ProjectBuild.OpenToolDefines;
            CheatBuildToolDefinesLink.IsTableRegistered = () => ToolDefineSettingsStore.Load(out _) == EToolDefineSettingsState.Valid;
        }
    }
}
