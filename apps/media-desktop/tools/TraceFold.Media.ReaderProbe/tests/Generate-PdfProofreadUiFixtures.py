#!/usr/bin/env python3
"""Create the owned three-page PDF whose physical pages 1 and 3 share label 1."""

from __future__ import annotations

import argparse
from pathlib import Path


def main() -> int:
    from pypdf import PdfReader, PdfWriter
    from pypdf.generic import (
        ArrayObject,
        DictionaryObject,
        NameObject,
        NumberObject,
    )

    parser = argparse.ArgumentParser()
    parser.add_argument("--base-pdf", required=True)
    parser.add_argument("--output", required=True)
    args = parser.parse_args()
    output = Path(args.output)
    if output.exists():
        raise SystemExit("Output must not exist.")
    writer = PdfWriter()
    writer.append_pages_from_reader(PdfReader(args.base_pdf))
    writer._root_object[NameObject("/PageLabels")] = DictionaryObject(
        {
            NameObject("/Nums"): ArrayObject([
                NumberObject(0),
                DictionaryObject(
                    {
                        NameObject("/S"): NameObject("/D"),
                        NameObject("/St"): NumberObject(1),
                    }
                ),
                NumberObject(1),
                DictionaryObject(
                    {
                        NameObject("/S"): NameObject("/D"),
                        NameObject("/St"): NumberObject(2),
                    }
                ),
                NumberObject(2),
                DictionaryObject(
                    {
                        NameObject("/S"): NameObject("/D"),
                        NameObject("/St"): NumberObject(1),
                    }
                ),
            ])
        }
    )
    with output.open("wb") as stream:
        writer.write(stream)
    print(output)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
