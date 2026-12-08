"""HB_PerfTools 원격 PC 스크립트 공통: adb 찾기 · 명령 소켓 · logcat 줄 해석 · 판정 규칙 · 세션 파일 가져오기.

표준 라이브러리만 쓴다. 기기 쪽은 HB_PerfTools 녹화기(HB_PERF)의 원격 명령(설정 Remote Commands)이다.
"""

import glob
import json
import math
import os
import re
import shutil
import socket
import subprocess
import sys
import time
from collections import deque

LOGCAT_TAG = "HBPerf"
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))

DEFAULT_CONFIG = {
    "port": 34990,
    "stale_sec": 15,
    "serial": None,
    "package": None,
    "out_dir": "HBPerfSessions",
    "pull": True,
    "baseline_census": True,
    "print_every": 10,
    "post_capture_ignore_sec": 5,
    "cooldown_sec": 120,
    "leak": {
        "enabled": True,
        "metric": "totalMem",
        "window_sec": 180,
        "min_samples": 30,
        "slope_kb_per_sec": 64,
        "min_r2": 0.8,
    },
    "overload": {
        "enabled": True,
        "frame_budget_ms": 33.3,
        "sustain_sec": 5,
    },
}


# ---------------------------------------------------------------- 설정

def load_config(path=None):
    """기본값 위에 설정 파일(JSON)을 덮는다. path가 없으면 스크립트 옆 perf_config.json이 있을 때만 읽는다."""
    config = json.loads(json.dumps(DEFAULT_CONFIG))
    if path is None:
        candidate = os.path.join(SCRIPT_DIR, "perf_config.json")
        path = candidate if os.path.exists(candidate) else None
    if path:
        with open(path, encoding="utf-8") as f:
            _merge(config, json.load(f))
    return config


def _merge(base, override):
    for key, value in override.items():
        if isinstance(value, dict) and isinstance(base.get(key), dict):
            _merge(base[key], value)
        else:
            base[key] = value


# ---------------------------------------------------------------- adb

def _version_key(path):
    m = re.search(r"[\\/](\d+)\.(\d+)\.(\d+)([a-z])(\d+)[\\/]", path)
    if not m:
        return (0, 0, 0, "", 0)
    return (int(m.group(1)), int(m.group(2)), int(m.group(3)), m.group(4), int(m.group(5)))


def _which_adb(name):
    """PATH에서 adb를 찾는다. Windows에서는 PATH 항목만 보고 adb.exe만 받는다 —
    shutil.which는 현재 폴더를 먼저 보고 .bat · .cmd도 받아서, 믿을 수 없는 폴더에서 실행하면 그 파일이 돌 수 있다."""
    if os.name != "nt":
        return shutil.which(name)
    for folder in os.environ.get("PATH", "").split(os.pathsep):
        folder = folder.strip().strip('"')
        if not folder or not os.path.isabs(folder):
            continue
        candidate = os.path.join(folder, name + ".exe")
        if os.path.isfile(candidate):
            return candidate
    return None


def find_adb(environ=None, which=_which_adb, unity_roots=None):
    """adb 경로. 순서: 환경 변수 HB_ADB → PATH → ANDROID_HOME/ANDROID_SDK_ROOT → Android Studio 기본 SDK
    (%LOCALAPPDATA%/Android/Sdk, ~/Library/Android/sdk) → Unity 설치에 든 adb(가장 새 버전). 없으면 None."""
    environ = os.environ if environ is None else environ
    exe = "adb.exe" if os.name == "nt" else "adb"

    explicit = environ.get("HB_ADB")
    if explicit and os.path.isfile(explicit):
        return explicit

    on_path = which("adb")
    if on_path:
        return on_path

    sdks = [environ.get("ANDROID_HOME"), environ.get("ANDROID_SDK_ROOT")]
    if environ.get("LOCALAPPDATA"):
        sdks.append(os.path.join(environ["LOCALAPPDATA"], "Android", "Sdk"))
    if environ.get("HOME"):
        sdks.append(os.path.join(environ["HOME"], "Library", "Android", "sdk"))
    for sdk in sdks:
        if sdk:
            candidate = os.path.join(sdk, "platform-tools", exe)
            if os.path.isfile(candidate):
                return candidate

    if unity_roots is None:
        unity_roots = [
            r"C:\Program Files\Unity\Hub\Editor\*\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools",
            "/Applications/Unity/Hub/Editor/*/PlaybackEngines/AndroidPlayer/SDK/platform-tools",
        ]
    found = []
    for pattern in unity_roots:
        found.extend(p for p in glob.glob(os.path.join(pattern, exe)) if os.path.isfile(p))
    if found:
        found.sort(key=_version_key)
        return found[-1]
    return None


