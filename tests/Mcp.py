"""Exercise the shipping stdio server and the same isolated queue as Integration.ps1."""
import json
import os
import queue
import re
import subprocess
import sys
import threading
import time
from pathlib import Path

if not re.fullmatch(r"[a-f0-9]{16}", os.environ.get("GPUQ_TEST_ID", "")):
    raise SystemExit("Must be run inside the isolated integration fixture.")
exe = sys.argv[1]
work = Path(__file__).resolve().parent


def check(ok, description):
    if not ok:
        raise AssertionError(description)
    print("PASS  MCP " + description, flush=True)


def cli(*args):
    data = subprocess.check_output([exe, "--demo", "--json", *args], timeout=12)
    return json.loads(data)


class Session:
    def __init__(self, thread_id=None):
        self.env = os.environ.copy()
        self.env.pop("CODEX_THREAD_ID", None)
        if thread_id is not None:
            self.env["CODEX_THREAD_ID"] = thread_id

    def __enter__(self):
        self.p = subprocess.Popen([exe, "--demo", "mcp"], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=self.env)
        self.output = queue.Queue()
        self.counter = 0
        def read():
            for item in self.p.stdout:
                self.output.put(item)
            self.output.put(None)
        self.reader = threading.Thread(target=read, daemon=True)
        self.reader.start()
        return self

    def __exit__(self, typ, value, tb):
        self.p.stdin.close()
        try:
            self.p.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.p.kill()
            self.p.wait()
            raise
        self.reader.join(timeout=3)
        if typ is None:
            assert self.p.returncode == 0 and not self.p.stderr.read()
            assert self.output.get(timeout=2) is None, "unexpected stdout on exit"

    def read(self):
        line = self.output.get(timeout=18)
        assert line and line.startswith(b"{") and line.endswith(b"\n"), line
        data = json.loads(line.decode("utf-8"))
        assert data["jsonrpc"] == "2.0"
        return data

    def write(self, obj):
        data = obj if isinstance(obj, bytes) else json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.p.stdin.write(data + b"\n")
        self.p.stdin.flush()

    def send(self, method, args, ident=None):
        obj = {"jsonrpc": "2.0", "method": method, "params": args}
        if ident is not None:
            obj["id"] = ident
        self.write(obj)

    def rpc(self, method, **params):
        self.counter += 1
        self.send(method, params, self.counter)
        r = self.read()
        assert r["id"] == self.counter, r
        return r

    def init(self, version):
        data = self.rpc("initialize", protocolVersion=version, capabilities={},
                        clientInfo={"name": "lab-test", "version": "1"})["result"]
        self.send("notifications/initialized", {})
        assert data["capabilities"]["tools"]["listChanged"] is False
        self.instructions = data["instructions"]
        return data["protocolVersion"]

    def tool(self, tool, error=None, meta=None, **kwargs):
        params = {"name": tool, "arguments": kwargs}
        if meta is not None:
            params["_meta"] = meta
        r = self.rpc("tools/call", **params)["result"]
        data = r["structuredContent"]
        assert json.loads(r["content"][0]["text"]) == data
        assert r["isError"] is (error is not None) and data.get("code") == error, data
        assert "payload" not in data and "gpuUuid" not in data
        return data


if len(sys.argv) == 3:
    # Called with a real, over-limit command in the isolated clock test.
    jid = sys.argv[2]
    with Session() as c:
        c.init("2025-11-25")
        waiting = c.tool("gpu_wait", id=jid, until="finished", seconds=4)
        live = waiting["task"]
        check(waiting["needsAttention"] and not waiting["finished"] and not waiting["waitTimedOut"] and
              live["commandRunning"] and live["pauseCause"] == "timed_out", "live timeout requires attention")
        c.tool("gpu_manage", "confirm_stop", id=jid, action="freeze")
        over_limit = c.tool("gpu_command", id=jid)
        check(over_limit["command"][-2:] == ["timeout", "continue"] and not over_limit["task"]["canEditCommand"],
              "MCP can inspect the still-running command during the timeout countdown")
        c.tool("gpu_edit_command", "invalid_state", id=jid, revision=0, command=["whoami.exe"])
        c.tool("gpu_manage", "invalid_state", id=jid, action="resume-task", expectedCommandRunning=False)
        resumed = c.tool("gpu_manage", id=jid, action="resume-task", expectedCommandRunning=True)["task"]
        check(resumed["status"] == "running" and resumed["timeLimitMinutes"] == 0 and
              not resumed["pauseUntil"] and not resumed["pauseCause"] and resumed["commandRunning"] and
              all(live[key] == resumed[key] for key in ("id", "pid", "terminalPid", "attempt")),
              "continue removes the runtime limit without relaunching the worker or terminal")
    raise SystemExit(0)

