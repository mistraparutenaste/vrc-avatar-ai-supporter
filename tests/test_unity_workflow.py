import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


TOOLS = Path(__file__).resolve().parents[1] / "tools"
PREFAB_GUID = "1" * 32
SDK_GUID = "2" * 32
GIT_IDENTITIES = dict(os.environ, GIT_AUTHOR_NAME="Tester", GIT_AUTHOR_EMAIL="tester@example.test",
                      GIT_COMMITTER_NAME="Tester", GIT_COMMITTER_EMAIL="tester@example.test")


class UnityWorkflowTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="dsh test ")
        self.addCleanup(directory.cleanup)
        # resolve(): on CI the temp folder is an 8.3 short path (RUNNER~1), but the tools
        # report the resolved long path, so the expected paths must be resolved too.
        self.project = Path(directory.name).resolve()
        self.write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 2022.3.22f1\n")
        (self.project / "Assets").mkdir()

    def write(self, path, text):
        target = self.project / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")
        return target

    def cli(self, tool, *args, cwd=None, env=None):
        return subprocess.run(
            [sys.executable, "-B", str(TOOLS / tool), *args],
            cwd=cwd or self.project, env=env, capture_output=True, encoding="utf-8", check=False,
        )

    def json_output(self, result):
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return json.loads(result.stdout)

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.project, env=GIT_IDENTITIES,
                                       encoding="utf-8").strip()

    def editor_fixture(self, main):
        editor = self.project / "Library" / "Unity.exe"
        source = self.write("Library/fake.cs", r'''
            using System;
            using System.IO;
            public class Fixture {
                private static string Checksum(string path) {
                    using (var sha = System.Security.Cryptography.SHA256.Create()) {
                        return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path)))
                            .Replace("-", "").ToLowerInvariant();
                    }
                }
                public static void Main(string[] args) {
        ''' + main + "\n} }")
        environment = dict(os.environ, UNITY_EDITOR_PATH=str(editor))
        build = subprocess.run([
            "powershell.exe", "-NoProfile", "-Command",
            "Add-Type -Path $env:DSH_TEST_SOURCE -OutputAssembly $env:UNITY_EDITOR_PATH "
            "-OutputType ConsoleApplication",
        ], env=dict(environment, DSH_TEST_SOURCE=str(source)), capture_output=True, text=True)
        self.assertEqual(build.returncode, 0, build.stderr)
        return environment

    def avatar_scene(self):
        self.write("Packages/com.vrchat.avatars/VRCSDK3A.dll", "stub")
        self.write("Packages/com.vrchat.avatars/VRCSDK3A.dll.meta", f"guid: {SDK_GUID}\n")
        self.write("Assets/Avatar.prefab", f"--- !u!114 &50\nMonoBehaviour:\n"
                   f"  m_Script: {{fileID: 42, guid: {SDK_GUID}, type: 3}}\n"
                   "--- !u!1 &51\nGameObject:\n  m_Name: Avatar\n"
                   "--- !u!4 &52\nTransform:\n  m_GameObject: {fileID: 51}\n")
        self.write("Assets/Avatar.prefab.meta", f"guid: {PREFAB_GUID}\n")
        self.write("Assets/試着.unity", "".join(
            f"--- !u!1001 &{i}\nPrefabInstance:\n  m_Modification:\n"
            f"  m_SourcePrefab: {{fileID: 100100000, guid: {PREFAB_GUID}, type: 3}}\n"
            for i in (100, 101)
        ))
        self.write("Assets/試着.unity.meta", f"guid: {'3' * 32}\n")

    def test_first_diagnosis_from_a_project_subfolder_returns_one_json_document(self):
        for _ in range(2):
            result = self.json_output(self.cli("unity_inspect.py", "report", "--json",
                                               cwd=self.project / "Assets"))
            self.assertEqual(Path(result["project"]), self.project)
        self.assertFalse((self.project / ".dsh").exists())

    def test_inventory_reports_the_installed_version_after_an_upgrade(self):
        # vrc-get upgrade leaves the requested version in vpm-manifest.json and installs a newer copy.
        self.write("Packages/vpm-manifest.json", json.dumps({"dependencies": {"com.vrcfury.vrcfury": {"version": "1.1499.0"}}}))
        self.write("Packages/com.vrcfury.vrcfury/package.json", json.dumps({"name": "com.vrcfury.vrcfury", "version": "1.1536.0"}))
        sys.path.insert(0, str(TOOLS))
        self.addCleanup(sys.path.remove, str(TOOLS))
        import unity_inspect
        packages, _, _ = unity_inspect.vpm_inventory(self.project)
        self.assertEqual(packages["com.vrcfury.vrcfury"], "1.1536.0")

    def test_report_finds_scenes_that_inherit_a_descriptor_from_a_prefab(self):
        self.avatar_scene()
        report = self.json_output(self.cli("unity_inspect.py", "report", ".", "--json"))
        self.assertEqual(report["avatars"], ["Assets/Avatar.prefab", "Assets/試着.unity"])

    def test_repeated_prefab_expands_in_each_instance(self):
        self.avatar_scene()
        self.json_output(self.cli("unity_inspect.py", "index", ".", "--json"))
        hierarchy = self.json_output(self.cli("unity_inspect.py", "hierarchy", "Assets/試着.unity", "--json"))
        self.assertEqual([node["name"] for node in hierarchy["nodes"]],
                         ["[prefab] Avatar", "Avatar", "[prefab] Avatar", "Avatar"])

    def chain_scene(self, count):
        parts = []
        for i in range(count):
            go, tr = 1000 + i * 2, 1001 + i * 2
            father = 0 if i == 0 else 1001 + (i - 1) * 2
            parts.append(f"--- !u!1 &{go}\nGameObject:\n  m_Name: Node{i:04d}\n")
            parts.append(f"--- !u!4 &{tr}\nTransform:\n  m_GameObject: {{fileID: {go}}}\n"
                         f"  m_Father: {{fileID: {father}}}\n")
        self.write("Assets/Big.unity", "".join(parts))
        self.write("Assets/Big.unity.meta", f"guid: {'4' * 32}\n")

    def test_large_hierarchy_is_capped_and_can_be_filtered(self):
        self.chain_scene(350)
        result = self.cli("unity_inspect.py", "hierarchy", "Assets/Big.unity", "--json")
        capped = self.json_output(result)
        # Paths grow with depth, so the byte budget stops this chain before the 300-node cap.
        self.assertEqual((capped["nodeCount"], capped["truncated"]), (350, True))
        self.assertLess(len(capped["nodes"]), 300)
        self.assertLessEqual(len(result.stdout.encode("utf-8")), 50 * 1024)
        self.assertLessEqual(result.stdout.strip().count("\n"), 0)

        full = self.json_output(self.cli("unity_inspect.py", "hierarchy", "Assets/Big.unity", "--json",
                                         "--max-nodes", "0"))
        self.assertEqual((full["truncated"], len(full["nodes"])), (False, 350))

        # The chain nests every node under Node0000, so match a name deeper down.
        found = self.json_output(self.cli("unity_inspect.py", "hierarchy", "Assets/Big.unity", "--json",
                                          "--filter", "node0340"))
        self.assertEqual(found["nodeCount"], 10)  # Node0340 and its nine descendants
        self.assertTrue(all("node0340" in node["path"].lower() for node in found["nodes"]))
        self.assertEqual(found["nodes"][0]["name"], "Node0340")

        shallow = self.json_output(self.cli("unity_inspect.py", "hierarchy", "Assets/Big.unity", "--json",
                                            "--max-depth", "4"))
        self.assertEqual(shallow["nodeCount"], 5)

        text = self.cli("unity_inspect.py", "hierarchy", "Assets/Big.unity")
        self.assertRegex(text.stdout, r"\(showing \d+ of 350 nodes.*--max-nodes 0\)")
        self.assertLessEqual(len(text.stdout.encode("utf-8")), 50 * 1024)

    def test_rank_reads_perf_counts_and_names_the_limiting_statistic(self):
        perf = self.write("perf.json", json.dumps({"measurementStage": "source-prefab-before-build", "avatars": [
            {"prefab": "Assets/Avatar.prefab", "counts": {"triangles": 68583, "skinnedMeshes": 13, "materialSlots": 6,
                                                          "constraints": 3, "unreadableMeshes": 0}}]}))
        ranked = self.json_output(self.cli("unity_inspect.py", "rank", str(perf), "--json"))
        pc = ranked["avatars"][0]["pc"]
        self.assertEqual(pc["items"]["triangles"]["rank"], "good")
        self.assertEqual(pc["items"]["constraintCount"]["rank"], "excellent")
        self.assertEqual((pc["rank"], pc["limitedBy"]), ("poor", ["skinnedMeshes"]))
        self.assertEqual(pc["toReach"], {"rank": "medium", "reduce": {"skinnedMeshes": {"value": 13, "max": 8}}})
        self.assertIn("bones", pc["notMeasured"])
        self.assertEqual(ranked["avatars"][0]["mobile"]["rank"], "veryPoor")
        counts = self.write("counts.json", json.dumps({"triangles": 20000}))
        mobile = self.json_output(self.cli("unity_inspect.py", "rank", str(counts), "--json"))["avatars"][0]["mobile"]
        self.assertEqual(mobile["rank"], "poor")
        text = self.cli("unity_inspect.py", "rank", str(perf)).stdout
        self.assertIn("PC: poor (limited by skinnedMeshes 13); for medium: skinnedMeshes <= 8", text)
        two = self.write("two.json", json.dumps({"avatars": [{"prefab": "Assets/A.prefab", "counts": {"triangles": 1}},
                                                             {"prefab": "Assets/B.prefab", "counts": {"triangles": 1}}]}))
        picked = self.json_output(self.cli("unity_inspect.py", "rank", str(two), "--prefab", "b.prefab", "--json"))
        self.assertEqual([a["prefab"] for a in picked["avatars"]], ["Assets/B.prefab"])
        missing = self.cli("unity_inspect.py", "rank", str(two), "--prefab", "C")
        self.assertNotEqual(missing.returncode, 0)
        self.assertIn("Assets/A.prefab", missing.stderr)

    def test_refs_lists_are_capped_with_a_total(self):
        self.avatar_scene()
        for i in range(250):
            self.write(f"Assets/Materials/M{i}.mat", f"  m_Shader: {{fileID: 7, guid: {PREFAB_GUID}, type: 3}}\n")
        refs = self.json_output(self.cli("unity_inspect.py", "refs", "--guid", PREFAB_GUID, "--json"))
        self.assertEqual(refs["referencedByCount"], 251)  # 250 materials and the scene
        self.assertEqual(len(refs["referencedBy"]), 200)
        self.assertTrue(refs["truncated"])

        text = self.cli("unity_inspect.py", "refs", "--guid", PREFAB_GUID)
        self.assertIn("(showing 200 of 251 references; list all with --max-refs 0)", text.stdout)
        every = self.cli("unity_inspect.py", "refs", "--guid", PREFAB_GUID, "--max-refs", "0")
        self.assertEqual(every.stdout.count("  <- "), 251)
        self.assertNotIn("showing", every.stdout)
        full = self.json_output(self.cli("unity_inspect.py", "refs", "--guid", PREFAB_GUID, "--json", "--max-refs", "0"))
        self.assertEqual((len(full["referencedBy"]), full["truncated"]), (251, False))

    def test_helpers_reports_outdated_and_custom_helpers_and_updates_only_outdated(self):
        templates = TOOLS.parent / "templates" / "Editor"
        old = TOOLS.parent / "tests" / "fixtures" / "DshInspect.0.4.1.cs"
        self.write("Assets/DSH/Editor/DshInspect.cs", "").write_bytes(old.read_bytes())
        custom = self.write("Assets/DSH/Editor/DshApply.cs", "// edited by the user\n")
        status = self.json_output(self.cli("unity_toggle.py", "helpers"))
        by_file = {row["file"]: row["status"] for row in status["helpers"]}
        self.assertEqual(by_file["Assets/DSH/Editor/DshInspect.cs"], "outdated")
        self.assertEqual(by_file["Assets/DSH/Editor/DshApply.cs"], "custom")
        self.assertEqual(by_file["Assets/DSH/Editor/DshShape.cs"], "missing")
        self.assertEqual(status["status"], "setup-required")
        self.assertEqual(status["custom"], ["Assets/DSH/Editor/DshApply.cs"])
        self.assertEqual((self.project / "Assets/DSH/Editor/DshInspect.cs").read_bytes(), old.read_bytes())

        updated = self.json_output(self.cli("unity_toggle.py", "helpers", "--prepare"))
        self.assertEqual(updated["status"], "updated")
        self.assertEqual((self.project / "Assets/DSH/Editor/DshInspect.cs").read_bytes(),
                         (templates / "DshInspect.cs").read_bytes())
        self.assertEqual(custom.read_text(encoding="utf-8"), "// edited by the user\n")
        again = self.json_output(self.cli("unity_toggle.py", "helpers"))
        self.assertEqual(again["status"], "ready")

    def test_guid_resolution_refreshes_after_add_and_move(self):
        self.json_output(self.cli("unity_inspect.py", "index", ".", "--json"))
        self.avatar_scene()
        for expected in ("Assets/Avatar.prefab", "Assets/Renamed.prefab"):
            refs = self.json_output(self.cli("unity_inspect.py", "refs", "--guid", PREFAB_GUID, "--json"))
            self.assertEqual(refs["target"], expected)
            if expected == "Assets/Avatar.prefab":
                for extension in (".prefab", ".prefab.meta"):
                    (self.project / f"Assets/Avatar{extension}").rename(self.project / f"Assets/Renamed{extension}")

    def test_preview_does_not_copy_helpers_or_initialize_git(self):
        self.avatar_scene()
        self.write(".gitignore", "# Existing ignore\n")
        self.write("AGENTS.md", "Existing project instructions\n")
        preview = self.json_output(self.cli("unity_toggle.py", "preview", "--scene", "Assets/試着.unity",
                                           "--avatar", "Avatar", "--outfit", "Avatar/服", "--menu", "衣装/服"))
        self.assertEqual(preview["git"]["state"], "no-repository")
        self.assertIn("Assets/試着.unity", preview["plannedPaths"])
        self.assertFalse((self.project / ".git").exists())
        self.assertFalse((self.project / ".dsh").exists())
        self.assertEqual((self.project / ".gitignore").read_text(), "# Existing ignore\n")
        self.assertEqual((self.project / "AGENTS.md").read_text(), "Existing project instructions\n")

    def test_checkpoint_preserves_existing_project_instructions_and_ignores_transient_data(self):
        self.write(".gitignore", "# Rules\n/custom/\n")
        self.write("AGENTS.md", "Existing project instructions\n")
        self.write("Assets/test.txt", "work")
        self.write("Library/Cache.file", "cache")
        self.write(".dsh/logs/old.log", "log")
        self.json_output(self.cli("unity_toggle.py", "checkpoint"))
        self.assertFalse((self.project / ".git").exists())
        result = self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        self.assertEqual(result["git"]["state"], "ready")
        self.assertEqual(self.git("remote"), "")
        self.assertEqual(self.git("ls-files", "Library", ".dsh"), "")
        self.assertEqual(self.git("show", "HEAD:AGENTS.md"), "Existing project instructions")
        self.assertTrue((self.project / ".gitignore").read_text().startswith("# Rules\n/custom/\n"))

    def test_unignored_library_lists_are_capped_but_the_checkpoint_still_excludes_them(self):
        self.avatar_scene()
        for i in range(150):
            self.write(f"Library/Artifacts/{i:03d}.bin", "cache")
        self.git("init", "-q")

        pending = self.json_output(self.cli("unity_toggle.py", "checkpoint"))
        self.assertTrue(pending["needsConfirmation"])
        self.assertGreaterEqual(pending["git"]["changeCount"], 150)
        self.assertEqual(len(pending["git"]["changes"]), 100)

        plan = self.json_output(self.cli("unity_toggle.py", "preview", "--scene", "Assets/試着.unity",
                                         "--avatar", "Avatar", "--outfit", "Avatar/服", "--menu", "衣装/服"))
        self.assertGreaterEqual(plan["git"]["blockingChangeCount"], 150)
        self.assertEqual(len(plan["git"]["blockingChanges"]), 100)

        done = self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        self.assertEqual(done["git"]["state"], "ready")
        self.assertEqual(done["git"]["changeCount"], 0)
        self.assertEqual(self.git("ls-files", "Library"), "")
        self.assertIn("Assets/Avatar.prefab", self.git("ls-files", "Assets").splitlines())

    def test_helpers_from_earlier_releases_are_planned_for_upgrade_and_do_not_block(self):
        self.avatar_scene()
        templates = TOOLS.parent / "templates" / "Editor"
        for name in ("DshApply.cs", "DshOutfitToggle.cs"):
            (self.project / "Assets/DSH/Editor").mkdir(parents=True, exist_ok=True)
            (self.project / "Assets/DSH/Editor" / name).write_bytes((templates / name).read_bytes())
        old = TOOLS.parent / "tests" / "fixtures" / "DshInspect.0.4.1.cs"
        (self.project / "Assets/DSH/Editor/DshInspect.cs").write_bytes(old.read_bytes())
        self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        self.git("rm", "-q", "--cached", "-r", "Assets/DSH")
        self.git("commit", "-qm", "Leave DSH helpers untracked like the runner does")

        plan = self.json_output(self.cli("unity_toggle.py", "preview", "--scene", "Assets/試着.unity",
                                         "--avatar", "Avatar", "--outfit", "Avatar/服", "--menu", "衣装/服"))
        self.assertIn("Assets/DSH/Editor/DshInspect.cs", plan["plannedPaths"])
        self.assertNotIn("Assets/DSH/Editor/DshApply.cs", plan["plannedPaths"])
        self.assertEqual(plan["git"]["blockingChanges"], [])

    @unittest.skipUnless(os.name == "nt", "Doctor uses Windows PowerShell")
    def test_doctor_distinguishes_other_packages_from_the_avatar_sdk(self):
        self.write("Packages/manifest.json", '{"dependencies":{"com.example.tool":"1.0.0"}}')
        result = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                 str(TOOLS / "doctor.ps1"), "-Project", str(self.project)],
                                capture_output=True, encoding="utf-8", errors="replace")
        self.assertRegex(result.stdout, r"VRChat Avatar SDK\s+FAIL")
        self.assertRegex(result.stdout, r"unity licence\s+WARN")

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_runner_rejects_exit_zero_without_a_current_result(self):
        # A real child process that exits successfully without invoking the requested method.
        legacy = self.write("Assets/DSH/Results/Old.json", '{"ok": true, "task": "Old"}')
        environment = self.editor_fixture("")
        run = subprocess.run([
            "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            str(TOOLS / "unity-run.ps1"), "-Project", str(self.project), "-Method", "DSH.Tasks.Example.Execute",
        ], env=environment, capture_output=True, text=True, encoding="utf-8", errors="replace")
        self.assertNotEqual(run.returncode, 0, run.stdout + run.stderr)
        self.assertTrue(legacy.is_file())

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_runner_refuses_an_open_project_before_installing_helpers(self):
        environment = self.editor_fixture("System.Threading.Thread.Sleep(30000);")
        editor = subprocess.Popen([environment["UNITY_EDITOR_PATH"]], creationflags=subprocess.CREATE_NO_WINDOW)
        self.addCleanup(editor.wait, 5)
        self.addCleanup(editor.terminate)
        self.write("Library/EditorInstance.json", json.dumps({"process_id": editor.pid}))
        self.write("Temp/UnityLockfile", "active")
        request = self.write("request.json", '{"helpers":[{"file":"DshApply.cs","before":null}]}')
        run = subprocess.run([
            "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            str(TOOLS / "unity-run.ps1"), "-Project", str(self.project), "-Method", "DSH.Tasks.Example.Execute",
            "-InstallOutfitHelpers", "-RequestFile", str(request),
        ], env=environment, capture_output=True, encoding="utf-8", errors="replace", timeout=10)
        self.assertNotEqual(run.returncode, 0)
        self.assertIn("Close the editor", run.stderr)
        self.assertFalse((self.project / "Assets/DSH").exists())

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_runner_can_upgrade_a_helper_without_get_file_hash(self):
        destination = self.write("Assets/DSH/Editor/DshOutfitToggle.cs", "old helper\n")
        expected = hashlib.sha256(destination.read_bytes()).hexdigest()
        request = self.write("request.json", json.dumps({"helpers": [
            {"file": destination.name, "before": expected}
        ]}))
        environment = self.editor_fixture(r'''
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"Upgrade\"}");
        ''')
        run = subprocess.run([
            "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
            "function Get-FileHash { throw 'Get-FileHash is unavailable' }; "
            "& $env:DSH_TEST_RUNNER -Project $env:DSH_TEST_PROJECT -Method Example.Run "
            "-RequestFile $env:DSH_TEST_REQUEST -InstallOutfitHelpers -ExpectedTask Upgrade",
        ], env=dict(environment, DSH_TEST_RUNNER=str(TOOLS / "unity-run.ps1"),
                    DSH_TEST_PROJECT=str(self.project), DSH_TEST_REQUEST=str(request)),
            capture_output=True, encoding="utf-8", errors="replace", timeout=20)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        bundled = TOOLS.parent / "templates" / "Editor" / destination.name
        self.assertEqual(destination.read_bytes(), bundled.read_bytes())

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_targets_lists_duplicate_outfits_before_applying(self):
        scene = self.write("Assets/Avatar.unity", "saved scene\n")
        args = ("--scene", "Assets/Avatar.unity", "--query", "Hoodie")
        environment = self.editor_fixture(r'''
            if (Array.IndexOf(args, "DSH.Editor.DshOutfitToggle.Targets") < 0) Environment.Exit(4);
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"OutfitTargets\",\"outfits\":[" +
                "{\"path\":\"Avatar/Hoodie\",\"id\":\"first\"},{\"path\":\"Avatar/Hoodie\",\"id\":\"second\"}]}" );
        ''')
        blocked = self.cli("unity_toggle.py", "targets", *args, env=environment)
        self.assertEqual(json.loads(blocked.stdout)["status"], "setup-required")
        self.assertFalse((self.project / "Assets/DSH").exists())
        output = self.json_output(self.cli("unity_toggle.py", "targets", *args, "--prepare", env=environment))
        self.assertEqual([target["id"] for target in output["unity"]["outfits"]], ["first", "second"])
        self.assertEqual(scene.read_text(), "saved scene\n")
        self.assertFalse((self.project / ".git").exists())

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_second_toggle_keeps_the_first_and_blocks_a_manual_scene_edit(self):
        scene = self.write("Assets/Avatar.unity", "original\n")
        baseline = self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        environment = self.editor_fixture(r'''
            File.AppendAllText("Assets/Avatar.unity", "toggle\n");
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"OutfitToggle\",\"verified\":true,\"saved\":true,\"sceneDigest\":\"" +
                Checksum("Assets/Avatar.unity") + "\"}");
        ''')
        def target(name):
            return ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--outfit", "Avatar/" + name,
                    "--menu", "衣装/" + name)

        for name in ("Hoodie", "Coat"):
            args = target(name)
            plan = self.json_output(self.cli("unity_toggle.py", "preview", *args))
            applied = self.json_output(self.cli("unity_toggle.py", "apply", *args,
                                               "--approved-preview", plan["preview"], env=environment))
            self.assertEqual(applied["checkpoint"], baseline["git"]["head"])
        self.assertEqual(scene.read_text(), "original\ntoggle\ntoggle\n")

        scene.write_text("edited by user\n", encoding="utf-8")
        args = target("Shirt")
        plan = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        blocked = self.cli("unity_toggle.py", "apply", *args, "--approved-preview", plan["preview"], env=environment)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn("Assets/Avatar.unity", [row["path"] for row in json.loads(blocked.stdout)["blockingChanges"]])
        self.assertEqual(scene.read_text(), "edited by user\n")

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_external_edit_after_unity_verifies_the_scene_is_not_adopted(self):
        scene = self.write("Assets/Avatar.unity", "original\n")
        self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        args = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--outfit", "Avatar/Hoodie",
                "--menu", "衣装/Hoodie")
        environment = self.editor_fixture(r'''
            File.AppendAllText("Assets/Avatar.unity", "toggle\n");
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"OutfitToggle\",\"verified\":true,\"saved\":true,\"sceneDigest\":\"" +
                Checksum("Assets/Avatar.unity") + "\"}");
            File.AppendAllText("Assets/Avatar.unity", "external edit\n");
        ''')
        plan = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        result = self.cli("unity_toggle.py", "apply", *args, "--approved-preview", plan["preview"], env=environment)
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("scene changed", json.loads(result.stdout)["error"])
        self.assertFalse((self.project / ".dsh/outfits").exists())
        self.assertEqual(scene.read_text(), "original\ntoggle\nexternal edit\n")

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_sdk_verification_failure_is_reported_separately_from_the_saved_change(self):
        scene = self.write("Assets/Avatar.unity", "original\n")
        self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        args = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--outfit", "Avatar/Hoodie",
                "--menu", "衣装/Hoodie")
        environment = self.editor_fixture(r'''
            string request = File.ReadAllText(Environment.GetEnvironmentVariable("DSH_UNITY_REQUEST_PATH"));
            if (!request.Contains("\"verifySdk\": true")) Environment.Exit(4);
            File.AppendAllText("Assets/Avatar.unity", "saved\n");
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"OutfitToggle\",\"verified\":true,\"saved\":true,\"sceneDigest\":\"" +
                Checksum("Assets/Avatar.unity") + "\",\"sdkVerification\":{\"status\":\"failed\",\"error\":\"SDK rejected the test copy\"}}");
        ''')
        plain = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        stale = self.cli("unity_toggle.py", "apply", *args, "--verify-sdk",
                         "--approved-preview", plain["preview"], env=environment)
        self.assertNotEqual(stale.returncode, 0)
        self.assertFalse((self.project / "Assets/DSH").exists())
        plan = self.json_output(self.cli("unity_toggle.py", "preview", *args, "--verify-sdk"))
        applied = self.json_output(self.cli("unity_toggle.py", "apply", *args, "--verify-sdk",
                                           "--approved-preview", plan["preview"], env=environment))
        self.assertTrue(applied["unity"]["saved"])
        self.assertEqual(applied["unity"]["sdkVerification"]["status"], "failed")
        self.assertEqual(scene.read_text(), "original\nsaved\n")

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_apply_declines_stale_previews_and_can_repeat_a_verified_request(self):
        scene = self.write("Assets/試着.unity", "original\n")
        self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        target = ("--scene", "Assets/試着.unity", "--avatar", "Avatar", "--outfit", "Avatar/Hoodie",
                  "--menu", "衣装/パーカー")
        environment = self.editor_fixture(r'''
            string request = File.ReadAllText(Environment.GetEnvironmentVariable("DSH_UNITY_REQUEST_PATH"));
            if (!request.Contains("衣装/パーカー")) Environment.Exit(4);
            File.AppendAllText("Assets/試着.unity", "saved\n");
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"OutfitToggle\",\"verified\":true,\"saved\":true,\"sceneDigest\":\"" +
                Checksum("Assets/試着.unity") + "\"}");
        ''')
        before = self.json_output(self.cli("unity_toggle.py", "preview", *target))
        scene.write_text("user edited since preview\n", encoding="utf-8")
        stale = self.cli("unity_toggle.py", "apply", *target, "--approved-preview", before["preview"], env=environment)
        self.assertNotEqual(stale.returncode, 0)
        self.assertIn("preview changed", json.loads(stale.stdout)["error"])
        self.assertFalse((self.project / "Assets/DSH").exists())
        self.git("restore", "--", "Assets/試着.unity")

        applied = self.json_output(self.cli("unity_toggle.py", "apply", *target,
                                           "--approved-preview", before["preview"], env=environment))
        self.assertTrue(applied["unity"]["verified"])
        self.assertTrue((self.project / "Assets/DSH/Editor/DshApply.cs").is_file())
        self.assertEqual(scene.read_text(), "original\nsaved\n")
        again = self.json_output(self.cli("unity_toggle.py", "preview", *target))
        repeated = self.json_output(self.cli("unity_toggle.py", "apply", *target,
                                            "--approved-preview", again["preview"], env=environment))
        self.assertTrue(repeated["alreadyApplied"])
        self.assertEqual(scene.read_text(), "original\nsaved\n")
        self.git("restore", "--source", applied["checkpoint"], "--", "Assets/試着.unity")
        self.assertEqual(scene.read_text(), "original\n")

    def test_exclusive_tag_is_checked_and_only_changes_tagged_previews(self):
        self.write("Assets/Avatar.unity", "scene\n")
        args = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--outfit", "Avatar/Hoodie", "--menu", "衣装/服")
        plain = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        self.assertNotIn("exclusiveTag", plain["request"])
        tagged = self.json_output(self.cli("unity_toggle.py", "preview", *args, "--exclusive-tag", "outfit"))
        self.assertEqual(tagged["request"]["exclusiveTag"], "outfit")
        self.assertNotEqual(tagged["preview"], plain["preview"])
        refused = self.cli("unity_toggle.py", "preview", *args, "--exclusive-tag", "tops,bottoms")
        self.assertNotEqual(refused.returncode, 0)
        self.assertIn("without commas", json.loads(refused.stdout)["error"])

    def test_remove_preview_needs_a_holder_that_the_saved_scene_names(self):
        self.write("Assets/Avatar.unity", "--- !u!1 &1\nGameObject:\n  m_Name: DSH Outfit Toggle 0011AABB\n")
        listed = self.json_output(self.cli("unity_toggle.py", "list"))
        self.assertEqual(listed["toggles"], [{"holder": "DSH Outfit Toggle 0011AABB", "scene": "Assets/Avatar.unity"}])
        base = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--holder")
        plan = self.json_output(self.cli("unity_toggle.py", "remove", *base, "DSH Outfit Toggle 0011AABB"))
        self.assertEqual(plan["plannedPaths"][0], "Assets/Avatar.unity")
        self.assertTrue(plan["preview"])
        for holder, message in (("DSH Outfit Toggle FFFF", "is not in"), ("Hoodie", "starts with")):
            refused = self.cli("unity_toggle.py", "remove", *base, holder)
            self.assertNotEqual(refused.returncode, 0)
            self.assertIn(message, json.loads(refused.stdout)["error"])

    @unittest.skipUnless(os.name == "nt", "Unity runner uses Windows PowerShell")
    def test_list_and_remove_an_applied_toggle_then_continue_without_a_commit(self):
        scene = self.write("Assets/Avatar.unity", "original\n")
        self.json_output(self.cli("unity_toggle.py", "checkpoint", "--confirm", env=GIT_IDENTITIES))
        holder_line = "  m_Name: DSH Outfit Toggle 0011AABB\n"
        environment = self.editor_fixture(r'''
            string request = File.ReadAllText(Environment.GetEnvironmentVariable("DSH_UNITY_REQUEST_PATH"));
            bool remove = Array.IndexOf(args, "DSH.Editor.DshOutfitToggle.Remove") >= 0;
            if (remove) {
                if (!request.Contains("DSH Outfit Toggle 0011AABB")) Environment.Exit(4);
                File.WriteAllText("Assets/Avatar.unity", File.ReadAllText("Assets/Avatar.unity")
                    .Replace("  m_Name: DSH Outfit Toggle 0011AABB\n", ""));
            } else {
                if (!request.Contains("\"exclusiveTag\": \"outfit\"")) Environment.Exit(5);
                File.AppendAllText("Assets/Avatar.unity", "  m_Name: DSH Outfit Toggle 0011AABB\n");
            }
            File.WriteAllText(Environment.GetEnvironmentVariable("DSH_UNITY_RESULT_PATH"),
                "{\"ok\":true,\"task\":\"" + (remove ? "OutfitToggleRemove" : "OutfitToggle") + "\",\"verified\":true," +
                "\"saved\":true,\"holder\":\"DSH Outfit Toggle 0011AABB\",\"outfit\":\"Avatar/Hoodie\"," +
                "\"menu\":\"衣装/服\",\"exclusiveTag\":\"outfit\",\"sceneDigest\":\"" + Checksum("Assets/Avatar.unity") + "\"}");
        ''')
        args = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--outfit", "Avatar/Hoodie",
                "--menu", "衣装/服", "--exclusive-tag", "outfit")
        plan = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        self.json_output(self.cli("unity_toggle.py", "apply", *args, "--approved-preview", plan["preview"], env=environment))
        self.assertEqual(scene.read_text(), "original\n" + holder_line)

        listed = self.json_output(self.cli("unity_toggle.py", "list"))
        self.assertEqual(listed["toggles"], [{"holder": "DSH Outfit Toggle 0011AABB", "scene": "Assets/Avatar.unity",
                                              "outfit": "Avatar/Hoodie", "menu": "衣装/服", "exclusiveTag": "outfit"}])
        removal = ("--scene", "Assets/Avatar.unity", "--avatar", "Avatar", "--holder", "DSH Outfit Toggle 0011AABB")
        preview = self.json_output(self.cli("unity_toggle.py", "remove", *removal))
        self.assertEqual(preview["toggle"]["menu"], "衣装/服")
        self.assertEqual(preview["git"]["managedScenes"], ["Assets/Avatar.unity"])  # no commit between the two
        removed = self.json_output(self.cli("unity_toggle.py", "remove", *removal,
                                            "--approved-preview", preview["preview"], env=environment))
        self.assertTrue(removed["ok"], removed)
        self.assertEqual(scene.read_text(), "original\n")
        self.assertEqual(self.json_output(self.cli("unity_toggle.py", "list"))["toggles"], [])
        later = self.json_output(self.cli("unity_toggle.py", "preview", *args))
        self.assertEqual(later["git"]["blockingChanges"], [])


