"""Exercise real one-minute limits and reservations in independent CPU-only demo queues."""
import concurrent.futures
import ctypes
import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
import uuid

exe = Path(sys.argv[1]).resolve(strict=True)
here = Path(__file__).resolve().parent
root = (Path(os.environ["LOCALAPPDATA"]) / "LabGpuQueue").resolve(strict=True)


def check(condition, message):
    if not condition:
        raise AssertionError(message)
    print("PASS  " + message, flush=True)


def alive(pid):
    kernel = ctypes.windll.kernel32
    handle = kernel.OpenProcess(0x100000, False, pid)
    if not handle:
        return False
    try:
        return kernel.WaitForSingleObject(handle, 0) == 258
    finally:
        kernel.CloseHandle(handle)


def scenario(mode):
    token = uuid.uuid4().hex[:16]
    folder = root / ("test-" + token)
    env = dict(os.environ, GPUQ_TEST_ID=token, GPUQ_TEST_SHOW_CONSOLE="0")
    folder.mkdir()
    demo = folder / "preview"
    demo.mkdir()
    (demo / "config.json").write_text('{"pauseMinutes":1,"renewWindowMinutes":1}', encoding="utf8")
    launch = [exe, "--demo", "serve"]

    def call(*args, timeout=12):
        p = subprocess.run([exe, "--demo", "--json", *args], env=env, stdout=subprocess.PIPE, timeout=timeout)
        response = json.loads(p.stdout)
        if not response["ok"]:
            raise AssertionError((mode, args, response))
        if args[0] == "command":
            assert response["command"][-2:] == ["timeout", mode]
        return response.get("task") or response

    service = subprocess.Popen(launch, env=env, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        time.sleep(1)
        assert service.poll() is None and call("status")["mode"] == "demo"
        if mode == "expiry":
            assert call("queue", "--on-failure", "continue")["personalQueue"]["continueOnFailure"]
        push_file = folder / "push.json"
        push_file.write_text(json.dumps(dict(target="11111111-1111-4111-8111-111111111111",
                                              timeout="timeout", success="completed", failure="failed")), encoding="utf8")
        job = call("submit", "--push", push_file, "--minutes", "1", "--name", "CPU clock " + mode,
                   "--", sys.executable, here / "实验 fixture.py", "timeout", mode)
        jid = job["id"]
        first = call("wait", jid, "--turn", "--timeout", "8")
        assert first["status"] == "running" and first["attempt"] == 1
        next_id = call("submit", "--name", "after " + mode, "--manual")["id"]
        live = call("wait", jid, "--timeout", "75", timeout=85)
        child = int(re.search(r"child=(\d+)", call("logs", jid)["log"])[1])
        tree = [first["pid"], first["terminalPid"], child]
        check(live["status"] == "paused" and live["commandRunning"] and live["pauseCause"] == "timed_out"
              and live["canExtend"] and not live["canEditCommand"] and live["remainingSeconds"] > 50
              and all(alive(p) for p in tree) and call("get", next_id)["status"] == "queued",
              mode + " retains the worker, console, descendant and slot at the real runtime limit")
        def pushed():
            return call("push-list", job["pushIds"][0])["pushes"][0]

        initial = pushed()
        check(initial["closedAt"] is None and [e["kind"] for e in initial["events"]] == ["timeout"],
              mode + " live timeout emits one optional warning with no premature final result")
        if mode == "continue":
            subprocess.run([sys.executable, here / "Mcp.py", exe, jid], env=env, timeout=15, check=True)
            time.sleep(8)
            running = call("get", jid)
            check(all(alive(p) for p in tree) and running["status"] == "running" and running["attempt"] == 1
                  and "AFTER_LIMIT" in call("logs", jid)["log"], "same live command keeps writing after unlimited resume")
        elif mode == "early-freeze":
            frozen = call("freeze", jid, "--confirm-stop")
            check(frozen["status"] == "held" and not frozen["pauseExpired"] and not alive(child)
                  and call("command", jid)["canEditCommand"] and call("wait", next_id, "--turn", "--timeout", "4")["status"] == "ready",
                  "confirmed early freeze terminates the running tree, keeps the command and passes the slot")
        elif mode == "interrupt":
            service.kill()
            service.wait(timeout=5)
            service = subprocess.Popen(launch, env=env, creationflags=subprocess.CREATE_NO_WINDOW)
            time.sleep(1)
            recovered = call("get", jid)
            check(recovered["pauseCause"] == "interrupted" and not recovered["commandRunning"]
                  and recovered["pauseUntil"] == live["pauseUntil"] and recovered["canEditCommand"]
                  and not alive(child), "restart preserves the remaining timeout reservation without replay")
        elif mode in ("success", "failure"):
            for _ in range(50):
                time.sleep(.35)
                final = call("get", jid)
                if not final["commandRunning"] and not alive(child):
                    break
            check("AFTER_LIMIT" in call("logs", jid)["log"] and not alive(child),
                  mode + " after timeout keeps logs and reaps the descendant")
            if mode == "success":
                check(final["status"] == "succeeded" and final["exitCode"] == 0 and
                      call("wait", next_id, "--turn", "--timeout", "4")["status"] == "ready", "success during grace immediately passes the slot")
            else:
                check(final["pauseUntil"] == live["pauseUntil"] and final["pauseCause"] == "failed" and
                      not final["commandRunning"] and final["canEditCommand"] and final["exitCode"] == 7
                      and call("get", next_id)["status"] == "queued", "late failure preserves the remaining countdown")
                extended = call("extend", jid)
                check(extended["extensionCount"] == 1 and extended["remainingSeconds"] > 100,
                      "an automatically paused task can be extended")
        else:
            dispatched = call("wait", next_id, "--turn", "--timeout", "75", timeout=85)
            time.sleep(1.5)
            frozen = call("command", jid)
            check("AFTER_LIMIT" in call("logs", jid)["log"] and frozen["id"] == jid and frozen["canEditCommand"],
                  "forced stop retains the original task ID, saved command and output")
            stamp = lambda text: datetime.datetime.fromisoformat(text[:26])
            delay = (stamp(dispatched["startedAt"]) - stamp(live["pauseUntil"])).total_seconds()
            check(frozen["status"] == "held" and frozen["pauseExpired"] and not frozen["commandRunning"]
                  and not any(alive(p) for p in tree) and dispatched["status"] == "ready" and 0 <= delay < 5,
                  f"expiry stops the whole command tree, freezes the task and hands off in {delay*1000:.0f} ms")
            check(pushed()["outcome"] == "timeout" and len(pushed()["events"]) == 1,
                  "automatic freeze keeps the original timeout notice without duplicate delivery")
            call("unfreeze", jid)
            call("cancel", next_id)
            retry = call("wait", jid, "--turn", "--timeout", "8")
            time.sleep(1)
            check(retry["attempt"] == 2 and call("get", jid)["status"] == "running",
                  "thawing after forced stop gives the saved command a fresh runtime budget")
        expected = {"continue": None, "success": "success", "failure": "failure", "interrupt": "failure",
                    "early-freeze": "timeout", "expiry": "timeout"}[mode]
        rule = pushed()
        check(rule["outcome"] == expected and len(rule["events"]) == (2 if expected in ("failure", "success") else 1),
              mode + " real deadline keeps the correct outcome and number of messages")
    finally:
        if service.poll() is None:
            service.kill()
        service.wait(timeout=5)
        assert folder.resolve() == folder and folder.parent == root and folder.name == "test-" + token
        for retry in range(25):
            try:
                shutil.rmtree(folder)
                break
            except PermissionError:
                if retry == 24:
                    raise
                time.sleep(.3)


with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
    list(pool.map(scenario, ("continue", "success", "failure", "interrupt", "early-freeze", "expiry")))
