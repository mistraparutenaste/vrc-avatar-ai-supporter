#!/usr/bin/env python3
"""Attach an existing prefab or model to an avatar: on a humanoid bone (MA Bone Proxy) or merged with the
avatar's armature (MA Setup Outfit), with an optional VRCFury menu toggle. The assets themselves are not changed."""

import argparse
import json
import math
import os
from pathlib import Path
import re
import sys

import unity_toggle as toggle
from unity_inspect import find_project
from unity_toggle import WorkflowError, digest, inside


ACCESSORIES = Path(toggle.ACCESSORIES)
NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")
HELPER = "DshAccessory"
HOLDER = "DSH Accessory "
MODES = ("auto", "bone", "armature")
ORIGINS = ("auto", "avatar", "bone")
ASSET_SUFFIXES = (".prefab", ".fbx", ".dshmesh")
# UnityEngine.HumanBodyBones, without LastBone.
BONES = (
    "Hips LeftUpperLeg RightUpperLeg LeftLowerLeg RightLowerLeg LeftFoot RightFoot Spine Chest Neck Head "
    "LeftShoulder RightShoulder LeftUpperArm RightUpperArm LeftLowerArm RightLowerArm LeftHand RightHand "
    "LeftToes RightToes LeftEye RightEye Jaw LeftThumbProximal LeftThumbIntermediate LeftThumbDistal "
    "LeftIndexProximal LeftIndexIntermediate LeftIndexDistal LeftMiddleProximal LeftMiddleIntermediate "
    "LeftMiddleDistal LeftRingProximal LeftRingIntermediate LeftRingDistal LeftLittleProximal "
    "LeftLittleIntermediate LeftLittleDistal RightThumbProximal RightThumbIntermediate RightThumbDistal "
    "RightIndexProximal RightIndexIntermediate RightIndexDistal RightMiddleProximal RightMiddleIntermediate "
    "RightMiddleDistal RightRingProximal RightRingIntermediate RightRingDistal RightLittleProximal "
    "RightLittleIntermediate RightLittleDistal UpperChest"
).split()


def recipe_dir(root, name):
    if not isinstance(name, str) or not NAME.match(name):
        raise WorkflowError("Use an accessory name of letters, digits, '_' or '-' (up to 64 characters).")
    return inside(root, (ACCESSORIES / name).as_posix())


def vector(recipe, key, limit, label):
    value = recipe.get(key, [0, 0, 0])
    if (not isinstance(value, list) or len(value) != 3 or
            not all(isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) and abs(v) <= limit
                    for v in value)):
        raise WorkflowError(f"'{key}' must be three numbers ({label}, each within ±{limit}).")
    return [float(v) for v in value]


def material_style(root, recipe, asset, mode, materials_from):
    """Scope automatic styling to untextured, generated models. Never restyle a purchased prefab."""
    mesh = asset.lower().endswith(".dshmesh")
    style = recipe.get("materialStyle", "auto" if mesh and not materials_from else "")
    if "materialStyle" not in recipe and not style:
        return ""
    if not isinstance(style, str) or not style or materials_from or mode == "armature":
        raise WorkflowError("Use materialStyle only on generated bone accessories and without materialsFrom.")
    if not mesh:
        folder = Path(asset).parent
        source = inside(root, (folder / "recipe.json").as_posix())
        if (folder.parent != Path(toggle.MODELS) or asset != f"{folder.as_posix()}/{folder.name}.fbx"
                or toggle.read_result(source).get("kind") != "make"):
            raise WorkflowError("materialStyle requires a .dshmesh or a DSH make FBX.")
    if style not in ("auto", "original"):
        if (not style.startswith("Assets/") or not style.lower().endswith(".mat") or "\\" in style
                or any(part in ("", ".", "..") for part in style.split("/"))
                or style.startswith(ACCESSORIES.as_posix() + "/") or not inside(root, style).is_file()):
            raise WorkflowError("materialStyle must be auto, original or an existing avatar .mat under Assets/.")
    return style


