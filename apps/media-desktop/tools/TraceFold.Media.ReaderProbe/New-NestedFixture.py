#!/usr/bin/env python3
"""Build a seven-fixture ReaderProbe set with one nested-TOC EPUB."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import shutil
import zipfile
from pathlib import Path


def png_bytes() -> bytes:
    from PIL import Image, ImageDraw

    image = Image.new("RGB", (120, 60), "#f3ead2")
    draw = ImageDraw.Draw(image)
    draw.rectangle((4, 4, 115, 55), outline="#183b4d", width=3)
    draw.rectangle((20, 18, 35, 44), fill="#2c7581")
    output = io.BytesIO()
    image.save(output, format="PNG")
    return output.getvalue()


def nested_epub(image: bytes) -> bytes:
    css = "body { font-family: serif; line-height: 1.6; } p { margin: 1em; } img { max-width: 120px; }"
    chapters = []
    for chapter in (1, 2):
        paragraphs = "\n".join(
            f'<p id="p{index:03}">第{chapter}章第{index}段。合成 EPUB 目录锚点样本。</p>'
            for index in range(1, 7)
        )
        chapters.append(
            (
                f"EPUB/chapter{chapter:02}.xhtml",
                f"""<html xmlns="http://www.w3.org/1999/xhtml" lang="zh-Hans"><head><title>第{chapter}章：离线阅读</title><link rel="stylesheet" href="style.css" type="text/css"/></head><body><h1>第{chapter}章：离线阅读</h1><img src="mark.png" alt="自有合成图片"/>{paragraphs}</body></html>""",
            )
        )
    nav = """<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>目录</title></head><body><nav epub:type="toc"><ol><li><a href="chapter01.xhtml#p001">第1章：起始</a><ol><li><a href="chapter01.xhtml#p003">第1章：中段</a></li></ol></li><li><a href="chapter02.xhtml#p001">第2章：起始</a></li></ol></nav></body></html>"""
    container = """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""
    package = """<package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier>urn:tracefold:readerprobe:nested</dc:identifier><dc:title>TraceFold nested TOC fixture</dc:title><dc:language>zh-Hans</dc:language><meta property="dcterms:modified">2020-01-01T00:00:00Z</meta><meta property="rendition:layout">reflowable</meta></metadata><manifest><item id="c1" href="chapter01.xhtml" media-type="application/xhtml+xml"/><item id="c2" href="chapter02.xhtml" media-type="application/xhtml+xml"/><item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/><item id="css" href="style.css" media-type="text/css"/><item id="image" href="mark.png" media-type="image/png"/></manifest><spine page-progression-direction="ltr"><itemref idref="c1"/><itemref idref="c2"/></spine></package>"""
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w") as archive:
        def add(name: str, data: bytes, stored: bool = False) -> None:
            info = zipfile.ZipInfo(name)
            info.create_system = 0
            info.date_time = (2020, 1, 1, 0, 0, 0)
            info.compress_type = zipfile.ZIP_STORED if stored else zipfile.ZIP_DEFLATED
            archive.writestr(info, data)

        add("mimetype", b"application/epub+zip", stored=True)
        add("META-INF/container.xml", container.encode())
        add("EPUB/package.opf", package.encode())
        add("EPUB/nav.xhtml", nav.encode())
        add("EPUB/style.css", css.encode())
        add("EPUB/mark.png", image)
        for name, content in chapters:
            add(name, content.encode())
    return output.getvalue()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-fixtures", required=True)
    parser.add_argument("--output-dir", required=True)
    args = parser.parse_args()
    base = Path(args.base_fixtures)
    output = Path(args.output_dir)
    if not base.is_dir():
        raise SystemExit("Base fixture directory is missing.")
    if output.exists():
        raise SystemExit("Output directory must not exist.")

    base_manifest = json.loads((base / "fixtures.json").read_text(encoding="utf-8"))
    if len(base_manifest) != 6:
        raise SystemExit("Expected exactly six reviewed base fixtures.")
    output.mkdir(parents=True)
    copied = []
    for entry in base_manifest:
        source = base / entry["file"]
        target = output / entry["file"]
        shutil.copyfile(source, target)
        data = target.read_bytes()
        if len(data) != entry["bytes"] or hashlib.sha256(data).hexdigest() != entry["sha256"]:
            raise SystemExit(f"Base fixture identity changed: {entry['file']}")
        copied.append(dict(entry))

    data = nested_epub(png_bytes())
    (output / "nested.epub").write_bytes(data)
    copied.append(
        {
            "id": "epub-nested",
            "file": "nested.epub",
            "type": "epub",
            "title": "EPUB CJK nested TOC - 2 chapters with anchored child",
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
        }
    )
    (output / "fixtures.json").write_text(
        json.dumps(copied, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
    print(
        json.dumps(
            {
                "status": "ok",
                "outputDir": str(output),
                "fixtureCount": len(copied),
                "nested": copied[-1],
            }
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
