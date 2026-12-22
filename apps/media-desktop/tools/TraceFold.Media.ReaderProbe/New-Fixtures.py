"""Runner-only: create six owned fixtures. Never imported or invoked by the WinUI build.

Requires the existing bundled reportlab, pypdf and Pillow. No package installation.
PDF rendering/visual QA remains a separate runner operation; generation is not acceptance.
"""
from __future__ import annotations

import argparse
import hashlib
import io
import json
import importlib.metadata
import os
from pathlib import Path
import stat
import uuid
import zipfile
from xml.sax.saxutils import escape

BASE_CSS = "body { font-family: serif; line-height: 1.6; } p { margin: 1em; } img { max-width: 120px; }"
VERTICAL_CSS = "html { writing-mode: vertical-rl; } "
CJK = "离线阅读样本：春日山川与城市书房。选中这段文字，记录位置，再返回同一段落。"


def owned(root: Path, path: Path) -> Path:
    absolute = Path(os.path.abspath(path))
    if root not in absolute.parents:
        raise ValueError("Path outside workspace")
    cursor = absolute
    while cursor != root.parent:
        if cursor.exists():
            info = cursor.lstat()
            if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
                raise ValueError(f"Reparse path rejected: {cursor}")
        if cursor == root:
            break
        cursor = cursor.parent
    return absolute


def png_image() -> bytes:
    from PIL import Image, ImageDraw
    image = Image.new("RGB", (360, 180), "#e3eef2")
    draw = ImageDraw.Draw(image)
    for x in range(10, 350, 20):
        draw.rectangle((x, 25, x + 12, 155), fill="#28667a")
    draw.text((18, 6), "Owned synthetic image: NO PDF TEXT LAYER", fill="black")
    output = io.BytesIO()
    image.save(output, format="PNG")
    return output.getvalue()


def pdf_bytes(pages: int, image_only: bool, image: bytes) -> bytes:
    from reportlab.pdfgen import canvas
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.cidfonts import UnicodeCIDFont
    from reportlab.lib.utils import ImageReader
    from pypdf import PdfReader, PdfWriter
    from pypdf.generic import ArrayObject, DictionaryObject, NameObject, NumberObject

    pdfmetrics.registerFont(UnicodeCIDFont("STSong-Light"))
    buffer = io.BytesIO()
    document = canvas.Canvas(buffer, pagesize=(612, 792), invariant=1, pageCompression=0)
    document.setTitle("TraceFold owned offline reader fixture")
    document.setAuthor("TraceFold ReaderProbe synthetic fixture generator")
    for index in range(pages):
        if image_only:
            document.drawImage(ImageReader(io.BytesIO(image)), 45, 270, width=522, height=261)
        else:
            document.setFont("Helvetica", 18)
            document.drawString(42, 748, f"Offline PDF sample - source page {index + 1}")
            document.setFont("STSong-Light", 14)
            document.drawString(42, 710, CJK[:22])
            document.drawString(42, 690, CJK[22:])
            document.setFont("Helvetica", 11)
            for row in range(38 if pages > 3 else 12):
                document.drawString(42, 660 - row * 15,
                    f"Page {index + 1}, paragraph {row + 1}: select real PDF text; keep original bytes unchanged.")
            document.drawImage(ImageReader(io.BytesIO(image)), 430, 42, width=120, height=60)
            document.setFont("Helvetica", 9)
            document.drawString(42, 32, "Page labels may repeat. Locators identify pageIndex0 and pageNumber1 separately.")
        document.showPage()
    document.save()
    writer = PdfWriter()
    writer.append_pages_from_reader(PdfReader(io.BytesIO(buffer.getvalue())))
    # Deliberately repeated display labels on pages 2 and 3; indexes remain unique.
    nums = ArrayObject([NumberObject(0), DictionaryObject({NameObject("/S"): NameObject("/r")})])
    if pages >= 3:
        nums.extend([NumberObject(1), DictionaryObject({NameObject("/S"): NameObject("/D"), NameObject("/St"): NumberObject(1)}),
                     NumberObject(2), DictionaryObject({NameObject("/S"): NameObject("/D"), NameObject("/St"): NumberObject(1)})])
    writer._root_object[NameObject("/PageLabels")] = DictionaryObject({NameObject("/Nums"): nums})
    writer.add_metadata({"/Title": "Owned synthetic ReaderProbe sample"})
    output = io.BytesIO()
    writer.write(output)
    return output.getvalue()


