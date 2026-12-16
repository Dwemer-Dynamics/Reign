"""Run using the unpacked speech pack's engine/python.exe -IB test_voice.py."""
import itertools
import threading
import unittest
import voice as v
import numpy as np


class SpeechTests(unittest.TestCase):
    def test_local_gpu_cast_and_clip(self):
        import omni
        original = np.sin(np.arange(24000, dtype=np.float32) * .02) * .1
        self.assertEqual(len(omni.decode(v.wav_bytes(original))), 26400)
        with self.assertRaises(ValueError):
            omni.decode(v.wav_bytes(original * 0))

    def test_local_gpu_fallback_and_narrator(self):
        import omni
        from unittest.mock import Mock
        worker = omni.LocalGpu.__new__(omni.LocalGpu)
        worker.pocket, worker.process = Mock(), None
        worker.say("Test.", "narrator_f01")
        worker.pocket.say.assert_called_once_with("Test.", "narrator_f01")
        worker.say("Test.", "sturgia_m03")
        worker.pocket.say.assert_called_with("Test.", "sturgia_m03")

    def test_stable_and_complete_cast(self):
        for region, female in itertools.product(v.REGIONS, [False, True]):
            expected = {f"{region}_{'f' if female else 'm'}{i:02d}" for i in range(1, 21)}
            choices = {v.cast(str(i), region, female, "town_V1") for i in range(4000)}
            self.assertEqual(choices, expected)
        for alias, region in v.ALIASES.items():
            self.assertEqual(v.cast("hero", alias, True), v.cast("hero", region, True))
        self.assertEqual(v.cast("one", None, False), v.cast("one", "custom", False))
        with self.assertRaises(ValueError):
            v.cast("", "empire", True)

    def test_regional_origins_and_native_voices(self):
        # Fixed inputs exercise a winning draw without searching for it at runtime.
        hero = "regional-23"
        cases = [
            ("sturgia", None, "vakken"), ("aserai", "", "darshi"),
            ("khuzait", "", "darshi"),
            ("empire", "town_ES1", "darshi"), ("empire", "town_ES2", "empire_south"),
            ("empire", "castle_ES2", "darshi"), ("nord", "town_N4", "vakken"),
            ("vlandia", "town_s6", "vakken"), ("sturgia", "town_V1", "sturgia"),
            ("aserai", "town_A2", "darshi"), ("aserai", "town_A1", "aserai"),
            ("khuzait", "town_K1", "khuzait"), ("khuzait", "town_K4", "darshi"),
            ("vakken", "town_A2", "vakken"), ("darshi", "town_S6", "darshi"),
        ]
        for culture, origin, pool in cases:
            for female in (False, True):
                base = v.cast(hero, culture, female, "town_V1")
                draw = v.cast(hero, culture, female, origin)
                self.assertEqual(draw, v.cast(hero, culture, female, origin))
                self.assertEqual(draw, pool + "_" + base.rsplit("_", 1)[1])
        self.assertFalse(v.VAKKEN_ORIGINS & v.DARSHI_ORIGINS)
        self.assertEqual(v.REGIONAL_PERCENT, 1)

    def test_imperial_cast(self):
        actor = "generated-hero"
        for origin, region in (("town_EN1", "north"), ("castle_EW2", "west"), ("town_ES3", "south")):
            self.assertEqual(v.cast(actor, "empire", True, origin), v.cast(actor, "empire_" + region, True))
        self.assertIn(v.cast(actor, "empire", True).rsplit("_", 1)[0], v.IMPERIAL)
        from unittest.mock import patch
        with patch.object(v, "imperial_origins", return_value={actor: "empire_south"}):
            self.assertEqual(v.cast(actor, "empire", True, "town_EN1"), v.cast(actor, "empire_south", True))

    def test_regional_frequency(self):
        winners = 0
        for i in range(10000):
            actor = "regional-" + str(i)
            ordinary = v.cast(actor, "sturgia", False, "town_V1")
            regional = v.cast(actor, "sturgia", False)
            self.assertIn(regional.split("_")[0], ("sturgia", "vakken"))
            self.assertEqual(ordinary[-3:], regional[-3:])
            winners += regional != ordinary
            self.assertIn(v.cast(actor, "custom", True).rsplit("_", 1)[0], v.PRIMARY_REGIONS)
        self.assertTrue(65 <= winners <= 135, winners)

    def test_native_waveform(self):
        import omni
        signal = np.sin(np.arange(v.RATE, dtype=np.float32) * .061) * .09
        decoded = omni.decode(v.wav_bytes(signal))
        # Only level normalization and a short silence between clips are allowed.
        self.assertGreater(np.corrcoef(decoded[:len(signal)], signal)[0, 1], .999999)
        self.assertFalse(np.any(decoded[len(signal):]))

    def test_order_and_expiry(self):
        order = []
        second_ready = threading.Event()
        class Fake:
            def say(self, text, *args):
                order.append(text)
                if text == "Two.":
                    second_ready.set()
                return np.ones(2400, np.float32) * len(order) / 16
        first = []
        def play(wav):
            first.append(wav[45])
            if len(first) == 1:
                self.assertTrue(second_ready.wait(2))
                self.assertEqual(len(order), 2)
        row = dict(hero="actor", culture="vakken", female=True,
                   text="One. Two. Three.", queued=v.time.monotonic())
        v.speak_loop(Fake(), play, [dict(row, queued=row["queued"] - 100), row], lambda _: None)
        self.assertEqual(order, ["One.", "Two.", "Three."])
        self.assertEqual(first, sorted(set(first)))
        self.assertEqual(len(first), 3)
        self.assertEqual(list(v.clips("Dr. Green is here. Are you ready?")),
                         ["Dr. Green is here.", "Are you ready?"])
        self.assertLessEqual(max(map(len, v.clips("x" * 500))), 220)
        self.assertEqual(list(v.clips("He smiled. \u201cWhy?\u201d")), ["He smiled.", "\u201cWhy?\u201d"])
        clause = "I took the road along the mountain pass at dawn \u2014 "
        speech = clause + "but the storm began before the sun had cleared the hills beyond the city."
        self.assertEqual(" ".join(v.clips(speech)), speech)
        self.assertEqual(next(v.clips(speech)), clause.strip())

    def test_reference_warmup_does_not_speak(self):
        seen = []
        class References:
            def reference(self, voice):
                seen.append(voice)
        v.warm_reference(References(), dict(hero="actor", culture="vakken", female=True, narrator=1))
        self.assertEqual(seen, [v.cast("actor", "vakken", True), "narrator_m01"])

    def test_long_opening_keeps_all_words(self):
        line = ("This morning we met the merchants outside the gate, "
                "but by the time the sun was overhead everyone had already left for the river.")
        parts = list(v.clips(line))
        self.assertEqual(len(parts), 2)
        self.assertEqual(" ".join(parts), line)
        self.assertEqual(list(v.clips("We have 1,300 left.")), ["We have 1,300 left."])

    def test_ordered_narration(self):
        spoken, played, messages = [], [], []
        class Fake:
            def say(self, text, voice):
                spoken.append((text, voice))
                return np.ones(2400, np.float32) * len(spoken) / 16
        segments = [dict(text="Wait.", action=False), dict(text="She nods.", action=True),
                    dict(text="Come in.", action=False)]
        row = dict(hero="actor", culture="sturgia", female=True, origin="town_S1",
                   queued=v.time.monotonic(), text="Wait. Come in.", segments=segments)
        npc = v.cast("actor", "sturgia", True, "town_S1")
        def play(wav):
            played.append(wav[45])
        v.speak_loop(Fake(), play, [dict(row, narrator=k) for k in ["female", "male"]], messages.append)
        self.assertEqual(spoken, [(text, voice) for name in ["narrator_f01", "narrator_m01"]
                                  for text, voice in [("Wait.", npc), ("She nods.", name),
                                                      ("Come in.", npc)]])
        self.assertEqual(played, sorted(set(played)))
        self.assertEqual(len(played), 6)
        self.assertEqual(len(messages), 2)
        self.assertEqual(v.deliveries(dict(row, narrator="invalid")), [("Wait.", npc), ("Come in.", npc)])
        self.assertEqual(v.deliveries(dict(row, segments=segments + [{}])), [])
        self.assertEqual(v.deliveries(dict(row, segments=[dict(text="a"*12001, action=True)])), [])
        action = dict(row, text="", narrator="male", segments=[segments[1]])
        self.assertEqual(v.deliveries(action), [("She nods.", "narrator_m01")])
        self.assertEqual(v.deliveries(dict(row, segments=None)), [("Wait. Come in.", npc)])

    def test_missing_narrator_keeps_dialogue(self):
        spoken, messages = [], []
        class NoNarrator:
            def say(self, text, voice, *settings):
                if voice.startswith("narrator_"):
                    raise ValueError("missing")
                spoken.append(text)
                return np.ones(2400, np.float32) / 2
        row = dict(hero="actor", culture="empire", female=False, queued=v.time.monotonic(),
                   narrator="female", segments=[dict(text="She nods.", action=True),
                                                dict(text="Thank you.", action=False)])
        v.speak_loop(NoNarrator(), lambda _: None, [row], messages.append)
        self.assertEqual(spoken, ["Thank you."])
        self.assertEqual(messages.count("unavailable"), 1)

    def test_voice_inventory(self):
        e = v.Engine()
        expected = {f"{reg}_{sex}{slot:02d}" for reg in v.REGIONS for sex in "mf" for slot in range(1, 21)}
        expected.update({"narrator_f01", "narrator_m01"})
        self.assertEqual(set(e.voices), expected)
        self.assertEqual(len({row["sha256"] for row in e.voices.values()}), 442)
        for name in expected:
            x = e.reference(name)
            self.assertGreater(len(x), v.RATE * 2)
            self.assertLess(np.max(np.abs(x)), 1)
            self.assertGreater(np.mean(x*x), 1e-5)


if __name__ == "__main__":
    unittest.main(verbosity=2)
