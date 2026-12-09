"""Generate or verify the tracked shared portrait source inventory."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import struct
from concurrent.futures import ProcessPoolExecutor
from io import BytesIO
from pathlib import Path

TICKS_EPOCH = 621355968000000000
ALLOWED = {
    "portrait.png", "portrait_chest.png", "thumbnail_wide.png", "thumbnail.png", "zoom.png",
    "portrait_input.json", ".portrait_derivatives.json", ".ai_generation.json", "formal_outfit.json", "prompt.txt",
    "portrait_chest_source.png", "prompt_chest.txt", ".ai_generation_chest.json",
    "prompt_edit.txt", ".ai_generation_edit.json",
}


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def encode_compact_png(data: bytes) -> bytes:
    from PIL import Image, ImageChops, PngImagePlugin

    with Image.open(BytesIO(data)) as original:
        original.load()
        if original.format != "PNG" or original.mode not in ("RGB", "RGBA"):
            raise ValueError("Expected an 8-bit RGB or RGBA PNG")
        levels = [((value * 63 + 127) // 255 * 255 + 31) // 63 for value in range(256)]
        mapping = levels * 3 + (list(range(256)) if original.mode == "RGBA" else [])
        rounded = original.point(mapping)
        metadata = PngImagePlugin.PngInfo()
        if "gamma" in original.info:
            metadata.add(b"gAMA", struct.pack(">I", round(original.info["gamma"] * 100000)))
        if "chromaticity" in original.info:
            metadata.add(b"cHRM", struct.pack(">8I", *(round(x * 100000) for x in original.info["chromaticity"])))
        if "srgb" in original.info:
            metadata.add(b"sRGB", bytes([original.info["srgb"]]))
        for key, value in original.text.items():
            if not isinstance(value, str):
                raise ValueError(f"Unsupported PNG text field {key}")
            metadata.add_itxt(key, value, zip=True)
        passthrough = {key: original.info[key] for key in ("icc_profile", "dpi", "exif") if key in original.info}
        if "transparency" in original.info:
            # RGB color-key transparency cannot survive rounding unless its key and every opaque pixel are checked.
            return data
        output = BytesIO()
        rounded.save(output, "PNG", optimize=True, pnginfo=metadata, **passthrough)
        candidate = output.getvalue()
        if len(candidate) >= len(data):
            return data
        with Image.open(BytesIO(candidate)) as verified:
            if verified.mode != original.mode or verified.size != original.size:
                raise ValueError("Portrait PNG layout changed")
            ranges = ImageChops.difference(original, verified).getextrema()
            if any(upper > 2 for _, upper in ranges[:3]) or (len(ranges) == 4 and ranges[3][1] != 0):
                raise ValueError("Portrait PNG exceeds the two-step color limit or changed alpha")
            for key in ("icc_profile", "dpi", "exif", "gamma", "chromaticity", "srgb"):
                if original.info.get(key) != verified.info.get(key):
                    raise ValueError(f"Portrait PNG lost {key} metadata")
        return candidate


def compact_profile(folder: Path) -> tuple[int, int, int]:
    manifest_path = folder / ".portrait_derivatives.json"
    manifest = json.loads(manifest_path.read_bytes().decode("utf-8-sig"))
    before = {name: (folder / name).read_bytes() for name in ("portrait.png", "zoom.png")}
    if manifest["SourceLength"] != len(before["portrait.png"]):
        raise ValueError(f"Existing source length does not match master for {folder.name}")
    outputs = {name: encode_compact_png(data) for name, data in before.items()}
    changed = {name: data for name, data in outputs.items() if data != before[name]}
    if changed:
        manifest["SourceLength"] = len(outputs["portrait.png"])
        files = {folder / name: data for name, data in changed.items()}
        files[manifest_path] = (json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
        pending = {path: path.with_suffix(path.suffix + ".compact-tmp") for path in files}
        for path, data in files.items():
            with pending[path].open("xb") as stream:
                stream.write(data)
        for path, temporary in pending.items():
            os.replace(temporary, path)
    return len(changed), sum(map(len, before.values())), sum(map(len, outputs.values()))


def compact(root: Path, jobs: int, profile_names: set[str]) -> dict:
    folders = [root / name for name in sorted(profile_names)]
    if any(folder.is_symlink() or folder.is_junction() for folder in folders):
        raise ValueError("Shared portrait source contains a redirected folder")
    total_changed = 0
    old_bytes = 0
    new_bytes = 0
    with ProcessPoolExecutor(max_workers=jobs) as pool:
        for index, (changed, before, after) in enumerate(pool.map(compact_profile, folders), 1):
            total_changed += changed
            old_bytes += before
            new_bytes += after
            if index % 100 == 0 or index == len(folders):
                print(f"Verified {index}/{len(folders)} compact portrait bundles", flush=True)
    return {"profiles": len(folders), "changedPngs": total_changed, "beforeBytes": old_bytes, "afterBytes": new_bytes}


def build(root: Path) -> dict:
    files = []
    for path in sorted(root.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"Shared portrait source contains a link: {path}")
        if not path.is_file():
            continue
        relative = path.relative_to(root)
        if len(relative.parts) != 2 or relative.name not in ALLOWED:
            raise ValueError(f"Shared portrait source contains an unsupported path: {relative.as_posix()}")
        files.append({
            "path": relative.as_posix(),
            "bytes": path.stat().st_size,
            "sha256": digest(path),
            "lastWriteUtcTicks": path.stat().st_mtime_ns // 100 + TICKS_EPOCH,
        })
    return {
        "schema": "reign-shared-content-inventory-v1",
        "root": "_shared",
        "files": files,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--compact", action="store_true", help="Compress portrait.png and zoom.png before refreshing the inventory (requires Pillow)")
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--root", type=Path)
    parser.add_argument("--inventory", type=Path)
    args = parser.parse_args()
    repository = Path(__file__).resolve().parents[1]
    root = (args.root or repository / "ReignBeta" / "PortraitCache" / "_shared").resolve()
    inventory = (args.inventory or repository / "ReignBeta" / "PortraitCache" / "shared-portrait-inventory.json").resolve()
    expected_root = (repository / "ReignBeta" / "PortraitCache" / "_shared").resolve()
    expected_inventory = (repository / "ReignBeta" / "PortraitCache" / "shared-portrait-inventory.json").resolve()
    if root != expected_root or inventory != expected_inventory:
        raise ValueError("The authoritative shared portrait source paths cannot be redirected")
    value = build(root)
    if not args.check:
        old = json.loads(inventory.read_bytes())["files"] if inventory.is_file() else []
        prior_hashes = {entry["path"]: entry["sha256"] for entry in old}
        profiles = {entry["path"].split("/", 1)[0] for entry in value["files"]
                    if Path(entry["path"]).name in {"portrait.png", "zoom.png"}
                    and (args.compact or prior_hashes.get(entry["path"]) != entry["sha256"])}
        if profiles:
            print(json.dumps(compact(root, args.jobs, profiles)), flush=True)
            value = build(root)
    encoded = (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if args.check:
        if not inventory.is_file() or inventory.read_bytes() != encoded:
            raise SystemExit("Shared portrait inventory differs from authoritative source")
        print(json.dumps({"ok": True, "files": len(value["files"]), "root": str(root)}))
        return
    inventory.parent.mkdir(parents=True, exist_ok=True)
    temporary = inventory.with_name(inventory.name + ".new")
    temporary.write_bytes(encoded)
    os.replace(temporary, inventory)
    print(json.dumps({"ok": True, "files": len(value["files"]), "inventory": str(inventory)}))


if __name__ == "__main__":
    main()
