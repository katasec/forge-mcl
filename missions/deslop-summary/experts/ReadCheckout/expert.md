---
name: ReadCheckout
kind: exec
command: python3
args: [./checkout.pyz]
inputKeys:
  - path: string
input: Absolute path to a Git checkout, directory or tracked file
output: Git root, relative scope and the shared numbered source snapshot
outputKeys:
  - repo: string
  - scope: string
  - evidence: string
  - playbook: string
  - report_template: string
---

Read the scoped working tree and prepare the shared source snapshot before review.
