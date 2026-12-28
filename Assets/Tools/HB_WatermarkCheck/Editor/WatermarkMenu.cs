using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace HB.WatermarkCheck.Editor
{
    internal static class WatermarkMenu
    {
        private const string CheckAllMenu = "Tools/HB/Watermark Check/Check All Images";
        private const string CheckOnImportMenu = "Tools/HB/Watermark Check/Check On Import";
        private const string CheckOnImportKey = "HB.WatermarkCheck.CheckOnImport";

        /// <summary>그림을 가져올 때 검사할지. 이 PC의 모든 프로젝트에 같이 적용되고 기본은 켬.</summary>
        public static bool CheckOnImport
        {
            get => EditorPrefs.GetBool(CheckOnImportKey, true);
            set
            {
                EditorPrefs.SetBool(CheckOnImportKey, value);
                if (!value) WatermarkImportQueue.Clear();
            }
        }

        [MenuItem(CheckOnImportMenu, priority = 101)]
        private static void ToggleCheckOnImport() => CheckOnImport = !CheckOnImport;

        [MenuItem(CheckOnImportMenu, true)]
        private static bool ValidateCheckOnImport()
        {
            Menu.SetChecked(CheckOnImportMenu, CheckOnImport);
            return true;
        }

        [MenuItem(CheckAllMenu, priority = 100)]
        internal static void CheckAll()
        {
            var paths = new List<string>();
            foreach (string path in AssetDatabase.GetAllAssetPaths())
                if (WatermarkInspector.IsTarget(path)) paths.Add(path);

            int done = 0, suspects = 0, unreadable = 0;
            try
            {
                foreach (string path in paths)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Watermark Check", path, (float)done / paths.Count)) break;

                    WatermarkInspector.Result result = WatermarkInspector.Prepare(path)();
                    WatermarkInspector.Log(path, result);
                    done++;
                    if (result.IsSuspect) suspects++;
                    if (!result.Readable) unreadable++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            string canceled = done < paths.Count ? $" (취소함, 전체 {paths.Count}장)" : string.Empty;
            Debug.Log($"{WatermarkInspector.LogHead} 검사 {done}장{canceled} · 표시 의심 {suspects}장 · 읽지 못함 {unreadable}장");
        }
    }
}
