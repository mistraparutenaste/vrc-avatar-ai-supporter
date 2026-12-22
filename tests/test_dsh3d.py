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

    def _recipe(self, **extra):
        path = self.root / "Assets/DSH/Models/Horn/recipe.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        value = dict(kind="make", name="Horn", parts=[dict(shape="sphere")])
        path.write_text(json.dumps(dict(value, **extra)), encoding="utf-8")
        return path

    def _model(self, *args, ok=True):
        env = dict(os.environ, DSH_BLENDER=str(self.root / "NO_BLENDER"))
        cmd = [sys.executable, "-B", str(TOOLS / "blender_model.py"), *args]
        run = subprocess.run(cmd, cwd=self.root, env=env, capture_output=True, encoding="utf-8")
        self.assertEqual(run.returncode, 0 if ok else 1, run.stdout + run.stderr)
        return json.loads(run.stdout)

    def test_recipe_status_and_manual_edits(self):
        self._recipe()
        args = ("build", "--model", "Horn", "--backend", "dsh3d")
        first = self._model(*args)
        self.assertTrue(Path(first["preview"]).is_file())
        self.assertEqual(first["asset"], "Assets/DSH/Models/Horn.dshmesh")
        def status():
            return self._model("list")["models"][0]
        self.assertEqual(status()["dshmesh"], "current")
        self.assertEqual(status()["fbx"], "missing")
        self._recipe(parts=[dict(shape="cube")])
        self.assertEqual(status()["dshmesh"], "stale")
        self.assertNotIn("preview", self._model(*args, "--no-preview"))
        model = self.root / first["asset"]
        model.write_bytes(b"manual")
        self.assertEqual(status()["dshmesh"], "edited")
        self.assertIn("edited", self._model(*args, ok=False)["error"])
        self.assertEqual(model.read_bytes(), b"manual")
        model.unlink()
        self.assertEqual(status()["dshmesh"], "missing")

    def test_recipe_keeps_python_model_and_rejects_blender_features(self):
        args = ("build", "--model", "Horn", "--backend", "dsh3d")
        direct = d.export(horns(), "Horn", project=self.root)
        self.assertEqual(self._model("list")["models"][0]["asset"], direct["asset"])
        self._recipe()
        self.assertIn("standalone", self._model(*args, ok=False)["error"])
        model = self.root / direct["asset"]
        self.assertEqual(d.digest(model), direct["sha256"])
        model.unlink()
        self._recipe(parts=[dict(shape="tube", points=[[0,0,0], [0,.1,0]], sway=True)])
        self.assertIn("--backend blender", self._model(*args, ok=False)["error"])
        self.assertFalse(model.exists())

    def test_static_make_shapes(self):
        import blender_model as b
        from dsh3d_recipe import build_parts
        definitions = [dict(shape=name) for name in ("cube", "sphere", "cylinder", "cone", "torus")]
        definitions += [dict(shape="extrude", outline=shape) for shape in
                        ("star", "heart", "circle", "diamond", [[0,0], [.1,0], [.1,.1]])]
        definitions += [dict(shape="lathe", profile=[[.02,0], [.03,.02], [0,.04]]),
                        dict(shape="tube", points=[[0,0,0], [.02,.08,0], [0,.12,0]], taper=0),
                        dict(shape="tube", section="flat", closed=True,
                             points=[[0,0,0], [.1,0,0], [.1,.1,0], [0,.1,0]])]
        for p in definitions:
            with self.subTest(part=p):
                req = b.make_request(self.root, dict(parts=[dict(p, smooth=True)]))
                parts = build_parts(dict(req, kind="make"))
                self.assertTrue(parts[0][0].is_volume)
                self.assertGreater(d._encode(parts)[1]["triangles"], 0)
        cube = dict(shape="cube", size=[.01,.02,.03], position=[.1,0,0], rotation=[0,0,90], mirror=True)
        request = b.make_request(self.root, dict(parts=[cube, dict(shape="sphere", color="#FFFFFF")]))
        parts = build_parts(dict(request, kind="make"))
        self.assertEqual(len(parts), 1)
        d.np.testing.assert_allclose(parts[0][0].bounds[:,0], [-.11, .11])

    @unittest.skipUnless(os.getenv("DSH_TEST_UNITY") and os.getenv("DSH_TEST_LILTOON"),
                         "set DSH_TEST_UNITY and DSH_TEST_LILTOON for the live shader test")
    def test_liltoon_style(self):
        # Only the installed shader package is copied into this disposable project.
        # No avatar assets are needed or opened.
        package = self.root / "Packages/jp.lilxyzw.liltoon"
        shutil.copytree(os.environ["DSH_TEST_LILTOON"], package)
        modules = ["animation", "audio", "imageconversion", "jsonserialize", "physics", "particlesystem",
                   "unitywebrequest", "unitywebrequesttexture", "ui", "imgui", "assetbundle", "cloth"]
        deps = {"com.unity.modules." + name: "1.0.0" for name in modules}
        (self.root / "Packages/manifest.json").write_text(json.dumps({"dependencies": deps}))
        editor = self.root / "Assets/Editor"
        shutil.copytree(TOOLS.parent / "templates/Editor", editor)
        shutil.copy(TOOLS.parent / "tests/fixtures/CheckStyle.cs", editor)
        (self.root / "Assets/DSH/Accessories/Bow").mkdir(parents=True)
        folder = self.root / "Assets/DSH/Models/HeartBow"
        folder.mkdir(parents=True)
        shutil.copy(TOOLS.parent / "skills/vrc-model/assets/HeartBow.json", folder / "recipe.json")
        self._model("build", "--model", "HeartBow", "--backend", "dsh3d", "--no-preview")
        log = self.root / "editor.log"
        run = subprocess.run([os.environ["DSH_TEST_UNITY"], "-batchmode", "-quit",
                              "-projectPath", str(self.root), "-executeMethod", "CheckStyle.Run", "-logFile", str(log)],
                             timeout=300, check=False)
        text = log.read_text(encoding="utf-8", errors="replace")
        errors = [line for line in text.splitlines() if "error CS" in line or "Exception" in line]
        self.assertEqual(run.returncode, 0, "\n".join(errors[:12]) + text[-2400:])
        self.assertIn("DSH verified material matching", text, text[-2400:])

    @unittest.skipUnless(os.getenv("DSH_TEST_UNITY"), "set DSH_TEST_UNITY to Unity.exe for live import")
    def test_unity_import(self):
        editor = self.root / "Assets/Editor"
        editor.mkdir()
        (self.root / "Packages").mkdir()
        (self.root / "Packages/manifest.json").write_text('{"dependencies":{}}')
        shutil.copy(TOOLS.parent / "templates/Editor/DshMeshImporter.cs", editor)
        horn = d.export(horns(), "Horn", project=self.root)
        folder = self.root / "Assets/DSH/Models/HeartBow"
        folder.mkdir()
        shutil.copy(TOOLS.parent / "skills/vrc-model/assets/HeartBow.json", folder / "recipe.json")
        bow = self._model("build", "--model", "HeartBow", "--backend", "dsh3d", "--no-preview")
        self.assertEqual(bow["materials"], 3)
        (editor / "Check.cs").write_text("""
using UnityEngine;
using UnityEditor;
public static class Check {
    public static void Run() {
        Verify("Horn", 2);
        Verify("HeartBow", 3);
    }

    static void Verify(string name, int expectedMaterials) {
        var path = "Assets/DSH/Models/" + name + ".dshmesh";
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        var mesh = instance.GetComponent<MeshFilter>().sharedMesh;
        var materials = instance.GetComponent<MeshRenderer>().sharedMaterials;
        if (materials.Length != expectedMaterials || mesh.subMeshCount != expectedMaterials ||
            mesh.normals.Length != mesh.vertexCount || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance) != path)
            throw new System.Exception("Invalid material, normal or prefab import");
        Debug.Log("DSH verified " + name + " " + mesh.vertexCount + " vertices " + mesh.triangles.Length / 3 + " triangles");
    }
}
""", encoding="utf-8")
        log = self.root / "editor.log"
        run = subprocess.run([os.environ["DSH_TEST_UNITY"], "-batchmode", "-nographics", "-quit",
                              "-projectPath", str(self.root), "-executeMethod", "Check.Run", "-logFile", str(log)],
                             timeout=180, check=False)
        text = log.read_text(encoding="utf-8", errors="replace")
        self.assertEqual(run.returncode, 0, text[-2400:])
        for result in (horn, bow):
            expected = f"DSH verified {result['name']} {result['vertices']} vertices {result['triangles']} triangles"
            self.assertIn(expected, text, text[-2400:])
