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

    /// <summary>Perf.Mark 구간 하나의 수치 (1초 요약에서).</summary>
    internal sealed class PerfSegment
    {
        public string Name;
        /// <summary>워밍업을 뺀 시작 ~ 다음 mark(또는 세션 끝) (RawMs)</summary>
        public double StartRawMs, EndRawMs;
        /// <summary>쓴 1초 요약 줄 수</summary>
        public int Seconds;
        public long Frames;
        public double WallAvgMs, WallMaxMs, P1LowMs;
        public double CpuMainAvgMs, CpuRenderAvgMs, DrawAvg, SetPassAvg;
        public double GpuAvgMs;
        public long GpuValidFrames;
        public long TotalMemLast;
        public int GcCollects;
        public long Hitches;
        public int ThermalFirst = -1, ThermalLast = -1;
        public float HeadroomFirst = -1, HeadroomLast = -1;
    }

    /// <summary>
    /// Perf.Mark 구간별 수치 (뷰어 · report.md · HTML 공용, PC 스크립트 Tools~/perf_segments.py와 같은 정의 — 바꾸면 둘 다).
    /// 구간 = mark 하나부터 다음 mark(또는 마지막 1초 요약)까지, 시작 뒤 워밍업 초 제외. 줄 전체(endRaw − max(1초, n × wallAvg) ~ endRaw)가 구간 안에 든
    /// 1초 요약만 쓰고 일시정지 줄은 뺀다. 평균은 프레임 수 가중(GPU는 유효 표본 수 가중), 1% low는 세션 통계와 같은 근사(초별 최대 프레임의 느린 쪽 k개 평균).
    /// 헤더에서 안 열린 카운터 칸은 "-".
    /// </summary>
    internal static class PerfSegmentStats
    {
        public const double DefaultWarmupSec = 3;

        public static readonly string[] Head =
        {
            "구간", "초", "fps", "평균 ms", "1% low fps", "최대 ms", "CPU 메인", "CPU 렌더", "GPU", "드로우", "SetPass", "메모리 MB", "GC", "히치", "발열", "발열 여유"
        };

        public static List<PerfSegment> Compute(PerfSessionData d, double warmupSec, string prefix)
        {
            var result = new List<PerfSegment>();
            prefix = prefix ?? "";
            var marks = new List<PerfEventRecord>();
            foreach (var e in d.EventsByTime)
                if (e.kind == "mark" && (e.text ?? "").StartsWith(prefix, StringComparison.Ordinal)) marks.Add(e);
            if (marks.Count == 0 || d.Summaries.Count == 0) return result;

            double sessionEnd = d.Summaries[d.Summaries.Count - 1].endRaw;
            var maxima = new List<float>();
            for (int i = 0; i < marks.Count; i++)
            {
                var g = new PerfSegment
                {
                    Name = marks[i].text ?? "",
                    StartRawMs = marks[i].raw + warmupSec * 1000.0,
                    EndRawMs = i + 1 < marks.Count ? marks[i + 1].raw : sessionEnd
                };
                double wallSum = 0, cpuMainSum = 0, cpuRenderSum = 0, gpuSum = 0, drawSum = 0, setPassSum = 0;
                maxima.Clear();
                foreach (var r in d.Summaries)
                {
                    // 줄 시작 = endRaw − 그 줄 길이. 긴 프레임이 있으면 버킷이 1초보다 길게 닫히므로 프레임 시간 합(n × wallAvg)과 1초 중 큰 쪽
                    if (r.paused || r.n <= 0 || r.endRaw - Math.Max(1000.0, (double)r.n * r.wallAvg) < g.StartRawMs || r.endRaw > g.EndRawMs) continue;
                    g.Seconds++;
                    g.Frames += r.n;
                    wallSum += (double)r.wallAvg * r.n;
                    cpuMainSum += (double)r.cpuMainAvg * r.n;
                    cpuRenderSum += (double)r.cpuRenderAvg * r.n;
                    drawSum += (double)r.drawAvg * r.n;
                    setPassSum += (double)r.setPassAvg * r.n;
                    g.WallMaxMs = Math.Max(g.WallMaxMs, r.wallMax);
                    maxima.Add(r.wallMax);
                    if (r.gpuValidN > 0)
                    {
                        gpuSum += (double)r.gpuAvg * r.gpuValidN;
                        g.GpuValidFrames += r.gpuValidN;
                    }
                    if (r.totalMem > 0) g.TotalMemLast = r.totalMem;
                    g.GcCollects += r.gcCollectN;
                    g.Hitches += r.hitchN;
                    if (r.thermalStatus >= 0)
                    {
                        if (g.ThermalFirst < 0) g.ThermalFirst = r.thermalStatus;
                        g.ThermalLast = r.thermalStatus;
                    }
                    if (r.headroom >= 0)
                    {
                        if (g.HeadroomFirst < 0) g.HeadroomFirst = r.headroom;
                        g.HeadroomLast = r.headroom;
                    }
                }
                if (g.Frames > 0)
                {
                    g.WallAvgMs = wallSum / g.Frames;
                    g.CpuMainAvgMs = cpuMainSum / g.Frames;
                    g.CpuRenderAvgMs = cpuRenderSum / g.Frames;
                    g.DrawAvg = drawSum / g.Frames;
                    g.SetPassAvg = setPassSum / g.Frames;
                    maxima.Sort((a, b) => b.CompareTo(a));
                    int k = Math.Min((int)Math.Max(1, Math.Ceiling(g.Frames * 0.01)), maxima.Count);
                    double sum = 0;
                    for (int j = 0; j < k; j++) sum += maxima[j];
                    g.P1LowMs = sum / k;
                }
                if (g.GpuValidFrames > 0) g.GpuAvgMs = gpuSum / g.GpuValidFrames;
                result.Add(g);
            }
            return result;
        }

        /// <summary>표 줄 (<see cref="Head"/> 순서). 쓴 초가 없는 구간은 이름 · 0 뒤를 "-"로, 헤더에서 안 열린 카운터 칸도 "-".</summary>
        public static List<string[]> Rows(PerfSessionData d, List<PerfSegment> segments)
        {
            string M(PerfCounter counter, string value) => d.CounterValid(counter) == false ? "-" : value;
            string Fps(double ms) => ms > 0 ? F(1000.0 / ms, 1) : "-";
            var rows = new List<string[]>();
            foreach (var g in segments)
            {
                if (g.Seconds == 0)
                {
                    var empty = new string[Head.Length];
                    for (int i = 2; i < empty.Length; i++) empty[i] = "-";
                    empty[0] = g.Name;
                    empty[1] = "0";
                    rows.Add(empty);
                    continue;
                }
                rows.Add(new[]
                {
                    g.Name, g.Seconds.ToString(Inv), Fps(g.WallAvgMs), F(g.WallAvgMs, 2), Fps(g.P1LowMs), F(g.WallMaxMs, 1),
                    M(PerfCounter.CpuMain, F(g.CpuMainAvgMs, 2)), M(PerfCounter.CpuRender, F(g.CpuRenderAvgMs, 2)), g.GpuValidFrames > 0 ? F(g.GpuAvgMs, 2) : "-",
                    M(PerfCounter.DrawCalls, F(g.DrawAvg, 0)), M(PerfCounter.SetPassCalls, F(g.SetPassAvg, 0)),
                    g.TotalMemLast > 0 ? F(g.TotalMemLast / (1024.0 * 1024.0), 0) : "-", g.GcCollects.ToString(Inv), g.Hitches.ToString(Inv),
                    g.ThermalFirst >= 0 ? $"{g.ThermalFirst}→{g.ThermalLast}" : "-",
                    g.HeadroomFirst >= 0 ? F(g.HeadroomFirst, 2) + "→" + F(g.HeadroomLast, 2) : "-"
                });
            }
            return rows;
        }

        /// <summary>표 아래 한 줄 설명.</summary>
        public static string Note(double warmupSec, string prefix) =>
            $"mark부터 다음 mark까지, 시작 뒤 {F(warmupSec, 1)}초 제외 · 일시정지 제외" + (string.IsNullOrEmpty(prefix) ? "" : $" · '{prefix}'로 시작하는 mark만") +
            " · 평균은 프레임 수 가중 · 1% low는 초별 최대 프레임의 느린 쪽 k개 평균(근사) · 시간은 ms";

        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        // Python f"{v:.{d}f}"와 같게 (반올림 · 소수 자리 고정)
        private static string F(double v, int digits) => v.ToString("F" + digits, Inv);
    }

    /// <summary>
    /// CPU 카운터(ProfilerRecorder LastValue)가 그 프레임보다 몇 프레임 늦게 들어오는지 전 해상도 프레임으로 추정한다.
    /// 프레임 시간(wall)과 k프레임 뒤 cpuTotal의 상관이 가장 큰 k (0~MaxLag) — 그 상관이 MinR 미만이면 알 수 없음(-1).
    /// Galaxy Tab A9+ (Vulkan)에서 파일 45개 중 43개가 5프레임이었다. 기기 · 그래픽 API마다 다를 수 있어 세션마다 낸다.
    /// GPU는 프레임 시간과 상관이 낮아(GPU가 병목이 아니면) 이 방법으로 못 정한다 — 추정하지 않는다.
    /// </summary>
    internal static class PerfCounterLag
    {
        public const int MaxLag = 8;
        public const double MinR = 0.8;
        public const int MinPairs = 30;

        /// <summary>모름: 상관이 MinR 미만</summary>
        public const int LowCorrelation = -1;
        /// <summary>모름: 어느 k에서도 짝(연속 프레임 쌍)이 MinPairs 미만</summary>
        public const int TooFewPairs = -2;

        private const uint CpuTotalBit = 1u << (int)PerfCounter.CpuTotal;

        /// <summary>프레임 목록 하나(연속 프레임). 늦은 프레임 수, 모르면 <see cref="LowCorrelation"/> · <see cref="TooFewPairs"/>. r = 그 k의 상관.</summary>
        public static int Estimate(List<PerfFrameRecord> frames, out double r)
        {
            int best = -1;
            r = 0;
            double bestR = double.NegativeInfinity;
            for (int k = 0; k <= MaxLag; k++)
            {
                double c = Correlation(frames, k, out int pairs);
                if (pairs >= MinPairs && c > bestR)
                {
                    bestR = c;
                    best = k;
                }
            }
            if (best < 0) return TooFewPairs;
            if (bestR < MinR) return LowCorrelation;
            r = bestR;
            return best;
        }

        private static double Correlation(List<PerfFrameRecord> frames, int k, out int pairs)
        {
            pairs = 0;
            double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
            for (int i = 0; i + k < frames.Count; i++)
            {
                var a = frames[i];
                var b = frames[i + k];
                // 사이에 빠진 프레임이 있으면 짝이 아니다
                if (a.wall <= 0 || b.f != a.f + k || (b.valid & CpuTotalBit) == 0) continue;
                double x = a.wall, y = b.cpuTotal;
                pairs++;
                sx += x;
                sy += y;
                sxx += x * x;
                syy += y * y;
                sxy += x * y;
            }
            if (pairs < 2) return 0;
            double vx = sxx - sx * sx / pairs, vy = syy - sy * sy / pairs;
            return vx > 0 && vy > 0 ? (sxy - sx * sy / pairs) / Math.Sqrt(vx * vy) : 0;
        }

        /// <summary>
        /// 여러 프레임 파일(히치 그룹 · 수동 저장)의 추정을 모은다: 알 수 있는 파일들의 최빈값(같으면 상관 평균이 큰 쪽),
        /// r = 그 값을 낸 파일들의 상관 평균. agree = 그 값을 낸 파일 수, total = 파일 수.
        /// 모르면 모든 파일이 짝 부족일 때 <see cref="TooFewPairs"/>, 아니면 <see cref="LowCorrelation"/>.
        /// </summary>
        public static int EstimateSession(IEnumerable<List<PerfFrameRecord>> files, out double r, out int agree, out int total)
        {
            var count = new int[MaxLag + 1];
            var rSum = new double[MaxLag + 1];
            total = 0;
            bool anyPairs = false;
            foreach (var frames in files)
            {
                total++;
                int lag = Estimate(frames, out double fr);
                if (lag != TooFewPairs) anyPairs = true;
                if (lag < 0) continue;
                count[lag]++;
                rSum[lag] += fr;
            }
            int best = -1;
            for (int k = 0; k <= MaxLag; k++)
            {
                if (count[k] == 0) continue;
                if (best < 0 || count[k] > count[best] || (count[k] == count[best] && rSum[k] / count[k] > rSum[best] / count[best])) best = k;
            }
            agree = best >= 0 ? count[best] : 0;
            r = best >= 0 ? rSum[best] / count[best] : 0;
            return best >= 0 ? best : anyPairs ? LowCorrelation : TooFewPairs;
        }

        /// <summary>세션의 히치 그룹 · 수동 저장 프레임을 모두 읽는다 (report.md용 — 파일이 많으면 느릴 수 있음).</summary>
        public static IEnumerable<List<PerfFrameRecord>> ReadAllFrames(PerfSessionData d)
        {
            foreach (var g in d.HitchGroups)
            {
                var frames = new List<PerfFrameRecord>();
                foreach (var c in g.Chunks) frames.AddRange(PerfSessionReader.ReadSnapshot(c.Path, d.RecordedBeforeGpuFilter).Frames);
                yield return frames;
            }
            foreach (var m in d.ManualSaves) yield return PerfSessionReader.ReadSnapshot(m.Path, d.RecordedBeforeGpuFilter).Frames;
        }

        /// <summary>"5프레임 (상관 0.95, 프레임 파일 43/45)" · 모를 때 이유.</summary>
        public static string Describe(int lag, double r, int agree, int total)
        {
            if (total == 0) return "알 수 없음 (히치 · 수동 저장 프레임 파일 없음)";
            if (lag == TooFewPairs) return $"알 수 없음 (프레임 파일이 짧아 연속 프레임 짝이 {MinPairs}개 미만 — 프레임 파일 {total}개)";
            if (lag < 0) return $"알 수 없음 (프레임 시간과 CPU의 상관이 {MinR.ToString("0.0", Inv)} 미만 — 프레임 파일 {total}개)";
            return $"{lag}프레임 (상관 {r.ToString("0.00", Inv)}, 프레임 파일 {agree}/{total}개)";
        }

        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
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
