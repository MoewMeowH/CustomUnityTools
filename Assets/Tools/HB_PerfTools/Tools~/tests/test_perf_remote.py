"""원격 PC 스크립트 단위 시험. 실행: python -m unittest discover -s tests (Tools~ 폴더에서)"""

import json
import os
import socket
import sys
import tempfile
import threading
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

import perf_common as pc  # noqa: E402

SESSION = "20261202_101500_abc123"


def config(**overrides):
    c = json.loads(json.dumps(pc.DEFAULT_CONFIG))
    pc._merge(c, overrides)
    return c


def summary(t, total=100 * 1048576, frame=16.0, n=60, session=SESSION, paused=False):
    return {"t": float(t), "n": n, "wallAvg": frame, "totalMem": total, "paused": paused, "_session": session}


def logcat_line(pid, token, s, session=SESSION):
    return f'I/HBPerf  ({pid:5d}): ' + json.dumps({"token": token, "pid": pid, "session": session, "s": s}) + "\n"


class ParseTests(unittest.TestCase):
    def test_logcat_line(self):
        data = pc.parse_logcat_line(logcat_line(12345, "tok", {"t": 12.5, "n": 60, "wallAvg": 16.6, "totalMem": 1024}))
        self.assertEqual(data["t"], 12.5)
        self.assertEqual((data["_pid"], data["_token"], data["_session"]), (12345, "tok", SESSION))
        # 태그를 채우는 빈칸이 없어도 된다.
        self.assertEqual(pc.parse_logcat_line('I/HBPerf(777): ' + json.dumps({"token": "a", "session": SESSION, "s": {"t": 1, "n": 1}}))["_pid"], 777)

    def test_logcat_rejects_wrong_types(self):
        good = {"t": 1, "n": 1}
        bad_docs = [
            {"token": "a", "session": SESSION},                          # s 없음
            {"token": 1, "session": SESSION, "s": good},                 # token 타입
            {"token": "a", "session": "../x", "s": good},                # 세션 이름 모양
            {"token": "a", "session": SESSION, "s": {"t": "x", "n": 1}},
            {"token": "a", "session": SESSION, "s": {"t": 1}},           # n 없음
            {"token": "a", "session": SESSION, "s": {"t": 1, "n": 1, "totalMem": "x"}},
            {"token": "a", "session": SESSION, "s": {"t": 1, "n": 1, "wallAvg": [1]}},
            {"token": "a", "session": SESSION, "s": {"t": 1, "n": 1, "paused": 1}},
            [1, 2],
        ]
        for doc in bad_docs:
            self.assertIsNone(pc.parse_logcat_line("I/HBPerf(1): " + json.dumps(doc)), doc)
        self.assertIsNone(pc.parse_logcat_line("I/Other(1): " + json.dumps({"token": "a", "session": SESSION, "s": good})))

    def test_logcat_other_lines(self):
        self.assertIsNone(pc.parse_logcat_line("--------- beginning of main"))
        self.assertIsNone(pc.parse_logcat_line("I/HBPerf(1): not json"))
        self.assertIsNone(pc.parse_logcat_line('I/HBPerf(1): {"broken":'))

    def test_devices(self):
        text = "List of devices attached\nR5CT1\tdevice\nemulator-5554\tunauthorized\n\n"
        self.assertEqual(pc.parse_devices(text), (["R5CT1"], {"emulator-5554": "unauthorized"}))

    def test_check_safe(self):
        self.assertEqual(pc.check_safe("leak_1.a-b", "x"), "leak_1.a-b")
        for bad in ("..", ".a", "a.", "a/b", "a b", "", "x" * 65, "한글", None):
            with self.assertRaises(ValueError):
                pc.check_safe(bad, "x")


