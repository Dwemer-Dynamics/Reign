"""Local Reign speech worker. Accepted public NPC speech and actions enter through stdin."""
from functools import lru_cache
from pathlib import Path
import hashlib
import io
import json
import os
import queue
import re
import sys
import threading
import time
import wave

os.environ["OPENBLAS_NUM_THREADS"] = "1"
import numpy as np
import sherpa_onnx as sherpa

BASE = Path(__file__).resolve().parent
RATE = 24000
IMPERIAL = ("empire_north", "empire_west", "empire_south")
REGIONS = (*IMPERIAL, "vlandia", "battania", "sturgia", "aserai", "khuzait",
           "nord", "darshi", "vakken")
ALIASES = {"empire_n": "empire_north", "empire_w": "empire_west", "empire_s": "empire_south",
           "sea_raiders": "nord", "forest_bandits": "battania",
           "steppe_bandits": "khuzait", "mountain_bandits": "vlandia",
           "desert_bandits": "aserai", "southern_pirates": "aserai"}


# Native settlement IDs are independent of map coordinates, translations
# and the current owner. A village inherits its bound town or castle.
REGIONAL_PERCENT = 1
VAKKEN_ORIGINS = frozenset(
    [f"town_s{i}" for i in range(1, 8)] +
    [f"castle_s{i}" for i in range(1, 9)] + ["town_n4"])
DARSHI_ORIGINS = frozenset({
    "town_es1", "castle_es1", "castle_es2",             # Danustica frontier
    "town_a2", "town_a4", "castle_a2", "castle_a6", "castle_a8",
    "town_k2", "town_k4", "town_k6", "castle_k2", "castle_k7", "castle_k8"
})
PRIMARY_REGIONS = tuple(r for r in REGIONS if r not in ("vakken", "darshi"))


def regional_pool(culture, origin):
    if origin:
        if origin in VAKKEN_ORIGINS:
            return "vakken"
        if origin in DARSHI_ORIGINS:
            return "darshi"
        return None
    # Static hero definitions and some generated characters lack a birthplace.
    return {"sturgia": "vakken", "aserai": "darshi", "khuzait": "darshi"}.get(culture)


@lru_cache(maxsize=1)
def imperial_origins():
    # Derived at pack creation from native hero definitions, never current allegiance.
    file = BASE / "imperial-origins.json"
    return json.loads(file.read_bytes()) if file.is_file() else {}


def imperial_region(hero, origin, key):
    assigned = imperial_origins().get(hero)
    if assigned in IMPERIAL:
        return assigned
    match = re.fullmatch(r"(?:town|castle)_e([nws])[0-9]+", origin)
    if match:
        return ALIASES["empire_" + match[1]]
    # A generated Imperial without a recorded birthplace still keeps a stable speaker.
    return IMPERIAL[int.from_bytes(key[8:12], "big") % len(IMPERIAL)]


def cast(hero, culture, female, origin=""):
    """Use independent stable draws. Keep the pool order and the v1 salt fixed."""
    if not hero.strip() or not isinstance(female, bool):
        raise ValueError("invalid actor")
    key = hashlib.sha256(("Reign/cast/v1/" + hero).encode()).digest()
    region = (culture or "").lower()
    region = ALIASES.get(region, region)
    birthplace = (origin or "").strip().lower()
    if region == "empire":
        region = imperial_region(hero, birthplace, key)
    # An independent regional draw leaves the voice slot stable.
    if region not in ("vakken", "darshi") and int.from_bytes(key[16:20], "big") % 100 < REGIONAL_PERCENT:
        region = regional_pool(region, birthplace) or region
    if region not in REGIONS:
        region = PRIMARY_REGIONS[int.from_bytes(key[0:4], "big") % len(PRIMARY_REGIONS)]
    slot = int.from_bytes(key[4:8], "big") % 20 + 1
    return f"{region}_{'f' if female else 'm'}{slot:02d}"


