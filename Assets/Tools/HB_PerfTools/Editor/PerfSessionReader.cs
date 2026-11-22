using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace HB.Perf.Editor
{
    // JsonUtility로 읽는 평평한 레코드 (파일 종류마다 모든 필드를 가진 클래스 하나 — 없는 필드는 기본값).
    // 필드 이름은 세션 파일 키와 같아야 한다.
#pragma warning disable 0649
    [Serializable]
    internal sealed class PerfSummaryRecord
    {
        public double t, endRaw;
        public int n;
        public float wallAvg, wallMax, p1LowMs, cpuMainAvg, cpuMainMax, cpuRenderAvg, cpuRenderMax, gpuAvg, gpuMax;
        public int gpuValidN;
        public float drawAvg, setPassAvg;
        public long totalMem, gcUsed, gcUsedDelta, resident, rtBytes;
        public int gcCollectN;
        public float gcCollectMs;
        public int hitchN, carriedOverEvents;
        public float flushLagMs;
        public bool paused;
    }

    [Serializable]
    internal sealed class PerfEventRecord
    {
        public string kind;
        public long seq;
        public double raw, act;
        public int tid;
        public string text, text2;
        public bool truncated;
        public double value;
    }

    [Serializable]
    internal sealed class PerfFrameRecord
    {
        public long f;
        public double raw, act;
        public float wall, cpuMain, cpuRender, cpuTotal, gpu, waitFps, waitPresent, gcMs;
        public int draw, batches, setPass;
        public long tris, verts, total, gcUsed, gcRes, resident, rt;
        public uint valid;
        public int flags;
    }

    [Serializable]
    internal sealed class PerfOpenScopeRecord
    {
        public string name;
        public double startMs;
        public int tid, depth;
        public bool exceptionSeen;
    }

    [Serializable]
    internal sealed class PerfSnapshotMetaRecord
    {
        public bool meta;
        public int groupId, chunkIndex;
        public bool isContinued;
        public string endedBy, screenshot;
        public long captureFrameIndex;
        public float captureCpuMs;
        public int requestId;
        public string memo;
        public double requestedAtMs, coveredSec, startMs, endMs;
        public int frameCount;
        public PerfOpenScopeRecord[] openScopes;
    }

    [Serializable]
    internal sealed class PerfPreviousSessionRecord
    {
        public string id, kind;
        public bool abnormalExit;
    }

    [Serializable]
    internal sealed class PerfHeaderRecord
    {
        public int schemaVersion;
        public string packageVersion, sessionId, startedAtUtc, endedAtUtc, unityVersion, appId, appVersion, platform, counterAttribution;
        public bool isEditor, developmentBuild, cleanExit, storageLimitHit;
        public long frames, hitches;
        public int ringCapacity, hitchChunkCapacity;
        public PerfPreviousSessionRecord previousSession;
    }

    [Serializable]
    internal sealed class PerfAbnormalExitRecord
    {
        public int schemaVersion;
        public string kind, detectedAtUtc, detectedBySession;
        public double lastFlushT;
    }
#pragma warning restore 0649

    /// <summary>세션 폴더 하나를 읽은 결과 (1단계: 저널 · 파일 목록. 히치 · 수동 저장 상세는 <see cref="PerfSessionReader.ReadSnapshot"/>).</summary>
    internal sealed class PerfSessionData
    {
        public string Directory;
        public string HeaderJson;
        public PerfHeaderRecord Header;
        public PerfAbnormalExitRecord AbnormalExit;
        public bool LockPresent;
        public readonly List<PerfSummaryRecord> Summaries = new List<PerfSummaryRecord>();
        public readonly List<PerfEventRecord> Events = new List<PerfEventRecord>();
        public readonly List<string> HitchFiles = new List<string>();
        public readonly List<string> ScreenshotFiles = new List<string>();
        public readonly List<string> ManualFiles = new List<string>();
        /// <summary>읽다 버린 줄 · 빠진 파일 (경고 배너용)</summary>
        public readonly List<string> Warnings = new List<string>();

        /// <summary>abnormal_exit.json · session.lock 존재 · cleanExit: false 중 하나면 비정상 종료.</summary>
        public bool IsAbnormalExit => AbnormalExit != null || LockPresent || Header == null || !Header.cleanExit;

        /// <summary>abnormal_exit.json의 종류 (backgroundEnd · foregroundAbnormal), 없으면 null</summary>
        public string AbnormalKind => AbnormalExit?.kind;
    }

    internal sealed class PerfSnapshotData
    {
        public PerfSnapshotMetaRecord Meta;
        public readonly List<PerfFrameRecord> Frames = new List<PerfFrameRecord>();
        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// 세션 파일 최소 읽기 (에디터 전용). NDJSON은 줄 단위로 흘려 읽는다. 마지막 줄이 잘렸거나 파싱이 안 되면 그 줄만 버리고 경고,
    /// 앞 레코드는 모두 읽는다. 중간 손상 줄은 앞뒤 시각과 함께 경고에 남긴다. 메모리에만 있던 링 전 해상도는 복구 대상이 아니다.
    /// </summary>
    internal static class PerfSessionReader
    {
        public static PerfSessionData Read(string sessionDir)
        {
            var data = new PerfSessionData { Directory = sessionDir };

            string headerPath = Path.Combine(sessionDir, SessionSchema.HeaderFile);
            if (File.Exists(headerPath))
            {
                data.HeaderJson = File.ReadAllText(headerPath, Encoding.UTF8);
                data.Header = TryParse<PerfHeaderRecord>(data.HeaderJson);
                if (data.Header == null) data.Warnings.Add("header.json을 읽을 수 없음");
            }
            else
            {
                data.Warnings.Add("header.json 없음");
            }

            data.LockPresent = File.Exists(Path.Combine(sessionDir, SessionSchema.LockFile));
            string abnormalPath = Path.Combine(sessionDir, SessionSchema.AbnormalExitFile);
            if (File.Exists(abnormalPath)) data.AbnormalExit = TryParse<PerfAbnormalExitRecord>(File.ReadAllText(abnormalPath, Encoding.UTF8));

            ReadNdjson(Path.Combine(sessionDir, SessionSchema.SummaryFile), data.Summaries, data.Warnings, r => r.t, "s");
            ReadNdjson(Path.Combine(sessionDir, SessionSchema.EventsFile), data.Events, data.Warnings, r => r.raw, "ms");

            ListFiles(Path.Combine(sessionDir, SessionSchema.HitchFolder), "*.ndjson", data.HitchFiles);
            ListFiles(Path.Combine(sessionDir, SessionSchema.HitchFolder), "*" + SessionSchema.ScreenshotExtension, data.ScreenshotFiles);
            ListFiles(Path.Combine(sessionDir, SessionSchema.ManualFolder), "*.ndjson", data.ManualFiles);
            return data;
        }

        /// <summary>히치 청크 · 수동 저장 파일: 첫 줄 메타, 다음 줄부터 프레임.</summary>
        public static PerfSnapshotData ReadSnapshot(string path)
        {
            var data = new PerfSnapshotData();
            bool first = true;
            ForEachLine(path, data.Warnings, (line, lineNo, isLast) =>
            {
                if (first)
                {
                    first = false;
                    data.Meta = TryParse<PerfSnapshotMetaRecord>(line);
                    if (data.Meta == null || !data.Meta.meta) data.Warnings.Add($"{Path.GetFileName(path)}: 첫 줄 메타를 읽을 수 없음");
                    return true;
                }
                var frame = TryParse<PerfFrameRecord>(line);
                if (frame == null) return false;
                data.Frames.Add(frame);
                return true;
            });
            return data;
        }

        /// <summary>줄마다 T로 읽어 list에 더한다. timeOf는 손상 줄 앞뒤 시각 표시용.</summary>
        public static void ReadNdjson<T>(string path, List<T> list, List<string> warnings, Func<T, double> timeOf, string timeUnit) where T : class
        {
            if (!File.Exists(path))
            {
                warnings.Add(Path.GetFileName(path) + " 없음");
                return;
            }

            int badLine = -1;
            double badBefore = double.NaN;
            ForEachLine(path, warnings, (line, lineNo, isLast) =>
            {
                var record = TryParse<T>(line);
                if (record == null) return false;
                if (badLine >= 0)
                {
                    warnings.Add($"{Path.GetFileName(path)}: {badLine}번째 줄 손상 — 버림 (앞 {Format(badBefore)}{timeUnit} ~ 뒤 {Format(timeOf(record))}{timeUnit})");
                    badLine = -1;
                }
                list.Add(record);
                return true;
            }, (lineNo, isLast) =>
            {
                if (isLast) return;
                if (badLine >= 0) warnings.Add($"{Path.GetFileName(path)}: {badLine}번째 줄 손상 — 버림");
                badLine = lineNo;
                badBefore = list.Count > 0 ? timeOf(list[list.Count - 1]) : double.NaN;
            });
            if (badLine >= 0) warnings.Add($"{Path.GetFileName(path)}: {badLine}번째 줄 손상 — 버림 (앞 {Format(badBefore)}{timeUnit} 이후)");
        }

        private static string Format(double v) => double.IsNaN(v) ? "?" : v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// 줄 단위로 흘려 읽는다. onLine이 false를 돌려주면 손상 줄: 마지막 줄이면 "마지막 줄 잘림" 경고, 아니면 onBad로 넘긴다.
        /// </summary>
        private static void ForEachLine(string path, List<string> warnings, Func<string, int, bool, bool> onLine, Action<int, bool> onBad = null)
        {
            if (!File.Exists(path))
            {
                warnings.Add(Path.GetFileName(path) + " 없음");
                return;
            }

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                string line = reader.ReadLine();
                int lineNo = 0;
                while (line != null)
                {
                    lineNo++;
                    string next = reader.ReadLine();
                    bool isLast = next == null;
                    if (line.Length > 0 && !onLine(line, lineNo, isLast))
                    {
                        if (isLast) warnings.Add($"{Path.GetFileName(path)}: 마지막 줄이 잘려 버림 ({lineNo}번째 줄)");
                        onBad?.Invoke(lineNo, isLast);
                    }
                    line = next;
                }
            }
        }

        private static T TryParse<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            string trimmed = json.Trim();
            // JsonUtility는 끝이 잘린 객체를 받아들이는 경우가 있어 모양을 먼저 본다
            if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}') return null;
            try
            {
                return JsonUtility.FromJson<T>(trimmed);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ListFiles(string dir, string pattern, List<string> into)
        {
            if (!System.IO.Directory.Exists(dir)) return;
            var files = System.IO.Directory.GetFiles(dir, pattern);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var f in files)
                if (!f.EndsWith(SessionSchema.TempSuffix, StringComparison.Ordinal)) into.Add(f);
        }
    }
}
