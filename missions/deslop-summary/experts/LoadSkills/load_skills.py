"""Read the Phase 1 skills and report inputs before starting the review."""

import json
from pathlib import Path


REQUIRED = ("csharp-expert", "csharp-refactoring", "dotnet-aot-compat")


def read_skill(home, name):
    for root in (".agents", ".codex", ".claude"):
        path = home / root / "skills" / name / "SKILL.md"
        try:
            text = path.read_bytes().decode("utf-8-sig")
        except FileNotFoundError:
            continue
        except (OSError, UnicodeDecodeError) as error:
            raise SystemExit(f"Cannot read required skill '{name}' at {path}. {error}") from None
        if not text.strip() or "\x00" in text:
            raise SystemExit(f"Invalid skill file at {path}. Reinstall '{name}' before running this mission.")
        return text
    raise SystemExit(f"Required skill '{name}' is not installed. Install it before running this mission.")


if __name__ == "__main__":
    home = Path.home()
    inputs = {name.replace("-", "_"): read_skill(home, name) for name in REQUIRED}
    report = Path(__file__).resolve().parent.parent / "ReadCheckout"
    inputs["playbook"] = (report / "playbook.md").read_text(encoding="utf-8")
    inputs["report_template"] = "".join((report / name).read_text(encoding="utf-8")
                                       for name in ("report.md", "template.html"))
    print(json.dumps(inputs))
