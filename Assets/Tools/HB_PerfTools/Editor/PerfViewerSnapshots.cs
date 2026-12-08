using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    // 히치 · 수동 저장 상세. 스냅샷 파일에는 프레임과 메타(열린 스코프 · 누락)만 있고 이벤트는 없다 —
    // 같은 RawMs 축의 events.ndjson을 시간 범위로 맞춰 보여 준다.
    internal sealed partial class PerfViewerWindow
    {
        private const int MaxDetailEvents = 400;

        private int m_HitchIndex = -1, m_ManualIndex = -1;
        private readonly List<PerfSnapshotData> m_Loaded = new List<PerfSnapshotData>();
        private readonly List<PerfFrameRecord> m_DetailFrames = new List<PerfFrameRecord>();
        // 고를 때 한 번 계산 (OnGUI는 마우스 이동마다 돈다)
        private PerfFrameRecord m_WorstFrame;
        // 가장 느린 프레임의 CPU가 실제로 든 프레임 (CPU 카운터 늦음 추정만큼 뒤). 추정 못 하면 null
        private PerfFrameRecord m_WorstCpuFrame;
        private int m_CpuLag = -1;
        private double m_CpuLagR;
        private double m_DetailYMax;
        private List<PerfOpenScopeRecord> m_InferredScopes = new List<PerfOpenScopeRecord>();
        private Texture2D m_Shot;
        private string m_ShotNote;
        private Vector2 m_DetailListScroll, m_DetailScroll;
        private PerfSessionData m_GroupMaxFor;
        private float[] m_GroupMax;

        private void ReleaseSnapshot()
        {
            if (m_Shot != null) DestroyImmediate(m_Shot);
            m_Shot = null;
            m_ShotNote = null;
            m_Loaded.Clear();
            m_DetailFrames.Clear();
            m_WorstFrame = null;
            m_WorstCpuFrame = null;
            m_CpuLag = -1;
            m_InferredScopes.Clear();
            m_HitchIndex = -1;
            m_ManualIndex = -1;
        }

        /// <summary>고른 스냅샷의 그래프 크기 · 가장 느린 프레임 · 이벤트로 추정한 열린 스코프.</summary>
        private void PrepareDetail(PerfSnapshotMetaRecord lastMeta, double atRaw)
        {
            m_DetailYMax = 33.4;
            m_WorstFrame = null;
            foreach (var f in m_DetailFrames)
            {
                m_DetailYMax = Math.Max(m_DetailYMax, f.wall * 1.1);
                if (m_WorstFrame == null || f.wall > m_WorstFrame.wall) m_WorstFrame = f;
            }
            m_CpuLag = PerfCounterLag.Estimate(m_DetailFrames, out m_CpuLagR);
            m_WorstCpuFrame = null;
            if (m_WorstFrame != null && m_CpuLag >= 0)
            {
                long target = m_WorstFrame.f + m_CpuLag;
                foreach (var f in m_DetailFrames)
                {
                    if (f.f != target) continue;
                    m_WorstCpuFrame = f;
                    break;
                }
            }
            m_InferredScopes = InferOpenScopesFromEvents(atRaw, lastMeta?.openScopes ?? new PerfOpenScopeRecord[0]);
        }

        private void SelectHitch(int index)
        {
            ReleaseSnapshot();
            m_HitchIndex = index;
            var group = m_Data.HitchGroups[index];
            foreach (var chunk in group.Chunks)
            {
                var snap = PerfSessionReader.ReadSnapshot(chunk.Path, m_Data.RecordedBeforeGpuFilter);
                m_Loaded.Add(snap);
                m_DetailFrames.AddRange(snap.Frames);
            }
            LoadShot(group.ScreenshotPath);
            PrepareDetail(m_Loaded.Count > 0 ? m_Loaded[m_Loaded.Count - 1].Meta : null, group.EndMs);
        }

        private void LoadShot(string rgbPath)
        {
            if (rgbPath == null) return;
            var img = PerfScreenshotConverter.Read(rgbPath, out string error);
            if (img != null)
            {
                m_Shot = PerfScreenshotConverter.ToTexture(img);
                m_ShotNote = $"{img.Width}×{img.Height} · uvStartsAtTop={(img.UvStartsAtTop ? 1 : 0)}" +
                             (img.UvStartsAtTop ? "" : " (아래 → 위 줄 순서로 보고 뒤집음 — 이 그래픽 API에서는 방향을 확인하지 않음)");
            }
            else m_ShotNote = "스크린샷을 읽지 못함: " + error;
        }

        private void SelectManual(int index)
        {
            ReleaseSnapshot();
            m_ManualIndex = index;
            var snap = PerfSessionReader.ReadSnapshot(m_Data.ManualSaves[index].Path, m_Data.RecordedBeforeGpuFilter);
            m_Loaded.Add(snap);
            m_DetailFrames.AddRange(snap.Frames);
            LoadShot(m_Data.ManualSaves[index].ScreenshotPath);
            PrepareDetail(snap.Meta, snap.Meta?.requestedAtMs ?? 0);
        }

        /// <summary>그룹 자기 구간의 초별 최대 프레임 (목록 표시용, 세션마다 한 번 계산). report.md · HTML과 같은 <see cref="PerfSessionStats.GroupMaxWall"/>.</summary>
        private float GroupMaxWall(int index)
        {
            if (m_GroupMaxFor != m_Data)
            {
                m_GroupMaxFor = m_Data;
                m_GroupMax = new float[m_Data.HitchGroups.Count];
                for (int g = 0; g < m_GroupMax.Length; g++)
                    m_GroupMax[g] = PerfSessionStats.GroupMaxWall(m_Data, g);
            }
            return m_GroupMax[index];
        }

        private void DrawHitches()
        {
            if (m_Data.HitchGroups.Count == 0)
            {
                EditorGUILayout.HelpBox("히치 파일이 없습니다." + (m_Stats.Hitches > 0 ? $" (1초 요약에는 히치 {m_Stats.Hitches}건 — 스냅샷 칸이 없었거나 저장 한도 · 쓰기 오류로 빠졌을 수 있음, 이벤트 탭 hitch_chunk 참고)" : ""), MessageType.Info);
                return;
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical(GUILayout.Width(250));
            m_DetailListScroll = EditorGUILayout.BeginScrollView(m_DetailListScroll);
            for (int i = 0; i < m_Data.HitchGroups.Count; i++)
            {
                var g = m_Data.HitchGroups[i];
                string label = $"#{g.GroupId:D4}  {Sec(g.StartMs)}  최대 {GroupMaxWall(i):0} ms  청크 {g.Chunks.Count}" + (g.ScreenshotPath != null ? "  [화면]" : "");
                bool selected = m_HitchIndex == i;
                if (GUILayout.Toggle(selected, label, "Button") && !selected)
                {
                    SelectHitch(i);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            EditorGUILayout.BeginVertical();
            m_DetailScroll = EditorGUILayout.BeginScrollView(m_DetailScroll);
            if (m_HitchIndex < 0 || m_HitchIndex >= m_Data.HitchGroups.Count) EditorGUILayout.HelpBox("왼쪽에서 히치 그룹을 고르세요.", MessageType.None);
            else DrawHitchDetail(m_Data.HitchGroups[m_HitchIndex]);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawHitchDetail(PerfHitchGroup group)
        {
            EditorGUILayout.LabelField($"히치 그룹 #{group.GroupId:D4} — {Sec(group.StartMs)} ~ {Sec(group.EndMs)}", EditorStyles.boldLabel);
            for (int c = 0; c < group.Chunks.Count; c++)
            {
                var m = group.Chunks[c].Meta;
                if (m == null)
                {
                    EditorGUILayout.HelpBox(Path.GetFileName(group.Chunks[c].Path) + ": 메타를 읽지 못함", MessageType.Warning);
                    continue;
                }
                Row($"청크 {m.chunkIndex}", $"{m.frameCount} 프레임 · {Sec(m.startMs)} ~ {Sec(m.endMs)} · 끝난 이유 {m.endedBy}" + (m.isContinued ? " · 앞 청크에서 이어짐" : "") +
                                            (m.gaps.Length > 0 ? " · 누락 " + string.Join(", ", m.gaps.Select(p => p.Kind + " " + p.Count)) : ""));
                if (!string.IsNullOrEmpty(m.screenshot) && m.chunkIndex == 0)
                    Row("스크린샷 상태", $"{m.screenshot}" + (m.captureFrameIndex > 0 ? $" · 캡처 프레임 {m.captureFrameIndex} · 캡처 CPU {Ms(m.captureCpuMs)}" : ""));
            }
            foreach (var w in m_Loaded.SelectMany(s => s.Warnings)) EditorGUILayout.HelpBox(w, MessageType.Warning);

            DrawFrameGraph(m_DetailFrames);
            DrawShot();
            DrawOpenScopes(m_Loaded.Count > 0 ? m_Loaded[m_Loaded.Count - 1].Meta : null, group.EndMs);
            DrawEventsInRange(group.StartMs, group.EndMs);
        }

        private void DrawManualSaves()
        {
            if (m_Data.ManualSaves.Count == 0)
            {
                EditorGUILayout.HelpBox("수동 저장 파일이 없습니다. 결과는 이벤트 탭 manual_save(accepted → written / failed:…)에서도 봅니다.", MessageType.Info);
                return;
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical(GUILayout.Width(250));
            m_DetailListScroll = EditorGUILayout.BeginScrollView(m_DetailListScroll);
            for (int i = 0; i < m_Data.ManualSaves.Count; i++)
            {
                var m = m_Data.ManualSaves[i].Meta;
                string label = m != null ? $"#{m.requestId:D4}  {Sec(m.requestedAtMs)}  {m.memo}" : Path.GetFileName(m_Data.ManualSaves[i].Path);
                bool selected = m_ManualIndex == i;
                if (GUILayout.Toggle(selected, new GUIContent(label, m?.memo), "Button") && !selected)
                {
                    SelectManual(i);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            EditorGUILayout.BeginVertical();
            m_DetailScroll = EditorGUILayout.BeginScrollView(m_DetailScroll);
            if (m_ManualIndex < 0 || m_ManualIndex >= m_Data.ManualSaves.Count) EditorGUILayout.HelpBox("왼쪽에서 수동 저장을 고르세요.", MessageType.None);
            else DrawManualDetail(m_Data.ManualSaves[m_ManualIndex]);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawManualDetail(PerfSnapshotEntry entry)
        {
            var m = entry.Meta;
            if (m == null)
            {
                EditorGUILayout.HelpBox(Path.GetFileName(entry.Path) + ": 메타를 읽지 못함", MessageType.Warning);
                return;
            }
            EditorGUILayout.LabelField($"수동 저장 #{m.requestId:D4}", EditorStyles.boldLabel);
            Row("메모", m.memo);
            Row("요청 시각", Sec(m.requestedAtMs));
            Row("담긴 구간", $"{m.coveredSec:0.#} s (활성 시간) · {m.frameCount} 프레임 · {Sec(m.startMs)} ~ {Sec(m.endMs)}");
            if (m.gaps.Length > 0) Row("그때까지 누락", string.Join(", ", m.gaps.Select(p => p.Kind + " " + p.Count)));
            var states = m_Data.Events.Where(e => e.kind == "manual_save" && (long)e.value == m.requestId).Select(e => e.text2).ToArray();
            if (states.Length > 0) Row("상태", string.Join(" → ", states));
            if (m.screenshot != null && entry.ScreenshotPath == null) Row("스크린샷", m.screenshot);
            foreach (var w in m_Loaded.SelectMany(s => s.Warnings)) EditorGUILayout.HelpBox(w, MessageType.Warning);

            DrawFrameGraph(m_DetailFrames);
            DrawShot("스크린샷 — 수동 저장을 받은 프레임");
            DrawOpenScopes(m, m.requestedAtMs);
            DrawEventsInRange(m.startMs, m.endMs);
        }

        // ---- 공용 ----

        private void DrawFrameGraph(List<PerfFrameRecord> frames)
        {
            if (frames.Count == 0) return;
            double s0 = frames[0].raw, s1 = Math.Max(s0 + 1, frames[frames.Count - 1].raw);
            int n = frames.Count;
            Func<int, double> x = i => frames[i].raw;
            double yMax = m_DetailYMax;
            EditorGUILayout.Space(4);
            Rect r = GUILayoutUtility.GetRect(100, 150, GUILayout.ExpandWidth(true));
            m_Graph.Frame(r, "프레임별 벽시계 간격 (ms) — 주황: 프레임, 보라: GPU(유효만), 빨간 눈금: 히치, 회색: 녹화기 비용 · 복귀, 초록: 씬 로드", yMax, "ms");
            m_Graph.HLine(r, yMax, 1000.0 / 60, "60fps");
            m_Graph.HLine(r, yMax, 50, "50ms");
            if (Event.current.type == EventType.Repaint)
            {
                var lane = new Rect(r.x, r.yMax - 6, r.width, 6);
                foreach (var f in frames)
                {
                    var flags = (PerfFrameFlags)f.flags;
                    if ((flags & PerfFrameFlags.Hitch) != 0) PerfGraph.Tick(r, s0, s1, f.raw, new Color(1f, 0.25f, 0.2f, 0.35f));
                    if ((flags & PerfFrameFlags.ExcludedFromJudgement) != 0) PerfGraph.Tick(lane, s0, s1, f.raw, new Color(0.7f, 0.7f, 0.7f, 0.8f));
                    if ((flags & PerfFrameFlags.SceneLoading) != 0) PerfGraph.Tick(lane, s0, s1, f.raw, new Color(0.4f, 1f, 0.5f, 0.9f));
                }
            }
            m_Graph.Series(r, s0, s1, n, x, i => frames[i].gpu, i => (frames[i].valid & (1u << (int)PerfCounter.Gpu)) != 0, yMax, new Color(0.7f, 0.5f, 1f, 0.9f), true, 0);
            m_Graph.Series(r, s0, s1, n, x, i => frames[i].wall, null, yMax, new Color(1f, 0.55f, 0.25f, 1f), true, 0);
            var worst = m_WorstFrame;
            if (worst == null) return;
            // CPU는 늦음 추정만큼 뒤 프레임 줄의 값 (같은 줄 CPU는 앞 프레임 것). GPU는 늦음을 모르므로 같은 줄 그대로
            var cpu = m_WorstCpuFrame ?? worst;
            EditorGUILayout.LabelField($"가장 느린 프레임 {worst.f}: {Ms(worst.wall)} (CPU 메인 {Ms(cpu.cpuMain)}, 렌더 {Ms(cpu.cpuRender)}" +
                                       ((worst.valid & (1u << (int)PerfCounter.Gpu)) != 0 ? $", GPU {Ms(worst.gpu)}" : "") + (worst.gcMs > 0 ? $", GC {Ms(worst.gcMs)}" : "") +
                                       $") · Draw {worst.draw} · {FlagNames(worst.flags)}", EditorStyles.miniLabel);
            EditorGUILayout.LabelField(m_WorstCpuFrame != null
                    ? $"CPU는 {m_CpuLag}프레임 뒤({m_WorstCpuFrame.f}) 줄의 값 — 이 구간에서 추정한 CPU 카운터 늦음 (상관 {m_CpuLagR.ToString("0.00", Inv)}). GPU는 같은 줄 값(늦음 추정 안 함)."
                    : m_CpuLag >= 0
                        ? $"CPU 카운터 늦음 {m_CpuLag}프레임으로 추정했지만 그 프레임이 파일에 없어 같은 줄 CPU를 보임 (앞 프레임 값일 수 있음)."
                        : "CPU 카운터 늦음을 추정하지 못해 같은 줄 CPU를 보임 (몇 프레임 앞 값일 수 있음).",
                EditorStyles.miniLabel);
        }

        internal static string FlagNames(int flags)
        {
            var f = (PerfFrameFlags)flags;
            if (f == PerfFrameFlags.None) return "표식 없음";
            var names = new List<string>();
            foreach (PerfFrameFlags v in Enum.GetValues(typeof(PerfFrameFlags)))
                if (v != PerfFrameFlags.None && v != PerfFrameFlags.ExcludedFromJudgement && (f & v) == v) names.Add(v.ToString());
            return string.Join("|", names);
        }

        private void DrawShot(string title = "스크린샷 — 히치 감지 직후 프레임 (히치가 난 그 프레임이 아님)")
        {
            if (m_ShotNote == null) return;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(m_ShotNote, EditorStyles.miniLabel);
            if (m_Shot == null) return;
            float w = Mathf.Min(m_Shot.width, position.width - 300);
            float h = w * m_Shot.height / Mathf.Max(1, m_Shot.width);
            Rect r = GUILayoutUtility.GetRect(w, h, GUILayout.Width(w), GUILayout.Height(h));
            GUI.DrawTexture(r, m_Shot, ScaleMode.ScaleToFit);
        }

        private void DrawOpenScopes(PerfSnapshotMetaRecord meta, double atRaw)
        {
            var listed = meta?.openScopes ?? new PerfOpenScopeRecord[0];
            var inferred = m_InferredScopes;
            if (listed.Length == 0 && inferred.Count == 0) return;
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("열린 스코프 (그 시점)", EditorStyles.boldLabel);
            foreach (var o in listed)
                Row($"tid {o.tid} 깊이 {o.depth}", $"{o.name} · {Sec(o.startMs)}부터 {Ms(atRaw - o.startMs)}" + (o.exceptionSeen ? " · 예외 뒤 닫히지 않음" : ""));
            if (inferred.Count > 0)
            {
                EditorGUILayout.HelpBox("아래는 메타에 없고 이벤트(scope_begin · scope_end)로만 추정한 열린 스코프입니다. 스레드가 끝나 메타에서 빠진 경우일 수 있고, " +
                                        "Mark · 스코프 이벤트가 누락됐으면 틀릴 수 있습니다.", MessageType.None);
                foreach (var o in inferred) Row($"tid {o.tid} (추정)", $"{o.name} · {Sec(o.startMs)}부터");
            }
        }

        /// <summary>atRaw까지의 scope_begin · scope_end를 스레드별 스택으로 맞춰 남은 것 중 메타에 없는 스레드의 것.</summary>
        private List<PerfOpenScopeRecord> InferOpenScopesFromEvents(double atRaw, PerfOpenScopeRecord[] listed)
        {
            var stacks = new Dictionary<int, List<PerfOpenScopeRecord>>();
            foreach (var e in m_Data.EventsByTime)
            {
                if (e.raw > atRaw) break;
                if (e.kind == "scope_begin")
                {
                    if (!stacks.TryGetValue(e.tid, out var st)) stacks[e.tid] = st = new List<PerfOpenScopeRecord>();
                    st.Add(new PerfOpenScopeRecord { name = e.text, startMs = e.raw, tid = e.tid });
                }
                else if (e.kind == "scope_end" && stacks.TryGetValue(e.tid, out var st) && st.Count > 0)
                {
                    st.RemoveAt(st.Count - 1);
                }
            }
            var known = new HashSet<int>(listed.Select(o => o.tid));
            var result = new List<PerfOpenScopeRecord>();
            foreach (var pair in stacks)
                if (!known.Contains(pair.Key)) result.AddRange(pair.Value);
            return result;
        }

        private void DrawEventsInRange(double startMs, double endMs)
        {
            EditorGUILayout.Space(4);
            m_Data.EventRange(startMs, endMs, out int from, out int to);
            EditorGUILayout.LabelField($"이 구간 이벤트 {to - from}건 (events.ndjson을 같은 시간 축으로 맞춤)", EditorStyles.boldLabel);
            var dropped = m_Data.DroppedInRange(startMs, endMs);
            if (dropped.Count > 0)
                EditorGUILayout.HelpBox("이 구간 1초 요약에 누락이 있습니다: " + string.Join(", ", dropped.Select(p => p.Key + " " + p.Value)) +
                                        " — 이 구간 이벤트가 빠졌을 수 있습니다 (writer_lag면 그 1초 이벤트 전체).", MessageType.Warning);
            var events = m_Data.EventsByTime;
            for (int i = from; i < to && i < from + MaxDetailEvents; i++)
            {
                var e = events[i];
                EditorGUILayout.BeginHorizontal();
                var old = GUI.contentColor;
                GUI.contentColor = EventColor(e);
                GUILayout.Label(e.kind, GUILayout.Width(150));
                GUI.contentColor = old;
                GUILayout.Label(Sec(e.raw), GUILayout.Width(70));
                GUILayout.Label(new GUIContent(PerfEventInfo.Describe(e), e.text));
                EditorGUILayout.EndHorizontal();
            }
            if (to - from > MaxDetailEvents) EditorGUILayout.LabelField($"… 외 {to - from - MaxDetailEvents}건 (이벤트 탭에서 보세요)", EditorStyles.miniLabel);
        }
    }
}
