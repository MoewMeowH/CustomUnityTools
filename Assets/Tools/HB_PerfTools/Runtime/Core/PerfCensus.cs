using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace HB.Perf
{
    /// <summary>
    /// 메모리 인구 조사 결과 한 칸 (세션에 1칸). 메인 스레드가 채워 쓰기 스레드로 넘기고, 다 쓰면(성공 · 실패 · 종료 모두) 반환한다.
    /// 추적 타입 객체는 (추적 번호, 이름, 크기) 원본 목록만 담는다 — 이름별 묶기 · 정렬 · 상위 K는 쓰기 스레드가 한다.
    /// </summary>
    internal sealed class CensusResult
    {
        private int m_InUse;

        public int Seq;
        public string Label;
        public string Trigger;
        public double RawMs, ActiveMs;
        /// <summary>자동 조사의 지연(초) — 마지막 씬 전환부터 센 값. 수동이면 0</summary>
        public double DelaySeconds;
        public bool GcCollectRan;
        public float GcMs, EnumerateMs, TypeCountMs, TrackedMs, TotalMs;
        /// <summary>조사 동안 관리 힙 증가량 (GC.GetTotalMemory 차, 조사 중 수거와 겹치면 작게 나온다)</summary>
        public long AllocBytes;
        public int ObjectCount;
        public bool HasMemory;
        public long Resident, TotalMem, GcUsed;
        public int TopK;

        /// <summary>추적 타입 이름 (설정 순서) — 항목의 Track 번호가 가리킨다</summary>
        public string[] TrackedNames = Array.Empty<string>();

        // 전체 타입별 개수
        public readonly List<string> TypeNames = new List<string>(256);
        public readonly List<int> TypeCounts = new List<int>(256);

        // 추적 타입 원본 항목
        public int ItemCount;
        public int[] ItemTrack = new int[1024];
        public string[] ItemName = new string[1024];
        public long[] ItemBytes = new long[1024];

        public bool TryRent() => Interlocked.CompareExchange(ref m_InUse, 1, 0) == 0;
        public bool InUse => Volatile.Read(ref m_InUse) != 0;

        public void AddItem(int track, string name, long bytes)
        {
            if (ItemCount == ItemTrack.Length)
            {
                int size = ItemTrack.Length * 2;
                Array.Resize(ref ItemTrack, size);
                Array.Resize(ref ItemName, size);
                Array.Resize(ref ItemBytes, size);
            }
            ItemTrack[ItemCount] = track;
            ItemName[ItemCount] = name;
            ItemBytes[ItemCount] = bytes;
            ItemCount++;
        }

        public void ClearData()
        {
            Label = null;
            Trigger = null;
            TypeNames.Clear();
            TypeCounts.Clear();
            Array.Clear(ItemName, 0, ItemCount);
            ItemCount = 0;
            ObjectCount = 0;
            HasMemory = false;
        }

        /// <summary>쓰기 스레드가 다 쓰면 (finally).</summary>
        public void Release()
        {
            ClearData();
            Volatile.Write(ref m_InUse, 0);
        }
    }

    /// <summary>
    /// census/&lt;seq&gt;.json 만들기 (쓰기 스레드). 전체 타입은 개수순 전부, 추적 타입은 이름별로 묶어
    /// 크기가 0 아닌 항목이 하나라도 있으면 크기순, 전부 0이면(크기 없음) 같은 이름 개수순으로 상위 K개 + 나머지(개수 · 합계).
    /// 잘렸으면 K번째 값을 cutoff로 남긴다 — 뷰어가 경계 근처 증감을 "잘림 경계"로 표시한다.
    /// </summary>
    internal sealed class CensusFileBuilder
    {
        private sealed class Group
        {
            public string Name;
            public int Count;
            public long Bytes;
        }

        private readonly Dictionary<string, Group> m_Groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        private readonly List<Group> m_Sorted = new List<Group>(1024);
        private readonly List<int> m_TypeOrder = new List<int>(256);
        private readonly Comparison<Group> m_ByBytes = (a, b) => a.Bytes != b.Bytes ? b.Bytes.CompareTo(a.Bytes) : CompareTie(a, b);
        private readonly Comparison<Group> m_ByCount = (a, b) => a.Count != b.Count ? b.Count.CompareTo(a.Count) : CompareTie(a, b);

        private static int CompareTie(Group a, Group b) => string.CompareOrdinal(a.Name, b.Name);

        /// <summary>j에 파일 전체를 쓴다. j가 chunkChars를 넘을 때마다 onChunk(j)를 부른다 (부른 쪽이 비운다).</summary>
        public void Write(PerfJsonWriter j, CensusResult r, int chunkChars, Action<PerfJsonWriter> onChunk)
        {
            j.BeginObject()
                .Field("schemaVersion", SessionSchema.SchemaVersion)
                .Field("seq", r.Seq);
            j.Field("label", r.Label, PerfJsonWriter.MaxTextChars);
            j.Field("trigger", r.Trigger);
            j.Field("raw", r.RawMs)
                .Field("act", r.ActiveMs)
                .Field("delaySec", r.DelaySeconds);
            // 자동 조사는 마지막 씬 이벤트부터 지연을 센 뒤 잡는다 (씬이 "안정"됐는지는 보지 않음)
            j.Field("delayBasis", r.Trigger == PerfCensus.TriggerAuto ? "last_scene_event" : null);
            j.Field("gcCollectRan", r.GcCollectRan);
            j.BeginObject("timing")
                .Field("gcMs", r.GcMs)
                .Field("enumerateMs", r.EnumerateMs)
                .Field("typeCountMs", r.TypeCountMs)
                .Field("trackedMs", r.TrackedMs)
                .Field("totalMs", r.TotalMs)
                .Field("allocBytes", r.AllocBytes)
                .EndObject();
            j.Field("objectCount", r.ObjectCount);
            j.Field("hasMemory", r.HasMemory);
            j.BeginObject("memory")
                .Field("resident", r.HasMemory ? r.Resident : -1)
                .Field("totalMem", r.HasMemory ? r.TotalMem : -1)
                .Field("gcUsed", r.HasMemory ? r.GcUsed : -1)
                .EndObject();
            j.Field("topK", r.TopK);

            m_TypeOrder.Clear();
            for (int i = 0; i < r.TypeCounts.Count; i++) m_TypeOrder.Add(i);
            m_TypeOrder.Sort((a, b) => r.TypeCounts[a] != r.TypeCounts[b]
                ? r.TypeCounts[b].CompareTo(r.TypeCounts[a])
                : string.CompareOrdinal(r.TypeNames[a], r.TypeNames[b]));
            j.BeginArray("types");
            foreach (int i in m_TypeOrder)
            {
                j.NextElement().BeginObject();
                j.Field("type", r.TypeNames[i]);
                j.Field("count", r.TypeCounts[i]);
                j.EndObject();
                if (j.Length >= chunkChars) onChunk(j);
            }
            j.EndArray();

            j.BeginArray("tracked");
            for (int k = 0; k < r.TrackedNames.Length; k++)
            {
                WriteTracked(j, r, k, chunkChars, onChunk);
                if (j.Length >= chunkChars) onChunk(j);
            }
            j.EndArray();
            j.EndObject().EndLine();
        }

        private void WriteTracked(PerfJsonWriter j, CensusResult r, int track, int chunkChars, Action<PerfJsonWriter> onChunk)
        {
            m_Groups.Clear();
            m_Sorted.Clear();
            int objects = 0;
            long bytes = 0;
            bool sizeKnown = false;
            for (int i = 0; i < r.ItemCount; i++)
            {
                if (r.ItemTrack[i] != track) continue;
                string name = r.ItemName[i] ?? "";
                if (!m_Groups.TryGetValue(name, out var g))
                {
                    g = new Group { Name = name };
                    m_Groups.Add(name, g);
                    m_Sorted.Add(g);
                }
                g.Count++;
                g.Bytes += r.ItemBytes[i];
                objects++;
                bytes += r.ItemBytes[i];
                if (r.ItemBytes[i] > 0) sizeKnown = true;
            }

            m_Sorted.Sort(sizeKnown ? m_ByBytes : m_ByCount);
            int keep = Math.Min(r.TopK, m_Sorted.Count);
            bool truncated = m_Sorted.Count > keep;
            int restObjects = 0;
            long restBytes = 0;
            for (int i = keep; i < m_Sorted.Count; i++)
            {
                restObjects += m_Sorted[i].Count;
                restBytes += m_Sorted[i].Bytes;
            }

            j.NextElement().BeginObject();
            j.Field("name", r.TrackedNames[track]);
            j.Field("objects", objects)
                .Field("bytes", bytes)
                .Field("sizeKnown", sizeKnown);
            j.Field("sortedBy", sizeKnown ? SessionSchema.CensusSortedByBytes : SessionSchema.CensusSortedByCount);
            j.Field("distinctNames", m_Sorted.Count)
                .Field("truncated", truncated)
                .Field("cutoff", truncated ? (sizeKnown ? m_Sorted[keep - 1].Bytes : m_Sorted[keep - 1].Count) : 0)
                .Field("restObjects", restObjects)
                .Field("restBytes", restBytes)
                .Field("restNames", m_Sorted.Count - keep);
            j.BeginArray("items");
            for (int i = 0; i < keep; i++)
            {
                var g = m_Sorted[i];
                j.NextElement().BeginObject();
                j.Field("name", g.Name, PerfJsonWriter.MaxTextChars);
                j.Field("count", g.Count)
                    .Field("bytes", g.Bytes);
                j.EndObject();
                if (j.Length >= chunkChars) onChunk(j);
            }
            j.EndArray();
            j.EndObject();
            m_Groups.Clear();
            m_Sorted.Clear();
        }
    }

    /// <summary>쓰기 쪽 출구 (실제는 <see cref="SessionDiskWriter"/>, 시험은 가짜).</summary>
    internal interface ICensusOutput
    {
        void SubmitCensus(CensusResult result);
    }

    /// <summary>
    /// 메모리 인구 조사 (메인 스레드).
    /// <list type="bullet">
    /// <item>자동: 씬 로드 · 언로드 · 활성 씬 변경 때마다 예약을 CensusDelaySeconds 뒤(활성 시간)로 다시 잡는다 — 연속 전환은 한 번으로 합쳐진다. 라벨 auto:&lt;활성 씬&gt;.</item>
    /// <item>수동: Perf.Census(label) — 바로.</item>
    /// <item>한 프레임 안에서: FindObjectsOfTypeAll → 전체는 타입별 개수만(.name 안 부름), 추적 타입만 이름 · 크기.
    /// 그 비용이 들어가는 표본에 SelfCostCensus를 달아 히치 판정에서 뺀다.</item>
    /// <item>결과 칸이 아직 쓰기 대기 중이면 새 조사는 건너뛰고 census_skipped_busy.</item>
    /// </list>
    /// </summary>
    internal sealed class PerfCensus
    {
        public const string TriggerAuto = "auto";
        public const string TriggerManual = "manual";
        public const string AutoLabelPrefix = "auto:";

        // 설정은 세션 시작 때 한 번 복사한다 (에디터에서는 원본 에셋이라 Play 중 바뀔 수 있음)
        private readonly bool m_Auto;
        private readonly double m_DelayMs;
        private readonly bool m_GcBefore;
        private readonly int m_TopK;
        private readonly string[] m_Tracked;

        private readonly PerfRecorder m_Recorder;
        private readonly PerfClock m_Clock;
        private readonly ICensusOutput m_Output;
        private readonly CensusResult m_Slot = new CensusResult();
        private readonly Dictionary<Type, int> m_Counts = new Dictionary<Type, int>(512);
        // 타입 → 추적 번호 (-1 = 추적 안 함). 타입마다 한 번만 상속 사슬을 본다
        private readonly Dictionary<Type, int> m_TrackOf = new Dictionary<Type, int>(512);

        private double m_DueActive = double.NaN;
        private double m_LastSceneEventActive;
        private int m_Seq;

        public PerfCensus(HBPerfSettings settings, PerfRecorder recorder, PerfClock clock, ICensusOutput output)
        {
            m_Auto = settings.AutoCensusOnSceneChange;
            m_DelayMs = Math.Max(0, settings.CensusDelaySeconds) * 1000.0;
            m_GcBefore = settings.CensusGcCollectBefore;
            m_TopK = Math.Max(1, settings.CensusTopKPerType);
            m_Tracked = CleanTracked(settings.CensusTrackedTypes);
            m_Recorder = recorder;
            m_Clock = clock;
            m_Output = output;
        }

        public static string StatusFor(HBPerfSettings settings) =>
            settings.AutoCensusOnSceneChange
                ? "enabled (auto on scene change, delay " + Math.Max(0, settings.CensusDelaySeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " s)"
                : "enabled (manual only)";

        public bool HasPending => !double.IsNaN(m_DueActive);
        public double DueActive => m_DueActive;
        public int Count => m_Seq;
        internal CensusResult Slot => m_Slot;

        private static string[] CleanTracked(string[] names)
        {
            if (names == null) return Array.Empty<string>();
            var list = new List<string>(names.Length);
            foreach (var n in names)
            {
                string t = n?.Trim();
                if (!string.IsNullOrEmpty(t) && !list.Contains(t)) list.Add(t);
            }
            return list.ToArray();
        }

        /// <summary>씬 이벤트마다 (메인 스레드). 자동이 켜져 있으면 예약을 지금부터 지연 뒤로 다시 잡는다.</summary>
        public void OnSceneEvent(double activeNow)
        {
            if (!m_Auto) return;
            m_LastSceneEventActive = activeNow;
            m_DueActive = activeNow + m_DelayMs;
        }

        /// <summary>프레임마다 표본 뒤에 (메인 스레드). 예약 시각이 지났으면 자동 조사를 한다.</summary>
        public void Tick(double activeNow)
        {
            if (double.IsNaN(m_DueActive) || activeNow < m_DueActive) return;
            m_DueActive = double.NaN;
            double delay = (activeNow - m_LastSceneEventActive) / 1000.0;
            Run(AutoLabelPrefix + SceneManager.GetActiveScene().name, TriggerAuto, delay);
        }

        /// <summary>조사 한 번 (메인 스레드). 결과 칸이 쓰는 중이면 건너뛴다 (기다리지 않음).</summary>
        public bool Run(string label, string trigger, double delaySeconds = 0)
        {
            if (m_Recorder.Closed) return false;
            if (!m_Slot.TryRent())
            {
                m_Recorder.AddEvent(PerfEventKind.CensusSkippedBusy, label, trigger);
                return false;
            }

            var r = m_Slot;
            int seq = ++m_Seq;
            try
            {
                r.ClearData();
                Collect(r);
                r.Seq = seq;
                r.Label = label;
                r.Trigger = trigger;
                r.DelaySeconds = delaySeconds;
                r.RawMs = m_Clock.RawNow();
                r.ActiveMs = m_Clock.ToActive(r.RawMs);
                r.TopK = m_TopK;
                r.TrackedNames = m_Tracked;
                FillMemory(r);
            }
            catch (Exception e)
            {
                // 쓰기 스레드로 넘기기 전 실패: 칸은 여기서만 돌려줄 수 있다. 계측 실패를 게임 코드로 던지지 않는다
                r.Release();
                m_Recorder.AddPendingFlags(PerfFrameFlags.SelfCostCensus);
                m_Recorder.AddEvent(PerfEventKind.Census, label, "failed:" + e.GetType().Name, seq);
                return false;
            }

            m_Output.SubmitCensus(r);
            m_Recorder.AddPendingFlags(PerfFrameFlags.SelfCostCensus);
            m_Recorder.AddEvent(PerfEventKind.Census, label, trigger, r.Seq);
            PerfAndroidTrace.Instant("HBPerf.Census");
            return true;
        }

        /// <summary>시험용: true면 수집 중 예외를 낸다.</summary>
        internal bool ThrowInCollectForTest;

        private void Collect(CensusResult r)
        {
            if (ThrowInCollectForTest) throw new InvalidOperationException("HBPerf test: injected census failure");
            long t0 = Stopwatch.GetTimestamp();
            r.GcCollectRan = false;
            r.GcMs = 0;
            if (m_GcBefore)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                r.GcCollectRan = true;
            }
            long t1 = Stopwatch.GetTimestamp();
            long heapBefore = GC.GetTotalMemory(false);

            var all = Resources.FindObjectsOfTypeAll<Object>();
            long t2 = Stopwatch.GetTimestamp();

            m_Counts.Clear();
            for (int i = 0; i < all.Length; i++)
            {
                var o = all[i];
                if (ReferenceEquals(o, null)) continue;
                var type = o.GetType();
                m_Counts.TryGetValue(type, out int c);
                m_Counts[type] = c + 1;
            }
            long t3 = Stopwatch.GetTimestamp();

            if (m_Tracked.Length > 0)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    var o = all[i];
                    if (ReferenceEquals(o, null)) continue;
                    int track = TrackOf(o.GetType());
                    if (track < 0) continue;
                    // 크기가 0이면 "크기 없음" (빌드 · 플랫폼에 따라 0일 수 있다)
                    r.AddItem(track, o.name, Profiler.GetRuntimeMemorySizeLong(o));
                }
            }
            long t4 = Stopwatch.GetTimestamp();

            r.ObjectCount = all.Length;
            // 배열 참조는 바로 놓는다 (객체를 붙잡지 않게)
            all = null;
            foreach (var kv in m_Counts)
            {
                r.TypeNames.Add(kv.Key.FullName ?? kv.Key.Name);
                r.TypeCounts.Add(kv.Value);
            }
            m_Counts.Clear();
            r.AllocBytes = Math.Max(0, GC.GetTotalMemory(false) - heapBefore);

            double msPerTick = 1000.0 / Stopwatch.Frequency;
            r.GcMs = (float)((t1 - t0) * msPerTick);
            r.EnumerateMs = (float)((t2 - t1) * msPerTick);
            r.TypeCountMs = (float)((t3 - t2) * msPerTick);
            r.TrackedMs = (float)((t4 - t3) * msPerTick);
            r.TotalMs = (float)((Stopwatch.GetTimestamp() - t0) * msPerTick);
        }

        private int TrackOf(Type type)
        {
            if (m_TrackOf.TryGetValue(type, out int track)) return track;
            track = -1;
            for (var t = type; t != null && track < 0; t = t.BaseType)
            {
                for (int k = 0; k < m_Tracked.Length; k++)
                {
                    if (t.Name == m_Tracked[k] || t.FullName == m_Tracked[k])
                    {
                        track = k;
                        break;
                    }
                }
            }
            m_TrackOf[type] = track;
            return track;
        }

        private void FillMemory(CensusResult r)
        {
            if (m_Recorder.Ring.Count == 0) return;
            ref var s = ref m_Recorder.Ring.Latest;
            r.HasMemory = true;
            r.Resident = s.IsValid(PerfCounter.Resident) ? s.ResidentBytes : -1;
            r.TotalMem = s.IsValid(PerfCounter.TotalUsed) ? s.TotalUsedBytes : -1;
            r.GcUsed = s.IsValid(PerfCounter.GcUsed) ? s.GcUsedBytes : -1;
        }
    }
}
