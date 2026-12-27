---
name: RunBaseline
kind: exec
command: python3
args: [./baseline.py]
timeout: 15m
inputKeys:
  - repo: string
input: Path to the target repository
output: Build and test baseline
outputKeys:
  - baseline: object
---

Run the playbook's build and test baseline once in the target repository.
