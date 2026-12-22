import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
AVAILABLE = all(importlib.util.find_spec(m) for m in ("numpy", "trimesh", "manifold3d"))
if AVAILABLE:
    import dsh3d as d
    from dsh3d_horns import horns


@unittest.skipUnless(AVAILABLE, "install tools/requirements-dsh3d.txt")
class ModelingTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="DSH modeling ")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        (self.root / "Assets").mkdir()
        (self.root / "ProjectSettings").mkdir()
        (self.root / "ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.22f1\n")

    def test_sweep_and_mirror(self):
        for radius in (0.01, lambda t: .02 * (1-t)):
            tube = d.sweep([[.1, 0, 0], [.1, .1, 0]], radius, 8)
            pair = d.mirror_pair(tube)
            self.assertTrue(tube.is_volume and pair.is_volume)
            self.assertAlmostEqual(pair.volume, tube.volume * 2)
            self.assertAlmostEqual(pair.bounds[0, 0], -pair.bounds[1, 0])
            self.assertGreater(tube.bounds[0, 0], 0)

    def test_boolean_and_preview(self):
        parts = horns()
        self.assertTrue(all(m.is_volume for m, _ in parts))
        self.assertEqual(parts[1][0].euler_number, 0)  # two through-holes
        path = self.root / "inspect.html"
        result = d.export(parts, "Horn", preview=path)
        self.assertIn("Z2xURg", path.read_text(encoding="utf-8"))  # embedded GLB
        self.assertEqual(result["materials"], 2)
        self.assertFalse(list((self.root / "Assets").iterdir()))
        with self.assertRaises(FileExistsError):
            d.export(parts, "Horn", preview=path)

    def test_reject_invalid_geometry_and_paths(self):
        for path in ([[0, 0, 0]] * 2, [[0, 0, 0], [0, 1, 0], [0, 0, 0]]):
            with self.assertRaises(ValueError):
                d.sweep(path, .02)
        mesh = d.tm.creation.box()
        for name, color in (("../escape", "#FFFFFF"), ("Hat", "bad")):
            with self.assertRaises(ValueError):
                d.export([(mesh, color)], name, project=self.root)
        mesh.vertices[0, 0] = float("nan")
        with self.assertRaises(ValueError):
            d.export([(mesh, "#FFFFFF")], "Bad", project=self.root)
        self.assertFalse(list((self.root / "Assets").iterdir()))

    def test_publish_and_protect_user_edits(self):
        parts = horns()
        exported = d.export(parts, "Horn", project=self.root)
        model = self.root / exported["asset"]
        self.assertEqual(d.digest(model), exported["sha256"])
        data = json.loads(model.read_bytes())
        self.assertEqual(sum(len(p["triangles"]) for p in data["parts"]), exported["triangles"] * 3)
        self.assertEqual(d.export(parts, "Horn", project=self.root), exported)
        changed = d.export(horns(.14), "Horn", project=self.root, replace=exported["sha256"])
        self.assertNotEqual(changed["sha256"], exported["sha256"])
        model.write_bytes(b"edited")
        with self.assertRaises(d.WorkflowError):
            d.export(parts, "Horn", project=self.root, replace=changed["sha256"])
        self.assertEqual(model.read_bytes(), b"edited")

    @unittest.skipUnless(os.getenv("DSH_TEST_UNITY"), "set DSH_TEST_UNITY to Unity.exe for live import")
    def test_unity_import(self):
        editor = self.root / "Assets/Editor"
        editor.mkdir()
        (self.root / "Packages").mkdir()
        (self.root / "Packages/manifest.json").write_text('{"dependencies":{}}')
        shutil.copy(TOOLS.parent / "templates/Editor/DshMeshImporter.cs", editor)
        result = d.export(horns(), "Horn", project=self.root)
        (editor / "Check.cs").write_text("""
using UnityEngine;
using UnityEditor;
public static class Check {
    public static void Run() {
        var path = "Assets/DSH/Models/Horn.dshmesh";
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        var mesh = instance.GetComponent<MeshFilter>().sharedMesh;
        var materials = instance.GetComponent<MeshRenderer>().sharedMaterials;
        if (materials.Length != 2 || mesh.subMeshCount != 2 ||
            mesh.normals.Length != mesh.vertexCount || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance) != path)
            throw new System.Exception("Invalid material, normal or prefab import");
        Debug.Log("DSH verified " + mesh.vertexCount + " vertices " + mesh.triangles.Length / 3 + " triangles");
    }
}
""", encoding="utf-8")
        log = self.root / "editor.log"
        run = subprocess.run([os.environ["DSH_TEST_UNITY"], "-batchmode", "-nographics", "-quit",
                              "-projectPath", str(self.root), "-executeMethod", "Check.Run", "-logFile", str(log)],
                             timeout=180, check=False)
        text = log.read_text(encoding="utf-8", errors="replace")
        self.assertEqual(run.returncode, 0, text[-2400:])
        self.assertIn(f"DSH verified {result['vertices']} vertices {result['triangles']} triangles", text)
