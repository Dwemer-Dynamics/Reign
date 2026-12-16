"""Optional local GPU speech. Only generated audio crosses the return pipe."""
import base64
import io
import json
import os
from pathlib import Path
import queue
import subprocess
import threading
import wave

import numpy as np


def decode(data):
    with wave.open(io.BytesIO(data), "rb") as f:
        if (f.getnchannels(), f.getsampwidth(), f.getframerate()) != (1, 2, 24000):
            raise ValueError("clip format")
        frames = f.getnframes()
        audio = np.frombuffer(f.readframes(frames), "<i2").astype(np.float32) / 32768
    if len(audio) != frames or not 2400 <= frames <= 24000 * 60:
        raise ValueError("clip length")
    peak = float(np.max(np.abs(audio)))
    rms = float(np.sqrt(np.mean(audio * audio)))
    if rms < .001:
        raise ValueError("silent clip")
    return np.pad(audio * min(2.5, .90 / peak, .085 / rms), (0, 2400))


class LocalGpu:
    max_queue_age = 90

    def __init__(self, pocket, base):
        self.pocket = pocket
        self.process = None
        self.ready = False
        self.answers = queue.Queue()
        try:
            manifest = json.loads((base / "omni.json").read_bytes())
            path = (base / "gpu_bridge.py").resolve(strict=True)
            linux = "/mnt/" + path.drive[0].lower() + "/" + path.relative_to(path.anchor).as_posix()
            wsl = Path(os.environ["SystemRoot"]) / "System32" / "wsl.exe"
            self.process = subprocess.Popen(
                [str(wsl), "-d", manifest["distro"], "-u", manifest["user"], "--exec",
                 "/usr/bin/unshare", "-Urn", "--", "/usr/bin/python3", "-IB", linux],
                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                creationflags=subprocess.CREATE_NO_WINDOW)
            threading.Thread(target=self._read, args=(self.process,), daemon=True).start()
        except (OSError, KeyError, ValueError):
            self.close()

    def _read(self, proc):
        try:
            for line in proc.stdout:
                self.answers.put(line.strip())
        finally:
            self.answers.put(b"")

    def close(self):
        proc, self.process = self.process, None
        if proc:
            try:
                proc.stdin.close()
            except OSError:
                pass
            try:
                proc.wait(timeout=1)
            except subprocess.TimeoutExpired:
                proc.terminate()

    def reference(self, voice):
        return self.pocket.reference(voice)

    def say(self, text, voice):
        if voice.startswith("narrator_"):
            return self.pocket.say(text, voice)
        if self.process is not None:
            try:
                if not self.ready:
                    if self.answers.get(timeout=75) != b"ready":
                        raise OSError("local startup")
                    self.ready = True
                request = dict(text=text, voice=voice)
                self.process.stdin.write(json.dumps(request).encode() + b"\n")
                self.process.stdin.flush()
                result = self.answers.get(timeout=40)
                if not result:
                    raise OSError("worker closed")
                return decode(base64.b64decode(result, validate=True))
            except (OSError, queue.Empty):
                self.close()
            except (ValueError, wave.Error, EOFError):
                pass
        return self.pocket.say(text, voice)
