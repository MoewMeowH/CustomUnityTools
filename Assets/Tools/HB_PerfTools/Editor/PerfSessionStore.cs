using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    /// <summary>
    /// 가져온 세션 폴더 자리. 기본은 프로젝트 루트 HBPerfSessions/ (Assets 밖이라 임포트되지 않고, 패키지 폴더도 아님).
    /// 바꾼 자리는 이 PC · 사용자 설정(EditorPrefs, 프로젝트마다 따로)에 둔다.
    /// </summary>
    internal static class PerfSessionStore
    {
        public const string DefaultFolderName = "HBPerfSessions";

        private static string PrefKey => "HB.Perf.ImportRoot." + PlayerSettings.productGUID;

        public static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        public static string DefaultRoot => Path.Combine(ProjectRoot, DefaultFolderName);

        /// <summary>이 PC의 에디터 Play Mode · Windows 플레이어 녹화 자리 (persistentDataPath/HBPerf)</summary>
        public static string LocalRecordRoot => Path.Combine(Application.persistentDataPath, SessionSchema.RootFolder);

        public static string Root
        {
            get
            {
                string saved = EditorPrefs.GetString(PrefKey, "");
                return string.IsNullOrEmpty(saved) ? DefaultRoot : saved;
            }
            set => EditorPrefs.SetString(PrefKey, value ?? "");
        }

        public static bool IsDefaultRoot => string.IsNullOrEmpty(EditorPrefs.GetString(PrefKey, ""));

        public static void ResetRoot() => EditorPrefs.DeleteKey(PrefKey);

        /// <summary>세션 폴더로 보이는가 (header · 요약 · lock 중 하나가 있음).</summary>
        public static bool LooksLikeSession(string dir) =>
            File.Exists(Path.Combine(dir, SessionSchema.HeaderFile)) ||
            File.Exists(Path.Combine(dir, SessionSchema.SummaryFile)) ||
            File.Exists(Path.Combine(dir, SessionSchema.LockFile));

        /// <summary>root 바로 아래 세션 폴더들, 새것(이름이 시각이라 이름 역순)부터.</summary>
        public static List<string> ListSessions(string root)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;
            foreach (string dir in Directory.GetDirectories(root))
            {
                // '.'으로 시작하는 폴더는 가져오기의 임시 · 백업 자리
                if (Path.GetFileName(dir).StartsWith(".", StringComparison.Ordinal)) continue;
                if (LooksLikeSession(dir)) result.Add(dir);
            }
            result.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));
            return result;
        }
    }
}
