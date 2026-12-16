#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace InGameConsoleSystem.Editor
{
    public class HLogConsoleWindow : EditorWindow
    {
        private enum ConsoleTab
        {
            Logs,
            Watch
        }

        public enum TriggerOp
        {
            GreaterThan, // >
            LessThan,    // <
            Equals,      // ==
            NotEquals,   // !=
            Contains,    // contains
            IsNull,      // is null
            IsNotNull    // is not null
        }

        [Serializable]
        public class WatchTrigger
        {
            public bool enabled = true;
            public string watchKey = "";
            public TriggerOp op = TriggerOp.GreaterThan;
            public string targetValue = "10";
            public bool pauseEditor = true;
            public bool triggerOnce = true;
            public bool exportReport = true;
            public bool hasTriggered = false;

            public WatchTrigger() { }

            public WatchTrigger(string key)
            {
                watchKey = key;
                enabled = true;
                op = TriggerOp.GreaterThan;
                targetValue = "10";
                pauseEditor = true;
                triggerOnce = true;
                exportReport = true;
                hasTriggered = false;
            }
        }

        [Serializable]
        internal class WatchTriggerContainer
        {
            public List<WatchTrigger> triggers = new List<WatchTrigger>();
        }

        private ConsoleTab currentTab = ConsoleTab.Logs;

        // Log Level Filter
        private bool showInfo = true;
        private bool showWarning = true;
        private bool showError = true;
        private bool autoScroll = true;
        // 맨 아래를 보고 있는지 여부. 위로 스크롤하면 false가 되어 새 로그를 따라가지 않는다
        private bool isStickToBottom = true;
        private bool isScrollToBottomPending = true;
        private float logContentHeight;
        private float logViewHeight;
        private const float BottomTolerance = 4f;
        private bool pauseOnError = false;

        // Search & Channel Filter
        private string searchQuery = string.Empty;
        // 체크 해제한(숨긴) 채널만 기억한다 → 새로 생긴 채널은 기본으로 보인다. 태그 없는 로그는 UntaggedTag로 다룬다
        private readonly HashSet<string> hiddenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private const string UntaggedTag = "[Untagged]";
        // EditorPrefs는 PC의 모든 프로젝트가 같이 쓴다 → 프로젝트마다 키를 나눈다
        private static string PrefsHiddenTagsKey => $"HLog_HiddenChannels_{PlayerSettings.productGUID}";

        // GUI State
        private Vector2 logScroll;
        private Vector2 detailScroll;
        private Vector2 watchScroll;
        private readonly List<string> tagBarTags = new List<string>();
        private bool isTagBarDirty = true;
        private bool tagBarHasUntagged;
        private float detailPanelHeight = 160f;
        private bool isResizingDetail = false;

        // 상세 패널에 보이는 줄 (마지막에 클릭한 줄)
        private HLogCore.LogEntry selectedEntry;
        // 다중 선택 (Ctrl/Cmd+클릭 · Shift+클릭 · Ctrl/Cmd+A) → Ctrl/Cmd+C로 한꺼번에 복사
        private readonly HashSet<HLogCore.LogEntry> selectedEntries = new HashSet<HLogCore.LogEntry>();
        // UpdateFilteredLogs의 선택 정리용 (재사용)
        private readonly List<HLogCore.LogEntry> visibleSelectedBuffer = new List<HLogCore.LogEntry>();
        private HLogCore.LogEntry selectionAnchor;
        // 받은 로그 · 필터 · 보이는 목록 (인게임 콘솔과 같은 모델). 로그가 오면 Add만 하고, 기록 전체로 다시 채우는 것은 isDirty일 때만
        private readonly ConsoleLogList logList = new ConsoleLogList(HLogCore.DefaultMaxLogCount);
        private IReadOnlyList<HLogCore.LogEntry> filteredLogs => logList.Visible;
        // 코어 기록 전체로 다시 채움 (창을 켤 때 · Clear · 플레이 모드 전환)
        private bool isDirty = true;
        // 필터(레벨 · 채널 · 검색)만 바뀜 → 받은 로그 안에서 다시 거름
        private bool isFilterDirty;
        // 검색은 입력이 멈추고 SearchDelay 뒤(또는 Enter)에 거른다 — 글자마다 전체를 다시 거르지 않게
        private const double SearchDelay = 0.25;
        private double searchApplyTime = -1;
        private const string SearchControlName = "HLogSearch";
        // 그리는 중(OnGUI)에 동기로 찍힌 로그(예: 더블클릭으로 파일을 못 열어 경고)는 목록을 바로 바꾸지 않고 다음 OnGUI 시작에서 붙인다
        private bool isInOnGUI;
        private readonly List<HLogCore.LogEntry> pendingAdds = new List<HLogCore.LogEntry>();

        // Watch 탭은 리페인트마다 그리므로, 값이 바뀌었을 때만 코어 스냅샷(복사)을 다시 가져온다
        private IReadOnlyDictionary<string, HLogCore.WatchEntry> cachedWatches;
        private bool isWatchesDirty = true;

        // Watch Triggers
        private int watchSubTab = 0; // 0: Watch Values, 1: Condition Triggers
        // 트리거 목록과 검사는 HLogWatchTriggers(창과 무관하게 에디터에서 항상 동작)가 갖는다. 창은 편집 · 표시만
        private static List<WatchTrigger> watchTriggers => HLogWatchTriggers.Triggers;

        private static readonly Regex PatternCompileError = new Regex(@"([a-zA-Z0-9_\-\.\/\\:]+\.cs)\s*\(([0-9]+)(?:,\s*[0-9]+)?\)", RegexOptions.Compiled);
        private static readonly Regex PatternAt = new Regex(@"\(at (.+):(\d+)\)", RegexOptions.Compiled);
        private static readonly Regex PatternInLine = new Regex(@"in (.+):line (\d+)", RegexOptions.Compiled);
        private static readonly Regex PatternFileColon = new Regex(@"([a-zA-Z0-9_\-\.\/\\:]+\.cs):(\d+)", RegexOptions.Compiled);

        #region Scripting Define Symbols Helper

        /// <summary>
        /// 심볼을 바꿀 대상: 자동 추가와 같은 Standalone · Android · iOS (<see cref="HLogDefineSetup.Targets"/>),
        /// 그리고 지금 활성 플랫폼이 그 밖(WebGL · Dedicated Server 등)이면 그 플랫폼도 (에디터 컴파일은 활성 플랫폼 심볼을 쓴다)
        /// </summary>
        private static List<UnityEditor.Build.NamedBuildTarget> GetSymbolTargets()
        {
            var targets = new List<UnityEditor.Build.NamedBuildTarget>(HLogDefineSetup.Targets);
            var activeGroup = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
            // Dedicated Server는 Standalone 그룹이지만 Server 심볼을 쓴다 (HLogReleaseBuildCheck와 같은 판정)
            var active = activeGroup == BuildTargetGroup.Standalone
                         && EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server
                ? UnityEditor.Build.NamedBuildTarget.Server
                : UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(activeGroup);
            if (!targets.Contains(active)) targets.Add(active);
            return targets;
        }

        /// <summary> 활성 Build Profile의 Scripting Defines에 심볼이 있는지 (여기 있으면 플랫폼 심볼을 빼도 에디터는 켜진 채로 컴파일된다) </summary>
        internal static bool IsSymbolInActiveBuildProfile(string symbol)
        {
            try
            {
                var profile = UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile();
                return profile != null && profile.scriptingDefines != null && Array.IndexOf(profile.scriptingDefines, symbol) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary> 대상 플랫폼 모두에 심볼이 있으면 true </summary>
        public static bool IsScriptingDefineSymbolDefined(string symbol)
        {
            CountSymbolTargets(symbol, out int defined, out int total);
            return total > 0 && defined == total;
        }

        /// <summary> 대상 플랫폼 중 심볼이 있는 수 / 전체 수 (일부만 켜진 상태를 툴바에 보이기 위해) </summary>
        internal static void CountSymbolTargets(string symbol, out int defined, out int total)
        {
            defined = 0;
            total = 0;
            try
            {
                foreach (var target in GetSymbolTargets())
                {
                    total++;
                    PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
                    if (Array.IndexOf(defines, symbol) >= 0) defined++;
                }
            }
            catch
            {
                defined = 0;
            }
        }

        /// <summary> 대상 플랫폼 모두에 심볼을 넣거나 뺀다 (다른 심볼 순서는 그대로) </summary>
        public static void SetScriptingDefineSymbol(string symbol, bool enable)
        {
            try
            {
                foreach (var target in GetSymbolTargets())
                {
                    PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
                    var list = new List<string>(defines);
                    bool changed = enable ? !list.Contains(symbol) : list.RemoveAll(s => s == symbol) > 0;
                    if (enable && changed) list.Add(symbol);
                    if (changed) PlayerSettings.SetScriptingDefineSymbols(target, list.ToArray());
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HLog] Failed to update Scripting Define Symbols: {ex.Message}");
            }
        }

        // 툴바 USE_HLOG 버튼 상태 캐시
        private bool isSymbolStateDirty = true;
        private bool isSymbolDefined;
        private bool isSymbolPartial;
        private GUIContent symbolContent;
        // 툴 심볼 표 등록 여부 (심볼 상태와 같이 OnEnable · OnFocus · OnProjectChange 뒤에만 다시 묻는다)
        private bool isToolTableRegistered;

        private void RefreshSymbolState(string symbol)
        {
            isToolTableRegistered = HLogBuildToolDefinesLink.QueryTableRegistered();
            CountSymbolTargets(symbol, out int definedCount, out int targetCount);
            bool inProfile = IsSymbolInActiveBuildProfile(symbol);
            isSymbolDefined = targetCount > 0 && definedCount == targetCount;
            isSymbolPartial = definedCount > 0 && !isSymbolDefined;

            string label = isSymbolDefined ? $"{symbol}: ON" : isSymbolPartial ? $"{symbol}: PART" : $"{symbol}: OFF";
            string tooltip = isSymbolPartial
                ? $"{definedCount}/{targetCount} 플랫폼에만 있습니다 (Standalone · Android · iOS + 현재 플랫폼). 누르면 모두 켭니다."
                : "Standalone · Android · iOS + 현재 플랫폼에 한꺼번에 넣고 뺍니다.";
            if (inProfile)
            {
                label += "*";
                tooltip += "\n* 활성 Build Profile의 Scripting Defines에도 있습니다. 이 버튼은 그 값을 바꾸지 않으므로, 끄려면 Build Profile에서도 빼세요.";
            }
            if (HLogBuildToolDefinesLink.IsLinked && isToolTableRegistered)
                tooltip += "\nHB_Build 빌드의 심볼은 Build Manager의 툴 심볼 표가 정합니다 (이 버튼은 에디터 · Player Settings용).";
            symbolContent = new GUIContent(label, tooltip);
        }

        private void OnFocus()
        {
            // 다른 곳(Player Settings · Build Profile)에서 바꾼 심볼을 반영
            isSymbolStateDirty = true;
        }

        private void OnProjectChange() => isSymbolStateDirty = true;

        #endregion

        [MenuItem("Tools/HB/In-Game Console/Console Window", priority = 90)]
        [MenuItem("Window/General/HLog Console", priority = 200)]
        public static void OpenWindow()
        {
            var window = GetWindow<HLogConsoleWindow>("HLog Console");
            window.minSize = new Vector2(560, 400);
            window.Show();
        }

        private void OnEnable()
        {
            HLogCore.Initialize();
            HLogCore.DiscoverAllChannels();
            HLogWatchTriggers.Changed += Repaint;
            // 트리거 저장이 프로젝트별로 바뀌기 전(PC 공용)에 만든 트리거를 창에서 보이는 상태로 한 번 가져온다
            int imported = HLogWatchTriggers.ImportLegacyOnce();
            if (imported > 0)
                Debug.Log($"[HLog] Imported {imported} Condition Trigger(s) saved before triggers became per-project. Review them in HLog Console > Watch > Condition Triggers.");
            isSymbolStateDirty = true;
            LoadHiddenTags();

            HLogCore.OnLogAdded += OnLogAdded;
            HLogCore.OnLogsCleared += OnLogsCleared;
            HLogCore.OnHistoryReplaced += OnHistoryReplaced;
            HLogCore.OnWatchUpdated += OnWatchUpdated;
            HLogCore.OnWatchRemoved += OnWatchRemoved;
            HLogCore.OnTagDiscovered += OnTagDiscovered;

            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;

            isDirty = true;
        }

        private void OnDisable()
        {
            HLogWatchTriggers.Changed -= Repaint;
            SaveWatchTriggers();

            HLogCore.OnLogAdded -= OnLogAdded;
            HLogCore.OnLogsCleared -= OnLogsCleared;
            HLogCore.OnHistoryReplaced -= OnHistoryReplaced;
            HLogCore.OnWatchUpdated -= OnWatchUpdated;
            HLogCore.OnWatchRemoved -= OnWatchRemoved;
            HLogCore.OnTagDiscovered -= OnTagDiscovered;

            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            // 플레이 진입 때 코어 정적 상태가 초기화되므로(도메인 리로드를 꺼도) 창의 목록 캐시도 버린다
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.EnteredEditMode)
            {
                isDirty = true;
                isWatchesDirty = true;
                isTagBarDirty = true;
                Repaint();
            }
        }

        private static void SaveWatchTriggers() => HLogWatchTriggers.Save();

        private void OnLogAdded(HLogCore.LogEntry entry)
        {
            if (pauseOnError && (entry.LogType == LogType.Error || entry.LogType == LogType.Exception))
            {
                Debug.Break();
            }

            AddLogIncremental(entry);
            if (autoScroll && isStickToBottom)
                isScrollToBottomPending = true;
            Repaint();
        }

        /// <summary>새 로그 하나만 목록에 붙인다. 밀려난 로그는 선택에서 빼고, 위를 보고 있으면 앞에서 빠진 줄만큼 스크롤을 올린다</summary>
        private void AddLogIncremental(HLogCore.LogEntry entry)
        {
            // 다시 채울 예정이면 그때 한 번에 (상한이 바뀌었으면 기록 전체로)
            if (isDirty) return;
            if (isInOnGUI)
            {
                pendingAdds.Add(entry);
                return;
            }
            if (logList.Capacity != HLogCore.MaxLogCount)
            {
                isDirty = true;
                return;
            }

            var result = logList.Add(entry);
            if (result.Evicted != null)
            {
                selectedEntries.Remove(result.Evicted);
                if (ReferenceEquals(selectionAnchor, result.Evicted)) selectionAnchor = null;
            }
            if (result.RemovedVisibleIndex >= 0 && !isStickToBottom && result.RemovedVisibleIndex * LogRowHeight < logScroll.y)
            {
                logScroll.y = Mathf.Max(0f, logScroll.y - LogRowHeight);
            }
        }

        // 컴파일 메시지를 바꿔 끼움 → 기록으로 다시 채운다 (보던 위치 · 선택은 그대로, 빠진 항목은 다시 채울 때 선택에서 빠짐)
        private void OnHistoryReplaced()
        {
            pendingAdds.Clear();
            isTagBarDirty = true;
            isDirty = true;
            Repaint();
        }

        private void OnLogsCleared()
        {
            isWatchesDirty = true;
            isTagBarDirty = true;
            isStickToBottom = true;
            isScrollToBottomPending = true;
            selectedEntry = null;
            selectedEntries.Clear();
            selectionAnchor = null;
            pendingAdds.Clear();
            isDirty = true;
            Repaint();
        }

        private void OnWatchRemoved(string key)
        {
            isWatchesDirty = true;
            if (currentTab == ConsoleTab.Watch)
            {
                Repaint();
            }
        }

        private void OnWatchUpdated(string key, string value)
        {
            isWatchesDirty = true;

            if (currentTab == ConsoleTab.Watch)
            {
                Repaint();
            }
        }

        private void OnTagDiscovered(string tag)
        {
            isTagBarDirty = true;
            Repaint();
        }

        private void Update()
        {
            // 검색 입력이 멈춘 뒤 거른다
            if (searchApplyTime >= 0 && EditorApplication.timeSinceStartup >= searchApplyTime)
            {
                searchApplyTime = -1;
                isFilterDirty = true;
                Repaint();
            }
        }

        private void OnGUI()
        {
            if (pendingAdds.Count > 0)
            {
                // 목록 순서 = 도착 순서. 다시 채울 예정이면 기록에 이미 있으므로 버린다
                if (!isDirty)
                {
                    for (int i = 0; i < pendingAdds.Count; i++) AddLogIncremental(pendingAdds[i]);
                }
                pendingAdds.Clear();
            }

            isInOnGUI = true;
            try
            {
                DrawWindow();
            }
            finally
            {
                isInOnGUI = false;
            }
        }

        private void DrawWindow()
        {
            if (isDirty)
            {
                UpdateFilteredLogs(fromHistory: true);
                isDirty = false;
                isFilterDirty = false;
            }
            else if (isFilterDirty)
            {
                UpdateFilteredLogs(fromHistory: false);
                isFilterDirty = false;
            }

            if (currentTab == ConsoleTab.Logs)
            {
                HandleSelectionCommands();
                HandleArrowKeys();
            }

            DrawMainToolbar();
#if !USE_HLOG
            EditorGUILayout.HelpBox(
                $"{LogChannelGeneratorSettings.ConditionalSymbol} 심볼이 꺼져 있어 HLog 수집 · Watch가 동작하지 않습니다 (에디터 포함). " +
                "툴바의 심볼 버튼으로 켜세요.", MessageType.Warning);
            HLogBuildToolDefinesLink.DrawNotice(isToolTableRegistered);
#endif
            DrawSubToolbar();

            if (currentTab == ConsoleTab.Logs)
            {
                DrawLogsView();
                DrawDetailSplitter();
                DrawDetailPanel();
            }
            else
            {
                DrawWatchView();
            }
        }

        /// <summary>
        /// 목록을 다시 만든다. fromHistory면 코어 기록 전체로 다시 채우고, 아니면 받은 로그 안에서 필터만 다시 건다.
        /// </summary>
        private void UpdateFilteredLogs(bool fromHistory)
        {
            // 따라가기를 멈춘 채 보고 있으면, 다시 만든 뒤 보던 맨 위 줄이 같은 자리에 오도록 스크롤을 보정한다
            HLogCore.LogEntry scrollAnchor = null;
            int scrollAnchorIndex = -1;
            if (!isStickToBottom && filteredLogs.Count > 0)
            {
                scrollAnchorIndex = Mathf.Clamp(Mathf.FloorToInt(logScroll.y / LogRowHeight), 0, filteredLogs.Count - 1);
                scrollAnchor = filteredLogs[scrollAnchorIndex];
            }

            if (fromHistory)
            {
                logList.Configure(showInfo, showWarning, showError, hiddenTags, searchQuery);
                logList.ResetFrom(HLogCore.History, HLogCore.MaxLogCount);
            }
            else
            {
                logList.SetLevelMask(showInfo, showWarning, showError);
                logList.SetHiddenTags(hiddenTags);
                logList.SetSearch(searchQuery);
            }

            if (scrollAnchor != null)
            {
                // 기준 줄이 지워졌거나 필터로 가려졌으면 보정하지 않는다 (그 줄은 실제로 목록에서 빠짐)
                int newIndex = logList.Visible.IndexOf(scrollAnchor);
                if (newIndex >= 0 && newIndex != scrollAnchorIndex)
                {
                    logScroll.y = Mathf.Max(0f, logScroll.y + (newIndex - scrollAnchorIndex) * LogRowHeight);
                }
            }

            // 필터로 가려지거나 기록에서 밀려난 줄은 선택 · 기준에서 뺀다 (보이지 않는 줄이 복사되지 않도록).
            // 로그가 들어올 때마다 도는 곳이라, 선택이 실제로 줄었을 때만 정리한다
            if (selectedEntries.Count > 0 || selectionAnchor != null)
            {
                // 기록이 가득 찬 채 전체 선택하면 새 로그마다 줄어든다 → 정리용 목록은 재사용한다 (할당 · 람다 없음)
                visibleSelectedBuffer.Clear();
                bool anchorVisible = false;
                for (int i = 0; i < filteredLogs.Count; i++)
                {
                    var entry = filteredLogs[i];
                    if (selectedEntries.Contains(entry)) visibleSelectedBuffer.Add(entry);
                    if (ReferenceEquals(entry, selectionAnchor)) anchorVisible = true;
                }

                if (!anchorVisible) selectionAnchor = null;
                if (visibleSelectedBuffer.Count != selectedEntries.Count)
                {
                    // HashSet은 Clear 뒤에도 용량을 유지한다
                    selectedEntries.Clear();
                    for (int i = 0; i < visibleSelectedBuffer.Count; i++) selectedEntries.Add(visibleSelectedBuffer[i]);
                }
                visibleSelectedBuffer.Clear();
            }
        }

        #region Selection

        private void HandleSelectionCommands()
        {
            var e = Event.current;
            if (e.type != EventType.ValidateCommand && e.type != EventType.ExecuteCommand) return;
            // 검색창 · 상세 패널 텍스트에 포커스가 있으면 그쪽 복사 · 전체 선택을 그대로 둔다
            if (GUIUtility.keyboardControl != 0) return;

            bool execute = e.type == EventType.ExecuteCommand;
            if (e.commandName == "Copy" && selectedEntries.Count > 0)
            {
                if (execute) CopySelection(withStack: false);
                e.Use();
            }
            else if (e.commandName == "SelectAll" && filteredLogs.Count > 0)
            {
                if (execute)
                {
                    selectedEntries.Clear();
                    selectedEntries.UnionWith(filteredLogs);
                    selectionAnchor = filteredLogs[0];
                    Repaint();
                }
                e.Use();
            }
        }

        /// <summary>↑/↓: 상세 패널 줄에서 위 · 아래 줄을 고른다 (Shift면 기준 줄부터 범위). 고른 줄이 없으면 아무것도 안 한다.</summary>
        private void HandleArrowKeys()
        {
            var e = Event.current;
            if (e.type != EventType.KeyDown || (e.keyCode != KeyCode.UpArrow && e.keyCode != KeyCode.DownArrow)) return;
            // 검색창 · 상세 패널 텍스트에 포커스가 있으면 그쪽 커서 이동을 그대로 둔다
            if (GUIUtility.keyboardControl != 0) return;
            if (selectedEntry == null || !selectedEntries.Contains(selectedEntry)) return;

            int next = HLogConsoleSelection.Step(filteredLogs, selectedEntry, e.keyCode == KeyCode.UpArrow ? -1 : 1);
            if (next < 0) return;
            OnRowClicked(filteredLogs[next], next, range: e.shift, toggle: false);
            ScrollRowIntoView(next);
            e.Use();
            Repaint();
        }

        private void ScrollRowIntoView(int index)
        {
            float top = index * LogRowHeight;
            if (top < logScroll.y) logScroll.y = top;
            else if (top + LogRowHeight > logScroll.y + logViewHeight) logScroll.y = top + LogRowHeight - logViewHeight;
        }

        private void CopySelection(bool withStack)
        {
            var entries = HLogConsoleSelection.InDisplayOrder(filteredLogs, selectedEntries);
            if (entries.Count == 0) return;
            EditorGUIUtility.systemCopyBuffer = HLogConsoleSelection.Format(entries, withStack);
        }

        private void ClearSelection()
        {
            selectedEntries.Clear();
            selectionAnchor = null;
            Repaint();
        }

        /// <param name="range">Shift</param>
        /// <param name="toggle">Ctrl(맥 Cmd) — EditorGUI.actionKey</param>
        private void OnRowClicked(HLogCore.LogEntry entry, int index, bool range, bool toggle)
        {
            // 줄을 누르면 검색창 등에서 포커스를 빼서 Ctrl/Cmd+C가 줄 복사로 가게 한다
            GUIUtility.keyboardControl = 0;

            // 줄을 고르면 맨 아래 따라가기를 멈춘다 (로그가 빠르게 들어와도 고른 줄이 화면에서 밀려나지 않게).
            // 다시 맨 아래로 스크롤하거나 Clear하면 이어서 따라간다
            isStickToBottom = false;
            isScrollToBottomPending = false;

            if (range && selectionAnchor != null)
            {
                // 기준 줄이 가려졌거나 밀려났으면 누른 줄을 새 기준으로 (다음 Shift+클릭부터 범위가 된다)
                if (!HLogConsoleSelection.SelectRange(filteredLogs, selectionAnchor, index, selectedEntries))
                    selectionAnchor = entry;
            }
            else if (toggle)
            {
                selectionAnchor = entry;
                // 뺀 줄은 상세 패널에 새로 띄우지 않는다
                if (selectedEntries.Remove(entry)) return;
                selectedEntries.Add(entry);
            }
            else
            {
                selectedEntries.Clear();
                selectedEntries.Add(entry);
                selectionAnchor = entry;
            }
            selectedEntry = entry;
        }

        private void ShowRowContextMenu(HLogCore.LogEntry entry)
        {
            // 선택 밖의 줄을 오른쪽 클릭하면 그 줄만 선택
            if (!selectedEntries.Contains(entry))
            {
                selectedEntries.Clear();
                selectedEntries.Add(entry);
                selectionAnchor = entry;
                selectedEntry = entry;
            }

            int count = selectedEntries.Count;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent($"선택 복사 ({count})"), false, () => CopySelection(withStack: false));
            menu.AddItem(new GUIContent($"선택 복사 - 스택 포함 ({count})"), false, () => CopySelection(withStack: true));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("선택 해제"), false, ClearSelection);
            menu.ShowAsContext();
            Repaint();
        }

        #endregion

        #region Toolbar Drawing

        private void DrawMainToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            if (GUILayout.Button("Clear", EditorStyles.toolbarButton, GUILayout.Width(45)))
            {
                HLogCore.Clear();
            }

            GUILayout.Space(6);

            // Tab Buttons
            bool isLogs = currentTab == ConsoleTab.Logs;
            bool isWatch = currentTab == ConsoleTab.Watch;

            if (GUILayout.Toggle(isLogs, "Logs", EditorStyles.toolbarButton, GUILayout.Width(50)) != isLogs)
            {
                currentTab = ConsoleTab.Logs;
            }

            int watchCount = HLogCore.WatchCount;
            int triggerCount = watchTriggers.Count;
            string watchLabel = triggerCount > 0 ? $"Watch [{watchCount} / Triggers: {triggerCount}]" : $"Watch [{watchCount}]";
            if (GUILayout.Toggle(isWatch, watchLabel, EditorStyles.toolbarButton, GUILayout.Width(140)) != isWatch)
            {
                currentTab = ConsoleTab.Watch;
            }

            GUILayout.Space(10);

            // Options
            bool newAutoScroll = GUILayout.Toggle(autoScroll, "Auto Scroll", EditorStyles.toolbarButton, GUILayout.Width(75));
            if (newAutoScroll && !autoScroll)
            {
                isStickToBottom = true;
                isScrollToBottomPending = true;
            }
            autoScroll = newAutoScroll;
            pauseOnError = GUILayout.Toggle(pauseOnError, "Pause on Error", EditorStyles.toolbarButton, GUILayout.Width(95));

            GUILayout.Space(6);

            // Log Enable Toggle (Runtime & Editor)
            bool prevLogEnable = HLogCore.IsLogEnabled;
            GUI.color = prevLogEnable ? new Color(0.4f, 0.9f, 0.5f) : new Color(1f, 0.45f, 0.45f);
            if (GUILayout.Button(prevLogEnable ? "Log: ON" : "Log: OFF", EditorStyles.toolbarButton, GUILayout.Width(66)))
            {
                HLogCore.IsLogEnabled = !prevLogEnable;
            }
            GUI.color = Color.white;

            // Scripting Define Symbol Toggle
            string condSymbol = LogChannelGeneratorSettings.ConditionalSymbol;
            // 대상(Standalone · Android · iOS + 활성 플랫폼) 모두 = ON, 하나도 없음 = OFF, 일부 = PART (누르면 모두 켬).
            // PlayerSettings 조회는 네이티브 호출 · 배열 할당이라 OnGUI마다 하지 않고, 창이 켜질 때 · 포커스 · 토글 뒤에만 다시 센다
            if (isSymbolStateDirty || symbolContent == null)
            {
                isSymbolStateDirty = false;
                RefreshSymbolState(condSymbol);
            }
            GUI.color = isSymbolDefined ? new Color(0.35f, 0.8f, 1f) : isSymbolPartial ? new Color(0.95f, 0.8f, 0.35f) : new Color(0.7f, 0.7f, 0.7f);
            if (GUILayout.Button(symbolContent, EditorStyles.toolbarButton, GUILayout.Width(105)))
            {
                SetScriptingDefineSymbol(condSymbol, !isSymbolDefined);
                isSymbolStateDirty = true;
            }
            GUI.color = Color.white;

            GUILayout.FlexibleSpace();

            // Log Count Stats & Level Toggles
            HLogCore.GetLogTypeCounts(out int infoCount, out int warnCount, out int errCount);

            EditorGUI.BeginChangeCheck();
            showInfo = GUILayout.Toggle(showInfo, $"Info: {infoCount}", EditorStyles.toolbarButton, GUILayout.Width(75));
            showWarning = GUILayout.Toggle(showWarning, $"Warn: {warnCount}", EditorStyles.toolbarButton, GUILayout.Width(75));
            showError = GUILayout.Toggle(showError, $"Error: {errCount}", EditorStyles.toolbarButton, GUILayout.Width(75));
            if (EditorGUI.EndChangeCheck())
            {
                isFilterDirty = true;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawSubToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            // Search Field: 입력이 멈추고 SearchDelay 뒤 거르고, Enter면 바로
            var evt = Event.current;
            if (evt.type == EventType.KeyDown && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                && GUI.GetNameOfFocusedControl() == SearchControlName)
            {
                searchApplyTime = -1;
                isFilterDirty = true;
                evt.Use();
                Repaint();
            }
            EditorGUI.BeginChangeCheck();
            GUI.SetNextControlName(SearchControlName);
            searchQuery = EditorGUILayout.TextField(searchQuery, EditorStyles.toolbarSearchField, GUILayout.Width(220));
            if (EditorGUI.EndChangeCheck())
            {
                searchApplyTime = EditorApplication.timeSinceStartup + SearchDelay;
            }

            if (!string.IsNullOrEmpty(searchQuery))
            {
                if (GUILayout.Button(GUIContent.none, "ToolbarSearchCancelButton"))
                {
                    searchQuery = string.Empty;
                    GUIUtility.keyboardControl = 0;
                    searchApplyTime = -1;
                    isFilterDirty = true;
                }
            }

            GUILayout.Space(8);

            // Channel Filter (드롭다운: 검색 · All/None · 체크 목록 · Only)
            // 태그 목록은 태그가 바뀔 때만 다시 만든다 (OnGUI마다 코어 목록을 복사하지 않도록)
            bool hasUntaggedLogs = HLogCore.HasUntaggedLogs;
            if (isTagBarDirty || hasUntaggedLogs != tagBarHasUntagged)
            {
                isTagBarDirty = false;
                tagBarHasUntagged = hasUntaggedLogs;
                tagBarTags.Clear();
                tagBarTags.AddRange(HLogCore.KnownTags);
                if (hasUntaggedLogs && !tagBarTags.Contains(UntaggedTag))
                {
                    tagBarTags.Add(UntaggedTag);
                }
            }

            int visibleTagCount = 0;
            for (int i = 0; i < tagBarTags.Count; i++)
            {
                if (!hiddenTags.Contains(tagBarTags[i])) visibleTagCount++;
            }
            bool isChannelFiltered = visibleTagCount < tagBarTags.Count;
            string channelLabel = isChannelFiltered ? $"Channels ({visibleTagCount}/{tagBarTags.Count})" : "Channels: All";
            GUI.color = isChannelFiltered ? new Color(0.35f, 0.95f, 0.6f) : Color.white;
            if (EditorGUILayout.DropdownButton(new GUIContent(channelLabel), FocusType.Passive, EditorStyles.toolbarDropDown, GUILayout.Width(130)))
            {
                PopupWindow.Show(GUILayoutUtility.GetLastRect(), new HLogChannelFilterPopup(tagBarTags, hiddenTags, logList.CountByTag(), OnChannelFilterChanged));
            }
            GUI.color = Color.white;

            if (GUILayout.Button(new GUIContent("+ Channel", "Log Channel Generator 창을 엽니다 (채널 추가 · 수정)"), EditorStyles.toolbarButton, GUILayout.Width(70)))
            {
                LogChannelGeneratorWindow.OpenWindow();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void OnChannelFilterChanged()
        {
            SaveHiddenTags();
            isFilterDirty = true;
            Repaint();
        }

        // 태그에 줄바꿈 등 어떤 글자든 들어올 수 있어("#A\nB# …") 구분자 대신 JSON으로 저장한다
        [Serializable]
        private class HiddenTagsData
        {
            public List<string> tags = new List<string>();
        }

        private void LoadHiddenTags()
        {
            hiddenTags.Clear();
            string saved = EditorPrefs.GetString(PrefsHiddenTagsKey, string.Empty);
            if (saved.Length == 0) return;
            try
            {
                var data = JsonUtility.FromJson<HiddenTagsData>(saved);
                if (data != null && data.tags != null) hiddenTags.UnionWith(data.tags);
            }
            catch (ArgumentException)
            {
                // 형식이 깨진 저장 값은 버린다 (모두 보이는 상태로 시작)
            }
        }

        private void SaveHiddenTags()
        {
            var data = new HiddenTagsData();
            data.tags.AddRange(hiddenTags);
            EditorPrefs.SetString(PrefsHiddenTagsKey, JsonUtility.ToJson(data));
        }

        #endregion

        #region Logs View Drawing

        private void DrawLogsView()
        {
            float listHeight = position.height - detailPanelHeight - 48f;

            // 스크롤 뷰가 이벤트를 소비하기 전에 사용자 입력(휠, 스크롤바 드래그)인지 기록
            var eventType = Event.current.type;
            bool isUserScrollEvent = eventType == EventType.ScrollWheel || eventType == EventType.MouseDrag ||
                                     eventType == EventType.MouseDown || eventType == EventType.MouseUp ||
                                     eventType == EventType.KeyDown;
            float prevScrollY = logScroll.y;

            float viewHeight = Mathf.Max(listHeight, 80f);
            logScroll = EditorGUILayout.BeginScrollView(logScroll, GUILayout.Height(viewHeight));

            // 전체 높이만 한 번에 잡고 보이는 행만 그린다 (최대 Max Log Count 행을 이벤트마다 그리지 않도록)
            Rect contentRect = GUILayoutUtility.GetRect(0f, filteredLogs.Count * LogRowHeight, GUILayout.ExpandWidth(true));
            int firstVisible = Mathf.Max(0, Mathf.FloorToInt((logScroll.y - contentRect.y) / LogRowHeight));
            int lastVisible = Mathf.Min(filteredLogs.Count - 1, Mathf.CeilToInt((logScroll.y - contentRect.y + viewHeight) / LogRowHeight));
            if (eventType == EventType.Layout) lastVisible = -1;   // 레이아웃 이벤트는 그릴 것이 없다

            var rowStyle = LogRowStyle;
            for (int i = firstVisible; i <= lastVisible; i++)
            {
                // 그리는 중에 목록이 줄어도(위 대기 처리를 거치지 않은 경로) 넘어가지 않게
                if (i >= filteredLogs.Count) break;
                var entry = filteredLogs[i];
                bool isSelected = selectedEntries.Contains(entry);

                var bgRect = new Rect(contentRect.x, contentRect.y + i * LogRowHeight, contentRect.width, LogRowHeight);

                // Alternating / Selected Background
                if (isSelected)
                {
                    EditorGUI.DrawRect(bgRect, new Color(0.24f, 0.38f, 0.58f, 0.5f));
                }
                else if (i % 2 == 1)
                {
                    EditorGUI.DrawRect(bgRect, new Color(0f, 0f, 0f, 0.08f));
                }

                // Click Selection & Double Click Open (컴파일 에러 및 일반 로그 모두 지원)
                if (Event.current.type == EventType.ContextClick && bgRect.Contains(Event.current.mousePosition))
                {
                    ShowRowContextMenu(entry);
                    Event.current.Use();
                }
                else if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && bgRect.Contains(Event.current.mousePosition))
                {
                    OnRowClicked(entry, i, Event.current.shift, EditorGUI.actionKey);
                    if (Event.current.clickCount == 2)
                    {
                        OpenTopStackLocation(entry);
                        Event.current.Use();
                    }
                    else
                    {
                        Repaint();
                    }
                }

                // Row Content Layout
                float x = bgRect.x + 4;
                float y = bgRect.y + 2;

                // 1. Time Label
                GUI.color = new Color(0.55f, 0.7f, 0.9f);
                GUI.Label(new Rect(x, y, 55, 18), entry.TimeString, EditorStyles.miniLabel);
                x += 58;

                // 2. Type Badge
                DrawLogTypeBadge(new Rect(x, y + 1, 44, 16), entry.LogType);
                x += 48;

                // 3. Channel Tag Badge
                if (!string.IsNullOrEmpty(entry.Tag))
                {
                    GUI.color = new Color(0.45f, 0.65f, 0.85f);
                    GUI.Label(new Rect(x, y, 65, 18), $"[{entry.Tag}]", EditorStyles.boldLabel);
                    x += 70;
                }

                // 4. Message Text (보이는 행만 한 줄로 바꾼다)
                GUI.color = GetLogColor(entry.LogType);
                string singleLineMsg = entry.Message.IndexOf('\n') >= 0 ? entry.Message.Replace('\n', ' ') : entry.Message;
                GUI.Label(new Rect(x, y, bgRect.width - x + bgRect.x, 18), singleLineMsg, rowStyle);
                GUI.color = Color.white;
            }

            if (eventType == EventType.Repaint)
            {
                logContentHeight = contentRect.yMax;

                if (autoScroll && isScrollToBottomPending)
                {
                    logScroll.y = float.MaxValue;
                    isScrollToBottomPending = false;
                }
            }

            EditorGUILayout.EndScrollView();

            if (eventType == EventType.Repaint)
            {
                logViewHeight = GUILayoutUtility.GetLastRect().height;
            }

            // 사용자가 위로 올리면 따라가기를 멈추고, 다시 맨 아래로 내리면 재개
            if (isUserScrollEvent && !Mathf.Approximately(prevScrollY, logScroll.y))
            {
                isStickToBottom = IsLogScrollAtBottom();
            }
        }

        private const float LogRowHeight = 22f;
        [System.NonSerialized] private GUIStyle logRowStyle;

        // EditorStyles는 OnGUI 안에서만 쓸 수 있어 처음 그릴 때 만든다 (행마다 new GUIStyle 하지 않도록)
        private GUIStyle LogRowStyle => logRowStyle ??= new GUIStyle(EditorStyles.label)
        {
            fixedHeight = LogRowHeight,
            fontSize = 11,
            alignment = TextAnchor.MiddleLeft
        };

        private bool IsLogScrollAtBottom()
        {
            float maxScroll = logContentHeight - logViewHeight;
            return maxScroll <= 0f || logScroll.y >= maxScroll - BottomTolerance;
        }

        private void DrawLogTypeBadge(Rect rect, LogType type)
        {
            Color badgeColor;
            string text;

            switch (type)
            {
                case LogType.Warning:
                    badgeColor = new Color(0.9f, 0.65f, 0.15f);
                    text = "WARN";
                    break;
                case LogType.Error:
                case LogType.Assert:
                case LogType.Exception:
                    badgeColor = new Color(0.9f, 0.3f, 0.3f);
                    text = "ERR";
                    break;
                default:
                    badgeColor = new Color(0.35f, 0.65f, 0.95f);
                    text = "INFO";
                    break;
            }

            EditorGUI.DrawRect(rect, badgeColor * 0.25f);
            var style = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = badgeColor }
            };
            GUI.Label(rect, text, style);
        }

        private Color GetLogColor(LogType type)
        {
            switch (type)
            {
                case LogType.Warning: return new Color(1f, 0.85f, 0.45f);
                case LogType.Error:
                case LogType.Exception: return new Color(1f, 0.5f, 0.5f);
                default: return new Color(0.9f, 0.92f, 0.95f);
            }
        }

        #endregion

        #region Detail Panel & Splitter

        private void DrawDetailSplitter()
        {
            var splitterRect = EditorGUILayout.GetControlRect(false, 4);
            EditorGUI.DrawRect(splitterRect, new Color(0.18f, 0.2f, 0.24f));
            EditorGUIUtility.AddCursorRect(splitterRect, MouseCursor.ResizeVertical);

            if (Event.current.type == EventType.MouseDown && splitterRect.Contains(Event.current.mousePosition))
            {
                isResizingDetail = true;
            }
            if (isResizingDetail)
            {
                if (Event.current.type == EventType.MouseDrag)
                {
                    detailPanelHeight -= Event.current.delta.y;
                    detailPanelHeight = Mathf.Clamp(detailPanelHeight, 80f, position.height - 120f);
                    Repaint();
                }
                else if (Event.current.type == EventType.MouseUp)
                {
                    isResizingDetail = false;
                }
            }
        }

        private void DrawDetailPanel()
        {
            detailScroll = EditorGUILayout.BeginScrollView(detailScroll, GUILayout.Height(detailPanelHeight));

            if (selectedEntry != null)
            {
                bool hasMessageLoc = TryExtractSourceLocation(selectedEntry.RawMessage, out string msgPath, out int msgLine)
                                  || TryExtractSourceLocation(selectedEntry.Message, out msgPath, out msgLine);

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"[{selectedEntry.LogType}] {selectedEntry.TimeString}", EditorStyles.boldLabel);

                if (hasMessageLoc)
                {
                    string btnLabel = $"Open ({Path.GetFileName(msgPath)}:{msgLine})";
                    if (GUILayout.Button(btnLabel, EditorStyles.miniButton, GUILayout.Width(160)))
                    {
                        OpenSourceFileAtLine(msgPath, msgLine);
                    }
                }

                if (GUILayout.Button("Copy All", EditorStyles.miniButton, GUILayout.Width(70)))
                {
                    string fullText = $"{selectedEntry.Message}\n\n{selectedEntry.StackTrace}";
                    EditorGUIUtility.systemCopyBuffer = fullText;
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.SelectableLabel(selectedEntry.Message, EditorStyles.wordWrappedLabel);

                GUILayout.Space(6);

                if (hasMessageLoc)
                {
                    EditorGUILayout.LabelField("--- Compiler / Message Source Location ---", EditorStyles.miniBoldLabel);

                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("Open", EditorStyles.miniButton, GUILayout.Width(45)))
                    {
                        OpenSourceFileAtLine(msgPath, msgLine);
                    }

                    var locRect = EditorGUILayout.GetControlRect(false, 18, GUILayout.ExpandWidth(true));
                    if (Event.current.type == EventType.MouseDown && Event.current.clickCount == 2 && locRect.Contains(Event.current.mousePosition))
                    {
                        OpenSourceFileAtLine(msgPath, msgLine);
                        Event.current.Use();
                    }
                    GUI.Label(locRect, $"{msgPath} : Line {msgLine}", EditorStyles.boldLabel);

                    EditorGUILayout.EndHorizontal();
                    GUILayout.Space(4);
                }

                EditorGUILayout.LabelField("--- Stack Trace (Double-click or click Open to jump to IDE) ---", EditorStyles.miniBoldLabel);

                string stack = string.IsNullOrEmpty(selectedEntry.StackTrace) ? string.Empty : selectedEntry.StackTrace;
                string cleanedStack = HLogCore.FilterStackTrace(stack);
                if (string.IsNullOrEmpty(cleanedStack))
                {
                    cleanedStack = stack;
                }

                if (string.IsNullOrEmpty(cleanedStack))
                {
                    if (hasMessageLoc)
                    {
                        EditorGUILayout.LabelField("(Compiler error location detected above)", EditorStyles.miniLabel);
                    }
                    else
                    {
                        EditorGUILayout.LabelField("(No stack trace available for this entry)", EditorStyles.miniLabel);
                    }
                }
                else
                {
                    var lines = cleanedStack.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

                    foreach (var line in lines)
                    {
                        bool hasLocation = TryExtractSourceLocation(line, out string filePath, out int lineNum);

                        EditorGUILayout.BeginHorizontal();

                        if (hasLocation)
                        {
                            if (GUILayout.Button("Open", EditorStyles.miniButton, GUILayout.Width(45)))
                            {
                                OpenSourceFileAtLine(filePath, lineNum);
                            }
                        }
                        else
                        {
                            GUILayout.Space(49);
                        }

                        var lineRect = EditorGUILayout.GetControlRect(false, 18, GUILayout.ExpandWidth(true));
                        if (hasLocation && Event.current.type == EventType.MouseDown && Event.current.clickCount == 2 && lineRect.Contains(Event.current.mousePosition))
                        {
                            OpenSourceFileAtLine(filePath, lineNum);
                            Event.current.Use();
                        }

                        GUI.Label(lineRect, line, EditorStyles.miniLabel);

                        EditorGUILayout.EndHorizontal();
                    }
                }
            }
            else
            {
                EditorGUILayout.LabelField("Select a log entry to view details and stack trace.", EditorStyles.miniLabel);
            }

            EditorGUILayout.EndScrollView();
        }

        private static bool TryExtractSourceLocation(string text, out string filePath, out int lineNumber)
        {
            filePath = null;
            lineNumber = 0;
            if (string.IsNullOrEmpty(text)) return false;

            var mCompile = PatternCompileError.Match(text);
            if (mCompile.Success)
            {
                filePath = mCompile.Groups[1].Value.Trim(' ', '(', ')', '"');
                if (int.TryParse(mCompile.Groups[2].Value, out lineNumber)) return true;
            }

            var mAt = PatternAt.Match(text);
            if (mAt.Success)
            {
                filePath = mAt.Groups[1].Value.Trim(' ', '(', ')', '"');
                if (int.TryParse(mAt.Groups[2].Value, out lineNumber)) return true;
            }

            var mInLine = PatternInLine.Match(text);
            if (mInLine.Success)
            {
                filePath = mInLine.Groups[1].Value.Trim(' ', '(', ')', '"');
                if (int.TryParse(mInLine.Groups[2].Value, out lineNumber)) return true;
            }

            var mColon = PatternFileColon.Match(text);
            if (mColon.Success)
            {
                filePath = mColon.Groups[1].Value.Trim(' ', '(', ')', '"');
                if (int.TryParse(mColon.Groups[2].Value, out lineNumber)) return true;
            }

            return false;
        }

        private static void OpenTopStackLocation(HLogCore.LogEntry entry)
        {
            if (entry == null) return;

            if (TryExtractSourceLocation(entry.RawMessage, out string msgPath, out int msgLine))
            {
                OpenSourceFileAtLine(msgPath, msgLine);
                return;
            }
            if (TryExtractSourceLocation(entry.Message, out msgPath, out msgLine))
            {
                OpenSourceFileAtLine(msgPath, msgLine);
                return;
            }

            if (!string.IsNullOrEmpty(entry.StackTrace))
            {
                string cleaned = HLogCore.FilterStackTrace(entry.StackTrace);
                if (string.IsNullOrEmpty(cleaned)) cleaned = entry.StackTrace;

                var lines = cleaned.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    if (TryExtractSourceLocation(line, out string filePath, out int lineNum))
                    {
                        OpenSourceFileAtLine(filePath, lineNum);
                        return;
                    }
                }
            }
        }

        private static void OpenSourceFileAtLine(string path, int line)
        {
            if (string.IsNullOrEmpty(path)) return;

            path = path.Trim(' ', '(', ')', '"');
            string normalized = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            if (File.Exists(normalized))
            {
                UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(normalized, line);
                return;
            }

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (!string.IsNullOrEmpty(projectRoot))
            {
                string fromRoot = Path.Combine(projectRoot, normalized);
                if (File.Exists(fromRoot))
                {
                    UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(fromRoot, line);
                    return;
                }
            }

            string fromAssets = Path.Combine(Application.dataPath, normalized);
            if (File.Exists(fromAssets))
            {
                UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(fromAssets, line);
                return;
            }

            try
            {
                string full = Path.GetFullPath(normalized);
                if (File.Exists(full))
                {
                    UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(full, line);
                    return;
                }
            }
            catch
            {
                // ignored
            }

            Debug.LogWarning($"[HLog] Unable to locate source file at: {path} (line {line})");
        }

        #endregion

        #region Watch View Drawing

        private void DrawWatchView()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            bool isValues = watchSubTab == 0;
            bool isTriggers = watchSubTab == 1;

            if (GUILayout.Toggle(isValues, "Watch Values", EditorStyles.toolbarButton, GUILayout.Width(100)) != isValues)
            {
                watchSubTab = 0;
            }

            int hitCount = 0;
            for (int i = 0; i < watchTriggers.Count; i++)
            {
                if (watchTriggers[i].hasTriggered) hitCount++;
            }
            string trLabel = hitCount > 0 ? $"Condition Triggers [{watchTriggers.Count}] ({hitCount} Hit)" : $"Condition Triggers [{watchTriggers.Count}]";
            if (GUILayout.Toggle(isTriggers, trLabel, EditorStyles.toolbarButton, GUILayout.Width(170)) != isTriggers)
            {
                watchSubTab = 1;
            }

            GUILayout.FlexibleSpace();

            if (watchSubTab == 1)
            {
                if (GUILayout.Button("+ Add Trigger", EditorStyles.toolbarButton, GUILayout.Width(90)))
                {
                    watchTriggers.Add(new WatchTrigger());
                    SaveWatchTriggers();
                }
                if (GUILayout.Button("Reset Hits", EditorStyles.toolbarButton, GUILayout.Width(75)))
                {
                    for (int i = 0; i < watchTriggers.Count; i++)
                    {
                        watchTriggers[i].hasTriggered = false;
                    }
                    SaveWatchTriggers();
                }
                if (GUILayout.Button("Open Reports Folder", EditorStyles.toolbarButton, GUILayout.Width(130)))
                {
                    OpenReportsFolder();
                }
            }

            EditorGUILayout.EndHorizontal();

            if (watchSubTab == 0)
            {
                DrawWatchValuesSubView();
            }
            else
            {
                DrawWatchTriggersSubView();
            }
        }

        private static void OpenReportsFolder()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string reportsDir = Path.Combine(projectRoot, "Reports");
            if (!Directory.Exists(reportsDir))
            {
                Directory.CreateDirectory(reportsDir);
            }
            EditorUtility.RevealInFinder(reportsDir);
        }

        private void DrawWatchValuesSubView()
        {
            if (isWatchesDirty || cachedWatches == null)
            {
                cachedWatches = HLogCore.Watches;
                isWatchesDirty = false;
            }
            var map = cachedWatches;

            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Watch Key", EditorStyles.boldLabel, GUILayout.Width(220));
            EditorGUILayout.LabelField("Current Value", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Updated Time", EditorStyles.boldLabel, GUILayout.Width(90));
            EditorGUILayout.LabelField("Action", EditorStyles.boldLabel, GUILayout.Width(70));
            EditorGUILayout.EndHorizontal();

            watchScroll = EditorGUILayout.BeginScrollView(watchScroll);

            if (map.Count == 0)
            {
                EditorGUILayout.HelpBox("No variables currently being watched.\nCall HLog.Common.Watch(\"Key\", () => value, this) once (e.g. in Start).", MessageType.Info);
            }

            int index = 0;
            foreach (var kvp in map)
            {
                var entry = kvp.Value;
                var rowRect = EditorGUILayout.GetControlRect(false, 22);

                if (index % 2 == 1)
                {
                    EditorGUI.DrawRect(rowRect, new Color(0f, 0f, 0f, 0.08f));
                }

                float x = rowRect.x + 6;
                float y = rowRect.y + 2;

                // 1. Key
                GUI.color = new Color(0.45f, 0.75f, 1f);
                GUI.Label(new Rect(x, y, 210, 18), entry.Key, EditorStyles.boldLabel);
                x += 220;

                // 2. Value (null 또는 발동한 조건은 붉은색 강조)
                bool isNull = string.Equals(entry.Value, "null", StringComparison.OrdinalIgnoreCase);
                bool isCondition = IsConditionValue(entry.Value);
                if (isCondition && entry.Value.IndexOf(" · Hit ", StringComparison.Ordinal) >= 0)
                {
                    GUI.color = new Color(1f, 0.45f, 0.45f);
                    GUI.Label(new Rect(x, y, rowRect.width - x - 170 + rowRect.x, 18), entry.Value, EditorStyles.boldLabel);
                }
                else if (isNull)
                {
                    GUI.color = new Color(1f, 0.45f, 0.45f);
                    GUI.Label(new Rect(x, y, rowRect.width - x - 170 + rowRect.x, 18), "null", EditorStyles.boldLabel);
                }
                else
                {
                    GUI.color = new Color(0.35f, 0.9f, 0.55f);
                    GUI.Label(new Rect(x, y, rowRect.width - x - 170 + rowRect.x, 18), entry.Value, EditorStyles.label);
                }

                // 3. Time
                GUI.color = new Color(0.6f, 0.65f, 0.75f);
                GUI.Label(new Rect(rowRect.width - 165 + rowRect.x, y, 80, 18), entry.Timestamp.ToString("HH:mm:ss"), EditorStyles.miniLabel);

                // 4. Trigger Quick Add (코드 조건은 이미 조건이 있으므로 대신 Reset: 발동한 조건을 다시 대기)
                GUI.color = Color.white;
                if (isCondition)
                {
                    if (GUI.Button(new Rect(rowRect.width - 75 + rowRect.x, y, 68, 18), "Reset", EditorStyles.miniButton))
                    {
                        HLogCore.ResetCondition(entry.Key);
                    }
                }
                else if (GUI.Button(new Rect(rowRect.width - 75 + rowRect.x, y, 68, 18), "+ Trigger", EditorStyles.miniButton))
                {
                    watchTriggers.Add(new WatchTrigger(entry.Key));
                    SaveWatchTriggers();
                    watchSubTab = 1;
                }

                index++;
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>코드에서 등록한 조건(BreakWhen / ReportWhen)의 Watch 값인지 ("[Break] …" / "[Report] …")</summary>
        private static bool IsConditionValue(string value)
        {
            return value != null && (value.StartsWith("[Break] ", StringComparison.Ordinal) || value.StartsWith("[Report] ", StringComparison.Ordinal));
        }

        private void DrawWatchTriggersSubView()
        {
            EditorGUILayout.HelpBox("특정 Watch 변수 값이 조건식에 도달하면 자동으로 에러 로그를 출력하고 유니티 에디터를 일시정지(Pause)합니다.\n'Report' 체크 시 프로젝트 루트의 'Reports/' 폴더에 전체 Watch 변수 스냅샷 텍스트 파일이 자동 생성됩니다.", MessageType.Info);

            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            EditorGUILayout.LabelField("On", EditorStyles.boldLabel, GUILayout.Width(25));
            EditorGUILayout.LabelField("Watch Key", EditorStyles.boldLabel, GUILayout.Width(150));
            EditorGUILayout.LabelField("Op", EditorStyles.boldLabel, GUILayout.Width(80));
            EditorGUILayout.LabelField("Threshold Value", EditorStyles.boldLabel, GUILayout.Width(95));
            EditorGUILayout.LabelField("Pause", EditorStyles.boldLabel, GUILayout.Width(45));
            EditorGUILayout.LabelField("Report", EditorStyles.boldLabel, GUILayout.Width(50));
            EditorGUILayout.LabelField("Once", EditorStyles.boldLabel, GUILayout.Width(45));
            EditorGUILayout.LabelField("Status", EditorStyles.boldLabel, GUILayout.Width(75));
            EditorGUILayout.LabelField("", GUILayout.Width(25));
            EditorGUILayout.EndHorizontal();

            watchScroll = EditorGUILayout.BeginScrollView(watchScroll);

            if (watchTriggers.Count == 0)
            {
                EditorGUILayout.HelpBox("등록된 조건 트리거가 없습니다. 상단 [+ Add Trigger] 또는 Watch Values 탭의 [+ Trigger]를 클릭하세요.", MessageType.None);
            }

            for (int i = 0; i < watchTriggers.Count; i++)
            {
                var tr = watchTriggers[i];
                var rowRect = EditorGUILayout.GetControlRect(false, 24);

                if (i % 2 == 1)
                {
                    EditorGUI.DrawRect(rowRect, new Color(0f, 0f, 0f, 0.08f));
                }

                float x = rowRect.x + 4;
                float y = rowRect.y + 3;

                EditorGUI.BeginChangeCheck();

                // 1. Enable Toggle
                tr.enabled = EditorGUI.Toggle(new Rect(x, y, 20, 18), tr.enabled);
                x += 25;

                // 2. Watch Key
                tr.watchKey = EditorGUI.TextField(new Rect(x, y, 145, 18), tr.watchKey);
                x += 150;

                // 3. Operator
                tr.op = (TriggerOp)EditorGUI.EnumPopup(new Rect(x, y, 75, 18), tr.op);
                x += 80;

                // 4. Target Value (IsNull, IsNotNull은 자동 처리)
                bool isNullOp = tr.op == TriggerOp.IsNull || tr.op == TriggerOp.IsNotNull;
                if (isNullOp)
                {
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUI.TextField(new Rect(x, y, 90, 18), "(null check)");
                    }
                }
                else
                {
                    tr.targetValue = EditorGUI.TextField(new Rect(x, y, 90, 18), tr.targetValue);
                }
                x += 95;

                // 5. Pause Editor Toggle
                tr.pauseEditor = EditorGUI.Toggle(new Rect(x + 10, y, 20, 18), tr.pauseEditor);
                x += 45;

                // 6. Report Export Toggle
                tr.exportReport = EditorGUI.Toggle(new Rect(x + 12, y, 20, 18), tr.exportReport);
                x += 50;

                // 7. Trigger Once Toggle
                tr.triggerOnce = EditorGUI.Toggle(new Rect(x + 10, y, 20, 18), tr.triggerOnce);
                x += 45;

                // 8. Status Badge & Reset
                if (tr.hasTriggered)
                {
                    GUI.color = new Color(1f, 0.35f, 0.35f);
                    if (GUI.Button(new Rect(x, y, 70, 18), "Hit (Reset)", EditorStyles.miniButton))
                    {
                        tr.hasTriggered = false;
                    }
                    GUI.color = Color.white;
                }
                else
                {
                    GUI.color = tr.enabled ? new Color(0.4f, 0.85f, 0.5f) : new Color(0.6f, 0.6f, 0.6f);
                    GUI.Label(new Rect(x, y, 70, 18), tr.enabled ? "Waiting" : "Disabled", EditorStyles.miniLabel);
                    GUI.color = Color.white;
                }
                x += 75;

                // 9. Delete Button
                if (GUI.Button(new Rect(x, y, 22, 18), "X", EditorStyles.miniButton))
                {
                    watchTriggers.RemoveAt(i);
                    SaveWatchTriggers();
                    GUIUtility.ExitGUI();
                }

                if (EditorGUI.EndChangeCheck())
                {
                    SaveWatchTriggers();
                }
            }

            EditorGUILayout.EndScrollView();
        }

        #endregion
    }
}
#endif

