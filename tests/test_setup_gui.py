import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import zipfile


ROOT = Path(__file__).resolve().parents[1]
INSTALLER = ROOT / "installer"


def run_ps(script: str, env_extra: dict | None = None) -> subprocess.CompletedProcess:
    import os
    env = dict(os.environ)
    if env_extra:
        env.update(env_extra)
    wrapped = (
        "$ErrorActionPreference = 'Stop'\n"
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n"
        + script
    )
    return subprocess.run(
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-STA", "-Command", wrapped],
        cwd=ROOT,
        env=env,
        capture_output=True,
        encoding="utf-8",
        check=False,
    )


def flatten_keys(obj, prefix=""):
    keys = {}
    for k, v in obj.items():
        full = f"{prefix}.{k}" if prefix else k
        if isinstance(v, dict):
            keys.update(flatten_keys(v, full))
        else:
            keys[full] = v
    return keys


class SetupGuiTests(unittest.TestCase):
    def test_locale_file_is_valid_utf8_no_bom_and_has_matching_ja_en_keys(self):
        locale_path = INSTALLER / "setup-locale.json"
        self.assertTrue(locale_path.exists(), f"missing {locale_path}")
        raw = locale_path.read_bytes()
        self.assertFalse(raw.startswith(b"\xef\xbb\xbf"), "JSON must not have UTF-8 BOM")
        data = json.loads(raw.decode("utf-8"))
        self.assertIn("ja", data)
        self.assertIn("en", data)
        ja_flat = flatten_keys(data["ja"])
        en_flat = flatten_keys(data["en"])
        self.assertEqual(set(ja_flat.keys()), set(en_flat.keys()))
        for key, val in ja_flat.items():
            self.assertIsInstance(val, str, f"ja.{key} must be string")
            self.assertTrue(val.strip(), f"ja.{key} must not be empty")
        for key, val in en_flat.items():
            self.assertIsInstance(val, str, f"en.{key} must be string")
            self.assertTrue(val.strip(), f"en.{key} must not be empty")

    def test_package_info_reads_name_and_version(self):
        pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            f"Get-SetupPackageInfo -PackageRoot '{ROOT}' | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        info = json.loads(res.stdout)
        self.assertEqual(info["Name"], pkg["name"])
        self.assertEqual(info["Version"], pkg["version"])

    def test_locale_resolution_falls_back_to_english_for_unknown_language(self):
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            f"$ja = Get-SetupLocale -LocalePath '{INSTALLER / 'setup-locale.json'}' -Language 'ja'\n"
            f"$en = Get-SetupLocale -LocalePath '{INSTALLER / 'setup-locale.json'}' -Language 'en'\n"
            f"$fr = Get-SetupLocale -LocalePath '{INSTALLER / 'setup-locale.json'}' -Language 'fr'\n"
            "@{ ja = $ja.appTitle; en = $en.appTitle; fr = $fr.appTitle } | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertTrue(data["ja"])
        self.assertEqual(data["fr"], data["en"])

    def test_environment_status_returns_all_expected_tools(self):
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            f"Get-SetupEnvironmentStatus -PackageRoot '{ROOT}' | ConvertTo-Json -Depth 5 -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertIsInstance(data["WingetAvailable"], bool)
        self.assertNotIn("StorageFreeGb", data)
        ids = [item["Id"] for item in data["Tools"]]
        self.assertEqual(
            ids,
            ["git", "python", "unity_hub", "unity_editor", "vpm_client", "blender", "photocraft"],
        )
        for item in data["Tools"]:
            self.assertIn(item["Category"], ("required", "optional"))
            self.assertIn(item["Status"], ("PASS", "WARN", "FAIL"))
            self.assertTrue(item["DocsUrl"].startswith("https://"))

    def test_antigravity_install_update_uninstall_and_self_copy_guard(self):
        with tempfile.TemporaryDirectory(prefix="dsh_setup_agy_") as tmp:
            target = Path(tmp) / "plugins" / "dsh-vrc-unity-supporter"
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"$before = (Get-SetupAgentStatus -PackageRoot '{ROOT}' -AntigravityTargetDir '{target}') | Where-Object {{ $_.Id -eq 'antigravity' }}\n"
                f"$inst = Install-SetupPluginForAgent -AgentId 'antigravity' -PackageRoot '{ROOT}' -SourceMode 'local' -AntigravityTargetDir '{target}'\n"
                f"$after = (Get-SetupAgentStatus -PackageRoot '{ROOT}' -AntigravityTargetDir '{target}') | Where-Object {{ $_.Id -eq 'antigravity' }}\n"
                f"$selfGuard = Install-SetupPluginForAgent -AgentId 'antigravity' -PackageRoot '{ROOT}' -SourceMode 'local' -AntigravityTargetDir '{ROOT}'\n"
                f"$uninst = Uninstall-SetupPluginForAgent -AgentId 'antigravity' -PackageRoot '{ROOT}' -AntigravityTargetDir '{target}'\n"
                f"$final = (Get-SetupAgentStatus -PackageRoot '{ROOT}' -AntigravityTargetDir '{target}') | Where-Object {{ $_.Id -eq 'antigravity' }}\n"
                "@{\n"
                "  beforeInstalled = $before.PluginInstalled;\n"
                "  instSuccess = $inst.Success;\n"
                "  afterInstalled = $after.PluginInstalled;\n"
                "  afterVersion = $after.InstalledVersion;\n"
                "  selfGuardSuccess = $selfGuard.Success;\n"
                "  uninstSuccess = $uninst.Success;\n"
                "  finalInstalled = $final.PluginInstalled\n"
                "} | ConvertTo-Json -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
            self.assertFalse(data["beforeInstalled"])
            self.assertTrue(data["instSuccess"])
            self.assertTrue(data["afterInstalled"])
            self.assertEqual(data["afterVersion"], pkg["version"])
            self.assertFalse(data["selfGuardSuccess"])
            self.assertTrue(data["uninstSuccess"])
            self.assertFalse(data["finalInstalled"])
            self.assertFalse(target.exists())

    def test_antigravity_install_excludes_dev_and_internal_directories(self):
        with tempfile.TemporaryDirectory(prefix="dsh_setup_agy_excl_") as tmp:
            target = Path(tmp) / "dsh-vrc-unity-supporter"
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"$inst = Install-SetupPluginForAgent -AgentId 'antigravity' -PackageRoot '{ROOT}' -SourceMode 'local' -AntigravityTargetDir '{target}'\n"
                "$inst | ConvertTo-Json -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            self.assertTrue((target / ".antigravity-plugin" / "plugin.json").exists())
            self.assertTrue((target / "rules" / "AGENTS.md").exists())
            self.assertTrue((target / "skills" / "vrc-first-run" / "SKILL.md").exists())
            self.assertFalse((target / ".git").exists())
            self.assertFalse((target / "tests").exists())
            self.assertFalse((target / "docs" / "superpowers").exists())

    def test_project_status_detects_valid_and_problematic_projects(self):
        with tempfile.TemporaryDirectory(prefix="dsh_setup_proj_") as tmp:
            base = Path(tmp)
            # 1. Invalid folder
            empty_dir = base / "not_a_project"
            empty_dir.mkdir()

            # 2. Valid Unity 2022.3.22f1 project
            good = base / "good_avatar"
            (good / "Assets").mkdir(parents=True)
            (good / "ProjectSettings").mkdir(parents=True)
            (good / "ProjectSettings" / "ProjectVersion.txt").write_text(
                "m_EditorVersion: 2022.3.22f1\n", encoding="utf-8"
            )
            (good / "Packages" / "com.vrchat.avatars").mkdir(parents=True)
            (good / "Packages" / "com.vrchat.avatars" / "package.json").write_text(
                json.dumps({"name": "com.vrchat.avatars", "version": "3.7.5"}), encoding="utf-8"
            )
            (good / "Packages" / "manifest.json").write_text(
                json.dumps({
                    "dependencies": {
                        "com.vrchat.avatars": "3.7.5",
                        "nadena.dev.modular-avatar": "1.18.7",
                    }
                }),
                encoding="utf-8",
            )

            # 3. Problematic project (wrong Unity, overwritten pkg, Assets/lilToon, missing SDK)
            bad = base / "bad_avatar"
            (bad / "Assets" / "lilToon").mkdir(parents=True)
            (bad / "ProjectSettings").mkdir(parents=True)
            (bad / "ProjectSettings" / "ProjectVersion.txt").write_text(
                "m_EditorVersion: 6000.0.1f1\n", encoding="utf-8"
            )
            (bad / "Packages" / "jp.lilxyzw.lilycalinventory").mkdir(parents=True)
            (bad / "Packages" / "jp.lilxyzw.lilycalinventory" / "package.json").write_text(
                json.dumps({"name": "jp.lilxyzw.lilycalinventory", "version": "1.0.0"}), encoding="utf-8"
            )
            (bad / "Packages" / "manifest.json").write_text(
                json.dumps({"dependencies": {"jp.lilxyzw.lilycalinventory": "2.0.0"}}),
                encoding="utf-8",
            )

            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                "@{\n"
                f"  empty = Get-SetupProjectStatus -ProjectPath '{empty_dir}' -PackageRoot '{ROOT}';\n"
                f"  good = Get-SetupProjectStatus -ProjectPath '{good}' -PackageRoot '{ROOT}';\n"
                f"  bad = Get-SetupProjectStatus -ProjectPath '{bad}' -PackageRoot '{ROOT}'\n"
                "} | ConvertTo-Json -Depth 6 -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)

            self.assertFalse(data["empty"]["ValidProject"])
            self.assertTrue(data["good"]["ValidProject"])
            good_by_key = {c["Key"]: c["Status"] for c in data["good"]["Checks"]}
            self.assertEqual(good_by_key["unity_version"], "PASS")
            self.assertEqual(good_by_key["vrchat_sdk"], "PASS")
            self.assertFalse((good / ".git").exists(), "diagnosis must be read-only")
            self.assertFalse((good / "Assets" / "DSH").exists(), "diagnosis must be read-only")

            self.assertTrue(data["bad"]["ValidProject"])
            bad_by_key = {c["Key"]: c["Status"] for c in data["bad"]["Checks"]}
            self.assertEqual(bad_by_key["unity_version"], "WARN")
            bad_details = {c["Key"]: c["Detail"] for c in data["bad"]["Checks"]}
            self.assertIn("Unity 6", bad_details["unity_version"])
            self.assertEqual(bad_by_key["vrchat_sdk"], "FAIL")
            self.assertEqual(bad_by_key["package_overwritten"], "FAIL")
            self.assertEqual(bad_by_key["liltoon_assets"], "WARN")

    def test_starter_prompts_return_localized_steps_and_prompts(self):
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            "@{\n"
            "  ja = Get-SetupStarterPrompts -Language 'ja' -AgentIds @('claude', 'antigravity', 'dsh') -ProjectPath 'C:\\VRC\\MyAvatar';\n"
            "  en = Get-SetupStarterPrompts -Language 'en' -AgentIds @('codex', 'dsh')\n"
            "} | ConvertTo-Json -Depth 6 -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertGreaterEqual(len(data["ja"]["Prompts"]), 3)
        self.assertGreaterEqual(len(data["en"]["Prompts"]), 3)
        self.assertTrue(data["ja"]["AiSetupPrompt"])
        self.assertTrue(data["en"]["AiSetupPrompt"])
        self.assertEqual(len(data["ja"]["Steps"]), 3)
        self.assertEqual(len(data["en"]["Steps"]), 3)
        for step in data["ja"]["Steps"]:
            self.assertLessEqual(len(step), 55, f"JA step too verbose: {step}")
        for step in data["en"]["Steps"]:
            self.assertLessEqual(len(step), 80, f"EN step too verbose: {step}")

    def test_xaml_parses_in_wpf_with_all_five_slides(self):
        xaml_path = INSTALLER / "setup-ui.xaml"
        self.assertTrue(xaml_path.exists(), f"missing {xaml_path}")
        res = run_ps(
            "Add-Type -AssemblyName PresentationFramework\n"
            f"$raw = Get-Content -LiteralPath '{xaml_path}' -Raw -Encoding UTF8\n"
            "$win = [Windows.Markup.XamlReader]::Parse($raw)\n"
            "$names = @('Slide1Welcome','Slide2Env','Slide3Agents','Slide4Project','Slide5Done',\n"
            "           'ChkAgreeTerms','BtnViewTerms','BtnWelcomeStart',\n"
            "           'PanelEnvLeft','PanelEnvRight',\n"
            "           'TxtAiSetupPromptBox','BtnCopyAiSetupPrompt','ExpDirectInstall','PanelAgentCards',\n"
            "           'Dot0','Dot1','Dot2','Dot3','Dot4','BtnBack','BtnNext','BtnSkip','BtnToggleLog','LogDrawer')\n"
            "$removed = @('TxtHeaderTitle','TxtHeaderVersion','TxtProjectReadonly',\n"
            "             'TxtStorageFree','TxtStorageRequired',\n"
            "             'PanelUpgradeSource','RadUpgradeSourceGithub','RadUpgradeSourceLocal','TxtUpgradeSourceLabel',\n"
            "             'RadSourceGithub','RadSourceLocal','TxtAgentsSourceLabel')\n"
            "$missing = @($names | Where-Object { -not $win.FindName($_) })\n"
            "$stillPresent = @($removed | Where-Object { $win.FindName($_) })\n"
            "@{ missing = $missing; stillPresent = $stillPresent } | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertEqual(data["missing"], [], f"missing named controls: {data['missing']}")
        self.assertEqual(data["stillPresent"], [], f"removed controls still present: {data['stillPresent']}")

    def test_launcher_and_file_encodings_match_repo_rules(self):
        cmd_path = ROOT / "setup.cmd"
        self.assertTrue(cmd_path.exists(), "missing setup.cmd")
        cmd_bytes = cmd_path.read_bytes()
        self.assertTrue(all(b <= 0x7F for b in cmd_bytes), "setup.cmd must be ASCII-only")

        for ps1_name in ("setup-core.ps1", "setup-gui.ps1"):
            ps1_path = INSTALLER / ps1_name
            self.assertTrue(ps1_path.exists(), f"missing {ps1_path}")
            self.assertTrue(
                ps1_path.read_bytes().startswith(b"\xef\xbb\xbf"),
                f"{ps1_name} must have UTF-8 BOM",
            )

    def test_bundled_line_seed_jp_font_loads_in_wpf(self):
        fonts_dir = INSTALLER / "fonts"
        for name in ("LINESeedJP-Regular.ttf", "LINESeedJP-Bold.ttf", "OFL.txt"):
            self.assertTrue((fonts_dir / name).exists(), f"missing font asset: {name}")
        res = run_ps(
            "Add-Type -AssemblyName PresentationCore\n"
            f"$uri = ([System.Uri]('{fonts_dir}' + '\\')).AbsoluteUri\n"
            "$names = @([System.Windows.Media.Fonts]::GetFontFamilies($uri) | ForEach-Object { $_.FamilyNames.Values })\n"
            "@{ names = $names } | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertIn("LINE Seed JP", data["names"])

    def test_compare_setup_version_handles_semver_prefixes_and_prerelease(self):
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            "@{\n"
            "  older = Compare-SetupVersion -VersionA '0.23.0' -VersionB '0.24.1';\n"
            "  equal = Compare-SetupVersion -VersionA '0.24.1' -VersionB '0.24.1';\n"
            "  newer = Compare-SetupVersion -VersionA '0.25.0' -VersionB '0.24.1';\n"
            "  numeric = Compare-SetupVersion -VersionA 'v0.9.9' -VersionB '0.10.0';\n"
            "  preVsRel = Compare-SetupVersion -VersionA '0.24.1-beta.1' -VersionB '0.24.1';\n"
            "  relVsPre = Compare-SetupVersion -VersionA '0.24.1' -VersionB '0.24.1-rc.1';\n"
            "  invalid = Compare-SetupVersion -VersionA '' -VersionB '0.24.1'\n"
            "} | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertEqual(data["older"], -1)
        self.assertEqual(data["equal"], 0)
        self.assertEqual(data["newer"], 1)
        self.assertEqual(data["numeric"], -1)
        self.assertEqual(data["preVsRel"], -1)
        self.assertEqual(data["relVsPre"], 1)
        self.assertIsNone(data["invalid"])

    def test_upgrade_summary_detects_outdated_up_to_date_and_fresh_installs(self):
        pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
        cur_ver = pkg["version"]

        with tempfile.TemporaryDirectory(prefix="dsh_setup_upg_") as tmp:
            base = Path(tmp)

            # 1. Outdated installs across all 4 agents
            outdated_agy = base / "old_agy"
            (outdated_agy / ".antigravity-plugin").mkdir(parents=True)
            (outdated_agy / ".antigravity-plugin" / "plugin.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.23.0"}),
                encoding="utf-8",
            )

            outdated_dsh = base / "old_dsh"
            (outdated_dsh / "node_modules" / "dsh-vrc-unity-supporter").mkdir(parents=True)
            (outdated_dsh / "package.json").write_text(
                json.dumps({"dependencies": {"dsh-vrc-unity-supporter": "0.22.0"}}),
                encoding="utf-8",
            )
            (outdated_dsh / "node_modules" / "dsh-vrc-unity-supporter" / "package.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.22.0"}),
                encoding="utf-8",
            )

            outdated_claude_file = base / "old_claude" / "installed_plugins.json"
            outdated_claude_file.parent.mkdir(parents=True)
            outdated_claude_file.write_text(
                json.dumps({
                    "version": 2,
                    "plugins": {
                        "dsh-vrc-unity-supporter@dsh-vrc-unity-supporter": [
                            {"version": "0.21.0", "installPath": str(base / "old_claude_cache")}
                        ]
                    },
                }),
                encoding="utf-8",
            )

            outdated_codex_dir = base / "old_codex"
            (outdated_codex_dir / "plugins" / "dsh-vrc-unity-supporter" / ".codex-plugin").mkdir(parents=True)
            (outdated_codex_dir / "plugins" / "dsh-vrc-unity-supporter" / ".codex-plugin" / "plugin.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.20.0"}),
                encoding="utf-8",
            )

            # 2. Up-to-date installs (same or newer version)
            latest_agy = base / "new_agy"
            (latest_agy / ".antigravity-plugin").mkdir(parents=True)
            (latest_agy / ".antigravity-plugin" / "plugin.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": cur_ver}),
                encoding="utf-8",
            )

            latest_dsh = base / "new_dsh"
            (latest_dsh / "node_modules" / "dsh-vrc-unity-supporter").mkdir(parents=True)
            (latest_dsh / "package.json").write_text(
                json.dumps({"dependencies": {"dsh-vrc-unity-supporter": "99.0.0"}}),
                encoding="utf-8",
            )
            (latest_dsh / "node_modules" / "dsh-vrc-unity-supporter" / "package.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "99.0.0"}),
                encoding="utf-8",
            )

            empty_claude_file = base / "empty_claude" / "installed_plugins.json"
            empty_codex_dir = base / "empty_codex"
            empty_agy = base / "empty_agy"
            empty_dsh = base / "empty_dsh"

            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                "@{\n"
                f"  outdated = Get-SetupUpgradeSummary -PackageRoot '{ROOT}' -AntigravityTargetDir '{outdated_agy}' -DshProfileDir '{outdated_dsh}' -ClaudePluginsFile '{outdated_claude_file}' -CodexDir '{outdated_codex_dir}';\n"
                f"  latest = Get-SetupUpgradeSummary -PackageRoot '{ROOT}' -AntigravityTargetDir '{latest_agy}' -DshProfileDir '{latest_dsh}' -ClaudePluginsFile '{empty_claude_file}' -CodexDir '{empty_codex_dir}';\n"
                f"  fresh = Get-SetupUpgradeSummary -PackageRoot '{ROOT}' -AntigravityTargetDir '{empty_agy}' -DshProfileDir '{empty_dsh}' -ClaudePluginsFile '{empty_claude_file}' -CodexDir '{empty_codex_dir}'\n"
                "} | ConvertTo-Json -Depth 6 -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)

            out = data["outdated"]
            self.assertTrue(out["HasOutdated"])
            self.assertEqual(out["CurrentVersion"], cur_ver)
            by_id = {a["Id"]: a for a in out["Agents"]}
            self.assertEqual(by_id["antigravity"]["InstalledVersion"], "0.23.0")
            self.assertEqual(by_id["dsh"]["InstalledVersion"], "0.22.0")
            self.assertEqual(by_id["claude"]["InstalledVersion"], "0.21.0")
            self.assertEqual(by_id["codex"]["InstalledVersion"], "0.20.0")
            for aid in ("antigravity", "dsh", "claude", "codex"):
                self.assertTrue(by_id[aid]["PluginInstalled"], f"{aid} should be installed")
                self.assertTrue(by_id[aid]["NeedsUpdate"], f"{aid} should need update")
                self.assertEqual(by_id[aid]["TargetVersion"], cur_ver)
            outdated_ids = {a["Id"] for a in out["OutdatedAgents"]}
            self.assertEqual(outdated_ids, {"antigravity", "dsh", "claude", "codex"})

            self.assertFalse(data["latest"]["HasOutdated"])
            self.assertEqual(len(data["latest"]["OutdatedAgents"]), 0)

            self.assertFalse(data["fresh"]["HasOutdated"])
            self.assertEqual(len(data["fresh"]["OutdatedAgents"]), 0)

    def test_upgrade_prompt_returns_localized_prompt_with_target_and_outdated_agents(self):
        res = run_ps(
            f". '{INSTALLER / 'setup-core.ps1'}'\n"
            "$agents = @(\n"
            "  [pscustomobject]@{ Id = 'antigravity'; DisplayName = 'Antigravity'; InstalledVersion = '0.23.0' },\n"
            "  [pscustomobject]@{ Id = 'claude'; DisplayName = 'Claude Code'; InstalledVersion = '0.21.0' }\n"
            ")\n"
            "@{\n"
            "  ja = Get-SetupUpgradePrompt -Language 'ja' -TargetVersion '0.24.1' -OutdatedAgents $agents;\n"
            "  en = Get-SetupUpgradePrompt -Language 'en' -TargetVersion '0.24.1' -OutdatedAgents $agents\n"
            "} | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        for lang in ("ja", "en"):
            text = data[lang]
            self.assertIn("0.24.1", text)
            self.assertIn("Antigravity", text)
            self.assertIn("0.23.0", text)
            self.assertIn("Claude Code", text)
            self.assertIn("0.21.0", text)
        self.assertNotEqual(data["ja"], data["en"])

    def test_xaml_contains_upgrade_slide_controls(self):
        xaml_path = INSTALLER / "setup-ui.xaml"
        res = run_ps(
            "Add-Type -AssemblyName PresentationFramework\n"
            f"$raw = Get-Content -LiteralPath '{xaml_path}' -Raw -Encoding UTF8\n"
            "$win = [Windows.Markup.XamlReader]::Parse($raw)\n"
            "$names = @('SlideUpgrade','SlideUpgradeTransform','ScrollSlideUpgrade',\n"
            "           'TxtUpgradeHeading','TxtUpgradeSubtitle','PanelUpgradeAgents',\n"
            "           'BtnUpgradeAll','BtnUpgradeRefresh','BtnUpgradeToNormal','BtnUpgradeClose',\n"
            "           'ExpUpgradePrompt','TxtUpgradePromptBox','BtnCopyUpgradePrompt','TxtUpgradeCopyHint',\n"
            "           'PanelNavDots')\n"
            "$missing = @($names | Where-Object { -not $win.FindName($_) })\n"
            "@{ missing = $missing } | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertEqual(data["missing"], [], f"missing upgrade controls: {data['missing']}")

    def test_build_release_zip_has_expected_top_level_layout_and_valid_launcher(self):
        pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
        version = pkg["version"]
        import ctypes
        import os

        with tempfile.TemporaryDirectory(prefix="dsh_release_zip_") as tmp:
            out_dir = Path(tmp) / "out"
            # Build with %TEMP% as an 8.3 short path, as on the CI runner (C:\Users\RUNNER~1\...).
            long_temp = Path(tmp) / "long-temp-folder-name"
            long_temp.mkdir()
            buf = ctypes.create_unicode_buffer(1024)
            short_len = ctypes.windll.kernel32.GetShortPathNameW(str(long_temp), buf, len(buf))
            short_temp = buf.value if short_len else str(long_temp)
            env = dict(os.environ, TEMP=short_temp, TMP=short_temp)
            res = subprocess.run(
                [
                    "powershell.exe",
                    "-NoProfile",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    str(ROOT / "tools" / "build-release.ps1"),
                    "-OutDir",
                    str(out_dir),
                    "-AllowDirty",
                ],
                cwd=ROOT,
                env=env,
                capture_output=True,
                encoding="utf-8",
                errors="replace",
                check=False,
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)

            zip_path = out_dir / f"dsh-vrc-unity-supporter-{version}.zip"
            self.assertTrue(zip_path.is_file(), f"missing built zip: {zip_path}")

            with zipfile.ZipFile(zip_path, "r") as zf:
                names = zf.namelist()
                top_levels = {n.split("/")[0] for n in names}
                self.assertEqual(top_levels, {"Script", "Installer.bat", "りーどみー.txt"})

                bat_bytes = zf.read("Installer.bat")
                self.assertTrue(all(b <= 0x7F for b in bat_bytes), "Installer.bat must be ASCII-only")
                bat_text = bat_bytes.decode("ascii")
                self.assertIn(r"Script\installer\setup-gui.ps1", bat_text)

                readme_bytes = zf.read("りーどみー.txt")
                self.assertTrue(readme_bytes.startswith(b"\xef\xbb\xbf"), "りーどみー.txt must have UTF-8 BOM")
                readme_text = readme_bytes.decode("utf-8-sig")
                self.assertIn(version, readme_text)
                self.assertIn("Installer.bat", readme_text)
                self.assertNotIn("{{VERSION}}", readme_text)

                self.assertIn("Script/package.json", names)
                self.assertIn("Script/installer/setup-gui.ps1", names)
                self.assertIn("Script/.antigravity-plugin/plugin.json", names)
                self.assertFalse(any("docs/superpowers/" in n for n in names))

                extract_dir = Path(tmp) / "extracted"
                zf.extractall(extract_dir)

            gui_script = extract_dir / "Script" / "installer" / "setup-gui.ps1"
            smoke = subprocess.run(
                [
                    "powershell.exe",
                    "-NoProfile",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-STA",
                    "-File",
                    str(gui_script),
                    "-TestExitAfterLoad",
                ],
                cwd=extract_dir,
                capture_output=True,
                encoding="utf-8",
                errors="replace",
                check=False,
            )
            self.assertEqual(smoke.returncode, 0, smoke.stdout + smoke.stderr)

    def test_claude_update_runs_plugin_update_when_already_installed(self):
        pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
        target_ver = pkg["version"]
        with tempfile.TemporaryDirectory(prefix="dsh_claude_upd_") as tmp:
            base = Path(tmp)
            plugins_json = base / "installed_plugins.json"
            plugins_json.write_text(
                json.dumps({
                    "version": 2,
                    "plugins": {
                        "dsh-vrc-unity-supporter@dsh-vrc-unity-supporter": [
                            {"version": "0.9.2", "installPath": str(base / "cache")}
                        ]
                    },
                }),
                encoding="utf-8",
            )
            calls_log = base / "claude_calls.txt"
            update_helper = base / "update_claude.ps1"
            update_helper.write_text(
                f"Set-Content -LiteralPath '{plugins_json}' -Encoding UTF8 -Value '"
                + json.dumps({
                    "version": 2,
                    "plugins": {
                        "dsh-vrc-unity-supporter@dsh-vrc-unity-supporter": [
                            {"version": target_ver}
                        ]
                    },
                })
                + "'\n",
                encoding="utf-8",
            )
            fake_claude = base / "claude.cmd"
            fake_claude.write_text(
                "@echo off\r\n"
                f"echo %*>>\"{calls_log}\"\r\n"
                "if \"%1 %2 %3\"==\"plugin marketplace add\" (\r\n"
                "  echo Cannot add marketplace: already exists\r\n"
                "  exit /b 1\r\n"
                ")\r\n"
                "if \"%1 %2 %3\"==\"plugin marketplace update\" (\r\n"
                "  echo Successfully updated marketplace\r\n"
                "  exit /b 0\r\n"
                ")\r\n"
                "if \"%1 %2\"==\"plugin install\" (\r\n"
                f"  echo Plugin is already installed - the marketplace now offers {target_ver} installed 0.9.2; run claude plugin update\r\n"
                "  exit /b 0\r\n"
                ")\r\n"
                "if \"%1 %2\"==\"plugin update\" (\r\n"
                f"  powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{update_helper}\"\r\n"
                "  echo Successfully updated plugin\r\n"
                "  exit /b 0\r\n"
                ")\r\n"
                "exit /b 0\r\n",
                encoding="ascii",
            )

            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"$r = Install-SetupPluginForAgent -AgentId 'claude' -PackageRoot '{ROOT}' -SourceMode 'github' -ClaudeExe '{fake_claude}' -ClaudePluginsFile '{plugins_json}'\n"
                f"$after = Get-SetupClaudePluginInfo -ClaudePluginsFile '{plugins_json}'\n"
                "@{ result = $r; after = $after } | ConvertTo-Json -Depth 5 -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            self.assertTrue(data["result"]["Success"], data)
            self.assertEqual(data["after"]["Version"], target_ver)
            calls_text = calls_log.read_text(encoding="utf-8")
            self.assertIn("plugin update dsh-vrc-unity-supporter@dsh-vrc-unity-supporter", calls_text)

    def test_claude_update_reports_failure_if_version_remains_outdated(self):
        with tempfile.TemporaryDirectory(prefix="dsh_claude_stale_") as tmp:
            base = Path(tmp)
            plugins_json = base / "installed_plugins.json"
            plugins_json.write_text(
                json.dumps({
                    "version": 2,
                    "plugins": {
                        "dsh-vrc-unity-supporter@dsh-vrc-unity-supporter": [
                            {"version": "0.9.2"}
                        ]
                    },
                }),
                encoding="utf-8",
            )
            fake_claude = base / "claude.cmd"
            fake_claude.write_text(
                "@echo off\r\n"
                "echo no-op\r\n"
                "exit /b 0\r\n",
                encoding="ascii",
            )
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"Install-SetupPluginForAgent -AgentId 'claude' -PackageRoot '{ROOT}' -SourceMode 'github' -ClaudeExe '{fake_claude}' -ClaudePluginsFile '{plugins_json}' | ConvertTo-Json -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            self.assertFalse(data["Success"], f"must fail when version stayed outdated: {data}")

    def test_install_ps1_uses_latest_for_npm_and_updates_from_local_source_path(self):
        pkg = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
        target_ver = pkg["version"]
        with tempfile.TemporaryDirectory(prefix="dsh_install_ps1_") as tmp:
            base = Path(tmp)
            fake_home = base / "home"
            profile_dir = fake_home / ".dsh" / "profiles" / "desktop"
            mod_dir = profile_dir / "node_modules" / "dsh-vrc-unity-supporter"
            mod_dir.mkdir(parents=True)
            (profile_dir / "package.json").write_text(
                json.dumps({
                    "name": "dsh-profile-desktop",
                    "dependencies": {"dsh-vrc-unity-supporter": "link:C:/old/path"},
                    "dsh": {"profile": {"bundles": ["dsh-vrc-unity-supporter"]}},
                }),
                encoding="utf-8",
            )
            (mod_dir / "package.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.17.0"}),
                encoding="utf-8",
            )

            dsh_dir = base / "dsh_app"
            dsh_bin = dsh_dir / "resources" / "runtime" / "cli" / "bin"
            dsh_bin.mkdir(parents=True)
            (dsh_dir / "version").write_text("44.7.0\n", encoding="utf-8")
            calls_log = base / "dsh_calls.txt"
            dsh_helper = base / "update_dsh.ps1"
            dsh_helper.write_text(
                f"$p = '{profile_dir}\\package.json'\n"
                f"$m = '{mod_dir}\\package.json'\n"
                "$j = Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json\n"
                f"$j.dependencies.'dsh-vrc-unity-supporter' = '{target_ver}'\n"
                "[System.IO.File]::WriteAllText($p, ($j | ConvertTo-Json -Depth 6), [System.Text.UTF8Encoding]::new($false))\n"
                "[System.IO.File]::WriteAllText($m, '"
                + json.dumps({"name": "dsh-vrc-unity-supporter", "version": target_ver})
                + "', [System.Text.UTF8Encoding]::new($false))\n",
                encoding="utf-8",
            )
            dsh_cmd = dsh_bin / "dsh.cmd"
            dsh_cmd.write_text(
                "@echo off\r\n"
                f"echo %*>>\"{calls_log}\"\r\n"
                f"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{dsh_helper}\"\r\n"
                "exit /b 0\r\n",
                encoding="ascii",
            )

            # 1. Default npm invocation must specify @latest
            res_npm = subprocess.run(
                [
                    "powershell.exe",
                    "-NoProfile",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    str(INSTALLER / "install.ps1"),
                    "-InstallDir",
                    str(dsh_dir),
                    "-Force",
                ],
                cwd=ROOT,
                env={**__import__("os").environ, "USERPROFILE": str(fake_home)},
                capture_output=True,
                encoding="utf-8",
                errors="replace",
                check=False,
            )
            self.assertEqual(res_npm.returncode, 0, res_npm.stdout + res_npm.stderr)
            calls_1 = calls_log.read_text(encoding="utf-8")
            self.assertIn("add dsh-vrc-unity-supporter@latest", calls_1)

            # 2. Local -SourcePath invocation passes file: spec and stages via setup-core
            calls_log.unlink()
            (mod_dir / "package.json").write_text(
                json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.17.0"}),
                encoding="utf-8",
            )
            local_stage = fake_home / ".dsh" / "local-packages" / "dsh-vrc-unity-supporter"
            res_local = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"Install-SetupPluginForAgent -AgentId 'dsh' -PackageRoot '{ROOT}' -DshLocalPackageDir '{local_stage}' -DshInstallDir '{dsh_dir}' -DshProfileDir '{profile_dir}' -ForceDsh | ConvertTo-Json -Compress\n",
                env_extra={"USERPROFILE": str(fake_home)},
            )
            self.assertEqual(res_local.returncode, 0, res_local.stdout + res_local.stderr)
            data_local = json.loads(res_local.stdout)
            self.assertTrue(data_local["Success"], data_local)
            self.assertTrue((local_stage / "package.json").is_file())
            self.assertFalse((local_stage / ".git").exists())
            calls_2 = calls_log.read_text(encoding="utf-8")
            self.assertIn("file:", calls_2)
            self.assertIn("local-packages/dsh-vrc-unity-supporter", calls_2)

    def _make_pnpm_like_dsh(self, base: Path, previous_spec: str, target_ver: str) -> dict:
        # A fake dsh that behaves like pnpm did on a real profile: "add <other spec>" keeps an
        # existing link: dependency in node_modules, "remove" drops it, "add link:" recreates it.
        # FAKE_DSH_FAIL_FILE=1 makes "add file:..." scribble on the lockfile and fail.
        home = base / "home"
        profile_dir = home / ".dsh" / "profiles" / "desktop"
        mod_dir = profile_dir / "node_modules" / "dsh-vrc-unity-supporter"
        mod_dir.mkdir(parents=True)
        (profile_dir / "package.json").write_text(
            json.dumps({
                "name": "dsh-profile-desktop",
                "dependencies": {"dsh-vrc-unity-supporter": previous_spec},
                "dsh": {"profile": {"bundles": ["dsh-vrc-unity-supporter"]}},
            }),
            encoding="utf-8",
        )
        (profile_dir / "pnpm-lock.yaml").write_text("original lock\n", encoding="utf-8")
        (mod_dir / "package.json").write_text(
            json.dumps({"name": "dsh-vrc-unity-supporter", "version": "0.17.0"}), encoding="utf-8"
        )
        source = base / "local-package"
        source.mkdir()
        (source / "package.json").write_text(
            json.dumps({"name": "dsh-vrc-unity-supporter", "version": target_ver}), encoding="utf-8"
        )
        app = base / "dsh_app"
        bin_dir = app / "resources" / "runtime" / "cli" / "bin"
        bin_dir.mkdir(parents=True)
        (app / "version").write_text("44.7.0\n", encoding="utf-8")
        calls = base / "dsh_calls.txt"
        helper = base / "fake_pnpm.ps1"
        helper.write_text(
            "param([Parameter(ValueFromRemainingArguments = $true)][string[]]$a)\n"
            f"$p = '{profile_dir / 'package.json'}'; $m = '{mod_dir / 'package.json'}'; $lock = '{profile_dir / 'pnpm-lock.yaml'}'\n"
            "$utf8 = [System.Text.UTF8Encoding]::new($false)\n"
            "$j = Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json\n"
            "$name = 'dsh-vrc-unity-supporter'\n"
            "$cur = if ($j.dependencies.PSObject.Properties.Name -contains $name) { [string]$j.dependencies.$name } else { '' }\n"
            "$verb = $a[3]; $arg = $a[-1]\n"
            "function Save-Manifest { [System.IO.File]::WriteAllText($p, ($j | ConvertTo-Json -Depth 6), $utf8) }\n"
            "function Set-Module([string]$v) { [System.IO.File]::WriteAllText($m, ('{\"name\":\"dsh-vrc-unity-supporter\",\"version\":\"' + $v + '\"}'), $utf8) }\n"
            "if ($verb -eq 'remove') { $j.dependencies.PSObject.Properties.Remove($name); Save-Manifest; [System.IO.File]::WriteAllText($lock, 'lock without it', $utf8); exit 0 }\n"
            "if ($verb -ne 'add') { exit 0 }\n"
            "if ($env:FAKE_DSH_FAIL_FILE -and $arg -like 'file:*') { [System.IO.File]::WriteAllText($lock, 'half-written', $utf8); exit 1 }\n"
            "$j.dependencies | Add-Member -NotePropertyName $name -NotePropertyValue $arg -Force; Save-Manifest\n"
            "[System.IO.File]::WriteAllText($lock, ('lock for ' + $arg), $utf8)\n"
            "if ($arg -like 'link:*') { Set-Module '0.17.0' }\n"
            "elseif ($cur -like 'link:*') { }\n"
            f"else {{ Set-Module '{target_ver}' }}\n"
            "exit 0\n",
            encoding="utf-8",
        )
        (bin_dir / "dsh.cmd").write_text(
            "@echo off\r\n"
            f"echo %*>>\"{calls}\"\r\n"
            f"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{helper}\" %*\r\n"
            "exit /b %ERRORLEVEL%\r\n",
            encoding="ascii",
        )
        return {"home": home, "profile": profile_dir, "module": mod_dir, "source": source, "app": app, "calls": calls}

    def _run_install_ps1(self, env: dict, fail_file: bool = False) -> subprocess.CompletedProcess:
        import os
        extra = {"USERPROFILE": str(env["home"])}
        if fail_file:
            extra["FAKE_DSH_FAIL_FILE"] = "1"
        return subprocess.run(
            ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(INSTALLER / "install.ps1"),
             "-InstallDir", str(env["app"]), "-SourcePath", str(env["source"]), "-Force"],
            cwd=ROOT, env={**os.environ, **extra},
            capture_output=True, encoding="utf-8", errors="replace", check=False,
        )

    def test_install_ps1_replaces_a_development_link_with_the_package(self):
        with tempfile.TemporaryDirectory(prefix="dsh_install_link_") as tmp:
            env = self._make_pnpm_like_dsh(Path(tmp), "link:C:/dev/dsh-vrc-unity-supporter", "0.25.0")
            res = self._run_install_ps1(env)
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            calls = [line.strip() for line in env["calls"].read_text(encoding="utf-8").splitlines() if line.strip()]
            self.assertTrue(calls[0].endswith("remove dsh-vrc-unity-supporter"), calls)
            self.assertIn("add file:", calls[1])
            module = json.loads((env["module"] / "package.json").read_text(encoding="utf-8"))
            self.assertEqual(module["version"], "0.25.0")

    def test_install_ps1_restores_link_and_lockfile_when_add_fails(self):
        with tempfile.TemporaryDirectory(prefix="dsh_install_link_fail_") as tmp:
            env = self._make_pnpm_like_dsh(Path(tmp), "link:C:/dev/dsh-vrc-unity-supporter", "0.25.0")
            res = self._run_install_ps1(env, fail_file=True)
            self.assertNotEqual(res.returncode, 0)
            calls = env["calls"].read_text(encoding="utf-8")
            self.assertIn("add link:C:/dev/dsh-vrc-unity-supporter", calls)
            manifest = json.loads((env["profile"] / "package.json").read_text(encoding="utf-8"))
            self.assertEqual(manifest["dependencies"]["dsh-vrc-unity-supporter"], "link:C:/dev/dsh-vrc-unity-supporter")
            module = json.loads((env["module"] / "package.json").read_text(encoding="utf-8"))
            self.assertEqual(module["version"], "0.17.0")

        with tempfile.TemporaryDirectory(prefix="dsh_install_lock_fail_") as tmp:
            env = self._make_pnpm_like_dsh(Path(tmp), "0.21.0", "0.25.0")
            res = self._run_install_ps1(env, fail_file=True)
            self.assertNotEqual(res.returncode, 0)
            self.assertEqual((env["profile"] / "pnpm-lock.yaml").read_text(encoding="utf-8"), "original lock\n")
            self.assertNotIn("remove", env["calls"].read_text(encoding="utf-8"))

    def test_welcome_heading_uses_sky_breeze_gradient_and_glow_layer(self):
        xaml_path = INSTALLER / "setup-ui.xaml"
        res = run_ps(
            "Add-Type -AssemblyName PresentationFramework\n"
            f"$raw = Get-Content -LiteralPath '{xaml_path}' -Raw -Encoding UTF8\n"
            "$win = [Windows.Markup.XamlReader]::Parse($raw)\n"
            "$h = $win.FindName('TxtWelcomeHeading')\n"
            "$g = $win.FindName('TxtWelcomeHeadingGlow')\n"
            "$stops = @()\n"
            "if ($h -and ($h.Foreground -is [System.Windows.Media.LinearGradientBrush])) {\n"
            "  $stops = @($h.Foreground.GradientStops | ForEach-Object { $_.Color.ToString() })\n"
            "}\n"
            "@{\n"
            "  hasGlow = [bool]$g;\n"
            "  isGrad = ($h -and ($h.Foreground -is [System.Windows.Media.LinearGradientBrush]));\n"
            "  stops = $stops;\n"
            "  hasShadow = ($h -and ($h.Effect -is [System.Windows.Media.Effects.DropShadowEffect]))\n"
            "} | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertTrue(data["hasGlow"])
        self.assertTrue(data["isGrad"])
        self.assertEqual(data["stops"], ["#FF1D5488", "#FF2982C4", "#FF33A09E"])
        self.assertTrue(data["hasShadow"])

    def test_on_complete_callbacks_only_use_variables_that_exist_when_they_run(self):
        # OnComplete runs later from the DispatcherTimer tick, not inside the click handler that
        # started the task. A click-handler local used there is unset, which under strict mode throws
        # out of ShowDialog and closes the window. Such values must come through -Context.
        script = (
            "$path = '__GUI__'\n"
            "$errs = $null\n"
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$errs)\n"
            "function Get-OwnerBlock($node) { $p = $node.Parent; while ($p -and -not ($p -is [System.Management.Automation.Language.ScriptBlockAst])) { $p = $p.Parent }; return $p }\n"
            "$scriptVars = @{}\n"
            "foreach ($p in $ast.ParamBlock.Parameters) { $scriptVars[$p.Name.VariablePath.UserPath.ToLowerInvariant()] = 1 }\n"
            "foreach ($a in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {\n"
            "  if ((Get-OwnerBlock $a) -eq $ast) { $scriptVars[$a.Left.VariablePath.UserPath.ToLowerInvariant()] = 1 }\n"
            "}\n"
            "$auto = @('_', 'psitem', 'null', 'true', 'false', 'args', 'matches', 'error')\n"
            "$blocks = 0\n"
            "$problems = @()\n"
            "foreach ($cmd in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Start-AsyncTask' }, $true)) {\n"
            "  $els = $cmd.CommandElements\n"
            "  for ($i = 0; $i -lt $els.Count - 1; $i++) {\n"
            "    if (-not ($els[$i] -is [System.Management.Automation.Language.CommandParameterAst] -and $els[$i].ParameterName -eq 'OnComplete')) { continue }\n"
            "    $sb = $els[$i + 1].ScriptBlock\n"
            "    $blocks++\n"
            "    $local = @{}\n"
            "    if ($sb.ParamBlock) { foreach ($p in $sb.ParamBlock.Parameters) { $local[$p.Name.VariablePath.UserPath.ToLowerInvariant()] = 1 } }\n"
            "    foreach ($a in $sb.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) { $local[$a.Left.VariablePath.UserPath.ToLowerInvariant()] = 1 }\n"
            "    foreach ($f in $sb.FindAll({ param($n) $n -is [System.Management.Automation.Language.ForEachStatementAst] }, $true)) { $local[$f.Variable.VariablePath.UserPath.ToLowerInvariant()] = 1 }\n"
            "    foreach ($v in $sb.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {\n"
            "      if ($v.VariablePath.IsDriveQualified) { continue }\n"
            "      $name = $v.VariablePath.UserPath.ToLowerInvariant() -replace '^script:', ''\n"
            "      if ($auto -contains $name -or $local.ContainsKey($name) -or $scriptVars.ContainsKey($name)) { continue }\n"
            "      $problems += ('line ' + $v.Extent.StartLineNumber + ': $' + $name)\n"
            "    }\n"
            "  }\n"
            "}\n"
            "@{ parseErrors = @($errs).Count; blocks = $blocks; problems = @($problems) } | ConvertTo-Json -Compress\n"
        ).replace("__GUI__", str(INSTALLER / "setup-gui.ps1"))
        res = run_ps(script)
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        self.assertEqual(data["parseErrors"], 0)
        self.assertGreaterEqual(data["blocks"], 8)
        self.assertEqual(data["problems"], [], "OnComplete uses variables that are unset when it runs")

    def test_input_controls_use_body_text_colour_regardless_of_system_colours(self):
        # On PCs whose system text colour is white, unstyled TextBox / ComboBox text was invisible.
        xaml_path = INSTALLER / "setup-ui.xaml"
        res = run_ps(
            "Add-Type -AssemblyName PresentationFramework\n"
            f"$raw = Get-Content -LiteralPath '{xaml_path}' -Raw -Encoding UTF8\n"
            "$win = [Windows.Markup.XamlReader]::Parse($raw)\n"
            "$out = @{}\n"
            "foreach ($n in @('TxtStarterPromptPreview','TxtProjectPath','CmbStarterPrompts','TxtAiSetupPromptBox','TxtUpgradePromptBox')) {\n"
            "  $out[$n] = $win.FindName($n).Foreground.ToString()\n"
            "}\n"
            "$out | ConvertTo-Json -Compress\n"
        )
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        data = json.loads(res.stdout)
        for name in ("TxtStarterPromptPreview", "TxtProjectPath", "CmbStarterPrompts"):
            self.assertEqual(data[name], "#FF2D3F52", name)
        for name, colour in data.items():
            self.assertNotEqual(colour, "#FFFFFFFF", name)

    def test_cli_resolution_skips_npm_powershell_shim(self):
        with tempfile.TemporaryDirectory(prefix="dsh_setup_cli_") as tmp:
            bin_dir = Path(tmp)
            (bin_dir / "dshfakecli.ps1").write_text("Write-Output from-ps1\n", encoding="utf-8")
            (bin_dir / "dshfakecli.cmd").write_text("@echo from-cmd\r\n", encoding="ascii")
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                f"$env:PATH = '{bin_dir};' + $env:PATH\n"
                "$plain = (Get-Command dshfakecli).Source\n"
                "$resolved = Resolve-SetupCliPath -Name 'dshfakecli'\n"
                "$run = Invoke-SetupProcess -FilePath $resolved\n"
                "@{ plain = $plain; resolved = $resolved; exit = $run.ExitCode; output = $run.Output;\n"
                "   missing = (Resolve-SetupCliPath -Name 'dsh-no-such-cli-xyz') } | ConvertTo-Json -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            self.assertTrue(data["plain"].lower().endswith(".ps1"), data["plain"])
            self.assertTrue(data["resolved"].lower().endswith(".cmd"), data["resolved"])
            self.assertEqual(data["exit"], 0)
            self.assertIn("from-cmd", data["output"])
            self.assertIsNone(data["missing"])

    def test_package_copy_restores_previous_folder_when_swap_fails(self):
        with tempfile.TemporaryDirectory(prefix="dsh_setup_rollback_") as tmp:
            src = Path(tmp) / "src"
            (src / "skills").mkdir(parents=True)
            (src / "skills" / "new.txt").write_text("new", encoding="utf-8")
            parent = Path(tmp) / "plugins"
            target = parent / "dsh-vrc-unity-supporter"
            target.mkdir(parents=True)
            (target / "marker.txt").write_text("old", encoding="utf-8")
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                "$script:moveCalls = 0\n"
                "function Move-Item {\n"
                "  param([string]$LiteralPath, [string]$Destination, [switch]$Force, $ErrorAction)\n"
                "  $script:moveCalls++\n"
                "  if ($script:moveCalls -eq 2) { throw 'simulated failure while swapping in the new folder' }\n"
                "  Microsoft.PowerShell.Management\\Move-Item -LiteralPath $LiteralPath -Destination $Destination -Force\n"
                "}\n"
                f"Copy-SetupPackageDirectory -PackageRoot '{src}' -TargetDir '{target}' | ConvertTo-Json -Compress\n"
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            self.assertFalse(data["Success"])
            self.assertIn("simulated failure", data["Message"])
            self.assertEqual((target / "marker.txt").read_text(encoding="utf-8"), "old")
            leftovers = [p.name for p in parent.iterdir() if p.name.startswith(".dsh-")]
            self.assertEqual(leftovers, [])

    def test_antigravity_needs_the_app_before_offering_install(self):
        import os
        with tempfile.TemporaryDirectory(prefix="dsh_setup_agy_detect_") as tmp:
            home = Path(tmp) / "home"
            local = Path(tmp) / "local"
            home.mkdir()
            local.mkdir()
            system32 = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32"
            res = run_ps(
                f". '{INSTALLER / 'setup-core.ps1'}'\n"
                "function Get-Agy { (Get-SetupAgentStatus -PackageRoot '" + str(ROOT) + "') | Where-Object { $_.Id -eq 'antigravity' } }\n"
                "$none = Get-Agy\n"
                f"$null = New-Item -ItemType Directory -Force -Path '{home / '.gemini'}'\n"
                "$geminiOnly = Get-Agy\n"
                f"$null = New-Item -ItemType Directory -Force -Path '{local / 'Programs' / 'Antigravity'}'\n"
                f"Set-Content -LiteralPath '{local / 'Programs' / 'Antigravity' / 'Antigravity.exe'}' -Value 'dummy'\n"
                "$app = Get-Agy\n"
                "@{\n"
                "  none = @{ detected = $none.AppDetected; canInstall = $none.CanInstall };\n"
                "  geminiOnly = @{ detected = $geminiOnly.AppDetected; canInstall = $geminiOnly.CanInstall };\n"
                "  app = @{ detected = $app.AppDetected; canInstall = $app.CanInstall; installed = $app.PluginInstalled }\n"
                "} | ConvertTo-Json -Compress -Depth 3\n",
                env_extra={
                    "USERPROFILE": str(home),
                    "LOCALAPPDATA": str(local),
                    "PATH": f"{system32};{system32 / 'WindowsPowerShell' / 'v1.0'}",
                },
            )
            self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
            data = json.loads(res.stdout)
            self.assertEqual(data["none"], {"detected": False, "canInstall": False})
            self.assertEqual(data["geminiOnly"], {"detected": False, "canInstall": False})
            self.assertTrue(data["app"]["detected"])
            self.assertTrue(data["app"]["canInstall"])
            self.assertFalse(data["app"]["installed"])


if __name__ == "__main__":
    unittest.main()
