"""perf_segments 단위 시험. 실행: python -m unittest discover -s tests (Tools~ 폴더에서)

segments_fixture/expected_rows.tsv는 Editor 시험(ViewerDataTests의 Segments_MatchSharedFixture)도 같이 읽는다 —
두 구현(C# PerfSegmentStats · 이 스크립트)이 같은 표를 내는지 맞춘다.
"""

import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

import perf_segments as ps  # noqa: E402

FIXTURE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "segments_fixture")


def fixture():
    return (ps.read_ndjson(os.path.join(FIXTURE, "summary_1s.ndjson")),
            ps.read_ndjson(os.path.join(FIXTURE, "events.ndjson")),
            ps.read_header(os.path.join(FIXTURE, "header.json")))


def second(end_raw, n=60, wall=16.0, wall_max=20.0, **extra):
    row = {"endRaw": end_raw, "n": n, "wallAvg": wall, "wallMax": wall_max}
    row.update(extra)
    return row


def mark(raw, text, seq=1):
    return {"kind": "mark", "seq": seq, "raw": raw, "text": text}


class SegmentTests(unittest.TestCase):
    def test_shared_fixture(self):
        summaries, events, header = fixture()
        with open(os.path.join(FIXTURE, "expected_rows.tsv"), encoding="utf-8") as f:
            expected = [line.rstrip("\n").split("\t") for line in f if line.strip()]
        self.assertEqual(ps.rows_of(ps.compute(summaries, events, 3.0, "", header), header), expected)

    def test_warmup_paused_and_bounds(self):
        sums = [second(2000), second(3000), second(4000, paused=True), second(5000), second(6000)]
        segs = ps.compute(sums, [mark(500, "a")], warmup_sec=1.0)
        # 시작 1500: [1000,2000]은 시작 전, 4000은 일시정지 → 3000 · 5000 · 6000
        self.assertEqual(segs[0]["secs"], 3)
        segs = ps.compute(sums, [mark(500, "a")], warmup_sec=0)
        self.assertEqual(segs[0]["secs"], 4)

    def test_prefix_and_zero_length(self):
        sums = [second(1000 * k) for k in range(1, 10)]
        events = [mark(0, "cond_a", 1), mark(0.5, "aux", 2), mark(5000, "cond_b", 3)]
        names = [g["name"] for g in ps.compute(sums, events, 0)]
        self.assertEqual(names, ["cond_a", "aux", "cond_b"])
        self.assertEqual(ps.compute(sums, events, 0)[0]["secs"], 0, "같은 순간의 다음 mark가 끊은 구간은 0초")
        segs = ps.compute(sums, events, 0, prefix="cond_")
        self.assertEqual([g["name"] for g in segs], ["cond_a", "cond_b"])
        # aux를 건너뛰어 cond_a가 cond_b까지: endRaw 1000~5000
        self.assertEqual(segs[0]["secs"], 5)

    def test_impossible_gpu_second_is_skipped(self):
        sums = [second(1000, gpuAvg=10.0, gpuMax=12.0, gpuValidN=60),
                second(2000, gpuAvg=153722863616.0, gpuMax=9223372013568.0, gpuValidN=60)]
        self.assertAlmostEqual(ps.compute(sums, [mark(0, "a")], 0)[0]["gpu"], 10.0)
        self.assertAlmostEqual(ps.compute(sums, [mark(0, "a")], 0, header={"packageVersion": "1.1.0"})[0]["gpu"], 10.0)
        # 1.2.0 녹화기는 이미 걸렀으므로 다시 거르지 않는다 (Editor와 같음)
        self.assertGreater(ps.compute(sums, [mark(0, "a")], 0, header={"packageVersion": "1.2.0"})[0]["gpu"], 1e9)

    def test_recorded_before_gpu_filter(self):
        self.assertTrue(ps.recorded_before_gpu_filter(None))
        self.assertTrue(ps.recorded_before_gpu_filter({"packageVersion": "1.1.0"}))
        self.assertTrue(ps.recorded_before_gpu_filter({"packageVersion": "x"}))
        self.assertFalse(ps.recorded_before_gpu_filter({"packageVersion": "1.2.0"}))
        self.assertFalse(ps.recorded_before_gpu_filter({"packageVersion": "1.10.0"}))

    def test_unmeasured_counter_is_dash(self):
        header = {"counters": [{"id": "CpuRender", "valid": False}, {"id": "DrawCalls", "valid": True}]}
        row = ps.rows_of(ps.compute([second(1000, cpuRenderAvg=0.0, drawAvg=50.0)], [mark(0, "a")], 0), header)[0]
        self.assertEqual(row[ps.HEAD.index("CPU 렌더")], "-")
        self.assertEqual(row[ps.HEAD.index("드로우")], "50")

    def test_long_summary_line_starts_before_warmup_end(self):
        # mark 0, 워밍업 3초: endRaw 4200 줄은 3.4초 로드 프레임을 품어 실제로 4200 - 3500 = 700부터 → 뺀다
        sums = [second(4200, n=2, wall=1750.0, wall_max=3400.0), second(5200), second(6200)]
        segs = ps.compute(sums, [mark(0, "a")], 3.0)
        self.assertEqual(segs[0]["secs"], 2)
        self.assertEqual(segs[0]["wallMax"], 20.0)

    def test_zero_wall_does_not_divide_by_zero(self):
        row = ps.rows_of(ps.compute([second(1000, wall=0.0, wall_max=0.0)], [mark(0, "a")], 0))[0]
        self.assertEqual(row[2], "-")
        self.assertEqual(row[4], "-")

    def test_one_percent_low_uses_slowest_seconds(self):
        # 프레임 300 → k = 3 → 초별 최대 중 느린 3개 (40, 30, 25) 평균
        sums = [second(1000 * (i + 1), wall_max=m) for i, m in enumerate([20, 40, 25, 30, 21])]
        self.assertAlmostEqual(ps.compute(sums, [mark(0, "a")], 0)[0]["p1"], 95 / 3)

    def test_markdown_escapes_names(self):
        # Editor PerfMarkdownExporter.Cell과 같은 규칙 (원격 이미지 · HTML 태그 · 링크로 읽히지 않게)
        text = ps.markdown([["a|b`c![x](h)<i>"] + ["-"] * (len(ps.HEAD) - 1)], 3.0, "")
        self.assertIn(r"a\|b\`c\!\[x\](h)\<i>", text)

    def test_main_writes_file(self):
        with tempfile.TemporaryDirectory() as d:
            out = os.path.join(d, "t.md")
            self.assertEqual(ps.main([FIXTURE, "--out", out]), 0)
            with open(out, encoding="utf-8") as f:
                text = f.read()
        self.assertIn("| cond_b | 3 |", text)


if __name__ == "__main__":
    unittest.main()
