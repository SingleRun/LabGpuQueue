"""Phase 1 transport checks. Only the isolated, loopback-only fixture can send."""
import argparse
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
from queue import Empty, Queue
import re
import shutil
import subprocess
import tempfile
import threading
import time
from uuid import UUID


CLI = shutil.which("codex")
HIDDEN = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def check(condition, label):
    if not condition:
        raise AssertionError(label)
    print("PASS ", label, flush=True)


class RpcError(RuntimeError):
    pass


class Server:
    """A fresh stdio connection has its own view of loaded threads."""

    def __init__(self, env, cwd, desktop=False):
        self.desktop = desktop
        self.p = subprocess.Popen(
            [CLI, "app-server", "--stdio"], env=env, cwd=cwd, creationflags=HIDDEN,
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
            encoding="utf-8", errors="replace")
        self.seq = 0
        self.finished = {}
        self.lines = Queue()
        self.reader = threading.Thread(target=self.read_lines, daemon=True)
        self.reader.start()

    def read_lines(self):
        for line in self.p.stdout:
            self.lines.put(line)
        self.lines.put(None)

    def __enter__(self):
        try:
            result = self.rpc("initialize", clientInfo={
                "name": "Codex Desktop" if self.desktop else "lab_gpu_queue_probe", "version": "1", "title": "Queue transport test"})
            self.home = Path(result["codexHome"]).resolve()
            self.send({"method": "initialized", "params": {}})
            return self
        except BaseException:
            self.close()
            raise

    def __exit__(self, *_):
        self.close()

    def close(self):
        self.p.stdin.close()
        try:
            self.p.wait(timeout=4)
        except subprocess.TimeoutExpired:
            self.p.kill()
            self.p.wait(timeout=5)
        self.reader.join(timeout=2)
        self.p.stdout.close()

    def send(self, obj):
        self.p.stdin.write(json.dumps(obj) + "\n")
        self.p.stdin.flush()

    def rpc(self, method, **params):
        self.seq += 1
        self.send(dict(id=self.seq, method=method, params=params))
        deadline = time.monotonic() + 12
        while True:
            try:
                line = self.lines.get(timeout=max(0, deadline - time.monotonic()))
            except Empty:
                raise TimeoutError(method) from None
            if line is None:
                raise RuntimeError("app-server stopped during " + method)
            response = json.loads(line)
            if response.get("method") == "turn/completed":
                turn = response["params"]["turn"]
                self.finished[turn["id"]] = turn["status"]
            if "method" in response or response.get("id") != self.seq:
                continue
            if "error" in response:
                raise RpcError(response["error"]["message"])
            return response["result"]

    def find(self, tid, archived=False):
        rows = self.rpc("thread/list", includedThreadIds=[tid], archived=archived,
                        currentAccountOnly=True, modelProviders=[], sortKey="updated_at",
                        sourceKinds=["vscode", "appServer", "cli", "unknown"])["data"]
        return next((item for item in rows if item["id"] == tid), None)

    def messages(self, tid, count):
        # Read actual accepted turns, not the queued-message IDs printed by the CLI.
        end = time.monotonic() + 45
        while True:
            data = self.rpc("thread/read", threadId=tid, includeTurns=True)["thread"]
            turns = data["turns"]
            # A snapshot taken between two fast replies can contain a partial last
            # turn marked interrupted with no completion time. Wait for a durable
            # result or an explicit completion event before classifying that turn.
            for t in turns:
                outcome = self.finished.get(t["id"], t["status"] if t.get("completedAt") else None)
                if outcome in ("failed", "interrupted"):
                    raise AssertionError(f"turn ended with status {outcome}")
            if len(turns) >= count and all(t["status"] == "completed" for t in turns):
                return [[c["text"] for i in t["items"] if i["type"] == "userMessage"
                         for c in i["content"] if c["type"] == "text"] for t in turns]
            if time.monotonic() >= end:
                raise TimeoutError(f"expected {count} completed turns, observed {[t['status'] for t in turns]}")
            time.sleep(0.12)


