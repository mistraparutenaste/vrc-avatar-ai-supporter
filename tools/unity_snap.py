#!/usr/bin/env python3
"""Install the bundled SNAP GUI or photograph one active Humanoid in a saved scene."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

import unity_toggle as toggle
from unity_toggle import WorkflowError, inside, digest, workflow_lock
from unity_inspect import GUID_RE, find_project, iter_assets, read_text

BUNDLE = toggle.TEMPLATES / "SNAP"
STUDIO = Path("Mistral/AvatarPhotoStudio")
BRIDGE = Path("Editor/DshSnap.cs")
FRAMES = {"full": "FullBody", "upper": "UpperBody", "face": "Face"}
# Checked in Unity 2022.3.22f1. Only reuse a known build, never trust a version string alone.
SNAP_011 = "37976abd555bdcadd0df500edc85d07eecf332731b697351c7f0cd51fd62e2a7"


def checked(root, rel):
    if inside(root, rel) != root / rel:
        raise WorkflowError(f"Redirected destination: {rel}")
    return root / rel


def studio_digest(folder):
    """Include the editor, poses and their GUIDs. Presets and DSH's own bridge are separate."""
    h = hashlib.sha256()
    for name in ("Editor", "Poses"):
        base = folder / name
        for item in sorted(base.rglob("*"), key=lambda p: p.relative_to(folder).as_posix()):
            rel = item.relative_to(folder)
            if rel in (BRIDGE, BRIDGE.with_suffix(".cs.meta")) or not item.is_file():
                continue
            checked(folder, rel)
            h.update(rel.as_posix().encode())
            h.update(hashlib.sha256(item.read_bytes().replace(b"\r\n", b"\n")).digest())
    return h.hexdigest()


def poses(folder):
    entries = {}
    for clip in sorted((folder / "Poses").rglob("*.anim")):
        match = re.fullmatch(r"([0-9]+)_(.+)", clip.stem)
        if not match or len(match[1]) > 6:
            raise WorkflowError(f"Invalid SNAP pose filename: {clip.name}")
        number = int(match[1])
        if not number or match[1] != f"{number:02d}" or number in entries:
            raise WorkflowError(f"Invalid or duplicate SNAP pose number: {clip.name}")
        entries[number] = match[2]
    if not entries or max(entries) != len(entries):
        raise WorkflowError("Missing SNAP poses. Number the clips consecutively from 01.")
    return entries


def check_collisions(root, dest, files):
    """Compare only incoming GUIDs, so the original Mistral parent GUID can be retained."""
    incoming = set()
    for target in files:
        if target.suffix != ".meta":
            continue
        meta = BUNDLE / target.relative_to(root / "Assets")
        match = GUID_RE.search(read_text(meta, 4096))
        if not match or match[1] in incoming:
            raise WorkflowError(f"Invalid or duplicate SNAP GUID: {meta.name}")
        incoming.add(match[1])
    if not incoming:
        return
    for item in iter_assets(root):
        if item.suffix.lower() == ".meta":
            guid = GUID_RE.search(read_text(item, 4096))
            if guid and guid[1] in incoming:
                raise WorkflowError(f"SNAP GUID already exists at {item.relative_to(root)}. No files installed.")
        elif item.suffix.lower() == ".asmdef" and not item.is_relative_to(dest):
            if toggle.read_result(item).get("name") == "Mistral.AvatarPhotoStudio.Editor":
                raise WorkflowError(f"Existing SNAP assembly at {item.relative_to(root)}. No files installed.")


def plan(root):
    dest = checked(root, Path("Assets") / STUDIO)
    source = BUNDLE / STUDIO
    if not (source / BRIDGE).is_file() or not (source / "Editor/PhotoStudioWindow.cs").is_file():
        raise WorkflowError("Incomplete SNAP bundle.")
    poses(source)
    if not dest.exists():
        if dest.with_suffix(".meta").exists():
            raise WorkflowError("Found an orphaned SNAP folder .meta. Check the previous installation.")
        pending = [dest.with_suffix(".meta")]
        parent_meta = dest.parent.with_suffix(".meta")
        if not parent_meta.exists():
            pending.append(parent_meta)
        pending.extend(dest / p.relative_to(source) for p in sorted(source.rglob("*")) if p.is_file())
        check_collisions(root, dest, pending)
        return pending
    if studio_digest(dest) not in (SNAP_011, studio_digest(source)):
        raise WorkflowError(f"Unrecognized or modified SNAP installation. No overwrite: {dest}")
    bridge = checked(root, (dest / BRIDGE).relative_to(root))
    pending = []
    for item in (bridge, bridge.with_suffix(".cs.meta")):
        checked(root, item.relative_to(root))
        if not item.exists():
            pending.append(item)
        elif item.read_bytes().replace(b"\r\n", b"\n") != (source / "Editor" / item.name).read_bytes().replace(b"\r\n", b"\n"):
            raise WorkflowError(f"Modified SNAP bridge: {item}")
    check_collisions(root, dest, pending)
    return pending


