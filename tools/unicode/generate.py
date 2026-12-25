#!/usr/bin/env python3
"""Writes the two Unicode tables of errata G164 (R6.88, R6.89) into src/Curia.Canon/Unicode/.

  assigned-16.0.tsv          the code points Unicode 16.0 assigns, as ranges
  normalizes-since-10.tsv    the code points assigned after Unicode 10.0 and by 16.0 that normalization acts on

Both are read from the files of Unicode 16.0.0, checked against the digests below. DerivedAge.txt is committed
under conformance/ucd-16.0.0/; UnicodeData.txt is not, and is downloaded unless --unicode-data names a copy.
With --check nothing is written and a difference from the committed tables exits 1.
"""

import argparse
import hashlib
import pathlib
import sys
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "src" / "Curia.Canon" / "Unicode"
DERIVED_AGE = ROOT / "conformance" / "ucd-16.0.0" / "DerivedAge.txt"
DERIVED_AGE_SHA256 = "60caa81b99a4dfb0bc5d38440d323073e3f356f46f9ca7869da848cd0715408b"
UNICODE_DATA_URL = "https://www.unicode.org/Public/16.0.0/ucd/UnicodeData.txt"
UNICODE_DATA_SHA256 = "ff58e5823bd095166564a006e47d111130813dcf8bf234ef79fa51a870edb48f"


def checked(data: bytes, digest: str, name: str) -> str:
    found = hashlib.sha256(data).hexdigest()
    if found != digest:
        sys.exit(f"{name}: sha256 is {found}, expected {digest}")
    return data.decode("utf-8")


def ages(text: str) -> dict[int, tuple[int, int]]:
    """Code point -> the version that first assigned it."""
    result = {}
    for line in text.splitlines():
        line = line.split("#")[0].strip()
        if not line:
            continue
        span, version = (part.strip() for part in line.split(";"))
        first, _, last = span.partition("..")
        major, minor = version.split(".")
        for code in range(int(first, 16), int(last or first, 16) + 1):
            result[code] = (int(major), int(minor))
    return result


def ranges(codes: list[int]) -> list[tuple[int, int]]:
    result: list[tuple[int, int]] = []
    for code in sorted(codes):
        if result and result[-1][1] == code - 1:
            result[-1] = (result[-1][0], code)
        else:
            result.append((code, code))
    return result


def table(codes: list[int], header: str) -> str:
    return header + "".join(f"{first:04X}\t{last:04X}\n" for first, last in ranges(codes))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--unicode-data", type=pathlib.Path, help="a local copy of UnicodeData.txt 16.0.0")
    parser.add_argument("--check", action="store_true", help="compare with the committed tables and write nothing")
    args = parser.parse_args()

    age = ages(checked(DERIVED_AGE.read_bytes(), DERIVED_AGE_SHA256, str(DERIVED_AGE)))
    if args.unicode_data:
        data = args.unicode_data.read_bytes()
    else:
        with urllib.request.urlopen(UNICODE_DATA_URL, timeout=60) as response:
            data = response.read()

    combining: set[int] = set()
    decomposes: set[int] = set()
    inside: set[int] = set()
    for line in checked(data, UNICODE_DATA_SHA256, "UnicodeData.txt").splitlines():
        fields = line.split(";")
        code = int(fields[0], 16)
        if fields[3] != "0":
            combining.add(code)
        # A canonical decomposition has no <tag>.
        if fields[5] and not fields[5].startswith("<"):
            decomposes.add(code)
            inside.update(int(part, 16) for part in fields[5].split())

    acts = combining | decomposes | inside
    tables = {
        "assigned-16.0.tsv": table(
            list(age),
            "# The code points Unicode 16.0 assigns (surrogates, private use and noncharacters included), as ranges.\n"
            "# Written by tools/unicode/generate.py from DerivedAge.txt 16.0.0 (errata G164, R6.88). Do not edit.\n"),
        "normalizes-since-10.tsv": table(
            [code for code, version in age.items() if version > (10, 0) and code in acts],
            "# Code points assigned after Unicode 10.0 and by 16.0 that normalization acts on: a combining class other\n"
            "# than 0, a canonical decomposition, or a place inside another character's canonical decomposition.\n"
            "# Written by tools/unicode/generate.py from DerivedAge.txt and UnicodeData.txt 16.0.0 (errata G164,\n"
            "# R6.89). Do not edit.\n"),
    }

    different = [name for name, text in tables.items()
                 if not (OUT / name).is_file() or (OUT / name).read_bytes() != text.encode("utf-8")]
    if args.check:
        for name in different:
            print(f"{name}: differs from the committed table")
        return 1 if different else 0

    for name, text in tables.items():
        (OUT / name).write_bytes(text.encode("utf-8"))
        print(f"{name}: {len(text.splitlines())} lines")
    return 0


if __name__ == "__main__":
    sys.exit(main())