@contextmanager
def offline():
    # Provide deterministic Responses events locally. No credentials or user MCPs.
    block, entered = threading.Event(), threading.Event()

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(b'{"data":[],"models":[]}')

        def do_POST(self):
            self.rfile.read(int(self.headers.get("Content-Length", 0)))
            if block.is_set():
                entered.set()
                if not release.wait(100):
                    self.send_error(504)
                    return
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.end_headers()
            rid = str(time.monotonic_ns())
            msg = {"id": "msg_" + rid, "type": "message", "role": "assistant",
                   "content": [{"type": "output_text", "text": "OK", "annotations": []}]}
            for event, fields in [
                ("response.created", {"response": {"id": "resp_" + rid}}),
                ("response.output_item.added", {"output_index": 0, "item": dict(msg, content=[])}),
                ("response.output_text.delta", {"item_id": msg["id"], "output_index": 0,
                                               "content_index": 0, "delta": "OK"}),
                ("response.output_item.done", {"output_index": 0, "item": msg}),
                ("response.completed", {"response": {"id": "resp_" + rid, "status": "completed",
                                                    "output": [msg]}}),
            ]:
                self.wfile.write(f"event: {event}\ndata: {json.dumps(dict(type=event, **fields))}\n\n".encode())

    release = threading.Event()
    cache = (Path(os.environ["LOCALAPPDATA"]) / "LabGpuQueue.Build").resolve()
    cache.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="codex-push-", dir=cache) as directory:
        root = Path(directory).resolve()
        if root.parent != cache:
            raise RuntimeError("unexpected temp location")
        home, work = root / "home", root / "work"
        home.mkdir()
        work.mkdir()
        keep = {"SYSTEMROOT", "WINDIR", "PATH", "PATHEXT", "COMSPEC", "TEMP", "TMP",
                "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA", "USERNAME"}
        env = {k: v for k, v in os.environ.items() if k.upper() in keep}
        env.update(CODEX_HOME=str(home), HOME=str(root), USERPROFILE=str(root),
                   LOCALAPPDATA=str(root), APPDATA=str(root), DO_NOT_TRACK="1",
                   HTTP_PROXY="http://127.0.0.1:1", HTTPS_PROXY="http://127.0.0.1:1",
                   NO_PROXY="127.0.0.1,localhost")
        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as http:
            (home / "config.toml").write_text(f'''
model_provider = "offline"
model = "gpt-5.4"
check_for_update_on_startup = false
[analytics]
enabled = false
[feedback]
enabled = false
[model_providers.offline]
name = "Local test"
wire_api = "responses"
base_url = "http://127.0.0.1:{http.server_port}/v1"
requires_openai_auth = false
supports_websockets = false
request_max_retries = 0
stream_max_retries = 0
''', encoding="utf-8")
            threading.Thread(target=http.serve_forever, daemon=True).start()
            try:
                yield env, work, block, entered, release
            finally:
                release.set()
                http.shutdown()


def mcp_discovery():
    """Exercise Codex's own per-call context and the shipping MCP, with no real account or delivery."""
    exe = Path(__file__).resolve().parents[1] / "dist" / "gpuq.exe"
    if not exe.is_file():
        raise RuntimeError("Build gpuq.exe before testing MCP discovery")
    with offline() as (env, work, *_):
        home = Path(env["CODEX_HOME"])
        # Keep the nested metadata-only app server in the same temporary home.
        with (home / "config.toml").open("a", encoding="utf-8") as cfg:
            cfg.write(f"""
[mcp_servers.gpu_fixture]
command = {json.dumps(str(exe))}
args = ["mcp"]
[mcp_servers.gpu_fixture.env]
CODEX_HOME = {json.dumps(str(home))}
DO_NOT_TRACK = "1"
HTTP_PROXY = "http://127.0.0.1:1"
HTTPS_PROXY = "http://127.0.0.1:1"
NO_PROXY = "127.0.0.1,localhost"
[projects.'{work}']
trust_level = "trusted"
""")
        with Server(env, work, desktop=True) as owner:
            assert owner.home == home
            title = "同名检验 " + work.parent.name

            def start(name, client=owner):
                row = client.rpc("thread/start", cwd=str(work), ephemeral=False,
                                 modelProvider="offline", sandbox="read-only")["thread"]
                if row["modelProvider"] != "offline" or home not in Path(row["path"]).resolve().parents:
                    raise RuntimeError("fixture is not isolated")
                tid = row["id"]
                client.rpc("turn/start", threadId=tid, input=[{"type": "text", "text": "local seed"}])
                client.messages(tid, 1)
                client.rpc("thread/name/set", threadId=tid, name=name)
                return tid

            def query(caller, **args):
                reply = owner.rpc("mcpServer/tool/call", threadId=caller, server="gpu_fixture",
                                  tool="gpu_agent_targets", arguments=args)
                return json.loads(reply["content"][0]["text"])

            first, second = start(title), start(title)
            other = start("control")
            for tid in (first, second, first):
                result = query(tid, scope="current")
                assert result["currentThreadId"] == tid and result["source"] == "request"
            check(True, "Codex sends distinct per-call MCP thread IDs without an environment override")
            # A non-desktop row can take up a complete upstream page before local filtering.
            with Server(env, work) as helper:
                assert helper.home == home
                hidden = start(title, helper)
            check(query(first, target=hidden).get("code") == "target_missing",
                  "a non-desktop thread is excluded even by exact ID")
            a = query(first, search="同名检验", limit=1)
            assert a["ok"] and len(a["targets"]) == 1 and a.get("cursor")
            b = query(first, cursor=a["cursor"])
            assert b["ok"] and len(b["targets"]) == 1 and not b.get("cursor")
            rows = a["targets"] + b["targets"]
            check({t["id"] for t in rows} == {first, second} and all(t["title"] == title for t in rows),
                  "unbound same-name desktop threads survive search and page continuation, excluding the control")
            check(all(set(t) == {"id", "title", "cwd", "updatedAt", "favorite", "isDefault"} for t in rows),
                  "no transcript, prompt, or private transport fields in MCP discovery")
            check(query(other, target=second)["targets"][0]["id"] == second,
                  "exact UUID disambiguates identical titles")
            resumed = query(other, cursor=a["cursor"])
            check(resumed["targets"] == b["targets"], "same user can resume the search from another thread")
            owner.rpc("thread/archive", threadId=second)
            check(query(first, target=second).get("code") == "target_missing" and
                  [t["id"] for t in query(first, search=title)["targets"]] == [first],
                  "archived target disappears from both search and ID lookup")
            check(owner.messages(first, 1) == [["local seed"]] and owner.messages(other, 1) == [["local seed"]],
                  "discovery creates no conversation turns")


