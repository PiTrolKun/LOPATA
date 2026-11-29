"""Make speech and instrumental controls with reference clocks from known source segments."""
from hashlib import file_digest
from pathlib import Path
from argparse import ArgumentParser
import array
import json
import math
import wave

RATE = 16000


def signal(path):
    with wave.open(str(path), "rb") as audio:
        assert (audio.getframerate(), audio.getnchannels(), audio.getsampwidth()) == (RATE, 1, 2)
        samples = array.array("h", audio.readframes(audio.getnframes()))
    hot = [i for i, s in enumerate(samples) if abs(s) >= 80]
    return samples[max(0, hot[0] - RATE//100):hot[-1] + RATE//100 + 1]


def wav(path, samples):
    with wave.open(str(path), "wb") as audio:
        audio.setparams((1, 2, RATE, 0, "NONE", "not compressed"))
        audio.writeframes(array.array("h", (max(-32768, min(32767, int(s))) for s in samples)).tobytes())


def media(z, clip, label, text, part, family, duration):
    with clip.open("rb") as f:
        digest = file_digest(f, "sha256").hexdigest()
    z.append({"path": clip.name, "sha256": digest, "title": label, "lyrics": text, "split": part,
              "family_id": family, "duration_seconds": duration})


def main():
    p = ArgumentParser()
    p.add_argument("folder", type=Path)
    d = p.parse_args().folder.resolve(strict=True)
    book = json.loads((d / "fixtures.json").read_text("utf-8"))
    work = d.parent
    cases, spoken_index, mix_index = {}, [], []
    for family, data in book.items():
        length = 38 * RATE
        voice = [0] * length
        # The exact reference music contains fixed complex tones, pulses, and rests with no voice source.
        backing = [520 * math.sin(2*math.pi*196*i/RATE) + 460 * math.sin(2*math.pi*246.942*i/RATE)
                   + 300 * math.sin(2*math.pi*329.628*i/RATE)
                   + 900 * math.sin(2*math.pi*85*i/RATE) * math.exp(-20*((i/RATE) % .5))
                   for i in range(length)]
        refs = []
        for index, phrase in enumerate(data["phrase"]):
            samples = signal(d / f"{family}-{index}.wav")
            start = round(phrase["t"] * RATE)
            for k, sample in enumerate(samples):
                voice[start+k] += sample * .73
            refs.append({"text": phrase["text"], "language": phrase["lang"], "start": start/RATE,
                         "end": (start + len(samples))/RATE, "kind": "words"})
        mix_path, speech_path = work / f"{family}-mix.wav", work / f"{family}-voice.wav"
        wav(speech_path, voice)
        wav(mix_path, (v+m for v,m in zip(voice, backing)))
        media(mix_index, mix_path, family, data["author"], data["split"], family, length/RATE)
        media(spoken_index, speech_path, family, data["author"], data["split"], family, length/RATE)
        cases[family] = {"type": "scripted SAPI speech", "split": data["split"], "reference": refs}
        if family in ("dev-mixed", "hold-mixed"):
            instrument_path = work / f"{family}-instrument.wav"
            wav(instrument_path, backing)
            media(mix_index, instrument_path, family + "-instrument", data["author"], data["split"],
                  family + "-instrument", length/RATE)
            cases[family + "-instrument"] = {"type": "instrumental known control", "split": data["split"], "reference": []}
    for path, value in (("mix-index.json", mix_index), ("voice-index.json", spoken_index), ("reference.json", cases)):
        (work / path).write_text(json.dumps(value, ensure_ascii=False, indent=2)+"\n", "utf-8")
    print(f"{len(cases)} scripted controls and {len(spoken_index)} clean reference stems.")


if __name__ == "__main__":
    main()
