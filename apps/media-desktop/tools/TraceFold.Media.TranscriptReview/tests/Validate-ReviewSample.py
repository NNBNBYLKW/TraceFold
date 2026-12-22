#!/usr/bin/env python3
"""Validate the synthetic review WAV duration, nonzero signal and tone halves."""

import argparse
import hashlib
import json
from pathlib import Path
import struct
import wave


def positive_crossing_rate(samples: list[int], rate: int) -> float:
    crossings = sum(
        1
        for previous, current in zip(samples, samples[1:])
        if previous <= 0 < current
    )
    return crossings / (len(samples) / rate)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--wav", required=True)
    args = parser.parse_args()
    wav_path = Path(args.wav)
    data = wav_path.read_bytes()
    with wave.open(str(wav_path), "rb") as stream:
        channels = stream.getnchannels()
        sample_width = stream.getsampwidth()
        rate = stream.getframerate()
        frame_count = stream.getnframes()
        frames = stream.readframes(frame_count)
    if channels != 1 or sample_width != 2:
        raise SystemExit("Expected mono 16-bit PCM")
    if rate != 8000 or frame_count != rate * 6:
        raise SystemExit("Expected six seconds at 8000 Hz")
    samples = list(struct.unpack(f"<{frame_count}h", frames))
    first = samples[: rate * 3]
    second = samples[rate * 3 :]
    if not any(first) or not any(second):
        raise SystemExit("Expected nonzero signal in both halves")
    first_rate = positive_crossing_rate(first, rate)
    second_rate = positive_crossing_rate(second, rate)
    if abs(first_rate - 440) > 4 or abs(second_rate - 660) > 4:
        raise SystemExit("Tone frequencies differ from 440/660 Hz")
    print(json.dumps({
        "status": "Passed",
        "bytes": len(data),
        "sha256": hashlib.sha256(data).hexdigest(),
        "channels": channels,
        "sampleWidth": sample_width,
        "sampleRate": rate,
        "durationSeconds": frame_count / rate,
        "firstToneHzApprox": round(first_rate, 2),
        "secondToneHzApprox": round(second_rate, 2),
        "nonzero": True,
    }, ensure_ascii=False))


if __name__ == "__main__":
    main()
