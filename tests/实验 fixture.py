"""Small, CPU-only subprocess fixture for the Windows integration tests."""
import os
import subprocess
import sys
import time

if sys.argv[1] == "realtime":
    print("REALTIME_STDOUT_中文", flush=True)
    print("REALTIME_STDERR", file=sys.stderr, flush=True)
    time.sleep(5)
    print("FINISHED_AFTER_CLOSE", flush=True)
    sys.exit(0)
if sys.argv[1] == "fail":
    print("BACKGROUND_FAILURE_错误", file=sys.stderr, flush=True)
    sys.exit(7)
if sys.argv[1] == "timeout":
    child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(180)"])
    print(f"child={child.pid}", flush=True)
    time.sleep(66)
    print("AFTER_LIMIT", flush=True)
    if sys.argv[2] in ("success", "failure"):
        sys.exit(7 if sys.argv[2] == "failure" else 0)
    time.sleep(100)
    sys.exit(0)
if sys.argv[1] == "tree":
    child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(90)"])
    print(f"child={child.pid}", flush=True)
    time.sleep(90)
else:
    print(os.getcwd())
    print(sys.argv[2], os.getenv("GPUQ_HELLO"), os.getenv("CUDA_VISIBLE_DEVICES"), sep=" / ")
    print("stderr-ok", file=sys.stderr)
