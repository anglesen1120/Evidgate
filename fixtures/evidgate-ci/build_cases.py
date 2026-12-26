#!/usr/bin/env python3
"""Turns the raw JUnit reports of refresh.sh into the recorded inputs of the junit-pytest cases.

Everything that changes between two runs or two machines is replaced, so an unchanged tree
rebuilds byte-identical files. expected.json is written by hand and never touched here.
"""

from __future__ import annotations

import argparse
import re
from pathlib import Path

# Attributes that carry timing noise or the machine's identity.
STABLE_ATTRIBUTES = {
    "time": "0.000",
    "timestamp": "2026-01-01T00:00:00",
    "hostname": "host",
}
DOCTYPE = b'<!DOCTYPE testsuites [ <!ENTITY corpus "corpus"> ]>'


def scrub(raw: bytes, root: Path, home: Path) -> bytes:
    """Replaces the checkout and home paths, then the volatile attributes."""
    text = raw.decode("utf-8")
    # xUnit names a suite after the assembly's absolute path, which may be another machine's.
    text = re.sub(r'(\sname=")[^"]*/(tests/[^"/]+/bin/[^"]*\.dll")', r"\g<1>/repo/\g<2>", text)
    text = text.replace(str(root), "/repo").replace(str(home), "/home/user")
    for name, value in STABLE_ATTRIBUTES.items():
        text = re.sub(rf'(\s{name}=)"[^"]*"', rf'\g<1>"{value}"', text)
    return text.encode("utf-8")


def sorted_cases(report: bytes) -> bytes:
    """xUnit writes test cases in run order, which differs between runs; name order does not."""
    case = re.compile(rb"<testcase\b[^>]*?(?:/>|>.*?</testcase>)", re.DOTALL)
    ordered = iter(sorted(case.findall(report), key=lambda c: re.search(rb'\sname="([^"]*)"', c)[1]))
    return case.sub(lambda _: next(ordered), report)


def with_doctype(report: bytes) -> bytes:
    """Puts a document type declaration where XML allows one: after the XML declaration."""
    end = report.index(b"?>") + len(b"?>")
    return report[:end] + DOCTYPE + report[end:]


def truncated(report: bytes) -> bytes:
    """Cuts the report mid-document, as a killed job or a half upload leaves it."""
    return report[: len(report) * 3 // 5]


def write_case(out: Path, case: str, report: bytes) -> None:
    directory = out / case
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "report.xml").write_bytes(report)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("pytest", "unicode", "xunit", "out", "root", "home"):
        parser.add_argument(f"--{name}", required=True, type=Path)
    args = parser.parse_args()

    ledger = scrub(args.pytest.read_bytes(), args.root, args.home)
    write_case(args.out, "ci-pytest", ledger)
    write_case(args.out, "ci-doctype", with_doctype(ledger))
    write_case(args.out, "ci-malformed", truncated(ledger))
    write_case(args.out, "ci-unicode", scrub(args.unicode.read_bytes(), args.root, args.home))
    write_case(args.out, "ci-xunit", sorted_cases(scrub(args.xunit.read_bytes(), args.root, args.home)))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
