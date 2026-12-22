#!/usr/bin/env python3
"""Generate a six-second 440/660 Hz synthetic WAV and matching segments."""

import argparse
import hashlib
import json
import math
from pathlib import Path
import struct
import wave


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output-dir", required=True)
    args = parser.parse_args()
    output = Path(args.output_dir)
    if output.exists():
        raise SystemExit("Output directory must not exist.")
    output.mkdir(parents=True)

    rate = 8000
    seconds = 6
    frames = bytearray()
    for index in range(rate * seconds):
        frequency = 440 if index < rate * 3 else 660
        envelope = min(1.0, index / 160, (rate * seconds - index) / 160)
        sample = int(0.08 * envelope * 32767 * math.sin(2 * math.pi * frequency * index / rate))
        frames.extend(struct.pack("<h", sample))
    wav_path = output / "review.wav"
    with wave.open(str(wav_path), "wb") as stream:
        stream.setnchannels(1)
        stream.setsampwidth(2)
        stream.setframerate(rate)
        stream.writeframes(frames)

    segments = {
        "schemaVersion": 1,
        "segments": [
            {"startMs": 0, "endMs": 2800, "text": "第一段：合成音频开场。"},
            {"startMs": 3000, "endMs": 5900, "text": "第二段：这里需要人工校对。"},
        ],
    }
    segments_path = output / "segments.json"
    segments_path.write_text(
        json.dumps(segments, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
    manifest = []
    for file in (wav_path, segments_path):
        data = file.read_bytes()
        manifest.append({
            "file": file.name,
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
        })
    (output / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
    print(json.dumps({"status": "ok", "files": manifest}, ensure_ascii=False))


if __name__ == "__main__":
    main()
