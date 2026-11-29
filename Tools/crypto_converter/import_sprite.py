"""Import the supplied tk_comp DMI without changing its pixels or frame timings.

Requires Pillow. Run with --check to verify committed RSI assets.
"""
import argparse
import json
from pathlib import Path
import sys
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "Tools/bitrunning"))
from import_sprites import dimensions, dmi_states, export_state

SOURCE = Path(__file__).parent / "sources/tk_comp.dmi"
OUTPUT = ROOT / "Resources/Textures/_DeepLagoon/Structures/crypto_converter.rsi"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    with Image.open(SOURCE) as atlas:
        description = atlas.info["Description"]
        size = dimensions(description)
        state, block, directions, frames, offset = next(iter(dmi_states(description)))
        assert (state, directions, frames) == ("oldcomp", 1, 3)
        attrs, sheet, _ = export_state(atlas, size, state, block, directions, frames, offset)
        # The supplied final frame is the same computer with its screen off.
        cols = atlas.width // size[0]
        index = offset + frames - 1
        x, y = index % cols * size[0], index // cols * size[1]
        off = atlas.crop((x, y, x + size[0], y + size[1])).convert("RGBA")
        metadata = {"version": 1, "size": {"x": size[0], "y": size[1]}, "license": "Custom",
                    "copyright": "Supplied by the project owner as tk_comp.dmi on 2026-11-29. Original author and license were not specified. Source: Tools/crypto_converter/sources/tk_comp.dmi.",
                    "states": [attrs, {"name": "off"}]}
        OUTPUT.mkdir(parents=True, exist_ok=True)
        for name, image in ((state, sheet), ("off", off)):
            target = OUTPUT / f"{name}.png"
            if args.check:
                with Image.open(target) as existing:
                    assert existing.size == image.size and existing.convert("RGBA").tobytes() == image.convert("RGBA").tobytes(), target
            else:
                image.save(target)
        target = OUTPUT / "meta.json"
        if args.check:
            assert json.loads(target.read_text(encoding="utf-8")) == metadata
        else:
            target.write_text(json.dumps(metadata, indent=2) + "\n", encoding="utf-8", newline="\n")
    print("Converter RSI matches source DMI." if args.check else "Exported converter RSI.")


if __name__ == "__main__":
    main()
