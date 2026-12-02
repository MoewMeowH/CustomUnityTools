using System;
using System.Collections.Generic;

namespace HB.Perf.Editor
{
    /// <summary>
    /// 1초 요약에서 낸 세션 전체 수치. 전 해상도 프레임은 히치 · 수동 저장 구간에만 있으므로
    /// 세션 1% low는 근사다 — 초마다 가장 느린 프레임(wallMax)의 느린 쪽 k개 평균 (한 초에 느린 프레임이 몰리면 실제보다 작게 나온다).
    /// </summary>
    internal sealed class PerfSessionStats
    {
        /// <summary>1초 요약 줄 수 (일시정지 · 종료 때의 부분 버킷 포함 — 초 수가 아니다)</summary>
        public int SummaryLines;
        /// <summary>세션 시작부터 마지막으로 알 수 있는 시각까지 (RawMs, 일시정지 포함)</summary>
        public double DurationMs;
        /// <summary>일시정지 합: 정상 종료면 header pausedMs, 아니면 pause · resume 이벤트로 만든 구간 합</summary>
        public double PausedMs;
        /// <summary>재개 기록 없이 끝난 일시정지가 있음 (그 끝은 마지막으로 알 수 있는 시각으로 셈)</summary>
        public bool PauseOpenAtEnd;
        public long Frames;
        public double WallAvgMs, WallMaxMs;
        public double P1LowApproxMs;
        public int P1LowK;
        public double CpuMainAvgMs, CpuMainMaxMs, CpuRenderAvgMs, CpuRenderMaxMs;
        public double GpuAvgMs, GpuMaxMs;
        public long GpuValidFrames;
        public double DrawAvg, SetPassAvg;
        public long ResidentFirst, ResidentLast, ResidentMax;
        public long TotalMemFirst, TotalMemLast, TotalMemMax;
        public long GcUsedFirst, GcUsedLast, GcUsedMax;
        public int GcCollects;
        public double GcCollectMs;
        public long Hitches;
        public double FlushLagMaxMs;
        /// <summary>타임라인 범위 (RawMs): 세션 시작(0)부터 마지막으로 알 수 있는 시각까지</summary>
        public double StartRawMs, EndRawMs;

        /// <summary>"312.4 s (일시정지 60.0 s) · 15,000 프레임" 꼴 — 뷰어 · report.md · HTML 공용.</summary>
        public string DurationText()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string text = (DurationMs / 1000.0).ToString("0.0", inv) + " s (일시정지 " + (PausedMs / 1000.0).ToString("0.0", inv) + " s";
            if (PauseOpenAtEnd) text += ", 마지막 일시정지는 재개 기록 없이 끝남";
            return text + ") · " + Frames.ToString(inv) + " 프레임";
        }

        public double P1LowApproxFps => P1LowApproxMs > 0 ? 1000.0 / P1LowApproxMs : 0;
        public double AvgFps => WallAvgMs > 0 ? 1000.0 / WallAvgMs : 0;

        public static PerfSessionStats Compute(PerfSessionData data)
        {
            var s = new PerfSessionStats();
            var maxima = new List<float>();
            double wallSum = 0, cpuMainSum = 0, cpuRenderSum = 0, gpuSum = 0, drawSum = 0, setPassSum = 0;
            s.StartRawMs = 0; // RawMs는 세션 시작부터 잰다
            s.EndRawMs = data.LastKnownRawMs;
            s.DurationMs = s.EndRawMs;
            var pauses = data.PauseIntervals();
            foreach (var p in pauses)
            {
                s.PausedMs += p.End - p.Start;
                if (p.Open) s.PauseOpenAtEnd = true;
            }
            if (data.Header != null && data.Header.cleanExit && data.Header.pausedMs > 0) s.PausedMs = data.Header.pausedMs;

            foreach (var r in data.Summaries)
            {
                s.SummaryLines++;
                s.Hitches += r.hitchN;
                s.GcCollects += r.gcCollectN;
                s.GcCollectMs += r.gcCollectMs;
                s.FlushLagMaxMs = Math.Max(s.FlushLagMaxMs, r.flushLagMs);
                Track(r.resident, ref s.ResidentFirst, ref s.ResidentLast, ref s.ResidentMax);
                Track(r.totalMem, ref s.TotalMemFirst, ref s.TotalMemLast, ref s.TotalMemMax);
                Track(r.gcUsed, ref s.GcUsedFirst, ref s.GcUsedLast, ref s.GcUsedMax);
                if (r.n <= 0) continue;

                s.Frames += r.n;
                wallSum += (double)r.wallAvg * r.n;
                cpuMainSum += (double)r.cpuMainAvg * r.n;
                cpuRenderSum += (double)r.cpuRenderAvg * r.n;
                drawSum += (double)r.drawAvg * r.n;
                setPassSum += (double)r.setPassAvg * r.n;
                s.WallMaxMs = Math.Max(s.WallMaxMs, r.wallMax);
                s.CpuMainMaxMs = Math.Max(s.CpuMainMaxMs, r.cpuMainMax);
                s.CpuRenderMaxMs = Math.Max(s.CpuRenderMaxMs, r.cpuRenderMax);
                maxima.Add(r.wallMax);
                if (r.gpuValidN > 0)
                {
                    gpuSum += (double)r.gpuAvg * r.gpuValidN;
                    s.GpuValidFrames += r.gpuValidN;
                    s.GpuMaxMs = Math.Max(s.GpuMaxMs, r.gpuMax);
                }
            }
            if (s.Frames > 0)
            {
                s.WallAvgMs = wallSum / s.Frames;
                s.CpuMainAvgMs = cpuMainSum / s.Frames;
                s.CpuRenderAvgMs = cpuRenderSum / s.Frames;
                s.DrawAvg = drawSum / s.Frames;
                s.SetPassAvg = setPassSum / s.Frames;
            }
            if (s.GpuValidFrames > 0) s.GpuAvgMs = gpuSum / s.GpuValidFrames;

            if (maxima.Count > 0)
            {
                maxima.Sort((a, b) => b.CompareTo(a));
                int k = (int)Math.Max(1, Math.Ceiling(s.Frames * 0.01));
                s.P1LowK = Math.Min(k, maxima.Count);
                double sum = 0;
                for (int i = 0; i < s.P1LowK; i++) sum += maxima[i];
                s.P1LowApproxMs = sum / s.P1LowK;
            }
            if (data.Header != null && data.Header.cleanExit) s.Hitches = Math.Max(s.Hitches, data.Header.hitches);
            return s;
        }

