"""HB_PerfTools 원격 명령 한 번. 사람 · 지휘자가 직접 부른다.

사용:
    python perf_cmd.py status
    python perf_cmd.py save [--memo remote]       # 최근 60초 + 스크린샷 (Perf.SaveNow)
    python perf_cmd.py census [--label remote]    # 메모리 인구 조사 (Perf.Census)
    python perf_cmd.py snapshot                   # 메모리 스냅샷 .snap (Memory Profiler 패키지로 연다)
    python perf_cmd.py mark NAME
    python perf_cmd.py pull                       # 지금 세션 폴더 전체

공통 옵션: --config --serial --port --out --no-pull
--port는 기기 쪽 포트다. PC 쪽은 adb가 빈 포트를 골라 명령 동안만 잡고 끝나면 지운다 (기기 여러 대를 --serial로 같이 써도 겹치지 않음).
결과 JSON을 표준 출력에 한 줄로 쓰고, save · census · snapshot은 <out>/perf_remote_events.jsonl에도 남긴다.
가져온 파일은 <out>/<세션>/ 아래 기기와 같은 자리에 둔다 (HB_PerfTools 뷰어의 세션 폴더로 열 수 있음).
명령 토큰은 기기 logcat(태그 HBPerf)에서 찾아 붙인다 (앱이 켜진 뒤 1초 요약이 한 줄이라도 나와 있어야 함).
"""

import argparse
import json
import sys

import perf_common as pc


def main(argv=None):
    parser = argparse.ArgumentParser(description="Send one remote command to the HB_PerfTools recorder over adb.")
    parser.add_argument("--config")
    parser.add_argument("--package", help="app id; when set, only trust logcat lines from that app's process")
    parser.add_argument("--serial")
    parser.add_argument("--port", type=int, help="remote command port on the device (the PC side port is picked by adb)")
    parser.add_argument("--out")
    parser.add_argument("--no-pull", action="store_true", help="do not adb pull the result files")
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("status")
    p = sub.add_parser("save")
    p.add_argument("--memo", default="remote")
    p = sub.add_parser("census")
    p.add_argument("--label", default="remote")
    sub.add_parser("snapshot")
    p = sub.add_parser("mark")
    p.add_argument("name")
    sub.add_parser("pull")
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
    port = config["port"]

    adb = pc.resolve_adb(config)
    local_port = None
    try:
        adb.ensure_device()
        local_port = adb.forward(port)
        found = pc.discover(adb, local_port, config.get("package"))
        if found is None:
            raise pc.AdbError(f"recorder not found: no {pc.LOGCAT_TAG} summary with a valid token in logcat "
                              "(is the app running with HB_PERF and Remote Commands on?)")
        token, _, status = found

        if args.command in ("save", "census", "snapshot"):
            label = args.memo if args.command == "save" else args.label if args.command == "census" else None
            event = pc.run_action(adb, local_port, token, args.command, label, config["out_dir"],
                                  pull=not args.no_pull and config["pull"])
            event["source"] = "cmd"
            pc.Events(config["out_dir"], adb.serial).write(event)
            result = event
        elif args.command == "mark":
            result = pc.send_command(local_port, f"mark name={pc.check_safe(args.name, 'name')}", token)
        elif args.command == "pull":
            session, remote_dir = pc.check_reply_location(status)
            result = {"ok": True, "cmd": "pull", "session": session,
                      "local": pc.pull_session(adb, remote_dir, session, config["out_dir"])}
        else:
            result = status
    except (pc.AdbError, OSError, ValueError) as e:
        result = {"ok": False, "cmd": args.command, "error": f"{type(e).__name__}: {e}"}
    finally:
        if local_port is not None:
            adb.remove_forward(local_port, port)

    print(json.dumps(result, ensure_ascii=False))
    ok = result["ok"] if "ok" in result else (result.get("reply", {}).get("ok", False) and "error" not in result)
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
