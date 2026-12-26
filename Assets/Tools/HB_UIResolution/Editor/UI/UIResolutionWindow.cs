using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 찍기 창. Play 모드에서 게임에 들어간 뒤 [찍기]. 결과 보기 · 확인 상태 · HTML 내보내기는 <see cref="UIResolutionViewerWindow"/>.
    /// 스크린샷 폴더(공유 폴더 등)는 PC마다 다르므로 EditorPrefs에 둔다.
    /// </summary>
    internal sealed class UIResolutionWindow : EditorWindow
    {
        private const string k_ShotRootPref = "HB.UIResolution.ScreenshotRoot";
        private const string k_ProfilePref = "HB.UIResolution.ProfileGuid";
        private const string k_HookPref = "HB.UIResolution.HookType";

        private enum Mode { DeviceSimulator, GameView, GameViewRatioSweep }

        [SerializeField] private UIResolutionProfile m_Profile;
        [SerializeField] private Mode m_Mode;
        [SerializeField] private int m_HookIndex;
        private List<Type> m_Hooks;
        private Vector2 m_Scroll;
        private string m_Error;

        [MenuItem("Tools/HB/UI Resolution")]
        private static void Open() => GetWindow<UIResolutionWindow>("UI Resolution");

        private void OnEnable()
        {
            m_Hooks = HookRegistry.FindHookTypes();
            if (m_Profile == null)
            {
                string path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(k_ProfilePref, string.Empty));
                if (!string.IsNullOrEmpty(path))
                    m_Profile = AssetDatabase.LoadAssetAtPath<UIResolutionProfile>(path);
            }
            string hook = EditorPrefs.GetString(k_HookPref, string.Empty);
            int found = m_Hooks.FindIndex(t => t.FullName == hook);
            if (found >= 0)
                m_HookIndex = found;
        }

        private void Update()
        {
            if (CaptureRunner.Current != null && CaptureRunner.Current.Status == CaptureRunner.State.Running)
                Repaint();
        }

        private void OnGUI()
        {
            CaptureRunner run = CaptureRunner.Current;
            bool running = run != null && run.Status == CaptureRunner.State.Running;

            using (new EditorGUI.DisabledScope(running))
            {
                EditorGUI.BeginChangeCheck();
                m_Profile = (UIResolutionProfile)EditorGUILayout.ObjectField("프로필", m_Profile, typeof(UIResolutionProfile), false);
                if (EditorGUI.EndChangeCheck() && m_Profile != null)
                    EditorPrefs.SetString(k_ProfilePref, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(m_Profile)));

                if (m_Hooks.Count == 0)
                {
                    EditorGUILayout.HelpBox("IUIResolutionHook 구현이 없다. 프로젝트 Editor 폴더에 구현한다.", MessageType.Warning);
                }
                else
                {
                    var names = new string[m_Hooks.Count];
                    for (int i = 0; i < names.Length; i++)
                        names[i] = m_Hooks[i].FullName;
                    EditorGUI.BeginChangeCheck();
                    m_HookIndex = EditorGUILayout.Popup("훅", Mathf.Clamp(m_HookIndex, 0, names.Length - 1), names);
                    if (EditorGUI.EndChangeCheck())
                        EditorPrefs.SetString(k_HookPref, names[m_HookIndex]);
                }

                m_Mode = (Mode)EditorGUILayout.EnumPopup("드라이버", m_Mode);
                if (m_Mode != Mode.DeviceSimulator)
                    EditorGUILayout.HelpBox("Game 뷰는 해상도만 바꾼다 — safe area 검사는 '모름'으로 남는다.", MessageType.Info);

                using (new EditorGUILayout.HorizontalScope())
                {
                    string root = EditorPrefs.GetString(k_ShotRootPref, string.Empty);
                    string next = EditorGUILayout.TextField("스크린샷 폴더", root);
                    if (GUILayout.Button("…", GUILayout.Width(24)))
                    {
                        string picked = EditorUtility.OpenFolderPanel("스크린샷 폴더", root, string.Empty);
                        if (!string.IsNullOrEmpty(picked))
                            next = picked;
                    }
                    if (next != root)
                        EditorPrefs.SetString(k_ShotRootPref, next);
                }
                EditorGUILayout.LabelField(" ", "비우면 결과 폴더 안 screenshots/", EditorStyles.miniLabel);
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(running || CaptureRunner.IsFlowRunning || !CanStart()))
                {
                    if (GUILayout.Button("찍기", GUILayout.Height(28)))
                        StartRun(null);
                    if (GUILayout.Button("이어 하기…", GUILayout.Height(28)))
                    {
                        string folder = EditorUtility.OpenFolderPanel("이어 할 실행 폴더 (manifest.json 있는 곳)", ResultRoot(), string.Empty);
                        if (!string.IsNullOrEmpty(folder))
                            StartRun(folder);
                    }
                }
                using (new EditorGUI.DisabledScope(!running))
                {
                    if (GUILayout.Button("중지", GUILayout.Height(28)))
                        run.RequestStop();
                }
            }

            if (!EditorApplication.isPlaying)
                EditorGUILayout.HelpBox("Play 모드에서 게임에 들어간 뒤(실제 계정 상태) 찍는다.", MessageType.None);
            if (!running && !CaptureRunner.IsFlowRunning && GameViewResolution.IsActive)
            {
                EditorGUILayout.HelpBox("이전 실행이 Game 뷰 임시 사이즈를 정리하지 못했다.", MessageType.Warning);
                if (GUILayout.Button("Game 뷰 사이즈 정리"))
                    Try(() => GameViewResolution.End());
            }
            string stale = SessionState.GetString(CaptureRunner.ActiveRunKey, string.Empty);
            if (!running && !string.IsNullOrEmpty(stale))
                EditorGUILayout.HelpBox("끝나지 않았거나 되돌리기 경고가 있는 실행: " + stale + "\n이어 하기로 계속할 수 있다.", MessageType.Warning);
            if (!string.IsNullOrEmpty(m_Error))
                EditorGUILayout.HelpBox(m_Error, MessageType.Error);

            if (run != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("상태", run.Status + (run.StatusMessage != null ? " — " + run.StatusMessage : string.Empty));
                EditorGUILayout.LabelField("진행", $"{run.Done}/{run.Total}  (찍음 {run.Captured} · 데이터 없음 {run.NoData} · 실패 {run.Failed} · 건너뜀 {run.Skipped})");
                if (!string.IsNullOrEmpty(run.CurrentItemText))
                    EditorGUILayout.LabelField("지금", run.CurrentItemText);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("결과 폴더 열기"))
                        EditorUtility.RevealInFinder(run.RunFolder);
                    if (GUILayout.Button("결과 보기"))
                        UIResolutionViewerWindow.OpenRun(m_Profile, run.RunFolder);
                }
                m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll, GUILayout.MinHeight(120));
                for (int i = run.Log.Count - 1; i >= 0; i--)
                    EditorGUILayout.LabelField(run.Log[i], EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndScrollView();
            }
        }

        private bool CanStart() => EditorApplication.isPlaying && !EditorApplication.isPaused && m_Profile != null && m_Hooks.Count > 0;

        private void StartRun(string resumeFolder)
        {
            m_Error = null;
            Try(() => CaptureRunner.Start(
                m_Profile,
                m_Hooks[Mathf.Clamp(m_HookIndex, 0, m_Hooks.Count - 1)].FullName,
                m_Mode == Mode.DeviceSimulator ? DriverKind.DeviceSimulator : DriverKind.GameView,
                m_Mode == Mode.GameViewRatioSweep,
                EditorPrefs.GetString(k_ShotRootPref, string.Empty),
                resumeFolder));
        }

        private string ResultRoot()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.Combine(projectRoot, m_Profile == null || string.IsNullOrEmpty(m_Profile.resultFolder) ? "UIResolutionResults" : m_Profile.resultFolder);
        }

        private void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                m_Error = e.Message;
                Debug.LogException(e);
            }
        }
    }
}
