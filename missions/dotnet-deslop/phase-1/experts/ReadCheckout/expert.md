---
name: ReadCheckout
kind: exec
command: python3
args: [./source.py]
inputKeys:
  - path: string
input: Absolute path to a Git checkout, directory or tracked file
output: Git root, relative scope and the shared numbered source snapshot
outputKeys:
  - repo: string
  - scope: string
  - evidence: string
---

Read the scoped working tree and prepare the shared source snapshot before review.