class FindAdbTests(unittest.TestCase):
    def test_env_then_path(self):
        with tempfile.TemporaryDirectory() as d:
            fake = os.path.join(d, "adb.exe")
            open(fake, "w").close()
            self.assertEqual(pc.find_adb(environ={"HB_ADB": fake}, which=lambda _: "/on/path/adb", unity_roots=[]), fake)
            self.assertEqual(pc.find_adb(environ={}, which=lambda _: "/on/path/adb", unity_roots=[]), "/on/path/adb")

    def test_android_studio_sdk(self):
        exe = "adb.exe" if os.name == "nt" else "adb"
        with tempfile.TemporaryDirectory() as d:
            tools = os.path.join(d, "Android", "Sdk", "platform-tools")
            os.makedirs(tools)
            open(os.path.join(tools, exe), "w").close()
            found = pc.find_adb(environ={"LOCALAPPDATA": d}, which=lambda _: None, unity_roots=[])
            self.assertEqual(found, os.path.join(tools, exe))

    def test_newest_unity_install(self):
        exe = "adb.exe" if os.name == "nt" else "adb"
        with tempfile.TemporaryDirectory() as d:
            made = []
            for version in ("6000.3.28f1", "7000.0.0a8", "6000.6.8f1"):
                tools = os.path.join(d, version, "platform-tools")
                os.makedirs(tools)
                open(os.path.join(tools, exe), "w").close()
                made.append(os.path.join(tools, exe))
            found = pc.find_adb(environ={}, which=lambda _: None, unity_roots=[os.path.join(d, "*", "platform-tools")])
            self.assertEqual(found, made[1])

    def test_none(self):
        self.assertIsNone(pc.find_adb(environ={}, which=lambda _: None, unity_roots=[]))


class RulesTests(unittest.TestCase):
    def test_leak_fires_on_steady_growth_once_per_cooldown(self):
        rules = pc.Rules(config(leak={"window_sec": 60, "min_samples": 30, "slope_kb_per_sec": 64}, cooldown_sec=120))
        fired = []
        for i in range(200):
            for a in rules.feed(summary(i, 100 * 1048576 + i * 100 * 1024)):  # 100KB/s
                fired.append((i, a))
        self.assertEqual([a["reason"] for _, a in fired], ["leak", "leak"])
        self.assertEqual(fired[0][1]["kind"], "census")
        self.assertGreaterEqual(fired[0][0], 54)  # 창이 0.9 이상 찬 뒤
        self.assertGreaterEqual(fired[1][0] - fired[0][0], 120)

    def test_no_leak_on_flat_noise_or_slow_growth(self):
        rules = pc.Rules(config(leak={"window_sec": 60, "min_samples": 30, "slope_kb_per_sec": 64}))
        for i in range(200):
            noise = (i * 7919 % 13) * 1048576
            self.assertEqual(rules.feed(summary(i, 200 * 1048576 + noise)), [])
        rules = pc.Rules(config(leak={"window_sec": 60, "min_samples": 30, "slope_kb_per_sec": 64}))
        for i in range(200):
            self.assertEqual(rules.feed(summary(i, 100 * 1048576 + i * 10 * 1024)), [])

    def test_overload_needs_sustain(self):
        rules = pc.Rules(config(overload={"frame_budget_ms": 33.3, "sustain_sec": 5}, leak={"enabled": False}))
        frames = [50, 50, 50, 16, 50, 50, 50, 50, 50, 50]
        # 1초 구간 (n = 20 × 50ms). 3번째에서 끊기고, 4번 구간 시작부터 세어 끝이 5초가 되는 8번에서 낸다.
        fired = [i for i, f in enumerate(frames) if rules.feed(summary(i, frame=f, n=20 if f == 50 else 60))]
        self.assertEqual(fired, [8])
        self.assertEqual(rules.feed(summary(10, frame=50, n=20)), [])  # 쿨다운

    def test_overload_counts_interval_length(self):
        rules = pc.Rules(config(overload={"frame_budget_ms": 33.3, "sustain_sec": 5}, leak={"enabled": False}))
        # 50ms × 200프레임 = 10초짜리 줄 하나로 이미 5초를 넘는다.
        actions = rules.feed(summary(10, frame=50, n=200))
        self.assertEqual([a["kind"] for a in actions], ["save"])

    def test_paused_breaks_overload(self):
        rules = pc.Rules(config(overload={"frame_budget_ms": 33.3, "sustain_sec": 3}, leak={"enabled": False}))
        self.assertEqual(rules.feed(summary(0, frame=50, n=20)), [])
        self.assertEqual(rules.feed(summary(1, frame=50, n=20)), [])
        self.assertEqual(rules.feed(summary(2, frame=0, n=0, paused=True)), [])
        self.assertEqual(rules.feed(summary(3, frame=50, n=20)), [])
        self.assertEqual(rules.feed(summary(4, frame=50, n=20)), [])
        self.assertEqual(len(rules.feed(summary(5, frame=50, n=20))), 1)

    def test_ignore_after_capture_and_reset_on_new_session(self):
        rules = pc.Rules(config(overload={"frame_budget_ms": 33.3, "sustain_sec": 2}, leak={"enabled": False},
                                post_capture_ignore_sec=5, cooldown_sec=0))
        self.assertEqual(rules.feed(summary(1, frame=50, n=20)), [])
        self.assertEqual(len(rules.feed(summary(2, frame=50, n=20))), 1)
        rules.notify_capture(3)
        for i in range(3, 8):
            self.assertEqual(rules.feed(summary(i, frame=50, n=20)), [], i)
        # 앱 재시작: 새 세션 → 무시 구간도 풀린다.
        other = "20261202_102000_def456"
        self.assertEqual(rules.feed(summary(0.5, frame=50, n=20, session=other)), [])
        self.assertEqual(len(rules.feed(summary(1.5, frame=50, n=20, session=other))), 1)


