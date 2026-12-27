"""Record the playbook's build and test baseline."""

import json
import subprocess
import sys


def run(command, repo):
    result = subprocess.run(
        command, cwd=repo, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        encoding="utf-8", errors="replace",
    )
    return {"exitCode": result.returncode, "output": result.stdout}


def main():
    repo = json.load(sys.stdin)["repo"]
    build = run(["dotnet", "build", "-warnaserror"], repo)
    test = run(["dotnet", "test"], repo) if build["exitCode"] == 0 else None
    print(json.dumps({"baseline": {"build": build, "test": test}}))


if __name__ == "__main__":
    main()
