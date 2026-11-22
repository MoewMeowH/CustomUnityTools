using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    /// <summary>
    /// 뷰어 창의 [Android 가져오기] 영역: adb 기기 목록 · 앱 id · 기기 세션 목록 · 세션 폴더 단위 pull.
    /// adb는 모두 백그라운드 프로세스로 돌고(<see cref="AdbJob"/>) 한 번에 하나, [취소]로 끝낸다. pull은 임시 폴더로 받은 뒤 바꿔 넣는다.
    /// 세션 목록은 그것을 받을 때의 기기 · 앱 id에 묶인다 — 가져오기는 그 값을 쓰고, 입력이 바뀌면 목록을 비운다.
    /// </summary>
    internal sealed class AdbImportPanel : IDisposable
    {
        private enum JobKind { Devices, Packages, ListSessions, Pull }

        private const string PullTempFolder = ".hbperf_pull";
        private const double BusyRepaintSeconds = 0.5;

        private readonly PerfViewerWindow m_Window;
        private AdbJob m_Job;
        private JobKind m_JobKind;
        private string m_Adb, m_AdbSource;
        private double m_LastBusyRepaint;

        private List<AdbDevice> m_Devices = new List<AdbDevice>();
        private int m_DeviceIndex;
        private string m_AppId;
        private string m_PackageFilter = "";
        private List<string> m_Packages = new List<string>();

        // 기기 세션 목록과 그것을 받을 때의 기기 · 앱 id
        private List<string> m_Remote = new List<string>();
        private readonly HashSet<string> m_RemoteLocal = new HashSet<string>();
        private string m_ListSerial, m_ListAppId, m_RequestedSerial, m_RequestedAppId;
        private readonly HashSet<string> m_Picked = new HashSet<string>();

        // 가져오기 하나 동안 고정하는 값
        private readonly Queue<string> m_PullQueue = new Queue<string>();
        private string m_PullingName, m_PullSerial, m_PullAppId, m_PullRoot;
        private string m_LastImported;
        private int m_PullTotal, m_PullDone;

        // Layout 이벤트에서만 다시 계산 (입력 중 경고 상자가 생겼다 사라지며 레이아웃이 어긋나지 않게)
        private bool m_AppIdOkShown = true, m_FilterOkShown = true;

        private string m_Error;
        private readonly List<string> m_Log = new List<string>();
        private Vector2 m_Scroll;

        public AdbImportPanel(PerfViewerWindow window)
        {
            m_Window = window;
            m_AppId = PlayerSettings.applicationIdentifier;
            m_Adb = AdbSessionImporter.FindAdb(out m_AdbSource);
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
        }

        public void Dispose()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            CancelAll();
        }

        /// <summary>adb 작업이 도는 중 (뷰어가 받을 자리 바꾸기를 막는 데 씀)</summary>
        public bool IsBusy => Busy;

        private bool Busy => m_Job != null && !m_Job.Done;

        private string SelectedSerial => m_DeviceIndex >= 0 && m_DeviceIndex < m_Devices.Count ? m_Devices[m_DeviceIndex].Serial : null;

        /// <summary>에디터 Update마다. 작업이 끝났으면 결과를 처리하고 true (다시 그리기). 도는 중에는 경과 표시용으로 0.5초마다 true.</summary>
        public bool Tick()
        {
            if (m_Job == null) return false;
            // 실행 자체가 실패한 작업은 Start에서 이미 Done — Poll을 거치지 않고 바로 결과 처리
            if (m_Job.Done || m_Job.Poll())
            {
                var job = m_Job;
                m_Job = null;
                OnJobDone(job);
                return true;
            }
            double now = EditorApplication.timeSinceStartup;
            if (now - m_LastBusyRepaint < BusyRepaintSeconds) return false;
            m_LastBusyRepaint = now;
            return true;
        }

        private void Run(JobKind kind, string args, string label, int timeoutMs)
        {
            m_Error = null;
            m_JobKind = kind;
            Log($"$ adb {args}");
            m_Job = AdbJob.Start(m_Adb, args, label, timeoutMs);
        }

        private void Log(string line)
        {
            m_Log.Add(line);
            if (m_Log.Count > 200) m_Log.RemoveAt(0);
        }

        private void CancelAll()
        {
            m_PullQueue.Clear();
            if (m_Job != null && !m_Job.Done)
            {
                m_Job.Cancel();
                Log("취소함: " + m_Job.Label);
                if (m_JobKind == JobKind.Pull) DeleteTemp();
            }
            m_Job = null;
            m_PullingName = null;
        }

        private void ClearRemote()
        {
            if (m_Remote.Count == 0 && m_ListSerial == null) return;
            m_Remote = new List<string>();
            m_RemoteLocal.Clear();
            m_Picked.Clear();
            m_ListSerial = m_ListAppId = null;
        }

        // ---- 결과 처리 ----

        private void OnJobDone(AdbJob job)
        {
            if (!job.Succeeded)
            {
                m_Error = job.Label + " 실패: " + AdbSessionImporter.ExplainFailure(job);
                Log(m_Error);
                if (m_JobKind == JobKind.Pull)
                {
                    DeleteTemp();
                    m_PullQueue.Clear();
                    m_PullingName = null;
                }
                return;
            }
            switch (m_JobKind)
            {
                case JobKind.Devices:
                    m_Devices = AdbSessionImporter.ParseDevices(job.Stdout);
                    m_DeviceIndex = m_Devices.FindIndex(d => d.State == "device");
                    if (m_DeviceIndex < 0 && m_Devices.Count > 0) m_DeviceIndex = 0;
                    if (SelectedSerial != m_ListSerial) ClearRemote();
                    Log($"기기 {m_Devices.Count}대");
                    break;
                case JobKind.Packages:
                    m_Packages = AdbSessionImporter.ParsePackages(job.Stdout);
                    Log($"패키지 {m_Packages.Count}개");
                    break;
                case JobKind.ListSessions:
                    m_Remote = AdbSessionImporter.ParseSessionList(job.Stdout);
                    m_ListSerial = m_RequestedSerial;
                    m_ListAppId = m_RequestedAppId;
                    m_Picked.RemoveWhere(n => !m_Remote.Contains(n));
                    RefreshRemoteLocal();
                    Log($"기기 세션 {m_Remote.Count}개");
                    break;
                case JobKind.Pull:
                    FinishPull();
                    StartNextPull();
                    break;
            }
        }

        private void RefreshRemoteLocal()
        {
            m_RemoteLocal.Clear();
            foreach (string name in m_Remote)
                if (Directory.Exists(Path.Combine(PerfSessionStore.Root, name))) m_RemoteLocal.Add(name);
        }

        private string TempParent => Path.Combine(m_PullRoot ?? PerfSessionStore.Root, PullTempFolder);

        private void StartPulls(IEnumerable<string> names)
        {
            // 목록을 받을 때의 기기 · 앱 id로 가져온다 — 그 뒤 입력이 바뀌었으면 목록이 비어 여기 오지 않는다. 기기 셸로 가는 값은 다시 검사.
            if (!AdbSessionImporter.IsValidSerial(m_ListSerial) || !AdbSessionImporter.IsValidAppId(m_ListAppId))
            {
                m_Error = "기기 · 앱 id가 바뀌었거나 형식이 아닙니다 — [기기 세션 목록]을 다시 받으세요.";
                ClearRemote();
                return;
            }
            m_PullQueue.Clear();
            foreach (string n in names)
                if (AdbSessionImporter.IsValidSessionName(n)) m_PullQueue.Enqueue(n);
            m_PullTotal = m_PullQueue.Count;
            m_PullDone = 0;
            m_PullSerial = m_ListSerial;
            m_PullAppId = m_ListAppId;
            m_PullRoot = PerfSessionStore.Root;
            StartNextPull();
        }

        private void StartNextPull()
        {
            m_PullingName = null;
            if (m_PullQueue.Count == 0)
            {
                if (m_PullTotal > 0) Log($"가져오기 끝 ({m_PullDone}/{m_PullTotal}) → {m_PullRoot}");
                RefreshRemoteLocal();
                return;
            }
            m_PullingName = m_PullQueue.Dequeue();
            DeleteTemp();
            Directory.CreateDirectory(TempParent);
            Run(JobKind.Pull, AdbSessionImporter.PullArgs(m_PullSerial, m_PullAppId, m_PullingName, TempParent), "pull " + m_PullingName, 10 * 60 * 1000);
        }

        /// <summary>임시 폴더로 받은 세션을 가져온 세션 폴더로 바꿔 넣고 스크린샷을 PNG로 바꾼다.</summary>
        private void FinishPull()
        {
            string pulled = Path.Combine(TempParent, m_PullingName);
            string target = Path.Combine(m_PullRoot, m_PullingName);
            try
            {
                if (!AdbSessionImporter.ReplaceSessionFolder(pulled, target, out string error))
                {
                    m_Error = $"{m_PullingName}: {error}";
                    Log(m_Error);
                    return;
                }
                if (error != null) Log(error);
                var warnings = new List<string>();
                int png = PerfScreenshotConverter.ConvertSession(target, warnings);
                foreach (string w in warnings) Log(w);
                m_PullDone++;
                m_LastImported = target;
                Log($"가져옴: {m_PullingName} (PNG {png}장)");
            }
            finally
            {
                DeleteTemp();
            }
        }

        private void DeleteTemp()
        {
            try
            {
                if (Directory.Exists(TempParent)) Directory.Delete(TempParent, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log("임시 폴더를 지우지 못함: " + e.Message);
            }
        }

        // ---- 그리기 ----

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                m_AppIdOkShown = AdbSessionImporter.IsValidAppId(m_AppId);
                m_FilterOkShown = AdbSessionImporter.IsValidFilter(m_PackageFilter);
            }

            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            EditorGUILayout.LabelField("Android 기기에서 세션 가져오기 (adb)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox($"기기의 {AdbSessionImporter.RemoteRoot("<앱 id>")}/ 아래 세션 폴더를 통째로 받아 {PerfSessionStore.Root} 에 둡니다. " +
                                    "받은 뒤 히치 스크린샷(.rgb)을 옆에 PNG로 만듭니다.", MessageType.None);

            DrawAdbRow();
            using (new EditorGUI.DisabledScope(m_Adb == null || Busy))
            {
                DrawDeviceRow();
                DrawAppIdRow();
                DrawRemoteList();
            }
            DrawStatus();
            EditorGUILayout.EndScrollView();
        }

        private void DrawAdbRow()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("adb", GUILayout.Width(60));
            EditorGUILayout.SelectableLabel(m_Adb != null ? $"{m_Adb}  ({m_AdbSource})"
                    : m_AdbSource.StartsWith("직접 지정", StringComparison.Ordinal) ? m_AdbSource
                    : "못 찾음 — Unity Android 모듈의 SDK, PATH에 없음. [지정…]으로 고르세요.",
                GUILayout.Height(EditorGUIUtility.singleLineHeight));
            using (new EditorGUI.DisabledScope(Busy))
            {
                if (GUILayout.Button("지정…", GUILayout.Width(52)))
                {
                    string picked = EditorUtility.OpenFilePanel("adb 실행 파일", "", Application.platform == RuntimePlatform.WindowsEditor ? "exe" : "");
                    if (!string.IsNullOrEmpty(picked)) AdbSessionImporter.ManualAdbPath = picked;
                    m_Adb = AdbSessionImporter.FindAdb(out m_AdbSource);
                    GUIUtility.ExitGUI();
                }
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(AdbSessionImporter.ManualAdbPath)))
                {
                    if (GUILayout.Button(new GUIContent("자동", "직접 지정을 지우고 Unity SDK → PATH 순으로 찾음"), GUILayout.Width(44)))
                    {
                        AdbSessionImporter.ManualAdbPath = "";
                        m_Adb = AdbSessionImporter.FindAdb(out m_AdbSource);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawDeviceRow()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("기기", GUILayout.Width(60));
            if (m_Devices.Count == 0) EditorGUILayout.LabelField("(목록 없음 — [기기 찾기])");
            else
            {
                int picked = EditorGUILayout.Popup(m_DeviceIndex, m_Devices.Select(d => d.ToString()).ToArray());
                if (picked != m_DeviceIndex)
                {
                    m_DeviceIndex = picked;
                    ClearRemote();
                    GUIUtility.ExitGUI();
                }
            }
            if (GUILayout.Button("기기 찾기", GUILayout.Width(80)))
            {
                Run(JobKind.Devices, AdbSessionImporter.DevicesArgs(), "기기 찾기", 20000);
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();
            if (m_DeviceIndex >= 0 && m_DeviceIndex < m_Devices.Count && m_Devices[m_DeviceIndex].State != "device")
                EditorGUILayout.HelpBox($"기기 상태 {m_Devices[m_DeviceIndex].State} — unauthorized면 기기 화면에서 USB 디버깅을 허용하세요.", MessageType.Warning);
        }

        private void DrawAppIdRow()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("앱 id", GUILayout.Width(60));
            string appId = EditorGUILayout.TextField(m_AppId);
            if (GUILayout.Button(new GUIContent("기본", "PlayerSettings.applicationIdentifier"), GUILayout.Width(44))) appId = PlayerSettings.applicationIdentifier;
            EditorGUILayout.EndHorizontal();
            if (appId != m_AppId)
            {
                m_AppId = appId;
                if (m_ListAppId != null && m_ListAppId != appId)
                {
                    // 앱 id가 바뀌면 받은 목록은 다른 앱의 것 — 비운다
                    ClearRemote();
                    GUIUtility.ExitGUI();
                }
            }
            if (!m_AppIdOkShown) EditorGUILayout.HelpBox("앱 id 형식이 아닙니다 (예: com.company.game).", MessageType.Warning);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("패키지 찾기", GUILayout.Width(60));
            m_PackageFilter = EditorGUILayout.TextField(new GUIContent("", "pm list packages 필터 — 예: QA용 .qa 접미사 앱을 찾을 때 회사 이름"), m_PackageFilter);
            using (new EditorGUI.DisabledScope(SelectedSerial == null || !AdbSessionImporter.IsValidFilter(m_PackageFilter)))
            {
                if (GUILayout.Button("기기에서 찾기", GUILayout.Width(90)))
                {
                    Run(JobKind.Packages, AdbSessionImporter.PackagesArgs(SelectedSerial, m_PackageFilter), "패키지 찾기", 30000);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!m_FilterOkShown) EditorGUILayout.HelpBox("필터에는 영문 · 숫자 · . · _ 만 씁니다.", MessageType.Warning);
            if (m_Packages.Count > 0)
            {
                int current = m_Packages.IndexOf(m_AppId);
                int picked = EditorGUILayout.Popup("찾은 패키지", current, m_Packages.ToArray());
                if (picked != current && picked >= 0)
                {
                    m_AppId = m_Packages[picked];
                    if (m_ListAppId != null && m_ListAppId != m_AppId) ClearRemote();
                    GUIUtility.ExitGUI();
                }
            }

            using (new EditorGUI.DisabledScope(!AdbSessionImporter.IsValidSerial(SelectedSerial) || !AdbSessionImporter.IsValidAppId(m_AppId)))
            {
                if (GUILayout.Button("기기 세션 목록", GUILayout.Width(110)))
                {
                    m_RequestedSerial = SelectedSerial;
                    m_RequestedAppId = m_AppId;
                    Run(JobKind.ListSessions, AdbSessionImporter.ListSessionsArgs(m_RequestedSerial, m_RequestedAppId), "세션 목록", 20000);
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawRemoteList()
        {
            if (m_Remote.Count == 0) return;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"기기 세션 {m_Remote.Count}개 (새것부터) — {m_ListAppId}", EditorStyles.miniBoldLabel);
            foreach (string name in m_Remote)
            {
                bool local = m_RemoteLocal.Contains(name);
                bool on = m_Picked.Contains(name);
                bool now = EditorGUILayout.ToggleLeft(name + (local ? "   (가져옴 — 다시 받으면 바꿈)" : ""), on);
                if (now && !on) m_Picked.Add(name);
                else if (!now && on) m_Picked.Remove(name);
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("모두 고름", GUILayout.Width(80))) m_Picked.UnionWith(m_Remote);
            if (GUILayout.Button("모두 풂", GUILayout.Width(80))) m_Picked.Clear();
            using (new EditorGUI.DisabledScope(m_Picked.Count == 0))
            {
                if (GUILayout.Button($"고른 {m_Picked.Count}개 가져오기", GUILayout.Width(150)))
                {
                    m_LastImported = null;
                    StartPulls(m_Remote.Where(m_Picked.Contains).ToList());
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawStatus()
        {
            EditorGUILayout.Space(6);
            if (Busy)
            {
                EditorGUILayout.BeginHorizontal();
                string progress = m_JobKind == JobKind.Pull ? $" ({m_PullDone + 1}/{m_PullTotal})" : "";
                EditorGUILayout.LabelField($"도는 중: {m_Job.Label}{progress} · {m_Job.ElapsedSeconds:0} s");
                if (GUILayout.Button("취소", GUILayout.Width(60)))
                {
                    CancelAll();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }
            if (m_Error != null)
            {
                string appId = AdbSessionImporter.IsValidAppId(m_AppId) ? m_AppId : "<앱 id>";
                EditorGUILayout.HelpBox(m_Error + "\n\n폴더 직접 열기: 기기의 " + AdbSessionImporter.RemoteRoot(appId) +
                                        "/ 아래 세션 폴더를 Android Studio Device Explorer 등으로 복사해 " + PerfSessionStore.Root + " 에 넣고 뷰어의 [새로고침]을 누르세요.", MessageType.Warning);
                if (GUILayout.Button("세션 폴더 열기", GUILayout.Width(110)))
                {
                    Directory.CreateDirectory(PerfSessionStore.Root);
                    EditorUtility.RevealInFinder(PerfSessionStore.Root);
                }
            }
            if (!Busy && m_LastImported != null && Directory.Exists(m_LastImported) && GUILayout.Button("가져온 세션 열기: " + Path.GetFileName(m_LastImported)))
            {
                string dir = m_LastImported;
                m_LastImported = null;
                m_Window.ShowSession(dir);
                GUIUtility.ExitGUI();
            }
            if (m_Log.Count > 0)
            {
                EditorGUILayout.LabelField("기록", EditorStyles.miniBoldLabel);
                EditorGUILayout.HelpBox(string.Join("\n", m_Log.Skip(Math.Max(0, m_Log.Count - 15))), MessageType.None);
            }
        }
    }
}