class AdbError(RuntimeError):
    pass


class Adb:
    def __init__(self, path, serial=None):
        self.path = path
        self.serial = serial

    def _base(self):
        cmd = [self.path]
        if self.serial:
            cmd += ["-s", self.serial]
        return cmd

    def run(self, *args, timeout=60):
        try:
            result = subprocess.run(self._base() + list(args), capture_output=True, text=True,
                                    encoding="utf-8", errors="replace", timeout=timeout)
        except subprocess.TimeoutExpired:
            raise AdbError(f"adb {' '.join(args)} timed out after {timeout}s")
        if result.returncode != 0:
            raise AdbError(f"adb {' '.join(args)} failed ({result.returncode}): {result.stderr.strip() or result.stdout.strip()}")
        return result.stdout

    def popen(self, *args):
        return subprocess.Popen(self._base() + list(args), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True, encoding="utf-8", errors="replace", bufsize=1)

    def devices(self):
        """연결돼 있고 권한이 있는(device 상태) 기기 serial 목록과 나머지 상태 (serial → 상태)."""
        try:
            out = subprocess.run([self.path, "devices"], capture_output=True, text=True, timeout=30).stdout
        except subprocess.TimeoutExpired:
            raise AdbError("adb devices timed out")
        return parse_devices(out)

    def ensure_device(self):
        ready, other = self.devices()
        if self.serial:
            if self.serial not in ready:
                state = other.get(self.serial)
                raise AdbError(f"device {self.serial} " + (f"is {state}" if state else "not connected") + f" (ready: {ready or 'none'})")
            return self.serial
        if not ready:
            if other:
                raise AdbError(f"no ready device: {other} (unauthorized = allow USB debugging on the phone)")
            raise AdbError("no device connected")
        if len(ready) > 1:
            raise AdbError(f"several devices connected, pass --serial: {ready}")
        self.serial = ready[0]
        return self.serial

    def forward(self, device_port):
        """빈 PC 포트(adb가 고름, tcp:0) → 기기 포트. 기기 여러 대를 같이 써도 PC 포트가 겹치지 않는다.
        쓴 PC 포트를 돌려준다. 다 쓰면 remove_forward로 지운다."""
        text = self.run("forward", "tcp:0", f"tcp:{device_port}").strip()
        if not text.isdigit():
            raise AdbError(f"adb forward tcp:0 did not report a port ({text!r}); update Android platform-tools")
        return int(text)

    def has_forward(self, local_port, device_port):
        """이 기기의 tcp:local_port → tcp:device_port forward가 아직 있는지 (adb forward --list).
        기기가 끊기면 adb가 그 forward를 지우고, 풀린 PC 포트는 다른 기기의 스크립트가 받을 수 있다."""
        want = [self.serial, f"tcp:{local_port}", f"tcp:{device_port}"]
        return any(line.split() == want for line in self.run("forward", "--list", timeout=15).splitlines())

    def remove_forward(self, local_port, device_port):
        """이 기기의 forward면 지운다 (--remove는 PC 포트로만 가리므로, 그 포트를 다른 기기가 받았으면 지우지 않는다).
        이미 없거나 adb가 실패하면 조용히 넘어간다."""
        try:
            if self.has_forward(local_port, device_port):
                self.run("forward", "--remove", f"tcp:{local_port}", timeout=15)
        except AdbError:
            pass

    def pull(self, remote, local):
        """기기 파일 · 폴더 하나를 local(파일이면 파일 경로, 폴더면 부모 폴더)로."""
        self.run("pull", remote, local, timeout=600)


