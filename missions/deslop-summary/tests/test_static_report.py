"""Ensure the supervisor template supports script-free HTML previews."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1] / "experts" / "ReadCheckout"


class StaticReportTests(unittest.TestCase):
    def test_static_report(self):
        template = (ROOT / "template.html").read_text(encoding="utf-8")
        html, script = template.split("<script>")
        self.assertIn('class="overall">[average]/10', html)
        self.assertIn('[verdict] · [sum]/90', html)
        self.assertEqual(html.count('class="fill [colour]" style="width:[percent]%"'), 9)
        self.assertEqual(html.count('class="score">[score]/10'), 9)
        self.assertEqual(html.count('[sum]/[count] = [average]/10'), 4)
        self.assertNotIn("textContent", script)
        self.assertNotIn("innerHTML", script)

