using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    // Census(메모리 인구 조사) 탭과 기기 신호 줄 (3단계).
    internal sealed partial class PerfViewerWindow
    {
        private const int CensusRowsShown = 60;

        private int m_CensusIndex = -1;
        // -1이면 같은 라벨의 바로 앞 조사
        private int m_CensusBase = -1;
        private PerfCensusDiff m_CensusDiff;
        private List<string[]> m_SignalRows = new List<string[]>();
        private PerfCensusRecord m_CensusRecord;
        private int m_CensusGcAfter;
        private string m_CensusNoDiffReason;
        // 비교 대상 팝업 (고를 때 만든다 — OnGUI는 마우스 이동마다 돈다)
        private string[] m_CensusBaseOptions = new string[0];
        private readonly List<int> m_CensusBaseIndexes = new List<int>();
        private Vector2 m_CensusListScroll, m_CensusScroll;

        private void ResetCensusSelection()
        {
            m_CensusIndex = -1;
            m_CensusBase = -1;
            m_CensusDiff = null;
            m_CensusRecord = null;
        }

        /// <summary>고를 때 한 번 읽고 비교한다 (OnGUI는 마우스 이동마다 돈다).</summary>
        private void SelectCensus(int index, int baseIndex)
        {
            m_CensusIndex = index;
            m_CensusBase = baseIndex;
            var list = m_Data.Censuses;
            m_CensusRecord = list[index].Load(m_Data.Warnings);
            m_CensusDiff = null;
            m_CensusGcAfter = PerfCensusDiff.GcAfter(m_Data, list[index].RawMs);

            var options = new List<string> { "같은 라벨의 앞 조사 (자동)" };
            m_CensusBaseIndexes.Clear();
            m_CensusBaseIndexes.Add(-1);
            for (int i = 0; i < list.Count; i++)
            {
                if (i == index) continue;
                options.Add($"#{list[i].Seq:D4} {list[i].Label}");
                m_CensusBaseIndexes.Add(i);
            }
            m_CensusBaseOptions = options.ToArray();

            int b = baseIndex >= 0 ? baseIndex : PerfCensusDiff.PreviousSameLabel(list, index);
            if (m_CensusRecord == null) return;
            if (b < 0)
            {
                m_CensusNoDiffReason = "비교할 조사가 없습니다 (같은 라벨의 앞 조사 없음).";
                return;
            }
            var other = list[b].Load(m_Data.Warnings);
            if (other == null)
            {
                m_CensusNoDiffReason = "비교 대상 파일을 읽을 수 없습니다: " + list[b].Path;
                return;
            }
            // 늘 seq가 앞인 쪽을 이전으로 (뒤 조사를 골라도 증감 부호가 뒤집히지 않게)
            m_CensusDiff = list[b].Seq < list[index].Seq ? PerfCensusDiff.Compute(other, m_CensusRecord) : PerfCensusDiff.Compute(m_CensusRecord, other);
        }

        private void DrawCensus()
        {
            var list = m_Data.Censuses;
            if (list.Count == 0)
            {
                EditorGUILayout.HelpBox("인구 조사 파일이 없습니다. 자동 조사는 씬 전환 뒤 지연 시간이 지나면, 수동은 Perf.Census(\"이름\")로 남습니다 " +
                                        "(이벤트 탭 census · census_skipped_busy 참고).", MessageType.Info);
                return;
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical(GUILayout.Width(250));
            m_CensusListScroll = EditorGUILayout.BeginScrollView(m_CensusListScroll);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                string label = $"#{c.Seq:D4}  {Sec(c.RawMs)}  {c.Label}";
                bool selected = m_CensusIndex == i;
                if (GUILayout.Toggle(selected, new GUIContent(label, c.Label + " (" + c.Trigger + ")"), "Button") && !selected)
                {
                    SelectCensus(i, -1);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            EditorGUILayout.BeginVertical();
            m_CensusScroll = EditorGUILayout.BeginScrollView(m_CensusScroll);
            if (m_CensusIndex < 0 || m_CensusIndex >= list.Count) EditorGUILayout.HelpBox("왼쪽에서 조사를 고르세요. 같은 라벨의 바로 앞 조사와 비교합니다.", MessageType.None);
            else DrawCensusDetail();
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawCensusDetail()
        {
            var list = m_Data.Censuses;
            var entry = list[m_CensusIndex];
            var r = m_CensusRecord;
            if (r == null)
            {
                EditorGUILayout.HelpBox("파일을 읽을 수 없습니다: " + entry.Path, MessageType.Warning);
                return;
            }

            EditorGUILayout.LabelField($"#{r.seq:D4}  {r.label}", EditorStyles.boldLabel);
            Row("시각", Sec(r.raw) + (r.trigger == "auto" ? $" · 자동 — 마지막 씬 이벤트 {r.delaySec.ToString("0.#", Inv)} s 뒤 (지연 기준, 씬 안정 여부는 보지 않음)" : " · 수동 (Perf.Census)"));
            Row("객체 수", r.objectCount.ToString("N0", Inv) + (r.gcCollectRan ? " · 조사 전 GC.Collect 함" : ""));
            if (r.timing != null)
                Row("조사 비용", $"{Ms(r.timing.totalMs)} (열거 {Ms(r.timing.enumerateMs)} · 타입 집계 {Ms(r.timing.typeCountMs)} · 이름/크기 {Ms(r.timing.trackedMs)}" +
                              (r.gcCollectRan ? $" · GC {Ms(r.timing.gcMs)}" : "") + $") · 관리 힙 +{Kb(r.timing.allocBytes)} — 그 프레임은 히치 판정에서 빠짐");
            if (m_CensusGcAfter > 0)
                Row("Census 직후 GC", $"{m_CensusGcAfter}회 (조사 뒤 2초 안 — " + (r.gcCollectRan ? "조사 전 GC.Collect 포함" : "조사 배열 할당이 부른 GC일 수 있음") + ")");
            if (r.memory != null && r.hasMemory) Row("메모리 (그때)", $"Resident {Mb(r.memory.resident)} · Total {Mb(r.memory.totalMem)} · GC {Mb(r.memory.gcUsed)}");

            // 비교 대상 고르기 (앞 · 뒤 어느 쪽을 골라도 seq가 앞인 쪽이 이전)
            int current = Math.Max(0, m_CensusBaseIndexes.IndexOf(m_CensusBase));
            int picked = EditorGUILayout.Popup("비교 대상", current, m_CensusBaseOptions);
            if (picked != current)
            {
                SelectCensus(m_CensusIndex, m_CensusBaseIndexes[picked]);
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.Space(4);
            var d = m_CensusDiff;
            if (d == null)
            {
                EditorGUILayout.HelpBox(m_CensusNoDiffReason + " 아래는 이 조사만의 값입니다.", MessageType.None);
                DrawCensusSingle(r);
                return;
            }

            EditorGUILayout.LabelField($"비교: #{d.Before.seq:D4} {d.Before.label} ({Sec(d.Before.raw)}) → #{d.After.seq:D4} ({Sec(d.After.raw)})", EditorStyles.boldLabel);
            Row("객체 수 증감", Signed(d.ObjectDelta));
            if (d.Before.memory != null && d.After.memory != null && d.Before.hasMemory && d.After.hasMemory)
                Row("메모리 증감", $"Resident {MbDelta(d.Before.memory.resident, d.After.memory.resident)} · Total {MbDelta(d.Before.memory.totalMem, d.After.memory.totalMem)} · GC {MbDelta(d.Before.memory.gcUsed, d.After.memory.gcUsed)}");

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("추적 타입 (개수 · 크기 합 — 크기 합은 공유 에셋이 겹칠 수 있는 참고치)", EditorStyles.miniBoldLabel);
            foreach (var t in d.Tracked)
            {
                string size = t.SizeKnown ? $" · {Mb(t.BeforeBytes)} → {Mb(t.AfterBytes)}" : " · 크기 없음";
                string cut = t.BeforeTruncated || t.AfterTruncated ? " · 상위 K로 잘림" : "";
                Row(t.Name, $"{t.BeforeObjects} → {t.AfterObjects} ({Signed(t.AfterObjects - t.BeforeObjects)}){size}{cut}");
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"늘어난 이름 (누수 후보, {d.Increased.Count}건 — 크기 증가순, 경계 = 잘림 경계라 한쪽에 없던 것이 아닐 수 있음)", EditorStyles.miniBoldLabel);
            DrawItemDeltas(d.Increased);
            if (d.Decreased.Count > 0)
            {
                EditorGUILayout.LabelField($"줄어든 이름 ({d.Decreased.Count}건)", EditorStyles.miniBoldLabel);
                DrawItemDeltas(d.Decreased);
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"전체 타입 개수 증감 ({d.Types.Count}종, 크기순 상위 {CensusRowsShown})", EditorStyles.miniBoldLabel);
            foreach (var t in d.Types.Take(CensusRowsShown)) Row(t.Type, $"{t.Before} → {t.After} ({Signed(t.Delta)})");
        }

        private static void DrawItemDeltas(List<PerfCensusDiff.ItemDelta> items)
        {
            if (items.Count == 0)
            {
                EditorGUILayout.LabelField("  없음", EditorStyles.miniLabel);
                return;
            }
            foreach (var x in items.Take(CensusRowsShown))
            {
                string bytes = x.BeforeBytes > 0 || x.AfterBytes > 0 ? $" · {KbDelta(x.BytesDelta)}" : "";
                Row($"[{x.Tracked}] {x.Name}", $"{x.BeforeCount} → {x.AfterCount}{bytes}" + (x.Boundary ? " · 경계" : ""));
            }
            if (items.Count > CensusRowsShown) EditorGUILayout.LabelField($"  … 외 {items.Count - CensusRowsShown}건 (report.md에도 상위만)", EditorStyles.miniLabel);
        }

        private static void DrawCensusSingle(PerfCensusRecord r)
        {
            if (r.tracked != null)
            {
                EditorGUILayout.LabelField("추적 타입", EditorStyles.miniBoldLabel);
                foreach (var t in r.tracked)
                {
                    Row(t.name, $"{t.objects}개 · 이름 {t.distinctNames}" + (t.sizeKnown ? " · " + Mb(t.bytes) : " · 크기 없음") +
                                (t.truncated ? $" · 상위 {r.topK}개만 (나머지 {t.restNames}개 이름 · {t.restObjects}개)" : ""));
                    if (t.items == null) continue;
                    foreach (var i in t.items.Take(10))
                        Row("   " + i.name, i.count + "개" + (i.bytes > 0 ? " · " + Kb(i.bytes) : ""));
                }
            }
            if (r.types != null)
            {
                EditorGUILayout.LabelField("전체 타입 (개수순)", EditorStyles.miniBoldLabel);
                foreach (var t in r.types.Take(CensusRowsShown)) Row(t.type, t.count.ToString("N0", Inv));
            }
        }

        private static string Signed(long v) => (v > 0 ? "+" : "") + v.ToString("N0", Inv);
        private static string Kb(long bytes) => (bytes / 1024.0).ToString("0.#", Inv) + " KB";
        private static string KbDelta(long bytes) => (bytes > 0 ? "+" : "") + (bytes / 1024.0).ToString("0.#", Inv) + " KB";

        private static string MbDelta(long before, long after)
        {
            long delta = PerfCensusDiff.MemDelta(before, after);
            if (delta == long.MinValue) return "-";
            return (delta > 0 ? "+" : "") + (delta / (1024.0 * 1024.0)).ToString("0.#", Inv) + " MB";
        }

        // ---- 기기 신호 ----

        private void DrawSignalOverview()
        {
            var g = m_SignalStats;
            if (g == null || !g.Any) return;
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("기기 신호 (1초 요약 기준)", EditorStyles.boldLabel);
            foreach (var row in m_SignalRows) Row(row[0], row[1]);
        }

        private static Color ThermalColor(int status)
        {
            switch (status)
            {
                case 1: return new Color(1f, 0.9f, 0.3f, 0.18f);
                case 2: return new Color(1f, 0.6f, 0.2f, 0.25f);
                case 3:
                case 4:
                case 5:
                case 6: return new Color(1f, 0.2f, 0.2f, 0.32f);
                default: return Color.clear;
            }
        }

        private void DrawSignalRow(Rect row)
        {
            var sums = m_Data.Summaries;
            double s0 = m_ViewStart, s1 = m_ViewEnd;
            int n = sums.Count;
            Func<int, double> x = i => sums[i].endRaw;
            double yMax = Math.Max(1.2, PerfGraph.MaxIn(s0, s1, n, x, i => sums[i].headroom, i => sums[i].headroom >= 0) * 1.1);
            m_Graph.Frame(row, "기기 신호 — 배경: 발열 상태 (노랑 light · 주황 moderate · 빨강 severe 이상), 선: 발열 여유", yMax, "");
            m_Graph.HLine(row, yMax, 1.0, "1.0");
            if (Event.current.type == EventType.Repaint)
            {
                // 같은 상태가 이어지는 초는 한 띠로 (긴 세션에서 초마다 DrawRect를 부르지 않게)
                int from = PerfGraph.LowerBound(n, x, s0);
                var lowRow = new Rect(row.x, row.yMax - 4, row.width, 4);
                int runStatus = -1, runLow = 0;
                double runStart = 0, lowStart = 0, prevEnd = 0;
                for (int i = from; i < n && sums[i].endRaw - 1000 <= s1; i++)
                {
                    double start = sums[i].endRaw - 1000, end = sums[i].endRaw;
                    int status = sums[i].thermalStatus;
                    // 요약 줄 사이가 비면(일시정지) 띠를 끊는다
                    bool gap = i > from && start > prevEnd + 500;
                    if (status != runStatus || gap)
                    {
                        if (runStatus >= 0) DrawThermalRun(row, s0, s1, runStatus, runStart, prevEnd);
                        runStatus = status;
                        runStart = start;
                    }
                    int low = sums[i].lowMemory == 1 ? 1 : 0;
                    if (low != runLow || gap)
                    {
                        if (runLow == 1) PerfGraph.Band(lowRow, s0, s1, lowStart, prevEnd, LowMemoryColor);
                        runLow = low;
                        lowStart = start;
                    }
                    prevEnd = end;
                }
                if (runStatus >= 0) DrawThermalRun(row, s0, s1, runStatus, runStart, prevEnd);
                if (runLow == 1) PerfGraph.Band(lowRow, s0, s1, lowStart, prevEnd, LowMemoryColor);
                if (!double.IsNaN(m_HoverT)) PerfGraph.Tick(row, s0, s1, m_HoverT, new Color(1, 1, 1, 0.35f));
            }
            m_Graph.Series(row, s0, s1, n, x, i => sums[i].headroom, i => sums[i].headroom >= 0, yMax, new Color(1f, 0.75f, 0.3f, 1f), true, 15000);
        }

        private static Color LowMemoryColor => new Color(1f, 0.2f, 0.8f, 0.9f);

        private static void DrawThermalRun(Rect row, double s0, double s1, int status, double start, double end)
        {
            var c = ThermalColor(status);
            if (c.a > 0) PerfGraph.Band(row, s0, s1, start, end, c);
        }

        private static string SignalHoverText(PerfSummaryRecord r)
        {
            string text = "";
            if (r.thermalStatus >= 0) text += ", 발열 " + SessionSchema.ThermalName(r.thermalStatus);
            if (r.headroom >= 0) text += ", 여유 " + r.headroom.ToString("0.##", Inv);
            if (r.availMem >= 0) text += ", 가용 " + Mb(r.availMem) + (r.lowMemory == 1 ? " (lowMemory)" : "");
            if (r.battery >= 0) text += ", 배터리 " + (r.battery * 100).ToString("0", Inv) + "%";
            return text;
        }
    }
}
