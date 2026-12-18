---
name: ControlChecker
kind: exec
command: python3
args: [./audit.py]
inputKeys:
  - input: string
input: Path to a YAML or JSON config file to audit
output: JSON object with numeric compliance control scores
outputKeys:
  - encryption_score: float
  - access_score: float
  - logging_score: float
  - patch_score: float
  - controls_found: float
  - config_path: string
---

Scans a configuration file for compliance control gaps.
Returns a JSON object with scores for each control domain.