def load_recipe(root, name):
    """Read and check Assets/DSH/Accessories/<name>/recipe.json; returns the Unity request part and its path."""
    path = recipe_dir(root, name) / "recipe.json"
    try:
        recipe = json.loads(path.read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        raise WorkflowError(f"Write the recipe first: {path.relative_to(root).as_posix()}") from None
    except ValueError as error:
        raise WorkflowError(f"The recipe is not valid JSON: {error}") from None
    if not isinstance(recipe, dict) or recipe.get("name") != name:
        raise WorkflowError(f"The recipe must be an object whose name is {name}.")
    asset = recipe.get("asset")
    if (not isinstance(asset, str) or not asset.startswith("Assets/") or "\\" in asset or
            any(part in ("", ".", "..") for part in asset.split("/")) or
            not asset.lower().endswith(ASSET_SUFFIXES)):
        raise WorkflowError("'asset' must be a .prefab or .fbx or .dshmesh path under Assets/ (forward slashes).")
    if not inside(root, asset).is_file():
        raise WorkflowError(f"The asset does not exist: {asset}")
    if asset.startswith(ACCESSORIES.as_posix() + "/"):
        raise WorkflowError("Keep the attached asset outside Assets/DSH/Accessories (that folder is removed with the accessory).")
    mode = recipe.get("mode", "auto")
    if mode not in MODES:
        raise WorkflowError(f"'mode' must be one of {', '.join(MODES)}.")
    if mode == "armature" and asset.lower().endswith(".dshmesh"):
        raise WorkflowError("A .dshmesh is a rigid accessory. Use bone mode.")
    bone = recipe.get("bone", "Head")
    if bone not in BONES:
        raise WorkflowError(f"'bone' must be a humanoid bone name such as Head, Chest, LeftHand or Hips.")
    origin = recipe.get("origin", "auto")
    if origin not in ORIGINS:
        raise WorkflowError(f"'origin' must be one of {', '.join(ORIGINS)}.")
    scale = recipe.get("scale", 1)
    # "auto": size a generic hat or head item from the avatar's own head and seat it on top (bone Head only).
    fit_head = scale == "auto"
    if fit_head:
        if bone != "Head" or mode == "armature" or origin == "avatar":
            raise WorkflowError("'scale': 'auto' sizes items on the Head bone (mode bone, origin bone or auto).")
        scale = 1
    if isinstance(scale, bool) or not isinstance(scale, (int, float)) or not 0.01 <= scale <= 100:
        raise WorkflowError("'scale' must be a number from 0.01 to 100, or \"auto\" for an item on the head.")
    menu = recipe.get("menu", "")
    if not isinstance(menu, str) or len(menu) > 200 or (menu and any(not part.strip() for part in menu.split("/"))):
        raise WorkflowError("'menu' must be empty (always shown) or a menu path such as 'Accessory/Hat'.")
    hide = recipe.get("hide", [])
    if (not isinstance(hide, list) or len(hide) > 50 or
            not all(isinstance(path, str) and path.strip() and not path.startswith("/") for path in hide)):
        raise WorkflowError("'hide' must be a list of object paths under the avatar (for example 'Hair').")
    materials_from = recipe.get("materialsFrom", "")
    if materials_from:
        if (not isinstance(materials_from, str) or not materials_from.startswith("Assets/") or "\\" in materials_from or
                not materials_from.lower().endswith(ASSET_SUFFIXES) or not inside(root, materials_from).is_file()):
            raise WorkflowError("'materialsFrom' must be an existing .prefab or .fbx or .dshmesh under Assets/.")
    follow, drop_menu = "proxy", ""
    hold, world = recipe.get("hold", False), recipe.get("world", False)
    if hold not in (False, None):
        if hold is True:
            hold = {}
        if not isinstance(hold, dict) or set(hold) - {"drop"}:
            raise WorkflowError("'hold' must be true, or {\"drop\": \"menu path\"} to add a toggle that leaves it in place.")
        drop_menu = hold.get("drop", "")
        if (not isinstance(drop_menu, str) or len(drop_menu) > 200 or
                (drop_menu and any(not part.strip() for part in drop_menu.split("/")))):
            raise WorkflowError("'drop' must be a menu path such as 'Props/Put down'.")
        if drop_menu and drop_menu == menu:
            raise WorkflowError("'drop' needs a different menu path from 'menu'.")
        follow = "constraint"
    if world not in (False, None):
        if world is not True or follow != "proxy":
            raise WorkflowError("'world' must be true, and cannot be used with 'hold'.")
        follow = "world"
    if follow != "proxy" and (mode == "armature" or fit_head):
        raise WorkflowError("'hold' and 'world' work for items attached to a bone (mode 'bone' or 'auto' for a rigid item).")
    default_on = recipe.get("defaultOn", True)
    if not isinstance(default_on, bool):
        raise WorkflowError("'defaultOn' must be true or false.")
    phys_bones = physbone_specs(recipe.get("physBones", []))
    request = {"name": name, "asset": asset, "mode": mode, "bone": bone, "origin": origin,
               "position": vector(recipe, "position", 2, "metres from the bone"),
               "rotation": vector(recipe, "rotation", 360, "degrees"),
               "scale": float(scale), "fitHead": fit_head, "menu": menu, "hide": hide, "materialsFrom": materials_from,
               "defaultOn": default_on, "follow": follow, "dropMenu": drop_menu, "physBones": phys_bones,
               "folder": (ACCESSORIES / name).as_posix()}
    style = material_style(root, recipe, asset, mode, materials_from)
    if style:
        request["materialStyle"] = style
    return request, path


def physbone_specs(value):
    """PhysBones to add on the accessory's own bones (the sway roots of a model made with vrc-blender-model)."""
    from unity_physbone import PRESETS, text_value  # unity_physbone imports this module
    if not isinstance(value, list) or len(value) > 16 or not all(isinstance(item, dict) for item in value):
        raise WorkflowError("'physBones' must be a list of up to 16 {\"root\": bone name, \"preset\": ...}.")
    specs, roots = [], set()
    for item in value:
        root = item.get("root")
        if not isinstance(root, str) or not 0 < len(root) <= 128 or "/" in root or root in roots:
            raise WorkflowError("Each physBones entry needs a different 'root': the bone name from the build "
                                "result's sway list (such as Tail_R_Sway).")
        roots.add(root)
        preset = item.get("preset", "soft")
        if preset not in PRESETS:
            raise WorkflowError(f"'preset' must be one of {', '.join(PRESETS)}.")
        values = item.get("values", {})
        if not isinstance(values, dict):
            raise WorkflowError("'values' must be an object such as {\"gravity\": 0.1}.")
        merged = dict(PRESETS[preset], **values)
        specs.append({"root": root, "values": [{"field": f, "value": text_value(f, v)} for f, v in merged.items()]})
    return specs


def fingerprint(root, recipe, path):
    files = [[path.name, digest(path)], [recipe["asset"], digest(inside(root, recipe["asset"]))]]
    if recipe["materialsFrom"]:
        files.append([recipe["materialsFrom"], digest(inside(root, recipe["materialsFrom"]))])
    style = recipe.get("materialStyle", "")
    if style:
        for material in sorted(path.parent.glob("DSHStyle_*.mat")):
            files.append([material.name, digest(inside(root, material))])
    if style.startswith("Assets/"):
        files.append([style, digest(inside(root, style))])
    return files


MATERIAL_REF = re.compile(rb"\{fileID: 2100000, guid: ([0-9a-f]{32}), type: 2\}")
META_GUID = re.compile(rb"^guid: ([0-9a-f]{32})", re.M)


def missing_materials(root, prefab):
    """Material GUIDs a prefab refers to that no .meta file in the project provides (a text search)."""
    if not prefab.lower().endswith(".prefab"):
        return []
    wanted = set(MATERIAL_REF.findall(inside(root, prefab).read_bytes()))
    for folder in ("Assets", "Packages", "Library/PackageCache"):
        base = root / folder
        if not wanted or not base.is_dir():
            continue
        for meta in base.rglob("*.mat.meta"):
            try:
                found = META_GUID.search(meta.read_bytes()[:400])
            except OSError:
                continue
            if found:
                wanted.discard(found.group(1))
            if not wanted:
                break
    return sorted(guid.decode("ascii") for guid in wanted)


def scenes_with_holder(root, name):
    """Saved scenes whose YAML names this accessory's object (a text search; Unity is not needed)."""
    needle = f"m_Name: {HOLDER}{name}\n".encode("utf-8")
    found = []
    for scene in sorted((root / "Assets").rglob("*.unity")):
        try:
            if needle in scene.read_bytes().replace(b"\r\n", b"\n"):
                found.append(scene.relative_to(root).as_posix())
        except OSError:
            continue
    return found


def list_accessories(root):
    folder = inside(root, ACCESSORIES.as_posix())
    items = []
    for path in sorted(p for p in folder.glob("*") if p.is_dir()) if folder.is_dir() else []:
        entry = {"accessory": path.name}
        try:
            recipe, _ = load_recipe(root, path.name)
            entry.update(asset=recipe["asset"], mode=recipe["mode"], menu=recipe["menu"])
            if recipe["mode"] != "armature":
                entry["bone"] = recipe["bone"]
        except WorkflowError as error:
            entry["recipeError"] = str(error)
        entry["scenes"] = scenes_with_holder(root, path.name)
        items.append(entry)
    return {"ok": True, "accessoryCount": len(items), "accessories": items[:100]}


def candidates(root, args):
    return toggle.read_only_task(root, args, {"filter": args.filter}, "Candidates", "AccessoryCandidates",
                                 "accessory-candidates", HELPER)


def capture(root, args):
    recipe, _ = load_recipe(root, args.recipe)
    if args.build:
        reason = toggle.prepare_sdk_outputs(root)
        if reason:
            raise WorkflowError(reason + " Capture without --build, or keep build outputs out of Git first.")
    request = {"recipe": recipe, "views": args.views, "size": args.size, "build": args.build}
    return toggle.read_only_task(root, args, request, "Capture", "AccessoryCapture", "accessory-capture", HELPER,
                                 graphics=True)


def plan(root, args):
    recipe, path = load_recipe(root, args.recipe)
    scene, scene_path = toggle.scene_asset(root, args.scene)
    request = dict(recipe, scene=scene_path, avatar=args.avatar, avatarId=args.avatar_id)
    if args.verify_sdk:
        request["verifySdk"] = True
    planned = [scene_path]
    if recipe.get("materialStyle") not in (None, "original"):
        planned.append(f"{recipe['folder']}/DSHStyle_*.mat (when a compatible avatar material is found)")
    if recipe["hide"] and recipe["menu"]:
        planned.append(f"{recipe['folder']}/{recipe['name']}_hide.anim")
    if recipe["dropMenu"]:
        planned.append(f"{recipe['folder']}/{recipe['name']}_drop.anim")
    output, helpers = toggle.scene_plan(root, request, scene, planned, fingerprint(root, recipe, path))
    output["alreadyInScene"] = scene_path in scenes_with_holder(root, recipe["name"])
    output["parameterBudget"] = toggle.parameter_budget(
        root, scene_path, args.avatar,
        0 if output["alreadyInScene"] else (1 if recipe["menu"] else 0) + (1 if recipe["dropMenu"] else 0))
    if recipe["materialsFrom"]:
        missing = missing_materials(root, recipe["materialsFrom"])
        if missing:
            # Booth outfits often ship materials and textures in a separate shared package of the same product.
            output["missingMaterials"] = {
                "count": len(missing), "guids": missing[:10],
                "next": "The materialsFrom prefab refers to materials that are not in the project. If the outfit "
                        "came as several packages (a per-avatar one and a shared or material one), import the shared "
                        "one too. Missing slots on meshes the fit left out (such as excluded pants) do not matter."}
    return output, helpers


def apply(root, args):
    return toggle.run_approved(root, args, lambda: plan(root, args), "Apply", "AccessoryApply", "accessory-apply",
                               HELPER, args.verify_sdk)


def remove_plan(root, args):
    folder = recipe_dir(root, args.recipe)
    scene, scene_path = toggle.scene_asset(root, args.scene)
    exists = folder.is_dir()
    in_scene = scene_path in scenes_with_holder(root, args.recipe)
    if not exists and not in_scene:
        raise WorkflowError(f"No accessory named {args.recipe} exists in this project or scene.")
    request = {"scene": scene_path, "avatar": args.avatar, "avatarId": args.avatar_id, "name": args.recipe,
               "folder": folder.relative_to(root).as_posix(), "keepFiles": bool(args.keep_files), "remove": True}
    if exists:
        # Without a menu the hidden objects were turned off in the scene; removing turns them back on.
        try:
            recipe, _ = load_recipe(root, args.recipe)
            if not recipe["menu"]:
                request["hide"] = recipe["hide"]
        except WorkflowError:
            pass
    files = sorted(item.relative_to(root).as_posix() for item in folder.rglob("*") if item.is_file()) if exists else []
    planned = [scene_path] if in_scene else []
    if exists and not args.keep_files:
        planned.append(request["folder"] + "/ (the recipe, deleted with its .meta files)")
    output, helpers = toggle.scene_plan(root, request, scene, planned, [[p, digest(root / p)] for p in files])
    output.update(inScene=in_scene, deletesFiles=exists and not args.keep_files,
                  note="The attached prefab or model itself is kept.")
    if exists and not args.keep_files and any(folder.glob("DSHStyle_*.mat")):
        from unity_texture import outside_references
        references = outside_references(root, folder, scene_path)
        if references:
            output.update(ok=False, otherReferences=references,
                          error="Other assets use these accessory materials. Remove with --keep-files.")
    return output, helpers


def remove(root, args):
    if not args.approved_preview:
        output, _ = remove_plan(root, args)
        return output
    return toggle.run_approved(root, args, lambda: remove_plan(root, args), "Remove", "AccessoryRemove",
                               "accessory-remove", HELPER)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    listing = commands.add_parser("list", help="Accessory recipes and the scenes that hold them (no Unity)")
    listing.add_argument("--project", default=os.getcwd())
    for name in ("candidates", "capture", "preview", "apply", "remove"):
        action = commands.add_parser(name)
        action.add_argument("--project", default=os.getcwd())
        action.add_argument("--scene", required=True)
        action.add_argument("--avatar", required=name in ("preview", "apply", "remove"), default="")
        action.add_argument("--avatar-id", default="")
        if name in ("candidates", "capture"):
            action.add_argument("--prepare", action="store_true")
        if name == "candidates":
            action.add_argument("--filter", default="")
        else:
            action.add_argument("--recipe", required=True)
        if name == "capture":
            action.add_argument("--views", default="front,left,face")
            action.add_argument("--size", type=int, default=512)
            action.add_argument("--no-build", dest="build", action="store_false",
                                help="Render the scene copy directly instead of an SDK-built copy")
        if name in ("preview", "apply"):
            action.add_argument("--verify-sdk", action="store_true")
        if name == "apply":
            action.add_argument("--approved-preview", required=True)
        if name == "remove":
            action.add_argument("--approved-preview", default="",
                                help="Without this, remove only previews what it would change")
            action.add_argument("--keep-files", action="store_true")
    args = parser.parse_args()
    try:
        if not Path(args.project).is_dir():
            raise WorkflowError(f"Project directory does not exist: {args.project}")
        root = find_project(args.project)
        if args.command == "list":
            output = list_accessories(root)
        elif args.command == "candidates":
            output = candidates(root, args)
        elif args.command == "capture":
            if not 64 <= args.size <= 2048:
                raise WorkflowError("--size must be from 64 to 2048.")
            output = capture(root, args)
        elif args.command == "preview":
            output, _ = plan(root, args)
        elif args.command == "apply":
            output = apply(root, args)
        else:
            output = remove(root, args)
    except (WorkflowError, OSError, ValueError, SystemExit) as error:
        output = {"ok": False, "error": str(error)}
    print(json.dumps(toggle.bounded_output(output), ensure_ascii=False, separators=(",", ":")))
    return 0 if output["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