def epub_bytes(vertical: bool, large: bool, image: bytes) -> bytes:
    chapter_count, paragraphs = (20, 80) if large else (2, 8)
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w") as archive:
        def add(name: str, content: str | bytes, stored: bool = False) -> None:
            entry = zipfile.ZipInfo(name, (2020, 1, 1, 0, 0, 0))
            entry.compress_type = zipfile.ZIP_STORED if stored else zipfile.ZIP_DEFLATED
            entry.create_system = 0
            archive.writestr(entry, content.encode("utf-8") if isinstance(content, str) else content)

        add("mimetype", "application/epub+zip", stored=True)
        add("META-INF/container.xml", '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
        items = ''.join(f'<item id="c{i}" href="chapter{i:02}.xhtml" media-type="application/xhtml+xml"/>' for i in range(1, chapter_count + 1))
        spine = ''.join(f'<itemref idref="c{i}"/>' for i in range(1, chapter_count + 1))
        direction = "rtl" if vertical else "ltr"
        title = "自有中文竖排样本" if vertical else "自有中文横排样本"
        add("EPUB/package.opf", f'''<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="uid">urn:tracefold:synthetic:{direction}:{chapter_count}</dc:identifier><dc:title>{title}</dc:title><dc:language>zh-Hans</dc:language><meta property="dcterms:modified">2020-01-01T00:00:00Z</meta><meta property="rendition:layout">reflowable</meta></metadata><manifest>{items}<item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/><item id="css" href="style.css" media-type="text/css"/><item id="image" href="mark.png" media-type="image/png"/></manifest><spine page-progression-direction="{direction}">{spine}</spine></package>''')
        links = ''.join(f'<li><a href="chapter{i:02}.xhtml#p001">第{i}章</a></li>' for i in range(1, chapter_count + 1))
        add("EPUB/nav.xhtml", f'<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>目录</title></head><body><nav epub:type="toc"><ol>{links}</ol></nav></body></html>')
        add("EPUB/style.css", (VERTICAL_CSS if vertical else "") + BASE_CSS)
        add("EPUB/mark.png", image)
        for chapter in range(1, chapter_count + 1):
            text = ''.join(f'<p id="p{i:03}">第{chapter}章第{i}段。{escape(CJK * (8 if large else 2))}</p>' for i in range(1, paragraphs + 1))
            add(f"EPUB/chapter{chapter:02}.xhtml", f'<html xmlns="http://www.w3.org/1999/xhtml" lang="zh-Hans"><head><title>第{chapter}章</title><link rel="stylesheet" href="style.css" type="text/css"/></head><body><h1>第{chapter}章：离线阅读</h1><img src="mark.png" alt="自有合成图片"/>{text}</body></html>')
    return output.getvalue()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--workspace", required=True)
    root = Path(os.path.abspath(parser.parse_args().workspace))
    if not (root / "apps/media-desktop/Directory.Packages.props").is_file():
        raise ValueError("Workspace marker missing")
    final = owned(root, root / ".cache/reader-p1/fixtures/v1")
    if final.exists():
        raise FileExistsError("Fixture v1 already exists: preserve bytes; do not overwrite")
    staging = owned(root, root / f".cache/reader-p1/fixtures/attempts/{uuid.uuid4().hex}")
    staging.mkdir(parents=True, exist_ok=False)
    image = png_image()
    specifications = [
        ("pdf-text", "text.pdf", "pdf", "PDF text/CJK · 3 pages with repeated labels", lambda: pdf_bytes(3, False, image)),
        ("pdf-image", "image-only.pdf", "pdf", "PDF image-only · 1 page, no extractable text expected", lambda: pdf_bytes(1, True, image)),
        ("pdf-large", "large.pdf", "pdf", "PDF bounded larger sample · 120 pages", lambda: pdf_bytes(120, False, image)),
        ("epub-horizontal", "horizontal.epub", "epub", "EPUB CJK horizontal · 2 chapters", lambda: epub_bytes(False, False, image)),
        ("epub-vertical", "vertical.epub", "epub", "EPUB CJK vertical-rl · 2 chapters", lambda: epub_bytes(True, False, image)),
        ("epub-large", "large.epub", "epub", "EPUB bounded larger sample · 20 chapters / 1600 anchors", lambda: epub_bytes(False, True, image)),
    ]
    fixtures = []
    for identity, file, kind, title, factory in specifications:
        data = factory()
        if len(data) > 32 * 1024 * 1024:
            raise ValueError("Fixture exceeds runtime budget")
        (staging / file).write_bytes(data)
        fixtures.append(dict(id=identity, file=file, type=kind, title=title, bytes=len(data), sha256=hashlib.sha256(data).hexdigest()))
    (staging / "fixtures.json").write_text(json.dumps(fixtures, ensure_ascii=False, indent=2), encoding="utf-8")
    (staging / "generation.json").write_text(json.dumps(dict(
        schemaVersion=1, generatorSha256=hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
        libraries={name: importlib.metadata.version(name) for name in ("reportlab", "pypdf", "Pillow")},
        pdfPages={"text": 3, "imageOnly": 1, "larger": 120},
        epubPositions={"horizontal": 16, "vertical": 16, "larger": 1600},
        status="Generated_NotRenderedOrAccepted", cjkFont="STSong-Light CID reference; no OS font files embedded"
    ), ensure_ascii=False, indent=2), encoding="utf-8")
    # Both exact absolute targets were checked above, within the owned fixture root.
    staging.rename(final)
    print(json.dumps(dict(status="Generated_NotRenderedOrAccepted", directory=str(final), fixtures=fixtures), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