class ReplyTests(unittest.TestCase):
    def test_location_and_files(self):
        reply = {"session": SESSION, "dir": f"/storage/emulated/0/Android/data/com.x/files/HBPerf/{SESSION}",
                 "file": "manual/0003.ndjson", "screenshotFile": "manual/0003.rgb"}
        self.assertEqual(pc.check_reply_location(reply)[0], SESSION)
        self.assertEqual(pc.reply_files(reply), ["manual/0003.ndjson", "manual/0003.rgb"])

    def test_rejects_bad_location(self):
        for session, d in ((SESSION, "/x/other"), ("../up", "/x/../up"), (SESSION, "relative/" + SESSION),
                           (SESSION, f"/x/../{SESSION}")):
            with self.assertRaises(ValueError, msg=(session, d)):
                pc.check_reply_location({"session": session, "dir": d})

    def test_rejects_bad_files(self):
        for f in ("../header.json", "manual/1.ndjson", "hitches/0001_00.ndjson", "memory/0001.snap/..", "/abs/0001.json"):
            with self.assertRaises(ValueError, msg=f):
                pc.reply_files({"file": f})


class SocketTests(unittest.TestCase):
    def test_send_command_roundtrip(self):
        received = []
        port = _serve_once(b'{"ok":true,"cmd":"status"}\n', received)
        reply = pc.send_command(port, "status", "abc123", timeout=5)
        self.assertEqual(received, ["status token=abc123\n"])
        self.assertTrue(reply["ok"])

    def test_send_command_caps_reply_size(self):
        port = _serve_once(b"x" * (pc.MAX_REPLY_BYTES + 70000))
        with self.assertRaises(ConnectionError):
            pc.send_command(port, "status", timeout=5)

    def test_run_action_without_pull(self):
        received = []
        port = _serve_once(json.dumps({"ok": True, "cmd": "census", "id": 2, "file": "census/0002.json",
                                       "session": SESSION, "dir": "/x/" + SESSION}).encode() + b"\n", received)
        with tempfile.TemporaryDirectory() as d:
            event = pc.run_action(None, port, "tok", "census", "leak", d, pull=False)
        self.assertEqual(received, ["census label=leak token=tok\n"])
        self.assertEqual(event["reply"]["file"], "census/0002.json")
        self.assertNotIn("local", event)
        self.assertNotIn("error", event)
        with self.assertRaises(ValueError):
            pc.run_action(None, port, "tok", "save", "../x", ".", pull=False)

    def test_run_action_rejects_bad_reply(self):
        for reply in ({"ok": True, "session": "../up", "dir": "/x/../up", "file": "manual/0001.ndjson"},
                      {"ok": True, "session": SESSION, "dir": "/x/" + SESSION, "file": "../../etc/x"}):
            port = _serve_once(json.dumps(reply).encode() + b"\n")
            with tempfile.TemporaryDirectory() as d:
                event = pc.run_action(None, port, "tok", "save", "manual", d)
            self.assertIn("error", event, reply)
            self.assertNotIn("local", event)

    def test_run_action_pulls_journal_and_files(self):
        port = _serve_once(json.dumps({"ok": True, "cmd": "save", "id": 1, "file": "manual/0001.ndjson",
                                       "screenshotFile": "manual/0001.rgb", "session": SESSION,
                                       "dir": "/d/" + SESSION}).encode() + b"\n")

        class FakeAdb:
            def __init__(self):
                self.pulled = []

            def pull(self, remote, local):
                self.pulled.append(remote)
                with open(local, "w") as f:
                    f.write("x")

        adb = FakeAdb()
        with tempfile.TemporaryDirectory() as d:
            event = pc.run_action(adb, port, "tok", "save", "manual", d)
            self.assertTrue(os.path.isfile(os.path.join(d, SESSION, "manual", "0001.rgb")))
            self.assertTrue(os.path.isfile(os.path.join(d, ".gitignore")))
        self.assertEqual(adb.pulled, [f"/d/{SESSION}/header.json", f"/d/{SESSION}/summary_1s.ndjson",
                                      f"/d/{SESSION}/events.ndjson", f"/d/{SESSION}/manual/0001.ndjson",
                                      f"/d/{SESSION}/manual/0001.rgb"])
        self.assertEqual(len(event["local"]), 5)

    def test_discover_checks_token_pid_and_session(self):
        received = []
        port = _serve_once(json.dumps({"ok": True, "cmd": "status", "pid": 200, "session": SESSION, "app": "com.x"}).encode() + b"\n",
                           received)

        class FakeAdb:
            def run(self, *args, timeout=60):
                return (logcat_line(300, "fake", {"t": 1, "n": 1}) +
                        logcat_line(200, "real", {"t": 2, "n": 1}))

        token, pid, status = pc.discover(FakeAdb(), port)
        self.assertEqual((token, pid), ("real", 200))
        self.assertEqual(received, ["status token=real\n"])


