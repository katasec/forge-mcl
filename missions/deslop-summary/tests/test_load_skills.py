"""Exercise the relocated skill loader with an isolated home directory."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


EXPERTS = Path(__file__).resolve().parents[1] / "experts"


class SkillPrerequisites(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.home = root / "home"
        experts = root / "relocated mission" / "experts"
        self.loader = experts / "LoadSkills/load_skills.py"
        self.loader.parent.mkdir(parents=True)
        shutil.copyfile(EXPERTS / "LoadSkills/load_skills.py", self.loader)
        report = experts / "ReadCheckout"
        report.mkdir()
        for name in ("playbook.md", "report.md", "template.html"):
            shutil.copyfile(EXPERTS / "ReadCheckout" / name, report / name)
        self.files = {}
        for root, name in [(".agents", "csharp-expert"), (".codex", "csharp-refactoring"),
                           (".claude", "dotnet-aot-compat")]:
            path = self.home / root / "skills" / name / "SKILL.md"
            path.parent.mkdir(parents=True)
            path.write_bytes(f"\ufeff{name} ✓\r\n".encode())
            self.files[name] = path

    def load(self):
        env = dict(os.environ, HOME=str(self.home), USERPROFILE=str(self.home))
        return subprocess.run([sys.executable, str(self.loader)], input=b'{"repo":"example"}',
                              capture_output=True, cwd=self.home, env=env)

    def test_installed_skills_and_search_order(self):
        duplicate = self.home / ".codex/skills/csharp-expert/SKILL.md"
        duplicate.parent.mkdir(parents=True)
        duplicate.write_text("lower priority")
        result = self.load()
        self.assertEqual(result.returncode, 0, result.stderr)
        report = EXPERTS / "ReadCheckout"
        self.assertEqual(json.loads(result.stdout), {
            "csharp_expert": "csharp-expert ✓\r\n",
            "csharp_refactoring": "csharp-refactoring ✓\r\n",
            "dotnet_aot_compat": "dotnet-aot-compat ✓\r\n",
            "playbook": (report / "playbook.md").read_text(encoding="utf-8"),
            "report_template": (report / "report.md").read_text(encoding="utf-8")
                + (report / "template.html").read_text(encoding="utf-8"),
        })

    def test_missing_skill_stops_without_partial_output(self):
        for name, path in self.files.items():
            with self.subTest(skill=name):
                path.unlink()
                result = self.load()
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(result.stdout, b"")
                self.assertIn(f"Required skill '{name}' is not installed. Install it", result.stderr.decode())
                path.write_text(name)

    def test_invalid_skill_stops(self):
        for data in (b"", b"  \n", b"\xff", b"a\x00b"):
            with self.subTest(data=data):
                self.files["csharp-expert"].write_bytes(data)
                result = self.load()
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(result.stdout, b"")
                self.assertIn(b"csharp-expert", result.stderr)
