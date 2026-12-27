"""Optional interoperability test using the official MCP Python SDK in a build-only directory."""
import asyncio
import os
from pathlib import Path
import re
import sys
import time

import psutil

if not re.fullmatch(r"[a-f0-9]{16}", os.environ.get("GPUQ_TEST_ID", "")):
    raise SystemExit("Must be run inside the isolated integration fixture.")
exe = str(Path(sys.argv[1]).resolve())
sdk = Path(sys.argv[2]).resolve()
sys.path[:0] = [str(sdk / item) for item in (".", "win32", "win32/lib", "pywin32_system32")]
if (sdk / "pywin32_system32").is_dir():
    dlls = os.add_dll_directory(str(sdk / "pywin32_system32"))
from mcp import Client, StdioServerParameters


async def main():
    params = StdioServerParameters(command=exe, args=["--demo", "mcp"],
                                   env={"GPUQ_TEST_ID": os.environ["GPUQ_TEST_ID"]})
    for mode in ["auto", "legacy"]:
        async with Client(params, mode=mode, read_timeout_seconds=10) as client:
            listed = await client.list_tools()
            assert len(listed.tools) == 20

            async def call(tool, **args):
                reply = await client.call_tool(tool, args)
                assert not reply.is_error, reply
                return reply.structured_content

            state = await call("gpu_status")
            assert not state["tasks"] and state["mode"] == "demo" and not state["paused"]
            page = await call("gpu_agent_targets", scope="all", limit=1)
            last = await call("gpu_agent_targets", cursor=page["cursor"])
            assert len(last["targets"]) == 1 and last["targets"][0]["id"] != page["targets"][0]["id"]
            assert last["targets"] == (await call("gpu_agent_targets", search="训练"))["targets"]
            monitor = await call("gpu_monitor", metrics=["gpuUtilization", "nvidiaUtilization"], seconds=10)
            assert monitor["mode"] == "demo" and not monitor["samples"] and monitor["seconds"] == 10
            job = (await call("gpu_submit", kind="manual", name="SDK "+mode))["task"]
            jid = job["id"]
            turn = await call("gpu_wait", id=jid, seconds=6)
            assert turn["task"]["status"] == "ready"
            await call("gpu_manage", action="start", id=jid)
            result = await call("gpu_manage", action="finish", id=jid)
            assert result["task"]["status"] == "released"
            assert (await call("gpu_wait", id=jid, until="finished"))["finished"]
            print("PASS  SDK", mode, client.protocol_version, "20 tools, monitor/submit/wait/start/finish/release")
            if mode == "auto":
                proc = next(p for p in psutil.Process().children(recursive=True) if p.name().lower() == "gpuq.exe")
                ts = time.monotonic()
                for n in range(1, 1001):
                    assert (await call("gpu_get", id=jid))["task"]["id"] == jid
                    if n in [1, 100, 250, 500, 750, 1000]:
                        print("calls", n, "private commit MiB", round(proc.memory_info().private / 1048576, 2),
                              "handles", proc.num_handles())
                children = [child.name() for child in proc.children()]
                assert not any("webview2" in child.lower() for child in children)
                print("seconds", round(time.monotonic() - ts, 2), "children", children)
        if mode == "auto":
            assert not proc.is_running()
            print("PASS  SDK repeated 1000 status calls and reaped the stdio server on exit")


asyncio.run(main())
