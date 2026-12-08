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
        // 기기 신호 (3단계 · -1 = 값 없음). 그 전 판의 세션에는 키가 없어 초기값 -1이 남는다
        public int thermalStatus = -1;
        public float headroom = -1;
        public long availMem = -1, memThreshold = -1;
        public int lowMemory = -1, trimLevel = -1, importance = -1;
        public float battery = -1;
        public int batteryStatus = -1;
        /// <summary>이 1초의 누락 {종류: 수} (JsonUtility가 못 읽는 키 가변 객체라 따로 읽음)</summary>
        [NonSerialized] public PerfCount[] dropped = PerfJsonScan.NoCounts;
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
        /// <summary>그 시점까지의 누락 {종류: 수}</summary>
        [NonSerialized] public PerfCount[] gaps = PerfJsonScan.NoCounts;
    }

    [Serializable]
    internal sealed class PerfPreviousSessionRecord
    {
        public string id, kind;
        public bool abnormalExit;
    }

    [Serializable]
    internal sealed class PerfDeviceRecord
    {
        public string model, os, graphicsApi, graphicsDevice, graphicsVersion, processor;
        public int apiLevel, systemMemoryMB, processorCount, screenWidth, screenHeight;
        public bool uvStartsAtTop;
    }

    [Serializable]
    internal sealed class PerfCounterDefRecord
    {
        public string id, category, name, unit;
        public bool valid;
    }

    [Serializable]
    internal sealed class PerfFeaturesRecord
    {
        public string androidTrace, screenshot, thermal, thermalHeadroom, memorySignals, battery, census, remote;
        public bool asyncGpuReadback;
    }

    [Serializable]
    internal sealed class PerfHeaderRecord
    {
        public int schemaVersion;
        public string packageVersion, sessionId, startedAtUtc, endedAtUtc, unityVersion, appId, appVersion, platform, counterAttribution;
        public bool isEditor, developmentBuild, cleanExit, storageLimitHit, journalLimitHit;
        public long frames, hitches;
        public double pausedMs;
        public int ringCapacity, hitchChunkCapacity;
        public PerfPreviousSessionRecord previousSession;
        public PerfDeviceRecord device;
        public PerfCounterDefRecord[] counters;
        public PerfFeaturesRecord features;
        /// <summary>정상 종료 때 쓴 누락 합계 {종류: 수}</summary>
        [NonSerialized] public PerfCount[] dropTotals = PerfJsonScan.NoCounts;
    }

    [Serializable]
    internal sealed class PerfCensusTimingRecord
    {
        public float gcMs, enumerateMs, typeCountMs, trackedMs, totalMs;
        public long allocBytes;
    }

    [Serializable]
    internal sealed class PerfCensusMemoryRecord
    {
        public long resident = -1, totalMem = -1, gcUsed = -1;
    }

    [Serializable]
    internal sealed class PerfCensusTypeRecord
    {
        public string type;
        public int count;
    }

    [Serializable]
    internal sealed class PerfCensusItemRecord
    {
        public string name;
        public int count;
        public long bytes;
    }

    [Serializable]
    internal sealed class PerfCensusTrackedRecord
    {
        public string name, sortedBy;
        public int objects, distinctNames, restObjects, restNames;
        public long bytes, cutoff, restBytes;
        public bool sizeKnown, truncated;
        public PerfCensusItemRecord[] items;
    }

    /// <summary>census/&lt;seq&gt;.json</summary>
    [Serializable]
    internal sealed class PerfCensusRecord
    {
        public int schemaVersion, seq, objectCount, topK;
        public string label, trigger, delayBasis;
        public double raw, act, delaySec;
        public bool gcCollectRan, hasMemory;
        public PerfCensusTimingRecord timing;
        public PerfCensusMemoryRecord memory;
        public PerfCensusTypeRecord[] types;
        public PerfCensusTrackedRecord[] tracked;
    }

    [Serializable]
    internal sealed class PerfAbnormalExitRecord
    {
        public int schemaVersion;
        public string kind, detectedAtUtc, detectedBySession;
        public double lastFlushT;
    }
