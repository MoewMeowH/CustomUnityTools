using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>
    /// Tools &gt; HB &gt; Perf Tools &gt; Viewer — 가져온 세션 목록 · 배너 · 타임라인 · 히치 / 수동 저장 상세 · 이벤트, 내보내기.
    /// 처음엔 header · 1초 요약 · 이벤트 · 히치 인덱스(첫 줄)만 읽고, 히치 · 수동 저장 프레임과 스크린샷은 고를 때 읽는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal sealed partial class PerfViewerWindow : EditorWindow
    {
        // 직렬화되는 값이라 새 탭은 끝에 붙인다
        private enum Tab { Overview, Timeline, Hitches, Manual, Events, Census }

        private enum EventFilter { All, Errors, Warnings, Scenes, MarksScopes, HitchSave, MemorySignals, Recorder }

        private struct SessionItem
        {
            public string Dir, Name;
            public bool Abnormal;
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        [SerializeField] private string m_SelectedDir;
        [SerializeField] private Tab m_Tab;
        [SerializeField] private bool m_ShowImport;

        private readonly List<SessionItem> m_Sessions = new List<SessionItem>();
        private PerfSessionData m_Data;
        private PerfSessionStats m_Stats;
        private PerfSignalStats m_SignalStats;
        private Vector2 m_ListScroll, m_ContentScroll, m_EventScroll;
        private string m_Status;
        private readonly PerfGraph m_Graph = new PerfGraph();
        private AdbImportPanel m_Import;
        // Load 때 한 번 만든다 (OnGUI는 마우스 이동마다 돈다)
        private readonly List<KeyValuePair<string, MessageType>> m_Banners = new List<KeyValuePair<string, MessageType>>();
        private List<PerfPauseInterval> m_Pauses = new List<PerfPauseInterval>();

        // 타임라인 보이는 범위 (RawMs)
        private double m_ViewStart, m_ViewEnd;
        private Vector2 m_MouseDownPos;
        private bool m_Dragging;
        private double m_HoverT = double.NaN;

        // 개요 탭 Mark 구간
        [SerializeField] private float m_SegmentWarmup = (float)PerfSegmentStats.DefaultWarmupSec;
        [SerializeField] private string m_SegmentPrefix = "";
        private bool m_HasMarks;
        private List<string[]> m_SegmentRows = new List<string[]>();
        private Vector2 m_SegmentScroll;

        // 이벤트 탭
        private EventFilter m_EventFilter;
        private string m_EventSearch = "";
        private List<int> m_FilteredEvents;
        private EventFilter m_FilteredFor;
        private string m_FilteredSearch;

        [MenuItem("Tools/HB/Perf Tools/Viewer")]
        private static void Open()
        {
            var window = GetWindow<PerfViewerWindow>("HB Perf Viewer");
            window.minSize = new Vector2(820, 480);
        }

        /// <summary>가져오기가 끝난 세션을 연다.</summary>
        internal void ShowSession(string dir)
        {
            m_ShowImport = false;
            RefreshList();
            Load(dir);
            Repaint();
        }

        private void OnEnable()
        {
            wantsMouseMove = true;
            m_Import = new AdbImportPanel(this);
            RefreshList();
            if (!string.IsNullOrEmpty(m_SelectedDir) && Directory.Exists(m_SelectedDir)) Load(m_SelectedDir);
        }

        private void OnDisable()
        {
            ReleaseSnapshot();
            m_Import?.Dispose();
            m_Import = null;
        }

        private void Update()
        {
            if (m_Import != null && m_Import.Tick()) Repaint();
        }

        private void RefreshList()
        {
            m_Sessions.Clear();
            foreach (string dir in PerfSessionStore.ListSessions(PerfSessionStore.Root))
            {
                m_Sessions.Add(new SessionItem
                {
                    Dir = dir,
                    Name = Path.GetFileName(dir),
                    Abnormal = File.Exists(Path.Combine(dir, SessionSchema.AbnormalExitFile)) || File.Exists(Path.Combine(dir, SessionSchema.LockFile))
                });
            }
        }

        private void Load(string dir)
        {
            ReleaseSnapshot();
            m_Data = PerfSessionReader.Read(dir);
            // adb 가져오기 밖으로 들어온 세션(직접 복사 · 이 PC 녹화)도 [AI용 복사]가 PNG를 가리키게 없는 PNG를 만든다
            PerfScreenshotConverter.ConvertSession(dir, m_Data.Warnings);
            m_Stats = PerfSessionStats.Compute(m_Data);
            m_SignalStats = PerfSignalStats.Compute(m_Data);
            m_SignalRows = m_SignalStats.Rows();
            m_Pauses = m_Data.PauseIntervals();
            m_HasMarks = m_Data.Events.Any(e => e.kind == "mark");
            ComputeSegments();
            ResetCensusSelection();
            BuildBanners();
            m_SelectedDir = dir;
            m_FilteredEvents = null;
            ResetView();
            m_Status = null;
        }

        private void FullRange(out double start, out double end)
        {
            start = 0;
            end = m_Stats != null ? m_Stats.EndRawMs : 0;
            if (end <= start) end = start + 1000;
        }

        private void ResetView() => FullRange(out m_ViewStart, out m_ViewEnd);

        // ---- 그리기 ----

        private void OnGUI()
        {
            DrawToolbar();
            EditorGUILayout.BeginHorizontal();
            DrawSessionList();
            EditorGUILayout.BeginVertical();
            if (m_ShowImport) m_Import.OnGUI();
            else if (m_Data == null) EditorGUILayout.HelpBox("왼쪽에서 세션을 고르세요. Android 기기 세션은 [Android 가져오기], 이 PC 녹화(에디터 Play Mode · Windows 플레이어)는 [폴더 열기…]로 엽니다.", MessageType.Info);
            else DrawSession();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            string root = PerfSessionStore.Root;
            GUILayout.Label(new GUIContent("세션 폴더: " + root, root), EditorStyles.miniLabel, GUILayout.MaxWidth(420));
            // 가져오기가 도는 동안에는 받을 자리를 바꾸지 못하게
            bool importBusy = m_Import != null && m_Import.IsBusy;
            using (new EditorGUI.DisabledScope(importBusy))
            {
                if (GUILayout.Button(new GUIContent("변경", "가져온 세션을 둘 폴더 (이 PC · 사용자 설정)"), EditorStyles.toolbarButton, GUILayout.Width(40)))
                {
                    string picked = EditorUtility.OpenFolderPanel("가져온 세션 폴더", root, "");
                    if (!string.IsNullOrEmpty(picked))
                    {
                        PerfSessionStore.Root = picked;
                        RefreshList();
                    }
                    GUIUtility.ExitGUI();
                }
            }
            using (new EditorGUI.DisabledScope(PerfSessionStore.IsDefaultRoot || importBusy))
            {
                if (GUILayout.Button(new GUIContent("기본", PerfSessionStore.DefaultRoot), EditorStyles.toolbarButton, GUILayout.Width(40)))
                {
                    PerfSessionStore.ResetRoot();
                    RefreshList();
                    GUIUtility.ExitGUI();
                }
            }
            if (GUILayout.Button("탐색기", EditorStyles.toolbarButton, GUILayout.Width(48)))
            {
                Directory.CreateDirectory(root);
                EditorUtility.RevealInFinder(root);
            }
            if (GUILayout.Button("새로고침", EditorStyles.toolbarButton, GUILayout.Width(56)))
            {
                RefreshList();
                if (m_Data != null && Directory.Exists(m_Data.Directory)) Load(m_Data.Directory);
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button(new GUIContent("폴더 열기…", "세션 폴더 하나를 직접 연다 (이 PC 녹화: " + PerfSessionStore.LocalRecordRoot + ")"), EditorStyles.toolbarButton, GUILayout.Width(70)))
            {
                string start = Directory.Exists(PerfSessionStore.LocalRecordRoot) ? PerfSessionStore.LocalRecordRoot : root;
                string picked = EditorUtility.OpenFolderPanel("세션 폴더 열기", start, "");
                if (!string.IsNullOrEmpty(picked))
                {
                    if (PerfSessionStore.LooksLikeSession(picked))
                    {
                        m_ShowImport = false;
                        Load(picked);
                    }
                    else m_Status = "세션 폴더가 아닙니다 (header.json · summary_1s.ndjson · session.lock 없음): " + picked;
                }
                GUIUtility.ExitGUI();
            }
            GUILayout.FlexibleSpace();
            bool showImport = GUILayout.Toggle(m_ShowImport, "Android 가져오기", EditorStyles.toolbarButton, GUILayout.Width(110));
            if (showImport != m_ShowImport)
            {
                // 이 클릭 이벤트 안에서 아래 영역 구조가 바뀌므로 여기서 끊고 다음 레이아웃부터 그린다
                m_ShowImport = showImport;
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(m_Status)) EditorGUILayout.HelpBox(m_Status, MessageType.None);
        }

        private void DrawSessionList()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(230));
            m_ListScroll = EditorGUILayout.BeginScrollView(m_ListScroll);
            if (m_Data != null && !m_Sessions.Any(s => s.Dir == m_Data.Directory))
            {
                EditorGUILayout.LabelField("열린 폴더", EditorStyles.miniBoldLabel);
                GUILayout.Toggle(true, new GUIContent(m_Data.Name, m_Data.Directory), "Button");
                EditorGUILayout.Space(4);
            }
            if (m_Sessions.Count == 0) EditorGUILayout.HelpBox("가져온 세션이 없습니다.", MessageType.None);
            foreach (var s in m_Sessions)
            {
                bool selected = m_Data != null && m_Data.Directory == s.Dir;
                var label = new GUIContent((s.Abnormal ? "⚠ " : "") + s.Name, s.Abnormal ? "비정상 종료 또는 lock 남음" : s.Dir);
                if (GUILayout.Toggle(selected, label, "Button") && !selected)
                {
                    m_ShowImport = false;
                    Load(s.Dir);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void DrawSession()
        {
            DrawBanners();
            int hitches = m_Data.HitchGroups.Count, manual = m_Data.ManualSaves.Count, census = m_Data.Censuses.Count, events = m_Data.Events.Count;
            var tab = (Tab)GUILayout.Toolbar((int)m_Tab, new[]
            {
                "개요", "타임라인", $"히치 ({hitches})", $"수동 저장 ({manual})", $"이벤트 ({events})", $"Census ({census})"
            });
            if (tab != m_Tab)
            {
                m_Tab = tab;
                GUIUtility.ExitGUI();
            }
            switch (m_Tab)
            {
                case Tab.Overview:
                    m_ContentScroll = EditorGUILayout.BeginScrollView(m_ContentScroll);
                    DrawOverview();
                    EditorGUILayout.EndScrollView();
                    break;
                case Tab.Timeline: DrawTimeline(); break;
                case Tab.Hitches: DrawHitches(); break;
                case Tab.Manual: DrawManualSaves(); break;
                case Tab.Census: DrawCensus(); break;
                case Tab.Events: DrawEvents(); break;
            }
            DrawExportBar();
        }

        private void DrawBanners()
        {
            foreach (var b in m_Banners) EditorGUILayout.HelpBox(b.Key, b.Value);
        }

        private void BuildBanners()
        {
            m_Banners.Clear();
            var d = m_Data;
            void Add(string text, MessageType type) => m_Banners.Add(new KeyValuePair<string, MessageType>(text, type));
            if (d.IsAbnormalExit)
            {
                string why;
                if (d.AbnormalKind == SessionSchema.AbnormalBackgroundEnd) why = "일시정지 중 종료 (backgroundEnd) — 백그라운드에서 quitting 없이 끝남 (Android 최근 앱 밀기 등).";
                else if (d.AbnormalKind == SessionSchema.AbnormalForegroundAbnormal) why = "비정상 종료 (foregroundAbnormal) — 크래시 · 강제 종료 추정.";
                else if (d.LockPresent) why = "session.lock이 남아 있음 — 아직 녹화 중이거나 비정상 종료 (다음 실행 때 판정).";
                else why = "header.json이 정상 종료로 바뀌지 않음 (cleanExit: false).";
                Add(why + "\n남은 범위는 마지막으로 flush된 1초까지입니다 (최대 약 1초 손실). 메모리에만 있던 링 60초는 복구되지 않습니다.", MessageType.Warning);
            }
            if (d.Header?.previousSession != null && d.Header.previousSession.abnormalExit)
                Add($"앞 세션 {d.Header.previousSession.id}이(가) 비정상 종료였습니다 ({d.Header.previousSession.kind}).", MessageType.Info);

            int writeErrors = d.Events.Count(e => e.kind == "write_error");
            if (writeErrors > 0) Add($"쓰기 오류 {writeErrors}건 — 이벤트 탭에서 write_error를 보세요. 그 종류의 파일이 세션 도중 꺼졌을 수 있습니다.", MessageType.Warning);

            bool bigLimit = (d.Header != null && d.Header.storageLimitHit) || d.Events.Any(e => e.kind == "storage_limit" && e.text != "journal");
            bool journalLimit = (d.Header != null && d.Header.journalLimitHit) || d.Events.Any(e => e.kind == "storage_limit" && e.text == "journal");
            if (bigLimit) Add("저장 한도: 큰 파일(히치 · 수동 저장 · 스크린샷)을 더 쓰지 않은 구간이 있습니다.", MessageType.Warning);
            if (journalLimit) Add("저장 한도: 1초 기록이 한도를 넘어 Mark · 스코프 이벤트를 버린 구간이 있습니다 (1초 요약은 계속).", MessageType.Warning);

            var drops = d.DropTotals();
            if (drops.Count > 0)
                Add("누락: " + string.Join(", ", drops.OrderByDescending(p => p.Value).Select(p => p.Key + " " + p.Value.ToString(Inv))) +
                    (d.Header != null && d.Header.cleanExit ? "" : " (1초 요약 합)"), MessageType.Warning);

            if (d.Warnings.Count > 0)
                Add("읽기 경고:\n" + string.Join("\n", d.Warnings.Take(8)) + (d.Warnings.Count > 8 ? $"\n… 외 {d.Warnings.Count - 8}건" : ""), MessageType.Warning);
        }

        // ---- 개요 ----

        private static void Row(string label, string value)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(170));
            EditorGUILayout.SelectableLabel(value ?? "-", GUILayout.Height(EditorGUIUtility.singleLineHeight));
            EditorGUILayout.EndHorizontal();
        }

        internal static string Ms(double v) => v.ToString("0.##", Inv) + " ms";
        internal static string Mb(long bytes) => bytes > 0 ? (bytes / (1024.0 * 1024.0)).ToString("0.#", Inv) + " MB" : "-";
        internal static string Sec(double rawMs) => (rawMs / 1000.0).ToString("0.0", Inv) + " s";

        private void DrawOverview()
        {
            var h = m_Data.Header;
            var s = m_Stats;
            EditorGUILayout.LabelField("세션", EditorStyles.boldLabel);
            Row("폴더", m_Data.Directory);
            if (h != null)
            {
                Row("시작 (UTC)", h.startedAtUtc);
                Row("종료 (UTC)", string.IsNullOrEmpty(h.endedAtUtc) ? "(정상 종료 기록 없음)" : h.endedAtUtc);
                Row("앱", $"{h.appId} {h.appVersion}");
                Row("빌드", $"{h.platform} · {(h.isEditor ? "에디터" : h.developmentBuild ? "Development" : "릴리즈 (Development 아님)")} · Unity {h.unityVersion} · HB_PerfTools {h.packageVersion}");
                if (h.device != null)
                {
                    Row("기기", $"{h.device.model} · {h.device.os}" + (h.device.apiLevel > 0 ? $" · API {h.device.apiLevel}" : ""));
                    Row("그래픽", $"{h.device.graphicsApi} · {h.device.graphicsDevice} · 화면 {h.device.screenWidth}×{h.device.screenHeight}");
                    Row("CPU · 메모리", $"{h.device.processor} ×{h.device.processorCount} · {h.device.systemMemoryMB} MB");
                }
                if (h.features != null)
                {
                    Row("기능", $"ATrace {h.features.androidTrace} · 스크린샷 {h.features.screenshot} · Census {h.features.census} · 원격 {h.features.remote ?? "-"}");
                    Row("기기 신호", $"발열 {h.features.thermal ?? "-"} · 발열 여유 {h.features.thermalHeadroom ?? "-"} · 메모리 {h.features.memorySignals ?? "-"} · 배터리 {h.features.battery ?? "-"}");
                }
                if (h.counters != null && h.counters.Length > 0)
                {
                    var invalid = h.counters.Where(c => !c.valid).Select(c => c.name).ToArray();
                    Row("카운터", $"{h.counters.Length - invalid.Length}/{h.counters.Length} 열림" + (invalid.Length > 0 ? " — 측정 안 됨: " + string.Join(", ", invalid) : ""));
                }
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("프레임 (1초 요약 기준)", EditorStyles.boldLabel);
            Row("기록", s.DurationText());
            Row("프레임 시간 평균 · 최대", $"{Ms(s.WallAvgMs)} ({s.AvgFps.ToString("0.#", Inv)} fps) · {Ms(s.WallMaxMs)}");
            Row("1% low (근사)", s.P1LowK > 0 ? $"{Ms(s.P1LowApproxMs)} ({s.P1LowApproxFps.ToString("0.#", Inv)} fps) — 초별 최대 프레임 {s.P1LowK}개 평균" : "-");
            Row("CPU 메인 평균 · 최대", PerfSessionStats.IfMeasured(m_Data, PerfCounter.CpuMain, $"{Ms(s.CpuMainAvgMs)} · {Ms(s.CpuMainMaxMs)}"));
            Row("CPU 렌더 평균 · 최대", PerfSessionStats.IfMeasured(m_Data, PerfCounter.CpuRender, $"{Ms(s.CpuRenderAvgMs)} · {Ms(s.CpuRenderMaxMs)}"));
            Row("GPU 평균 · 최대", s.GpuValidFrames > 0 ? $"{Ms(s.GpuAvgMs)} · {Ms(s.GpuMaxMs)} (유효 표본 {s.GpuValidFrames.ToString(Inv)} / {s.Frames.ToString(Inv)})" : "GPU 표본 없음 (Frame Timing Stats 꺼짐 또는 미지원)");
            Row("Draw · SetPass 평균", PerfSessionStats.IfMeasured(m_Data, PerfCounter.DrawCalls, s.DrawAvg.ToString("0", Inv)) + " · " +
                                     PerfSessionStats.IfMeasured(m_Data, PerfCounter.SetPassCalls, s.SetPassAvg.ToString("0", Inv)));
            Row("히치", s.Hitches.ToString(Inv) + $" (그룹 파일 {m_Data.HitchGroups.Count})");
            Row("쓰기 지연 최대", Ms(s.FlushLagMaxMs) + " (정상 약 1,000 ms)");

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("메모리 (처음 → 마지막, 최대)", EditorStyles.boldLabel);
            Row("App Resident", $"{Mb(s.ResidentFirst)} → {Mb(s.ResidentLast)}, 최대 {Mb(s.ResidentMax)}");
            Row("Total Used", $"{Mb(s.TotalMemFirst)} → {Mb(s.TotalMemLast)}, 최대 {Mb(s.TotalMemMax)}");
            Row("GC Used", $"{Mb(s.GcUsedFirst)} → {Mb(s.GcUsedLast)}, 최대 {Mb(s.GcUsedMax)}");
            Row("GC 수거", $"{s.GcCollects} 회 · {Ms(s.GcCollectMs)}");

            DrawSignalOverview();
            DrawSegments();

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(
                "· 카운터 값은 \"마지막으로 끝난 측정값\"입니다 (counterAttribution: lastCompleted). CPU는 기기에 따라 몇 프레임 늦게 들어옵니다 — 히치 · 수동 저장 상세에서 구간마다 추정해 맞춥니다. GPU는 추정하지 않습니다.\n" +
                "· gcUsedDelta는 관리 힙 사용량의 순증감입니다 — 할당량이 아니며 GC와 겹치면 0 · 음수가 됩니다.\n" +
                "· GPU 시간이 0인 프레임과 최근 16프레임 동안 흐른 시간보다 큰(있을 수 없는) 값은 표본 없음으로 빼고 셉니다.\n" +
                "· HLog 로그는 받은 시각에 놓입니다 (메인 스레드에서 늦게 전달될 수 있음).\n" +
                "· 1% low는 1초 요약에서 낸 근사입니다 (전 해상도 프레임은 히치 · 수동 저장 구간에만 있음).\n" +
                "· CPU · Draw 등 세션 평균은 초별 평균을 프레임 수로 가중한 값입니다. 헤더에서 안 열린 카운터는 \"측정 안 됨\"으로, 일부 초만 값이 없으면 평균이 낮게 나올 수 있습니다.", MessageType.None);
        }

        private void ComputeSegments() =>
            m_SegmentRows = PerfSegmentStats.Rows(m_Data, PerfSegmentStats.Compute(m_Data, m_SegmentWarmup, m_SegmentPrefix));

        private void DrawSegments()
        {
            if (!m_HasMarks) return;
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"Mark 구간 ({m_SegmentRows.Count})", EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 80;
            m_SegmentWarmup = Mathf.Max(0, EditorGUILayout.FloatField("워밍업 (초)", m_SegmentWarmup, GUILayout.Width(160)));
            m_SegmentPrefix = EditorGUILayout.TextField("mark 접두어", m_SegmentPrefix ?? "", GUILayout.Width(300));
            EditorGUIUtility.labelWidth = labelWidth;
            if (EditorGUI.EndChangeCheck()) ComputeSegments();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(PerfSegmentStats.Note(m_SegmentWarmup, m_SegmentPrefix), EditorStyles.wordWrappedMiniLabel);

            float line = EditorGUIUtility.singleLineHeight + 2;
            m_SegmentScroll = EditorGUILayout.BeginScrollView(m_SegmentScroll, GUILayout.Height(Mathf.Min(400, line * (m_SegmentRows.Count + 1) + 20)));
            SegmentRow(PerfSegmentStats.Head, EditorStyles.miniBoldLabel);
            foreach (var row in m_SegmentRows) SegmentRow(row, EditorStyles.miniLabel);
            EditorGUILayout.EndScrollView();
        }

        private static void SegmentRow(string[] cells, GUIStyle style)
        {
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < cells.Length; i++)
                GUILayout.Label(new GUIContent(cells[i], cells[i]), style, GUILayout.Width(i == 0 ? 240 : 64));
            EditorGUILayout.EndHorizontal();
        }

        // ---- 타임라인 ----

        private const float RowHeight = 96f;
        private const float EventLaneHeight = 18f;

        private void DrawTimeline()
        {
            FullRange(out double fullStart, out double fullEnd);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("전체", GUILayout.Width(44))) ResetView();
            float a = (float)m_ViewStart, b = (float)m_ViewEnd;
            EditorGUILayout.MinMaxSlider(ref a, ref b, (float)fullStart, (float)fullEnd);
            if (Math.Abs(a - m_ViewStart) > 0.5 || Math.Abs(b - m_ViewEnd) > 0.5)
            {
                m_ViewStart = a;
                m_ViewEnd = Math.Max(a + 100, b);
            }
            GUILayout.Label($"{Sec(m_ViewStart)} ~ {Sec(m_ViewEnd)}", GUILayout.Width(150));
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("휠: 확대 · 축소, 끌기: 이동, 빨간 띠 클릭: 히치 상세. X축은 세션 시작부터의 시간(RawMs, 일시정지 포함).", EditorStyles.miniLabel);

            bool signals = m_SignalStats.AnyThermal || m_SignalStats.AnyHeadroom || m_SignalStats.AnyMemory;
            int rows = signals ? 4 : 3;
            Rect area = GUILayoutUtility.GetRect(100, RowHeight * rows + EventLaneHeight + 8, GUILayout.ExpandWidth(true));
            var frameRow = new Rect(area.x, area.y, area.width, RowHeight);
            var gpuRow = new Rect(area.x, frameRow.yMax + 2, area.width, RowHeight - 2);
            var memRow = new Rect(area.x, gpuRow.yMax + 2, area.width, RowHeight - 2);
            var signalRow = signals ? new Rect(area.x, memRow.yMax + 2, area.width, RowHeight - 2) : new Rect(area.x, memRow.yMax, area.width, 0);
            var lane = new Rect(area.x, (signals ? signalRow.yMax : memRow.yMax) + 4, area.width, EventLaneHeight);
            HandleTimelineInput(area, fullStart, fullEnd);
            DrawTimelineRows(frameRow, gpuRow, memRow, lane);
            if (signals) DrawSignalRow(signalRow);
            DrawHoverInfo(area);
        }

        private void HandleTimelineInput(Rect area, double fullStart, double fullEnd)
        {
            var e = Event.current;
            double span = m_ViewEnd - m_ViewStart;
            switch (e.type)
            {
                case EventType.ScrollWheel when area.Contains(e.mousePosition):
                {
                    double t = m_ViewStart + (e.mousePosition.x - area.x) / area.width * span;
                    double factor = e.delta.y > 0 ? 1.25 : 0.8;
                    double newSpan = Math.Max(200, Math.Min(fullEnd - fullStart, span * factor));
                    double ratio = (t - m_ViewStart) / span;
                    m_ViewStart = Math.Max(fullStart, t - ratio * newSpan);
                    m_ViewEnd = Math.Min(fullEnd, m_ViewStart + newSpan);
                    e.Use();
                    break;
                }
                case EventType.MouseDown when e.button == 0 && area.Contains(e.mousePosition):
                    m_MouseDownPos = e.mousePosition;
                    m_Dragging = true;
                    e.Use();
                    break;
                case EventType.MouseDrag when m_Dragging:
                {
                    double dt = -e.delta.x / area.width * span;
                    dt = Math.Max(fullStart - m_ViewStart, Math.Min(fullEnd - m_ViewEnd, dt));
                    m_ViewStart += dt;
                    m_ViewEnd += dt;
                    e.Use();
                    break;
                }
                case EventType.MouseUp when m_Dragging:
                    m_Dragging = false;
                    if ((e.mousePosition - m_MouseDownPos).sqrMagnitude < 9f) ClickTimeline(m_ViewStart + (e.mousePosition.x - area.x) / area.width * span);
                    e.Use();
                    break;
                case EventType.MouseMove:
                    m_HoverT = area.Contains(e.mousePosition) ? m_ViewStart + (e.mousePosition.x - area.x) / area.width * span : double.NaN;
                    Repaint();
                    break;
            }
        }

        private void ClickTimeline(double t)
        {
            for (int i = 0; i < m_Data.HitchGroups.Count; i++)
            {
                var g = m_Data.HitchGroups[i];
                if (t >= g.StartMs && t <= g.EndMs)
                {
                    SelectHitch(i);
                    m_Tab = Tab.Hitches;
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawTimelineRows(Rect frameRow, Rect gpuRow, Rect memRow, Rect lane)
        {
            var sums = m_Data.Summaries;
            double s0 = m_ViewStart, s1 = m_ViewEnd;
            int n = sums.Count;
            Func<int, double> x = i => sums[i].endRaw;
            Func<int, bool> active = i => sums[i].n > 0;

            double frameMax = Math.Max(33.4, PerfGraph.MaxIn(s0, s1, n, x, i => sums[i].wallMax, active) * 1.1);
            m_Graph.Frame(frameRow, "프레임 시간 (ms) — 진한 선: 초별 최대, 옅은 선: 평균", frameMax, "ms");
            m_Graph.HLine(frameRow, frameMax, 1000.0 / 60, "60fps");
            m_Graph.HLine(frameRow, frameMax, 1000.0 / 30, "30fps");
            m_Graph.HLine(frameRow, frameMax, 50, "50ms");

            bool anyGpu = sums.Any(r => r.gpuValidN > 0);
            double gpuMax = Math.Max(16.7, PerfGraph.MaxIn(s0, s1, n, x, i => sums[i].gpuMax, i => sums[i].gpuValidN > 0) * 1.1);
            m_Graph.Frame(gpuRow, anyGpu ? "GPU (ms) — 유효 표본이 있는 초만" : "GPU 표본 없음 (Frame Timing Stats 꺼짐 또는 미지원)", gpuMax, "ms");

            double memMax = Math.Max(1, PerfGraph.MaxIn(s0, s1, n, x, i => Math.Max(sums[i].resident, sums[i].totalMem) / (1024.0 * 1024.0), null) * 1.1);
            m_Graph.Frame(memRow, "메모리 (MB) — 주황: App Resident, 하늘: Total Used, 초록: GC Used", memMax, "MB");
            EditorGUI.DrawRect(lane, new Color(0, 0, 0, 0.18f));

            // 일시정지 · 히치 · 수동 저장 띠
            foreach (var p in m_Pauses)
            {
                if (p.End < s0 || p.Start > s1) continue;
                foreach (var row in new[] { frameRow, gpuRow, memRow }) PerfGraph.Band(row, s0, s1, p.Start, p.End, new Color(0.5f, 0.5f, 0.5f, 0.18f));
            }
            foreach (var g in m_Data.HitchGroups)
                foreach (var row in new[] { frameRow, gpuRow, memRow }) PerfGraph.Band(row, s0, s1, g.StartMs, g.EndMs, new Color(1f, 0.25f, 0.2f, 0.16f));
            foreach (var m in m_Data.ManualSaves)
                if (m.Meta != null)
                    foreach (var row in new[] { frameRow, gpuRow, memRow }) PerfGraph.Tick(row, s0, s1, m.Meta.requestedAtMs, new Color(0.35f, 0.6f, 1f, 0.9f), 2f);

            m_Graph.Series(frameRow, s0, s1, n, x, i => sums[i].wallAvg, active, frameMax, new Color(1f, 0.8f, 0.4f, 0.45f), false, 1500);
            m_Graph.Series(frameRow, s0, s1, n, x, i => sums[i].wallMax, active, frameMax, new Color(1f, 0.55f, 0.25f, 1f), true, 1500);
            if (anyGpu) m_Graph.Series(gpuRow, s0, s1, n, x, i => sums[i].gpuAvg, i => sums[i].gpuValidN > 0, gpuMax, new Color(0.7f, 0.5f, 1f, 1f), false, 1500);
            m_Graph.Series(memRow, s0, s1, n, x, i => sums[i].resident / (1024.0 * 1024.0), i => sums[i].resident > 0, memMax, new Color(1f, 0.6f, 0.2f, 1f), true, 0);
            m_Graph.Series(memRow, s0, s1, n, x, i => sums[i].totalMem / (1024.0 * 1024.0), i => sums[i].totalMem > 0, memMax, new Color(0.4f, 0.8f, 1f, 1f), true, 0);
            m_Graph.Series(memRow, s0, s1, n, x, i => sums[i].gcUsed / (1024.0 * 1024.0), i => sums[i].gcUsed > 0, memMax, new Color(0.4f, 1f, 0.5f, 1f), true, 0);

            if (Event.current.type == EventType.Repaint)
            {
                var events = m_Data.EventsByTime;
                m_Data.EventRange(s0, s1, out int from, out int to);
                for (int i = from; i < to; i++) PerfGraph.Tick(lane, s0, s1, events[i].raw, EventColor(events[i]));
                if (!double.IsNaN(m_HoverT))
                    foreach (var row in new[] { frameRow, gpuRow, memRow, lane }) PerfGraph.Tick(row, s0, s1, m_HoverT, new Color(1, 1, 1, 0.35f));
            }
        }

        internal static Color EventColor(PerfEventRecord e)
        {
            if (PerfEventInfo.IsError(e)) return new Color(1f, 0.3f, 0.3f, 1f);
            if (PerfEventInfo.IsWarning(e)) return new Color(1f, 0.85f, 0.3f, 1f);
            switch (e.kind)
            {
                case "scene": return new Color(0.4f, 1f, 0.5f, 1f);
                case "hitch_chunk": return new Color(1f, 0.45f, 0.3f, 1f);
                case "manual_save": return new Color(0.35f, 0.6f, 1f, 1f);
                case "census":
                case "census_skipped_busy": return new Color(0.3f, 0.9f, 0.9f, 1f);
                case "signal_state":
                case "low_memory": return new Color(1f, 0.6f, 0.2f, 1f);
                case "mark":
                case "scope_begin":
                case "scope_end": return new Color(0.8f, 0.8f, 0.8f, 0.6f);
                default: return new Color(0.75f, 0.6f, 1f, 0.9f);
            }
        }

        private void DrawHoverInfo(Rect area)
        {
            string text = " ";
            if (!double.IsNaN(m_HoverT))
            {
                var sums = m_Data.Summaries;
                int i = PerfGraph.LowerBound(sums.Count, k => sums[k].endRaw, m_HoverT);
                if (i < sums.Count && sums[i].endRaw - 1000 <= m_HoverT)
                {
                    var r = sums[i];
                    text = $"{Sec(m_HoverT)}  ·  {r.n} 프레임, 평균 {Ms(r.wallAvg)}, 최대 {Ms(r.wallMax)}, 1% low {Ms(r.p1LowMs)}" +
                           (r.gpuValidN > 0 ? $", GPU {Ms(r.gpuAvg)}" : "") + $", Resident {Mb(r.resident)}, 히치 {r.hitchN}" + SignalHoverText(r) +
                           (r.paused ? " (여기서 일시정지에 들어감)" : "");
                }
                else text = Sec(m_HoverT);

                double tol = (m_ViewEnd - m_ViewStart) / Math.Max(1, area.width) * 3;
                m_Data.EventRange(m_HoverT - tol, m_HoverT + tol, out int from, out int to);
                var events = m_Data.EventsByTime;
                for (int k = from; k < to && k < from + 4; k++) text += "\n  " + events[k].kind + ": " + PerfEventInfo.Describe(events[k]);
                if (to - from > 4) text += $"\n  … 외 {to - from - 4}건";
            }
            EditorGUILayout.LabelField(text, EditorStyles.wordWrappedMiniLabel, GUILayout.MinHeight(76));
        }

        // ---- 이벤트 ----

        private const float EventRowHeight = 18f;

        private void DrawEvents()
        {
            EditorGUILayout.BeginHorizontal();
            m_EventFilter = (EventFilter)EditorGUILayout.Popup((int)m_EventFilter,
                new[] { "전체", "오류", "경고", "씬", "Mark · 스코프", "히치 · 수동 저장", "Census · 기기 신호", "녹화기 상태" }, GUILayout.Width(130));
            m_EventSearch = EditorGUILayout.TextField(m_EventSearch, EditorStyles.toolbarSearchField);
            EditorGUILayout.EndHorizontal();

            if (Event.current.type == EventType.Layout && (m_FilteredEvents == null || m_FilteredFor != m_EventFilter || m_FilteredSearch != m_EventSearch))
                RebuildEventFilter();
            if (m_FilteredEvents == null) return;

            var events = m_Data.EventsByTime;
            EditorGUILayout.LabelField($"{m_FilteredEvents.Count} / {events.Count}건 · 시각은 세션 시작부터(RawMs). → 누르면 타임라인에서 봅니다.", EditorStyles.miniLabel);
            m_EventScroll = EditorGUILayout.BeginScrollView(m_EventScroll);
            int total = m_FilteredEvents.Count;
            int first = Mathf.Max(0, (int)(m_EventScroll.y / EventRowHeight) - 2);
            int visible = (int)(position.height / EventRowHeight) + 4;
            int last = Mathf.Min(total, first + visible);
            GUILayout.Space(first * EventRowHeight);
            for (int r = first; r < last; r++)
            {
                var e = events[m_FilteredEvents[r]];
                EditorGUILayout.BeginHorizontal(GUILayout.Height(EventRowHeight));
                if (GUILayout.Button("→", EditorStyles.miniButton, GUILayout.Width(22)))
                {
                    double half = Math.Max(2000, (m_ViewEnd - m_ViewStart) / 2);
                    FullRange(out double fs, out double fe);
                    m_ViewStart = Math.Max(fs, e.raw - half);
                    m_ViewEnd = Math.Min(fe, e.raw + half);
                    m_Tab = Tab.Timeline;
                    GUIUtility.ExitGUI();
                }
                var old = GUI.contentColor;
                GUI.contentColor = EventColor(e);
                GUILayout.Label(e.kind, GUILayout.Width(150));
                GUI.contentColor = old;
                GUILayout.Label(Sec(e.raw), GUILayout.Width(70));
                GUILayout.Label("tid " + e.tid.ToString(Inv), GUILayout.Width(60));
                GUILayout.Label(new GUIContent(PerfEventInfo.Describe(e), e.text));
                EditorGUILayout.EndHorizontal();
            }
            GUILayout.Space((total - last) * EventRowHeight);
            EditorGUILayout.EndScrollView();
        }

        private void RebuildEventFilter()
        {
            var events = m_Data.EventsByTime;
            m_FilteredEvents = new List<int>(events.Count);
            string search = m_EventSearch ?? "";
            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];
                if (!PassesFilter(e, m_EventFilter)) continue;
                if (search.Length > 0)
                {
                    bool hit = (e.text != null && e.text.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (e.text2 != null && e.text2.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               e.kind.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!hit) continue;
                }
                m_FilteredEvents.Add(i);
            }
            m_FilteredFor = m_EventFilter;
            m_FilteredSearch = m_EventSearch;
        }

        private static bool PassesFilter(PerfEventRecord e, EventFilter f)
        {
            switch (f)
            {
                case EventFilter.Errors: return PerfEventInfo.IsError(e);
                case EventFilter.Warnings: return PerfEventInfo.IsWarning(e);
                case EventFilter.Scenes: return e.kind == "scene";
                case EventFilter.MarksScopes: return e.kind == "mark" || e.kind.StartsWith("scope_", StringComparison.Ordinal);
                case EventFilter.HitchSave: return e.kind == "hitch_chunk" || e.kind == "manual_save" || e.kind == "screenshot";
                case EventFilter.MemorySignals: return e.kind == "census" || e.kind == "census_skipped_busy" || e.kind == "signal_state" || e.kind == "low_memory";
                case EventFilter.Recorder:
                    return e.kind == "drop_notice" || e.kind == "writer_lag" || e.kind == "storage_limit" || e.kind == "write_error" ||
                           e.kind == "pause" || e.kind == "resume" || e.kind == "session_end" || e.kind == "previous_abnormal_exit" || e.kind == "api_wrong_thread" ||
                           e.kind == "remote";
                default: return true;
            }
        }

        // ---- 내보내기 ----

        private void DrawExportBar()
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("report.md 저장", "세션 폴더에 report.md (사람 · AI가 이 파일 하나만 받아도 읽히게)"), GUILayout.Width(110)))
                Export(() => PerfMarkdownExporter.Save(m_Data, m_Stats), "report.md 저장: ", true);
            if (GUILayout.Button(new GUIContent("AI용 복사", "report.md를 저장하고 본문과 스크린샷 경로(세션 폴더 기준)를 클립보드에 넣는다. 로그 · 메모에 개인정보 · 토큰이 있을 수 있으니 외부 AI에 붙이기 전에 확인"), GUILayout.Width(80)))
            {
                Export(() =>
                {
                    string path = PerfMarkdownExporter.Save(m_Data, m_Stats);
                    EditorGUIUtility.systemCopyBuffer = PerfMarkdownExporter.BuildAiClipboardText(m_Data, path);
                    return path;
                }, "AI용 글을 클립보드에 넣음 (스크린샷은 따로 첨부): ", false);
            }
            if (GUILayout.Button(new GUIContent("HTML 저장", "외부 파일 · 네트워크 없는 .html 하나 (세션 폴더)"), GUILayout.Width(90)))
            {
                Export(() =>
                {
                    string path = PerfHtmlExporter.Save(m_Data, m_Stats, out var result);
                    m_Status = result.Summary();
                    return path;
                }, null, true);
            }
            if (GUILayout.Button("세션 폴더", GUILayout.Width(70))) EditorUtility.RevealInFinder(Path.Combine(m_Data.Directory, SessionSchema.HeaderFile));
            EditorGUILayout.EndHorizontal();
        }

        private void Export(Func<string> action, string statusPrefix, bool reveal)
        {
            try
            {
                string path = action();
                if (statusPrefix != null) m_Status = statusPrefix + path;
                else m_Status = (m_Status ?? "") + "\n" + path;
                if (reveal) EditorUtility.RevealInFinder(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                m_Status = "저장 실패: " + e.Message;
            }
            GUIUtility.ExitGUI();
        }
    }
}
