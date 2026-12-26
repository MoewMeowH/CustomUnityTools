using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HB.UIResolution.Editor.Flow;
using Unity.Pipeline.Commands;

namespace HB.UIResolution.Editor.Cli
{
    /// <summary>
    /// Unity CLI(unity command)용 명령. 에디터 Play Mode 대상. 규칙: https://github.com/MoewMeowH/CustomUnityTools/blob/main/CLI_COMMANDS.md
    ///   unity command uiresolution run_flow --file QA/shop_buy.qaflow --size 1080x2340
    /// 플로우가 끝날 때까지 기다린다. 성공 · 실패 모두 결과 폴더에 result.json과 PNG가 남는다.
    /// </summary>
    internal static class UIResolutionCliCommands
    {
        private const string Group = "uiresolution";

        [CliGroupCommand(Group, "Run a .qaflow file (taps, waits, text checks, screenshots) in Play Mode and wait for it. Look at the returned PNGs for each 'ask'", Effect = CommandEffect.Additive)]
        internal static async Task<ExitCode> RunFlow(CommandContext cmd,
            [CliArg("file", "Flow file, absolute or relative to the project folder", Required = true)] string file,
            [CliArg("size", "Game view size while the flow runs, e.g. 1080x2340 (default: current size)")] string size = "",
            // 제한 시간은 Pipeline이 지키고 취소로 알린다. 인자로 선언해야 기본값(60초)이 늘어난다.
            [CliArg("timeout", "Stop the flow after this many seconds (default 600)")] double timeoutInSeconds = 600)
        {
            if (!FlowSession.TryStart(file, size, out FlowSession session, out string code, out string error))
            {
                cmd.Log.Error($"[{code}] {error}");
                switch (code)
                {
                    case FlowSession.FileNotFoundCode:
                        return ExitCode.NotFound;
                    case FlowSession.InvalidFlowCode:
                    case FlowSession.InvalidSizeCode:
                        return ExitCode.InvalidUsage;
                    default:
                        return ExitCode.Failed;
                }
            }

            try
            {
                while (!session.IsDone)
                {
                    cmd.CancellationToken.ThrowIfCancellationRequested();
                    await Task.Yield();
                }
            }
            finally
            {
                session.Stop("CLI 명령이 취소됐거나 제한 시간이 지났다");
            }

            FlowReport report = session.Report;
            if (report.status != FlowReport.Passed)
            {
                string notRestored = report.restoreWarnings.Count == 0 ? string.Empty : $" — 되돌리지 못한 것: {string.Join(" / ", report.restoreWarnings)}";
                cmd.Log.Error($"[flow_{report.status}] {report.message}{notRestored} — 결과: {session.Folder}");
                return ExitCode.Failed;
            }
            cmd.Result.Write(new
            {
                report.status,
                folder = session.Folder,
                report.seconds,
                size = $"{report.width}x{report.height}",
                steps = report.steps.Length,
                notes = report.steps.Where(s => !string.IsNullOrEmpty(s.message)).Select(s => $"{s.line}번째 줄 \"{s.source}\": {s.message}"),
                shots = report.shots.Select(s => new
                {
                    file = Path.Combine(session.Folder, s.file),
                    s.ask,
                    hints = s.hints.Select(h => $"{h.type} {h.elementKey} ({h.detail})"),
                }),
                report.errorCount,
                errors = report.errors.Select(e => $"{e.line}번째 줄 · {e.type}: {e.message}"),
                report.restoreWarnings,
            });
            return ExitCode.Success;
        }
    }
}
