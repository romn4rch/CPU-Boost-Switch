#!/usr/bin/env python3
"""Localization check for CPU Boost Switch.

Russian is the source language: user-visible strings are written in Russian in the code and the
same Russian text is the lookup key in every translation table
(wpf/Localization/Strings.<culture>.json).

The script collects all string literals that contain Cyrillic text from wpf/**/*.cs and
wpf/**/*.xaml (interpolated strings are reported with their holes replaced by {0}, {1}, ...)
and checks that every table has a non-empty translation with the same placeholders.
A Markdown report is written to l10n-report.md; exit code 1 means problems were found.
"""
import html
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "wpf"
TABLES = SRC / "Localization"
REPORT = ROOT / "l10n-report.md"
CYRILLIC = re.compile(r"[\u0400-\u04FF]")
PLACEHOLDER = re.compile(r"\{(\d+)(?:[,:][^}]*)?\}")
ESCAPES = {"n": "\n", "r": "\r", "t": "\t", "0": "\0", "a": "\a", "b": "\b", "f": "\f",
           "v": "\v", "\\": "\\", '"': '"', "'": "'"}
MAX_REPORT = 60000


def skip_char(text, i):
    """Skips a C# character literal that starts at text[i] (an apostrophe)."""
    j, n = i + 1, len(text)
    while j < n and text[j] != "'":
        j += 2 if text[j] == "\\" else 1
    return j + 1


def starts_string(text, i):
    j = i
    while j < len(text) and j - i < 2 and text[j] in "$@":
        j += 1
    return j < len(text) and text[j] == '"'


def parse_string(text, i):
    """Parses a C# string literal at text[i]. Returns (value, end, nested_literals)."""
    interpolated = verbatim = False
    while text[i] in "$@":
        if text[i] == "$":
            interpolated = True
        else:
            verbatim = True
        i += 1
    i += 1  # opening quote
    out, nested, hole, n = [], [], 0, len(text)
    while i < n:
        c = text[i]
        if c == '"':
            if verbatim and i + 1 < n and text[i + 1] == '"':
                out.append('"')
                i += 2
                continue
            return "".join(out), i + 1, nested
        if c == "\\" and not verbatim and i + 1 < n:
            e = text[i + 1]
            if e == "u":
                out.append(chr(int(text[i + 2:i + 6], 16)))
                i += 6
                continue
            if e == "U":
                out.append(chr(int(text[i + 2:i + 10], 16)))
                i += 10
                continue
            if e == "x":
                m = re.match(r"[0-9a-fA-F]{1,4}", text[i + 2:i + 6])
                if m:
                    out.append(chr(int(m.group(0), 16)))
                    i += 2 + len(m.group(0))
                else:
                    i += 2
                continue
            out.append(ESCAPES.get(e, e))
            i += 2
            continue
        if interpolated and c == "{":
            if i + 1 < n and text[i + 1] == "{":
                out.append("{")
                i += 2
                continue
            depth, i = 1, i + 1
            while i < n and depth:
                ch = text[i]
                if ch == "'":
                    i = skip_char(text, i)
                    continue
                if ch in '$@"' and starts_string(text, i):
                    value, i, inner = parse_string(text, i)
                    nested.append(value)
                    nested.extend(inner)
                    continue
                if ch == "{":
                    depth += 1
                elif ch == "}":
                    depth -= 1
                i += 1
            out.append("{%d}" % hole)
            hole += 1
            continue
        if interpolated and c == "}" and i + 1 < n and text[i + 1] == "}":
            out.append("}")
            i += 2
            continue
        if c == "\n" and not verbatim:
            break
        out.append(c)
        i += 1
    return "".join(out), i, nested


def cs_literals(text):
    result, i, n = [], 0, len(text)
    while i < n:
        if text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
            continue
        if text.startswith("/*", i):
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        c = text[i]
        if c == "'":
            i = skip_char(text, i)
            continue
        if c in '$@"' and starts_string(text, i):
            value, i, nested = parse_string(text, i)
            result.append(value)
            result.extend(nested)
            continue
        i += 1
    return result


def xaml_literals(text):
    text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
    values = [html.unescape(v) for v in re.findall(r'="([^"]*)"', text)]
    values += [html.unescape(v) for v in re.findall(r">([^<>]+)<", text)]
    return values


def collect():
    used = {}
    for path in sorted(SRC.rglob("*")):
        relative = path.relative_to(SRC).parts
        if any(part.lower() in ("bin", "obj") for part in relative):
            continue
        if path.suffix == ".cs":
            values = cs_literals(path.read_text(encoding="utf-8-sig"))
        elif path.suffix == ".xaml":
            values = xaml_literals(path.read_text(encoding="utf-8-sig"))
        else:
            continue
        for value in values:
            key = value.strip()
            if key and CYRILLIC.search(key):
                used.setdefault(key, path.relative_to(ROOT).as_posix())
    return used


def load_table(path):
    duplicates = []

    def hook(pairs):
        seen = {}
        for key, value in pairs:
            if key in seen:
                duplicates.append(key)
            seen[key] = value
        return seen

    data = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=hook)
    return data, duplicates


def placeholders(text):
    return sorted(set(PLACEHOLDER.findall(text)))


def main():
    used = collect()
    report = ["## Localization check", "", f"Strings with Cyrillic text in the source: {len(used)}", ""]
    failed = False
    tables = sorted(TABLES.glob("Strings.*.json"))
    if not tables:
        report.append("No translation tables found in wpf/Localization.")
        failed = True

    for table in tables:
        code = table.name[len("Strings."):-len(".json")]
        problems = []
        try:
            data, duplicates = load_table(table)
        except Exception as error:  # broken JSON must be reported, not crash the check
            report += [f"### {code}", "", f"Invalid JSON: {error}", ""]
            failed = True
            print(f"{code}: invalid JSON")
            continue

        entries = {k: v for k, v in data.items() if not k.startswith("_")}
        keys = {k.strip() for k in entries}
        missing = sorted(k for k in used if k not in keys)
        for key in duplicates:
            problems.append(f"duplicate key: {key}")
        for key, value in entries.items():
            if not isinstance(value, str) or not value.strip():
                problems.append(f"empty translation: {key}")
            elif placeholders(key) != placeholders(value):
                problems.append(f"placeholders differ: {key} -> {value}")
        unused = sum(1 for k in keys if k not in used and not PLACEHOLDER.search(k))

        print(f"{code}: missing={len(missing)} problems={len(problems)} unused={unused}")
        report += [f"### {code}", "", f"Missing: {len(missing)} · problems: {len(problems)} · unused: {unused}", ""]
        if missing:
            failed = True
            report += ["Missing translations (add to the table):", "", "```json",
                       json.dumps({k: "" for k in missing}, ensure_ascii=False, indent=2), "```", ""]
        if problems:
            failed = True
            report += ["Problems:", "", "```"] + problems + ["```", ""]

    text = "\n".join(report)
    if len(text) > MAX_REPORT:
        text = text[:MAX_REPORT] + "\n\n... (truncated)\n```"
    REPORT.write_text(text, encoding="utf-8")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
