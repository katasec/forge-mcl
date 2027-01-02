"""Exercise a relocated collector with its four ordinary reference files."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


MISSION = Path(__file__).resolve().parents[1]


class CheckoutTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name).resolve()
        self.home = root / "empty home"
        self.home.mkdir()
        self.repo = root / "Widget source"
        self.repo.mkdir()
        original = MISSION / "experts/ReadCheckout"
        collector = root / "relocated mission/experts/ReadCheckout"
        collector.mkdir(parents=True)
        self.script = collector / "source.py"
        shutil.copyfile(original / "source.py", self.script)
        for folder in ("personas", "docs"):
            shutil.copytree(original / folder, collector / folder)
        self.git("init", "-q")
        for file, text in {
            "lib/Widget Core/Widget.cs": "class Widget {\n    int café;\n}",
            "lib/Widget Core/Widget.csproj": "<Project/>",
            "lib/README.md": "Component documentation",
            "lib/Directory.Build.props": "<Project/>",
            "lib/Widget Core.Tests/Check.cs": "new Widget();",
            "lib/Widget Core.Tests/Checks.csproj": "<Project/>",
            "lib/Widget CoreExtra/Other.cs": "unrelated-sibling",
            "README.md": "Root documentation",
            "docs/rules.md": "Repository rules",
        }.items():
            path = self.repo / file
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_text(text, encoding="utf-8")
        self.git("add", ".")
        self.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                 "-c", "commit.gpgSign=false", "commit", "-qm", "Fixture")

    def test_tracked_dotnet_build_artifacts_are_not_review_input(self):
        for name in ("lib/Widget Core/bin/Debug/Widget", "obj/Widget.g.cs"):
            path = self.repo / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"\x00")
            self.git("add", "-f", name)
        text = self.collect(".")
        self.assertIn("9 tracked scoped files", text)
        self.assertNotIn("Widget.g.cs", text)
        self.assertNotIn("bin/Debug", text)

    def test_excludes_models_and_archives_from_directory_reviews(self):
        for suffix in ("onnx", "tar", "zip", "pyz"):
            name = "fixture." + suffix
            (self.repo / name).write_bytes(b"\0")
            self.git("add", "-f", name)
        self.assertIn("4 model/archive files. It contains 9 tracked scoped files", self.collect("."))
        self.assertIn("Binary", self.collect("fixture.onnx", fail=True))

    def git(self, *args):
        subprocess.run(["git", "-C", str(self.repo), *args], check=True)

    def collect(self, scope, *, fail=False, path=None):
        result = subprocess.run(
            [sys.executable, "-B", self.script], cwd=self.home, capture_output=True,
            env=dict(os.environ, HOME=str(self.home), USERPROFILE=str(self.home)),
            input=json.dumps({"path": str(self.repo / scope if path is None else path)}).encode(),
        )
        if fail:
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(result.stdout, b"")
            return result.stderr.decode()
        self.assertEqual(result.returncode, 0, result.stderr)
        result = json.loads(result.stdout)
        self.assertEqual(set(result), {"repo", "scope", "evidence"})
        self.assertEqual(result["repo"], str(self.repo))
        self.assertEqual(result["scope"], Path(scope).as_posix())
        return result["evidence"]

    def test_relocated_references_scope_and_callers(self):
        (self.repo / "lib/Widget Core/untracked.txt").write_text("untracked")
        text = self.collect("./lib/Widget Core/")
        self.assertIn("2|    int café;", text)
        self.assertIn("2 tracked scoped files and 2 test caller files", text)
        self.assertIn("lib/Widget Core.Tests/Check.cs", text)
        self.assertIn("lib/README.md", text)
        self.assertIn("lib/Directory.Build.props", text)
        self.assertIn("docs/rules.md", text)
        self.assertNotIn("unrelated-sibling", text)
        self.assertNotIn("untracked.txt", text)
        self.assertEqual(text.count("===== Review reference "), 4)
        self.assertNotIn("Roslyn cross-file calls", text)

    def test_single_file_and_root(self):
        text = self.collect("lib/Widget Core/Widget.cs")
        self.assertIn("Widget.csproj", text)
        self.assertIn("1 tracked scoped file and", text)
        whole = self.collect(".")
        self.assertIn("unrelated-sibling", whole)
        self.assertEqual(whole.count("===== File "), 9)

    def test_uses_working_copy(self):
        (self.repo / "lib/Widget Core/Widget.cs").write_text("class Changed {}")
        text = self.collect("lib/Widget Core")
        self.assertIn("tracked working-tree changes", text)
        self.assertIn("1|class Changed {}", text)

    def test_rejects_invalid_paths(self):
        for path in ("", "lib", self.repo / "missing", self.home):
            with self.subTest(path=path):
                self.assertIn("Cannot prepare Phase 1 source", self.collect(".", path=path, fail=True))

    def test_rejects_untracked_file(self):
        (self.repo / "untracked.cs").touch()
        self.assertIn("No Git-tracked files", self.collect("untracked.cs", fail=True))

    def test_fails_on_binary_or_linked_source(self):
        file = self.repo / "lib/Widget Core/Widget.cs"
        file.write_bytes(b"not\0text")
        self.assertIn("Binary", self.collect("lib", fail=True))
        file.unlink()
        file.symlink_to(self.repo / "README.md")
        self.assertIn("linked", self.collect("lib", fail=True))
        self.assertIn("linked", self.collect("lib/Widget Core/Widget.cs", fail=True))