class UnityRewriteTests(unittest.TestCase):
    def test_editor_extension_caches_are_not_user_changes(self):
        sys.path.insert(0, str(TOOLS))
        import unity_toggle
        changes = [{"path": "Thry/presets_known_materials.txt", "status": " M"},
                   {"path": "Thry/preset_cache.txt", "status": "??"},
                   {"path": "Packages/jp.lilxyzw.liltoon/Editor/CurrentRP.txt", "status": " M"},
                   {"path": "Thry/Other.txt", "status": " M"},
                   {"path": "Assets/Avatar.unity", "status": " M"}]
        left = [c["path"] for c in unity_toggle.pending_user_changes(Path("."), changes)]
        self.assertEqual(left, ["Thry/Other.txt", "Assets/Avatar.unity"])


class HelperUpgradeTests(unittest.TestCase):
    def test_helpers_of_the_latest_release_upgrade_without_a_manual_merge(self):
        """A helper changed since the last release tag must list that release's blob in LEGACY."""
        sys.path.insert(0, str(TOOLS))
        import unity_toggle
        root = TOOLS.parent
        tags = subprocess.run(["git", "-C", str(root), "tag", "--list", "v*", "--sort=-v:refname"],
                              capture_output=True, encoding="utf-8", check=False).stdout.split()
        if not tags:
            self.skipTest("no release tags in this checkout")
        for name in unity_toggle.HELPERS:
            released = subprocess.run(["git", "-C", str(root), "rev-parse", f"{tags[0]}:templates/Editor/{name}"],
                                      capture_output=True, encoding="utf-8", check=False)
            if released.returncode:
                continue  # added after that release
            current = unity_toggle.git_blob_hash((root / "templates/Editor" / name).read_bytes())
            blob = released.stdout.strip()
            self.assertTrue(blob == current or blob in unity_toggle.LEGACY[name],
                            f"{name} changed since {tags[0]}; add {blob} to LEGACY")


if __name__ == "__main__":
    unittest.main()
