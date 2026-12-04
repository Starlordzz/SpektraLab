#!/usr/bin/env python3
"""Generate per-locale JSON string tables for SpektraLab Windows from Mac Localizable.xcstrings."""

import json
import pathlib
import sys


def main() -> int:
    root = pathlib.Path(__file__).resolve().parents[3]
    src = root / "app" / "SpektraLab" / "Resources" / "Localizable.xcstrings"
    out_dir = root / "app" / "SpektraLabWin" / "src" / "SpektraLab.Core" / "Resources"
    out_dir.mkdir(parents=True, exist_ok=True)

    data = json.loads(src.read_text(encoding="utf-8"))
    strings = data.get("strings", {})
    locales = ["en", "zh-Hans", "zh-Hant", "ja"]
    tables = {loc: {} for loc in locales}

    for key, entry in strings.items():
        if not isinstance(entry, dict):
            continue
        locs = entry.get("localizations", {})
        # English falls back to the source key when no explicit "en" override exists.
        en_val = locs.get("en", {}).get("stringUnit", {}).get("value")
        tables["en"][key] = en_val if isinstance(en_val, str) and en_val else key

        for loc in ("zh-Hans", "zh-Hant", "ja"):
            val = locs.get(loc, {}).get("stringUnit", {}).get("value")
            if isinstance(val, str) and val:
                tables[loc][key] = val
            else:
                tables[loc][key] = tables["en"][key]

    windows = json.loads(pathlib.Path(__file__).with_name("windows_strings.json").read_text(encoding="utf-8"))
    for key, translations in windows.items():
        for loc in locales:
            tables[loc][key] = translations[loc]

    for loc in locales:
        target = out_dir / f"Strings.{loc}.json"
        target.write_text(
            json.dumps(tables[loc], ensure_ascii=False, indent=2, sort_keys=True) + "\n",
            encoding="utf-8",
        )
        print(f"Wrote {target} ({len(tables[loc])} entries)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