def parse_devices(text):
    ready, other = [], {}
    for line in text.splitlines()[1:]:
        parts = line.split()
        if len(parts) >= 2:
            if parts[1] == "device":
                ready.append(parts[0])
            else:
                other[parts[0]] = parts[1]
    return ready, other


# ---------------------------------------------------------------- 명령 소켓

MAX_REPLY_BYTES = 1 << 20
# 기기 쪽 메모리 스냅샷 대기(240초) · 서버 답 대기(300초)보다 길게.
REPLY_TIMEOUT = 330


def send_command(port, line, token=None, timeout=REPLY_TIMEOUT):
    """한 줄 보내고 한 줄(JSON) 받는다. 연결 하나에 명령 하나다. token이 있으면 줄 끝에 붙인다."""
    if token is not None:
        line = f"{line} token={check_safe(token, 'token')}"
    with socket.create_connection(("127.0.0.1", port), timeout=10) as sock:
        sock.settimeout(timeout)
        sock.sendall((line + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = sock.recv(65536)
            if not chunk:
                break
            buf += chunk
            if len(buf) > MAX_REPLY_BYTES:
                raise ConnectionError(f"reply longer than {MAX_REPLY_BYTES} bytes")
    text = buf.decode("utf-8", errors="replace").strip()
    if not text:
        raise ConnectionError("no reply (is the app recording with remote commands on, and adb forward set?)")
    reply = json.loads(text)
    if not isinstance(reply, dict):
        raise ValueError("reply is not a JSON object")
    return reply


SAFE_VALUE = re.compile(r"^[A-Za-z0-9_\-]([A-Za-z0-9_.\-]*[A-Za-z0-9_\-])?$")
SESSION_NAME = re.compile(r"^\d{8}_\d{6}_[0-9a-f]{6}$")
# 원격 답의 파일은 이 모양만 받는다 (세션 폴더 기준, 번호는 4자리 이상).
REMOTE_FILE = re.compile(r"^(manual|census|memory)/\d{4,}\.(ndjson|rgb|json|snap)$")
JOURNAL_FILES = ("header.json", "summary_1s.ndjson", "events.ndjson")


def check_safe(value, what, max_len=64):
    """기기 쪽 PerfRemoteCommand.IsSafeValue와 같은 규칙: 영문 · 숫자 · _ - . , 처음 · 끝은 . 아님."""
    # fullmatch: $는 끝 줄바꿈 하나 앞에서도 맞으므로 쓰지 않는다
    if not isinstance(value, str) or len(value) > max_len or not SAFE_VALUE.fullmatch(value):
        raise ValueError(f"{what} '{value}': only A-Z a-z 0-9 _ - . (not first or last '.'), up to {max_len} chars")
    return value


# ---------------------------------------------------------------- logcat

# brief 형식은 태그를 8칸으로 채우므로 "I/HBPerf  ( 1234): " 처럼 괄호 앞에 빈칸이 올 수 있다.
LOGCAT_PID_RE = re.compile(r"^\w/" + LOGCAT_TAG + r"\s*\(\s*(\d+)\)")
NUMBER_KEYS = ("t", "n", "wallAvg", "wallMax", "p1LowMs", "cpuMainAvg", "cpuMainMax", "gpuAvg", "drawAvg", "setPassAvg",
               "totalMem", "gcUsed", "gcUsedDelta", "gcCollectN", "resident", "hitchN", "thermalStatus", "headroom", "availMem")


def _is_number(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool)


def parse_logcat_line(line):
    """`logcat -v brief`의 HBPerf 줄 {"token","pid","session","s":{요약}}에서 요약을 꺼낸다. 형식 · 타입이 안 맞으면 None.

    다른 앱도 같은 태그로 쓸 수 있으므로 값을 믿지 않고 검사한다. 요약 dict에 _pid(줄의 pid) · _token · _session을 붙인다."""
    m = LOGCAT_PID_RE.match(line.strip())
    if not m:
        return None
    start = line.find("{")
    if start < 0:
        return None
    try:
        data = json.loads(line[start:].strip())
    except ValueError:
        return None
    if not isinstance(data, dict):
        return None
    s = data.get("s")
    token, session = data.get("token"), data.get("session")
    if not isinstance(s, dict) or not isinstance(token, str) or not isinstance(session, str) or not SESSION_NAME.fullmatch(session):
        return None
    for key in NUMBER_KEYS:
        if key in s and s[key] is not None and not _is_number(s[key]):
            return None
    if not _is_number(s.get("t")) or not _is_number(s.get("n")):
        return None
    if "paused" in s and not isinstance(s["paused"], bool):
        return None
    summary = dict(s)
    summary["_pid"] = int(m.group(1))
    summary["_token"] = token
    summary["_session"] = session
    return summary


MAX_DISCOVER_TRIES = 8


def app_pids(adb, package):
    """기기에서 그 앱 id로 도는 프로세스 pid 집합 (pidof). 없으면 빈 집합."""
    check_safe(package, "package", 255)
    try:
        out = adb.run("shell", "pidof", package, timeout=15)
    except AdbError:
        return set()
    return {int(p) for p in out.split() if p.isdigit()}


def discover(adb, port, package=None, max_tries=MAX_DISCOVER_TRIES):
    """기기 logcat에 남은 HBPerf 줄에서 토큰을 찾아 녹화기에 확인받는다. (token, pid, status) 또는 None.

    가짜 줄의 토큰은 녹화기가 거절하고, 녹화기가 알려 준 pid · 세션이 그 줄과 같아야 받는다 — 이후 logcat은 이 pid로만 거른다.
    package(앱 id)를 주면 그 앱의 pid인 줄만 쓰고 status의 app도 같아야 받는다 (같은 기기의 다른 앱이 쓴 줄 · 먼저 잡은 포트를 거름).
    토큰을 보내 보는 줄은 max_tries개까지 (새 줄부터)."""
    out = adb.run("logcat", "-d", "-v", "brief", "-s", f"{LOGCAT_TAG}:I", timeout=30)
    pids = app_pids(adb, package) if package else None
    tried = set()
    for line in reversed(out.splitlines()):
        data = parse_logcat_line(line)
        if not data:
            continue
        if pids is not None and data["_pid"] not in pids:
            continue
        key = (data["_token"], data["_pid"])
        if key in tried:
            continue
        if len(tried) >= max_tries:
            break
        tried.add(key)
        try:
            status = send_command(port, "status", data["_token"], timeout=10)
        except (OSError, ValueError):
            continue
        if package and status.get("app") != package:
            continue
        if status.get("ok") and status.get("pid") == data["_pid"] and status.get("session") == data["_session"]:
            return data["_token"], data["_pid"], status
    return None


# ---------------------------------------------------------------- 판정 규칙

def linear_fit(points):
    """최소제곱 직선. (기울기, R²). 점이 2개 미만이거나 x가 모두 같으면 (0, 0)."""
    n = len(points)
    if n < 2:
        return 0.0, 0.0
    mx = sum(p[0] for p in points) / n
    my = sum(p[1] for p in points) / n
    sxx = sum((p[0] - mx) ** 2 for p in points)
    syy = sum((p[1] - my) ** 2 for p in points)
    sxy = sum((p[0] - mx) * (p[1] - my) for p in points)
    if sxx == 0:
        return 0.0, 0.0
    slope = sxy / sxx
    r2 = (sxy * sxy) / (sxx * syy) if syy > 0 else 0.0
    return slope, r2


class Rules:
    """요약을 하나씩 받아 할 일을 돌려준다. 시각은 요약의 t(세션 활성 시간, 초 — 그 1초 구간 시작)를 쓴다.

    - 릭: window_sec 동안 metric(기본 totalMem)의 직선 기울기가 slope_kb_per_sec 이상이고 R²가 min_r2 이상 → census
    - 과부하: wallAvg가 frame_budget_ms를 넘는 구간이 sustain_sec 이상 이어짐 → save (최근 60초 + 스크린샷)
    - 같은 사유는 cooldown_sec 동안 다시 내지 않는다. 명령 직후 post_capture_ignore_sec 동안의 요약은 판정에서 뺀다.
    - 일시정지 줄(paused)은 과부하 연속을 끊고 릭 창에는 넣지 않는다.
    - 세션이 바뀌거나 t가 줄면(앱 재시작) 상태를 비운다.
    """

    def __init__(self, config):
        self.config = config
        self.leak = config["leak"]
        self.overload = config["overload"]
        self.reset()

    def reset(self):
        self.window = deque()
        self.over_since = None
        self.last_fired = {}
        self.ignore_until = -math.inf
        self.last_t = None
        self.session = None

    def notify_capture(self, t):
        self.ignore_until = t + self.config["post_capture_ignore_sec"]
        self.over_since = None

    def feed(self, s):
        t = s.get("t")
        if t is None:
            return []
        session = s.get("_session")
        if (self.session is not None and session != self.session) or (self.last_t is not None and t < self.last_t):
            self.reset()
        self.session = session
        self.last_t = t
        if s.get("paused") or not s.get("n"):
            self.over_since = None
            return []
        if t < self.ignore_until:
            return []

        actions = []
        if self.leak.get("enabled", True):
            action = self._leak(s, t)
            if action:
                actions.append(action)
        if self.overload.get("enabled", True):
            action = self._overload(s, t)
            if action:
                actions.append(action)
        return actions

    def _cooled(self, reason, t):
        last = self.last_fired.get(reason)
        return last is None or t - last >= self.config["cooldown_sec"]

    def _leak(self, s, t):
        value = s.get(self.leak["metric"])
        if value is None or value < 0:
            return None
        self.window.append((t, float(value)))
        while self.window and t - self.window[0][0] > self.leak["window_sec"]:
            self.window.popleft()
        if len(self.window) < self.leak["min_samples"]:
            return None
        if t - self.window[0][0] < self.leak["window_sec"] * 0.9:
            return None
        slope, r2 = linear_fit(list(self.window))
        if slope / 1024 >= self.leak["slope_kb_per_sec"] and r2 >= self.leak["min_r2"] and self._cooled("leak", t):
            self.last_fired["leak"] = t
            return {"kind": "census", "reason": "leak",
                    "detail": {"metric": self.leak["metric"], "slope_kb_per_sec": round(slope / 1024, 1), "r2": round(r2, 3),
                               "window_sec": round(t - self.window[0][0], 1)}}
        return None

    def _overload(self, s, t):
        frame = s.get("wallAvg")
        if frame is None or frame <= self.overload["frame_budget_ms"]:
            self.over_since = None
            return None
        if self.over_since is None:
            self.over_since = t
        # t는 구간 시작이라 이 구간 끝 = t + 프레임 수 × 평균 프레임 시간
        end = t + s["n"] * frame / 1000.0
        if end - self.over_since >= self.overload["sustain_sec"] and self._cooled("overload", t):
            self.last_fired["overload"] = t
            sustained = end - self.over_since
            self.over_since = None
            return {"kind": "save", "reason": "overload",
                    "detail": {"wallAvg": frame, "budget_ms": self.overload["frame_budget_ms"], "sustained_sec": round(sustained, 1)}}
        return None


# ---------------------------------------------------------------- 명령 · 가져오기 · 기록

class Events:
    def __init__(self, out_dir, device=None):
        """device(adb serial)를 주면 줄마다 남긴다 — 기기 여러 대의 스크립트가 같은 파일에 쓸 때 가르려고."""
        self.out_dir = out_dir
        self.device = device
        ensure_out_dir(out_dir)
        self.path = os.path.join(out_dir, "perf_remote_events.jsonl")

    def write(self, event):
        event = dict(event)
        event.setdefault("time", time.strftime("%Y-%m-%dT%H:%M:%S%z"))
        if self.device is not None:
            event.setdefault("device", self.device)
        with open(self.path, "a", encoding="utf-8") as f:
            f.write(json.dumps(event, ensure_ascii=False) + "\n")
        return event


def ensure_out_dir(out_dir):
    """출력 폴더를 만들고 `*` 한 줄짜리 .gitignore를 둔다 — 세션(로그 · 힙 스냅샷 · 화면)이 저장소에 커밋되지 않게."""
    os.makedirs(out_dir, exist_ok=True)
    ignore = os.path.join(out_dir, ".gitignore")
    if not os.path.exists(ignore):
        with open(ignore, "w", encoding="utf-8") as f:
            f.write("*\n")


def check_reply_location(reply):
    """답의 session · dir이 녹화기가 만드는 모양인지. (session, dir)을 돌려주고 아니면 ValueError."""
    session, remote_dir = reply.get("session"), reply.get("dir")
    if not isinstance(session, str) or not SESSION_NAME.fullmatch(session):
        raise ValueError(f"bad reply: session {session!r}")
    if not isinstance(remote_dir, str) or not remote_dir.startswith("/") or remote_dir.rstrip("/").split("/")[-1] != session \
            or ".." in remote_dir.split("/"):
        raise ValueError(f"bad reply: dir {remote_dir!r}")
    return session, remote_dir.rstrip("/")


def reply_files(reply):
    """답에 실린 세션 폴더 기준 파일들 (모양을 검사한다)."""
    files = []
    for key in ("file", "screenshotFile"):
        value = reply.get(key)
        if value is None:
            continue
        if not isinstance(value, str) or not REMOTE_FILE.fullmatch(value):
            raise ValueError(f"bad reply: {key} {value!r}")
        files.append(value)
    return files


def pull_files(adb, remote_dir, session, files, out_dir):
    """세션 폴더의 저널(header · summary · events)과 files를 out_dir/<session>/ 같은 자리로 가져온다. 가져온 로컬 경로 목록."""
    ensure_out_dir(out_dir)
    local_session = os.path.join(out_dir, session)
    pulled = []
    for rel in list(JOURNAL_FILES) + list(files):
        local = os.path.join(local_session, *rel.split("/"))
        os.makedirs(os.path.dirname(local), exist_ok=True)
        adb.pull(f"{remote_dir}/{rel}", local)
        pulled.append(os.path.abspath(local))
    return pulled


def run_action(adb, port, token, kind, label, out_dir, pull=True):
    """기기에 save · census · snapshot을 보내고, 받으면 out_dir/<세션>/으로 가져온다. 결과 이벤트(dict)를 돌려준다."""
    if kind == "save":
        line = f"save memo={check_safe(label, 'memo')}"
    elif kind == "census":
        line = f"census label={check_safe(label, 'label')}"
    elif kind == "snapshot":
        line = "snapshot"
    else:
        raise ValueError(f"unknown action {kind}")
    started = time.time()
    reply = send_command(port, line, token)
    event = {"type": "action", "kind": kind, "label": label, "reply": reply}
    if not reply.get("ok"):
        return event
    try:
        session, remote_dir = check_reply_location(reply)
        files = reply_files(reply)
    except ValueError as e:
        event["error"] = str(e)
        return event
    if pull and adb is not None:
        event["local"] = pull_files(adb, remote_dir, session, files, out_dir)
    event["seconds"] = round(time.time() - started, 2)
    return event


def pull_session(adb, remote_dir, session, out_dir):
    """세션 폴더 전체를 out_dir/<session>/으로 (이미 있으면 파일을 덮어씀)."""
    ensure_out_dir(out_dir)
    adb.pull(remote_dir, out_dir)
    return os.path.abspath(os.path.join(out_dir, session))


def resolve_adb(config, need=True):
    path = find_adb()
    if path is None:
        if need:
            sys.exit("adb not found. Set HB_ADB to adb path, or install Android Build Support in Unity Hub.")
        return None
    return Adb(path, config.get("serial"))


def fmt_mb(value):
    return "-" if value is None or value < 0 else f"{value / 1048576:.1f}MB"
