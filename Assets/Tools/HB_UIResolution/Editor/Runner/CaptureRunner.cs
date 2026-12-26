using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HB.UIResolution.CaptureHost;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 찍기 실행 하나. Play 모드에서만 돈다. 에디터 업데이트마다 한 걸음씩 진행하고, 렌더 프레임은 <see cref="CaptureFrameHost"/>로 센다.
    /// <para>멈춤 규칙: 화면이 기대값에 맞지 않음 · 세션 끊김 · 기본 상태 복구 실패 · 프레임 정지 · 저장 정체 · 저장 연속 실패 → 실행 중단 (Game 뷰로 넘어가지 않음).
    /// UI 하나의 열기 · 준비 · 캡처 실패 → 그 항목만 실패로 적고, 기본 상태로 되돌린 뒤 계속.</para>
    /// <para>Play 종료 · 스크립트 다시 로드 · 에디터 종료 · [중지]는 같은 정리 경로를 탄다. 다시 로드 뒤에는 자동으로 이어 하지 않는다.</para>
    /// </summary>
    internal sealed class CaptureRunner
    {
        internal const string ActiveRunKey = "HB.UIResolution.ActiveRunFolder";

        internal static CaptureRunner Current { get; private set; }

        /// <summary>
        /// 플로우가 도는 중. 둘 다 Game 뷰 크기와 runInBackground를 바꾸므로 함께 돌리지 않는다.
        /// 이 어셈블리는 HB.UIResolution.Editor.Flow를 참조하지 않아서 플로우가 시작 · 끝에 적는다.
        /// </summary>
        internal static bool IsFlowRunning { get; set; }

        internal enum State { Running, Completed, Stopped, Aborted }

        internal State Status { get; private set; } = State.Running;
        internal string StatusMessage { get; private set; }
        internal string CurrentItemText { get; private set; }
        internal int Total => m_Plan.Items.Count;
        internal int Done { get; private set; }
        internal int Captured { get; private set; }
        internal int NoData { get; private set; }
        internal int Failed { get; private set; }
        internal int Skipped { get; private set; }
        internal string RunFolder => m_RunFolder;
        internal readonly List<string> Log = new List<string>();

        private readonly UIResolutionProfile m_Profile;
        private readonly IUIResolutionHook m_Hook;
        private readonly IDisplayDriver m_Driver;
        private readonly CapturePlan m_Plan;
        private readonly string m_RunId;
        private readonly string m_RunFolder;
        private readonly string m_JsonFolder;
        private readonly string m_ScreenshotFolder;
        private readonly Dictionary<string, string> m_Done;
        private readonly RunManifest m_Manifest;
        private readonly LayoutCollector m_Collector = new LayoutCollector();
        private readonly List<RectTransform> m_OpenRoots = new List<RectTransform>();

        // ②의 비교 기준 ① 요소 — 아직 남은 ②가 참조하는 것만 두고, 마지막 ②가 쓰면 버린다.
        private readonly Dictionary<string, ElementLayout[]> m_Baselines = new Dictionary<string, ElementLayout[]>();
        private readonly Dictionary<string, int> m_BaselineRefs = new Dictionary<string, int>();
        // 이번 실행에서 새로 찍은 ① — 그 ①을 기준으로 하는 ②는 완료 기록이 있어도 다시 찍는다.
        private readonly HashSet<string> m_RecapturedBaselines = new HashSet<string>();

        private ResultWriter m_Writer;
        private CaptureFrameHost m_Host;
        private IEnumerator m_Routine;
        private bool m_OriginalRunInBackground;
        private string m_OriginalLocale;
        private string m_CurrentLocale;
        private bool m_DriverBegun;
        private int m_Generation;
        private readonly string m_SessionId = DateTime.UtcNow.ToString("HHmmssfff");
        private readonly List<string> m_WriteFailures = new List<string>();
        private int m_WriteFailuresInRow;
        private int m_LastRenderedFrames = -1;
        private double m_LastFrameAdvanceAt;
        private DisplaySpec m_LastApplied;
        private UiTarget m_OpenTarget;
        private object m_OpenHandle;
        private bool m_Cleaning;
        private bool m_SkipRecover;

        // 한 항목 안에서 쓰는 값 (yield 사이에 이어진다)
        private string m_Fail;
        private string m_FailStage;
        private bool m_Abort;
        private bool m_CaptureDone;

        private CaptureRunner(UIResolutionProfile profile, IUIResolutionHook hook, IDisplayDriver driver, CapturePlan plan,
            string runId, string runFolder, string screenshotFolder, Dictionary<string, string> done, RunManifest manifest)
        {
            m_Profile = profile;
            m_Hook = hook;
            m_Driver = driver;
            m_Plan = plan;
            m_RunId = runId;
            m_RunFolder = runFolder;
            m_JsonFolder = Path.Combine(runFolder, "items");
            m_ScreenshotFolder = screenshotFolder;
            m_Done = done;
            m_Manifest = manifest;
        }

        /// <summary>
        /// 새 실행(<paramref name="resumeRunFolder"/> = null) 또는 이어 하기를 시작한다. 시작 전 검사에 걸리면 예외 (아무것도 바꾸지 않는다).
        /// </summary>
        internal static CaptureRunner Start(UIResolutionProfile profile, string hookTypeName, DriverKind driverKind, bool ratioSweep,
            string screenshotRoot, string resumeRunFolder)
        {
            if (Current != null && Current.Status == State.Running)
                throw new InvalidOperationException("이미 실행 중이다.");
            if (IsFlowRunning)
                throw new InvalidOperationException("플로우가 도는 중이다. 끝난 뒤 시작한다.");
            if (!EditorApplication.isPlaying || EditorApplication.isPaused)
                throw new InvalidOperationException("Play 모드(일시정지 아님)에서 시작한다.");
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            IReadOnlyList<string> missing = driverKind == DriverKind.DeviceSimulator
                ? DeviceSimulatorBridge.FindMissingMembers()
                : GameViewResolution.FindMissingMembers();
            if (missing.Count > 0)
                throw new NotSupportedException("이 Unity 버전에서 internal API를 찾지 못했다: " + string.Join(", ", missing));

            IUIResolutionHook hook = HookRegistry.Create(hookTypeName);
            var errors = new List<string>();
            CheckLocales(profile, hook, errors);
            CapturePlan plan = CapturePlan.Build(profile, hook.GetTargets(), driverKind, ratioSweep, errors, hookTypeName);
            if (plan == null)
                throw new InvalidOperationException("계획 오류:\n" + string.Join("\n", errors));

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string resultRoot = Path.GetFullPath(Path.Combine(projectRoot, string.IsNullOrEmpty(profile.resultFolder) ? "UIResolutionResults" : profile.resultFolder));
            string runId;
            string runFolder;
            RunManifest manifest;
            if (string.IsNullOrEmpty(resumeRunFolder))
            {
                runId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                runFolder = Path.Combine(resultRoot, runId);
                if (Directory.Exists(runFolder))
                    throw new InvalidOperationException("같은 이름의 실행 폴더가 있다: " + runFolder);
                manifest = new RunManifest
                {
                    runId = runId,
                    createdAtUtc = DateTime.UtcNow.ToString("o"),
                    unityVersion = Application.unityVersion,
                    driver = driverKind.ToString(),
                    hookType = hookTypeName,
                    profilePath = AssetDatabase.GetAssetPath(profile),
                };
            }
            else
            {
                runFolder = Path.GetFullPath(resumeRunFolder);
                manifest = ReadManifest(runFolder);
                if (manifest == null)
                    throw new InvalidOperationException("manifest.json을 읽지 못했다: " + runFolder);
                if (manifest.driver != driverKind.ToString())
                    throw new InvalidOperationException($"이어 할 실행의 드라이버({manifest.driver})와 지금 고른 드라이버({driverKind})가 다르다.");
                if (manifest.hookType != hookTypeName)
                    throw new InvalidOperationException($"이어 할 실행의 훅({manifest.hookType})과 지금 고른 훅({hookTypeName})이 다르다.");
                runId = manifest.runId;
            }

            string shotFolder = string.IsNullOrEmpty(screenshotRoot)
                ? Path.Combine(runFolder, "screenshots")
                : Path.Combine(Path.GetFullPath(screenshotRoot), runId);
            // 이어 하기는 처음 실행의 스크린샷 폴더를 쓴다 (스크린샷 폴더는 PC마다 다른 EditorPrefs라 바뀌었을 수 있다).
            string shotNote = null;
            if (!string.IsNullOrEmpty(resumeRunFolder) && !string.IsNullOrEmpty(manifest.screenshotFolder)
                && !string.Equals(Path.GetFullPath(manifest.screenshotFolder), Path.GetFullPath(shotFolder), StringComparison.OrdinalIgnoreCase))
            {
                shotNote = $"스크린샷 폴더는 처음 실행 값을 쓴다: {manifest.screenshotFolder} (지금 설정: {shotFolder})";
                shotFolder = manifest.screenshotFolder;
            }
            manifest.screenshotFolder = shotFolder;
            // 앞 실행의 쓰기 스레드가 시간 초과 뒤에도 아직 쓰고 있으면 같은 파일을 동시에 쓰게 된다.
            if (ResultWriter.IsBusy(runFolder, shotFolder))
                throw new InvalidOperationException("이전 실행이 아직 이 폴더에 저장 중이다. 잠시 뒤 다시 시작한다.");

            var rejected = new List<string>();
            var keys = new HashSet<string>();
            foreach (CaptureItem item in plan.Items)
                keys.Add(item.Key);
            Dictionary<string, string> done = string.IsNullOrEmpty(resumeRunFolder)
                ? new Dictionary<string, string>()
                : Checkpoint.LoadVerified(runFolder, Path.Combine(runFolder, "items"), shotFolder, keys, rejected);

            bool planChanged = !string.IsNullOrEmpty(resumeRunFolder) && manifest.planHash != plan.PlanHash;
            manifest.planHash = plan.PlanHash;
            manifest.expectedItems = plan.Items.Count;
            manifest.profilePath = AssetDatabase.GetAssetPath(profile);

            var runner = new CaptureRunner(profile, hook, CreateDriver(driverKind), plan, runId, runFolder, shotFolder, done, manifest);
            if (shotNote != null)
                runner.AddLog(shotNote);
            foreach (string r in rejected)
                runner.AddLog("이어 하기에서 다시 찍음 — " + r);
            if (planChanged)
                runner.AddLog("계획이 앞 실행과 다르다 — 입력 해시가 같은 완료 항목만 건너뛴다.");
            runner.Begin();
            return runner;
        }

        /// <summary>훅이 언어 목록을 주면 프로필의 언어가 그 안에 있는지 시작 전에 본다 (실행 중 TrySetLocale 실패로 멈추기 전에).</summary>
        private static void CheckLocales(UIResolutionProfile profile, IUIResolutionHook hook, List<string> errors)
        {
            if (profile.localePlans == null)
                return;
            IReadOnlyList<string> known = SafeCall(() => hook.GetLocales(), null);
            if (known == null || known.Count == 0)
            {
                // 훅이 언어를 모르는데 언어를 적었으면, 바꾸지 않은 화면을 그 언어로 기록하게 된다.
                foreach (UIResolutionProfile.LocalePlan lp in profile.localePlans)
                {
                    if (lp != null && !string.IsNullOrEmpty(lp.localeId))
                        errors.Add($"프로필에 언어 '{lp.localeId}'가 있지만 훅이 GetLocales를 구현하지 않았다 (언어를 바꾸지 않으려면 localeId를 비운다)");
                }
                return;
            }
            var set = new HashSet<string>(known);
            foreach (UIResolutionProfile.LocalePlan lp in profile.localePlans)
            {
                if (lp != null && !string.IsNullOrEmpty(lp.localeId) && !set.Contains(lp.localeId))
                    errors.Add($"프로필 언어 '{lp.localeId}'를 훅이 모른다 (훅 언어: {string.Join(", ", known)})");
            }
        }

        private static IDisplayDriver CreateDriver(DriverKind kind) =>
            kind == DriverKind.DeviceSimulator ? new DeviceSimulatorDriver() : (IDisplayDriver)new GameViewDriver();

        private void Begin()
        {
            Directory.CreateDirectory(m_JsonFolder);
            m_Writer = new ResultWriter(m_RunFolder, m_JsonFolder, m_ScreenshotFolder, m_Profile.maxPendingWrites, m_Profile.writeRetries);
            m_Manifest.status = "running";
            WriteManifest();
            SessionState.SetString(ActiveRunKey, m_RunFolder);

            // 다시 찍게 될 ②(완료 기록이 없거나, 기준 ①을 다시 찍게 되는 것)만 기준 ①을 붙잡는다.
            var byKey = new Dictionary<string, CaptureItem>();
            foreach (CaptureItem item in m_Plan.Items)
                byKey[item.Key] = item;
            foreach (CaptureItem item in m_Plan.Items)
            {
                if (item.BaselineKey == null)
                    continue;
                bool baselineDone = byKey.TryGetValue(item.BaselineKey, out CaptureItem baseline) && IsDone(baseline);
                if (!IsDone(item) || !baselineDone)
                    m_BaselineRefs[item.BaselineKey] = (m_BaselineRefs.TryGetValue(item.BaselineKey, out int n) ? n : 0) + 1;
            }

            m_OriginalRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            m_OriginalLocale = SafeCall(() => m_Hook.GetCurrentLocale(), string.Empty);
            m_CurrentLocale = m_OriginalLocale;

            m_Host = CaptureFrameHost.Create();
            m_LastFrameAdvanceAt = EditorApplication.timeSinceStartup;
            Current = this;

            EditorApplication.update -= OnUpdate;
            EditorApplication.update += OnUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            EditorApplication.quitting -= OnQuitting;
            EditorApplication.quitting += OnQuitting;

            try
            {
                m_Driver.Begin();
                m_DriverBegun = true;
            }
            catch (Exception e)
            {
                // 아직 아무 UI도 열지 않았다 — 게임 UI를 닫는 복구는 하지 않는다.
                m_SkipRecover = true;
                Finish(State.Aborted, "드라이버 시작 실패: " + e.Message, 5000);
                throw;
            }
            m_Routine = RunAll();
            AddLog($"시작: {m_Plan.Items.Count}개 항목, 이미 끝난 것 {m_Done.Count}개, 드라이버 {m_Driver.Kind}");
        }

        private bool IsDone(CaptureItem item) => m_Done.TryGetValue(item.Key, out string hash) && hash == item.InputHash;

        internal void RequestStop() => Finish(State.Stopped, "사용자가 멈춤", 5000);

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode)
                Finish(State.Stopped, "Play 모드가 끝났다", 5000);
        }

        private void OnBeforeReload() => Finish(State.Stopped, "스크립트 다시 로드", 1500);

        private void OnQuitting() => Finish(State.Stopped, "에디터 종료", 1500);

        private void OnUpdate()
        {
            if (Status != State.Running)
                return;
            try
            {
                DrainOutcomes();
                if (Status != State.Running)
                    return;

                // 렌더 프레임이 멈추면 (일시정지 등) 실시간 기준으로 멈춘다. timeScale=0은 프레임이 계속 돈다 (6000.3 실측).
                double now = EditorApplication.timeSinceStartup;
                if (m_Host == null)
                {
                    Finish(State.Aborted, "캡처 호스트가 사라졌다", 5000);
                    return;
                }
                if (m_Host.RenderedFrames != m_LastRenderedFrames)
                {
                    m_LastRenderedFrames = m_Host.RenderedFrames;
                    m_LastFrameAdvanceAt = now;
                }
                else if (now - m_LastFrameAdvanceAt > m_Profile.frameStallSeconds)
                {
                    Finish(State.Aborted, $"Play 프레임이 {m_Profile.frameStallSeconds}초 동안 진행되지 않았다 (일시정지?)", 5000);
                    return;
                }

                m_Driver.Tick();
                if (!m_Routine.MoveNext() && Status == State.Running)
                    Finish(State.Completed, null, 10000);
            }
            catch (Exception e)
            {
                Finish(State.Aborted, "실행 오류: " + e.Message, 5000);
                Debug.LogException(e);
            }
        }

        private IEnumerator RunAll()
        {
            foreach (CaptureItem item in m_Plan.Items)
            {
                bool baselineRetaken = item.BaselineKey != null && m_RecapturedBaselines.Contains(item.BaselineKey);
                if (IsDone(item) && !baselineRetaken)
                {
                    Skipped++;
                    Done++;
                    if (item.Mode == CaptureMode.OpenAfterResize && m_BaselineRefs.ContainsKey(item.Key))
                        LoadBaselineFromDisk(item);
                    continue;
                }

                // 빈 언어는 "원래 언어"다 — 앞 계획이 바꿔 둔 언어로 찍히지 않게 되돌린다.
                string wantLocale = string.IsNullOrEmpty(item.Locale) ? m_OriginalLocale : item.Locale;
                if (!string.IsNullOrEmpty(wantLocale) && wantLocale != m_CurrentLocale)
                {
                    if (!m_Hook.TrySetLocale(wantLocale, out string err))
                    {
                        Finish(State.Aborted, $"언어 '{wantLocale}'로 바꾸지 못했다: {err}", 5000);
                        yield break;
                    }
                    m_CurrentLocale = wantLocale;
                    IEnumerator settle = WaitRenderedFrames(m_Profile.settleFrames);
                    while (settle.MoveNext())
                        yield return null;
                }

                IEnumerator run = RunItem(item);
                while (run.MoveNext())
                    yield return null;
                if (Status != State.Running)
                    yield break;
                if (m_Abort)
                {
                    Finish(State.Aborted, m_Fail, 5000);
                    yield break;
                }
                ReleaseBaseline(item);
                Done++;
                // 닫은 UI가 다음 항목의 열기 · 캡처에 섞이지 않게 렌더 프레임을 기다린다 (닫힘 처리가 다음 프레임인 UI 매니저 대비).
                IEnumerator gap = WaitRenderedFrames(m_Profile.settleFrames);
                while (gap.MoveNext())
                    yield return null;
            }

            // 마지막 쓰기를 기다린다 (진척이 멈추면 저장 정체로 멈춘다).
            while (m_Writer.Pending > 0)
            {
                DrainOutcomes();
                if (Status != State.Running)
                    yield break;
                if (m_Writer.SecondsSinceProgress > m_Profile.writeStallSeconds)
                {
                    Finish(State.Aborted, $"저장이 {m_Profile.writeStallSeconds}초 동안 진척이 없다 (공유 폴더?)", 1500);
                    yield break;
                }
                yield return null;
            }
            DrainOutcomes();
        }

        private void ReleaseBaseline(CaptureItem item)
        {
            if (item.BaselineKey == null || !m_BaselineRefs.TryGetValue(item.BaselineKey, out int n))
                return;
            if (n <= 1)
            {
                m_BaselineRefs.Remove(item.BaselineKey);
                m_Baselines.Remove(item.BaselineKey);
            }
            else
            {
                m_BaselineRefs[item.BaselineKey] = n - 1;
            }
        }

        private IEnumerator RunItem(CaptureItem item)
        {
            m_Generation++;
            m_Fail = null;
            m_FailStage = null;
            m_Abort = false;
            CurrentItemText = item.Key;
            CaptureResult result = NewResult(item);

            if (!m_Hook.IsSessionHealthy(out string reason))
            {
                Abort("session", "세션이 끊겼다: " + reason);
                yield break;
            }

            // 1. 시작 화면 (①은 찍을 화면, ②는 UI를 열 화면). 같은 화면이 이어지고 지금도 맞으면 다시 적용하지 않는다.
            DisplaySpec first = item.From ?? item.To;
            if (!ReferenceEquals(first, m_LastApplied) || !m_Driver.Matches(DisplayObservation.Read(), out _))
            {
                IEnumerator wait = ApplyAndWait(first);
                while (wait.MoveNext())
                    yield return null;
                if (m_Abort)
                    yield break;
            }
            if (item.From != null)
                result.fromDisplay = DisplayObservation.Read();

            // 2. 열기
            UiOpenResult open;
            try
            {
                open = m_Hook.TryOpen(item.Target);
            }
            catch (Exception e)
            {
                open = UiOpenResult.Failed("TryOpen 예외: " + e.Message);
            }
            m_OpenTarget = item.Target;
            m_OpenHandle = open.Handle;

            if (open.Status == UiOpenStatus.NoData)
            {
                result.status = ItemStatus.NoData;
                result.message = open.Message;
                NoData++;
                IEnumerator put = Enqueue(new ResultWriter.Job { Result = result });
                while (put.MoveNext())
                    yield return null;
                CloseOrRecover(item);
                yield break;
            }
            if (open.Status == UiOpenStatus.Failed)
            {
                IEnumerator f = FailItem(item, result, "open", open.Message);
                while (f.MoveNext())
                    yield return null;
                yield break;
            }

            // 3. 준비 대기
            double readyStart = EditorApplication.timeSinceStartup;
            while (true)
            {
                bool ready = false;
                string readyError = null;
                try
                {
                    ready = m_Hook.IsReady(item.Target, open.Handle, EditorApplication.timeSinceStartup - readyStart);
                }
                catch (Exception e)
                {
                    readyError = "IsReady 예외: " + e.Message;
                }
                if (readyError == null && !ready && EditorApplication.timeSinceStartup - readyStart > m_Profile.readyTimeoutSeconds)
                    readyError = $"{m_Profile.readyTimeoutSeconds}초 안에 준비되지 않았다";
                if (readyError != null)
                {
                    IEnumerator f = FailItem(item, result, "ready", readyError);
                    while (f.MoveNext())
                        yield return null;
                    yield break;
                }
                if (ready)
                    break;
                yield return null;
            }

            // 4. ②: 연 채로 화면 바꾸기 (UI를 다시 열거나 safe area를 다시 적용하지 않는다). ①: 연 뒤 레이아웃이 자리 잡을 프레임.
            if (item.From != null)
            {
                IEnumerator wait = ApplyAndWait(item.To);
                while (wait.MoveNext())
                    yield return null;
                if (m_Abort)
                {
                    CloseQuietly();
                    yield break;
                }
            }
            else
            {
                IEnumerator settle = WaitRenderedFrames(m_Profile.settleFrames);
                while (settle.MoveNext())
                    yield return null;
            }

            // 5. 쓰기 자리 대기 → 프레임 끝 캡처
            IEnumerator slot = WaitWriterSlot();
            while (slot.MoveNext())
                yield return null;
            if (m_Abort || Status != State.Running)
            {
                CloseQuietly();
                yield break;
            }

            IEnumerator cap = Capture(item, result, open.Roots);
            while (cap.MoveNext())
                yield return null;
            if (m_Abort)
            {
                CloseQuietly();
                yield break;
            }
            if (m_Fail != null)
            {
                IEnumerator f = FailItem(item, result, m_FailStage, m_Fail);
                while (f.MoveNext())
                    yield return null;
                yield break;
            }

            CloseOrRecover(item);
        }

        private IEnumerator ApplyAndWait(DisplaySpec spec)
        {
            try
            {
                m_Driver.Apply(spec);
                m_LastApplied = spec;
            }
            catch (Exception e)
            {
                m_LastApplied = null;
                Abort("display", $"화면 {spec} 적용 실패: {e.Message}");
                yield break;
            }

            // 화면 · safe area가 기대값과 같고, 그 상태로 settleFrames 렌더 프레임 동안 바뀌지 않아야 한다.
            // (6000.3 실측: Simulator는 safe area가 먼저, Screen 크기 · CanvasScaler 배율은 2프레임 뒤에 바뀐다)
            double start = EditorApplication.timeSinceStartup;
            int stableFrom = -1;
            DisplayObservation last = default;
            while (true)
            {
                DisplayObservation now = DisplayObservation.Read();
                if (m_Driver.Matches(now, out string mismatch))
                {
                    if (stableFrom < 0 || !now.SameAs(last))
                        stableFrom = m_Host.RenderedFrames;
                    else if (m_Host.RenderedFrames - stableFrom >= m_Profile.settleFrames)
                        yield break;
                }
                else
                {
                    stableFrom = -1;
                    if (EditorApplication.timeSinceStartup - start > m_Profile.displayTimeoutSeconds)
                    {
                        m_LastApplied = null;
                        Abort("display", $"화면 {spec}이 {m_Profile.displayTimeoutSeconds}초 안에 맞지 않았다: {mismatch}");
                        yield break;
                    }
                }
                last = now;
                yield return null;
            }
        }

        private IEnumerator WaitRenderedFrames(int frames)
        {
            int target = m_Host.RenderedFrames + frames;
            while (m_Host != null && m_Host.RenderedFrames < target)
                yield return null;
        }

        /// <summary>쓰기 대기열에 자리가 날 때까지 기다린다. 저장 진척이 writeStallSeconds 동안 없으면 실행을 멈춘다.</summary>
        private IEnumerator WaitWriterSlot()
        {
            while (!m_Writer.CanAccept)
            {
                DrainOutcomes();
                if (Status != State.Running)
                    yield break;
                if (m_Writer.SecondsSinceProgress > m_Profile.writeStallSeconds)
                {
                    Abort("write", $"저장이 {m_Profile.writeStallSeconds}초 동안 진척이 없다 (공유 폴더?)");
                    yield break;
                }
                yield return null;
            }
        }

        private IEnumerator Enqueue(ResultWriter.Job job)
        {
            IEnumerator slot = WaitWriterSlot();
            while (slot.MoveNext())
                yield return null;
            if (!m_Abort && Status == State.Running)
                m_Writer.Enqueue(job);
        }

        private IEnumerator Capture(CaptureItem item, CaptureResult result, IReadOnlyList<RectTransform> roots)
        {
            int generation = m_Generation;
            m_CaptureDone = false;
            List<LayoutCollector.Item> collected = null;
            DisplayObservation display = default;
            string mismatch = null;

            m_Host.RequestCapture(
                frame =>
                {
                    if (generation != m_Generation)
                        return false;
                    display = DisplayObservation.Read();
                    // 화면이 맞지 않으면 찍지 않는다 (불일치 화면을 찍고 복사하는 비용을 아낀다).
                    if (!m_Driver.Matches(display, out mismatch))
                        return false;
                    collected = m_Collector.Collect(roots, m_Hook, item.Target);
                    result.frame = frame;
                    return true;
                },
                (texture, frame) =>
                {
                    try
                    {
                        if (generation != m_Generation)
                            return;
                        if (texture.width != display.width || texture.height != display.height)
                        {
                            m_FailStage = "capture";
                            m_Fail = $"캡처 크기 {texture.width}x{texture.height}가 화면 {display.width}x{display.height}와 다르다";
                            return;
                        }
                        result.display = display;
                        Finalize(item, result, collected);
                        // 텍스처와 독립된 바이트만 쓰기 스레드로 넘긴다 (자리는 WaitWriterSlot에서 확보했다).
                        byte[] pixels = texture.GetRawTextureData<byte>().ToArray();
                        m_Writer.Enqueue(new ResultWriter.Job
                        {
                            Result = result,
                            Pixels = pixels,
                            Width = texture.width,
                            Height = texture.height,
                            Format = texture.graphicsFormat,
                        });
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(texture);
                        m_CaptureDone = true;
                    }
                },
                e =>
                {
                    if (generation == m_Generation)
                    {
                        if (mismatch != null)
                        {
                            Abort("display", "캡처 프레임의 화면이 기대값과 다르다: " + mismatch);
                        }
                        else
                        {
                            m_FailStage = "capture";
                            m_Fail = "캡처 예외: " + e.Message;
                        }
                    }
                    m_CaptureDone = true;
                });

            double start = EditorApplication.timeSinceStartup;
            while (!m_CaptureDone && !m_Abort)
            {
                if (EditorApplication.timeSinceStartup - start > m_Profile.frameStallSeconds)
                {
                    m_Host.CancelCapture();
                    m_FailStage = "capture";
                    m_Fail = "캡처 요청이 끝나지 않았다";
                    yield break;
                }
                yield return null;
            }
        }

        private void Finalize(CaptureItem item, CaptureResult result, List<LayoutCollector.Item> collected)
        {
            result.status = ItemStatus.Captured;
            if (collected == null)
                collected = new List<LayoutCollector.Item>();
            var elements = new ElementLayout[collected.Count];
            for (int i = 0; i < collected.Count; i++)
                elements[i] = collected[i].Layout;
            result.elements = elements;

            List<Hint> hints = HintEvaluator.Evaluate(collected, result.display, m_Driver.SimulatesSafeArea);
            if (item.Mode == CaptureMode.ResizeWhileOpen && item.BaselineKey != null)
            {
                if (m_Baselines.TryGetValue(item.BaselineKey, out ElementLayout[] baseline))
                {
                    bool safeDiffers = NormalizedSafeArea(result.fromDisplay) != NormalizedSafeArea(result.display);
                    hints.AddRange(HintEvaluator.CompareResize(baseline, elements, safeDiffers));
                    result.baselineCompare = "compared";
                }
                else
                {
                    // 기준 ①이 실패 · 데이터 없음이었거나 읽지 못했다 — "차이 없음"과 구분한다.
                    result.baselineCompare = "no_baseline";
                }
            }
            HintEvaluator.ApplyIgnoreRules(hints, item.Target.Id, m_Profile.ignoreRules);
            result.hints = hints.ToArray();

            if (item.Mode == CaptureMode.OpenAfterResize)
            {
                m_RecapturedBaselines.Add(item.Key);
                if (m_BaselineRefs.ContainsKey(item.Key))
                    m_Baselines[item.Key] = elements;
            }
        }

        private static Rect NormalizedSafeArea(in DisplayObservation d) =>
            d.width <= 0 || d.height <= 0 ? Rect.zero
                : new Rect(Mathf.Round(d.safeArea.x / d.width * 1000f), Mathf.Round(d.safeArea.y / d.height * 1000f),
                    Mathf.Round(d.safeArea.width / d.width * 1000f), Mathf.Round(d.safeArea.height / d.height * 1000f));

        private IEnumerator FailItem(CaptureItem item, CaptureResult result, string stage, string message)
        {
            Failed++;
            result.status = ItemStatus.Failed;
            result.failStage = stage;
            result.message = message;
            AddLog($"실패 [{stage}] {item.Key}: {message}");
            m_Generation++; // 늦게 오는 캡처 콜백을 버린다
            m_Host.CancelCapture();
            m_Fail = null;
            CloseQuietly();
            if (!Recover(out string why))
            {
                Abort("recover", "기본 상태로 되돌리지 못해 멈춘다: " + why);
                // 실패 기록은 남긴다 (자리가 있을 때만 — 멈추는 중이라 기다리지 않는다).
                if (m_Writer.CanAccept)
                    m_Writer.Enqueue(new ResultWriter.Job { Result = result });
                yield break;
            }
            IEnumerator put = Enqueue(new ResultWriter.Job { Result = result });
            while (put.MoveNext())
                yield return null;
            IEnumerator settle = WaitRenderedFrames(m_Profile.settleFrames);
            while (settle.MoveNext())
                yield return null;
        }

        private void CloseOrRecover(CaptureItem item)
        {
            try
            {
                m_Hook.Close(item.Target, m_OpenHandle);
                m_OpenTarget = null;
                m_OpenHandle = null;
            }
            catch (Exception e)
            {
                AddLog($"Close 예외 {item.Key}: {e.Message} — 기본 상태로 되돌린다");
                m_OpenTarget = null;
                m_OpenHandle = null;
                if (!Recover(out string why))
                    Abort("recover", "Close 실패 뒤 기본 상태로 되돌리지 못했다: " + why);
            }
        }

        private void CloseQuietly()
        {
            if (m_OpenTarget == null)
                return;
            try
            {
                m_Hook.Close(m_OpenTarget, m_OpenHandle);
            }
            catch (Exception e)
            {
                AddLog("Close 예외(무시하고 복구): " + e.Message);
            }
            m_OpenTarget = null;
            m_OpenHandle = null;
        }

        /// <summary>훅의 ResetToBaseState 뒤 남은 루트가 없어야 계속한다.</summary>
        private bool Recover(out string why)
        {
            why = null;
            bool ok;
            try
            {
                ok = m_Hook.ResetToBaseState();
            }
            catch (Exception e)
            {
                why = "ResetToBaseState 예외: " + e.Message;
                return false;
            }
            if (!ok)
            {
                why = "ResetToBaseState가 false";
                return false;
            }
            m_OpenRoots.Clear();
            try
            {
                m_Hook.CollectOpenRoots(m_OpenRoots);
            }
            catch (Exception e)
            {
                why = "CollectOpenRoots 예외: " + e.Message;
                return false;
            }
            foreach (RectTransform rt in m_OpenRoots)
            {
                if (rt != null && rt.gameObject.activeInHierarchy)
                {
                    why = "닫히지 않은 UI가 남았다: " + rt.name;
                    return false;
                }
            }
            return true;
        }

        private void Abort(string stage, string message)
        {
            m_Abort = true;
            m_FailStage = stage;
            m_Fail = message;
        }

        private CaptureResult NewResult(CaptureItem item) => new CaptureResult
        {
            runId = m_RunId,
            itemKey = item.Key,
            inputHash = item.InputHash,
            captureId = m_RunId + "#" + m_SessionId + "#" + m_Generation,
            baselineKey = item.BaselineKey,
            targetId = item.Target.Id,
            openChain = ToArray(item.Target.OpenChain),
            dataMemo = item.DataMemo,
            mode = item.Mode,
            locale = item.Locale,
            driver = m_Driver.Kind.ToString(),
            safeAreaCheck = m_Driver.SimulatesSafeArea ? "checked" : "unknown",
            presetId = item.To.PresetId,
            fromPresetId = item.From?.PresetId,
            deviceAssetPath = item.To.DeviceAssetPath,
            deviceGuid = item.To.DeviceGuid,
            deviceDefinitionHash = item.To.DefinitionHash,
        };

        /// <summary>쓰기 결과를 거둔다. 체크포인트는 쓰기 스레드가 이미 적었다.</summary>
        private void DrainOutcomes()
        {
            if (m_Writer == null)
                return;
            while (m_Writer.TryDequeue(out ResultWriter.Outcome o))
            {
                if (o.Error == null)
                {
                    m_WriteFailuresInRow = 0;
                    if (o.Result != null && o.Result.status == ItemStatus.Captured)
                        Captured++;
                    continue;
                }
                m_WriteFailuresInRow++;
                m_WriteFailures.Add($"{o.Result?.itemKey}: {o.Error.Message}");
                AddLog($"저장 실패 {o.Result?.itemKey}: {o.Error.Message}");
                if (m_WriteFailuresInRow >= 3 && Status == State.Running)
                    Finish(State.Aborted, "저장이 연속 3번 실패했다: " + o.Error.Message, 1500);
            }
        }

        private void LoadBaselineFromDisk(CaptureItem item)
        {
            string path = Path.Combine(m_JsonFolder, ResultPaths.FileStem(item.Key) + ".json");
            try
            {
                var r = JsonUtility.FromJson<CaptureResult>(File.ReadAllText(path));
                if (r != null && r.elements != null)
                    m_Baselines[item.Key] = r.elements;
            }
            catch (Exception e)
            {
                AddLog($"이전 ① 결과를 읽지 못해 ② 비교를 건너뛴다 {item.Key}: {e.Message}");
            }
        }

        /// <summary>정리 — 여러 번 불려도 한 번만 한다. 각 단계 실패는 기록만 하고 다음 단계로 가고, 구독 해제 · 호스트 제거는 반드시 한다.</summary>
        private void Finish(State state, string message, int drainTimeoutMs)
        {
            if (m_Cleaning || Status != State.Running)
                return;
            m_Cleaning = true;
            Status = state;
            StatusMessage = message;
            var warnings = new List<string>();
            try
            {
                if (message != null)
                    AddLog((state == State.Completed ? "끝: " : "멈춤: ") + message);
                m_Generation++;
                if (m_Host != null)
                    m_Host.CancelCapture();

                if (EditorApplication.isPlaying)
                {
                    if (m_OpenTarget != null)
                        CloseQuietly();
                    if (state != State.Completed && !m_SkipRecover && !Recover(out string why))
                        warnings.Add("기본 상태 복구 실패: " + why);
                    if (!string.IsNullOrEmpty(m_OriginalLocale) && m_CurrentLocale != m_OriginalLocale)
                    {
                        string err = null;
                        bool ok = SafeCall(() => m_Hook.TrySetLocale(m_OriginalLocale, out err), false);
                        if (!ok)
                            warnings.Add($"원래 언어 '{m_OriginalLocale}'로 되돌리지 못했다: {err}");
                    }
                }

                if (m_DriverBegun)
                {
                    try
                    {
                        if (!m_Driver.End(out string detail))
                            warnings.Add(detail);
                    }
                    catch (Exception e)
                    {
                        warnings.Add("화면 되돌리기 실패: " + e.Message + " (Game 뷰로 돌아온 뒤 창의 [Game 뷰 사이즈 정리]를 누른다)");
                    }
                }
                Application.runInBackground = m_OriginalRunInBackground;

                if (m_Writer != null)
                {
                    if (!m_Writer.Drain(drainTimeoutMs))
                        warnings.Add("저장이 제한 시간 안에 끝나지 않았다 — 끝나지 않은 항목은 이어 하기 때 다시 찍는다 (저장이 끝날 때까지 같은 폴더로 새로 시작할 수 없다)");
                    DrainOutcomes();
                }
            }
            catch (Exception e)
            {
                warnings.Add("정리 중 예외: " + e.Message);
                Debug.LogException(e);
            }
            finally
            {
                if (m_Host != null)
                    UnityEngine.Object.DestroyImmediate(m_Host.gameObject);
                m_Host = null;
                m_Baselines.Clear();
                m_BaselineRefs.Clear();
                EditorApplication.update -= OnUpdate;
                EditorApplication.playModeStateChanged -= OnPlayModeChanged;
                AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
                EditorApplication.quitting -= OnQuitting;
                CurrentItemText = null;

                m_Manifest.status = state.ToString().ToLowerInvariant();
                m_Manifest.statusMessage = message;
                m_Manifest.restoreWarnings = warnings.ToArray();
                // 저장 실패가 하나라도 있으면 "끝났지만 빠진 것 있음" — 이어 하기로 다시 찍는다.
                m_Manifest.writeFailures = m_WriteFailures.ToArray();
                if (m_WriteFailures.Count > 0)
                    AddLog($"저장 실패 {m_WriteFailures.Count}건 — 이어 하기로 다시 찍는다");
                WriteManifest();
                foreach (string w in warnings)
                    AddLog("되돌리기 경고: " + w);
                if (warnings.Count == 0 && m_WriteFailures.Count == 0)
                    SessionState.EraseString(ActiveRunKey);
            }
        }

        private void WriteManifest()
        {
            try
            {
                Directory.CreateDirectory(m_RunFolder);
                ResultWriter.WriteAtomic(Path.Combine(m_RunFolder, "manifest.json"), Encoding.UTF8.GetBytes(JsonUtility.ToJson(m_Manifest, true)));
            }
            catch (Exception e)
            {
                AddLog("manifest.json 쓰기 실패: " + e.Message);
            }
        }

        internal static RunManifest ReadManifest(string runFolder)
        {
            string path = Path.Combine(runFolder, "manifest.json");
            if (!File.Exists(path))
                return null;
            try
            {
                return JsonUtility.FromJson<RunManifest>(File.ReadAllText(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void AddLog(string line)
        {
            Log.Add(DateTime.Now.ToString("HH:mm:ss") + " " + line);
            if (Log.Count > 500)
                Log.RemoveAt(0);
        }

        private static T SafeCall<T>(Func<T> f, T fallback)
        {
            try
            {
                return f();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HB_UIResolution] 훅 예외: " + e.Message);
                return fallback;
            }
        }

        private static string[] ToArray(IReadOnlyList<string> list)
        {
            var a = new string[list.Count];
            for (int i = 0; i < a.Length; i++)
                a[i] = list[i];
            return a;
        }
    }
}
