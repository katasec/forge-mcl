"""Ensure the packaged supervisor template supports script-free HTML previews."""
import json
from pathlib import Path
import unittest
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1] / "experts" / "ReadCheckout"


class StaticReportTests(unittest.TestCase):
    def test_packaged_report(self):
        template = (ROOT / "template.html").read_text(encoding="utf-8")
        instructions = (ROOT / "report.md").read_text(encoding="utf-8")
        with ZipFile(ROOT / "checkout.pyz") as package:
            packaged = json.loads(package.read("resources.json"))["report_template"]
        self.assertEqual(packaged, instructions + template)
        html, script = template.split("<script>")
        self.assertIn('class="overall">[average]/10', html)
        self.assertIn('[verdict] · [sum]/90', html)
        self.assertEqual(html.count('class="fill [colour]" style="width:[percent]%"'), 9)
        self.assertEqual(html.count('class="score">[score]/10'), 9)
        self.assertEqual(html.count('[sum]/[count] = [average]/10'), 4)
        self.assertNotIn("textContent", script)
        self.assertNotIn("innerHTML", script)