#pragma warning restore 0649

    /// <summary>히치 청크 · 수동 저장 파일 하나의 첫 줄 메타 (목록용 — 프레임은 고를 때 <see cref="PerfSessionReader.ReadSnapshot"/>).</summary>
    internal sealed class PerfSnapshotEntry
    {
        public string Path;
        /// <summary>첫 줄을 읽지 못하면 null</summary>
        public PerfSnapshotMetaRecord Meta;
        /// <summary>수동 저장 스크린샷 manual/&lt;id&gt;.rgb, 없으면 null (히치는 <see cref="PerfHitchGroup.ScreenshotPath"/>)</summary>
        public string ScreenshotPath;
    }

    /// <summary>일시정지 구간 (RawMs). Open이면 재개 기록 없이 끝나 End는 마지막으로 알 수 있는 시각.</summary>
    internal readonly struct PerfPauseInterval
    {
        public readonly double Start, End;
        public readonly bool Open;

        public PerfPauseInterval(double start, double end, bool open)
        {
            Start = start;
            End = end;
            Open = open;
        }
    }

    /// <summary>같은 groupId의 히치 청크들과 그 스크린샷.</summary>
    internal sealed class PerfHitchGroup
    {
        public int GroupId;
        public readonly List<PerfSnapshotEntry> Chunks = new List<PerfSnapshotEntry>();
        /// <summary>hitches/&lt;groupId&gt;.rgb, 없으면 null</summary>
        public string ScreenshotPath;
        public double StartMs => Chunks.Count > 0 && Chunks[0].Meta != null ? Chunks[0].Meta.startMs : 0;
        public double EndMs => Chunks.Count > 0 && Chunks[Chunks.Count - 1].Meta != null ? Chunks[Chunks.Count - 1].Meta.endMs : 0;
    }

    /// <summary>세션 폴더 하나를 읽은 결과: 저널 · 파일 목록 · 히치 인덱스. 히치 · 수동 저장 프레임은 <see cref="PerfSessionReader.ReadSnapshot"/>.</summary>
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
        public readonly List<PerfHitchGroup> HitchGroups = new List<PerfHitchGroup>();
        public readonly List<PerfSnapshotEntry> ManualSaves = new List<PerfSnapshotEntry>();
        public readonly List<string> CensusFiles = new List<string>();
        /// <summary>seq 순. 라벨 · 시각은 census 이벤트에서, 이벤트가 없으면 파일에서 (본문은 <see cref="PerfCensusEntry.Load"/>)</summary>
        public readonly List<PerfCensusEntry> Censuses = new List<PerfCensusEntry>();
        /// <summary>읽다 버린 줄 · 빠진 파일 (경고 배너용)</summary>
        public readonly List<string> Warnings = new List<string>();

        private List<PerfEventRecord> m_EventsByTime;

        /// <summary>abnormal_exit.json · session.lock 존재 · cleanExit: false 중 하나면 비정상 종료.</summary>
        public bool IsAbnormalExit => AbnormalExit != null || LockPresent || Header == null || !Header.cleanExit;

        /// <summary>abnormal_exit.json의 종류 (backgroundEnd · foregroundAbnormal), 없으면 null</summary>
        public string AbnormalKind => AbnormalExit?.kind;

        public string Name => System.IO.Path.GetFileName(Directory);

        /// <summary>
        /// GPU 이상값을 거르지 않던 1.2.0 전 녹화기의 세션인지 (헤더 packageVersion, 헤더 · 버전을 못 읽으면 전으로 본다).
        /// 1.2.0부터는 녹화기가 거르므로 Editor가 다시 거르지 않는다 (Editor 기준이 녹화기보다 좁아 멀쩡한 값을 버릴 수 있음).
        /// </summary>
        public bool RecordedBeforeGpuFilter =>
            !Version.TryParse(Header?.packageVersion ?? "", out var v) || v < new Version(1, 2, 0);

        /// <summary>이벤트를 raw(같은 RawMs 축) 순으로 — 같은 시각이면 seq 순. 처음 부를 때 한 번 정렬한다.</summary>
        public List<PerfEventRecord> EventsByTime
        {
            get
            {
                if (m_EventsByTime != null) return m_EventsByTime;
                m_EventsByTime = new List<PerfEventRecord>(Events);
                m_EventsByTime.Sort((a, b) => a.raw != b.raw ? a.raw.CompareTo(b.raw) : a.seq.CompareTo(b.seq));
                return m_EventsByTime;
            }
        }

        /// <summary>raw가 [startMs, endMs] 안인 이벤트의 <see cref="EventsByTime"/> 범위 [from, to).</summary>
        public void EventRange(double startMs, double endMs, out int from, out int to)
        {
            var list = EventsByTime;
            from = LowerBound(list, startMs);
            to = from;
            while (to < list.Count && list[to].raw <= endMs) to++;
        }

        /// <summary>
        /// 구간과 겹치는 1초 요약들의 누락 합계 (writer_lag 등). 스냅샷 파일에는 이벤트가 없고 events.ndjson을 시간으로 맞춰 보이므로,
        /// 이 값이 있으면 그 구간 이벤트가 빠졌을 수 있다.
        /// </summary>
        public Dictionary<string, long> DroppedInRange(double startMs, double endMs)
        {
            var result = new Dictionary<string, long>();
            foreach (var s in Summaries)
            {
                // 요약 한 줄은 endRaw에서 닫힌 약 1초 — 앞 1초를 겹침 판단에 쓴다
                if (s.endRaw < startMs || s.endRaw - 1000.0 > endMs) continue;
                foreach (var c in s.dropped)
                {
                    result.TryGetValue(c.Kind, out long n);
                    result[c.Kind] = n + c.Count;
                }
            }
            return result;
        }

        /// <summary>세션 누락 합계: 정상 종료면 header dropTotals, 아니면 1초 요약의 합.</summary>
        public Dictionary<string, long> DropTotals()
        {
            var result = new Dictionary<string, long>();
            if (Header != null && Header.cleanExit)
            {
                foreach (var c in Header.dropTotals) result[c.Kind] = c.Count;
                return result;
            }
            foreach (var s in Summaries)
            {
                foreach (var c in s.dropped)
                {
                    result.TryGetValue(c.Kind, out long n);
                    result[c.Kind] = n + c.Count;
                }
            }
            return result;
        }

        /// <summary>파일에서 알 수 있는 마지막 시각 (RawMs) — 마지막 1초 요약 · 이벤트 중 늦은 것.</summary>
        public double LastKnownRawMs
        {
            get
            {
                double last = Summaries.Count > 0 ? Summaries[Summaries.Count - 1].endRaw : 0;
                var events = EventsByTime;
                if (events.Count > 0) last = Math.Max(last, events[events.Count - 1].raw);
                return last;
            }
        }

        /// <summary>
        /// 일시정지 구간 [start, end] (RawMs) — pause · resume 이벤트로 만든다. 런타임은 일시정지에 들어갈 때 paused 요약 한 줄만 쓰고
        /// 정지 중에는 요약을 쓰지 않으므로 요약 줄로는 구간을 알 수 없다. 재개가 없으면(그대로 끝남) 끝은 마지막으로 알 수 있는 시각, Open = true.
        /// </summary>
        public List<PerfPauseInterval> PauseIntervals()
        {
            var list = new List<PerfPauseInterval>();
            double start = double.NaN;
            foreach (var e in EventsByTime)
            {
                if (e.kind == "pause")
                {
                    if (double.IsNaN(start)) start = e.raw;
                }
                else if (e.kind == "resume" && !double.IsNaN(start))
                {
                    list.Add(new PerfPauseInterval(start, e.raw, false));
                    start = double.NaN;
                }
            }
            if (!double.IsNaN(start)) list.Add(new PerfPauseInterval(start, Math.Max(start, LastKnownRawMs), true));
            return list;
        }

        /// <summary>헤더의 카운터 열림 여부. 헤더 · 그 카운터가 없으면 null (모름).</summary>
        public bool? CounterValid(PerfCounter counter)
        {
            if (Header?.counters == null) return null;
            string id = counter.ToString();
            foreach (var c in Header.counters)
                if (c.id == id) return c.valid;
            return null;
        }

        private static int LowerBound(List<PerfEventRecord> list, double raw)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (list[mid].raw < raw) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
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
                data.HeaderJson = ReadAllTextShared(headerPath, data.Warnings);
                data.Header = TryParse<PerfHeaderRecord>(data.HeaderJson);
                if (data.Header == null) data.Warnings.Add("header.json을 읽을 수 없음");
                else data.Header.dropTotals = PerfJsonScan.ReadCounts(data.HeaderJson, "dropTotals");
            }
            else
            {
                data.Warnings.Add("header.json 없음");
            }

            data.LockPresent = File.Exists(Path.Combine(sessionDir, SessionSchema.LockFile));
            string abnormalPath = Path.Combine(sessionDir, SessionSchema.AbnormalExitFile);
            if (File.Exists(abnormalPath)) data.AbnormalExit = TryParse<PerfAbnormalExitRecord>(ReadAllTextShared(abnormalPath, data.Warnings));

            ReadNdjson(Path.Combine(sessionDir, SessionSchema.SummaryFile), data.Summaries, data.Warnings, r => r.t, "s",
                (r, line) => r.dropped = PerfJsonScan.ReadCounts(line, "dropped"));
            ReadNdjson(Path.Combine(sessionDir, SessionSchema.EventsFile), data.Events, data.Warnings, r => r.raw, "ms");
            if (data.RecordedBeforeGpuFilter) DropImpossibleGpu(data.Summaries, data.Warnings);

            ListFiles(Path.Combine(sessionDir, SessionSchema.HitchFolder), "*.ndjson", data.HitchFiles);
            ListFiles(Path.Combine(sessionDir, SessionSchema.HitchFolder), "*" + SessionSchema.ScreenshotExtension, data.ScreenshotFiles);
            ListFiles(Path.Combine(sessionDir, SessionSchema.ManualFolder), "*.ndjson", data.ManualFiles);
            ListFiles(Path.Combine(sessionDir, SessionSchema.CensusFolder), "*.json", data.CensusFiles);
            BuildIndex(data);
            BuildCensusIndex(data);
            return data;
        }

        /// <summary>히치 · 수동 저장 파일의 첫 줄 메타만 읽어 목록을 만든다 (프레임은 고를 때 읽음).</summary>
        private static void BuildIndex(PerfSessionData data)
        {
            var groups = new Dictionary<int, PerfHitchGroup>();
            foreach (string path in data.HitchFiles)
            {
                var entry = new PerfSnapshotEntry { Path = path, Meta = ReadSnapshotMeta(path, data.Warnings) };
                int groupId = entry.Meta != null ? entry.Meta.groupId : GroupIdFromName(path);
                if (!groups.TryGetValue(groupId, out var group))
                {
                    group = new PerfHitchGroup { GroupId = groupId };
                    groups.Add(groupId, group);
                    data.HitchGroups.Add(group);
                }
                group.Chunks.Add(entry);
            }
            foreach (var group in data.HitchGroups)
                group.Chunks.Sort((a, b) => (a.Meta?.chunkIndex ?? 0).CompareTo(b.Meta?.chunkIndex ?? 0));
            data.HitchGroups.Sort((a, b) => a.GroupId.CompareTo(b.GroupId));

            foreach (string rgb in data.ScreenshotFiles)
            {
                int groupId = GroupIdFromName(rgb);
                if (groups.TryGetValue(groupId, out var group)) group.ScreenshotPath = rgb;
            }

            foreach (string path in data.ManualFiles)
            {
                // 스크린샷 이름은 리포트 · AI용 복사 글에 그대로 실리므로 런타임이 만드는 번호 이름일 때만 붙인다
                string rgb = System.IO.Path.ChangeExtension(path, SessionSchema.ScreenshotExtension);
                data.ManualSaves.Add(new PerfSnapshotEntry
                {
                    Path = path,
                    Meta = ReadSnapshotMeta(path, data.Warnings),
                    ScreenshotPath = GroupIdFromName(path) >= 0 && !System.IO.Path.GetFileNameWithoutExtension(path).Contains("_") && File.Exists(rgb) ? rgb : null
                });
            }
        }

        /// <summary>census 파일 목록 + census 이벤트(value = seq)로 라벨 · 시각을 붙인다. 이벤트가 없으면(누락) 그 파일만 바로 읽는다.</summary>
        private static void BuildCensusIndex(PerfSessionData data)
        {
            var bySeq = new Dictionary<int, PerfEventRecord>();
            foreach (var e in data.Events)
            {
                // 쓰기 스레드가 남긴 실패 · 건너뜀 이벤트(text2가 failed: · skipped:)가 아닌 수집 이벤트
                if (e.kind != "census" || e.text2 == null || e.text2.Contains(":")) continue;
                bySeq[(int)e.value] = e;
            }
            foreach (string path in data.CensusFiles)
            {
                int seq = GroupIdFromName(path);
                var entry = new PerfCensusEntry { Path = path, Seq = seq };
                if (bySeq.TryGetValue(seq, out var e))
                {
                    entry.Label = e.text;
                    entry.Trigger = e.text2;
                    entry.RawMs = e.raw;
                }
                else
                {
                    var record = entry.Load(data.Warnings);
                    if (record != null)
                    {
                        entry.Label = record.label;
                        entry.Trigger = record.trigger;
                        entry.RawMs = record.raw;
                    }
                }
                data.Censuses.Add(entry);
            }
            data.Censuses.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        }

        /// <summary>census 파일 하나 (한 줄 JSON). 읽지 못하면 null과 경고.</summary>
        public static PerfCensusRecord ReadCensus(string path, List<string> warnings)
        {
            string text = ReadAllTextShared(path, warnings);
            if (text == null) return null;
            var record = TryParse<PerfCensusRecord>(text);
            if (record == null) warnings.Add($"{Path.GetFileName(path)}: 읽을 수 없음");
            return record;
        }

        /// <summary>"0003_01.ndjson" · "0003.rgb" → 3. 숫자가 아니면 -1.</summary>
        private static int GroupIdFromName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            int cut = name.IndexOf('_');
            if (cut >= 0) name = name.Substring(0, cut);
            return int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int id) ? id : -1;
        }

        /// <summary>스냅샷 파일의 첫 줄(메타)만 읽는다. 읽지 못하면 null과 경고.</summary>
        public static PerfSnapshotMetaRecord ReadSnapshotMeta(string path, List<string> warnings)
        {
            string line;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                    line = reader.ReadLine();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                warnings.Add($"{Path.GetFileName(path)}: 읽을 수 없음 ({e.GetType().Name})");
                return null;
            }
            var meta = ParseMeta(line);
            if (meta == null) warnings.Add($"{Path.GetFileName(path)}: 첫 줄 메타를 읽을 수 없음");
            return meta;
        }

        private static PerfSnapshotMetaRecord ParseMeta(string line)
        {
            var meta = TryParse<PerfSnapshotMetaRecord>(line);
            if (meta == null || !meta.meta) return null;
            meta.gaps = PerfJsonScan.ReadCounts(line, "gaps");
            return meta;
        }

        /// <summary>히치 청크 · 수동 저장 파일: 첫 줄 메타, 다음 줄부터 프레임. dropImpossibleGpu = 세션의 <see cref="PerfSessionData.RecordedBeforeGpuFilter"/>.</summary>
        public static PerfSnapshotData ReadSnapshot(string path, bool dropImpossibleGpu = false)
        {
            var data = new PerfSnapshotData();
            bool first = true;
            ForEachLine(path, data.Warnings, (line, lineNo, isLast) =>
            {
                if (first)
                {
                    first = false;
                    data.Meta = ParseMeta(line);
                    if (data.Meta == null) data.Warnings.Add($"{Path.GetFileName(path)}: 첫 줄 메타를 읽을 수 없음");
                    return true;
                }
                var frame = TryParse<PerfFrameRecord>(line);
                if (frame == null) return false;
                data.Frames.Add(frame);
                return true;
            });
            if (dropImpossibleGpu) DropImpossibleGpu(data.Frames, data.Warnings, Path.GetFileName(path));
            return data;
        }

        private const uint GpuBit = 1u << (int)PerfCounter.Gpu;

        /// <summary>
        /// 1.2.0 전 녹화기가 걸러내지 못한 GPU 이상값(long.MaxValue ns · 수 초~수백 초가 한 프레임만 튐)이 든 1초 요약 줄의 GPU를 버린다.
        /// 그 초의 gpuAvg는 이미 깨져 나머지 프레임 값을 되살릴 수 없다. 상한 = 그 초의 프레임 시간 합 + GpuBoundFrames × 최대 프레임.
        /// </summary>
        internal static void DropImpossibleGpu(List<PerfSummaryRecord> summaries, List<string> warnings)
        {
            int dropped = 0;
            foreach (var r in summaries)
            {
                if (r.gpuValidN <= 0 || r.gpuMax <= (double)r.n * r.wallAvg + SessionSchema.GpuBoundFrames * (double)r.wallMax) continue;
                r.gpuValidN = 0;
                r.gpuAvg = r.gpuMax = 0;
                dropped++;
            }
            if (dropped > 0) warnings.Add($"{SessionSchema.SummaryFile}: GPU 시간이 있을 수 없는 값인 초 {dropped}개 — 그 초의 GPU 값을 버림 (1.2.0 전 녹화기)");
        }

        /// <summary>
        /// 프레임 GPU가 최근 GpuBoundFrames프레임 벽시계 합보다 크면 표본 없음으로. 파일 앞쪽처럼 앞 프레임이 모자라거나
        /// 벽시계가 0인 프레임(세션 첫 프레임)이 섞이면 벽시계가 있는 프레임 평균으로 늘려 잡고, 그런 프레임이 없으면 판정하지 않는다.
        /// </summary>
        internal static void DropImpossibleGpu(List<PerfFrameRecord> frames, List<string> warnings, string fileName)
        {
            int bound = SessionSchema.GpuBoundFrames, dropped = 0, withWall = 0;
            double sum = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                sum += frames[i].wall;
                if (frames[i].wall > 0) withWall++;
                if (i >= bound)
                {
                    sum -= frames[i - bound].wall;
                    if (frames[i - bound].wall > 0) withWall--;
                }
                var f = frames[i];
                if ((f.valid & GpuBit) == 0 || withWall == 0) continue;
                double window = sum * bound / withWall;
                if (f.gpu <= window) continue;
                f.valid &= ~GpuBit;
                f.gpu = 0;
                dropped++;
            }
            if (dropped > 0) warnings.Add($"{fileName}: GPU 시간이 있을 수 없는 값인 프레임 {dropped}개 — 표본 없음으로 읽음 (1.2.0 전 녹화기)");
        }

        /// <summary>줄마다 T로 읽어 list에 더한다. timeOf는 손상 줄 앞뒤 시각 표시용.</summary>
        public static void ReadNdjson<T>(string path, List<T> list, List<string> warnings, Func<T, double> timeOf, string timeUnit,
            Action<T, string> onParsed = null) where T : class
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
                onParsed?.Invoke(record, line);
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

        /// <summary>녹화 중인 세션은 쓰기 스레드가 파일을 바꿔 넣을 수 있다 — 읽지 못하면 null과 경고 (뷰어가 예외로 멈추지 않게).</summary>
        private static string ReadAllTextShared(string path, List<string> warnings)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                warnings.Add($"{Path.GetFileName(path)}: 읽을 수 없음 ({e.GetType().Name})");
                return null;
            }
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

            FileStream fs;
            try
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                warnings.Add($"{Path.GetFileName(path)}: 읽을 수 없음 ({e.GetType().Name})");
                return;
            }
            using (fs)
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