def clips(text):
    """Respect complete short sentences, bound long ones at a natural break."""
    parts = re.split(r'(?<=[.!?])\s+(?=[A-Z"\u201c])', " ".join(text.split()))
    carry = ""
    for part in parts:
        part = carry + part
        if re.search(r"\b(?:Dr|Mr|Mrs|Ms|St|Capt|Sr|Jr|[A-Z])\.$", part):
            carry = part + " "
            continue
        carry = ""
        # For long sentences use the first substantial natural clause.
        # Never invent punctuation, drop a word or split a number.
        if len(part) > 110:
            boundary = re.search(r"[,;:] +| \u2014 ", part[44:105])
            if boundary:
                split = boundary.end() + 44
                yield part[:split].strip()
                part = part[split:].strip()
        while len(part) > 220:
            at = max(part.rfind(mark, 60, 220) for mark in (", ", "; ", " \u2014 "))
            if at < 0:
                at = part.rfind(" ", 0, 220)
            at = at + 1 if at > 0 else 220
            yield part[:at].strip()
            part = part[at:].strip()
        if part:
            yield part
    if carry:
        yield carry.strip()


def wav_bytes(samples, volume=1.0):
    data = io.BytesIO()
    with wave.open(data, "wb") as f:
        f.setparams((1, 2, RATE, 0, "NONE", "NONE"))
        pcm = np.clip(samples * min(max(volume, 0.), 1.) * 32767, -32767, 32767)
        f.writeframes(pcm.astype("<i2").tobytes())
    return data.getvalue()


def verify(file, expected):
    if hashlib.sha256(file.read_bytes()).hexdigest() != expected:
        raise ValueError("speech asset checksum mismatch")