class HardeningTests(unittest.TestCase):
    def test_trailing_newline_is_rejected(self):
        with self.assertRaises(ValueError):
            pc.check_safe("tok\n", "token")
        with self.assertRaises(ValueError):
            pc.check_reply_location({"session": SESSION + "\n", "dir": "/x/" + SESSION + "\n"})
        with self.assertRaises(ValueError):
            pc.reply_files({"file": "manual/0001.ndjson\n"})
        self.assertIsNone(pc.parse_logcat_line('I/HBPerf(1): ' + json.dumps({"token": "a", "session": SESSION + "\n", "s": {"t": 1, "n": 1}})))

    def test_five_digit_numbers(self):
        self.assertEqual(pc.reply_files({"file": "census/10000.json"}), ["census/10000.json"])

    def test_discover_with_package_ignores_other_processes_and_apps(self):
        received = []
        port = _serve_once(json.dumps({"ok": True, "cmd": "status", "pid": 200, "session": SESSION, "app": "com.game"}).encode() + b"\n",
                           received)

        class FakeAdb:
            def run(self, *args, timeout=60):
                if args[:2] == ("shell", "pidof"):
                    return "200\n"
                return (logcat_line(200, "real", {"t": 1, "n": 1}) +
                        logcat_line(300, "fake", {"t": 2, "n": 1}))  # 다른 프로세스가 나중에 쓴 줄

        token, pid, _ = pc.discover(FakeAdb(), port, "com.game")
        self.assertEqual((token, pid), ("real", 200))
        self.assertEqual(received, ["status token=real\n"], "다른 프로세스 줄의 토큰은 보내지 않음")

    def test_discover_with_package_rejects_other_app_status(self):
        port = _serve_once(json.dumps({"ok": True, "cmd": "status", "pid": 200, "session": SESSION, "app": "com.other"}).encode() + b"\n")

        class FakeAdb:
            def run(self, *args, timeout=60):
                return "200\n" if args[:2] == ("shell", "pidof") else logcat_line(200, "tok", {"t": 1, "n": 1})

        self.assertIsNone(pc.discover(FakeAdb(), port, "com.game"))

    def test_discover_tries_are_capped(self):
        sent = []

        def fake_send(port, line, token=None, timeout=0):
            sent.append(token)
            raise ConnectionError("no")

        class FakeAdb:
            def run(self, *args, timeout=60):
                return "".join(logcat_line(1000 + i, f"t{i}", {"t": i, "n": 1}) for i in range(30))

        original = pc.send_command
        pc.send_command = fake_send
        try:
            self.assertIsNone(pc.discover(FakeAdb(), 1))
        finally:
            pc.send_command = original
        self.assertEqual(len(sent), pc.MAX_DISCOVER_TRIES)


