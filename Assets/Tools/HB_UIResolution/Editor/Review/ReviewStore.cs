using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 확인 상태 파일 읽기 · 쓰기. 자리는 &lt;reviewFolder&gt;/&lt;대상id&gt;.json (UI마다 하나 — 여럿이 다른 UI를 확인해도 충돌이 적다).
    /// 쓸 때는 디스크를 다시 읽어 항목 단위로 합친다 (창을 연 사이 git pull로 바뀐 다른 항목을 덮지 않게).
    /// </summary>
    internal static class ReviewStore
    {
        /// <summary>대상 id → 파일 이름. 못 쓰는 글자를 '_'로 바꿨으면 원래 id 해시를 붙여 겹치지 않게 한다.</summary>
        internal static string FileNameFor(string targetId)
        {
            string id = targetId ?? string.Empty;
            var sb = new StringBuilder(id.Length);
            bool changed = id.Length == 0;
            foreach (char c in id)
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                    changed = true;
                }
            }
            // "." · ".." 같은 이름, 끝의 점(Windows가 지움)도 바꾼 것으로 본다.
            if (sb.Length > 0 && (sb[sb.Length - 1] == '.' || sb[0] == '.'))
                changed = true;
            if (sb.Length > 60)
            {
                sb.Length = 60;
                changed = true;
            }
            if (changed)
                sb.Append('_').Append(ResultWriter.Sha256(id).Substring(0, 8));
            return sb + ".json";
        }

        internal static string FolderFor(UIResolutionProfile profile)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string rel = profile == null || string.IsNullOrEmpty(profile.reviewFolder) ? "UIResolutionReview" : profile.reviewFolder;
            return Path.GetFullPath(Path.Combine(projectRoot, rel));
        }

        /// <summary>없으면 빈 파일. 형식 번호가 다르거나 읽지 못하면 null과 이유 (그 대상은 확인을 쓰지 않는다 — 덮어써서 남의 기록을 지우지 않게).</summary>
        internal static ReviewFile Load(string folder, string targetId, out string error)
        {
            error = null;
            string path = Path.Combine(folder, FileNameFor(targetId));
            if (!File.Exists(path))
                return new ReviewFile { targetId = targetId };
            ReviewFile file;
            try
            {
                file = JsonUtility.FromJson<ReviewFile>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception e)
            {
                error = $"확인 상태 파일을 읽지 못했다: {path} — {e.Message}";
                return null;
            }
            if (file == null)
            {
                error = "확인 상태 파일이 비었거나 형식이 틀리다: " + path;
                return null;
            }
            if (file.schemaVersion != ReviewSchema.Version)
            {
                error = $"확인 상태 파일 형식 {file.schemaVersion}은 이 판({ReviewSchema.Version})이 모른다: {path}";
                return null;
            }
            if (file.targetId != targetId)
            {
                error = $"확인 상태 파일의 대상({file.targetId})이 이름과 다르다: {path}";
                return null;
            }
            if (file.entries == null)
                file.entries = new List<ReviewEntry>();
            return file;
        }

        /// <summary>
        /// 바뀐 항목(<paramref name="upserts"/>)과 지울 항목(<paramref name="removals"/> = 미확인으로)을 디스크 내용에 합쳐 쓴다.
        /// 같은 itemKey는 이번 값이 이긴다. 합친 파일을 돌려준다.
        /// </summary>
        internal static ReviewFile Save(string folder, string targetId, IEnumerable<ReviewEntry> upserts, IEnumerable<string> removals)
        {
            ReviewFile disk = Load(folder, targetId, out string error);
            if (disk == null)
                throw new InvalidOperationException(error);
            ReviewFile merged = Merge(disk, upserts, removals);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, FileNameFor(targetId));
            if (merged.entries.Count == 0)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return merged;
            }
            ResultWriter.WriteAtomic(path, Encoding.UTF8.GetBytes(Serialize(merged)));
            return merged;
        }

        internal static ReviewFile Merge(ReviewFile disk, IEnumerable<ReviewEntry> upserts, IEnumerable<string> removals)
        {
            var byKey = new Dictionary<string, ReviewEntry>(StringComparer.Ordinal);
            foreach (ReviewEntry e in disk.entries)
            {
                if (e != null && !string.IsNullOrEmpty(e.itemKey))
                    byKey[e.itemKey] = e;
            }
            if (removals != null)
            {
                foreach (string key in removals)
                {
                    if (key != null)
                        byKey.Remove(key);
                }
            }
            if (upserts != null)
            {
                foreach (ReviewEntry e in upserts)
                {
                    if (e != null && !string.IsNullOrEmpty(e.itemKey))
                        byKey[e.itemKey] = e.Clone();
                }
            }
            var merged = new ReviewFile { targetId = disk.targetId };
            merged.entries.AddRange(byKey.Values);
            merged.entries.Sort((a, b) => string.CompareOrdinal(a.itemKey, b.itemKey));
            return merged;
        }

        /// <summary>정렬 · 들여쓰기 고정, 줄 끝 \n — git diff · 병합이 항목 단위로 나오게.</summary>
        internal static string Serialize(ReviewFile file) => JsonUtility.ToJson(file, true).Replace("\r\n", "\n") + "\n";

        private static string s_GitUser;

        /// <summary>git user.name (확인한 사람). 못 읽으면 빈 값. 한 번 읽어 둔다.</summary>
        internal static string Reviewer()
        {
            if (s_GitUser != null)
                return s_GitUser;
            s_GitUser = string.Empty;
            try
            {
                var psi = new ProcessStartInfo("git", "config user.name")
                {
                    WorkingDirectory = Path.GetDirectoryName(Application.dataPath),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                // macOS에서 Hub · Finder로 띄운 에디터는 PATH가 짧아 Homebrew git을 못 찾는다 — 뒤에 붙인다.
                if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
                {
                    string path = psi.EnvironmentVariables["PATH"] ?? string.Empty;
                    foreach (string extra in new[] { "/opt/homebrew/bin", "/usr/local/bin" })
                    {
                        if (Array.IndexOf(path.Split(':'), extra) < 0)
                            path = path.Length == 0 ? extra : path + ":" + extra;
                    }
                    psi.EnvironmentVariables["PATH"] = path;
                }
                using (Process p = Process.Start(psi))
                {
                    // 출력을 비동기로 읽어 시간 제한이 실제로 걸리게 한다 (ReadToEnd를 먼저 부르면 git이 멈출 때 같이 막힌다).
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(3000))
                    {
                        try { p.Kill(); } catch (Exception) { /* 이미 끝남 */ }
                        return s_GitUser;
                    }
                    if (p.ExitCode == 0 && stdout.Wait(1000))
                        s_GitUser = stdout.Result.Trim();
                    stderr.Wait(100);
                }
            }
            catch (Exception)
            {
                // git이 없거나 저장소 밖 — 빈 값
            }
            return s_GitUser;
        }
    }
}
