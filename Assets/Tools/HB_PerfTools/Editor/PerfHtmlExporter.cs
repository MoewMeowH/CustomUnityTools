using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>
    /// 세션 하나를 외부 파일 · 네트워크 없는 .html 한 장으로. 데이터는 &lt;script type="application/json"&gt; 안의 JSON이고
    /// 그 안의 &lt; &gt; &amp; U+2028 U+2029는 JSON 유니코드 이스케이프다 (<see cref="PerfJsonBuilder"/>). 내장 JS는 innerHTML을 쓰지 않고
    /// 사용자 문자열은 textContent로만 넣는다.
    /// 상한: 이벤트 10,000건(오류 · 수동 저장 · 히치 · 씬 · Census · 녹화기 상태 먼저), 스크린샷 30장, 전체 32MB. 넘은 것은 맨 위에 생략 개수 · 범위를 적는다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfHtmlExporter
    {
        public const string FileName = "report.html";
        public const long BudgetBytes = 32L * 1024 * 1024;
        public const int MaxEvents = 10000;
        public const int MaxScreenshots = 30;
        private const string PngPrefix = "data:image/png;base64,";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal sealed class Result
        {
            public int EventsTotal, EventsKept;
            public double OmittedFromMs = double.NaN, OmittedToMs = double.NaN;
            public int ScreenshotsTotal, ScreenshotsKept, ScreenshotsFailed;
            public int HitchGroups, HitchFramesOmitted;
            public int ManualSaves, ManualFramesOmitted;
            public long Bytes;
            /// <summary>늘 넣는 것(요약 · 이벤트 · 메타 · 페이지)만으로 예산을 넘었으면 그 크기, 아니면 0</summary>
            public long BaseBytes;

            public int EventsOmitted => EventsTotal - EventsKept;

            /// <summary>페이지 맨 위에 적을 생략 알림.</summary>
            public List<string> Notices()
            {
                var list = new List<string>();
                if (BaseBytes > 0)
                    list.Add($"1초 요약 · 이벤트 · 히치 / 수동 저장 메타만으로 약 {(BaseBytes / (1024.0 * 1024.0)).ToString("0.0", Inv)} MB — 예산 32MB를 넘어 프레임 · 스크린샷은 넣지 않았습니다 (요약 · 이벤트는 빼지 않음).");
                if (EventsOmitted > 0)
                    list.Add($"이벤트 {EventsTotal.ToString(Inv)}건 중 {EventsOmitted.ToString(Inv)}건 생략 (상한 {MaxEvents.ToString(Inv)}건, 오류 · 수동 저장 · 히치 · 씬 · 녹화기 상태, 그다음 히치 · 수동 저장 구간 안, 각각 끝쪽부터 남김). " +
                             $"생략한 이벤트의 시간 범위: {Sec(OmittedFromMs)} ~ {Sec(OmittedToMs)}. 전부는 에디터 뷰어에서 봅니다.");
                if (ScreenshotsKept < ScreenshotsTotal)
                    list.Add($"스크린샷 {ScreenshotsTotal}장 중 {ScreenshotsTotal - ScreenshotsKept}장 생략 (상한 {MaxScreenshots}장 · 32MB" + (ScreenshotsFailed > 0 ? $", 읽기 실패 {ScreenshotsFailed}장" : "") + ").");
                if (HitchFramesOmitted > 0) list.Add($"히치 {HitchGroups}개 중 {HitchFramesOmitted}개는 프레임을 넣지 않음 (32MB 예산).");
                if (ManualFramesOmitted > 0) list.Add($"수동 저장 {ManualSaves}개 중 {ManualFramesOmitted}개는 프레임을 넣지 않음 (32MB 예산).");
                return list;
            }

            public string Summary() =>
                $"HTML {(Bytes / (1024.0 * 1024.0)).ToString("0.0", Inv)} MB · 이벤트 {EventsKept}/{EventsTotal} · 스크린샷 {ScreenshotsKept}/{ScreenshotsTotal}" +
                (HitchFramesOmitted + ManualFramesOmitted > 0 ? $" · 프레임 생략 {HitchFramesOmitted + ManualFramesOmitted}" : "");
        }

        public static string Save(PerfSessionData data, PerfSessionStats stats, out Result result)
        {
            string html = Build(data, stats, out result);
            string path = Path.Combine(data.Directory, FileName);
            File.WriteAllText(path, html, new UTF8Encoding(false));
            return path;
        }

        public static string Build(PerfSessionData d, PerfSessionStats s, out Result r)
        {
            r = new Result();
            var ranges = new List<KeyValuePair<double, double>>();
            foreach (var g in d.HitchGroups) ranges.Add(new KeyValuePair<double, double>(g.StartMs, g.EndMs));
            foreach (var m in d.ManualSaves)
                if (m.Meta != null) ranges.Add(new KeyValuePair<double, double>(m.Meta.startMs, m.Meta.endMs));
            var events = SelectEvents(d.EventsByTime, MaxEvents, ranges, r);
            var pauses = d.PauseIntervals();

            // 늘 넣는 것(1초 요약 · 이벤트 · 히치 / 수동 저장 메타 · 페이지)을 먼저 예산에 세고, 남은 자리에 프레임 · 스크린샷
            string summaryJson = SummaryJson(d.Summaries);
            string eventsJson = EventsJson(events);
            long used = Bytes(summaryJson) + Bytes(eventsJson) + Bytes(Template) + Bytes(Script) + 64 * 1024; // 개요 · 배너 몫
            for (int i = 0; i < d.HitchGroups.Count; i++)
            {
                int index = i;
                used += MetaBytes(mj => WriteHitchMeta(mj, d, index));
            }
            foreach (var m in d.ManualSaves) used += MetaBytes(mj => WriteManualMeta(mj, d, m));
            used += MetaBytes(mj => WriteCensus(mj, d));
            if (used > BudgetBytes) r.BaseBytes = used;

            // 히치: 메타는 늘, 프레임은 예산 안에서 앞 그룹부터
            r.HitchGroups = d.HitchGroups.Count;
            var hitchFrames = new string[d.HitchGroups.Count];
            // CPU 카운터 늦음 추정용 (예산과 무관하게 읽은 프레임 전부)
            var frameFiles = new List<List<PerfFrameRecord>>();
            for (int i = 0; i < d.HitchGroups.Count; i++)
            {
                var frames = new List<PerfFrameRecord>();
                foreach (var c in d.HitchGroups[i].Chunks) frames.AddRange(PerfSessionReader.ReadSnapshot(c.Path, d.RecordedBeforeGpuFilter).Frames);
                frameFiles.Add(frames);
                string json = FramesJson(frames);
                long size = Bytes(json);
                if (used + size > BudgetBytes) r.HitchFramesOmitted++;
                else
                {
                    hitchFrames[i] = json;
                    used += size;
                }
            }

            r.ManualSaves = d.ManualSaves.Count;
            var manualFrames = new string[d.ManualSaves.Count];
            for (int i = 0; i < d.ManualSaves.Count; i++)
            {
                var frames = PerfSessionReader.ReadSnapshot(d.ManualSaves[i].Path, d.RecordedBeforeGpuFilter).Frames;
                frameFiles.Add(frames);
                string json = FramesJson(frames);
                long size = Bytes(json);
                if (used + size > BudgetBytes) r.ManualFramesOmitted++;
                else
                {
                    manualFrames[i] = json;
                    used += size;
                }
            }

            // 스크린샷: 앞 그룹부터 30장, 예산 안에서
            var shots = new string[d.HitchGroups.Count];
            var shotNotes = new string[d.HitchGroups.Count];
            for (int i = 0; i < d.HitchGroups.Count; i++)
            {
                string rgb = d.HitchGroups[i].ScreenshotPath;
                if (rgb == null) continue;
                r.ScreenshotsTotal++;
                if (r.ScreenshotsKept >= MaxScreenshots) continue;
                var img = PerfScreenshotConverter.Read(rgb, out string error);
                if (img == null)
                {
                    r.ScreenshotsFailed++;
                    shotNotes[i] = "읽지 못함: " + error;
                    continue;
                }
                string uri = PngPrefix + Convert.ToBase64String(PerfScreenshotConverter.ToPng(img));
                if (used + uri.Length > BudgetBytes) continue;
                shots[i] = uri;
                used += uri.Length;
                r.ScreenshotsKept++;
                shotNotes[i] = $"{img.Width}×{img.Height}" + (img.UvStartsAtTop ? "" : " · 줄 순서를 아래 → 위로 보고 뒤집음 (이 그래픽 API에서는 방향을 확인하지 않음)");
            }

            var j = new PerfJsonBuilder();
            j.BeginObject();
            j.Field("tool", "HB_PerfTools");
            j.Field("session", d.Name);
            j.Field("generated", "HB_PerfTools " + (d.Header?.packageVersion ?? "?") + " · 만든 시각 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv));
            j.Field("anyGpu", s.GpuValidFrames > 0);
            var signals = PerfSignalStats.Compute(d);
            j.Field("anySignal", signals.AnyThermal || signals.AnyHeadroom || signals.AnyMemory);
            j.Field("eventsTotal", (long)r.EventsTotal);
            j.Key("banners").BeginArray();
            foreach (var b in Banners(d, r))
            {
                j.BeginArray().Value(b.Key).Value(b.Value).EndArray();
            }
            j.EndArray();
            j.Key("overview").BeginArray();
            foreach (var row in Overview(d, s)) j.BeginArray().Value(row[0]).Value(row[1]).EndArray();
            int lag = PerfCounterLag.EstimateSession(frameFiles, out double lagR, out int lagAgree, out int lagTotal);
            j.BeginArray().Value("CPU 카운터 늦음 (추정)").Value(PerfCounterLag.Describe(lag, lagR, lagAgree, lagTotal)).EndArray();
            foreach (var row in signals.Rows()) j.BeginArray().Value(row[0]).Value(row[1]).EndArray();
            j.EndArray();
            j.Key("segmentsHead").BeginArray();
            foreach (string h in PerfSegmentStats.Head) j.Value(h);
            j.EndArray();
            j.Field("segmentsNote", PerfSegmentStats.Note(PerfSegmentStats.DefaultWarmupSec, ""));
            j.Key("segments");
            Rows(j, PerfSegmentStats.Rows(d, PerfSegmentStats.Compute(d, PerfSegmentStats.DefaultWarmupSec, "")));
            WriteCensus(j, d);
            j.Key("notes").BeginArray();
            foreach (string n in Notes) j.Value(n);
            j.EndArray();
            // header.json 원문은 넣지 않는다 — 내장 JS가 쓰지 않고, 손상 · 조작된 원문이 데이터 블록 전체를 깨뜨릴 수 있다
            j.Key("summary").RawJson(summaryJson);
            j.Key("events").RawJson(eventsJson);
            j.Key("pauses").BeginArray();
            foreach (var p in pauses) j.BeginArray().Value(p.Start).Value(p.End).Value(p.Open).EndArray();
            j.EndArray();

            j.Key("hitches").BeginArray();
            for (int i = 0; i < d.HitchGroups.Count; i++)
            {
                var g = d.HitchGroups[i];
                j.BeginObject();
                WriteHitchMeta(j, d, i);
                j.Key("frames").RawJson(hitchFrames[i] ?? "null");
                j.Key("shot").Value(shots[i]);
                j.Field("shotNote", shotNotes[i] ?? "");
                j.Field("shotOmitted", g.ScreenshotPath != null && shots[i] == null);
                j.EndObject();
            }
            j.EndArray();

            j.Key("manual").BeginArray();
            for (int i = 0; i < d.ManualSaves.Count; i++)
            {
                j.BeginObject();
                WriteManualMeta(j, d, d.ManualSaves[i]);
                j.Key("frames").RawJson(manualFrames[i] ?? "null");
                j.EndObject();
            }
            j.EndArray();
            j.EndObject();

            var html = new StringBuilder(j.Length + Template.Length + Script.Length + 1024);
            html.Append(Template, 0, Template.IndexOf(DataMarker, StringComparison.Ordinal));
            html.Append(j.ToString());
            int afterData = Template.IndexOf(DataMarker, StringComparison.Ordinal) + DataMarker.Length;
            int scriptAt = Template.IndexOf(ScriptMarker, StringComparison.Ordinal);
            html.Append(Template, afterData, scriptAt - afterData);
            html.Append(Script);
            html.Append(Template, scriptAt + ScriptMarker.Length, Template.Length - scriptAt - ScriptMarker.Length);
            string result = html.ToString();
            r.Bytes = Bytes(result);
            return result;
        }

        private const int CensusRows = 30;
        private const int CensusRowsPerType = 10;

        /// <summary>인구 조사: 목록 표 + 라벨마다 첫 조사 → 마지막 조사 비교 (표 줄로 만들어 넣는다 — JS는 textContent로만 그림).</summary>
        private static void WriteCensus(PerfJsonBuilder j, PerfSessionData d)
        {
            j.Key("censusHead").BeginArray();
            foreach (string h in PerfCensusReport.ListHead) j.Value(h);
            j.EndArray();
            j.Key("censusList");
            Rows(j, PerfCensusReport.ListRows(d));
            j.Key("censusIncreasedHead").BeginArray();
            foreach (string h in PerfCensusReport.IncreasedHead) j.Value(h);
            j.EndArray();
            j.Key("censusDiffs").BeginArray();
            foreach (var pair in PerfCensusDiff.FirstToLastByLabel(d))
            {
                var diff = pair.Value;
                j.BeginObject();
                j.Field("title", PerfCensusReport.DiffTitle(pair.Key, diff));
                j.Key("summary");
                Rows(j, PerfCensusReport.SummaryRows(diff));
                j.Field("increasedTotal", (long)diff.Increased.Count);
                j.Key("increased");
                Rows(j, PerfCensusReport.IncreasedRows(diff, CensusRowsPerType));
                j.Key("types");
                Rows(j, PerfCensusReport.TypeRows(diff, CensusRows));
                j.EndObject();
            }
            j.EndArray();
        }

        private static void Rows(PerfJsonBuilder j, List<string[]> rows)
        {
            j.BeginArray();
            foreach (var row in rows)
            {
                j.BeginArray();
                foreach (string c in row) j.Value(c);
                j.EndArray();
            }
            j.EndArray();
        }

        private static void WriteHitchMeta(PerfJsonBuilder j, PerfSessionData d, int index)
        {
            var g = d.HitchGroups[index];
            j.Field("id", g.GroupId.ToString("D4", Inv));
            j.Field("startMs", g.StartMs).Field("endMs", g.EndMs);
            j.Field("maxWall", PerfSessionStats.GroupMaxWall(d, index));
            j.Key("chunks").BeginArray();
            foreach (var c in g.Chunks)
            {
                var m = c.Meta;
                j.BeginObject();
                if (m != null)
                {
                    j.Field("index", m.chunkIndex).Field("frameCount", m.frameCount).Field("startMs", m.startMs).Field("endMs", m.endMs)
                        .Field("endedBy", m.endedBy).Field("isContinued", m.isContinued).Field("screenshot", m.screenshot ?? "-")
                        .Field("gaps", CountsText(m.gaps));
                }
                else j.Field("index", Path.GetFileName(c.Path)).Field("endedBy", "메타를 읽지 못함").Field("gaps", "-");
                j.EndObject();
            }
            j.EndArray();
            OpenScopes(j, g.Chunks.LastOrDefault()?.Meta);
            j.Field("dropped", DroppedText(d, g.StartMs, g.EndMs));
        }

        private static void WriteManualMeta(PerfJsonBuilder j, PerfSessionData d, PerfSnapshotEntry entry)
        {
            var m = entry.Meta;
            if (m != null)
            {
                j.Field("id", m.requestId.ToString("D4", Inv)).Field("memo", m.memo ?? "").Field("requestedAtMs", m.requestedAtMs)
                    .Field("coveredSec", m.coveredSec).Field("startMs", m.startMs).Field("endMs", m.endMs).Field("frameCount", m.frameCount)
                    .Field("gaps", CountsText(m.gaps))
                    .Field("states", string.Join(" → ", d.Events.Where(e => e.kind == "manual_save" && (long)e.value == m.requestId).Select(e => e.text2)));
                OpenScopes(j, m);
                j.Field("dropped", DroppedText(d, m.startMs, m.endMs));
            }
            else j.Field("id", Path.GetFileName(entry.Path)).Field("memo", "메타를 읽지 못함").Field("requestedAtMs", 0.0);
        }

        private static long MetaBytes(Action<PerfJsonBuilder> write)
        {
            var mj = new PerfJsonBuilder();
            mj.BeginObject();
            write(mj);
            mj.EndObject();
            return Bytes(mj.ToString());
        }

        /// <summary>
        /// 상한 안에서 남길 이벤트 (시각 순으로 돌려줌). 고르는 차례: ① 먼저 남길 것(<see cref="PerfEventInfo.IsKeep"/>)
        /// ② 히치 · 수동 저장 구간(ranges) 안의 것 ③ 나머지 — 차례마다 끝쪽(새것)부터. 블랙박스라 끝나기 직전 기록을 먼저 남긴다.
        /// </summary>
        internal static List<PerfEventRecord> SelectEvents(List<PerfEventRecord> byTime, int max, List<KeyValuePair<double, double>> ranges, Result r)
        {
            r.EventsTotal = byTime.Count;
            if (byTime.Count <= max)
            {
                r.EventsKept = byTime.Count;
                return byTime;
            }
            var keep = new bool[byTime.Count];
            int kept = 0;
            for (int i = byTime.Count - 1; i >= 0 && kept < max; i--)
                if (PerfEventInfo.IsKeep(byTime[i])) { keep[i] = true; kept++; }
            for (int i = byTime.Count - 1; i >= 0 && kept < max; i--)
                if (!keep[i] && InRanges(byTime[i].raw, ranges)) { keep[i] = true; kept++; }
            for (int i = byTime.Count - 1; i >= 0 && kept < max; i--)
                if (!keep[i]) { keep[i] = true; kept++; }
            var list = new List<PerfEventRecord>(kept);
            for (int i = 0; i < byTime.Count; i++)
            {
                if (keep[i]) list.Add(byTime[i]);
                else
                {
                    if (double.IsNaN(r.OmittedFromMs)) r.OmittedFromMs = byTime[i].raw;
                    r.OmittedToMs = byTime[i].raw;
                }
            }
            r.EventsKept = kept;
            return list;
        }

        private static bool InRanges(double raw, List<KeyValuePair<double, double>> ranges)
        {
            if (ranges == null) return false;
            foreach (var range in ranges)
                if (raw >= range.Key && raw <= range.Value) return true;
            return false;
        }

        // ---- 데이터 조각 ----

        private static string SummaryJson(List<PerfSummaryRecord> sums)
        {
            var j = new PerfJsonBuilder();
            j.BeginObject();
            Column(j, "t", sums, x => x.endRaw);
            Column(j, "n", sums, x => x.n);
            Column(j, "avg", sums, x => x.wallAvg);
            Column(j, "max", sums, x => x.wallMax);
            Column(j, "p1", sums, x => x.p1LowMs);
            Column(j, "gpu", sums, x => x.gpuValidN > 0 ? x.gpuAvg : double.NaN);
            Column(j, "res", sums, x => x.resident > 0 ? x.resident / (1024.0 * 1024.0) : double.NaN);
            Column(j, "tot", sums, x => x.totalMem > 0 ? x.totalMem / (1024.0 * 1024.0) : double.NaN);
            Column(j, "gc", sums, x => x.gcUsed > 0 ? x.gcUsed / (1024.0 * 1024.0) : double.NaN);
            Column(j, "paused", sums, x => x.paused ? 1 : 0);
            Column(j, "hitch", sums, x => x.hitchN);
            // 기기 신호 (-1 = 값 없음 → null)
            Column(j, "th", sums, x => x.thermalStatus >= 0 ? x.thermalStatus : double.NaN);
            Column(j, "hr", sums, x => x.headroom >= 0 ? x.headroom : double.NaN);
            Column(j, "avail", sums, x => x.availMem >= 0 ? x.availMem / (1024.0 * 1024.0) : double.NaN);
            Column(j, "low", sums, x => x.lowMemory == 1 ? 1 : 0);
            j.EndObject();
            return j.ToString();
        }

        private static void Column<T>(PerfJsonBuilder j, string name, List<T> list, Func<T, double> value)
        {
            j.Key(name).BeginArray();
            foreach (var x in list) j.Value(value(x)); // NaN → null (표본 없음)
            j.EndArray();
        }

        private static string EventsJson(List<PerfEventRecord> events)
        {
            var j = new PerfJsonBuilder();
            j.BeginArray();
            foreach (var e in events)
                j.BeginArray().Value(e.raw).Value(e.kind).Value((long)e.tid).Value(PerfEventInfo.Describe(e)).Value(Category(e)).EndArray();
            j.EndArray();
            return j.ToString();
        }

        /// <summary>HTML 필터 · 색: e 오류, w 경고, s 씬, m Mark · 스코프, h 히치 · 수동 저장, c Census · 기기 신호, r 녹화기 상태, o 그 밖.</summary>
        private static string Category(PerfEventRecord e)
        {
            if (PerfEventInfo.IsError(e)) return "e";
            if (PerfEventInfo.IsWarning(e)) return "w";
            switch (e.kind)
            {
                case "scene": return "s";
                case "mark":
                case "scope_begin":
                case "scope_end":
                case "scope_unclosed":
                case "scope_overflow":
                case "scope_unmatched_end": return "m";
                case "hitch_chunk":
                case "manual_save":
                case "screenshot": return "h";
                case "census":
                case "census_skipped_busy":
                case "signal_state":
                case "low_memory": return "c";
                case "drop_notice":
                case "writer_lag":
                case "storage_limit":
                case "pause":
                case "resume":
                case "session_end":
                case "previous_abnormal_exit":
                case "api_wrong_thread":
                case "remote": return "r";
                default: return "o";
            }
        }

        private static string FramesJson(List<PerfFrameRecord> frames)
        {
            var j = new PerfJsonBuilder();
            j.BeginObject();
            Column(j, "raw", frames, f => f.raw);
            Column(j, "wall", frames, f => f.wall);
            Column(j, "gpu", frames, f => (f.valid & (1u << (int)PerfCounter.Gpu)) != 0 ? f.gpu : double.NaN);
            Column(j, "flags", frames, f => f.flags);
            j.EndObject();
            return j.ToString();
        }

        private static void OpenScopes(PerfJsonBuilder j, PerfSnapshotMetaRecord meta)
        {
            j.Key("openScopes").BeginArray();
            if (meta?.openScopes != null)
            {
                foreach (var o in meta.openScopes)
                    j.Value($"tid {o.tid} 깊이 {o.depth}: {o.name} ({Sec(o.startMs)}부터)" + (o.exceptionSeen ? " · 예외 뒤 닫히지 않음" : ""));
            }
            j.EndArray();
        }

        private static string CountsText(PerfCount[] counts) => counts.Length == 0 ? "-" : string.Join(", ", counts.Select(c => c.Kind + " " + c.Count.ToString(Inv)));

        private static string DroppedText(PerfSessionData d, double start, double end)
        {
            var dropped = d.DroppedInRange(start, end);
            return dropped.Count == 0 ? "" : string.Join(", ", dropped.Select(p => p.Key + " " + p.Value.ToString(Inv)));
        }

        private static IEnumerable<KeyValuePair<string, string>> Banners(PerfSessionData d, Result r)
        {
            foreach (string n in r.Notices()) yield return new KeyValuePair<string, string>("info", n);
            if (d.IsAbnormalExit)
            {
                string why = d.AbnormalKind == SessionSchema.AbnormalBackgroundEnd ? "일시정지 중 종료 (backgroundEnd) — 백그라운드에서 quitting 없이 끝남"
                    : d.AbnormalKind == SessionSchema.AbnormalForegroundAbnormal ? "비정상 종료 (foregroundAbnormal) — 크래시 · 강제 종료 추정"
                    : d.LockPresent ? "session.lock 남음 — 녹화 중이거나 비정상 종료 (다음 실행 때 판정)"
                    : "정상 종료 기록 없음 (cleanExit: false)";
                yield return new KeyValuePair<string, string>("warn", why + ". 남은 범위는 마지막 flush(최대 약 1초 전)까지, 메모리의 링 60초는 복구되지 않습니다.");
            }
            if (d.Header?.previousSession != null && d.Header.previousSession.abnormalExit)
                yield return new KeyValuePair<string, string>("info", $"앞 세션 {d.Header.previousSession.id} 비정상 종료 ({d.Header.previousSession.kind}).");
            int writeErrors = d.Events.Count(e => e.kind == "write_error");
            if (writeErrors > 0) yield return new KeyValuePair<string, string>("warn", $"쓰기 오류 {writeErrors}건 (이벤트 표의 write_error).");
            if ((d.Header != null && d.Header.storageLimitHit) || d.Events.Any(e => e.kind == "storage_limit" && e.text != "journal"))
                yield return new KeyValuePair<string, string>("warn", "저장 한도: 큰 파일(히치 · 수동 저장 · 스크린샷)을 더 쓰지 않은 구간이 있습니다.");
            if ((d.Header != null && d.Header.journalLimitHit) || d.Events.Any(e => e.kind == "storage_limit" && e.text == "journal"))
                yield return new KeyValuePair<string, string>("warn", "저장 한도: 1초 기록이 한도를 넘어 Mark · 스코프 이벤트를 버린 구간이 있습니다.");
            var drops = d.DropTotals();
            if (drops.Count > 0)
                yield return new KeyValuePair<string, string>("warn", "누락: " + string.Join(", ", drops.OrderByDescending(p => p.Value).Select(p => p.Key + " " + p.Value.ToString(Inv))));
            foreach (string w in d.Warnings) yield return new KeyValuePair<string, string>("warn", "읽기 경고: " + w);
        }

        private static List<string[]> Overview(PerfSessionData d, PerfSessionStats s)
        {
            var h = d.Header;
            var rows = new List<string[]>();
            if (h != null)
            {
                rows.Add(new[] { "시작 · 종료 (UTC)", $"{h.startedAtUtc} ~ {(string.IsNullOrEmpty(h.endedAtUtc) ? "기록 없음" : h.endedAtUtc)}" });
                rows.Add(new[] { "앱", $"{h.appId} {h.appVersion}" });
                rows.Add(new[] { "빌드", $"{h.platform} · {(h.isEditor ? "에디터 Play Mode" : h.developmentBuild ? "Development" : "릴리즈 (Development 아님)")} · Unity {h.unityVersion}" });
                if (h.device != null)
                {
                    rows.Add(new[] { "기기", $"{h.device.model} · {h.device.os}" + (h.device.apiLevel > 0 ? $" · API {h.device.apiLevel}" : "") });
                    rows.Add(new[] { "그래픽", $"{h.device.graphicsApi} · {h.device.graphicsDevice} · 화면 {h.device.screenWidth}×{h.device.screenHeight}" });
                }
            }
            rows.Add(new[] { "기록", s.DurationText() });
            rows.Add(new[] { "프레임 시간 평균 · 최대", $"{F(s.WallAvgMs)} ms ({F(s.AvgFps)} fps) · {F(s.WallMaxMs)} ms" });
            rows.Add(new[] { "1% low (근사)", s.P1LowK > 0 ? $"{F(s.P1LowApproxMs)} ms ({F(s.P1LowApproxFps)} fps) — 초별 최대 프레임 {s.P1LowK}개" : "-" });
            rows.Add(new[] { "CPU 메인 · 렌더 평균", PerfSessionStats.IfMeasured(d, PerfCounter.CpuMain, F(s.CpuMainAvgMs) + " ms") + " · " +
                                                   PerfSessionStats.IfMeasured(d, PerfCounter.CpuRender, F(s.CpuRenderAvgMs) + " ms") });
            rows.Add(new[] { "GPU 평균 · 최대", s.GpuValidFrames > 0 ? $"{F(s.GpuAvgMs)} ms · {F(s.GpuMaxMs)} ms (유효 {s.GpuValidFrames.ToString(Inv)} / {s.Frames.ToString(Inv)})" : "표본 없음" });
            rows.Add(new[] { "App Resident (처음 → 마지막, 최대)", $"{Mb(s.ResidentFirst)} → {Mb(s.ResidentLast)}, {Mb(s.ResidentMax)}" });
            rows.Add(new[] { "히치 · GC 수거", $"{s.Hitches.ToString(Inv)} · {s.GcCollects} 회" });
            return rows;
        }

        private static readonly string[] Notes =
        {
            "GPU 시간은 값이 0인 프레임과 최근 16프레임 동안 흐른 시간보다 큰(있을 수 없는) 값을 표본 없음으로 빼고 낸 값이다.",
            "1% low는 1초 요약의 초별 최대 프레임으로 낸 근사다 (한 초에 느린 프레임이 몰리면 실제보다 작게 나온다).",
            "gcUsedDelta는 관리 힙 사용량의 순증감이다 — 할당량이 아니며 GC와 겹치면 0 · 음수가 된다.",
            "카운터 값은 마지막으로 끝난 측정값이다. CPU는 개요의 'CPU 카운터 늦음'만큼 늦게 들어온 값이라, 프레임 그래프에서 끊긴 프레임의 CPU는 그만큼 뒤에 있다. GPU는 몇 프레임 늦은지 추정하지 않았다.",
            "히치 스크린샷은 히치를 감지한 직후 프레임이다.",
            "HLog 로그는 받은 시각에 놓았다 (메인 스레드에서 늦게 전달될 수 있음).",
            "히치 · 수동 저장 상세의 이벤트는 이 HTML에 넣은 이벤트 중 그 시간 범위인 것이다.",
            "CPU · Draw 등 세션 평균은 초별 평균을 프레임 수로 가중했다. 헤더에서 안 열린 카운터는 측정 안 됨으로, 일부 초만 값이 없으면 평균이 낮게 나올 수 있다.",
            "일시정지 구간(회색)은 pause · resume 이벤트로 그렸다. 재개 기록 없이 끝난 일시정지는 마지막으로 알 수 있는 시각까지다.",
            "인구 조사(Census) 크기는 Profiler.GetRuntimeMemorySizeLong이다. 공유 에셋이 여러 이름에 겹칠 수 있어 합은 참고치이고 세션 총메모리가 아니다. 크기가 전부 0인 타입은 크기 없음으로 개수만 비교했다.",
            "인구 조사는 타입마다 상위 K개 이름만 남긴다. 경계는 한쪽 조사에서 잘림 기준 이하라 실제로는 그쪽에도 있었을 수 있는 이름이다. 자동 조사는 마지막 씬 이벤트부터 지연 시간 뒤에 잡았다.",
            "기기 신호(발열 · 메모리 · 배터리)는 주기 폴링의 마지막 값이다 (발열 여유 10초 · 메모리 5초 · 배터리 10초, 발열 상태는 변화 리스너).",
        };

        private static string F(double v) => v.ToString("0.##", Inv);
        private static string Mb(long bytes) => bytes > 0 ? (bytes / (1024.0 * 1024.0)).ToString("0.#", Inv) + " MB" : "-";
        private static string Sec(double rawMs) => double.IsNaN(rawMs) ? "?" : (rawMs / 1000.0).ToString("0.0", Inv) + " s";
        private static long Bytes(string s) => s == null ? 0 : Encoding.UTF8.GetByteCount(s);

        // ---- 페이지 ----

        private const string DataMarker = "%%DATA%%";
        private const string ScriptMarker = "%%SCRIPT%%";

        private const string Template = @"<!DOCTYPE html>
<html lang=""ko"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1"">
<meta http-equiv=""Content-Security-Policy"" content=""default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'"">
<title>HB_PerfTools</title>
<style>
body{background:#1e1e1e;color:#ddd;font:13px/1.45 system-ui,sans-serif;margin:16px 24px}
h1{font-size:18px;margin:0 0 2px}h2{font-size:15px;margin:22px 0 6px;border-bottom:1px solid #444}
.sub,.hint,.cap{color:#999;font-size:12px}
.banner{padding:6px 10px;margin:4px 0;border-radius:4px}
.banner.warn{background:#4a3a12;color:#ffd98a}.banner.info{background:#1f3550;color:#bcd8ff}
table{border-collapse:collapse;margin:4px 0}td,th{border:1px solid #3a3a3a;padding:2px 8px;text-align:left;vertical-align:top}th{background:#2a2a2a}
canvas.chart{display:block;width:100%;margin:2px 0;background:#181818}
.hover{white-space:pre-wrap;font:12px monospace;color:#bbb;min-height:5em}
.bar{margin:4px 0}button,select,input{background:#2d2d2d;color:#ddd;border:1px solid #555;padding:2px 8px;margin-right:6px}
details.item{margin:3px 0;padding:2px 6px;background:#242424;border-radius:3px}summary{cursor:pointer}
img.shot{display:block;max-width:100%;margin:4px 0;border:1px solid #444}
td.k-e{color:#ff6b6b}td.k-w{color:#ffd94d}td.k-s{color:#66ff80}td.k-h{color:#ff8a65}td.k-m{color:#aaa}td.k-r{color:#bf99ff}
</style>
</head>
<body>
<div id=""app""></div>
<script type=""application/json"" id=""hbperf-data"">%%DATA%%</script>
<script>
%%SCRIPT%%
</script>
</body>
</html>
";

        // 작은따옴표만 쓴다 (C# 축자 문자열). 사용자 문자열은 textContent로만 넣는다.
        private const string Script = @"(function () {
'use strict';
var D = JSON.parse(document.getElementById('hbperf-data').textContent);
var app = document.getElementById('app');
var NL = String.fromCharCode(10);
function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = String(text); return e; }
function add(p, c) { p.appendChild(c); return c; }
function sec(v) { return typeof v === 'number' && isFinite(v) ? (v / 1000).toFixed(1) + ' s' : '-'; }
function num(v, d) { return typeof v === 'number' && isFinite(v) ? v.toFixed(d) : '-'; }
function val(v) { return v === null || v === undefined ? '-' : v; }
function lowerBound(arr, v) { var lo = 0, hi = arr.length; while (lo < hi) { var m = (lo + hi) >> 1; if (arr[m] < v) lo = m + 1; else hi = m; } return lo; }
function table(parent, head, rows) {
  var t = add(parent, el('table'));
  if (head) { var tr = add(t, el('tr')); head.forEach(function (h) { add(tr, el('th', null, h)); }); }
  rows.forEach(function (r) { var tr = add(t, el('tr')); r.forEach(function (c) { add(tr, el('td', null, c)); }); });
  return t;
}

document.title = 'HB Perf - ' + D.session;
add(app, el('h1', null, 'HB_PerfTools 세션 ' + D.session));
add(app, el('div', 'sub', D.generated));
D.banners.forEach(function (b) { add(app, el('div', 'banner ' + (b[0] === 'warn' ? 'warn' : 'info'), b[1])); });
add(app, el('h2', null, '개요'));
table(app, null, D.overview);
if (D.segments.length) {
  add(app, el('h2', null, 'Mark 구간 (' + D.segments.length + ')'));
  add(app, el('div', 'hint', D.segmentsNote));
  table(app, D.segmentsHead, D.segments);
}

// ---- 타임라인 ----
add(app, el('h2', null, '타임라인'));
add(app, el('div', 'hint', '휠: 확대 · 축소, 끌기: 이동. 빨간 띠: 히치, 파란 선: 수동 저장, 회색: 일시정지. X축은 세션 시작부터(일시정지 포함).'));
var S = D.summary, EVT = D.events.map(function (e) { return e[0]; });
var full0 = S.t.length ? Math.max(0, S.t[0] - 1000) : 0, full1 = S.t.length ? S.t[S.t.length - 1] : 1000;
if (EVT.length && EVT[EVT.length - 1] > full1) full1 = EVT[EVT.length - 1];
if (full1 <= full0) full1 = full0 + 1000;
var view = { a: full0, b: full1 };
var bar = add(app, el('div', 'bar'));
var resetBtn = add(bar, el('button', null, '전체'));
var rangeLabel = add(bar, el('span', 'hint'));
function canvas(h) { var c = add(app, el('canvas', 'chart')); c.style.height = h + 'px'; return c; }
var rows = [
  { c: canvas(130), title: '프레임 시간 (ms) - 진한 선: 초별 최대, 옅은 선: 평균', unit: 'ms', min: 33.4, refs: [16.7, 33.3, 50], lines: [{ y: S.avg, color: 'rgba(255,204,102,0.5)' }, { y: S.max, color: '#ff8c40' }] },
  { c: canvas(100), title: D.anyGpu ? 'GPU (ms) - 유효 표본이 있는 초만' : 'GPU 표본 없음 (Frame Timing Stats 꺼짐 또는 미지원)', unit: 'ms', min: 16.7, refs: [], lines: [{ y: S.gpu, color: '#b380ff' }] },
  { c: canvas(100), title: '메모리 (MB) - 주황: App Resident, 하늘: Total Used, 초록: GC Used', unit: 'MB', min: 1, refs: [], lines: [{ y: S.res, color: '#ff9933' }, { y: S.tot, color: '#66ccff' }, { y: S.gc, color: '#66ff80' }] }
];
if (D.anySignal) rows.push({ c: canvas(90), title: '기기 신호 - 선: 발열 여유 (1.0 = 스로틀 시작), 배경: 발열 상태 (노랑 light · 주황 moderate · 빨강 severe 이상), 아래 분홍: lowMemory', unit: '', min: 1.2, refs: [1.0], gap: 15000, thermal: true, lines: [{ y: S.hr, color: '#ffbf4d' }] });
var THC = [null, 'rgba(255,230,77,0.18)', 'rgba(255,153,51,0.25)', 'rgba(255,51,51,0.32)', 'rgba(255,51,51,0.32)', 'rgba(255,51,51,0.32)', 'rgba(255,51,51,0.32)'];
var lane = canvas(18);
var hover = add(app, el('div', 'hover', ' '));
var CAT = { e: '#ff4d4d', w: '#ffd94d', s: '#66ff80', h: '#ff7350', m: 'rgba(204,204,204,0.6)', c: '#4de6e6', r: '#bf99ff', o: '#bf99ff' };
var TH = ['none', 'light', 'moderate', 'severe', 'critical', 'emergency', 'shutdown'];

function prep(c) {
  var dpr = window.devicePixelRatio || 1, w = c.clientWidth, h = c.clientHeight;
  if (c.width !== Math.round(w * dpr) || c.height !== Math.round(h * dpr)) { c.width = Math.round(w * dpr); c.height = Math.round(h * dpr); }
  var g = c.getContext('2d'); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h);
  g.fillStyle = 'rgba(0,0,0,0.25)'; g.fillRect(0, 0, w, h);
  return { g: g, w: w, h: h };
}
function xOf(t, w, a, b) { return (t - a) / (b - a) * w; }
function band(p, a, b, color) { var x0 = Math.max(0, xOf(a, p.w, view.a, view.b)), x1 = Math.min(p.w, xOf(b, p.w, view.a, view.b)); if (x1 < 0 || x0 > p.w) return; p.g.fillStyle = color; p.g.fillRect(x0, 0, Math.max(1, x1 - x0), p.h); }
function drawRow(r) {
  var p = prep(r.c), g = p.g;
  var i0 = Math.max(0, lowerBound(S.t, view.a) - 1), i1 = Math.min(S.t.length, lowerBound(S.t, view.b) + 1);
  var yMax = r.min;
  r.lines.forEach(function (l) { for (var i = i0; i < i1; i++) if (l.y[i] !== null && l.y[i] * 1.1 > yMax) yMax = l.y[i] * 1.1; });
  D.pauses.forEach(function (q) { band(p, q[0], q[1], 'rgba(128,128,128,0.18)'); });
  D.hitches.forEach(function (h) { band(p, h.startMs, h.endMs, 'rgba(255,64,51,0.18)'); });
  D.manual.forEach(function (m) { band(p, m.requestedAtMs, m.requestedAtMs, 'rgba(90,153,255,0.9)'); });
  if (r.thermal) for (var k = i0; k < i1; k++) {
    var tc = S.th[k] === null ? null : THC[S.th[k]];
    if (tc) band(p, S.t[k] - 1000, S.t[k], tc);
    if (S.low[k]) { var lx0 = Math.max(0, xOf(S.t[k] - 1000, p.w, view.a, view.b)), lx1 = Math.min(p.w, xOf(S.t[k], p.w, view.a, view.b)); if (lx1 >= 0 && lx0 <= p.w) { g.fillStyle = 'rgba(255,51,204,0.9)'; g.fillRect(lx0, p.h - 4, Math.max(1, lx1 - lx0), 4); } }
  }
  g.fillStyle = 'rgba(255,255,255,0.08)';
  r.refs.forEach(function (v) { if (v < yMax) g.fillRect(0, p.h - v / yMax * p.h, p.w, 1); });
  r.lines.forEach(function (l) {
    g.strokeStyle = l.color; g.lineWidth = 1.5; g.beginPath();
    var pen = false, prevT = 0;
    for (var i = i0; i < i1; i++) {
      var v = l.y[i];
      if (v === null || (r.unit === 'ms' && S.n[i] === 0)) { pen = false; continue; }
      var x = xOf(S.t[i], p.w, view.a, view.b), y = p.h - Math.min(1, v / yMax) * p.h;
      if (pen && S.t[i] - prevT > (r.gap || 1500)) pen = false;
      if (!pen) { g.moveTo(x, y); pen = true; } else g.lineTo(x, y);
      prevT = S.t[i];
    }
    g.stroke();
  });
  g.fillStyle = 'rgba(255,255,255,0.6)'; g.font = '11px sans-serif'; g.fillText(r.title, 4, 12);
  var lbl = num(yMax, 1) + ' ' + r.unit; g.fillText(lbl, p.w - g.measureText(lbl).width - 4, 12);
}
function drawLane() {
  var p = prep(lane), i0 = lowerBound(EVT, view.a), i1 = lowerBound(EVT, view.b + 0.001);
  for (var i = i0; i < i1; i++) { p.g.fillStyle = CAT[D.events[i][4]] || '#ccc'; p.g.fillRect(Math.floor(xOf(EVT[i], p.w, view.a, view.b)), 0, 1, p.h); }
}
function redraw() { rows.forEach(drawRow); drawLane(); rangeLabel.textContent = ' ' + sec(view.a) + ' ~ ' + sec(view.b); }
function showHover(t, width) {
  var i = lowerBound(S.t, t), txt = sec(t);
  if (i < S.t.length && S.t[i] - 1000 <= t)
    txt += '  ·  ' + S.n[i] + ' 프레임, 평균 ' + num(S.avg[i], 2) + ' ms, 최대 ' + num(S.max[i], 2) + ' ms, 1% low ' + num(S.p1[i], 2) + ' ms' +
      (S.gpu[i] !== null ? ', GPU ' + num(S.gpu[i], 2) + ' ms' : '') + ', Resident ' + num(S.res[i], 1) + ' MB, 히치 ' + S.hitch[i] +
      (S.th[i] !== null ? ', 발열 ' + (TH[S.th[i]] || S.th[i]) : '') + (S.hr[i] !== null ? ', 여유 ' + num(S.hr[i], 2) : '') +
      (S.avail[i] !== null ? ', 가용 ' + num(S.avail[i], 0) + ' MB' + (S.low[i] ? ' (lowMemory)' : '') : '') + (S.paused[i] ? ' (여기서 일시정지에 들어감)' : '');
  var tol = (view.b - view.a) / Math.max(1, width) * 3, a = lowerBound(EVT, t - tol), b = lowerBound(EVT, t + tol), lines = [txt];
  for (var k = a; k < b && k < a + 4; k++) lines.push('  ' + D.events[k][1] + ': ' + D.events[k][3]);
  if (b - a > 4) lines.push('  ... 외 ' + (b - a - 4) + '건');
  hover.textContent = lines.join(NL);
}
var drag = null;
function attach(c) {
  c.addEventListener('wheel', function (ev) {
    ev.preventDefault();
    var rect = c.getBoundingClientRect(), span = view.b - view.a, t = view.a + (ev.clientX - rect.left) / rect.width * span;
    var ns = Math.max(200, Math.min(full1 - full0, span * (ev.deltaY > 0 ? 1.25 : 0.8))), ratio = (t - view.a) / span;
    view.a = Math.max(full0, t - ratio * ns); view.b = Math.min(full1, view.a + ns); redraw();
  }, { passive: false });
  c.addEventListener('mousedown', function (ev) { drag = { x: ev.clientX, a: view.a, b: view.b, w: c.getBoundingClientRect().width }; });
  c.addEventListener('mousemove', function (ev) {
    var rect = c.getBoundingClientRect();
    if (drag) {
      var dt = -(ev.clientX - drag.x) / drag.w * (drag.b - drag.a);
      dt = Math.max(full0 - drag.a, Math.min(full1 - drag.b, dt)); view.a = drag.a + dt; view.b = drag.b + dt; redraw();
    }
    showHover(view.a + (ev.clientX - rect.left) / rect.width * (view.b - view.a), rect.width);
  });
}
window.addEventListener('mouseup', function () { drag = null; });
rows.forEach(function (r) { attach(r.c); }); attach(lane);
resetBtn.addEventListener('click', function () { view.a = full0; view.b = full1; redraw(); });
window.addEventListener('resize', redraw);

// ---- 상세 공용 ----
function frameChart(parent, f) {
  var c = add(parent, el('canvas', 'chart')); c.style.height = '140px';
  add(parent, el('div', 'cap', '프레임별 벽시계 간격 (ms) - 주황: 프레임, 보라: GPU(유효만), 빨간 눈금: 히치, 회색: 녹화기 비용 · 복귀, 초록: 씬 로드'));
  setTimeout(function () {
    var p = prep(c), g = p.g, n = f.raw.length; if (!n) return;
    var a = f.raw[0], b = Math.max(a + 1, f.raw[n - 1]), yMax = 33.4;
    for (var i = 0; i < n; i++) if (f.wall[i] * 1.1 > yMax) yMax = f.wall[i] * 1.1;
    for (i = 0; i < n; i++) {
      var x = xOf(f.raw[i], p.w, a, b);
      if (f.flags[i] & 64) { g.fillStyle = 'rgba(255,64,51,0.35)'; g.fillRect(x, 0, 1, p.h); }
      if (f.flags[i] & 143) { g.fillStyle = 'rgba(180,180,180,0.8)'; g.fillRect(x, p.h - 6, 1, 6); }
      if (f.flags[i] & 16) { g.fillStyle = 'rgba(102,255,128,0.9)'; g.fillRect(x, p.h - 6, 1, 6); }
    }
    [[f.gpu, '#b380ff'], [f.wall, '#ff8c40']].forEach(function (l) {
      g.strokeStyle = l[1]; g.lineWidth = 1.2; g.beginPath(); var pen = false;
      for (var i = 0; i < n; i++) {
        if (l[0][i] === null) { pen = false; continue; }
        var x = xOf(f.raw[i], p.w, a, b), y = p.h - Math.min(1, l[0][i] / yMax) * p.h;
        if (!pen) { g.moveTo(x, y); pen = true; } else g.lineTo(x, y);
      }
      g.stroke();
    });
    g.fillStyle = 'rgba(255,255,255,0.6)'; g.font = '11px sans-serif'; g.fillText(num(yMax, 1) + ' ms', 4, 12);
  }, 0);
}
function scopes(parent, list) {
  if (!list || !list.length) return;
  add(parent, el('div', 'cap', '열린 스코프 (그 시점)'));
  table(parent, null, list.map(function (s) { return [s]; }));
}
function eventsIn(parent, a, b, dropped) {
  var i0 = lowerBound(EVT, a), i1 = lowerBound(EVT, b + 0.001);
  add(parent, el('div', 'cap', '이 구간 이벤트 ' + (i1 - i0) + '건 (이 HTML에 넣은 이벤트를 같은 시간 축으로 맞춤)'));
  if (dropped) add(parent, el('div', 'banner warn', '이 구간 1초 요약에 누락: ' + dropped + ' - 이 구간 이벤트가 빠졌을 수 있습니다.'));
  var rows = [];
  for (var i = i0; i < i1 && rows.length < 300; i++) rows.push([D.events[i][1], sec(D.events[i][0]), D.events[i][3]]);
  if (rows.length) table(parent, ['종류', '시각', '내용'], rows);
  if (i1 - i0 > 300) add(parent, el('div', 'cap', '... 외 ' + (i1 - i0 - 300) + '건'));
}
function setShot(img, src) { if (typeof src === 'string' && src.indexOf('data:image/png;base64,') === 0) img.src = src; }

// ---- 히치 ----
add(app, el('h2', null, '히치 (' + D.hitches.length + ')'));
D.hitches.forEach(function (h) {
  var det = add(app, el('details', 'item')), built = false;
  add(det, el('summary', null, '#' + h.id + '  ' + sec(h.startMs) + '  길이 ' + num((h.endMs - h.startMs) / 1000, 1) + ' s  자기 구간 초별 최대 ' + num(h.maxWall, 0) + ' ms  청크 ' + h.chunks.length + (h.shot ? '  [화면]' : '')));
  det.addEventListener('toggle', function () {
    if (!det.open || built) return; built = true;
    table(det, ['청크', '프레임', '구간', '끝난 이유', '스크린샷 상태', '누락'], h.chunks.map(function (c) {
      return [val(c.index), val(c.frameCount), sec(c.startMs) + ' ~ ' + sec(c.endMs), val(c.endedBy) + (c.isContinued ? ' (앞 청크에서 이어짐)' : ''), val(c.screenshot), val(c.gaps)];
    }));
    if (h.frames) frameChart(det, h.frames); else add(det, el('div', 'banner info', '프레임은 크기 예산(32MB)을 넘어 넣지 않았습니다.'));
    if (h.shot) {
      add(det, el('div', 'cap', '스크린샷 - 히치 감지 직후 프레임 (히치가 난 그 프레임이 아님). ' + h.shotNote));
      var img = add(det, el('img', 'shot')); img.alt = 'hitch screenshot'; setShot(img, h.shot);
    } else if (h.shotOmitted) add(det, el('div', 'banner info', '스크린샷은 상한(30장 · 32MB)을 넘었거나 읽지 못해 넣지 않았습니다. ' + h.shotNote));
    scopes(det, h.openScopes);
    eventsIn(det, h.startMs, h.endMs, h.dropped);
  });
});

// ---- 수동 저장 ----
add(app, el('h2', null, '수동 저장 (' + D.manual.length + ')'));
D.manual.forEach(function (m) {
  var det = add(app, el('details', 'item')), built = false;
  add(det, el('summary', null, '#' + m.id + '  ' + sec(m.requestedAtMs) + '  ' + m.memo));
  det.addEventListener('toggle', function () {
    if (!det.open || built) return; built = true;
    table(det, null, [['메모', val(m.memo)], ['담긴 구간', num(m.coveredSec, 1) + ' s · ' + val(m.frameCount) + ' 프레임'], ['그때까지 누락', val(m.gaps)], ['상태', val(m.states)]]);
    if (m.frames) frameChart(det, m.frames); else add(det, el('div', 'banner info', '프레임은 크기 예산(32MB)을 넘어 넣지 않았습니다.'));
    scopes(det, m.openScopes);
    eventsIn(det, m.startMs, m.endMs, m.dropped);
  });
});

// ---- 인구 조사 ----
add(app, el('h2', null, '메모리 인구 조사 (' + D.censusList.length + ')'));
if (D.censusList.length) table(app, D.censusHead, D.censusList);
D.censusDiffs.forEach(function (c) {
  var det = add(app, el('details', 'item'));
  add(det, el('summary', null, c.title));
  table(det, ['항목', '증감'], c.summary);
  if (c.increased.length) { add(det, el('div', 'cap', '늘어난 이름 (누수 후보, 추적 타입마다 크기 · 개수 변화가 큰 순 ' + c.increased.length + ' / ' + c.increasedTotal + ', 경계 = 잘림 경계)')); table(det, D.censusIncreasedHead, c.increased); }
  if (c.types.length) { add(det, el('div', 'cap', '늘어난 타입 (전체 객체, 개수)')); table(det, ['타입', '개수'], c.types); }
});

// ---- 이벤트 ----
add(app, el('h2', null, '이벤트 (' + D.events.length + (D.eventsTotal > D.events.length ? ' / 전체 ' + D.eventsTotal : '') + ')'));
var fbar = add(app, el('div', 'bar')), sel = add(fbar, el('select'));
[['', '전체'], ['e', '오류'], ['w', '경고'], ['s', '씬'], ['m', 'Mark · 스코프'], ['h', '히치 · 수동 저장'], ['c', 'Census · 기기 신호'], ['r', '녹화기 상태']].forEach(function (o) { var op = add(sel, el('option', null, o[1])); op.value = o[0]; });
var q = add(fbar, el('input')); q.type = 'search'; q.placeholder = '찾기';
var etable = add(app, el('table')), more = add(app, el('button', null, '더 보기')), shown = 0, matches = [];
function showMore() {
  var end = Math.min(matches.length, shown + 500);
  for (; shown < end; shown++) {
    var e = D.events[matches[shown]], tr = add(etable, el('tr'));
    add(tr, el('td', 'k-' + e[4], e[1])); add(tr, el('td', null, sec(e[0]))); add(tr, el('td', null, 'tid ' + e[2])); add(tr, el('td', null, e[3]));
  }
  more.style.display = shown < matches.length ? '' : 'none';
  more.textContent = '더 보기 (' + shown + ' / ' + matches.length + ')';
}
function refilter() {
  var c = sel.value, s = q.value.toLowerCase(); matches = [];
  D.events.forEach(function (e, i) { if (c && e[4] !== c) return; if (s && (e[1] + ' ' + e[3]).toLowerCase().indexOf(s) < 0) return; matches.push(i); });
  while (etable.firstChild) etable.removeChild(etable.firstChild);
  shown = 0; showMore();
}
sel.addEventListener('change', refilter); q.addEventListener('input', refilter); more.addEventListener('click', showMore);

add(app, el('h2', null, '참고 · 한계'));
var ul = add(app, el('ul')); D.notes.forEach(function (n) { add(ul, el('li', null, n)); });

refilter();
redraw();
})();";
    }
}