class Engine:
    def __init__(self):
        model = BASE / "model"
        names = ("lm_flow.int8.onnx", "lm_main.int8.onnx", "encoder.onnx",
                 "decoder.int8.onnx", "text_conditioner.onnx", "vocab.json", "token_scores.json")
        weights = json.loads((model / "weights.json").read_text())
        for filename in names:
            verify(model / filename, weights[filename])
        conf = sherpa.OfflineTtsConfig()
        conf.model.pocket = sherpa.OfflineTtsPocketModelConfig(*(str(model / n) for n in names))
        conf.model.num_threads = 3
        self.voices = json.loads((BASE / "voices.json").read_text(encoding="utf-8"))
        # The two dedicated voices never enter the regional NPC casting pools.
        narrators = BASE / "narrators.json"
        if narrators.is_file():
            rows = json.loads(narrators.read_text(encoding="utf-8"))
            self.voices.update({k: rows[k] for k in NARRATORS.values() if k in rows})
        self.tts = sherpa.OfflineTts(conf)

    @lru_cache(maxsize=32)
    def reference(self, voice):
        if voice not in self.voices or not re.fullmatch(r"[a-z]+(?:_[a-z]+)?_[mf](?:0[1-9]|1[0-9]|20)", voice):
            raise ValueError("unknown voice")
        file = BASE / "references" / (voice + ".wav")
        verify(file, self.voices[voice]["sha256"])
        with wave.open(str(file), "rb") as f:
            if (f.getnchannels(), f.getsampwidth(), f.getframerate()) != (1, 2, RATE):
                raise ValueError("reference format")
            text_audio = np.frombuffer(f.readframes(f.getnframes()), "<i2").astype(np.float32) / 32768.
            # Separate the reference's final phoneme from the first spoken word.
            return np.pad(text_audio, (0, RATE // 3))

    def say(self, text, voice):
        cfg = sherpa.GenerationConfig()
        cfg.reference_audio = self.reference(voice)
        cfg.reference_sample_rate = RATE
        cfg.num_steps = 4
        audio = self.tts.generate(text, config=cfg)
        if audio.sample_rate != RATE:
            raise ValueError("speech rate")
        samples = np.asarray(audio.samples, dtype=np.float32)
        if len(samples) < 960 or not np.isfinite(samples).all():
            raise ValueError("bad clip")
        peak = float(np.abs(samples).max())
        rms = float(np.sqrt(np.mean(samples * samples)))
        if rms < 0.001:
            raise ValueError("silent synthesis")
        # Level between NPCs while preserving dynamics and headroom.
        return samples * min(2.5, 0.90 / peak, 0.085 / rms)


NARRATORS = {"female": "narrator_f01", "male": "narrator_m01"}


def deliveries(row):
    """Validate the entire turn and retain the legacy speech-only wire format."""
    actor = cast(row["hero"], row["culture"], row["female"], row.get("origin", ""))
    segments = row.get("segments")
    if segments is None:
        text = row.get("text")
        return [(text, actor)] if isinstance(text, str) and 0 < len(text) <= 12000 else []
    if not isinstance(segments, list):
        return []
    narrator = NARRATORS.get(row.get("narrator"))
    result = []
    remaining = 12000
    for part in segments:
        if not isinstance(part, dict) or type(part.get("action")) is not bool:
            return []
        text = part.get("text")
        if not isinstance(text, str) or not text.strip() or len(text) > remaining:
            return []
        remaining -= len(text)
        if not part["action"]:
            result.append((text, actor))
        elif narrator:
            result.append((text, narrator))
    return result


def speak_loop(engine, play, incoming, report, measure_start=False):
    """One worker, one playing clip and at most one clip being prepared."""
    from concurrent.futures import ThreadPoolExecutor
    playing = None
    with ThreadPoolExecutor(max_workers=1, thread_name_prefix="Reign playback") as output:
        for row in incoming:
            try:
                if time.monotonic() - row["queued"] > getattr(engine, "max_queue_age", 25):
                    continue
                first = True
                for text, voice in deliveries(row):
                    for phrase in clips(text):
                        try:
                            pcm = engine.say(phrase, voice)
                        except Exception:
                            # A missing or damaged narrator must not mute the NPC.
                            report("unavailable")
                            break
                        wav = wav_bytes(pcm, row.get("volume", 0.85))
                        if playing is not None:
                            pending, playing = playing, None
                            pending.result()
                        if first:
                            first = False
                            report("clipReadyMs=" + str(round(1000 * (time.monotonic() - row["queued"]))))
                            if measure_start:
                                def start_playback(audio, queued):
                                    report("playbackStartMs=" + str(round(1000 * (time.monotonic() - queued))))
                                    play(audio)
                                playing = output.submit(start_playback, wav, row["queued"])
                                continue
                        playing = output.submit(play, wav)
            except Exception:
                report("unavailable")
    if playing is not None:
        playing.result()


def warm_reference(engine, row):
    voice = cast(row.get("hero"), row.get("culture"), row.get("female"), row.get("origin", ""))
    engine.reference(voice)
    choice = row.get("narrator")
    if type(choice) is int and choice in (0, 1):
        engine.reference(("narrator_f01", "narrator_m01")[choice])


def create_engine():
    engine = Engine()
    if (BASE / "omni.json").is_file():
        from omni import LocalGpu
        engine = LocalGpu(engine, BASE)
    return engine


def serve():
    import winsound
    pending = queue.Queue(maxsize=8)

    engine = create_engine()

    def receive():
        # Parent disconnect, interruption and scene close must stop even a long
        # clip. This private worker owns no persistent state or pending writes.
        try:
            while True:
                line = sys.stdin.buffer.readline(100001)
                if not line or len(line) > 100000:
                    break
                try:
                    row = json.loads(line.decode("utf-8"))
                    if row.get("type") == "warm":
                        try:
                            warm_reference(engine, row)
                        except Exception:
                            pass
                    elif row.get("type") == "say":
                        row["queued"] = time.monotonic()
                        pending.put_nowait(row)
                except (ValueError, TypeError, AttributeError, queue.Full):
                    continue
        finally:
            os._exit(0)

    threading.Thread(target=receive, daemon=True, name="Reign control").start()
    report = lambda status: print(status, flush=True)
    report("ready")
    speak_loop(engine, lambda audio: winsound.PlaySound(
        audio, winsound.SND_MEMORY | winsound.SND_NODEFAULT), iter(pending.get, None), report,
        measure_start=True)


if __name__ == "__main__":
    if sys.argv[1:] == ["--serve"]:
        serve()
    else:
        import argparse
        parser = argparse.ArgumentParser(description="Render one local Reign voice sample.")
        parser.add_argument("voice", help="e.g. empire_south_f01")
        parser.add_argument("output", type=Path)
        parser.add_argument("--text", default="Good morning. Did you sleep well?")
        args = parser.parse_args()
        if not 1 <= len(args.text.strip()) <= 220:
            parser.error("Supply 1 to 220 characters.")
        engine = create_engine()
        try:
            args.output.write_bytes(wav_bytes(engine.say(args.text, args.voice)))
        finally:
            if hasattr(engine, "close"):
                engine.close()
