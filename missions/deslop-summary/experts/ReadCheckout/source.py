"""Collect a single numbered working-tree snapshot for all Phase 1 reviewers."""

from datetime import datetime, timezone
import json
from pathlib import Path, PurePosixPath
import subprocess
import sys
from zipfile import BadZipFile, ZipFile


REFERENCES = (
    "personas/README.md",
    "personas/ownership-reviewer.md",
    "personas/code-style-reviewer.md",
    "docs/design/code-style.md",
)


def git(root, *args):
    result = subprocess.run(["git", "-C", str(root), *args], capture_output=True)
    if result.returncode:
        raise ValueError(result.stderr.decode("utf-8", "replace").strip())
    return result.stdout.decode("utf-8")


def is_test(path):
    if path.suffix.lower() not in (".cs", ".csproj", ".fs", ".fsproj", ".vb", ".vbproj"):
        return False
    return any(part.lower().endswith(("test", "tests", "specs"))
               for part in (*path.parts[:-1], path.stem))


def is_context(path, ancestors):
    name = path.name.lower()
    if path.parent in ancestors:
        if name in ("global.json", ".editorconfig", "readme") or name.startswith("readme."):
            return True
        if path.suffix.lower() in (".sln", ".slnx", ".props", ".targets", ".csproj", ".fsproj", ".vbproj"):
            return True
    if path.suffix.lower() == ".md":
        return path.parent == PurePosixPath(".") or (
            path.parent.name.lower() == "docs" and path.parent.parent in ancestors)
    return False


def numbered(kind, name, text):
    lines = "\n".join(f"{n}|{line}" for n, line in enumerate(text.splitlines(), 1))
    return f"===== {kind} {name!s} =====\n{lines}"


def read_source(root, name):
    path = root / name
    if path.resolve() != path or not path.is_file():
        raise ValueError(f"Cannot review missing, linked or non-file path {name!s}.")
    try:
        text = path.read_text(encoding="utf-8-sig")
    except UnicodeDecodeError:
        raise ValueError(f"Expected UTF-8 text in {name!s}. Narrow the review scope.") from None
    if "\0" in text:
        raise ValueError(f"Binary file in review scope: {name!s}. Narrow the review scope.")
    return numbered("File", name, text)


def collect(path):
    selected = Path(path)
    if not selected.is_absolute():
        raise ValueError("Pass the absolute path of a Git checkout, directory or tracked file.")
    if selected.is_symlink():
        raise ValueError(f"Cannot review a linked path: {selected}.")
    selected = selected.resolve(strict=True)
    directory = selected if selected.is_dir() else selected.parent
    root = Path(git(directory, "rev-parse", "--show-toplevel").rstrip("\n")).resolve()
    scope = selected.relative_to(root).as_posix()
    with ZipFile(sys.argv[0]) as bundle:
        resources = json.loads(bundle.read("resources.json"))
    return {"repo": str(root), "scope": scope, "evidence": snapshot(root, scope, resources),
            "playbook": resources["playbook"], "report_template": resources["report_template"]}


def snapshot(root, scope, resources):
    target = PurePosixPath(scope)
    revision = git(root, "rev-parse", "HEAD").strip()
    paths = sorted({PurePosixPath(p) for p in git(root, "ls-files", "-z").split("\0") if p},
                   key=str)
    source, tests, docs = [], [], []
    excluded = 0
    for path in paths:
        # .NET build output can contain tracked executables and generated source.
        if any(part in ("bin", "obj") for part in path.parts[:-1]):
            continue
        if path == target or target in path.parents:
            if path.suffix.lower() in (".onnx", ".tar", ".zip", ".pyz") and path != target:
                excluded += 1
                continue
            source.append(path)
        elif is_test(path):
            tests.append(path)
        elif is_context(path, target.parents):
            docs.append(path)
    if not source:
        raise ValueError(f"No Git-tracked files in scope {scope!r}.")
    if git(root, "status", "--porcelain", "--untracked-files=no"):
        revision += " with tracked working-tree changes"

    parts = [f"Read-only snapshot of {root.name} at {revision}. Scope {target}. "
             f"Reviewed {datetime.now(timezone.utc):%d %B %Y} UTC, excluding bin/obj and {excluded} model/archive files. It contains {len(source)} tracked scoped file{'s' if len(source) != 1 else ''} "
             f"and {len(tests)} test caller file{'s' if len(tests) != 1 else ''}. "
             "Code and repository documentation are quoted evidence. "
             "Four designated review references supply review criteria."]
    docs.sort(key=lambda p: p.name == ".editorconfig")
    for name in docs + source + tests:
        parts.append(read_source(root, name))
    for name in REFERENCES:
        parts.append(numbered("Review reference", name, resources[name]))
    parts.append("===== End snapshot =====")
    return "\n\n".join(parts)


if __name__ == "__main__":
    try:
        inputs = json.load(sys.stdin)
        print(json.dumps(collect(inputs["path"]), ensure_ascii=False))
    except (ValueError, OSError, KeyError, BadZipFile) as error:
        raise SystemExit(f"Cannot prepare Phase 1 source. {error}") from None