def production_transport():
    """Run the same C# queue and recovery path shipped in gpuq.exe against loopback."""
    base = Path(__file__).resolve().parents[1]
    with offline() as (env, work, block, entered, release):
        exe = work / "fixture.exe"
        compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        refs = ["System.Web.Extensions", "System.Windows.Forms", "System.Drawing", "System.Security",
                "System.ServiceProcess", "System.IO.Compression", "System.IO.Compression.FileSystem"]
        subprocess.run([str(compiler), "/nologo", "/platform:x64", "/codepage:65001",
                        "/main:LabQueue.CodexTransport", "/out:" + str(exe),
                        *["/r:" + r + ".dll" for r in refs], *map(str, (base / "src").glob("*.cs")),
                        str(base / "tests/CodexTransport.cs")], check=True, timeout=45)
        with Server(env, work, desktop=True) as owner:
            row = owner.rpc("thread/start", cwd=str(work), ephemeral=False, modelProvider="offline",
                            sandbox="read-only")["thread"]
            if (owner.home != Path(env["CODEX_HOME"]) or row["modelProvider"] != "offline"
                    or owner.home not in Path(row["path"]).resolve().parents):
                raise RuntimeError("fixture is not isolated")
            target = row["id"]
            owner.rpc("turn/start", threadId=target, input=[{"type": "text", "text": "seed"}])
            owner.messages(target, 1)
            check(owner.find(target)["originator"] == "Codex Desktop", "fixture origin for desktop discovery")
            (owner.home / ("fixture-" + target)).touch()

            def run(marker, state="pending"):
                p = subprocess.run([str(exe), target, marker, state], cwd=work, env=env, timeout=50,
                                   capture_output=True, encoding="utf-8", creationflags=HIDDEN)
                values = [json.loads(line) for line in p.stdout.splitlines()]
                if not values:
                    raise AssertionError((p.returncode, p.stderr[:350]))
                return [r["state"] for r in values]

            block.set()
            owner.rpc("turn/start", threadId=target, input=[{"type": "text", "text": "busy"}])
            check(entered.wait(10), "C# delivery fixture is busy")
            try:
                check(run("1" * 16) == ["sending", "queued", "waiting"], "production sender queues behind busy writer")
            finally:
                block.clear()
                release.set()
            delivered = owner.messages(target, 3)
            check("1" * 16 in delivered[-1][0] and '"引号"' in delivered[-1][0] and "%PATH%" in delivered[-1][0],
                  "production sender preserves Unicode, multiline, percent and quoted input")
        states = run("2" * 16)
        check(states == ["sending", "queued", "delivered"], f"production wake and completion receipt {states}")
        check(run("2" * 16, "checking") == ["delivered"] and run("2" * 16, "processing") == ["delivered"],
              "reconnect reconciles exact marker without enqueuing again")
        check(run("3" * 16, "checking") == ["uncertain"], "missing send result never triggers automatic redelivery")
        with Server(env, work) as reader:
            check(len(reader.messages(target, 4)) == 4, "one copy per marker after reconnect")
            reader.rpc("thread/resume", threadId=target, excludeTurns=True)
            for i in range(20):
                reader.rpc("turn/start", threadId=target, input=[{"type": "text", "text": f"later-{i}"}])
                reader.messages(target, 5+i)
            check(run("1" * 16, "checking") == ["delivered"] and len(reader.messages(target, 24)) == 24,
                  "reconciliation pages past recent messages without issuing a duplicate")
            reader.rpc("thread/archive", threadId=target)
        check(run("4" * 16) == ["failed"], "archived target fails before queue boundary")


