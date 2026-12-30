#!/usr/bin/env python3
"""Builds DynamicControllerPrompts-<version>.tfmod matching the official Triforge catalogue format (format 1)."""
import datetime
import hashlib
import json
import os
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MOD_ID = "DynamicControllerPrompts"
MOD_NAME = "Dynamic Controller Prompts"
VERSION = "1.0.0"
AUTHOR = "ItsH3x"
WEBSITE = "https://github.com/ItsH3x/DynamicControllerPrompts"
API_VERSION = "14.19"
BUILT_GAME_API = "14.33"
LICENSE = "MIT"
TAGS = ["controls", "ui", "prompts", "keyboard", "controller", "playstation", "xbox", "nintendo"]

DESCRIPTION = (
    "Detects in real time whether you are playing on keyboard or controller "
    "(PlayStation, Xbox, Nintendo) and updates the classic Start menu icons & colors, "
    "overworld HUD extra-slot labels, and in-game dialogue prompts.\n\n"
    "START MENU ICONS & AUTHENTIC CONSOLE COLORS\n"
    "- Replaces Y, X, L, R, and A/Do icons live using native graphics (passes cleanly through xBRZ and CRT filters, zero overlays).\n"
    "- Matches each console's authentic button colors on the button icons, box frames, and selection rings (including the bottle submenu): PlayStation (△ green / ○ red / ✕ blue / □ pink-magenta), Xbox (Y yellow / B red / A green / X blue), and Nintendo (X blue / A red / B yellow / Y green) without affecting item icon colors.\n"
    "- Crisp geometric PlayStation symbols, universal keyboard keycaps (↵, ␣, ⇧, ⇥, ⌫, arrows), digits 0-9, punctuation, and 2-character bindings (LB, RB, L1, R1, LT, RT, CT, AL).\n\n"
    "OVERWORLD HUD EXTRA-SLOT LABELS\n"
    "- Updates Triforge's L, R, and X extra item-box labels live with your active keyboard keys or controller bindings (widescreen HUD compatible, with console-accurate face-button colors).\n\n"
    "LIVE DIALOGUE PROMPTS\n"
    "- Works out of the box on unmodified ROMs in any language ([A]/[B]/[X]/[Y], Start/Select Button, Control Pad).\n"
    "- Adapts phrasing naturally to WASD keys, Arrow Keys, custom directional keys, or D-Pad, and automatically reflows long lines to prevent SNES text overflow.\n"
    "- Adds native pixel-art PlayStation symbols and missing keyboard/Nintendo glyphs (+, *, /, ;, =, \\, `) to the dialogue font.\n"
    "- Resolves {btn:...} placeholders for localization mods (interoperates cleanly with Multi-Language Localization).\n"
    "- Automatic English / Spanish in-game options menu."
)

CHANGES = (
    "1.0.0: Initial release — live Start-menu button icons with authentic console colors "
    "(including bottle submenu ring), live overworld HUD L/R/X slot labels, unmodified ROM "
    "dialogue prompt replacement with automatic line reflow, PlayStation and keyboard/Nintendo "
    "dialogue font glyphs, {btn:...} resolver, and automatic English/Spanish in-game menu."
)

# Files to bundle inside the .tfmod archive (archive_path -> relative_path_from_ROOT)
BUNDLE_FILES = [
    ("TriforgeDynamicControls.dll", "bin/Release/TriforgeDynamicControls.dll"),
    ("TriforgeDynamicControls.pdb", "bin/Release/TriforgeDynamicControls.pdb"),
    ("CREDITS.txt", "CREDITS.txt"),
    ("LICENSE", "LICENSE"),
    ("package/icon.png", "package/icon.png"),
    ("package/banner.png", "package/banner.png"),
]

def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()

def main() -> int:
    screenshots_dir = os.path.join(ROOT, "package", "screenshots")
    entries = list(BUNDLE_FILES)
    screenshots = []
    if os.path.isdir(screenshots_dir):
        for fname in sorted(os.listdir(screenshots_dir)):
            if fname.lower().endswith((".png", ".jpg", ".jpeg", ".webp", ".gif")):
                arc = f"package/screenshots/{fname}"
                entries.append((arc, arc))
                screenshots.append(arc)

    file_hashes = {}
    file_data = {}
    for arc, rel in entries:
        full = os.path.join(ROOT, rel)
        if not os.path.isfile(full):
            print(f"ERROR: Missing required file: {full}", file=sys.stderr)
            return 1
        with open(full, "rb") as f:
            raw = f.read()
        file_hashes[arc] = sha256_bytes(raw)
        file_data[arc] = raw

    manifest = {
        "format": 1,
        "id": MOD_ID,
        "name": MOD_NAME,
        "version": VERSION,
        "author": AUTHOR,
        "description": DESCRIPTION,
        "website": WEBSITE,
        "api": API_VERSION,
        "dependencies": [],
        "entry": "TriforgeDynamicControls.dll",
        "icon": "package/icon.png",
        "banner": "package/banner.png",
        "screenshots": screenshots,
        "tags": TAGS,
        "license": LICENSE,
        "changes": CHANGES,
        "files": file_hashes,
        "built": {
            "date": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "gameApi": BUILT_GAME_API,
            "optimized": True,
        },
    }

    out_path = os.path.join(ROOT, f"{MOD_ID}-{VERSION}.tfmod")
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        zf.writestr("mod.json", json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
        for arc, _ in entries:
            zf.writestr(arc, file_data[arc])

    size = os.path.getsize(out_path)
    with open(out_path, "rb") as f:
        pkg_hash = sha256_bytes(f.read())
    print(f"Built {out_path} ({size} bytes, SHA-256: {pkg_hash})")
    return 0

if __name__ == "__main__":
    sys.exit(main())