class OutDirTests(unittest.TestCase):
    def test_events_creates_gitignore(self):
        with tempfile.TemporaryDirectory() as d:
            out = os.path.join(d, "HBPerfSessions")
            pc.Events(out).write({"type": "x"})
            with open(os.path.join(out, ".gitignore"), encoding="utf-8") as f:
                self.assertEqual(f.read(), "*\n")

    def test_events_carry_device(self):
        with tempfile.TemporaryDirectory() as d:
            pc.Events(d, "SERIAL_A").write({"type": "x"})
            pc.Events(d).write({"type": "y"})
            with open(os.path.join(d, "perf_remote_events.jsonl"), encoding="utf-8") as f:
                rows = [json.loads(line) for line in f]
        self.assertEqual(rows[0]["device"], "SERIAL_A")
        self.assertNotIn("device", rows[1])


class RecordingAdb(pc.Adb):
    """adb를 띄우지 않고 인자만 남긴다. output = forward tcp:0의 표준 출력, listed = forward --list 출력."""

    def __init__(self, serial, output="", fail=False, listed=""):
        super().__init__("adb", serial)
        self.calls = []
        self.output = output
        self.fail = fail
        self.listed = listed

    def run(self, *args, timeout=60):
        self.calls.append(self._base()[1:] + list(args))
        if self.fail:
            raise pc.AdbError("gone")
        return self.listed if args[:2] == ("forward", "--list") else self.output


class ForwardTests(unittest.TestCase):
    def test_auto_local_port_per_device(self):
        a, b = RecordingAdb("A", "45001\n"), RecordingAdb("B", "45002\n")
        self.assertEqual(a.forward(34990), 45001)
        self.assertEqual(b.forward(34990), 45002)
        self.assertEqual(a.calls, [["-s", "A", "forward", "tcp:0", "tcp:34990"]])
        self.assertEqual(b.calls, [["-s", "B", "forward", "tcp:0", "tcp:34990"]])

    def test_no_port_reported_is_an_error(self):
        with self.assertRaises(pc.AdbError):
            RecordingAdb("A", "").forward(34990)

    def test_has_forward_matches_this_device_only(self):
        listed = "B tcp:45001 tcp:34990\nA tcp:45002 tcp:34990\n"
        adb = RecordingAdb("A", listed=listed)
        self.assertTrue(adb.has_forward(45002, 34990))
        # 끊겼다 붙는 사이 옛 PC 포트를 다른 기기(B)가 받았으면 내 것이 아니다
        self.assertFalse(adb.has_forward(45001, 34990))

    def test_remove_forward_only_removes_own(self):
        adb = RecordingAdb("A", listed="B tcp:45001 tcp:34990\nA tcp:45002 tcp:34990\n")
        adb.remove_forward(45001, 34990)
        adb.remove_forward(45002, 34990)
        removed = [c for c in adb.calls if "--remove" in c]
        self.assertEqual(removed, [["-s", "A", "forward", "--remove", "tcp:45002"]])

    def test_remove_forward_ignores_adb_failure(self):
        adb = RecordingAdb("A", fail=True)
        adb.remove_forward(45001, 34990)
        self.assertEqual(adb.calls, [["-s", "A", "forward", "--list"]])


def _serve_once(reply, received=None):
    """연결 하나를 받아 한 줄 읽고 reply를 보낸 뒤 닫는 시험 서버. 포트를 돌려준다."""
    server = socket.socket()
    server.bind(("127.0.0.1", 0))
    server.listen(4)
    port = server.getsockname()[1]

    def serve():
        conn, _ = server.accept()
        with conn:
            data = b""
            while not data.endswith(b"\n"):
                chunk = conn.recv(1024)
                if not chunk:
                    break
                data += chunk
            if received is not None:
                received.append(data.decode())
            try:
                conn.sendall(reply)
            except OSError:
                pass
        server.close()

    threading.Thread(target=serve, daemon=True).start()
    return port


if __name__ == "__main__":
    unittest.main()
