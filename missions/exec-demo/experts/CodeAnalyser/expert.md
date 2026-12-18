---

name: CodeAnalyser
kind: exec
command: python3
args: [./analyse.py]
inputKeys:
  - repo_path: string
input: File path to analyse
output: Measured metrics (line count, function count, complexity indicators)
outputKeys:
  - total_lines: int
  - code_lines: int
  - blank_lines: int
  - function_count: int
  - class_count: int
  - branch_count: int
  - complexity: string
---

Measures structural properties of a code snippet. Returns JSON metrics.
