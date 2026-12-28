using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.WatermarkCheck.Editor
{
    /// <summary>
    /// 가져온 그림을 줄 세워 한 장씩 뒤에서 검사한다. 많이 들어와도 에디터가 멈추지 않게 모양 찾기는 작업 스레드에서 한다.
    /// 컴파일로 도메인이 리로드되면 남은 줄을 SessionState로 넘기고, Play 중에는 쉰다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class WatermarkImportQueue
    {
        private const string PendingKey = "HB.WatermarkCheck.Pending";

        // 기다리는 동안 다른 폴더로 옮긴 그림도 찾게 경로 대신 GUID를 담는다
        private static readonly Queue<string> s_Waiting = new Queue<string>();
        private static string s_Current;
        private static Task<WatermarkInspector.Result> s_Running;

        /// <summary>창 없는 에디터(빌드 머신)에서도 줄에 넣을지. 창 없이 도는 시험만 켠다.</summary>
        public static bool AllowInBatchMode;

        public static bool IsEmpty => s_Current == null && s_Waiting.Count == 0;

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Save;

            string pending = SessionState.GetString(PendingKey, string.Empty);
            SessionState.EraseString(PendingKey);
            if (pending.Length > 0) Add(pending.Split('\n'));
        }

        public static void Add(IEnumerable<string> guids)
        {
            var known = new HashSet<string>(s_Waiting);
            foreach (string guid in guids)
                if (known.Add(guid)) s_Waiting.Enqueue(guid);

            if (IsEmpty) return;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        public static void Clear() => s_Waiting.Clear();

        private static void Save()
        {
            var pending = new List<string>(s_Waiting);
            // 검사 중이던 그림은 결과를 못 받으므로 다시 한다
            if (s_Current != null) pending.Insert(0, s_Current);
            if (pending.Count > 0) SessionState.SetString(PendingKey, string.Join("\n", pending));
        }

        private static void Tick()
        {
            if (s_Current != null)
            {
                if (!s_Running.IsCompleted) return;

                // 예외가 나도 다음 그림으로 넘어가게 먼저 비운다
                string checkedGuid = s_Current;
                Task<WatermarkInspector.Result> finished = s_Running;
                s_Current = null;
                s_Running = null;
                WatermarkInspector.Log(AssetDatabase.GUIDToAssetPath(checkedGuid), finished.Result);
                return;
            }

            if (s_Waiting.Count == 0)
            {
                EditorApplication.update -= Tick;
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            string guid = s_Waiting.Dequeue();
            string path = AssetDatabase.GUIDToAssetPath(guid);
            // 기다리는 동안 지웠거나 Assets 밖으로 옮긴 그림
            if (!WatermarkInspector.IsTarget(path)) return;

            s_Running = Task.Run(WatermarkInspector.Prepare(path));
            s_Current = guid;
        }
    }

    /// <summary>
    /// 가져온 그림을 줄에 넣는다. 임포트된 텍스처가 아니라 원본 파일을 보므로 텍스처 콜백(OnPostprocessTexture)은 쓰지 않는다.
    /// </summary>
    internal sealed class WatermarkImportWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (Application.isBatchMode && !WatermarkImportQueue.AllowInBatchMode) return;
            if (!WatermarkMenu.CheckOnImport) return;

            List<string> guids = null;
            foreach (string path in importedAssets)
            {
                if (!WatermarkInspector.IsTarget(path)) continue;
                guids ??= new List<string>();
                guids.Add(AssetDatabase.AssetPathToGUID(path));
            }
            if (guids != null) WatermarkImportQueue.Add(guids);
        }
    }
}
