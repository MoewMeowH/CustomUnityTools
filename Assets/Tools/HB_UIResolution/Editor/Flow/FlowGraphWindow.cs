using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HB.UIResolution.Flow;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>
    /// 플로우 파일(*.qaflow)을 노드로 보고 고치는 창. Play 중에 누른 것을 기록하고, 그 자리에서 재생해 결과를 노드에 보인다.
    /// 파일은 글 그대로라 메모장 · CLI에서 같이 써도 된다. 재생은 CLI와 같은 <see cref="FlowSession"/>으로 한다.
    /// </summary>
    internal sealed class FlowGraphWindow : EditorWindow
    {
        private const int k_ThumbnailSide = 300;
        private const int k_ThumbnailCount = 200;
        private const double k_DiskCheckSeconds = 1;

        [SerializeField] private FlowGraphState m_State;
        /// <summary>전체 경로. 아직 저장하지 않은 새 플로우면 빈 글.</summary>
        [SerializeField] private string m_File = string.Empty;
        /// <summary>마지막으로 읽거나 저장한 파일의 글.</summary>
        [SerializeField] private string m_DiskText = string.Empty;
        [SerializeField] private string m_Size = string.Empty;
        // 마지막 재생 결과. 결과를 낸 글과 지금 글이 같을 때만 노드에 보인다.
        [SerializeField] private FlowReport m_Report;
        [SerializeField] private string m_ReportText = string.Empty;
        [SerializeField] private string m_ReportFolder = string.Empty;

        private FlowDocument m_Document;
        private FlowSession m_Session;
        // Unity는 스크립트를 다시 로드할 때 private 필드도 되살린다 (null 문자열은 ""로).
        [NonSerialized] private bool m_WasRunning;
        private int m_RevealedLine;
        private FlowRecorder m_Recorder;
        private FlowCommand m_PickCommand;
        // 마지막에 기록한 스크롤 줄. 이어서 끌면 새 줄을 넣지 않고 이 줄을 고친다.
        [NonSerialized] private int m_ScrollIndex;
        [NonSerialized] private string m_ScrollLine;
        private ThumbnailCache m_Thumbnails;
        private DateTime m_DiskStamp;
        private double m_NextDiskCheck;
        /// <summary>창에도 파일에도 새로 바뀐 것이 있을 때 파일의 글. 아니면 null.</summary>
        [NonSerialized] private string m_ConflictText;

        private FlowGraphView m_Graph;
        private Label m_FileLabel;
        private FloatField m_Timeout;
        private ToolbarToggle m_Record;
        private readonly List<ToolbarToggle> m_Picks = new List<ToolbarToggle>();
        private ToolbarButton m_Play;
        private ToolbarButton m_Stop;
        private ToolbarButton m_Results;
        private Label m_Notice;
        private VisualElement m_Conflict;

        private bool IsReportShown => m_ReportFolder.Length > 0 && m_ReportText == m_State.text;

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

        [MenuItem("Tools/HB/UI Flow")]
        private static void OpenMenu() => GetWindow<FlowGraphWindow>("UI Flow");

        private void OnEnable()
        {
            saveChangesMessage = "저장하지 않은 플로우가 있다. 저장할까?";
            m_Thumbnails = new ThumbnailCache(k_ThumbnailSide, k_ThumbnailCount);
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            FlowRecorder.Close(); // 고르느라 막은 게임 입력이 남지 않게
            m_Thumbnails.Dispose();
        }

        private void OnDestroy()
        {
            if (m_State != null)
                DestroyImmediate(m_State);
        }

        // ───────────── 화면 ─────────────

        private void CreateGUI()
        {
            var file = new Toolbar();
            file.Add(Button("new", "새로", NewFile));
            file.Add(Button("open", "열기", OpenFile));
            file.Add(Button("save", "저장", () => Save()));
            m_FileLabel = new Label { name = "file" };
            m_FileLabel.style.flexGrow = 1f;
            m_FileLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            m_FileLabel.style.overflow = Overflow.Hidden;
            m_FileLabel.style.paddingLeft = 6f;
            file.Add(m_FileLabel);
            var size = new TextField("크기") { name = "size", value = m_Size, tooltip = "재생하는 동안의 Game 뷰 크기 (예: 1080x2340). 비우면 지금 크기 그대로." };
            size.labelElement.style.minWidth = 30f;
            size.style.width = 140f;
            size.textEdition.placeholder = "지금 크기";
            size.RegisterValueChangedCallback(e => m_Size = e.newValue);
            file.Add(size);
            m_Timeout = new FloatField("한 줄 제한(초)") { name = "timeout", isDelayed = true, tooltip = "한 줄이 이 시간 안에 되지 않으면 실패. 파일에는 timeout 줄로 적힌다." };
            m_Timeout.labelElement.style.minWidth = 80f;
            m_Timeout.style.width = 130f;
            m_Timeout.RegisterValueChangedCallback(e => Change("플로우 제한 시간", m_Document.SetTimeout(Mathf.Max(0.1f, e.newValue))));
            file.Add(m_Timeout);
            rootVisualElement.Add(file);

            var run = new Toolbar();
            m_Record = Toggle("record", "● 기록", "Play 중에 게임에서 누른 버튼과, 끌거나 휠로 움직인 목록을 적는다.", SetRecording);
            run.Add(m_Record);
            run.Add(new ToolbarSpacer());
            run.Add(Button("add-shot", "+찍기", AddShot, "화면을 찍는 줄을 넣는다. 지금 찍지는 않는다."));
            m_Picks.Clear();
            AddPick(run, FlowCommand.Text, "+글자 확인", "게임에서 글자를 누르면 그 글자인지 확인하는 줄을 넣는다.");
            AddPick(run, FlowCommand.Wait, "+기다리기", "게임에서 누른 것이 보일 때까지 기다리는 줄을 넣는다.");
            AddPick(run, FlowCommand.Gone, "+사라짐", "게임에서 누른 것이 사라질 때까지 기다리는 줄을 넣는다.");
            run.Add(new ToolbarSpacer { flex = true });
            m_Play = Button("play", "▶ 재생", Play, "저장하고 처음부터 돌린다. Play 중에만.");
            run.Add(m_Play);
            m_Stop = Button("stop", "■ 멈춤", () => FlowSession.Current?.Stop("창에서 멈췄다"));
            run.Add(m_Stop);
            m_Results = Button("results", "결과 폴더", () => EditorUtility.RevealInFinder(Path.Combine(m_ReportFolder, "result.json")));
            run.Add(m_Results);
            rootVisualElement.Add(run);

            m_Notice = new Label { name = "notice", enableRichText = false };
            m_Notice.style.whiteSpace = WhiteSpace.Normal;
            m_Notice.style.paddingLeft = m_Notice.style.paddingRight = 6f;
            m_Notice.style.paddingTop = m_Notice.style.paddingBottom = 4f;
            m_Notice.style.color = new Color(1f, 0.82f, 0.4f);
            m_Notice.style.backgroundColor = new Color(0f, 0f, 0f, 0.25f);
            rootVisualElement.Add(m_Notice);

            m_Conflict = new Toolbar { name = "conflict" };
            m_Conflict.Add(new Label("밖에서 파일이 바뀌었는데 창에도 저장 안 한 것이 있다. 어느 쪽을 쓸까?") { style = { unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 6f } });
            m_Conflict.Add(Button("use-file", "파일 것으로", () => ResolveConflict(true)));
            m_Conflict.Add(Button("keep-window", "창 것 유지", () => ResolveConflict(false)));
            rootVisualElement.Add(m_Conflict);

            m_Graph = new FlowGraphView { name = "graph" };
            m_Graph.style.flexGrow = 1f;
            m_Graph.Edited += (index, line) => Change("플로우 줄 고치기", m_Document.Replace(index, line));
            m_Graph.Moved += MoveSteps;
            m_Graph.Deleted += DeleteSteps;
            rootVisualElement.Add(m_Graph);
            rootVisualElement.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Escape && m_Recorder != null && m_Recorder.IsPicking)
                    CancelPick();
            }, TrickleDown.TrickleDown);

            Notify(null);
            if (m_State == null)
            {
                m_State = CreateInstance<FlowGraphState>();
                m_State.hideFlags = HideFlags.HideAndDontSave;
                // 에디터를 다시 켜서 창만 되살아난 경우.
                if (m_File.Length > 0)
                    Load(m_File);
            }
            Refresh();
            Undo.undoRedoPerformed += OnUndoRedo;
            if (IsReportShown)
                Notify(Summary());
        }

        private static ToolbarButton Button(string name, string text, Action clicked, string tooltip = null) =>
            new ToolbarButton(clicked) { name = name, text = text, tooltip = tooltip };

        private static ToolbarToggle Toggle(string name, string text, string tooltip, Action<bool> changed)
        {
            var toggle = new ToolbarToggle { name = name, text = text, tooltip = tooltip };
            toggle.RegisterValueChangedCallback(e => changed(e.newValue));
            return toggle;
        }

        private void AddPick(Toolbar bar, FlowCommand command, string text, string tooltip)
        {
            ToolbarToggle toggle = Toggle("add-" + command.ToString().ToLowerInvariant(), text, tooltip, on =>
            {
                if (on)
                    BeginPick(command);
                else
                    CancelPick();
            });
            toggle.userData = command;
            m_Picks.Add(toggle);
            bar.Add(toggle);
        }

        /// <summary>글이 바뀐 뒤 화면을 맞춘다.</summary>
        private void Refresh()
        {
            m_Document = new FlowDocument(m_State.text);
            m_Graph.Show(m_Document.Items);
            m_Timeout.SetValueWithoutNotify(m_Document.TimeoutSeconds);
            ShowFileState();
            ShowResults();
            UpdateControls();
        }

        private void OnUndoRedo()
        {
            Refresh();
            Notify(IsReportShown && !m_WasRunning ? Summary() : null);
        }

        private void ShowFileState()
        {
            hasUnsavedChanges = m_State.text != m_DiskText;
            string name = m_File.Length == 0 ? "(새 플로우)" : ShortPath(m_File);
            m_FileLabel.text = hasUnsavedChanges ? name + " *" : name;
            m_FileLabel.tooltip = m_File;
            m_Conflict.style.display = m_ConflictText != null ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static string ShortPath(string path)
        {
            string root = ProjectRoot + Path.DirectorySeparatorChar;
            path = Path.GetFullPath(path);
            return path.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
        }

        private void Notify(string message)
        {
            m_Notice.text = message;
            m_Notice.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void UpdateControls()
        {
            bool running = FlowSession.Current != null;
            bool ready = EditorApplication.isPlaying && !EditorApplication.isPaused && !running;
            m_Record.SetEnabled(ready);
            m_Record.SetValueWithoutNotify(m_Recorder != null && m_Recorder.IsRecording);
            foreach (ToolbarToggle pick in m_Picks)
            {
                pick.SetEnabled(ready);
                pick.SetValueWithoutNotify(m_Recorder != null && m_Recorder.IsPicking && (FlowCommand)pick.userData == m_PickCommand);
            }
            m_Play.SetEnabled(ready && m_Document.Items.Count > 0);
            m_Stop.SetEnabled(running);
            m_Results.SetEnabled(m_ReportFolder.Length > 0 && !m_WasRunning); // result.json은 끝날 때 생긴다
        }

        /// <summary>1초에 열 번.</summary>
        private void OnInspectorUpdate()
        {
            if (m_Document == null)
                return;
            bool redraw = m_Thumbnails.Tick();
            redraw |= FollowSession();
            if (redraw)
                ShowResults();
            // 다시 읽으면 칸을 새로 채우므로 치는 중이면 확정된 뒤에 본다.
            if (EditorApplication.timeSinceStartup >= m_NextDiskCheck && !m_Graph.IsTyping)
                CheckDisk();
            UpdateControls();
        }

        private void OnFocus()
        {
            if (m_Document == null)
                return;
            // 게임에서 목록을 굴리고 바로 돌아왔다. 다른 노드를 고르거나 글을 치기 전에 적는다.
            string notice = FinishScroll();
            if (notice != null)
                Notify(notice);
            CheckDisk();
        }

        // ───────────── 글 고치기 ─────────────

        /// <summary>플로우 글을 바꾸는 곳은 여기 하나다 (Ctrl+Z가 되게).</summary>
        private void Change(string name, string text)
        {
            Notify(null);
            if (text != m_State.text)
            {
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(m_State, name);
                m_State.text = text;
            }
            Refresh();
        }

        /// <summary>새 줄이 들어갈 자리. 고른 노드 뒤이고, 고른 것이 없으면 맨 끝.</summary>
        private int InsertIndex()
        {
            List<int> selected = m_Graph.SelectedIndexes();
            return selected.Count > 0 ? selected[selected.Count - 1] + 1 : m_Document.Items.Count;
        }

        private int Insert(string line)
        {
            int index = InsertIndex();
            Change("플로우 줄 넣기", m_Document.Insert(index, line));
            m_Graph.Select(index, 1);
            m_Graph.Reveal(index);
            return index;
        }

        private void AddShot()
        {
            string notice = FinishScroll();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FlowItem item in m_Document.Items)
            {
                if (item.Step != null && item.Step.Command == FlowCommand.Shot)
                    used.Add(item.Step.ShotName);
            }
            int number = 1;
            while (used.Contains("shot_" + number))
                number++;
            m_Graph.FocusSecondField(Insert(FlowScript.Format(FlowCommand.Shot, "shot_" + number)));
            Notify(notice);
        }

        private void MoveSteps(List<int> indexes, int to)
        {
            Change("플로우 차례 바꾸기", m_Document.Move(indexes, to));
            int before = indexes.FindAll(i => i < to).Count;
            m_Graph.Select(to - before, indexes.Count);
        }

        private void DeleteSteps(List<int> indexes)
        {
            Change("플로우 줄 지우기", m_Document.Remove(indexes));
            // 앞 노드를 골라 두면 바로 이어서 넣을 수 있다.
            m_Graph.Select(indexes[0] - 1, indexes[0] > 0 ? 1 : 0);
        }

        // ───────────── 기록 ─────────────

        /// <summary>기록 · 고르기를 시작할 수 없으면 null.</summary>
        private FlowRecorder ReadyRecorder()
        {
            if (DeviceSimulatorBridge.IsAvailable && DeviceSimulatorBridge.HasOpenWindow())
            {
                Notify("Device Simulator 창이 열려 있으면 기록할 수 없다. 그 창을 닫거나 Game 뷰로 바꾼다.");
                return null;
            }
            FlowRecorder recorder = FlowRecorder.GetOrCreate();
            if (recorder != m_Recorder)
            {
                m_Recorder = recorder;
                recorder.Tapped += path => Insert(FlowScript.Format(FlowCommand.Tap, path));
                recorder.Scrolled += OnScrolled;
                recorder.Picked += OnPicked;
                recorder.Noticed += Notify;
            }
            Notify(null);
            return recorder;
        }

        private void SetRecording(bool on)
        {
            if (!on)
                m_Recorder.IsRecording = false;
            else if (ReadyRecorder() is FlowRecorder recorder)
                recorder.IsRecording = true;
            UpdateControls();
        }

        private void BeginPick(FlowCommand command)
        {
            if (ReadyRecorder() is FlowRecorder recorder)
            {
                m_PickCommand = command;
                string notice = FinishScroll();
                recorder.BeginPick(command);
                m_Graph.Focus(); // 도구 줄 단추는 포커스를 받지 않아 Esc가 창에 오지 않는다
                string guide = $"게임에서 {(command == FlowCommand.Text ? "글자를" : "요소를")} 하나 누른다. 그동안 게임은 눌리지 않는다. 취소는 Esc.";
                Notify(notice == null ? guide : $"{notice}\n{guide}");
            }
            UpdateControls();
        }

        private void CancelPick()
        {
            m_Recorder.CancelPick();
            UpdateControls();
        }

        private void OnScrolled(string path, FlowScrollLine kind)
        {
            string line = FlowScript.Format(FlowCommand.Scroll, path);
            if (kind == FlowScrollLine.Repeated && m_Document.Items.Take(InsertIndex()).Any(item => item.Source == line))
                return;
            // 창을 보지 않고 휠로 굴렸을 수 있다. 줄을 넣으면 칸을 새로 채우므로 치던 글을 먼저 확정한다.
            if (m_Graph.IsTyping)
                m_Graph.Focus();
            // 그 사이 다른 노드를 골랐거나 그 줄을 고쳤으면 새로 넣는다.
            List<int> selected = m_Graph.SelectedIndexes();
            if (kind == FlowScrollLine.Continued && selected.Count == 1 && selected[0] == m_ScrollIndex && m_Document.Items[m_ScrollIndex].Source == m_ScrollLine)
                Change("플로우 스크롤 고치기", m_Document.Replace(m_ScrollIndex, line));
            else
                m_ScrollIndex = Insert(line);
            m_ScrollLine = line;
        }

        /// <summary>아직 구르는 목록이 있으면 먼저 적는다. 알릴 것이 있으면 돌려준다 — 줄을 넣으면 안내가 지워지므로 다 넣은 뒤에 보인다.</summary>
        private string FinishScroll() => m_Recorder == null ? null : m_Recorder.FinishScroll();

        private void OnPicked(string path, string text)
        {
            Insert(FlowScript.Format(m_PickCommand, path, text ?? string.Empty));
        }

        // ───────────── 재생 ─────────────

        private void Play()
        {
            FinishScroll();
            FlowRecorder.Close();
            if (Save() && !FlowSession.TryStart(m_File, m_Size, out _, out _, out string error))
                Notify(error);
            UpdateControls();
        }

        /// <summary>이 파일을 돌리는 것을 따라간다 (CLI로 시작한 것도). 다시 그려야 하면 true.</summary>
        private bool FollowSession()
        {
            FlowSession latest = FlowSession.Latest;
            if (latest != null && latest != m_Session && m_File.Length > 0 && string.Equals(latest.Report.flow, m_File, StringComparison.OrdinalIgnoreCase))
            {
                m_Session = latest;
                m_WasRunning = true;
                m_RevealedLine = 0;
                m_Report = latest.Report;
                m_ReportText = latest.Text;
                m_ReportFolder = latest.Folder;
                Notify(null);
            }
            if (!m_WasRunning)
                return false;
            m_WasRunning = !m_Session.IsDone;
            if (!m_WasRunning)
                Notify(IsReportShown ? Summary() : Summary() + "\n저장된 플로우의 결과다. 창의 것과 달라 노드에는 보이지 않는다.");
            else if (IsReportShown && m_Session.CurrentLine > 0 && m_Session.CurrentLine != m_RevealedLine)
            {
                m_RevealedLine = m_Session.CurrentLine;
                m_Graph.Reveal(IndexOfLine(m_RevealedLine));
            }
            return true;
        }

        private int IndexOfLine(int line)
        {
            for (int i = 0; i < m_Document.Items.Count; i++)
            {
                if (m_Document.Items[i].Line == line)
                    return i;
            }
            return 0;
        }

        private string Summary()
        {
            var sb = new StringBuilder(m_Report.status == FlowReport.Passed ? "통과" : m_Report.status == FlowReport.Failed ? "실패" : "멈춤");
            sb.Append($" ({m_Report.seconds:0.0}초, 사진 {m_Report.shots.Count}장)");
            if (!string.IsNullOrEmpty(m_Report.message))
                sb.Append(" — ").Append(m_Report.message);
            if (m_Report.errorCount > 0)
                sb.Append($"\n도는 동안 콘솔 오류 {m_Report.errorCount}개. 자세한 것은 결과 폴더의 result.json");
            foreach (string warning in m_Report.restoreWarnings)
                sb.Append('\n').Append(warning);
            return sb.ToString();
        }

        private void ShowResults()
        {
            bool shown = IsReportShown;
            int currentLine = shown && m_WasRunning ? m_Session.CurrentLine : 0;
            for (int i = 0; i < m_Document.Items.Count; i++)
            {
                FlowItem item = m_Document.Items[i];
                // 돌릴 수 있었던 글이면 할 일과 결과가 하나씩 차례대로 맞는다. 실행기가 뜨기 전에는 결과가 없다.
                FlowStepResult step = shown && m_Report.steps != null && i < m_Report.steps.Length ? m_Report.steps[i] : null;
                FlowShot shot = shown ? m_Report.shots.Find(s => s.line == item.Line) : null;
                FlowNode.Mark mark =
                    step == null ? FlowNode.Mark.None :
                    step.status == FlowStepResult.Passed ? FlowNode.Mark.Passed :
                    step.status == FlowStepResult.Failed ? FlowNode.Mark.Failed :
                    item.Line == currentLine ? FlowNode.Mark.Running : FlowNode.Mark.None;
                Texture2D texture = shot == null ? null : m_Thumbnails.Get(Path.Combine(m_ReportFolder, shot.file), out _);
                m_Graph.Steps[i].SetResult(mark, step?.message, shot, texture);
            }
        }

        // ───────────── 파일 ─────────────

        private void NewFile()
        {
            if (!ConfirmLeaving())
                return;
            m_File = string.Empty;
            Reset(string.Empty);
        }

        private void OpenFile()
        {
            string path = EditorUtility.OpenFilePanel("플로우 열기", FlowFolder(), "qaflow");
            if (path.Length > 0 && ConfirmLeaving())
                Load(path);
        }

        private void Load(string path)
        {
            m_File = Path.GetFullPath(path);
            try
            {
                Reset(Read(m_File, out _));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                m_File = string.Empty;
                Reset(string.Empty);
                Notify($"파일을 열지 못했다: {e.Message}");
            }
        }

        private void Reset(string text)
        {
            Undo.ClearUndo(m_State);
            m_State.text = m_DiskText = text;
            m_ConflictText = null;
            m_DiskStamp = Stamp();
            m_Session = null;
            m_WasRunning = false;
            m_Report = null;
            m_ReportText = m_ReportFolder = string.Empty;
            Notify(null);
            Refresh();
        }

        /// <summary>저장 안 한 것이 있으면 묻는다. 그만두면 false.</summary>
        private bool ConfirmLeaving()
        {
            if (!hasUnsavedChanges)
                return true;
            int answer = EditorUtility.DisplayDialogComplex("UI Flow", saveChangesMessage, "저장", "취소", "버리기");
            return answer == 2 || (answer == 0 && Save());
        }

        /// <summary>창을 닫을 때 [저장]을 고르면 Unity가 부른다.</summary>
        public override void SaveChanges()
        {
            if (Save())
                base.SaveChanges();
        }

        private bool Save()
        {
            string path = m_File;
            if (path.Length == 0)
            {
                path = EditorUtility.SaveFilePanel("플로우 저장", FlowFolder(), "flow", "qaflow");
                if (path.Length == 0)
                    return false;
                path = Path.GetFullPath(path);
            }
            else
            {
                CheckDisk();
                if (m_ConflictText != null)
                {
                    Notify("저장하지 않았다. 먼저 어느 쪽을 쓸지 고른다.");
                    return false;
                }
                if (!hasUnsavedChanges)
                    return true;
            }
            try
            {
                Encoding encoding = new UTF8Encoding(false);
                if (File.Exists(path))
                    Read(path, out encoding);
                var bytes = new List<byte>(encoding.GetPreamble());
                bytes.AddRange(encoding.GetBytes(m_State.text));
                ResultWriter.WriteAtomic(path, bytes.ToArray());
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                Notify($"저장하지 못했다: {e.Message}");
                return false;
            }
            m_File = path;
            m_DiskText = m_State.text;
            m_DiskStamp = Stamp();
            Notify(null);
            ShowFileState();
            return true;
        }

        /// <summary>
        /// <paramref name="encoding"/>은 이 파일을 다시 쓸 때 쓸 것 (BOM이 있던 파일은 BOM까지).
        /// 읽지 못하는 글자가 있으면 <see cref="InvalidDataException"/> — 깨진 채로 열면 저장할 때 원래 글자가 없어진다.
        /// </summary>
        private static string Read(string path, out Encoding encoding)
        {
            using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true))
            {
                try
                {
                    string text = reader.ReadToEnd();
                    encoding = reader.CurrentEncoding;
                    return text;
                }
                catch (DecoderFallbackException)
                {
                    throw new InvalidDataException("UTF-8 파일이 아니다. 메모장 같은 편집기에서 UTF-8로 다시 저장한다.");
                }
            }
        }

        private DateTime Stamp() => m_File.Length == 0 ? default : File.GetLastWriteTimeUtc(m_File);

        private string FlowFolder()
        {
            if (m_File.Length > 0)
                return Path.GetDirectoryName(m_File);
            string folder = Path.Combine(ProjectRoot, "QA");
            return Directory.Exists(folder) ? folder : ProjectRoot;
        }

        /// <summary>밖에서 파일이 바뀌었으면 다시 읽는다. 창에도 저장 안 한 것이 있으면 고르게 한다.</summary>
        private void CheckDisk()
        {
            m_NextDiskCheck = EditorApplication.timeSinceStartup + k_DiskCheckSeconds;
            DateTime stamp = Stamp();
            if (stamp == m_DiskStamp)
                return;
            string text;
            try
            {
                if (!File.Exists(m_File))
                {
                    // 창의 글은 그대로 두고, 저장하면 다시 만들어지게.
                    m_DiskStamp = stamp;
                    m_DiskText = string.Empty;
                    m_ConflictText = null;
                    Notify("밖에서 파일이 지워졌다. 저장하면 다시 만든다.");
                    ShowFileState();
                    return;
                }
                text = Read(m_File, out _);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return; // 다른 프로그램이 쓰는 중이다. 다음에 다시 본다
            }
            catch (InvalidDataException e)
            {
                m_DiskStamp = stamp;
                Notify($"밖에서 바뀐 파일을 읽지 못했다: {e.Message}");
                return;
            }
            m_DiskStamp = stamp;
            m_ConflictText = null;
            if (text == m_DiskText || text == m_State.text)
            {
                m_DiskText = text;
                ShowFileState();
            }
            else if (m_State.text == m_DiskText)
            {
                m_DiskText = text;
                Change("밖에서 바뀐 플로우", text);
            }
            else
            {
                m_ConflictText = text;
                ShowFileState();
            }
        }

        private void ResolveConflict(bool useFile)
        {
            string text = m_ConflictText;
            m_DiskText = text;
            m_ConflictText = null;
            Change("파일 것으로", useFile ? text : m_State.text);
        }
    }
}