        /// <summary>헤더에서 그 카운터가 열리지 않았으면 "측정 안 됨", 아니면 value (요약 값 0이 측정값처럼 보이지 않게).</summary>
        public static string IfMeasured(PerfSessionData data, PerfCounter counter, string value) =>
            data.CounterValid(counter) == false ? "측정 안 됨" : value;

        /// <summary>[startMs, endMs]와 겹치는 1초 요약들의 초별 최대 프레임 중 최대 (히치 목록 표시용).</summary>
        public static float MaxWallInRange(List<PerfSummaryRecord> sums, double startMs, double endMs)
        {
            int lo = 0, hi = sums.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (sums[mid].endRaw < startMs) lo = mid + 1;
                else hi = mid;
            }
            float max = 0;
            for (int i = lo; i < sums.Count && sums[i].endRaw - 1000 <= endMs; i++) max = Math.Max(max, sums[i].wallMax);
            return max;
        }

        /// <summary>
        /// 히치 그룹의 자기 최대 프레임 (목록 순위 · 표시용). 앞 그룹이 끝난 뒤부터만 본다 —
        /// 히치가 잦으면 앞 창(HitchPreSeconds)이 앞 그룹의 히치까지 담아 같은 히치가 두 그룹에 겹쳐 보이기 때문.
        /// 한계: 1초 요약 단위라 앞 그룹 끝이 걸친 초는 포함한다 — HitchPostSeconds가 1초보다 짧거나,
        /// 앞 그룹의 청크가 슬롯 부족으로 파일에 남지 않았으면 앞 그룹 히치가 섞일 수 있다.
        /// </summary>
        public static float GroupMaxWall(PerfSessionData d, int index)
        {
            var g = d.HitchGroups[index];
            double start = g.StartMs;
            if (index > 0) start = Math.Max(start, d.HitchGroups[index - 1].EndMs);
            return MaxWallInRange(d.Summaries, start, g.EndMs);
        }

        private static void Track(long v, ref long firstV, ref long lastV, ref long maxV)
        {
            if (v <= 0) return; // 카운터가 없으면 0
            if (firstV == 0) firstV = v;
            lastV = v;
            if (v > maxV) maxV = v;
        }
    }

    /// <summary>이벤트 분류 · 표시 (뷰어 · HTML · report.md 공용).</summary>
    internal static class PerfEventInfo
    {
        /// <summary>HLog 오류 계열(Error · Exception · Assert) 또는 쓰기 오류</summary>
        public static bool IsError(PerfEventRecord e)
        {
            if (e.kind == "write_error") return true;
            if (e.kind != "hlog" || e.text2 == null) return false;
            return e.text2.StartsWith("Error", StringComparison.Ordinal) ||
                   e.text2.StartsWith("Exception", StringComparison.Ordinal) ||
                   e.text2.StartsWith("Assert", StringComparison.Ordinal);
        }

        public static bool IsWarning(PerfEventRecord e) =>
            e.kind == "hlog" && e.text2 != null && e.text2.StartsWith("Warning", StringComparison.Ordinal);

        /// <summary>
        /// 상한이 있는 출력(HTML)에서 먼저 남길 이벤트: 오류 · 수동 저장 · 히치 · 씬 · Census와 녹화기 상태(누락 · 한도 · 일시정지 등).
        /// 나머지(Mark · 스코프 · 경고 로그 · 품질 등)는 그다음.
        /// </summary>
        public static bool IsKeep(PerfEventRecord e)
        {
            if (IsError(e)) return true;
            switch (e.kind)
            {
                case "manual_save":
                case "hitch_chunk":
                case "scene":
                case "census":
                case "census_skipped_busy":
                case "screenshot":
                case "pause":
                case "resume":
                case "low_memory":
                case "signal_state":
                case "drop_notice":
                case "storage_limit":
                case "writer_lag":
                case "previous_abnormal_exit":
                case "session_end":
                case "scope_unclosed":
                case "api_wrong_thread":
                case "remote":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>한 줄 설명 (사용자 문자열은 그대로 — 표시하는 쪽이 이스케이프한다).</summary>
        public static string Describe(PerfEventRecord e)
        {
            switch (e.kind)
            {
                case "mark": return e.text;
                case "scope_begin": return "begin " + e.text;
                case "scope_end": return I($"end {e.text} ({e.value:0.##} ms)");
                case "scope_unclosed": return I($"열린 스코프 {e.text} (tid {e.value:0}){(e.text2 != null ? " " + e.text2 : "")}");
                case "scope_overflow": return I($"스코프 깊이 {e.value:0} 넘음: {e.text}");
                case "scope_unmatched_end": return "빈 스택에서 EndScope";
                case "scene": return I($"{e.text} ({e.text2})");
                case "pause": return "일시정지";
                case "resume": return I($"재개 (일시정지 {e.value / 1000.0:0.#} s)");
                case "quality": return I($"품질 {e.text} ({e.value:0})");
                case "hlog": return I($"[{FirstWord(e.text2)}] {e.text}");
                case "hitch_chunk": return I($"히치 그룹 {e.value:0} {e.text2} ({e.text})");
                case "manual_save": return I($"수동 저장 {e.text2}{(e.value != 0 ? $" #{e.value:0}" : "")}: {e.text}");
                case "screenshot": return e.text == "manual" ? I($"스크린샷 수동 저장 #{e.value:0} {e.text2}") : I($"스크린샷 그룹 {e.value:0} {e.text2}");
                case "remote": return I($"원격 {e.text} {e.text2}{(e.value != 0 ? $" #{e.value:0}" : "")}");
                case "drop_notice": return I($"누락 {e.value:0}건{(e.text != null ? " (" + e.text + ")" : "")}");
                case "writer_lag": return I($"쓰기 지연으로 이벤트 {e.value:0}건 버림");
                case "storage_limit": return I($"저장 한도 ({e.text ?? "큰 파일"}, {e.value / (1024 * 1024):0} MB)");
                case "write_error": return I($"쓰기 오류 {e.text}: {e.text2} ({e.value:0}회)");
                case "previous_abnormal_exit": return I($"앞 세션 비정상 종료 {e.text} ({e.text2})");
                case "session_end": return I($"세션 종료 (열린 스코프 {e.value:0})");
                case "api_wrong_thread": return I($"메인 스레드가 아닌 곳에서 {e.text} 호출 — 무시");
                case "low_memory": return "Application.lowMemory";
                case "census":
                    return e.text2 != null && e.text2.Contains(":")
                        ? I($"인구 조사 #{e.value:0} {e.text2}: {e.text}")
                        : I($"인구 조사 #{e.value:0} ({e.text2}): {e.text}");
                case "census_skipped_busy": return I($"인구 조사 건너뜀 — 앞 결과를 아직 쓰는 중 ({e.text2}): {e.text}");
                case "signal_state": return DescribeSignal(e);
                default: return e.text ?? e.kind;
            }
        }

        private static string DescribeSignal(PerfEventRecord e)
        {
            switch (e.text)
            {
                case "thermal": return "발열 상태 → " + e.text2;
                case "headroom": return e.text2 == "disabled:nan" ? I($"발열 여유 NaN {e.value:0}번 연속 — 세션 동안 중단") : I($"발열 여유 {e.text2} ({e.value:0}번째 연속)");
                case "lowMemory": return I($"시스템 메모리 부족 {e.text2} (availMem {e.value / (1024 * 1024):0} MB)");
                case "trim": return "onTrimMemory 수준 → " + e.text2;
                default: return I($"{e.text}: {e.text2}");
            }
        }

        private static string I(FormattableString s) => FormattableString.Invariant(s);

        private static string FirstWord(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int cut = s.IndexOf(' ');
            return cut < 0 ? s : s.Substring(0, cut);
        }
    }
}
