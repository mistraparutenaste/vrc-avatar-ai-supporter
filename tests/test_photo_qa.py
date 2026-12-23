"""Read-only discovery, exported assets, and the SNAP deployment boundary."""
import argparse
import importlib.util
import json
import shutil
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
import blender_model as model
import unity_snap as snap


class PhotoQualityTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 2022.3.22f1")
        self.scene = self.write("Assets/Scenes/試験.unity", "%YAML 1.1\n--- !u!1 &1\n")
        self.args = argparse.Namespace(command="capture", prepare=False, scene="Assets/Scenes/試験.unity",
                                       avatar="", pose=1, frame="face", width=320, height=320,
                                       yaw=0, background="transparent")

    def write(self, name, text):
        path = self.root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_text(text, encoding="utf-8")
        return path

    def inspect(self, *args, code=0):
        proc = subprocess.run([sys.executable, "-B", str(TOOLS / "unity_inspect.py"), *args],
                              cwd=self.root, capture_output=True, encoding="utf-8")
        self.assertEqual(proc.returncode, code, proc.stderr + proc.stdout)
        return json.loads(proc.stdout)

    def test_folder_groups_skip_cache_and_meta(self):
        self.write("Library/hidden.unity", "hidden")
        self.write("Assets/Models/Bow.fbx", "model")
        self.write("Assets/Models/Bow.fbx.meta", "meta")
        report = self.inspect("map", "--limit", "1")
        self.assertTrue(report["truncated"])
        self.assertEqual(report["directories"][0]["examples"], [self.args.scene])
        self.assertEqual(self.inspect("map", "--filter", "bow")["directories"][0]["counts"], {"model": 1})
        self.assertFalse((self.root / ".dsh").exists())

    def test_verify_missing_duplicate_and_unresolved(self):
        self.inspect("verify", self.args.scene, code=1)
        self.write(self.args.scene + ".meta", "guid: " + "a"*32)
        self.write(self.args.scene, "%YAML 1.1\n--- !u!1 &1\nGameObject:\n  ref: {fileID: 123, guid: " + "b"*32 + ", type: 3}\n")
        self.assertEqual(self.inspect("verify", self.args.scene)["warningCount"], 1)
        self.inspect("verify", "--strict", self.args.scene, code=1)
        self.write("Assets/B.fbx", "asset")
        self.write("Assets/B.fbx.meta", "guid: " + "b"*32)
        self.inspect("verify", "--strict", self.args.scene)
        self.write("Assets/C.fbx", "asset")
        self.write("Assets/C.fbx.meta", "guid: " + "b"*32)
        self.inspect("verify", self.args.scene, code=1)
        self.inspect("verify", "ProjectSettings/ProjectVersion.txt", code=1)

    def test_invalid_documents_local_and_wrapped_external_references(self):
        self.write(self.args.scene + ".meta", "guid: " + "a"*32)
        prefix = "%YAML 1.1\n--- !u!1 &1\nGameObject:\n  m_Component: "
        for text in ("%YAML 1.1", "%YAML 1.1\n--- !u!1 &1\n", prefix+"{fileID: 999}",
                     prefix+"{fileID: 0}\n--- !u!1 &1\nGameObject:\n  m_Name: Duplicate"):
            self.write(self.args.scene, text)
            self.inspect("verify", self.args.scene, code=1)
        self.write(self.args.scene, prefix+"{fileID: 4,\n    guid: "+"b"*32+",\n    type: 3}")
        self.inspect("verify", self.args.scene, "--strict", code=1)
        self.write(self.args.scene, prefix+"{fileID: -2}\n--- !u!4 &-2 stripped\nTransform:\n  m_GameObject: {fileID: 1}")
        self.inspect("verify", self.args.scene, "--strict")

    def test_named_build_directories_and_other_serialized_assets(self):
        item = "Assets/Build/Logs/Test.overrideController"
        self.write(item, "%YAML 1.1\n--- !u!221 &1\nAnimatorOverrideController:\n  m_Ref: {fileID: 1, guid: "+"e"*32+"}")
        self.write(item + ".meta", "guid: "+"a"*32)
        self.assertEqual(self.inspect("map", "--filter", "Build")["total"], 1)
        self.assertEqual(self.inspect("verify", item)["warningCount"], 1)
        self.inspect("verify", item, "--strict", code=1)

    def test_live_check_requires_explicit_setup_and_protects_custom_helper(self):
        self.write(self.args.scene, "%YAML 1.1\n--- !u!1 &1\nGameObject:\n  m_Name: Sample")
        self.write(self.args.scene + ".meta", "guid: "+"a"*32)
        plan = self.inspect("verify", self.args.scene, "--unity", code=1)
        self.assertEqual(plan["plannedPaths"], ["Assets/DSH/Editor/DshVerify.cs"])
        self.assertFalse((self.root / ".dsh").exists())
        helper = self.write(plan["plannedPaths"][0], "custom")
        self.inspect("verify", self.args.scene, "--unity", "--prepare", code=1)
        self.assertEqual(helper.read_text(), "custom")

    def test_qa_distinguishes_warnings_from_blockers(self):
        mesh = dict(mesh="Ribbon", triangles=8, openEdges=2, unweighted=1, uv=False)
        report = model.assess({"quality": [mesh]}, 8)
        self.assertTrue(report["ok"])
        self.assertEqual(len(report["warnings"]), 3)
        self.assertFalse(model.assess({"quality": [mesh]}, 7)["ok"])
        self.assertFalse(model.assess({"quality": [dict(mesh, degenerateFaces=1)]}, None)["ok"])
        self.assertFalse(model.assess({}, None)["ok"])

    @unittest.skipUnless(all(importlib.util.find_spec(m) for m in ("trimesh", "numpy", "manifold3d")),
                         "requires tools/requirements-dsh3d.txt")
    def test_reopen_mesh_rejects_corrupt_indices_and_digest(self):
        part = dict(color="#112233", xyz=[0,0,0,1,0,0,0,1,0], triangles=[0,1,2])
        path = self.write("Bow.dshmesh", json.dumps(dict(version=1, parts=[part])))
        args = argparse.Namespace(file=path, project="", max_triangles=1, sha256="")
        result = model.qa_file(args)
        self.assertTrue(result["ok"])
        args.sha256 = result["sha256"]
        part["triangles"][2] = 3
        self.write(path, json.dumps(dict(version=1, parts=[part])))
        with self.assertRaisesRegex(snap.WorkflowError, "digest"):
            model.qa_file(args)
        args.sha256 = ""
        with self.assertRaisesRegex(snap.WorkflowError, "array"):
            model.qa_file(args)

    def test_snap_preflight_and_open_editor_do_not_touch_assets(self):
        self.assertEqual(snap.run(self.root, self.args)["status"], "setup-required")
        self.assertFalse((self.root / ".dsh").exists())
        with patch.object(snap.subprocess, "run", return_value=subprocess.CompletedProcess([], 1)):
            with self.assertRaisesRegex(snap.WorkflowError, "Close Unity"):
                snap.install(self.root)
        self.assertFalse((self.root / "Assets/Mistral").exists())
        self.args.pose = max(snap.poses(snap.BUNDLE / snap.STUDIO)) + 1
        with self.assertRaises(snap.WorkflowError):
            snap.run(self.root, self.args)

    def test_snap_detects_relocated_guid_or_assembly(self):
        meta = (snap.BUNDLE / snap.STUDIO / "Editor/PhotoStudioWindow.cs.meta").read_text()
        self.write("Assets/Build/Old/Window.cs.meta", meta)
        with self.assertRaisesRegex(snap.WorkflowError, "GUID already exists"):
            snap.plan(self.root)
        self.write("Assets/Build/Old/Window.cs.meta", "guid: " + "c"*32)
        self.write("Packages/local/old.asmdef", '{"name":"Mistral.AvatarPhotoStudio.Editor"}')
        with self.assertRaisesRegex(snap.WorkflowError, "Existing SNAP assembly"):
            snap.plan(self.root)

    def test_pose_catalog_follows_numbering_and_rejects_gaps_and_duplicates(self):
        self.write("Poses/01_First.anim", "clip")
        self.write("Poses/03_Third.anim", "clip")
        with self.assertRaises(snap.WorkflowError):
            snap.poses(self.root)
        self.write("Poses/02_Second.anim", "clip")
        self.assertEqual(snap.poses(self.root)[3], "Third")
        self.write("Poses/02_Other.anim", "clip")
        with self.assertRaises(snap.WorkflowError):
            snap.poses(self.root)

    def test_snap_preserves_guids_and_refuses_conflicts(self):
        planned = snap.run(self.root, self.args)["plannedPaths"]
        self.assertIn("Assets/Mistral.meta", planned)
        self.assertIn("Assets/Mistral/AvatarPhotoStudio.meta", planned)
        with patch.object(snap.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)):
            snap.install(self.root)
        dest = self.root / "Assets" / snap.STUDIO
        actual = [p.relative_to(self.root).as_posix() for p in (self.root / "Assets").rglob("*")
                  if p.is_file() and p != self.scene]
        self.assertCountEqual(planned, actual)
        self.assertEqual(snap.plan(self.root), [])
        pose = Path("Poses/02_ピース.anim.meta")
        self.assertEqual((dest / pose).read_bytes(), (snap.BUNDLE / snap.STUDIO / pose).read_bytes())
        editor = self.write(dest / "Editor/PhotoStudioWindow.cs", "custom")
        with self.assertRaisesRegex(snap.WorkflowError, "No overwrite"):
            snap.plan(self.root)
        self.assertEqual(editor.read_text(), "custom")

    def test_existing_studio_only_needs_the_bridge(self):
        dest = self.root / "Assets" / snap.STUDIO
        shutil.copytree(snap.BUNDLE / snap.STUDIO, dest, ignore=shutil.ignore_patterns("DshSnap.cs*"))
        preset = self.write(dest / "Presets/Camera.json", "custom")
        bridge = dest / snap.BRIDGE
        self.assertEqual(snap.plan(self.root), [bridge, bridge.with_suffix(".cs.meta")])
        with patch.object(snap.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)):
            snap.install(self.root)
        self.assertEqual(snap.plan(self.root), [])
        self.assertEqual(preset.read_text(), "custom")

    def test_capture_requires_a_new_output_and_unchanged_scene(self):
        log = self.root / "snap.log"
        def fake(root, request, helpers, method, task, name, helper_class, graphics):
            self.assertTrue(graphics)
            self.assertEqual(request["frame"], "Face")
            return subprocess.CompletedProcess([], 0, "", ""), {"ok": True, "task": "Snap"}, log
        with patch.object(snap, "plan", return_value=[]), patch.object(snap.toggle, "run_task", fake):
            self.assertFalse(snap.run(self.root, self.args)["ok"])
            self.write("photo.png", "fake validated output")
            self.assertTrue(snap.run(self.root, self.args)["sceneUnchanged"])
            with patch.object(snap, "digest", side_effect=["old", "new"]):
                with self.assertRaisesRegex(snap.WorkflowError, "Scene changed"):
                    snap.run(self.root, self.args)
