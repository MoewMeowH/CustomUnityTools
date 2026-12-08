"""HB_PerfTools 세션을 Perf.Mark 구간별로 잘라 비교표(Markdown)를 낸다. 표준 라이브러리만 쓴다.

사용:
    python perf_segments.py <세션 폴더> [--warmup 3] [--prefix ""] [--out 표.md]

정의는 뷰어 · report.md의 'Mark 구간'(Editor PerfSegmentStats)과 같다 — 바꾸면 둘 다:
- 구간: mark 하나부터 다음 mark(또는 마지막 1초 요약)까지. mark 텍스트가 구간 이름.
- 구간 시작 뒤 --warmup 초는 뺀다 (조건 전환 직후 흔들림).
- 1초 요약(summary_1s.ndjson) 중 줄 전체(endRaw - max(1000, n × wallAvg) ~ endRaw)가 구간 안에 든 줄만, 일시정지 줄 · 프레임 0 줄은 뺀다.
- 평균은 프레임 수 가중(GPU는 유효 표본 수 가중). 1% low는 초별 최대 프레임의 느린 쪽 k개 평균(근사, k = 프레임 수의 1%).
- 1.2.0 전 녹화기(header.json packageVersion)가 남긴 있을 수 없는 GPU 값(한 프레임이 수 초~long.MaxValue)이 든 초는 GPU를 뺀다.
- header.json에서 안 열린 카운터(CPU · 드로우 · SetPass) 칸은 "-".
"""

import argparse
import json
import math
import os
import struct
import sys

HEAD = ["구간", "초", "fps", "평균 ms", "1% low fps", "최대 ms", "CPU 메인", "CPU 렌더", "GPU", "드로우", "SetPass",
        "메모리 MB", "GC", "히치", "발열", "발열 여유"]
# 런타임 SessionSchema.GpuBoundFrames와 같은 값
GPU_BOUND_FRAMES = 16


def read_ndjson(path):
    rows = []
    if not os.path.exists(path):
        return rows
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                row = json.loads(line)
            except ValueError:
                continue  # 끝이 잘린 줄 (녹화 중 가져온 세션)
            if isinstance(row, dict):
                rows.append(row)
    return rows


def read_header(path):
    """header.json (없거나 깨졌으면 None — 1.2.0 전 세션 · 카운터 모름으로 다룬다)."""
    try:
        with open(path, encoding="utf-8") as f:
            header = json.load(f)
    except (OSError, ValueError):
        return None
    return header if isinstance(header, dict) else None


# Editor PerfSummaryRecord가 float로 읽는 필드 — 같은 값으로 맞춰야 반올림 경계에서 표 끝자리가 같다
FLOAT32_KEYS = ("wallAvg", "wallMax", "cpuMainAvg", "cpuRenderAvg", "gpuAvg", "gpuMax", "drawAvg", "setPassAvg", "headroom")


def as_float32(r):
    r = dict(r)
    for key in FLOAT32_KEYS:
        if key in r:
            r[key] = struct.unpack("<f", struct.pack("<f", float(r[key])))[0]
    return r


def gpu_impossible(r):
    """그 초의 프레임 시간 합 + GPU_BOUND_FRAMES × 최대 프레임보다 큰 GPU 최대 (Editor PerfSessionReader.DropImpossibleGpu와 같음)."""
    return r.get("gpuValidN", 0) > 0 and r.get("gpuMax", 0) > r.get("n", 0) * r.get("wallAvg", 0) + GPU_BOUND_FRAMES * r.get("wallMax", 0)


def recorded_before_gpu_filter(header):
    """1.2.0 전 녹화기의 세션인지 (Editor PerfSessionData.RecordedBeforeGpuFilter와 같음). 헤더 · 버전을 못 읽으면 전으로 본다."""
    parts = str((header or {}).get("packageVersion") or "").split(".")
    if not 2 <= len(parts) <= 4 or not all(p.isdigit() for p in parts):
        return True
    return tuple(int(p) for p in parts) < (1, 2, 0)


def counter_unmeasured(header, counter_id):
    """header.json에서 그 카운터가 안 열렸으면 True (Editor PerfSessionData.CounterValid == false). 헤더 · 카운터가 없으면 모름 → False."""
    for c in (header or {}).get("counters") or []:
        if c.get("id") == counter_id:
            return c.get("valid") is False
    return False


