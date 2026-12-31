#!/usr/bin/env python3
"""Checks that the interface has no German left when it is set to English.

Run from the repository root: python tools/check-translations.py
Reports
  - texts passed to Loc.T / Loc.F or {l:T '...'} without an entry in ByteHop/Localization/English.cs,
  - entries in English.cs that nothing uses any more,
  - string literals and view texts that look German but are not translated.
Exit code 1 if anything is found.
"""
import glob
import re
import sys

ROOTS = ["ByteHop", "ByteHop.Android", "ByteHop.Desktop"]
GERMAN = re.compile(r"[äöüÄÖÜß]|\b(und|oder|nicht|der|die|das|ein|eine|mit|von|auf|für|ist|wird|noch|kein|Gerät|Datei|Ordner)\b")
VIEW_TEXT = re.compile(
    r'\b(Text|Content|PlaceholderText|Watermark|ToolTip\.Tip|Header|AutomationProperties\.Name|Title|OnContent|OffContent)'
    r'="(?!\{)([^"]*)"')
LOC_CALL = re.compile(r'Loc\.[TF]\(\s*"((?:[^"\\]|\\.)*)"')
VIEW_CALL = re.compile(r"\{l:T '([^']*)'\}")
LITERAL = re.compile(r'\$?"((?:[^"\\\n]|\\.)*)"')


def files(pattern):
    for root in ROOTS:
        for path in glob.glob(f"{root}/**/{pattern}", recursive=True):
            if "/obj/" not in path and "/bin/" not in path and "HomeView" not in path:
                yield path


def unescape(text):
    return text.replace('\\"', '"').replace("\\\\", "\\")


english_source = open("ByteHop/Localization/English.cs", encoding="utf-8-sig").read()
entries = {unescape(m.group(1)): unescape(m.group(2)) for m in re.finditer(
    r'^\s*\["((?:[^"\\]|\\.)*)"\] = "((?:[^"\\]|\\.)*)",', english_source, re.M)}
translated = set(entries)
PLACEHOLDER = re.compile(r"\{\d+(?:[,:][^}]*)?\}")

used, problems = set(), []
for path in files("*.cs"):
    if "/Localization/" in path:
        continue
    for number, line in enumerate(open(path, encoding="utf-8-sig"), 1):
        for match in LOC_CALL.finditer(line):
            used.add(unescape(match.group(1)))
        rest = LOC_CALL.sub("", line)
        if rest.lstrip().startswith("//") or "nameof(" in rest and "=>" not in rest:
            continue
        for match in LITERAL.finditer(rest):
            if GERMAN.search(match.group(1)):
                problems.append(f"{path}:{number}: German text without Loc: {match.group(0)}")

for path in files("*.axaml"):
    for number, line in enumerate(open(path, encoding="utf-8-sig"), 1):
        for match in VIEW_CALL.finditer(line):
            used.add(match.group(1))
        for match in VIEW_TEXT.finditer(line):
            if re.search(r"[a-zäöüß]{2,}", match.group(2)) and match.group(2) not in {"ByteHop"}:
                problems.append(f"{path}:{number}: view text without {{l:T}}: {match.group(2)}")
        if "StringFormat=" in line and GERMAN.search(line):
            problems.append(f"{path}:{number}: German StringFormat: {line.strip()}")

for german, english in entries.items():
    if sorted(PLACEHOLDER.findall(german)) != sorted(PLACEHOLDER.findall(english)):
        problems.append(f"placeholders differ: {german!r} -> {english!r}")
    if (german[:1] == " ") != (english[:1] == " ") or (german[-1:] == " ") != (english[-1:] == " "):
        problems.append(f"leading or trailing space differs: {german!r} -> {english!r}")

problems += [f"missing in English.cs: {text}" for text in sorted(used - translated)]
problems += [f"unused in English.cs: {text}" for text in sorted(translated - used)]

print("\n".join(problems) if problems else f"OK: {len(used)} texts, all translated.")
sys.exit(1 if problems else 0)
