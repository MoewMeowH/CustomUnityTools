"""HB_PerfTools 상시 감시. 기기 logcat(태그 HBPerf)의 1초 요약을 읽어 규칙으로 판정하고, 이상이면 원격 명령을 보내 결과를 PC로 가져온다.

사용:
    python perf_watch.py [--config perf_config.json] [--serial SERIAL] [--port 34990] [--out HBPerfSessions]

Ctrl+C로 끝낸다. 결과: <out>/perf_remote_events.jsonl, <out>/<세션>/ (저널 + 저장 · 조사 파일)
"""

import argparse
import queue
import sys
import threading
import time

import perf_common as pc

WATCH_CENSUS_LABEL = "watch"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Watch HB_PerfTools 1 s summaries over adb and save / census on anomalies.")
    parser.add_argument("--config", help="JSON config (default: perf_config.json next to this script, if present)")
    parser.add_argument("--package", help="app id; when set, only trust logcat lines from that app's process")
    parser.add_argument("--serial", help="adb device serial")
    parser.add_argument("--port", type=int, help="remote command port on the device (the PC side port is picked by adb)")
    parser.add_argument("--out", help="output folder")
    args = parser.parse_args(argv)

    config = pc.load_config(args.config)
    if args.serial:
        config["serial"] = args.serial
    if args.package:
        config["package"] = args.package
    if args.port:
        config["port"] = args.port
    if args.out:
        config["out_dir"] = args.out

    adb = pc.resolve_adb(config)
    port = config["port"]
    try:
        serial = adb.ensure_device()
        local_port = adb.forward(port)
    except pc.AdbError as e:
        sys.exit(str(e))

    events = pc.Events(config["out_dir"], serial)
    print(f"[watch] adb={adb.path} device={serial} port={port} (PC {local_port}) out={events.out_dir}", flush=True)
    events.write({"type": "watch_start", "port": port, "localPort": local_port, "config": config})

    watcher = Watcher(adb, port, local_port, config, events)
    try:
        watcher.run()
    except KeyboardInterrupt:
        events.write({"type": "watch_end", "why": "interrupted"})
        return 0
    finally:
        watcher.stop_logcat()
        adb.remove_forward(watcher.local_port, port)