def compute(summaries, events, warmup_sec=3.0, prefix="", header=None):
    marks = sorted((e for e in events if e.get("kind") == "mark" and str(e.get("text") or "").startswith(prefix)),
                   key=lambda e: (e.get("raw", 0), e.get("seq", 0)))
    if not marks or not summaries:
        return []
    summaries = [as_float32(r) for r in summaries]
    drop_gpu = recorded_before_gpu_filter(header)
    session_end = summaries[-1]["endRaw"]
    result = []
    for i, m in enumerate(marks):
        start = m["raw"] + warmup_sec * 1000.0
        end = marks[i + 1]["raw"] if i + 1 < len(marks) else session_end
        # 줄 시작 = endRaw − 그 줄 길이. 긴 프레임이 있으면 버킷이 1초보다 길게 닫히므로 프레임 시간 합(n × wallAvg)과 1초 중 큰 쪽
        rows = [r for r in summaries
                if not r.get("paused") and r.get("n", 0) > 0
                and r["endRaw"] - max(1000.0, r["n"] * r.get("wallAvg", 0)) >= start and r["endRaw"] <= end]
        g = {"name": str(m.get("text") or ""), "secs": len(rows)}
        frames = sum(r["n"] for r in rows)
        g["frames"] = frames
        if frames > 0:
            def weighted(key):
                return sum(r.get(key, 0) * r["n"] for r in rows) / frames
            g["wall"] = weighted("wallAvg")
            g["cpuMain"] = weighted("cpuMainAvg")
            g["cpuRender"] = weighted("cpuRenderAvg")
            g["draw"] = weighted("drawAvg")
            g["setPass"] = weighted("setPassAvg")
            g["wallMax"] = max(r.get("wallMax", 0) for r in rows)
            maxima = sorted((r.get("wallMax", 0) for r in rows), reverse=True)
            k = min(max(1, math.ceil(frames * 0.01)), len(maxima))
            g["p1"] = sum(maxima[:k]) / k
        gpu_rows = [r for r in rows if r.get("gpuValidN", 0) > 0 and not (drop_gpu and gpu_impossible(r))]
        gpu_n = sum(r["gpuValidN"] for r in gpu_rows)
        g["gpu"] = sum(r["gpuAvg"] * r["gpuValidN"] for r in gpu_rows) / gpu_n if gpu_n else None
        mem = [r["totalMem"] for r in rows if r.get("totalMem", 0) > 0]
        g["mem"] = mem[-1] if mem else None
        g["gc"] = sum(r.get("gcCollectN", 0) for r in rows)
        g["hitch"] = sum(r.get("hitchN", 0) for r in rows)
        thermal = [r["thermalStatus"] for r in rows if r.get("thermalStatus", -1) >= 0]
        g["thermal"] = (thermal[0], thermal[-1]) if thermal else None
        head = [r["headroom"] for r in rows if r.get("headroom", -1) >= 0]
        g["headroom"] = (head[0], head[-1]) if head else None
        result.append(g)
    return result


def f(v, digits):
    return f"{v:.{digits}f}"


def rows_of(segments, header=None):
    def m(counter_id, value):
        return "-" if counter_unmeasured(header, counter_id) else value

    def fps(ms):
        return f(1000.0 / ms, 1) if ms > 0 else "-"

    rows = []
    for g in segments:
        if g["secs"] == 0:
            rows.append([g["name"], "0"] + ["-"] * (len(HEAD) - 2))
            continue
        rows.append([
            g["name"], str(g["secs"]), fps(g["wall"]), f(g["wall"], 2), fps(g["p1"]), f(g["wallMax"], 1),
            m("CpuMain", f(g["cpuMain"], 2)), m("CpuRender", f(g["cpuRender"], 2)), f(g["gpu"], 2) if g["gpu"] is not None else "-",
            m("DrawCalls", f(g["draw"], 0)), m("SetPassCalls", f(g["setPass"], 0)),
            f(g["mem"] / (1024.0 * 1024.0), 0) if g["mem"] else "-", str(g["gc"]), str(g["hitch"]),
            f"{g['thermal'][0]}→{g['thermal'][1]}" if g["thermal"] else "-",
            f(g["headroom"][0], 2) + "→" + f(g["headroom"][1], 2) if g["headroom"] else "-",
        ])
    return rows


def note(warmup_sec, prefix):
    return (f"mark부터 다음 mark까지, 시작 뒤 {f(warmup_sec, 1)}초 제외 · 일시정지 제외"
            + (f" · '{prefix}'로 시작하는 mark만" if prefix else "")
            + " · 평균은 프레임 수 가중 · 1% low는 초별 최대 프레임의 느린 쪽 k개 평균(근사) · 시간은 ms")


LINE_BREAKS = ("\r", "\n", chr(0x2028), chr(0x2029))


def cell(text):
    """표 칸 (mark 이름은 게임이 준 글) — Editor PerfMarkdownExporter.Cell과 같게: \\ ` < [ ] ! | 앞에 백슬래시
    (코드 구간 · HTML 태그 · 링크 · 원격 이미지로 읽히지 않게), 줄바꿈(CR · LF · U+2028 · U+2029)은 공백, 비면 -."""
    text = str(text)
    if not text:
        return "-"
    out = []
    for c in text:
        if c in LINE_BREAKS:
            out.append(" ")
        elif c in "\\`<[]!|":
            out.append("\\" + c)
        else:
            out.append(c)
    return "".join(out)


def markdown(rows, warmup_sec, prefix):
    lines = ["| " + " | ".join(HEAD) + " |", "|" + "---|" * len(HEAD)]
    lines += ["| " + " | ".join(cell(c) for c in r) + " |" for r in rows]
    return "\n".join(lines) + "\n\n> " + note(warmup_sec, prefix) + "\n"


def main(argv=None):
    ap = argparse.ArgumentParser(description="Per-mark segment table of an HB_PerfTools session (Markdown).")
    ap.add_argument("session", help="session folder (header.json · summary_1s.ndjson · events.ndjson)")
    ap.add_argument("--warmup", type=float, default=3.0, help="seconds to skip after each mark")
    ap.add_argument("--prefix", default="", help="only marks starting with this text start a segment")
    ap.add_argument("--out", help="write Markdown here (default: stdout)")
    args = ap.parse_args(argv)

    summaries = read_ndjson(os.path.join(args.session, "summary_1s.ndjson"))
    events = read_ndjson(os.path.join(args.session, "events.ndjson"))
    if not summaries:
        sys.exit("summary_1s.ndjson is empty or missing")
    header = read_header(os.path.join(args.session, "header.json"))
    segments = compute(summaries, events, args.warmup, args.prefix, header)
    if not segments:
        sys.exit("no mark events (call Perf.Mark or perf_cmd.py mark when a condition starts)")
    text = markdown(rows_of(segments, header), args.warmup, args.prefix)
    if args.out:
        with open(args.out, "w", encoding="utf-8") as fp:
            fp.write(text)
        print(f"saved: {args.out}")
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        print(text, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
