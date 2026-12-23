"""Exercise the shipped checker against offline fixtures, without changing an install."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
NAME = "dsh-vrc-unity-supporter"
REPO = "mistraparutenaste/vrc-avatar-ai-supporter"


class UpdateCheckTests(unittest.TestCase):
    def test_release_selection(self):
        # The production script resolves package.json relative to itself, not the project.
        with tempfile.TemporaryDirectory() as tmp:
            pkg = Path(tmp) / "plugin"
            for path in ("tools/check-update.ps1", "installer/setup-core.ps1"):
                (pkg / path).parent.mkdir(parents=True)
                shutil.copyfile(ROOT / path, pkg / path)
            (pkg / "package.json").write_text(
                json.dumps({"name": NAME, "version": "0.9.9"}), encoding="utf-8")
            script = r"""
$ErrorActionPreference = 'Stop'
function Invoke-RestMethod {
    param([switch]$UseBasicParsing, $TimeoutSec, $MaximumRedirection, $Uri, $UserAgent, $Headers)
    if ($TimeoutSec -gt 5 -or $Uri -cne 'https://api.github.com/repos/mistraparutenaste/vrc-avatar-ai-supporter/releases/latest') {
        throw 'unexpected request'
    }
    if ($case -eq 'offline') { throw 'offline' }
    $item = @{
        name = 'dsh-vrc-unity-supporter-0.10.0.zip'
        state = 'uploaded'
        digest = 'sha256:' + ('a' * 64)
        browser_download_url = 'https://example.invalid/fake'
    }
    if ($case -eq 'no-hash') { $item.Remove('digest') }
    if ($case -eq 'wrong-zip') { $item.name = 'other.zip' }
    [pscustomobject]@{
        tag_name = if ($case.StartsWith('v')) { $case } else { 'v0.10.0' }
        draft = ($case -eq 'draft')
        prerelease = ($case -eq 'preview')
        assets = @([pscustomobject]$item)
        body = 'untrusted prose'
    }
}
foreach ($case in 'v0.10.0','v0.9.9','v0.9.8','v0.11.0-rc.1','vbad','draft','preview','offline','no-hash','wrong-zip') {
    & ./plugin/tools/check-update.ps1
}
"""
            result = subprocess.run(
                ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script],
                cwd=tmp, capture_output=True, timeout=30, check=True)
            rows = [json.loads(line) for line in result.stdout.splitlines()]
            self.assertEqual(rows[0], dict(
                status="available", current="0.9.9", latest="0.10.0",
                releaseUrl=f"https://github.com/{REPO}/releases/tag/v0.10.0",
                zipUrl=f"https://github.com/{REPO}/releases/download/v0.10.0/{NAME}-0.10.0.zip",
                sha256="a" * 64))
            self.assertEqual([r["status"] for r in rows[1:]],
                             ["up-to-date"] * 2 + ["unknown"] * 5 + ["available"] * 2)
            for row in rows[1:]:
                self.assertNotIn("zipUrl", row)
                self.assertNotIn("sha256", row)
            self.assertEqual(sorted(p.name for p in Path(tmp).iterdir()), ["plugin"])

    def test_skill_entry_points(self):
        rule = ROOT / "docs/UPDATE.md"
        self.assertTrue(rule.is_file())
        for path in [*ROOT.glob("skills/*/SKILL.md"), ROOT / "codex/skills/vrc-avatar/SKILL.md",
                     ROOT / "rules/AGENTS.md"]:
            with self.subTest(entry=path):
                links = [line.split("](")[1].split(")")[0] for line in
                         path.read_text(encoding="utf-8").splitlines() if "docs/UPDATE.md)" in line]
                self.assertEqual([(path.parent / link).resolve() for link in links], [rule])
        self.assertIn("<pkg>/docs/UPDATE.md", (ROOT / "cordis.patch.yml").read_text(encoding="utf-8"))