class Watcher:
    def __init__(self, adb, port, local_port, config, events):
        self.adb = adb
        self.port = port
        # 다시 찾을 때 이 forward가 사라졌으면(기기가 끊겼다 붙음) 새 PC 포트를 받는다 — 옛 포트는 다른 기기가 받았을 수 있다
        self.local_port = local_port
        self.config = config
        self.events = events
        self.rules = pc.Rules(config)
        self.token = None
        self.pid = None
        self.session = None
        self.logcat = None
        self.lines = queue.Queue()
        self.count = 0
        self.baseline_done = not config["baseline_census"]
        self.thermal_last = None
        self.last_summary = time.time()

    def run(self):
        self.connect()
        while True:
            try:
                line = self.lines.get(timeout=1.0)
            except queue.Empty:
                line = None

            # 요약이 한동안 없으면(앱 재시작 · 종료 · 백그라운드 · logcat 끊김) 토큰과 pid를 다시 찾는다.
            if time.time() - self.last_summary > self.config["stale_sec"]:
                print("[watch] no summary for a while; looking for the recorder again", flush=True)
                self.connect()
                continue
            if line is None:
                continue
            try:
                self.handle(line)
            except Exception as e:  # 줄 하나가 이상해도 감시는 이어 간다.
                print(f"[watch] error handling a line: {type(e).__name__}: {e}", flush=True)
                self.events.write({"type": "error", "where": "line", "error": f"{type(e).__name__}: {e}"})

    def connect(self):
        """토큰 · pid를 찾을 때까지 기다린 뒤, 그 pid의 logcat만 읽는다."""
        self.stop_logcat()
        waited = False
        while True:
            try:
                if not self.adb.has_forward(self.local_port, self.port):
                    self.local_port = self.adb.forward(self.port)
                found = pc.discover(self.adb, self.local_port, self.config.get("package"))
            except (pc.AdbError, OSError) as e:
                found = None
                print(f"[watch] {e}", flush=True)
            if found:
                break
            if not waited:
                print("[watch] waiting for the app (HB_PERF build with Remote Commands on) ...", flush=True)
                waited = True
            time.sleep(3)

        token, pid, status = found
        if pid != self.pid or status.get("session") != self.session:
            self.rules.reset()
            self.baseline_done = not self.config["baseline_census"]
        self.token, self.pid, self.session = token, pid, status.get("session")
        print(f"[watch] recorder found: app={status.get('app')} pid={pid} session={self.session}", flush=True)
        self.events.write({"type": "recorder_found", "app": status.get("app"), "appVersion": status.get("appVersion"),
                           "pid": pid, "session": self.session})

        # -T 1: 버퍼의 마지막 줄 하나부터 이어 읽는다 (오래된 세션 줄을 판정에 섞지 않음).
        self.logcat = self.adb.popen("logcat", "-T", "1", "-v", "brief", f"--pid={pid}", "-s", f"{pc.LOGCAT_TAG}:I")
        self.lines = queue.Queue()
        threading.Thread(target=_pump, args=(self.logcat.stdout, self.lines), daemon=True).start()
        self.last_summary = time.time()

    def stop_logcat(self):
        if self.logcat is not None:
            self.logcat.terminate()
            self.logcat = None

    def handle(self, line):
        summary = pc.parse_logcat_line(line)
        if summary is None or summary["_pid"] != self.pid or summary["_token"] != self.token:
            return
        self.last_summary = time.time()

        self.count += 1
        every = self.config["print_every"]
        if every and self.count % every == 0:
            print(f"[watch] t={summary.get('t'):.0f}s frames={summary.get('n')} frame={summary.get('wallAvg')}ms "
                  f"cpu={summary.get('cpuMainAvg')}ms total={pc.fmt_mb(summary.get('totalMem'))} "
                  f"gc={pc.fmt_mb(summary.get('gcUsed'))} hitches={summary.get('hitchN')}", flush=True)
        self._thermal(summary)

        actions = self.rules.feed(summary)
        if not self.baseline_done and not summary.get("paused"):
            self.baseline_done = True
            actions.insert(0, {"kind": "census", "reason": "baseline", "detail": {}})

        for action in actions:
            self.act(summary, action)

    def _thermal(self, summary):
        """발열 단계(녹화기 요약의 thermalStatus, -1 = 값 없음)가 오르면 기록만 한다."""
        status = summary.get("thermalStatus")
        if not isinstance(status, int) or status < 0:
            return
        if self.thermal_last is not None and status > self.thermal_last:
            print(f"[watch] thermal status {self.thermal_last} -> {status}", flush=True)
            self.events.write({"type": "thermal", "from": self.thermal_last, "to": status, "t": summary.get("t")})
        self.thermal_last = status

    def act(self, summary, action):
        print(f"[watch] {action['reason']} -> {action['kind']} {action.get('detail', {})}", flush=True)
        # census는 한 라벨(watch)로 찍는다 — 뷰어가 같은 라벨의 앞 조사(시작 기준 포함)와 비교한다. 사유는 이벤트에 남긴다
        label = WATCH_CENSUS_LABEL if action["kind"] == "census" else action["reason"]
        try:
            event = pc.run_action(self.adb, self.local_port, self.token, action["kind"], label, self.config["out_dir"],
                                  pull=self.config["pull"])
        except (OSError, ValueError, pc.AdbError) as e:
            event = {"type": "action", "kind": action["kind"], "label": label, "error": f"{type(e).__name__}: {e}"}
        event["reason"] = action["reason"]
        event["source"] = "watch"
        event["detail"] = action.get("detail", {})
        event["t"] = summary.get("t")
        self.events.write(event)
        # 명령에 걸린 시간만큼 기기 시계도 흘렀으므로 그만큼 더 뺀다.
        self.rules.notify_capture(summary.get("t", 0) + event.get("seconds", 0))
        self.last_summary = time.time()
        reply = event.get("reply", {})
        where = event.get("error") or reply.get("error") or reply.get("file")
        print(f"[watch]   -> {where}", flush=True)


def _pump(stream, out):
    for line in stream:
        out.put(line)


if __name__ == "__main__":
    sys.exit(main())