with Session() as c:
    c.write(b"{")
    check(c.read()["error"]["code"] == -32700, "invalid JSON is isolated to one line")
    c.write(b"a" * (256 * 1024 + 12))
    check(c.read()["error"]["code"] == -32600, "oversize input discarded before the next request")
    check(c.rpc("tools/list")["error"]["code"] == -32002, "handshake required for legacy requests")
    check(c.init("2099-01-01") == "2025-11-25" and c.rpc("ping")["result"] == {},
          "version negotiation, ping and silent notifications")
    tools = c.rpc("tools/list")["result"]["tools"]
    names = {"gpu_status", "gpu_submit_batch", "gpu_queue", "gpu_submit", "gpu_command", "gpu_edit_command", "gpu_wait", "gpu_get", "gpu_claim",
             "gpu_manage", "gpu_cancel", "gpu_logs", "gpu_usage", "gpu_monitor", "gpu_agent_targets", "gpu_push_create", "gpu_push_update",
             "gpu_push_list", "gpu_push_cancel", "gpu_push_retry"}
    check({t["name"] for t in tools} == names and all(t["inputSchema"]["additionalProperties"] is False for t in tools),
          "twenty tools with strict schemas and no service administration")
    instructions = c.instructions
    help_text = {t["name"]: t["description"] for t in tools}
    for source, text in (("initialize", instructions), ("gpu_edit_command", help_text["gpu_edit_command"])):
        check(all(term in text for term in ("gpu_manage", "pause-task", "confirm_stop", "confirmStop=true",
              "子进程", "未保存", "单独征得用户同意停止", "commandRunning=true", "freeze", "释放名额",
              "gpu_get", "canEditCommand=true", "gpu_command", "revision", "不得重新执行或解冻")),
              source + " explains consent before stopping, live timeouts and safe edits without automatic restart")
    check("confirm_stop" in help_text["gpu_manage"] and "单独确认停止" in help_text["gpu_manage"],
          "manage guidance separates stopping from permission to edit")
    monitor = next(t for t in tools if t["name"] == "gpu_monitor")
    claim_help = next(t["description"] for t in tools if t["name"] == "gpu_claim")
    get_help = next(t["description"] for t in tools if t["name"] == "gpu_get")
    check(all(s in claim_help for s in ("C+G", "60", "gpu.thresholdPercent", "10%", "CPU < 5%", "GPU < 5%", "100 KB/s"))
          and "claimActivity" in get_help and "released" in get_help,
          "MCP documents mixed claims, means and the difference between release and success")
    choices = monitor["inputSchema"]["properties"]["metrics"]
    check(monitor["annotations"]["readOnlyHint"] and choices["uniqueItems"]
          and "gpuUtilization" in choices["items"]["enum"] and "nvidiaUtilization" in choices["items"]["enum"],
          "monitor lists independent engine and driver metrics as a read-only selection")
    for bad in ([], ["unknown"], ["gpuUtilization", "gpuUtilization"], ["nvidiaUtilization", 5], "all"):
        c.tool("gpu_monitor", "invalid", metrics=bad)
    for seconds in [0, 61, 1.5, True]:
        c.tool("gpu_monitor", "invalid", seconds=seconds)
    c.tool("gpu_monitor", "invalid", user="someone")
    data = c.tool("gpu_monitor", metrics=["gpuUtilization", "memoryPercent"], seconds=15)
    check(data["mode"] == "demo" and data["metrics"] == ["gpuUtilization", "memoryPercent"] and
          data["samples"] == data["sustained"] == data["monitorCandidates"] == [] and data["seconds"] == 15,
          "selected monitor metrics and window are honored, simulated devices never invent GPU samples")
    status = c.tool("gpu_status")
    check(status["update"]["client"] == status["update"]["service"] and not status["update"]["managed"]
          and not status["update"]["clients"], "MCP reports its running version without administrator client inventory")
    history = c.tool("gpu_status", includeReleases=True)["update"]
    check(not status["update"].get("history") and not history.get("clients")
          and history["history"][0]["version"] == history["client"]
          and all(entry["date"] and entry["notes"] for entry in history["history"]),
          "MCP returns product history on request only, without personal markers or an administrative inventory")
    c.tool("gpu_status", "invalid", includeReleases="true")
    check(status["monitorCandidates"] == [] and status["gpu"]["gpuUtilization"] is None and
          c.tool("gpu_monitor")["metrics"] == ["gpuUtilization", "memoryPercent", "memoryBusyPercent"],
          "status separates monitor candidates from claims and monitor defaults match the desktop")
    check(c.rpc("tools/call", name="fetch", arguments={})["error"]["code"] == -32602
          and c.rpc("pause")["error"]["code"] == -32601, "unknown tools and methods are rejected")
    c.tool("gpu_submit", "invalid", name="x", kind="command", command="echo nope", cwd=str(work))
    c.tool("gpu_submit", "invalid", name="x", kind="command", command=["a"], cwd="relative")
    c.tool("gpu_submit", "invalid", name="x", kind="manual", command=["x"])
    c.tool("gpu_submit", "invalid", name="x", kind="manual", showTerminal=False)
    c.tool("gpu_submit", "invalid", name="x", kind="command", showTerminal="false", cwd=str(work), command=["x"])
    c.tool("gpu_get", "invalid", id="../queue.json")
    c.tool("gpu_wait", "invalid", id="0"*16, seconds=31)
    c.tool("gpu_status", "invalid", user="someone")
    c.tool("gpu_manage", "invalid", id="0"*16, action="resume")
    check(c.tool("gpu_status")["paused"], "invalid arguments, identity and operation injection have no side effects")
    c.tool("gpu_claim", "not_candidate", pid=os.getpid(), name="未核实", instance="0"*16)
    check(c.tool("gpu_status")["candidates"] == [], "claim requires a sampled process of this account")
    check(status["mail"] == {"enabled": True, "bound": True, "simulated": True} and
          "example.invalid" not in json.dumps(status), "mail status reveals readiness without addresses")
    for props in ({"notifyOnReady": "yes"}, {"finishEvents": ["cancelled", "cancelled"]},
                  {"finishEvents": ["unknown"]}, {"notifyOnFinish": False, "finishEvents": ["failed"]},
                  {"address": "other@example.invalid"}, {"mailSecret": "invalid"}):
        c.tool("gpu_submit", "invalid", kind="manual", name="invalid", **props)
    c.tool("gpu_claim", "invalid", id="a"*16, pid=123, instance="0"*16, notifyOnReady=True)
    batch = [{"kind": "manual", "name": "基线"},
             {"kind": "command", "name": "评估", "command": ["whoami.exe"], "cwd": str(work),
              "showTerminal": False, "finishEvents": ["failed"]},
             {"kind": "manual", "name": "复核", "notifyOnReady": True}]
    for invalid in ([], batch * 17, [batch[0], None], [batch[0], dict(batch[1], user="other")],
                    [batch[0], dict(batch[1], command="whoami")]):
        c.tool("gpu_submit_batch", "invalid", tasks=invalid)
    c.tool("gpu_submit_batch", "bad_command", tasks=[batch[0], dict(batch[1], command=["gpuq-missing-test-xyz.exe"])])
    check(not c.tool("gpu_status")["tasks"], "invalid batches never leave a public or private task behind")
    target = "11111111-1111-4111-8111-111111111111"
    other = "22222222-2222-4222-8222-222222222222"
    discovery = next(t for t in tools if t["name"] == "gpu_agent_targets")
    check(discovery["annotations"]["readOnlyHint"] and not discovery["inputSchema"]["required"] and
          set(discovery["inputSchema"]["properties"]) == {"scope", "search", "target", "limit", "cursor"},
          "discovery exposes a read-only schema and keeps the legacy no-argument call")
    for tid in (target, other):
        cli("agent-bind", tid, "--remove")
    check(not c.tool("gpu_agent_targets")["targets"], "unbound account starts with an empty saved list")
    first = c.tool("gpu_agent_targets", scope="all", limit=1)
    continuation = first["cursor"]
    last = c.tool("gpu_agent_targets", cursor=continuation)
    check([t["id"] for t in first["targets"] + last["targets"]] == [target, other] and "cursor" not in last,
          "discovery pages through unbound targets without repeats")
    found = c.tool("gpu_agent_targets", search="  训练异常  ")["targets"]
    check(len(found) == 1 and found[0]["id"] == other and not found[0]["favorite"] and
          set(found[0]) == {"id", "title", "cwd", "updatedAt", "favorite", "isDefault"} and
          c.tool("gpu_agent_targets", target=other)["targets"] == found and
          not c.tool("gpu_agent_targets", search="no match")["targets"] and
          not c.tool("gpu_agent_targets", scope="saved")["targets"],
          "title, exact UUID and empty results disclose metadata only and never change bookmarks")
    c.tool("gpu_agent_targets", "target_missing", target="33333333-3333-4333-8333-333333333333")
    for bad in ({"scope": "all-users"}, {"user": "another"}, {"threadId": target}, {"search": " "},
                {"search": "x"*129}, {"search": "x", "target": target}, {"target": "bad"}, {"limit": True},
                {"limit": 0}, {"limit": 33}, {"scope": "current", "limit": 1}, {"scope": "current", "search": "x"}):
        c.tool("gpu_agent_targets", "invalid", **bad)
    for bad in ({"cursor": "invalid"}, {"cursor": continuation, "search": "changed"},
                {"cursor": continuation, "scope": "saved"}, {"cursor": continuation[:-8]+"AAAAAAAA"}):
        c.tool("gpu_agent_targets", "invalid_cursor", **bad)
    check(True, "invalid, modified and cross-filter cursors cannot silently switch queries")
    current = {"target": "current", "success": "check", "cancelled": "report"}
    c.tool("gpu_agent_targets", "no_thread", scope="current")
    c.tool("gpu_submit", "no_thread", kind="manual", name="unknown target", push=current)
    c.tool("gpu_submit_batch", "no_thread", tasks=[batch[0],dict(batch[1],push=current)])
    check(not c.tool("gpu_status")["tasks"], "missing caller cannot create a misdirected task or partial batch")
    with Session(thread_id=target) as alternate:
        alternate.init("2025-11-25")
        for ctx, expected in (({}, target), ({"threadId": other}, other), ({"threadId": target}, target), ({}, target)):
            got = alternate.tool("gpu_agent_targets", scope="current", meta=ctx)
            assert got["currentThreadId"] == expected and got["source"] == ("request" if ctx else "environment")
        for invalid in (None, "", 7, "not-a-uuid", "00000000-0000-0000-0000-000000000000"):
            alternate.tool("gpu_agent_targets", "no_thread", scope="current", meta={"threadId": invalid})
        alternate.tool("gpu_submit", "no_thread", kind="manual", name="bad meta", push=current, meta={"threadId": ""})
        check(alternate.tool("gpu_agent_targets", cursor=continuation)["targets"] == found,
              "per-call thread identity overrides the environment, fails closed, and cursor survives reconnect")
    observed = c.tool("gpu_agent_targets", scope="current", meta={"threadId": other})
    c.tool("gpu_agent_targets", "no_thread", scope="current")
    check(observed["currentThreadId"] == other, "per-call identity is never cached for the next request")
    unbound = c.tool("gpu_submit", kind="manual", name="no bookmark", push=current, meta={"threadId": other})
    check(unbound["pushView"]["push"]["target"] == other, "single push uses the caller before any GUI binding")
    c.tool("gpu_cancel", id=unbound["task"]["id"], confirm=True)
    unbound_batch = c.tool("gpu_submit_batch", tasks=[dict(batch[0], push=current),batch[2]],
                           push=dict(current, indexes=[2]), meta={"threadId": other})
    item = c.tool("gpu_push_list", id=unbound_batch["tasks"][0]["pushIds"][0])["pushes"][0]
    check(item["push"]["target"] == other == unbound_batch["pushView"]["push"]["target"],
          "a batch and its independent item use the same request thread")
    for row in unbound_batch["tasks"]:
        c.tool("gpu_cancel", id=row["id"], confirm=True)
    cli("agent-bind", target, "--default")
    saved = c.tool("gpu_agent_targets")["targets"]
    check(any(t["id"] == target and t["isDefault"] for t in saved), "CLI binding is visible to MCP")
    settings = {"target": "default", "success": "summarize", "failure": "read logs", "cancelled": "review cancellations"}
    for wrong in (dict(settings, unknown=True), {"target": target}, dict(settings, target="invalid"), dict(settings, success=" ")):
        c.tool("gpu_submit", "invalid", name="invalid-push", kind="manual", push=wrong)
    c.tool("gpu_submit_batch", "invalid", tasks=batch, push=dict(settings, indexes=[1, 1]))
    c.tool("gpu_submit_batch", "invalid", tasks=batch, push=dict(settings, indexes=[1, 4]))
    check(not c.tool("gpu_status")["tasks"], "invalid push settings reject the entire submission")
    batch[1]["push"] = dict(settings, wake=False)
    result = c.tool("gpu_submit_batch", tasks=batch, push=dict(settings, indexes=[1, 3]))
    head, second, third = result["tasks"]
    group = result["pushView"]
    check(group["push"]["target"] == target and [x["id"] for x in group["members"]] == [head["id"], third["id"]]
          and second["pushIds"] != head["pushIds"] and cli("push-list", second["pushIds"][0])["pushes"][0]["push"]["wake"] is False,
          "MCP batch supports a group, an independent item and a resolved default target")
    selection = [second["id"], third["id"]]
    custom = c.tool("gpu_push_create", push=current, taskIds=selection, meta={"threadId": other})["pushView"]
    check(custom["push"]["target"] == other, "post-submission group targets the caller without using its saved default")
    paused = c.tool("gpu_push_update", id=custom["id"], revision=1, paused=True)["pushView"]
    c.tool("gpu_push_update", "conflict", id=custom["id"], revision=1, paused=False)
    check(paused["paused"] and c.tool("gpu_push_list", id=custom["id"])["pushes"][0]["revision"] == 2,
          "MCP group editing requires the current revision")
    changed = c.tool("gpu_push_update", id=custom["id"], revision=2, taskIds=[head["id"]], paused=False,
                     push=dict(current, title="changed"), meta={"threadId": target})["pushView"]
    check(len(changed["members"]) == 1 and changed["push"]["title"] == "changed" and changed["push"]["target"] == target,
          "membership and messages can change together with a different current thread")
    c.tool("gpu_push_cancel", id=custom["id"], revision=3)
    c.tool("gpu_push_retry", "invalid_state", id=custom["id"], ticketId="0"*16)
    check(head["position"] == 1 and not head["personal"] and second["personalPosition"] == 1
          and third["personalPosition"] == 2 and not second["showTerminal"] and second["notify"]["failure"]
          and third["notify"]["ready"] and result["personalQueue"]["count"] == 2,
          "batch preserves input order, launch modes and individual notification and terminal choices")
    private = c.tool("gpu_queue", paused=True, continueOnFailure=True)
    check(private["personalQueue"]["paused"] and cli("queue")["personalQueue"]["continueOnFailure"] and
          [t["id"] for t in private["tasks"]] == [second["id"], third["id"]],
          "CLI sees MCP changes to the same private list and policy")
    c.tool("gpu_manage", "invalid", id=third["id"], action="move-to")
    c.tool("gpu_manage", "invalid_state", id=head["id"], action="move-to", position=1)
    c.tool("gpu_manage", id=third["id"], action="move-to", expectedPosition=2, position=1)
    c.tool("gpu_manage", "conflict", id=third["id"], action="move-to", expectedPosition=2, position=1)
    check(cli("queue")["tasks"][0]["id"] == third["id"] and
          cli("move-to", second["id"], "1")["task"]["personalPosition"] == 1 and
          c.tool("gpu_queue")["tasks"][0]["id"] == second["id"], "MCP and CLI reordering is synchronized")
    c.tool("gpu_cancel", id=head["id"], confirm=True)
    stopped = c.tool("gpu_wait", id=second["id"], until="turn", seconds=2)
    check(stopped["needsAttention"] and not stopped["finished"] and not stopped["waitTimedOut"]
          and stopped["task"]["personal"], "a paused private queue releases the waiting agent immediately")
    c.tool("gpu_manage", id=second["id"], action="freeze")
    resumed = c.tool("gpu_queue", paused=False, continueOnFailure=False)
    check(len(resumed["tasks"]) == 1 and resumed["tasks"][0]["status"] == "held"
          and cli("get", third["id"])["task"]["position"] == 1 and not resumed["personalQueue"]["paused"],
          "resuming promotion skips the frozen item and grants exactly one public place")
    for row in (second, third):
        c.tool("gpu_cancel", id=row["id"], confirm=True)
    c.tool("gpu_push_create", "confirm_immediate", taskIds=selection, push=settings)
    historical = c.tool("gpu_push_create", taskIds=selection, push=settings, confirmImmediate=True)["pushView"]
    for _ in range(35):
        event = c.tool("gpu_push_list", id=historical["id"])["pushes"][0]["events"][0]
        if event["state"] == "simulated":
            break
        time.sleep(0.15)
    check(event["state"] == "simulated" and "review cancellations" in cli("push-preview", historical["id"], event["id"])["message"],
          "history requires explicit confirmation and demo preview is the exact protected packet")
    job = c.tool("gpu_submit", kind="manual", name="交互实验 · 甲", notifyOnReady=True,
                 notifyOnFinish=True)["task"]
    check(job["notify"] == {"success": True, "failure": True, "timeout": True, "cancelled": False, "ready": True},
          "default notifications match the desktop checklist")
    jid = job["id"]
    check(job["mine"] and cli("get", jid)["task"]["name"] == "交互实验 · 甲", "UTF-8 submission is visible to the CLI")
    c.tool("gpu_command", "invalid_state", id=jid)
    c.tool("gpu_edit_command", "invalid_state", id=jid, revision=0, command=["whoami"])
    check(status["pauseMinutes"] == 20 and status["renewWindowMinutes"] == 5, "MCP exposes the shared timer policy")
    armed = c.tool("gpu_manage", id=jid, action="pause-task")["task"]
    check(armed["pauseOnTurn"] and not armed["pauseUntil"] and armed["position"] == 1,
          "pause before dispatch has no deadline and keeps the position")
    c.tool("gpu_manage", "invalid", id=jid, action="extend", confirmStop=True)
    c.tool("gpu_manage", id=jid, action="resume-task")
    c.tool("gpu_manage", id=jid, action="move-last")
    c.tool("gpu_manage", id=jid, action="hold")
    dupe = c.tool("gpu_submit", name="duplicate", kind="manual")
    check(not dupe["task"]["personal"] and dupe["task"]["position"] == 1,
          "a frozen personal task is skipped so the next experiment can use the free public place")
    c.tool("gpu_cancel", id=dupe["task"]["id"], confirm=True)
    c.tool("gpu_manage", id=jid, action="unhold")
    waited = c.tool("gpu_wait", id=jid, seconds=1)
    check(waited["waitTimedOut"] and waited["task"]["id"] == jid, "bounded wait preserves the queued task")
    c.send("tools/call", {"name": "gpu_wait", "arguments": {"id": jid, "seconds": 30}}, "waiting")
    check(c.rpc("ping")["result"] == {}, "other requests still work during a long wait")
    c.send("notifications/cancelled", {"requestId": "waiting"})
    c.tool("gpu_cancel", "invalid", id=jid, confirm=False)
    check(c.tool("gpu_get", id=jid)["task"]["status"] == "queued", "cancelling a wait or declining cancellation leaves the job intact")
    cli("resume")
    ready = c.tool("gpu_wait", id=jid, until="turn", seconds=8)
    check(not ready["waitTimedOut"] and ready["task"]["status"] == "ready", "manual reservation reaches ready")
    reserved = c.tool("gpu_manage", id=jid, action="pause-task")["task"]
    check(reserved["hasGpuControl"] and reserved["status"] == "paused" and reserved["remainingSeconds"] > 1100 and
          not c.tool("gpu_wait", id=jid, until="turn", seconds=1)["finished"], "paused slot is a turn but not a finished run")
    c.tool("gpu_manage", "too_early", id=jid, action="extend")
    c.tool("gpu_manage", id=jid, action="freeze")
    check(c.tool("gpu_get", id=jid)["task"]["status"] == "held", "freeze releases the manual slot")
    c.tool("gpu_manage", id=jid, action="unfreeze")
    c.tool("gpu_wait", id=jid, until="turn", seconds=8)
    c.tool("gpu_manage", id=jid, action="start")
    time.sleep(0.2)
    c.tool("gpu_manage", id=jid, action="finish")
    check(c.tool("gpu_wait", id=jid, until="finished")["task"]["status"] == "released"
          and c.tool("gpu_usage")["usage"]["days"][-1]["queueSeconds"] > 0, "manual release and personal usage")
    cli("pause")
    cmd = [sys.executable, str(work / "实验 fixture.py"), "echo", "两个 参数"]
    submitted = c.tool("gpu_submit", name="MCP 实验", kind="command", cwd=str(work), command=cmd, minutes=2, showTerminal=False,
                       finishEvents=["succeeded", "cancelled"], notifyOnReady=True)["task"]
    jid = submitted["id"]
    check(submitted["showTerminal"] is False, "MCP accepts a windowless command")
    original = c.tool("gpu_command", id=jid)
    check(original["command"][1:] == cmd[1:] and original["revision"] == 0 and "env" not in original,
          "explicit MCP read returns argv without private environment")
    c.tool("gpu_edit_command", "invalid", id=jid, command=cmd)
    c.tool("gpu_edit_command", "bad_command", id=jid, revision=0, command=["missing-gpuq-executable-123"])
    c.tool("gpu_manage", id=jid, action="hold")
    edited = c.tool("gpu_edit_command", id=jid, revision=0, command=cmd[:-1]+["已修改 参数"])
    check(edited["task"]["status"] == "held" and edited["task"]["id"] == jid and edited["revision"] == 1
          and edited["task"]["notify"] == submitted["notify"] and edited["task"]["timeLimitMinutes"] == 2,
          "MCP edit preserves hold, ID, timeout and notification choices")
    c.tool("gpu_edit_command", "conflict", id=jid, revision=0, command=cmd)
    check(c.tool("gpu_command", id=jid)["command"][-1] == "已修改 参数" and
          "已修改 参数" not in json.dumps(c.tool("gpu_status"), ensure_ascii=False),
          "stale save cannot overwrite edits and shared status omits commands")
    c.tool("gpu_manage", id=jid, action="unhold")
    check(submitted["notify"]["cancelled"] and not submitted["notify"]["failure"], "custom finish selection on command tasks")
    c.send("tools/call", {"name": "gpu_wait", "arguments": {"id": jid, "seconds": 30}}, "disconnect")
    c.rpc("ping")