def install(root, expected=None):
    with workflow_lock(checked(root, Path(".dsh/runs/unity.lock"))):
        check = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
            "$ErrorActionPreference='Stop'; . (Join-Path $env:DSH_TOOLS 'unity-environment.ps1'); "
            "if ((Get-DshUnityLock $env:DSH_PROJECT) -ne 'clear') {exit 1}"],
            env=dict(os.environ, DSH_TOOLS=str(toggle.TOOLS), DSH_PROJECT=str(root)), check=False)
        if check.returncode:
            raise WorkflowError("Close Unity for this project before installing SNAP.")
        dest = root / "Assets" / STUDIO
        pending = plan(root)
        if expected is not None and pending != expected:
            raise WorkflowError("SNAP installation plan changed. Review the new paths.")
        created = []
        try:
            with tempfile.TemporaryDirectory(dir=root / ".dsh") as staging:
                fresh = not dest.exists()
                if fresh:
                    tree = shutil.copytree(BUNDLE / STUDIO, Path(staging) / dest.name)
                    dest.parent.mkdir(exist_ok=True)
                for item in pending:
                    if fresh and item.is_relative_to(dest):
                        continue
                    with item.open("xb") as f:
                        created.append(item)
                        f.write((BUNDLE / item.relative_to(root / "Assets")).read_bytes())
                if fresh:
                    tree.rename(dest)
                created.clear()
        finally:
            for item in created:
                item.unlink(missing_ok=True)


def run(root, args):
    if not (root / "Assets").is_dir():
        raise WorkflowError("Missing Assets directory.")
    dest = root / "Assets" / STUDIO
    catalog = poses(dest if dest.is_dir() else BUNDLE / STUDIO)
    if args.command == "poses":
        return {"ok": True, "poses": catalog}
    if args.command == "capture":
        scene, path = toggle.scene_asset(root, args.scene)
        if not (64 <= args.width <= 4096 and 64 <= args.height <= 4096 and -360 <= args.yaw <= 360
                and (args.pose == 0 or args.pose in catalog) and re.fullmatch(r"transparent|#[0-9a-fA-F]{6}", args.background)):
            raise WorkflowError(f"Use 64–4096 px, yaw ±360, pose 0–{max(catalog)} and transparent or #RRGGBB.")
    pending = plan(root)
    if pending:
        if not args.prepare:
            return {"ok": False, "status": "setup-required",
                    "plannedPaths": [p.relative_to(root).as_posix() for p in pending]}
        install(root, pending)
    if args.command == "install":
        return {"ok": True, "menu": "Tools/SNAP/Avatar Photo Studio"}
    request = dict(scene=path, avatar=args.avatar, frame=FRAMES[args.frame], background=args.background,
                   width=args.width, height=args.height, yaw=args.yaw, pose=args.pose)
    with workflow_lock(inside(root, ".dsh/outfit.lock")):
        before = digest(scene)
        proc, result, log = toggle.run_task(root, request, [], "Capture", "Snap", "snap", "DshSnap", graphics=True)
        image = log.parent / "photo.png"
        if not scene.is_file() or digest(scene) != before:
            raise WorkflowError("Scene changed during capture. Review it before continuing.")
        if (proc.returncode or result.get("ok") is not True or result.get("task") != "Snap"
                or not image.is_file() or image.stat().st_size == 0):
            return {"ok": False, "error": result.get("error") or toggle.run_error(proc), "log": str(log)}
        return dict(result, image=str(image), log=str(log), sceneUnchanged=True)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    capture = commands.add_parser("capture")
    commands.add_parser("poses").add_argument("--project", help="Read installed poses instead of the bundle")
    for cmd in (commands.add_parser("install"), capture):
        cmd.add_argument("--project", default=os.getcwd())
        cmd.add_argument("--prepare", action="store_true", help="Install SNAP and the AI bridge if missing")
    capture.add_argument("--scene", required=True)
    capture.add_argument("--avatar", default="")
    capture.add_argument("--pose", type=int, default=1, help="See the poses command. 0 keeps the current pose.")
    capture.add_argument("--frame", choices=FRAMES, default="full")
    capture.add_argument("--width", type=int, default=1080)
    capture.add_argument("--height", type=int, default=1440)
    capture.add_argument("--yaw", type=float, default=0)
    capture.add_argument("--background", default="#D1D6E0")
    args = parser.parse_args()
    try:
        if args.command == "poses" and not args.project:
            output = {"ok": True, "poses": poses(BUNDLE / STUDIO)}
        else:
            output = run(find_project(args.project), args)
    except (WorkflowError, OSError, ValueError, SystemExit) as exc:
        output = {"ok": False, "error": str(exc)}
    print(json.dumps(output, ensure_ascii=False))
    return 0 if output["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