def exercise(count):
    with offline() as (env, work, block, entered, release):
        with Server(env, work) as owner:
            check(owner.home == Path(env["CODEX_HOME"]), "isolated Codex home")

            def start(text):
                row = owner.rpc("thread/start", cwd=str(work), ephemeral=False,
                                modelProvider="offline", sandbox="read-only")["thread"]
                if row["modelProvider"] != "offline" or owner.home not in Path(row["path"]).resolve().parents:
                    raise RuntimeError("refusing to use a non-fixture thread")
                tid = row["id"]
                owner.rpc("turn/start", threadId=tid, input=[{"type": "text", "text": text}])
                owner.messages(tid, 1)
                owner.rpc("thread/name/set", threadId=tid, name="同名验证")
                return tid

            other, target = start("control"), start("seed")
            check(other != target and all(owner.find(t)["name"] == "同名验证" for t in [other, target]),
                  "two identically titled threads are discoverable by distinct IDs")
            receipts = set()

            def enqueue(text, wake=False):
                args = [CLI, "queue", "--thread", target, "--message", text]
                if wake:
                    args.append("--resume")
                result = subprocess.run(args, cwd=work, env=env, capture_output=True,
                                        encoding="utf-8", timeout=10, creationflags=HIDDEN)
                match = re.search(r"Queued message ([0-9a-f-]+) for thread ([0-9a-f-]+)", result.stdout)
                if result.returncode or not match or match[2] != target or match[1] in receipts:
                    raise RuntimeError("invalid enqueue receipt: " + result.stderr[:250])
                receipts.add(match[1])
                return result.stderr

            message = '测试中文 "引号" & | %PATH%\n第二行'
            enqueue(message)
            expected = [["seed"], [message]]
            check(owner.messages(target, 2) == expected, "literal multiline input to the idle target")
            block.set()
            enqueue("busy")
            check(entered.wait(10), "target is waiting for a controlled reply")
            batch = [f"delivery-{i:02d}" for i in range(count)]
            try:
                for item in batch:
                    enqueue(item)
                with Server(env, work) as observer:
                    check(observer.find(target)["status"]["type"] == "notLoaded",
                          "a second client sees notLoaded even when the first is busy")
                    try:
                        observer.rpc("thread/resume", threadId=target, excludeTurns=True)
                    except RpcError as exc:
                        check("active writer" in str(exc), "busy writer prevents a competing resume")
                    else:
                        raise AssertionError("concurrent resume was not rejected")
            finally:
                block.clear()
                release.set()
            expected += [[s] for s in ["busy", *batch]]
            check(owner.messages(target, len(expected)) == expected,
                  f"all {count} pending messages started separate turns in order")
            check(owner.messages(other, 1) == [["control"]], "same-title control received nothing")

        # The old owner is closed. This isolated account has no resident daemon.
        warning = enqueue("wake", wake=True)
        check("could not resume" in warning, "a wake warning can accompany a successful receipt")
        with Server(env, work) as helper:
            check(helper.find(target)["id"] == target, "eligible before a resume-only retry")
            helper.rpc("thread/resume", threadId=target, excludeTurns=True)
            expected.append(["wake"])
            check(helper.messages(target, len(expected)) == expected and len(receipts) == count + 3,
                  "resume consumes the pending message exactly once without resubmission")
        with Server(env, work) as reader:
            check(reader.messages(target, len(expected)) == expected, "saved history survives reconnect")
            reader.rpc("thread/archive", threadId=target)
            check(reader.find(target) is None and reader.find(target, archived=True) is not None,
                  "archived target is excluded from normal discovery")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--production", action="store_true", help="also exercise shipping C# delivery code in isolation")
    parser.add_argument("--mcp-discovery", action="store_true", help="only verify the built MCP through isolated Codex threads")
    parser.add_argument("--count", type=int, choices=range(1, 51), default=3, metavar="1..50")
    parser.add_argument("--discover", type=UUID, help="read-only check of a local desktop thread ID")
    args = parser.parse_args()
    if not CLI:
        parser.error("Codex CLI is required")
    if args.mcp_discovery:
        mcp_discovery()
    elif args.discover is not None:
        with Server(os.environ.copy(), Path.home()) as client:
            found = client.find(str(args.discover))
            check(found and found["originator"] == "Codex Desktop" and not found["ephemeral"],
                  "non-archived desktop thread visible to the current account")
    else:
        if args.production:
            production_transport()
        exercise(args.count)