with Session() as c:
    c.init("2025-06-18")
    check(c.tool("gpu_status")["tasks"][0]["id"] == jid, "closing stdio during a wait leaves work available after reconnect")
    cli("resume")
    result = c.tool("gpu_wait", id=jid, until="finished", seconds=12)
    c.tool("gpu_command", "invalid_state", id=jid)
    log = c.tool("gpu_logs", id=jid, lines=10)["log"]
    check(result["task"].get("terminalPid") is None and result["task"]["showTerminal"] is False, "MCP background command creates no viewer")
    check(result["finished"] and result["task"]["exitCode"] == 0 and "已修改 参数" in log and " / -1" in log,
          "queued argv, Unicode logs, CPU-only worker and terminal state")
    for _ in range(35):
        receipt = c.tool("gpu_get", id=jid)["task"]
        if receipt["finishDelivery"] == "simulated":
            break
        time.sleep(.1)
    check(receipt["readyDelivery"] == receipt["finishDelivery"] == "simulated",
          "background worker sends both notifications after the submitting agent disconnects")
    active = c.tool("gpu_submit", name="MCP 暂停确认", kind="command", cwd=str(work),
                    command=cmd[:2]+["tree"], showTerminal=False)["task"]["id"]
    c.tool("gpu_wait", id=active, until="turn", seconds=8)
    live = c.tool("gpu_command", id=active)
    check(live["command"][-1] == "tree" and Path(live["cwd"]) == work and live["task"]["commandRunning"]
          and live["revision"] == live["task"]["commandRevision"] == 0 and not live["task"]["canEditCommand"]
          and "env" not in live and "payload" not in live, "MCP returns a private, read-only view of a running command")
    c.tool("gpu_edit_command", "invalid_state", id=active, revision=0, command=cmd)
    consent = c.tool("gpu_manage", "confirm_stop", id=active, action="pause-task")
    current = c.tool("gpu_get", id=active)["task"]
    check("子进程" in consent["message"] and current["status"] == "running" and
          all(current[key] == live["task"][key] for key in ("id", "pid", "attempt", "commandRevision")),
          "a refused edit and a pause request without confirmation keep the same command running")
    c.tool("gpu_manage", id=active, action="pause-task", confirmStop=True)
    stopped = c.tool("gpu_get", id=active)["task"]
    check(stopped["status"] == "paused" and not stopped["commandRunning"] and stopped["canEditCommand"],
          "confirmed pause makes the stopped command editable")
    fresh = c.tool("gpu_command", id=active)
    check(fresh["command"][-1] == "tree", "confirmed pause retains the original command")
    edited = c.tool("gpu_edit_command", id=active, revision=fresh["revision"], command=cmd)
    saved = c.tool("gpu_get", id=active)["task"]
    check(edited["revision"] == fresh["revision"] + 1 and saved["status"] == "paused" and not saved["commandRunning"]
          and all(saved[key] == stopped[key] for key in ("id", "attempt", "pauseUntil")),
          "editing keeps the same paused task and deadline until an explicit restart")
    c.tool("gpu_manage", id=active, action="resume-task", expectedCommandRunning=False)
    resumed = c.tool("gpu_wait", id=active, until="finished", seconds=12)["task"]
    check(resumed["status"] == "succeeded" and resumed["attempt"] == 2, "MCP resumes with the saved replacement command")
    for show in (False, True):
        job = c.tool("gpu_submit", name="窗口选择", kind="command", cwd=str(work),
                     command=cmd[:2]+["fail"], showTerminal=show)["task"]
        result = c.tool("gpu_wait", id=job["id"], until="finished", seconds=12)
        done = result["task"]
        check(not result["finished"] and not result["waitTimedOut"] and result["needsAttention"] and
              done["status"] == "paused" and done["pauseCause"] == "failed" and done["exitCode"] == 7 and
              done["showTerminal"] is show and done["canEditCommand"] and not done["commandRunning"] and
              "BACKGROUND_FAILURE_错误" in c.tool("gpu_logs", id=done["id"])["log"],
              f"MCP showTerminal={show} reports failure without waiting out the reservation, retains stderr")
        c.tool("gpu_manage", "invalid_state", id=done["id"], action="resume-task", expectedCommandRunning=True)
        c.tool("gpu_edit_command", id=done["id"], revision=0, command=cmd)
        c.tool("gpu_manage", id=done["id"], action="resume-task", expectedCommandRunning=False)
        retry = c.tool("gpu_wait", id=done["id"], until="finished", seconds=12)
        check(retry["finished"] and not retry["needsAttention"] and retry["task"]["exitCode"] == 0 and
              retry["task"]["attempt"] == 2 and "BACKGROUND_FAILURE_错误" in c.tool("gpu_logs", id=done["id"])["log"],
              "MCP retry preserves the first attempt's log and records final success")
    cli("pause")
    jid = c.tool("gpu_submit", name="待取消", kind="manual")["task"]["id"]
    cancelled = c.tool("gpu_cancel", id=jid, confirm=True)
    check(cancelled["task"]["status"] == "cancelled" and not c.tool("gpu_status")["tasks"]
          and c.tool("gpu_status", recent=1)["tasks"][0]["id"] == jid, "explicit cancellation and bounded recent history")

with Session() as c:
    c.init("2024-11-05")
    r = c.rpc("tools/call", name="gpu_status")["result"]
    check("structuredContent" not in r and json.loads(r["content"][0]["text"])["ok"], "legacy text-only tool results")

with Session() as c:
    version = "2026-07-28"
    meta = {"io.modelcontextprotocol/protocolVersion": version, "io.modelcontextprotocol/clientCapabilities": {}}
    discover = c.rpc("server/discover", _meta=meta)["result"]
    listed = c.rpc("tools/list", _meta=meta)["result"]
    check(discover["instructions"] == instructions and
          next(t["description"] for t in listed["tools"] if t["name"] == "gpu_edit_command") == help_text["gpu_edit_command"],
          "discovery and initialization publish identical command editing guidance")
    called = c.rpc("tools/call", _meta=meta, name="gpu_status", arguments={})["result"]
    check(version in discover["supportedVersions"] and len(listed["tools"]) == 20 and called["resultType"] == "complete"
          and called["structuredContent"]["paused"], "per-request version, discovery and tool calls")
    meta["io.modelcontextprotocol/protocolVersion"] = "unknown"
    check(c.rpc("tools/list", _meta=meta)["error"]["code"] == -32022, "unsupported per-request version reported")
