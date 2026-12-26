using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HB.UIResolution.CaptureHost;
using HB.UIResolution.Flow;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>
    /// 플로우 한 번 — 읽기 → (크기를 줬으면) Game 뷰 크기 바꾸기 → 실행 → 되돌리기 → 결과 저장.
    /// Play가 끝나거나 스크립트가 다시 로드되거나 일시정지되면 거기까지의 결과를 저장하고 멈춘다.
    /// </summary>
    internal sealed class FlowSession
    {
        internal const string FileNotFoundCode = "file_not_found";
        internal const string InvalidFlowCode = "invalid_flow";
        internal const string InvalidSizeCode = "invalid_size";

        private const double k_ReadyTimeoutSeconds = 5;

        private readonly FlowScript m_Script;
        private readonly Vector2Int? m_Size;
        private readonly FlowReport m_Report;
        private readonly LayoutCollector m_Collector = new LayoutCollector();
        private readonly double m_StartedAt = EditorApplication.timeSinceStartup;
        private CaptureFrameHost m_Host;
        private FlowRunner m_Runner;
        private bool m_OriginalRunInBackground;
        private bool m_Started;

        internal static FlowSession Current { get; private set; }
        /// <summary>마지막으로 시작한 것 (도는 중이거나 끝난 것). 스크립트를 다시 로드하면 null.</summary>
        internal static FlowSession Latest { get; private set; }

        internal FlowReport Report => m_Report;
        /// <summary>돌린 플로우 파일의 글.</summary>
        internal string Text { get; }
        /// <summary>지금 하는 줄 번호. 시작 전이거나 끝났으면 0.</summary>
        internal int CurrentLine => m_Runner == null || m_Runner.CurrentStep == null ? 0 : m_Runner.CurrentStep.line;
        internal string Folder { get; }
        internal bool IsDone { get; private set; }

        private FlowSession(string file, string text, FlowScript script, Vector2Int? size)
        {
            Text = text;
            m_Script = script;
            m_Size = size;
            Folder = Path.Combine(ProjectRoot, "UIResolutionResults", "flows", $"{Path.GetFileNameWithoutExtension(file)}_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
            m_Report = new FlowReport
            {
                flow = file,
                startedAtUtc = DateTime.UtcNow.ToString("o"),
                unityVersion = Application.unityVersion,
            };
        }

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

        /// <summary>시작하지 못하면 false와 이유. <paramref name="size"/>는 "1080x2340" 꼴, 비면 지금 Game 뷰 크기 그대로.</summary>
        internal static bool TryStart(string file, string size, out FlowSession session, out string code, out string error)
        {
            session = null;
            string path = Path.GetFullPath(Path.Combine(ProjectRoot, file));
            if (!File.Exists(path))
                return Refuse(FileNotFoundCode, $"플로우 파일이 없다: {path}", out code, out error);
            string text = File.ReadAllText(path);
            var problems = new List<FlowError>();
            FlowScript script = FlowScript.Parse(text, problems);
            if (problems.Count > 0)
                return Refuse(InvalidFlowCode, string.Join(" / ", problems), out code, out error);
            if (!TryParseSize(size, out Vector2Int? parsedSize))
                return Refuse(InvalidSizeCode, $"크기는 1080x2340처럼 적는다: \"{size}\"", out code, out error);

            if (!EditorApplication.isPlaying || EditorApplication.isPaused)
                return Refuse("not_playing", "Play 모드(일시정지 아님)에서 시작한다.", out code, out error);
            if (Current != null)
                return Refuse("busy", "다른 플로우가 도는 중이다.", out code, out error);
            if (CaptureRunner.Current != null && CaptureRunner.Current.Status == CaptureRunner.State.Running)
                return Refuse("busy", "HB_UIResolution 해상도 캡처가 도는 중이다.", out code, out error);
            if (DeviceSimulatorBridge.IsAvailable && DeviceSimulatorBridge.HasOpenWindow())
                return Refuse("simulator_view", "Device Simulator 창이 열려 있으면 화면을 찍을 수 없다. 그 창을 닫거나 Game 뷰로 바꾸고 다시 한다.", out code, out error);
            if (parsedSize.HasValue && GameViewResolution.IsActive)
                return Refuse("size_busy", "앞 실행이 바꾼 Game 뷰 크기가 남아 있다. HB_UIResolution 창의 [Game 뷰 사이즈 정리]를 먼저 누른다.", out code, out error);

            session = new FlowSession(path, text, script, parsedSize);
            session.Begin();
            code = error = null;
            return true;
        }

        private static bool Refuse(string codeValue, string text, out string code, out string error)
        {
            code = codeValue;
            error = text;
            return false;
        }

        private static bool TryParseSize(string text, out Vector2Int? size)
        {
            size = null;
            if (string.IsNullOrWhiteSpace(text))
                return true;
            string[] parts = text.Trim().ToLowerInvariant().Split('x');
            if (parts.Length != 2 || !int.TryParse(parts[0], out int width) || !int.TryParse(parts[1], out int height) || width <= 0 || height <= 0)
                return false;
            size = new Vector2Int(width, height);
            return true;
        }

        private void Begin()
        {
            FlowRecorder.Close(); // 가상 터치까지 기록하지 않게
            GameViewResolution.Show();
            Directory.CreateDirectory(Folder);
            // 창이 뒤에 있으면 프레임이 멈춰 첫 화면조차 그려지지 않는다. 실행기(FlowInput)가 켜기 전부터 필요하다.
            m_OriginalRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            try
            {
                if (m_Size.HasValue)
                {
                    GameViewResolution.Begin();
                    GameViewResolution.Set(m_Size.Value.x, m_Size.Value.y);
                }
                m_Host = CaptureFrameHost.Create();
            }
            catch
            {
                Application.runInBackground = m_OriginalRunInBackground;
                if (m_Size.HasValue)
                    GameViewResolution.End();
                throw;
            }
            Current = Latest = this;
            CaptureRunner.IsFlowRunning = true;
            EditorApplication.update += OnUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            EditorApplication.quitting += OnQuitting;
        }

        /// <summary>도중에 멈춘다. 이미 끝났으면 아무것도 하지 않는다.</summary>
        internal void Stop(string reason) => Finish(FlowReport.Aborted, reason);

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode)
                Stop("Play 모드가 끝났다");
        }

        private void OnBeforeReload() => Stop("스크립트를 다시 로드했다");

        private void OnQuitting() => Stop("에디터를 껐다");

        private void OnUpdate()
        {
            if (EditorApplication.isPaused)
            {
                Stop("에디터가 일시정지됐다 (Console의 Error Pause가 켜져 있으면 게임 오류 하나에도 멈춘다)");
                return;
            }
            if (!m_Started)
            {
                DisplayObservation display = DisplayObservation.Read();
                // 막 앞으로 나온 Game 뷰는 한 번 그려질 때까지 Screen 크기가 옛 값이다.
                string notReady = null;
                if (m_Host.RenderedFrames == 0)
                    notReady = "Game 뷰가 그려지지 않는다 (Game 탭이 다른 탭에 가려졌는지 본다)";
                else if (m_Size.HasValue && (display.width != m_Size.Value.x || display.height != m_Size.Value.y))
                    notReady = $"Game 뷰가 {m_Size.Value.x}x{m_Size.Value.y}로 바뀌지 않았다 (지금 {display.width}x{display.height})";
                if (notReady != null)
                {
                    if (EditorApplication.timeSinceStartup - m_StartedAt > k_ReadyTimeoutSeconds)
                        Stop(notReady);
                    return;
                }
                m_Started = true;
                m_Runner = FlowRunner.Run(m_Script, Capture);
                m_Report.steps = m_Runner.Results;
                return;
            }
            if (m_Runner == null)
            {
                Stop("게임이 플로우 실행기 오브젝트를 지웠다");
                return;
            }
            if (m_Runner.IsDone)
                Finish(m_Runner.HasFailed ? FlowReport.Failed : FlowReport.Passed, FailureText(m_Runner.Results));
            else if (!m_Runner.isActiveAndEnabled)
                Stop("게임이 플로우 실행기 오브젝트를 껐다"); // 꺼지면 코루틴이 죽어 끝나지 않는다
        }

        private static string FailureText(FlowStepResult[] results)
        {
            foreach (FlowStepResult r in results)
            {
                if (r.status == FlowStepResult.Failed)
                    return $"{r.line}번째 줄 \"{r.source}\": {r.message}";
            }
            return null;
        }

        private void Capture(FlowStep step, bool isFailure, Action<string> done)
        {
            var hints = new List<Hint>();
            m_Host.RequestCapture(
                frame =>
                {
                    hints = HintEvaluator.Evaluate(m_Collector.Collect(null, null, null), DisplayObservation.Read(), false);
                    return true;
                },
                (texture, frame) =>
                {
                    try
                    {
                        string name = isFailure ? "failed" : step.ShotName;
                        string file = $"{m_Report.shots.Count + 1:00}_{name}.png";
                        ResultWriter.WriteAtomic(Path.Combine(Folder, file), texture.EncodeToPNG());
                        m_Report.shots.Add(new FlowShot { line = step.Line, name = name, file = file, ask = isFailure ? string.Empty : step.Value, hints = hints.ToArray() });
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(texture);
                    }
                    done(null);
                },
                e => done(e.Message));
        }

        private void Finish(string status, string message)
        {
            if (IsDone)
                return;
            IsDone = true;
            Current = null;
            CaptureRunner.IsFlowRunning = false;
            EditorApplication.update -= OnUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            EditorApplication.quitting -= OnQuitting;

            m_Report.status = status;
            m_Report.message = message ?? string.Empty;
            m_Report.seconds = (float)(EditorApplication.timeSinceStartup - m_StartedAt);
            // 지워진 뒤에도 C# 필드는 남아 있어 거기까지의 결과를 읽을 수 있다.
            if (!ReferenceEquals(m_Runner, null))
            {
                m_Report.width = m_Runner.ScreenSize.x;
                m_Report.height = m_Runner.ScreenSize.y;
                m_Report.errors = m_Runner.Logs;
                m_Report.errorCount = m_Runner.LogCount;
                FlowStepResult step = m_Runner.CurrentStep;
                if (status == FlowReport.Aborted && step != null)
                    m_Report.message += $" ({step.line}번째 줄 \"{step.source}\"을 하던 중{(string.IsNullOrEmpty(step.message) ? string.Empty : ". " + step.message)})";
            }

            // 하나가 실패해도 나머지는 되돌리고, 결과는 반드시 남긴다.
            Restore("입력 되돌리기", () =>
            {
                if (m_Runner != null)
                    UnityEngine.Object.DestroyImmediate(m_Runner.gameObject);
            });
            Restore("캡처 정리", () =>
            {
                if (m_Host != null)
                    UnityEngine.Object.DestroyImmediate(m_Host.gameObject);
            });
            if (m_Size.HasValue)
            {
                Restore("Game 뷰 크기 되돌리기", () =>
                {
                    if (!GameViewResolution.End())
                        m_Report.restoreWarnings.Add("Game 뷰 원래 크기를 되돌리지 못하고 임시 크기만 지웠다");
                });
            }
            // 실행기의 FlowInput은 여기서 켜 둔 값으로 되돌리므로 그 뒤에 원래 값으로 바꾼다.
            Application.runInBackground = m_OriginalRunInBackground;
            try
            {
                ResultWriter.WriteAtomic(Path.Combine(Folder, "result.json"), Encoding.UTF8.GetBytes(JsonUtility.ToJson(m_Report, true)));
            }
            catch (Exception e)
            {
                // 결과가 남지 않았는데 통과로 알리지 않는다.
                if (m_Report.status == FlowReport.Passed)
                    m_Report.status = FlowReport.Aborted;
                m_Report.message = $"result.json을 저장하지 못했다: {e.Message} {m_Report.message}".TrimEnd();
            }
        }

        private void Restore(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                m_Report.restoreWarnings.Add($"{what} 실패: {e.Message}");
            }
        }
    }
}
