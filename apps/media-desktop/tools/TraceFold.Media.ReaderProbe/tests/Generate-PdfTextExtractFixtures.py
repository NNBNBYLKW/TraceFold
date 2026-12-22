#!/usr/bin/env python3
"""Create fresh text, image-only and malformed PDFs for the Node extraction test."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
from pathlib import Path


def make_image() -> bytes:
    from PIL import Image, ImageDraw

    image = Image.new("RGB", (640, 360), "white")
    draw = ImageDraw.Draw(image)
    draw.rectangle((30, 30, 610, 330), fill="#f3ead2", outline="#183b4d", width=8)
    for x in range(70, 560, 60):
        draw.rectangle((x, 100, x + 35, 270), fill="#2c7581")
    output = io.BytesIO()
    image.save(output, format="PNG")
    return output.getvalue()


def make_text_pdf(image: bytes) -> bytes:
    from pypdf import PdfReader, PdfWriter
    from pypdf.generic import ArrayObject, DictionaryObject, NameObject, NumberObject
    from reportlab.lib.utils import ImageReader
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.cidfonts import UnicodeCIDFont
    from reportlab.pdfgen import canvas

    pdfmetrics.registerFont(UnicodeCIDFont("STSong-Light"))
    buffer = io.BytesIO()
    document = canvas.Canvas(
        buffer,
        pagesize=(612, 792),
        invariant=1,
        pageCompression=0,
    )
    document.setTitle("TraceFold PDF text extraction synthetic sample")
    document.setAuthor("TraceFold ReaderProbe")
    for page in range(1, 4):
        document.setFont("Helvetica", 17)
        document.drawString(42, 748, f"TRACEFOLD-TEXT-PAGE-{page}")
        document.setFont("STSong-Light", 14)
        document.drawString(42, 708, "第一行：离线提取中文。")
        document.drawString(42, 686, "第二行：保留换行与页号。")
        document.setFont("Helvetica", 11)
        document.drawString(42, 646, f"Stable page marker: page-{page}-marker")
        document.drawImage(ImageReader(io.BytesIO(image)), 430, 42, width=120, height=68)
        document.showPage()
    document.save()

    writer = PdfWriter()
    writer.append_pages_from_reader(PdfReader(io.BytesIO(buffer.getvalue())))
    numbers = ArrayObject(
        [
            NumberObject(0),
            DictionaryObject({NameObject("/S"): NameObject("/r")}),
            NumberObject(1),
            DictionaryObject(
                {
                    NameObject("/S"): NameObject("/D"),
                    NameObject("/St"): NumberObject(1),
                }
            ),
            NumberObject(2),
            DictionaryObject(
                {
                    NameObject("/S"): NameObject("/D"),
                    NameObject("/St"): NumberObject(1),
                }
            ),
        ]
    )
    writer._root_object[NameObject("/PageLabels")] = DictionaryObject(
        {NameObject("/Nums"): numbers}
    )
    output = io.BytesIO()
    writer.write(output)
    return output.getvalue()


def make_image_only_pdf(image: bytes) -> bytes:
    from reportlab.lib.utils import ImageReader
    from reportlab.pdfgen import canvas

    buffer = io.BytesIO()
    document = canvas.Canvas(
        buffer,
        pagesize=(612, 792),
        invariant=1,
        pageCompression=0,
    )
    document.drawImage(ImageReader(io.BytesIO(image)), 42, 216, width=528, height=297)
    document.showPage()
    document.save()
    return buffer.getvalue()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output-dir", required=True)
    args = parser.parse_args()
    output = Path(args.output_dir)
    if output.exists():
        raise SystemExit("Output directory must not exist.")
    output.mkdir(parents=True)
    image = make_image()
    files = {
        "text.pdf": make_text_pdf(image),
        "image-only.pdf": make_image_only_pdf(image),
        "broken.pdf": b"%PDF-1.7\nnot a complete PDF\n",
    }
    manifest = []
    for name, data in files.items():
        target = output / name
        target.write_bytes(data)
        manifest.append(
            {
                "file": name,
                "bytes": len(data),
                "sha256": hashlib.sha256(data).hexdigest(),
            }
        )
    (output / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
    print(json.dumps({"status": "ok", "outputDir": str(output), "files": manifest}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
