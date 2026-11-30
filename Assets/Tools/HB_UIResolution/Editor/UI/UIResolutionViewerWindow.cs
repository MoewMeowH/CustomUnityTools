using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 결과 보기 (2b). 편집 모드에서 실행 폴더를 읽어 격자로 보고, 항목마다 OK · 문제 · 메모를 남긴다.
    /// 확인 상태는 UI마다 JSON 하나(git 커밋), 무시 규칙은 프로필에 둔다. 무시 규칙은 읽을 때 지금 프로필로 다시 적용한다.
    /// </summary>
    internal sealed class UIResolutionViewerWindow : EditorWindow
    {
        private const string k_ProfilePref = "HB.UIResolution.ProfileGuid";
        private const float k_SideWidth = 400f;
        private const float k_RowHeader = 170f;
        private const float k_ColHeader = 20f;
        private const float k_CellW = 124f;
        private const float k_ThumbH = 240f;
        private const float k_CellH = k_ThumbH + 22f;
        private const float k_Gap = 6f;

        private enum Filter { All, Unreviewed, Problem, WithHints, ContentChanged }
        private static readonly string[] k_FilterNames = { "전체", "미확인", "문제", "힌트 있음", "내용만 바뀜" };
        private static readonly string[] k_ModeNames = { "모드 전체", "① 바꾸고 열기", "② 열고 바꾸기" };

        [SerializeField] private UIResolutionProfile m_Profile;
        [SerializeField] private string m_RunFolder;
        // Unity는 null 문자열을 다시 로드 뒤 ""로 되살린다 — "전체"는 따로 둔다 ("" = 기본 언어).
        [SerializeField] private bool m_AllLocales = true;
        [SerializeField] private string m_LocaleFilter;
        [SerializeField] private int m_ModeIndex;
        [SerializeField] private Filter m_Filter;
        [SerializeField] private bool m_Flip;
        [SerializeField] private ExportScope m_Scope;
        [SerializeField] private string m_SelectedKey;
        [SerializeField] private bool m_ShowNoData = true;
        [SerializeField] private bool m_ShowFailed = true;

        private RunData m_Run;
        private string m_LoadedFolder;
        private List<string> m_Runs = new List<string>();
        private readonly Dictionary<string, ReviewFile> m_Reviews = new Dictionary<string, ReviewFile>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> m_ReviewErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, EffectiveReview> m_Effective = new Dictionary<string, EffectiveReview>(StringComparer.Ordinal);
        private List<string> m_Locales = new List<string>();

        // 격자 (필터 · 축이 바뀌면 다시 만든다)
        private List<string> m_Rows = new List<string>();
        private List<string> m_Cols = new List<string>();
        private readonly Dictionary<long, CaptureResult> m_Cells = new Dictionary<long, CaptureResult>();
        private readonly List<string> m_Order = new List<string>();
        private bool m_GridDirty = true;

        private ThumbnailCache m_Thumbs;
        private ThumbnailCache m_Large;
        private Vector2 m_GridScroll;
        private Vector2 m_SideScroll;
        // 저장하지 않은 메모 (항목 키 → 글). 칸을 바꿔도 남는다.
        private readonly Dictionary<string, string> m_Drafts = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Vector2Int> m_CellPos = new Dictionary<string, Vector2Int>(StringComparer.Ordinal);
        private int m_LastIndex = -1;
        private bool m_ScrollToSelected;
        private string m_IgnoreReason = string.Empty;
        private string m_Error;
        private string m_Notice;

        [MenuItem("Tools/HB/UI Resolution Viewer")]
        private static void OpenMenu() => GetWindow<UIResolutionViewerWindow>("UI Resolution Viewer");

        /// <summary>찍기 창의 [결과 보기].</summary>
        internal static void OpenRun(UIResolutionProfile profile, string runFolder)
        {
            var w = GetWindow<UIResolutionViewerWindow>("UI Resolution Viewer");
            if (profile != null)
                w.m_Profile = profile;
            w.m_RunFolder = runFolder;
            w.m_LoadedFolder = null;
            w.RefreshRunList();
            w.Focus();
        }

        private void OnEnable()
        {
            m_Thumbs = new ThumbnailCache(256, 160);
            m_Large = new ThumbnailCache(1280, 4);
            if (m_Profile == null)
            {
                string path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(k_ProfilePref, string.Empty));
                if (!string.IsNullOrEmpty(path))
                    m_Profile = AssetDatabase.LoadAssetAtPath<UIResolutionProfile>(path);
            }
            RefreshRunList();
            m_LoadedFolder = null;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            m_Thumbs?.Dispose();
            m_Large?.Dispose();
        }

        private void Update()
        {
            bool a = m_Thumbs != null && m_Thumbs.Tick();
            bool b = m_Large != null && m_Large.Tick();
            if (a || b)
                Repaint();
        }

        /// <summary>[무시]를 Undo하면 프로필 규칙이 바뀐다 — 화면 지문을 지금 규칙으로 다시 맞춘다.</summary>
        private void OnUndoRedo()
        {
            if (m_Run == null || m_Profile == null)
                return;
            RecomputeAll();
            m_GridDirty = true;
            Repaint();
        }

        // ───────────── 읽기 ─────────────

        private void RefreshRunList()
        {
            m_Runs = m_Profile == null ? new List<string>() : RunData.ListRuns(RunData.ResultRoot(m_Profile));
            if (string.IsNullOrEmpty(m_RunFolder) && m_Runs.Count > 0)
                m_RunFolder = m_Runs[0];
            if (!string.IsNullOrEmpty(m_RunFolder) && !m_Runs.Exists(r => SamePath(r, m_RunFolder)))
                m_Runs.Insert(0, m_RunFolder);
        }

        private void EnsureLoaded()
        {
            if (m_Profile == null || string.IsNullOrEmpty(m_RunFolder))
            {
                m_Run = null;
                return;
            }
            if (m_LoadedFolder != null && SamePath(m_LoadedFolder, m_RunFolder))
                return;
            m_LoadedFolder = m_RunFolder;
            m_Error = null;
            m_Notice = null;
            m_Thumbs.Clear();
            m_Large.Clear();
            m_Run = RunData.Load(m_RunFolder, out string error);
            if (m_Run == null)
            {
                m_Error = error;
                return;
            }
            var locales = new HashSet<string>();
            foreach (CaptureResult r in m_Run.Items)
                locales.Add(r.locale ?? string.Empty);
            m_Locales = new List<string>(locales);
            m_Locales.Sort(StringComparer.Ordinal);
            if (!m_AllLocales && !locales.Contains(m_LocaleFilter ?? string.Empty))
                m_AllLocales = true;
            LoadReviews();
            m_GridDirty = true;
        }

        private void LoadReviews()
        {
            m_Reviews.Clear();
            m_ReviewErrors.Clear();
            string folder = ReviewStore.FolderFor(m_Profile);
            foreach (CaptureResult r in m_Run.Items)
            {
                if (m_Reviews.ContainsKey(r.targetId) || m_ReviewErrors.ContainsKey(r.targetId))
                    continue;
                ReviewFile file = ReviewStore.Load(folder, r.targetId, out string error);
                if (file != null)
                    m_Reviews[r.targetId] = file;
                else
                    m_ReviewErrors[r.targetId] = error;
            }
            RecomputeAll();
        }

        private void RecomputeAll()
        {
            m_Effective.Clear();
            foreach (CaptureResult r in m_Run.Items)
                Recompute(r);
        }

        private void Recompute(CaptureResult r)
        {
            ReviewLogic.ReapplyIgnoreRules(r, m_Profile.ignoreRules);
            string fp = ReviewLogic.Fingerprint(r);
            ReviewEntry entry = m_Reviews.TryGetValue(r.targetId, out ReviewFile file) ? file.Find(r.itemKey) : null;
            m_Effective[r.itemKey] = ReviewLogic.Evaluate(r, entry, fp);
        }

        private void RecomputeTarget(string targetId)
        {
            foreach (CaptureResult r in m_Run.Items)
            {
                if (r.targetId == targetId)
                    Recompute(r);
            }
            m_GridDirty = true;
        }

        // ───────────── 격자 ─────────────

        private bool Passes(CaptureResult r, EffectiveReview eff)
        {
            if (eff.State == ReviewState.NoData || eff.State == ReviewState.Failed)
                return false;
            if (!m_AllLocales && (r.locale ?? string.Empty) != (m_LocaleFilter ?? string.Empty))
                return false;
            if (m_ModeIndex == 1 && r.mode != CaptureMode.OpenAfterResize)
                return false;
            if (m_ModeIndex == 2 && r.mode != CaptureMode.ResizeWhileOpen)
                return false;
            switch (m_Filter)
            {
                case Filter.Unreviewed: return eff.State == ReviewState.Unreviewed;
                case Filter.Problem: return eff.State == ReviewState.Problem;
                case Filter.WithHints: return ShownHintCount(r) > 0;
                case Filter.ContentChanged: return eff.ContentChanged;
                default: return true;
            }
        }

        private string RowKeyOf(CaptureResult r)
        {
            string key = r.targetId;
            if (m_AllLocales && m_Locales.Count > 1)
                key += " · " + (string.IsNullOrEmpty(r.locale) ? "-" : r.locale);
            if (m_ModeIndex == 0)
                key += r.mode == CaptureMode.ResizeWhileOpen ? " ②" : " ①";
            return key;
        }

        private static string ColKeyOf(CaptureResult r) =>
            string.IsNullOrEmpty(r.fromPresetId) ? r.presetId : r.fromPresetId + "→" + r.presetId;

        private int ColOrder(string col)
        {
            int arrow = col.IndexOf('→');
            if (arrow < 0)
            {
                int i = m_Profile.presets.FindIndex(p => p.id == col);
                return i >= 0 ? i : 500;
            }
            string from = col.Substring(0, arrow), to = col.Substring(arrow + 1);
            int t = m_Profile.transitions.FindIndex(x => x.fromPresetId == from && x.toPresetId == to);
            return 1000 + (t >= 0 ? t : 500);
        }

        private void RebuildGrid()
        {
            m_GridDirty = false;
            m_Cells.Clear();
            m_Order.Clear();
            m_CellPos.Clear();
            var rows = new HashSet<string>();
            var cols = new HashSet<string>();
            var picked = new List<CaptureResult>();
            if (m_Run != null)
            {
                foreach (CaptureResult r in m_Run.Items)
                {
                    if (!m_Effective.TryGetValue(r.itemKey, out EffectiveReview eff) || !Passes(r, eff))
                        continue;
                    picked.Add(r);
                    rows.Add(RowKeyOf(r));
                    cols.Add(ColKeyOf(r));
                }
            }
            var rowList = new List<string>(rows);
            rowList.Sort(StringComparer.Ordinal);
            var colList = new List<string>(cols);
            colList.Sort((a, b) =>
            {
                int c = ColOrder(a).CompareTo(ColOrder(b));
                return c != 0 ? c : string.CompareOrdinal(a, b);
            });
            m_Rows = m_Flip ? colList : rowList;
            m_Cols = m_Flip ? rowList : colList;
            var rowIndex = new Dictionary<string, int>();
            var colIndex = new Dictionary<string, int>();
            for (int i = 0; i < m_Rows.Count; i++) rowIndex[m_Rows[i]] = i;
            for (int i = 0; i < m_Cols.Count; i++) colIndex[m_Cols[i]] = i;
            foreach (CaptureResult r in picked)
            {
                string row = m_Flip ? ColKeyOf(r) : RowKeyOf(r);
                string col = m_Flip ? RowKeyOf(r) : ColKeyOf(r);
                m_Cells[CellId(rowIndex[row], colIndex[col])] = r;
                m_CellPos[r.itemKey] = new Vector2Int(colIndex[col], rowIndex[row]);
            }
            for (int ri = 0; ri < m_Rows.Count; ri++)
            {
                for (int ci = 0; ci < m_Cols.Count; ci++)
                {
                    if (m_Cells.TryGetValue(CellId(ri, ci), out CaptureResult r))
                        m_Order.Add(r.itemKey);
                }
            }
        }

        private static long CellId(int row, int col) => ((long)row << 32) | (uint)col;

        private static int ShownHintCount(CaptureResult r)
        {
            int n = 0;
            if (r.hints != null)
            {
                foreach (Hint h in r.hints)
                {
                    if (h != null && !h.ignored)
                        n++;
                }
            }
            return n;
        }

        // ───────────── 그리기 ─────────────

        private void OnGUI()
        {
            EnsureLoaded();
            HandleKeys();
            DrawToolbar();
            if (!string.IsNullOrEmpty(m_Error))
                EditorGUILayout.HelpBox(m_Error, MessageType.Error);
            if (!string.IsNullOrEmpty(m_Notice))
                EditorGUILayout.HelpBox(m_Notice, MessageType.Info);
            if (m_Profile == null)
            {
                EditorGUILayout.HelpBox("프로필을 고른다 (결과 폴더 · 확인 상태 폴더 · 무시 규칙이 프로필에 있다).", MessageType.Info);
                return;
            }
            if (m_Run == null)
            {
                if (string.IsNullOrEmpty(m_Error))
                    EditorGUILayout.HelpBox("결과 폴더에 실행이 없다: " + RunData.ResultRoot(m_Profile), MessageType.Info);
                return;
            }
            if (m_GridDirty)
                RebuildGrid();

            // 격자는 GUI(절대 좌표)로, 옆 칸은 GUILayout으로 그린다. Layout 이벤트의 GetRect는 가짜 사각형이라 격자는 그때 그리지 않는다.
            using (new EditorGUILayout.HorizontalScope())
            {
                Rect gridRect = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                if (Event.current.type != EventType.Layout)
                    DrawGrid(gridRect);
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(k_SideWidth)))
                    DrawSide(k_SideWidth);
            }
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                m_Profile = (UIResolutionProfile)EditorGUILayout.ObjectField(m_Profile, typeof(UIResolutionProfile), false, GUILayout.Width(180));
                if (EditorGUI.EndChangeCheck())
                {
                    if (m_Profile != null)
                        EditorPrefs.SetString(k_ProfilePref, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(m_Profile)));
                    m_RunFolder = null;
                    m_LoadedFolder = null;
                    RefreshRunList();
                }

                var names = new string[m_Runs.Count];
                int current = -1;
                for (int i = 0; i < m_Runs.Count; i++)
                {
                    names[i] = Path.GetFileName(m_Runs[i].TrimEnd('\\', '/'));
                    if (SamePath(m_Runs[i], m_RunFolder))
                        current = i;
                }
                int next = EditorGUILayout.Popup(current, names, EditorStyles.toolbarPopup, GUILayout.Width(140));
                if (next != current && next >= 0)
                {
                    m_RunFolder = m_Runs[next];
                    m_SelectedKey = null;
                }

                var localeNames = new List<string> { "언어 전체" };
                foreach (string l in m_Locales)
                    localeNames.Add(string.IsNullOrEmpty(l) ? "(기본)" : l);
                int li = m_AllLocales ? 0 : m_Locales.IndexOf(m_LocaleFilter ?? string.Empty) + 1;
                EditorGUI.BeginChangeCheck();
                li = EditorGUILayout.Popup(li, localeNames.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(90));
                m_ModeIndex = EditorGUILayout.Popup(m_ModeIndex, k_ModeNames, EditorStyles.toolbarPopup, GUILayout.Width(110));
                m_Filter = (Filter)EditorGUILayout.Popup((int)m_Filter, k_FilterNames, EditorStyles.toolbarPopup, GUILayout.Width(90));
                m_Flip = GUILayout.Toggle(m_Flip, "축 뒤집기", EditorStyles.toolbarButton, GUILayout.Width(64));
                if (EditorGUI.EndChangeCheck())
                {
                    m_AllLocales = li <= 0;
                    m_LocaleFilter = li <= 0 ? string.Empty : m_Locales[li - 1];
                    m_GridDirty = true;
                }

                if (GUILayout.Button("새로 고침", EditorStyles.toolbarButton, GUILayout.Width(60)))
                {
                    RefreshRunList();
                    m_LoadedFolder = null;
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(m_Run == null))
                {
                    m_Scope = (ExportScope)EditorGUILayout.Popup((int)m_Scope, new[] { "문제만", "문제 + 미확인", "전체 (확인 대상)" }, EditorStyles.toolbarPopup, GUILayout.Width(110));
                    if (GUILayout.Button("HTML 내보내기", EditorStyles.toolbarButton, GUILayout.Width(90)))
                        ChangeAndExit(ExportHtml); // 폴더 고르기 창이 뜬 뒤에는 이 이벤트의 GUI 상태가 이어지지 않는다
                }
            }
            if (m_Run != null)
                EditorGUILayout.LabelField(Summary(), EditorStyles.miniLabel);
        }

        private string Summary()
        {
            int ok = 0, problem = 0, unreviewed = 0, noData = 0, failed = 0, changed = 0;
            foreach (EffectiveReview e in m_Effective.Values)
            {
                switch (e.State)
                {
                    case ReviewState.Ok: ok++; break;
                    case ReviewState.Problem: problem++; break;
                    case ReviewState.Unreviewed: unreviewed++; break;
                    case ReviewState.NoData: noData++; break;
                    default: failed++; break;
                }
                if (e.ContentChanged)
                    changed++;
            }
            string s = $"{m_Run.Manifest.runId} ({m_Run.Manifest.status}) · 미확인 {unreviewed} · 문제 {problem} · OK {ok} (내용만 바뀜 {changed}) · 데이터 없음 {noData} · 실패 {failed}";
            if (m_Run.Warnings.Count > 0)
                s += $" · 읽기 경고 {m_Run.Warnings.Count}";
            if (m_ReviewErrors.Count > 0)
                s += $" · 확인 파일 오류 {m_ReviewErrors.Count}";
            return s;
        }

        private void DrawGrid(Rect rect)
        {
            float contentW = k_RowHeader + m_Cols.Count * (k_CellW + k_Gap);
            float contentH = k_ColHeader + m_Rows.Count * (k_CellH + k_Gap);
            if (m_ScrollToSelected && Event.current.type == EventType.Repaint)
            {
                m_ScrollToSelected = false;
                if (m_SelectedKey != null && m_CellPos.TryGetValue(m_SelectedKey, out Vector2Int pos))
                {
                    float x = k_RowHeader + pos.x * (k_CellW + k_Gap), y = k_ColHeader + pos.y * (k_CellH + k_Gap);
                    float viewW = rect.width - 16f, viewH = rect.height - 16f; // 스크롤 막대 자리
                    if (x - k_RowHeader < m_GridScroll.x) m_GridScroll.x = x - k_RowHeader;
                    else if (x + k_CellW > m_GridScroll.x + viewW) m_GridScroll.x = x + k_CellW - viewW;
                    if (y - k_ColHeader < m_GridScroll.y) m_GridScroll.y = y - k_ColHeader;
                    else if (y + k_CellH > m_GridScroll.y + viewH) m_GridScroll.y = y + k_CellH - viewH;
                    m_GridScroll = Vector2.Max(Vector2.zero, m_GridScroll);
                }
            }
            m_GridScroll = GUI.BeginScrollView(rect, m_GridScroll, new Rect(0, 0, contentW, contentH));

            int firstRow = Mathf.Max(0, Mathf.FloorToInt((m_GridScroll.y - k_ColHeader) / (k_CellH + k_Gap)));
            int lastRow = Mathf.Min(m_Rows.Count - 1, Mathf.FloorToInt((m_GridScroll.y + rect.height) / (k_CellH + k_Gap)));
            int firstCol = Mathf.Max(0, Mathf.FloorToInt((m_GridScroll.x - k_RowHeader) / (k_CellW + k_Gap)));
            int lastCol = Mathf.Min(m_Cols.Count - 1, Mathf.FloorToInt((m_GridScroll.x + rect.width) / (k_CellW + k_Gap)));

            for (int ri = firstRow; ri <= lastRow; ri++)
            {
                float y = k_ColHeader + ri * (k_CellH + k_Gap);
                for (int ci = firstCol; ci <= lastCol; ci++)
                {
                    if (m_Cells.TryGetValue(CellId(ri, ci), out CaptureResult r))
                        DrawCell(new Rect(k_RowHeader + ci * (k_CellW + k_Gap), y, k_CellW, k_CellH), r);
                }
            }
            // 고정 머리글은 칸 위에 배경과 함께 그린다 (스크롤해도 가려지지 않게)
            Color bg = EditorGUIUtility.isProSkin ? new Color(0.22f, 0.22f, 0.22f) : new Color(0.76f, 0.76f, 0.76f);
            EditorGUI.DrawRect(new Rect(m_GridScroll.x, m_GridScroll.y, rect.width, k_ColHeader), bg);
            for (int ci = firstCol; ci <= lastCol; ci++)
                GUI.Label(new Rect(k_RowHeader + ci * (k_CellW + k_Gap), m_GridScroll.y, k_CellW, k_ColHeader), m_Cols[ci], EditorStyles.miniBoldLabel);
            EditorGUI.DrawRect(new Rect(m_GridScroll.x, m_GridScroll.y + k_ColHeader, k_RowHeader - 2, rect.height), bg);
            for (int ri = firstRow; ri <= lastRow; ri++)
                GUI.Label(new Rect(m_GridScroll.x, k_ColHeader + ri * (k_CellH + k_Gap), k_RowHeader - 4, k_CellH), m_Rows[ri], EditorStyles.wordWrappedLabel);
            if (m_Rows.Count == 0)
                GUI.Label(new Rect(8, k_ColHeader, 300, 20), "거르기에 맞는 항목이 없다.");
            GUI.EndScrollView();
        }

        private void DrawCell(Rect rect, CaptureResult r)
        {
            EffectiveReview eff = m_Effective[r.itemKey];
            bool selected = r.itemKey == m_SelectedKey;
            EditorGUI.DrawRect(rect, selected ? new Color(0.24f, 0.37f, 0.59f) : new Color(0.18f, 0.18f, 0.18f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 4), StateColor(eff));

            var thumbRect = new Rect(rect.x + 2, rect.y + 6, rect.width - 4, k_ThumbH - 8);
            Texture2D tex = m_Thumbs.Get(m_Run.ScreenshotPath(r), out ThumbnailCache.State st);
            if (tex != null)
                GUI.DrawTexture(thumbRect, tex, ScaleMode.ScaleToFit);
            else
                GUI.Label(thumbRect, st == ThumbnailCache.State.Loading ? "읽는 중…" : "그림 없음", EditorStyles.centeredGreyMiniLabel);

            int hints = ShownHintCount(r);
            string label = ShortState(eff) + (hints > 0 ? $" · 힌트 {hints}" : string.Empty) + (eff.ContentChanged ? " · 내용" : string.Empty);
            GUI.Label(new Rect(rect.x + 2, rect.y + k_ThumbH, rect.width - 4, 20), label, EditorStyles.miniLabel);

            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                Select(r.itemKey);
                e.Use();
                GUIUtility.ExitGUI(); // 옆 칸 GUILayout 배치가 이전 항목 기준이라 이 이벤트의 나머지 그리기를 멈춘다
            }
        }

        private void DrawSide(float width)
        {
            m_SideScroll = EditorGUILayout.BeginScrollView(m_SideScroll);
            CaptureResult r = m_SelectedKey != null && m_Run.ByKey.TryGetValue(m_SelectedKey, out CaptureResult found) ? found : null;
            if (r == null)
            {
                EditorGUILayout.HelpBox("칸을 누르면 여기서 크게 보고 확인한다. ←/→ 다음 칸 · O = OK · P = 문제 · U = 미확인으로", MessageType.None);
            }
            else
            {
                DrawSelected(r, width - 24);
            }
            EditorGUILayout.Space();
            DrawOtherLists();
            EditorGUILayout.EndScrollView();
        }

        private void DrawSelected(CaptureResult r, float width)
        {
            EffectiveReview eff = m_Effective[r.itemKey];
            EditorGUILayout.LabelField(r.targetId, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(HtmlExporter.Describe(r), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("상태", HtmlExporter.StateText(eff));

            // 큰 그림 (②는 기준 ①과 나란히)
            CaptureResult baseline = r.mode == CaptureMode.ResizeWhileOpen && !string.IsNullOrEmpty(r.baselineKey)
                && m_Run.ByKey.TryGetValue(r.baselineKey, out CaptureResult b) ? b : null;
            float imgW = baseline != null ? (width - 6) / 2f : width;
            float imgH = Mathf.Min(460f, imgW * 2.3f);
            Rect row = GUILayoutUtility.GetRect(width, imgH);
            DrawShot(new Rect(row.x, row.y, imgW, imgH), r);
            if (baseline != null)
                DrawShot(new Rect(row.x + imgW + 6, row.y, imgW, imgH), baseline);
            if (baseline != null)
                EditorGUILayout.LabelField("왼쪽 = ② 열고 바꾸기 · 오른쪽 = ① 기준 (" + baseline.presetId + ")", EditorStyles.centeredGreyMiniLabel);

            // 확인
            bool canReview = !m_ReviewErrors.TryGetValue(r.targetId, out string reviewError);
            if (!canReview)
                EditorGUILayout.HelpBox(reviewError, MessageType.Error);
            string savedMemo = eff.Entry?.memo ?? string.Empty;
            string memo = MemoOf(r.itemKey, savedMemo);
            // 버튼 · 표시 여부는 TextArea 전에 정한다 (글자를 친 이벤트 도중에 GUILayout 항목 수가 바뀌지 않게)
            bool memoDirty = memo != savedMemo;
            EditorGUILayout.LabelField(memoDirty ? "메모 (저장 안 함)" : "메모");
            string next = EditorGUILayout.TextArea(memo, GUILayout.MinHeight(40));
            if (next != savedMemo)
                m_Drafts[r.itemKey] = next;
            else
                m_Drafts.Remove(r.itemKey);
            using (new EditorGUI.DisabledScope(!canReview))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("OK (O)"))
                    ChangeAndExit(() => SetStatus(r, ReviewStatus.Ok));
                if (GUILayout.Button("문제 (P)"))
                    ChangeAndExit(() => SetStatus(r, ReviewStatus.Problem));
                using (new EditorGUI.DisabledScope(eff.Entry == null))
                {
                    if (GUILayout.Button("미확인으로 (U)"))
                        ChangeAndExit(() => SetStatus(r, null));
                }
            }
            // 확인이 살아 있는 항목은 상태 · 확인자 · 시각을 그대로 두고 메모만 저장할 수 있다.
            if (canReview && memoDirty && (eff.State == ReviewState.Ok || eff.State == ReviewState.Problem)
                && GUILayout.Button("메모 저장"))
                ChangeAndExit(() => SaveMemoOnly(r));
            if (eff.Entry != null)
                EditorGUILayout.LabelField($"확인: {eff.Entry.reviewer} · {eff.Entry.reviewedAtUtc} · 실행 {eff.Entry.runId}", EditorStyles.miniLabel);

            // 힌트
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("힌트", EditorStyles.boldLabel);
            if (r.hints == null || r.hints.Length == 0)
            {
                EditorGUILayout.LabelField("없음", EditorStyles.miniLabel);
            }
            else
            {
                m_IgnoreReason = EditorGUILayout.TextField("무시 이유", m_IgnoreReason);
                foreach (Hint h in r.hints)
                {
                    if (h == null)
                        continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string text = $"{h.type} — {h.elementKey}" + (string.IsNullOrEmpty(h.detail) ? string.Empty : $" ({h.detail})");
                        if (h.ignored)
                        {
                            EditorGUILayout.LabelField("무시됨: " + text + (string.IsNullOrEmpty(h.ignoreReason) ? string.Empty : " — " + h.ignoreReason), EditorStyles.wordWrappedMiniLabel);
                        }
                        else
                        {
                            EditorGUILayout.LabelField(text, EditorStyles.wordWrappedLabel);
                            if (GUILayout.Button("무시", GUILayout.Width(44)))
                                ChangeAndExit(() => Ignore(r, h));
                        }
                    }
                }
            }

            // 메타
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("항목 키", r.itemKey, EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(r.deviceAssetPath))
                EditorGUILayout.LabelField("기기", r.deviceAssetPath, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("safe area", r.safeAreaCheck == "checked" ? r.display.safeArea.ToString() : "모름 (Game 뷰)", EditorStyles.miniLabel);
            if (!string.IsNullOrEmpty(r.baselineCompare))
                EditorGUILayout.LabelField("① 비교", r.baselineCompare, EditorStyles.miniLabel);
            EditorGUILayout.LabelField("프레임", r.frame.ToString(), EditorStyles.miniLabel);
            string png = m_Run.ScreenshotPath(r);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("그림", r.screenshotFile, EditorStyles.wordWrappedMiniLabel);
                if (png != null && File.Exists(png) && GUILayout.Button("열기", GUILayout.Width(44)))
                    EditorUtility.OpenWithDefaultApp(png);
            }
            string err = m_Large.ErrorOf(png);
            if (!string.IsNullOrEmpty(err))
                EditorGUILayout.LabelField("그림 오류", err, EditorStyles.wordWrappedMiniLabel);
        }

        /// <summary>그림 + 덧그리기 (빨강 = 무시되지 않은 힌트 요소, 파랑 = safe area).</summary>
        private void DrawShot(Rect rect, CaptureResult r)
        {
            EditorGUI.DrawRect(rect, new Color(0.12f, 0.12f, 0.12f));
            Texture2D tex = m_Large.Get(m_Run.ScreenshotPath(r), out ThumbnailCache.State st);
            if (tex == null || r.pngWidth <= 0 || r.pngHeight <= 0)
            {
                GUI.Label(rect, st == ThumbnailCache.State.Loading ? "읽는 중…" : "그림 없음", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            float scale = Mathf.Min(rect.width / r.pngWidth, rect.height / r.pngHeight);
            var img = new Rect(rect.x + (rect.width - r.pngWidth * scale) / 2f, rect.y + (rect.height - r.pngHeight * scale) / 2f, r.pngWidth * scale, r.pngHeight * scale);
            GUI.DrawTexture(img, tex, ScaleMode.StretchToFill);
            if (r.safeAreaCheck == "checked")
                Outline(Clip(ToGui(img, r.display.safeArea, r.pngHeight, scale), img), new Color(0.2f, 0.55f, 1f), 1f);
            if (r.hints == null)
                return;
            foreach (Hint h in r.hints)
            {
                if (h == null || h.ignored)
                    continue;
                ElementLayout el = HtmlExporter.FindElement(r, h.elementKey);
                if (el != null)
                    Outline(Clip(ToGui(img, el.visibleRect, r.pngHeight, scale), img), new Color(1f, 0.25f, 0.2f), 2f);
            }
        }

        /// <summary>화면 좌표(왼아래 원점) → GUI 좌표(왼위 원점).</summary>
        private static Rect ToGui(Rect img, Rect screen, int pngHeight, float scale) =>
            new Rect(img.x + screen.x * scale, img.y + (pngHeight - screen.yMax) * scale, screen.width * scale, screen.height * scale);

        /// <summary>그림 밖으로 나간 요소(off_screen)의 상자가 옆 칸 다른 컨트롤을 덮지 않게 그림 영역으로 자른다. 겹치는 곳이 없으면 빈 사각형.</summary>
        private static Rect Clip(Rect r, Rect bounds)
        {
            if (float.IsNaN(r.x) || float.IsNaN(r.y) || float.IsNaN(r.width) || float.IsNaN(r.height))
                return Rect.zero;
            float xMin = Mathf.Max(r.xMin, bounds.xMin), yMin = Mathf.Max(r.yMin, bounds.yMin);
            float xMax = Mathf.Min(r.xMax, bounds.xMax), yMax = Mathf.Min(r.yMax, bounds.yMax);
            return xMax > xMin && yMax > yMin ? Rect.MinMaxRect(xMin, yMin, xMax, yMax) : Rect.zero;
        }

        private static void Outline(Rect r, Color c, float t)
        {
            if (float.IsNaN(r.x) || float.IsNaN(r.y) || r.width <= 0 || r.height <= 0)
                return;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, t, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        private void DrawOtherLists()
        {
            var noData = new List<CaptureResult>();
            var failed = new List<CaptureResult>();
            foreach (CaptureResult r in m_Run.Items)
            {
                ReviewState s = m_Effective[r.itemKey].State;
                if (s == ReviewState.NoData) noData.Add(r);
                else if (s == ReviewState.Failed) failed.Add(r);
            }
            m_ShowNoData = EditorGUILayout.Foldout(m_ShowNoData, $"데이터 없음 {noData.Count}", true);
            if (m_ShowNoData)
            {
                foreach (CaptureResult r in noData)
                    EditorGUILayout.LabelField($"{r.targetId} · {ColKeyOf(r)}", string.IsNullOrEmpty(r.dataMemo) ? "(채울 데이터 메모 없음)" : r.dataMemo, EditorStyles.wordWrappedMiniLabel);
            }
            m_ShowFailed = EditorGUILayout.Foldout(m_ShowFailed, $"실패 {failed.Count}", true);
            if (m_ShowFailed)
            {
                foreach (CaptureResult r in failed)
                    EditorGUILayout.LabelField($"{r.targetId} · {ColKeyOf(r)}", $"[{r.failStage}] {r.message}", EditorStyles.wordWrappedMiniLabel);
            }
            if (m_Run.Warnings.Count > 0)
            {
                EditorGUILayout.LabelField("읽기 경고", EditorStyles.boldLabel);
                foreach (string w in m_Run.Warnings)
                    EditorGUILayout.LabelField(w, EditorStyles.wordWrappedMiniLabel);
            }
        }

        // ───────────── 조작 ─────────────

        private void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || EditorGUIUtility.editingTextField || m_Run == null)
                return;
            CaptureResult r = m_SelectedKey != null && m_Run.ByKey.TryGetValue(m_SelectedKey, out CaptureResult found) ? found : null;
            switch (e.keyCode)
            {
                case KeyCode.RightArrow: Move(1); break;
                case KeyCode.LeftArrow: Move(-1); break;
                case KeyCode.O when r != null: SetStatus(r, ReviewStatus.Ok); break;
                case KeyCode.P when r != null: SetStatus(r, ReviewStatus.Problem); break;
                case KeyCode.U when r != null: SetStatus(r, null); break;
                default: return;
            }
            e.Use();
            Repaint();
            GUIUtility.ExitGUI(); // 그리기 전에 상태가 바뀌었다 — 이 이벤트는 그리지 않고 다음 Layout부터
        }

        private void Move(int delta)
        {
            if (m_GridDirty)
                RebuildGrid();
            if (m_Order.Count == 0)
                return;
            int i = m_SelectedKey == null ? -1 : m_Order.IndexOf(m_SelectedKey);
            if (i >= 0)
                i += delta;
            else if (m_LastIndex >= 0)
                i = delta > 0 ? m_LastIndex : m_LastIndex - 1; // 고른 항목이 거르기에서 빠졌다 — 그 자리의 다음 · 앞
            else
                i = delta > 0 ? 0 : m_Order.Count - 1;
            Select(m_Order[Mathf.Clamp(i, 0, m_Order.Count - 1)]);
        }

        private void Select(string itemKey)
        {
            m_SelectedKey = itemKey;
            if (m_GridDirty)
                RebuildGrid();
            m_LastIndex = m_Order.IndexOf(itemKey);
            m_ScrollToSelected = true;
            GUI.FocusControl(null);
            Repaint();
        }

        /// <summary>GUI 이벤트 도중 옆 칸 모양을 바꾸는 조작 뒤에는 그 이벤트의 나머지 그리기를 멈춘다 (GUILayout 배치 불일치 방지).</summary>
        private void ChangeAndExit(Action change)
        {
            change();
            Repaint();
            GUIUtility.ExitGUI();
        }

        private string MemoOf(string itemKey, string saved) => m_Drafts.TryGetValue(itemKey, out string draft) ? draft : saved;

        /// <summary>status null = 미확인으로 (기록 지움).</summary>
        private void SetStatus(CaptureResult r, string status)
        {
            if (m_ReviewErrors.ContainsKey(r.targetId))
                return;
            // 프로필 무시 규칙이 창 밖(Inspector · git pull)에서 바뀌었을 수 있다 — 지금 규칙으로 지문을 다시 낸 뒤 저장한다.
            Recompute(r);
            EffectiveReview eff = m_Effective[r.itemKey];
            if (eff.State == ReviewState.NoData || eff.State == ReviewState.Failed)
                return;
            m_Error = null;
            try
            {
                string folder = ReviewStore.FolderFor(m_Profile);
                ReviewFile merged = status == null
                    ? ReviewStore.Save(folder, r.targetId, null, new[] { r.itemKey })
                    : ReviewStore.Save(folder, r.targetId,
                        new[] { ReviewLogic.MakeEntry(r, eff.Fingerprint, status, MemoOf(r.itemKey, eff.Entry?.memo ?? string.Empty), ReviewStore.Reviewer(), DateTime.UtcNow) }, null);
                m_Reviews[r.targetId] = merged;
                m_Drafts.Remove(r.itemKey);
                RecomputeTarget(r.targetId);
            }
            catch (Exception ex)
            {
                m_Error = "확인 상태를 쓰지 못했다: " + ex.Message;
                Debug.LogException(ex);
            }
            Repaint();
        }

        /// <summary>메모만 바꾼다 — 상태 · 확인자 · 시각 · 지문 · PNG 해시는 그대로 (내용만 바뀜이 말없이 승인되지 않게).</summary>
        private void SaveMemoOnly(CaptureResult r)
        {
            EffectiveReview eff = m_Effective[r.itemKey];
            if (eff.Entry == null || m_ReviewErrors.ContainsKey(r.targetId))
                return;
            m_Error = null;
            try
            {
                ReviewEntry updated = eff.Entry.Clone();
                updated.memo = MemoOf(r.itemKey, eff.Entry.memo ?? string.Empty);
                m_Reviews[r.targetId] = ReviewStore.Save(ReviewStore.FolderFor(m_Profile), r.targetId, new[] { updated }, null);
                m_Drafts.Remove(r.itemKey);
                RecomputeTarget(r.targetId);
            }
            catch (Exception ex)
            {
                m_Error = "확인 상태를 쓰지 못했다: " + ex.Message;
                Debug.LogException(ex);
            }
        }

        /// <summary>
        /// 프로필에 무시 규칙(이 UI · 요소 · 종류)을 넣는다. 규칙은 그 UI의 모든 화면에 걸리므로, 넣기 전에 확인이 살아 있던(OK · 문제)
        /// 같은 UI 항목은 모두 새 지문으로 옮긴다 — 보이는 힌트가 줄기만 하므로 이어받아도 된다.
        /// </summary>
        private void Ignore(CaptureResult r, Hint h)
        {
            m_Error = null;
            if (m_Profile.ignoreRules.Exists(x => x != null && x.targetId == r.targetId && x.elementKey == h.elementKey && x.hintType == h.type))
            {
                m_Notice = "같은 무시 규칙이 이미 프로필에 있다.";
                RecomputeTarget(r.targetId);
                return;
            }
            var live = new List<KeyValuePair<string, ReviewEntry>>();
            foreach (CaptureResult item in m_Run.Items)
            {
                if (item.targetId != r.targetId)
                    continue;
                EffectiveReview before = m_Effective[item.itemKey];
                if (before.State == ReviewState.Ok || before.State == ReviewState.Problem)
                    live.Add(new KeyValuePair<string, ReviewEntry>(item.itemKey, before.Entry));
            }
            Undo.RecordObject(m_Profile, "UI Resolution 무시 규칙");
            m_Profile.ignoreRules.Add(new UIResolutionProfile.IgnoreRule
            {
                targetId = r.targetId,
                elementKey = h.elementKey,
                hintType = h.type,
                reason = m_IgnoreReason ?? string.Empty,
            });
            EditorUtility.SetDirty(m_Profile);
            AssetDatabase.SaveAssetIfDirty(m_Profile);
            RecomputeTarget(r.targetId);

            var updates = new List<ReviewEntry>();
            foreach (KeyValuePair<string, ReviewEntry> kv in live)
            {
                string fp = m_Effective[kv.Key].Fingerprint;
                if (fp == kv.Value.layoutFingerprint)
                    continue;
                ReviewEntry updated = kv.Value.Clone();
                updated.layoutFingerprint = fp;
                updates.Add(updated);
            }
            if (updates.Count > 0 && !m_ReviewErrors.ContainsKey(r.targetId))
            {
                try
                {
                    m_Reviews[r.targetId] = ReviewStore.Save(ReviewStore.FolderFor(m_Profile), r.targetId, updates, null);
                    RecomputeTarget(r.targetId);
                }
                catch (Exception ex)
                {
                    updates.Clear();
                    m_Error = "확인 상태를 쓰지 못했다: " + ex.Message;
                    Debug.LogException(ex);
                }
            }
            m_Notice = $"무시 규칙을 프로필에 넣었다 ({r.targetId} · {h.type} · {h.elementKey}). 확인이 살아 있던 같은 UI 항목 {updates.Count}개가 확인을 이어받았다 (Undo로 규칙을 되돌려도 확인 파일은 그대로).";
        }

        private void ExportHtml()
        {
            string folder = EditorUtility.SaveFolderPanel("HTML 내보낼 폴더", RunData.ResultRoot(m_Profile), "UIResolution_" + m_Run.Manifest.runId);
            if (string.IsNullOrEmpty(folder))
                return;
            var entries = new List<HtmlExporter.Entry>();
            foreach (CaptureResult r in m_Run.Items)
                entries.Add(new HtmlExporter.Entry { Result = r, Review = m_Effective[r.itemKey], SourcePng = m_Run.ScreenshotPath(r) });
            try
            {
                int n = HtmlExporter.Export(folder, "UI Resolution — " + m_Run.Manifest.runId, entries, m_Scope, out List<string> warnings);
                m_Notice = $"HTML {n}개 항목을 내보냈다: {folder}" + (warnings.Count > 0 ? $" (그림 복사 실패 {warnings.Count})" : string.Empty);
                foreach (string w in warnings)
                    Debug.LogWarning("[HB_UIResolution] " + w);
                EditorUtility.RevealInFinder(Path.Combine(folder, "index.html"));
            }
            catch (Exception ex)
            {
                m_Error = "HTML 내보내기 실패: " + ex.Message;
                Debug.LogException(ex);
            }
        }

        // ───────────── 표시 ─────────────

        private static Color StateColor(EffectiveReview e)
        {
            switch (e.State)
            {
                case ReviewState.Ok: return new Color(0.26f, 0.63f, 0.28f);
                case ReviewState.Problem: return new Color(0.9f, 0.22f, 0.21f);
                default: return e.PreviousStatus != null ? new Color(0.95f, 0.6f, 0.1f) : new Color(0.5f, 0.5f, 0.5f);
            }
        }

        private static string ShortState(EffectiveReview e)
        {
            switch (e.State)
            {
                case ReviewState.Ok: return "OK";
                case ReviewState.Problem: return "문제";
                default: return e.PreviousStatus == ReviewStatus.Ok ? "미확인(전 OK)" : e.PreviousStatus == ReviewStatus.Problem ? "미확인(전 문제)" : "미확인";
            }
        }

        private static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
            && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }
}
