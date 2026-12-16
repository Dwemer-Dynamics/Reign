"""Local-only Linux companion. Run under unshare -Urn with a private loopback."""
import base64
import ctypes
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import signal
import socket
import subprocess
import sys
import threading
import time

BASE = Path(__file__).resolve().parent
PORT = 18447
PARENT = os.getpid()


def tie_lifetime():
    # A forced close of WSL's stdio relay must also release the model and VRAM.
    if ctypes.CDLL(None).prctl(1, signal.SIGKILL, 0, 0, 0) or os.getppid() != PARENT:
        os._exit(1)


def request(body=None):
    connection = http.client.HTTPConnection("127.0.0.1", PORT, timeout=35 if body else 1)
    try:
        if body:
            connection.request("POST", "/v1/audio/speech", json.dumps(body),
                               {"Content-Type": "application/json"})
        else:
            connection.request("GET", "/health")
        response = connection.getresponse()
        data = response.read(4_000_001)
        if response.status != 200 or len(data) > 4_000_000:
            raise ValueError("local inference")
        return data
    finally:
        connection.close()


def render(row, voices):
    name = row["voice"]
    if not re.fullmatch(r"[a-z]+(?:_[a-z]+)?_[mf](?:0[1-9]|1[0-9]|20)", name) or not 0 < len(row["text"]) <= 220:
        raise ValueError("invalid clip")
    record = voices[name]
    path = BASE / "refs" / (name + ".wav")
    if hashlib.sha256(path.read_bytes()).hexdigest() != record["sha256"]:
        raise ValueError("reference mismatch")
    return request({"model": "reign", "input": row["text"], "language": "en",
                    "voice_ref": str(path), "reference_text": record["text"],
                    "seed": record["seed"]})


def main():
    subprocess.run(["/usr/sbin/ip", "link", "set", "lo", "up"], check=True)
    if [name for _, name in socket.if_nameindex()] != ["lo"]:
        raise RuntimeError("requires private loopback")
    manifest = json.loads((BASE / "omni.json").read_bytes())
    engine = Path(manifest["engine"])
    if hashlib.sha256(engine.read_bytes()).hexdigest() != manifest["engineSha256"]:
        raise ValueError("engine mismatch")
    config = {"host": "127.0.0.1", "port": PORT, "threads": 2, "backend": "cuda",
              "device": 0, "lazy_load": False, "models": [
                  {"id": "reign", "family": "omnivoice", "task": "tts",
                   "mode": "offline", "path": manifest["model"]}]}
    fd = os.memfd_create("reign-audio")
    os.write(fd, json.dumps(config).encode())
    env = dict(os.environ, LD_LIBRARY_PATH="/usr/lib/wsl/lib:/usr/local/cuda-12.8/lib64",
               CUDA_MODULE_LOADING="LAZY", CUDA_CACHE_DISABLE="1")
    with subprocess.Popen([str(engine), "--config", "/proc/self/fd/" + str(fd)],
                          cwd=engine.parent, env=env, pass_fds=(fd,), preexec_fn=tie_lifetime,
                          stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL) as process:
        os.close(fd)
        try:
            def ready():
                for _ in range(600):
                    if process.poll() is not None:
                        break
                    try:
                        request()
                        print("ready", flush=True)
                        return
                    except (OSError, ValueError, http.client.HTTPException):
                        time.sleep(.1)
                print("failed", flush=True)

            threading.Thread(target=ready, daemon=True).start()
            for line in sys.stdin.buffer:
                try:
                    audio = render(json.loads(line), manifest["voices"])
                    print(base64.b64encode(audio).decode("ascii"), flush=True)
                except (KeyError, ValueError, TypeError, OSError, http.client.HTTPException):
                    print("failed", flush=True)
        finally:
            if process.poll() is None:
                process.kill()


if __name__ == "__main__":
    main()
