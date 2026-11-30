using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>census 파일 하나 (목록용). 본문은 처음 부를 때 읽어 둔다.</summary>
    internal sealed class PerfCensusEntry
    {
        public string Path;
        public int Seq;
        public string Label, Trigger;
        public double RawMs;

        private PerfCensusRecord m_Record;
        private bool m_Loaded;

        public PerfCensusRecord Load(List<string> warnings)
        {
            if (m_Loaded) return m_Record;
            m_Loaded = true;
            m_Record = PerfSessionReader.ReadCensus(Path, warnings);
            return m_Record;
        }
    }

    /// <summary>
    /// 같은 라벨의 두 인구 조사 비교. 전체는 타입 개수 증감, 추적 타입은 이름별 개수 · 크기 증감.
    /// 한쪽에만 있는 이름은 다른 쪽이 상위 K로 잘렸고 그 값이 잘림 기준 이하면 "잘림 경계"(다른 쪽에도 있었을 수 있음)로 표시한다.
    /// 공유 에셋이 여러 이름에 겹칠 수 있어 크기 합은 참고치다 — 세션 총메모리로 보지 않는다.
    /// </summary>
    internal sealed class PerfCensusDiff
    {
        public sealed class TypeDelta
        {
            public string Type;
            public int Before, After;
            public int Delta => After - Before;
        }

        public sealed class ItemDelta
        {
            public string Tracked, Name;
            public int BeforeCount, AfterCount;
            public long BeforeBytes, AfterBytes;
            /// <summary>그쪽 파일의 상위 K 안에 있었는지</summary>
            public bool InBefore, InAfter;
            /// <summary>한쪽에만 있고, 없는 쪽이 잘렸으며 값이 잘림 기준 이하 — 실제로는 그쪽에도 있었을 수 있다</summary>
            public bool Boundary;
            public int CountDelta => AfterCount - BeforeCount;
            public long BytesDelta => AfterBytes - BeforeBytes;
        }

        public sealed class TrackedDelta
        {
            public string Name;
            public int BeforeObjects, AfterObjects;
            public long BeforeBytes, AfterBytes;
            public bool SizeKnown;
            public bool BeforeTruncated, AfterTruncated;
        }

        public PerfCensusRecord Before, After;
        public readonly List<TypeDelta> Types = new List<TypeDelta>();
        public readonly List<TrackedDelta> Tracked = new List<TrackedDelta>();
        /// <summary>늘어난 이름 (누수 후보) — 크기 증가, 크기를 모르면 개수 증가가 큰 순</summary>
        public readonly List<ItemDelta> Increased = new List<ItemDelta>();
        public readonly List<ItemDelta> Decreased = new List<ItemDelta>();

        public int ObjectDelta => After.objectCount - Before.objectCount;

        public static long MemDelta(long before, long after) => before >= 0 && after >= 0 ? after - before : long.MinValue;

        public static PerfCensusDiff Compute(PerfCensusRecord before, PerfCensusRecord after)
        {
            var d = new PerfCensusDiff { Before = before, After = after };

            var types = new Dictionary<string, TypeDelta>(StringComparer.Ordinal);
            foreach (var t in before.types ?? Array.Empty<PerfCensusTypeRecord>()) Get(types, t.type).Before = t.count;
            foreach (var t in after.types ?? Array.Empty<PerfCensusTypeRecord>()) Get(types, t.type).After = t.count;
            d.Types.AddRange(types.Values.Where(t => t.Delta != 0));
            d.Types.Sort((a, b) => Math.Abs(b.Delta) != Math.Abs(a.Delta) ? Math.Abs(b.Delta).CompareTo(Math.Abs(a.Delta)) : string.CompareOrdinal(a.Type, b.Type));

            var trackedNames = new List<string>();
            foreach (var t in before.tracked ?? Array.Empty<PerfCensusTrackedRecord>()) if (!trackedNames.Contains(t.name)) trackedNames.Add(t.name);
            foreach (var t in after.tracked ?? Array.Empty<PerfCensusTrackedRecord>()) if (!trackedNames.Contains(t.name)) trackedNames.Add(t.name);

            foreach (string name in trackedNames)
            {
                var b = Find(before, name);
                var a = Find(after, name);
                d.Tracked.Add(new TrackedDelta
                {
                    Name = name,
                    BeforeObjects = b?.objects ?? 0,
                    AfterObjects = a?.objects ?? 0,
                    BeforeBytes = b?.bytes ?? 0,
                    AfterBytes = a?.bytes ?? 0,
                    SizeKnown = (b?.sizeKnown ?? false) || (a?.sizeKnown ?? false),
                    BeforeTruncated = b?.truncated ?? false,
                    AfterTruncated = a?.truncated ?? false
                });

                var items = new Dictionary<string, ItemDelta>(StringComparer.Ordinal);
                if (b?.items != null)
                    foreach (var i in b.items)
                    {
                        // 파일 이름은 256자로 잘려 같은 이름이 두 번 나올 수 있다 — 합친다 (양쪽이 같은 묶음이 되어 비교는 맞음)
                        var x = GetItem(items, name, i.name);
                        x.BeforeCount += i.count;
                        x.BeforeBytes += i.bytes;
                        x.InBefore = true;
                    }
                if (a?.items != null)
                    foreach (var i in a.items)
                    {
                        var x = GetItem(items, name, i.name);
                        x.AfterCount += i.count;
                        x.AfterBytes += i.bytes;
                        x.InAfter = true;
                    }

                foreach (var x in items.Values)
                {
                    if (!x.InBefore) x.Boundary = IsUnderCutoff(b, x.AfterCount, x.AfterBytes);
                    else if (!x.InAfter) x.Boundary = IsUnderCutoff(a, x.BeforeCount, x.BeforeBytes);
                    // 개수나 크기 중 하나라도 늘었으면 누수 후보 쪽 (크기는 줄고 개수만 는 이름도 놓치지 않게)
                    if (x.BytesDelta > 0 || x.CountDelta > 0) d.Increased.Add(x);
                    else if (x.BytesDelta < 0 || x.CountDelta < 0) d.Decreased.Add(x);
                }
            }

            Comparison<ItemDelta> bySize = (x, y) => x.BytesDelta != y.BytesDelta
                ? Math.Abs(y.BytesDelta).CompareTo(Math.Abs(x.BytesDelta))
                : Math.Abs(y.CountDelta) != Math.Abs(x.CountDelta) ? Math.Abs(y.CountDelta).CompareTo(Math.Abs(x.CountDelta)) : string.CompareOrdinal(x.Name, y.Name);
            d.Increased.Sort(bySize);
            d.Decreased.Sort(bySize);
            return d;
        }

        /// <summary>그쪽 파일이 잘렸고, 이 값이 그 파일의 정렬 기준으로 잘림 기준 이하인지 (없는 것이 잘려서일 수 있음).</summary>
        private static bool IsUnderCutoff(PerfCensusTrackedRecord side, int count, long bytes)
        {
            if (side == null || !side.truncated) return false;
            long value = side.sortedBy == SessionSchema.CensusSortedByBytes ? bytes : count;
            return value <= side.cutoff;
        }

        private static PerfCensusTrackedRecord Find(PerfCensusRecord r, string name)
        {
            if (r.tracked == null) return null;
            foreach (var t in r.tracked)
                if (t.name == name) return t;
            return null;
        }

        private static TypeDelta Get(Dictionary<string, TypeDelta> map, string type)
        {
            type = type ?? "";
            if (!map.TryGetValue(type, out var t)) map[type] = t = new TypeDelta { Type = type };
            return t;
        }

        private static ItemDelta GetItem(Dictionary<string, ItemDelta> map, string tracked, string name)
        {
            name = name ?? "";
            if (!map.TryGetValue(name, out var x)) map[name] = x = new ItemDelta { Tracked = tracked, Name = name };
            return x;
        }

        /// <summary>
        /// 라벨마다 첫 조사 → 마지막 조사 비교 (그 사이 계속 늘어난 것을 본다 — report.md · HTML). 조사가 하나뿐인 라벨 · 읽지 못한 파일은 뺀다.
        /// 바로 앞 조사와의 비교는 뷰어 Census 탭에서 한다.
        /// </summary>
        public static List<KeyValuePair<string, PerfCensusDiff>> FirstToLastByLabel(PerfSessionData d)
        {
            var result = new List<KeyValuePair<string, PerfCensusDiff>>();
            var lastByLabel = new Dictionary<string, int>();
            for (int i = 0; i < d.Censuses.Count; i++) lastByLabel[d.Censuses[i].Label ?? ""] = i;
            foreach (var pair in lastByLabel.OrderBy(p => p.Value))
            {
                int first = d.Censuses.FindIndex(c => (c.Label ?? "") == pair.Key);
                if (first == pair.Value) continue;
                var before = d.Censuses[first].Load(d.Warnings);
                var after = d.Censuses[pair.Value].Load(d.Warnings);
                if (before == null || after == null) continue;
                result.Add(new KeyValuePair<string, PerfCensusDiff>(pair.Key, Compute(before, after)));
            }
            return result;
        }

        /// <summary>entries[index]보다 앞에 있는 같은 라벨의 마지막 조사 (없으면 -1).</summary>
        public static int PreviousSameLabel(List<PerfCensusEntry> entries, int index)
        {
            for (int i = index - 1; i >= 0; i--)
                if (entries[i].Label == entries[index].Label) return i;
            return -1;
        }

        /// <summary>조사 직후(그 초와 다음 2초) 1초 요약에 GC 수거가 있었는지 — 조사 배열 할당이 부른 GC일 수 있다.</summary>
        public static int GcAfter(PerfSessionData data, double rawMs)
        {
            int n = 0;
            foreach (var s in data.Summaries)
                if (s.endRaw >= rawMs && s.endRaw - 1000.0 <= rawMs + 2000.0) n += s.gcCollectN;
            return n;
        }
    }

    /// <summary>인구 조사 표 줄 (report.md · HTML 공용 — 사용자 문자열은 그대로, 표시하는 쪽이 이스케이프한다).</summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfCensusReport
    {
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        public static readonly string[] ListHead = { "조사", "시각", "라벨", "방식", "객체 수", "비용 ms", "직후 GC" };
        public static readonly string[] IncreasedHead = { "타입", "이름", "개수", "크기 증감 KB", "비고" };

        public static List<string[]> ListRows(PerfSessionData d)
        {
            var rows = new List<string[]>();
            foreach (var c in d.Censuses)
            {
                var r = c.Load(d.Warnings);
                int gc = PerfCensusDiff.GcAfter(d, c.RawMs);
                rows.Add(new[]
                {
                    "#" + c.Seq.ToString("D4", Inv), Sec(c.RawMs), c.Label, c.Trigger,
                    r != null ? r.objectCount.ToString(Inv) : "읽기 실패",
                    r?.timing != null ? r.timing.totalMs.ToString("0.##", Inv) : "-",
                    (gc > 0 ? gc.ToString(Inv) + "회" : "-") + (r != null && r.gcCollectRan ? " (조사 전 GC.Collect 포함)" : "")
                });
            }
            return rows;
        }

        public static string DiffTitle(string label, PerfCensusDiff diff) =>
            $"{label}: #{diff.Before.seq.ToString("D4", Inv)} ({Sec(diff.Before.raw)}) → #{diff.After.seq.ToString("D4", Inv)} ({Sec(diff.After.raw)})";

        public static List<string[]> SummaryRows(PerfCensusDiff diff)
        {
            var a = diff.After;
            var b = diff.Before;
            var rows = new List<string[]> { new[] { "객체 수", Signed(diff.ObjectDelta) } };
            if (a.hasMemory && b.hasMemory && a.memory != null && b.memory != null)
            {
                rows.Add(new[] { "Resident", MbDelta(b.memory.resident, a.memory.resident) });
                rows.Add(new[] { "Total Used", MbDelta(b.memory.totalMem, a.memory.totalMem) });
                rows.Add(new[] { "GC Used", MbDelta(b.memory.gcUsed, a.memory.gcUsed) });
            }
            foreach (var t in diff.Tracked)
                rows.Add(new[]
                {
                    t.Name, $"{t.BeforeObjects.ToString(Inv)} → {t.AfterObjects.ToString(Inv)}" +
                            (t.SizeKnown ? $" · {Mb(t.BeforeBytes)} → {Mb(t.AfterBytes)}" : " · 크기 없음") +
                            (t.BeforeTruncated || t.AfterTruncated ? " · 상위 K로 잘림" : "")
                });
            return rows;
        }

        /// <summary>
        /// 늘어난 이름: 추적 타입마다 상위 perType개 (한 목록에 섞으면 크기를 모르는 타입의 개수 증가가 크기 있는 항목 뒤로 밀려 잘린다).
        /// 타입 안에서는 크기 변화, 같으면 개수 변화가 큰 순.
        /// </summary>
        public static List<string[]> IncreasedRows(PerfCensusDiff diff, int perType) =>
            diff.Increased.GroupBy(x => x.Tracked).SelectMany(g => g.Take(perType)).Select(x => new[]
            {
                x.Tracked, x.Name, $"{x.BeforeCount.ToString(Inv)} → {x.AfterCount.ToString(Inv)}",
                x.BeforeBytes > 0 || x.AfterBytes > 0 ? (x.BytesDelta / 1024.0).ToString("0.#", Inv) : "-",
                x.Boundary ? "경계" : ""
            }).ToList();

        public static List<string[]> TypeRows(PerfCensusDiff diff, int max) =>
            diff.Types.Where(t => t.Delta > 0).Take(max)
                .Select(t => new[] { t.Type, $"{t.Before.ToString(Inv)} → {t.After.ToString(Inv)} ({Signed(t.Delta)})" }).ToList();

        private static string Signed(long v) => (v > 0 ? "+" : "") + v.ToString(Inv);
        private static string Sec(double rawMs) => (rawMs / 1000.0).ToString("0.0", Inv) + " s";
        private static string Mb(long bytes) => bytes > 0 ? (bytes / (1024.0 * 1024.0)).ToString("0.#", Inv) + " MB" : "-";

        private static string MbDelta(long before, long after)
        {
            long delta = PerfCensusDiff.MemDelta(before, after);
            if (delta == long.MinValue) return "-";
            return (delta > 0 ? "+" : "") + (delta / (1024.0 * 1024.0)).ToString("0.#", Inv) + " MB";
        }
    }

    /// <summary>1초 요약의 기기 신호 요약 (-1은 값 없음으로 뺀다).</summary>
    internal sealed class PerfSignalStats
    {
        public bool AnyThermal, AnyHeadroom, AnyMemory, AnyBattery;
        public int ThermalMax = -1;
        /// <summary>발열 상태별 초 수 (요약 줄 수, 0~6)</summary>
        public readonly int[] ThermalSeconds = new int[7];
        public float HeadroomMin = float.MaxValue, HeadroomMax = -1;
        public long AvailMemMin = long.MaxValue, AvailMemFirst = -1, AvailMemLast = -1, MemThreshold = -1;
        public int LowMemorySeconds, TrimMax = -1;
        public float BatteryFirst = -1, BatteryLast = -1;

        public bool Any => AnyThermal || AnyHeadroom || AnyMemory || AnyBattery;

        /// <summary>뷰어 개요 · report.md · HTML 공용 [항목, 값].</summary>
        public List<string[]> Rows()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string Mb(long b) => b > 0 ? (b / (1024.0 * 1024.0)).ToString("0.#", inv) + " MB" : "-";
            var rows = new List<string[]>();
            if (AnyThermal)
            {
                string seconds = string.Join(", ", Enumerable.Range(1, 6).Where(k => ThermalSeconds[k] > 0)
                    .Select(k => SessionSchema.ThermalName(k) + " " + ThermalSeconds[k].ToString(inv) + " s"));
                rows.Add(new[] { "발열 상태 최대", SessionSchema.ThermalName(ThermalMax) + (seconds.Length > 0 ? " — " + seconds : "") });
            }
            if (AnyHeadroom)
                rows.Add(new[] { "발열 여유 (10초 예측)", $"최소 {HeadroomMin.ToString("0.###", inv)} · 최대 {HeadroomMax.ToString("0.###", inv)} (1.0 = 스로틀 시작 수준)" });
            if (AnyMemory)
            {
                rows.Add(new[] { "시스템 가용 메모리", $"{Mb(AvailMemFirst)} → {Mb(AvailMemLast)}, 최소 {Mb(AvailMemMin)} (lowMemory 기준 {Mb(MemThreshold)})" });
                rows.Add(new[] { "lowMemory · trim", $"lowMemory {LowMemorySeconds.ToString(inv)} s · 최대 trim 수준 {(TrimMax >= 0 ? TrimMax.ToString(inv) : "-")}" });
            }
            if (AnyBattery)
                rows.Add(new[] { "배터리", $"{(BatteryFirst * 100).ToString("0", inv)}% → {(BatteryLast * 100).ToString("0", inv)}%" });
            return rows;
        }

        public static PerfSignalStats Compute(PerfSessionData data)
        {
            var s = new PerfSignalStats();
            foreach (var r in data.Summaries)
            {
                if (r.thermalStatus >= 0)
                {
                    s.AnyThermal = true;
                    s.ThermalMax = Math.Max(s.ThermalMax, r.thermalStatus);
                    if (r.thermalStatus < s.ThermalSeconds.Length) s.ThermalSeconds[r.thermalStatus]++;
                }
                if (r.headroom >= 0)
                {
                    s.AnyHeadroom = true;
                    s.HeadroomMin = Math.Min(s.HeadroomMin, r.headroom);
                    s.HeadroomMax = Math.Max(s.HeadroomMax, r.headroom);
                }
                if (r.availMem >= 0)
                {
                    s.AnyMemory = true;
                    s.AvailMemMin = Math.Min(s.AvailMemMin, r.availMem);
                    if (s.AvailMemFirst < 0) s.AvailMemFirst = r.availMem;
                    s.AvailMemLast = r.availMem;
                    if (r.memThreshold >= 0) s.MemThreshold = r.memThreshold;
                    if (r.lowMemory == 1) s.LowMemorySeconds++;
                    s.TrimMax = Math.Max(s.TrimMax, r.trimLevel);
                }
                if (r.battery >= 0)
                {
                    s.AnyBattery = true;
                    if (s.BatteryFirst < 0) s.BatteryFirst = r.battery;
                    s.BatteryLast = r.battery;
                }
            }
            return s;
        }
    }
}
