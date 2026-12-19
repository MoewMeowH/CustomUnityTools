using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.CrashSymbolicator.Editor
{
    /// <summary>
    /// 크래시 로그를 붙여 넣으면 BuildId로 보관본(manifest.json + symbols.zip)을 찾아 NDK llvm-symbolizer로 주소를 푼다.
    /// </summary>
    public class CrashSymbolicatorWindow : EditorWindow
    {
        private const string FOLDERS_PREF = "HB.CrashSymbolicator.Folders";

        private List<string> m_Folders = new List<string>();
        private List<SymbolArchive> m_Archives = new List<SymbolArchive>();
        private readonly List<string> m_ScanErrors = new List<string>();
        private int m_FallbackIndex;
        private string m_Log = string.Empty;
        private string m_Output = string.Empty;
        private string m_Status = string.Empty;
        private MessageType m_StatusType = MessageType.None;
        private Vector2 m_LogScroll, m_OutputScroll, m_WindowScroll;

        [MenuItem("Tools/HB/Crash Symbolicator")]
        public static void Open() => GetWindow<CrashSymbolicatorWindow>("Crash Symbolicator");

        private static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        private static string CacheRoot => Path.Combine(ProjectRoot, "Library", "HBCrashSymbolicator");

        private void OnEnable()
        {
            // 처음에는 HB_Build 출력 폴더 (BuildOutput/Android/Symbols/<산출물 이름>/). GetString은 키가 없으면 기본값 null 대신 ""를 돌려준다
            m_Folders = !EditorPrefs.HasKey(FOLDERS_PREF)
                ? new List<string> { Path.Combine(ProjectRoot, "BuildOutput") }
                : EditorPrefs.GetString(FOLDERS_PREF).Split('\n').Where(f => f.Length > 0).ToList();
            Rescan();
        }

        private void SaveFolders() => EditorPrefs.SetString(FOLDERS_PREF, string.Join("\n", m_Folders));

        private void Rescan()
        {
            m_ScanErrors.Clear();
            m_Archives = SymbolArchive.Scan(m_Folders, m_ScanErrors);
            m_FallbackIndex = 0;
        }

        private void OnGUI()
        {
            m_WindowScroll = EditorGUILayout.BeginScrollView(m_WindowScroll);
            DrawFolders();
            EditorGUILayout.Space(6);
            DrawInput();
            EditorGUILayout.Space(6);
            DrawOutput();
            EditorGUILayout.EndScrollView();
        }

        private void DrawFolders()
        {
            EditorGUILayout.BeginVertical("box");
            GUILayout.Label("보관본 검색 폴더 (하위 폴더의 manifest.json까지)", EditorStyles.boldLabel);
            for (int i = 0; i < m_Folders.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(m_Folders[i], EditorStyles.textField);
                if (GUILayout.Button("빼기", GUILayout.Width(44)))
                {
                    m_Folders.RemoveAt(i);
                    SaveFolders();
                    Rescan();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("폴더 추가…"))
            {
                string folder = EditorUtility.OpenFolderPanel("보관본 검색 폴더", ProjectRoot, string.Empty);
                if (!string.IsNullOrEmpty(folder) && !m_Folders.Contains(folder))
                {
                    m_Folders.Add(folder);
                    SaveFolders();
                    Rescan();
                }
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button("다시 찾기"))
                Rescan();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField($"보관본 {m_Archives.Count}개", EditorStyles.miniLabel);
            foreach (string error in m_ScanErrors)
                EditorGUILayout.HelpBox(error, MessageType.Warning);

            var labels = new[] { "(쓰지 않음)" }.Concat(m_Archives.Select(a => a.Label)).ToArray();
            m_FallbackIndex = EditorGUILayout.Popup(new GUIContent("BuildId 없는 줄", "로그 줄에 BuildId가 없을 때 이 보관본에서 라이브러리 이름으로 찾습니다."), Mathf.Clamp(m_FallbackIndex, 0, labels.Length - 1), labels);
            EditorGUILayout.EndVertical();
        }

        private void DrawInput()
        {
            GUILayout.Label("크래시 로그 (logcat · tombstone · Play Console)", EditorStyles.boldLabel);
            m_LogScroll = EditorGUILayout.BeginScrollView(m_LogScroll, GUILayout.Height(180));
            m_Log = EditorGUILayout.TextArea(m_Log, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();

            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(m_Log)))
            {
                if (GUILayout.Button("풀기", GUILayout.Height(28)))
                    Run();
            }
            if (!string.IsNullOrEmpty(m_Status))
                EditorGUILayout.HelpBox(m_Status, m_StatusType);
        }

        private void DrawOutput()
        {
            GUILayout.Label("결과", EditorStyles.boldLabel);
            m_OutputScroll = EditorGUILayout.BeginScrollView(m_OutputScroll, GUILayout.Height(220));
            EditorGUILayout.SelectableLabel(m_Output, EditorStyles.textArea, GUILayout.ExpandHeight(true),
                GUILayout.MinHeight(EditorStyles.textArea.CalcHeight(new GUIContent(m_Output), position.width - 30)));
            EditorGUILayout.EndScrollView();

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(m_Output)))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("복사"))
                    GUIUtility.systemCopyBuffer = m_Output;
                if (GUILayout.Button("저장…"))
                {
                    string path = EditorUtility.SaveFilePanel("결과 저장", ProjectRoot, $"crash_{DateTime.Now:yyyyMMdd_HHmmss}.txt", "txt");
                    if (!string.IsNullOrEmpty(path))
                        File.WriteAllText(path, m_Output);
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        private void Run()
        {
            string tool = Symbolizer.FindTool();
            if (tool == null)
            {
                SetStatus("NDK의 llvm-symbolizer를 찾지 못했습니다. Android Build Support(NDK)를 설치하거나 Preferences > External Tools의 NDK 경로를 확인하세요.", MessageType.Error);
                return;
            }

            SymbolArchive fallback = m_FallbackIndex > 0 && m_FallbackIndex <= m_Archives.Count ? m_Archives[m_FallbackIndex - 1] : null;
            try
            {
                EditorUtility.DisplayProgressBar("Crash Symbolicator", "심볼을 꺼내고 주소를 푸는 중…", 0.5f);
                var result = CrashSymbolication.Symbolicate(m_Log, m_Archives, fallback, CacheRoot,
                    (symbolFile, addresses) => Symbolizer.Run(tool, symbolFile, addresses));
                m_Output = result.Text;

                if (result.Frames == 0)
                {
                    SetStatus("스택 줄(#00 pc …)을 찾지 못했습니다.", MessageType.Warning);
                    return;
                }
                string status = $"스택 {result.Frames}줄 중 {result.Resolved}줄을 풀었습니다.";
                if (result.MissingBuildIds.Count > 0)
                    status += "\n보관본이 없는 BuildId:\n" + string.Join("\n", result.MissingBuildIds.Select(p => $"  {p.Key}  {p.Value}"));
                SetStatus(status, result.Resolved > 0 && result.MissingBuildIds.Count == 0 ? MessageType.Info : MessageType.Warning);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                SetStatus($"{ex.GetType().Name}: {ex.Message}", MessageType.Error);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private void SetStatus(string status, MessageType type)
        {
            m_Status = status;
            m_StatusType = type;
        }
    }
}
