"""Rebuild the compact Forge asset after changing the collector or report template."""
import json
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED, ZIP_LZMA

root = Path(__file__).resolve().parents[1] / "experts/ReadCheckout"
with ZipFile(root / "references.zip") as archive:
    resources = {name: archive.read(name).decode() for name in archive.namelist()}
resources["playbook"] = (root / "playbook.md").read_text(encoding="utf-8")
resources["report_template"] = "".join((root / name).read_text(encoding="utf-8")
                                       for name in ("report.md", "template.html"))
with ZipFile(root / "checkout.pyz", "w") as archive:
    archive.writestr(ZipInfo("__main__.py"), (root / "source.py").read_bytes(), ZIP_DEFLATED, 9)
    archive.writestr(ZipInfo("resources.json"), json.dumps(resources, ensure_ascii=False), ZIP_LZMA)
