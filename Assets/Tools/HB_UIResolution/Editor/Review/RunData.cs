using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>실행 폴더 하나를 읽은 것 (manifest + items/*.json). 뷰어 · HTML 내보내기가 쓴다.</summary>
    internal sealed class RunData
    {
        internal string RunFolder;
        internal RunManifest Manifest;
        internal string ScreenshotFolder;
        internal readonly List<CaptureResult> Items = new List<CaptureResult>();
        internal readonly Dictionary<string, CaptureResult> ByKey = new Dictionary<string, CaptureResult>(StringComparer.Ordinal);
        /// <summary>읽지 못한 항목 파일 등 (열기는 계속)</summary>
        internal readonly List<string> Warnings = new List<string>();

        /// <summary>결과 폴더 아래 manifest.json이 있는 실행 폴더들, 새것부터 (runId = yyyyMMdd_HHmmss라 이름순 = 시간순).</summary>
        internal static List<string> ListRuns(string resultRoot)
        {
            var runs = new List<string>();
            if (string.IsNullOrEmpty(resultRoot) || !Directory.Exists(resultRoot))
                return runs;
            foreach (string dir in Directory.GetDirectories(resultRoot))
            {
                if (File.Exists(Path.Combine(dir, "manifest.json")))
                    runs.Add(dir);
            }
            runs.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));
            return runs;
        }

        internal static string ResultRoot(UIResolutionProfile profile)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            return Path.GetFullPath(Path.Combine(projectRoot, profile == null || string.IsNullOrEmpty(profile.resultFolder) ? "UIResolutionResults" : profile.resultFolder));
        }

        /// <summary>실행을 읽는다. manifest가 없거나 형식 번호가 다르면 null과 이유.</summary>
        internal static RunData Load(string runFolder, out string error)
        {
            error = null;
            RunManifest manifest = CaptureRunner.ReadManifest(runFolder);
            if (manifest == null)
            {
                error = "manifest.json을 읽지 못했다: " + runFolder;
                return null;
            }
            if (manifest.schemaVersion != ResultSchema.Version)
            {
                error = $"결과 형식 {manifest.schemaVersion}은 이 판({ResultSchema.Version})이 모른다: {runFolder}";
                return null;
            }
            var data = new RunData
            {
                RunFolder = runFolder,
                Manifest = manifest,
                ScreenshotFolder = string.IsNullOrEmpty(manifest.screenshotFolder) ? Path.Combine(runFolder, "screenshots") : manifest.screenshotFolder,
            };
            string items = Path.Combine(runFolder, "items");
            if (!Directory.Exists(items))
                return data;
            foreach (string file in Directory.GetFiles(items, "*.json"))
            {
                CaptureResult r;
                try
                {
                    r = JsonUtility.FromJson<CaptureResult>(File.ReadAllText(file, Encoding.UTF8));
                }
                catch (Exception e)
                {
                    data.Warnings.Add($"{Path.GetFileName(file)}: {e.Message}");
                    continue;
                }
                if (r == null || string.IsNullOrEmpty(r.itemKey))
                {
                    data.Warnings.Add(Path.GetFileName(file) + ": 항목 키가 없다");
                    continue;
                }
                if (r.schemaVersion != ResultSchema.Version)
                {
                    data.Warnings.Add($"{Path.GetFileName(file)}: 형식 {r.schemaVersion}");
                    continue;
                }
                if (data.ByKey.ContainsKey(r.itemKey))
                {
                    data.Warnings.Add(Path.GetFileName(file) + ": 같은 항목 키가 또 있다 — 건너뜀");
                    continue;
                }
                data.ByKey.Add(r.itemKey, r);
                data.Items.Add(r);
            }
            data.Items.Sort((a, b) => string.CompareOrdinal(a.itemKey, b.itemKey));
            return data;
        }

        /// <summary>스크린샷 경로 (파일이 없을 수도 있다 — 공유 폴더 끊김 등).</summary>
        internal string ScreenshotPath(CaptureResult r) =>
            r == null || string.IsNullOrEmpty(r.screenshotFile) ? null : Path.Combine(ScreenshotFolder, r.screenshotFile);
    }
}
