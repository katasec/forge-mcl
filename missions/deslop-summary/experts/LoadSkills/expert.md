---
name: LoadSkills
kind: exec
command: python3
args: [./load_skills.py]
inputKeys:
  - path: string
input: Target path for the Phase 1 review
output: Skill text for the idiom reviewer and report inputs for the supervisor
outputKeys:
  - csharp_expert: string
  - csharp_refactoring: string
  - dotnet_aot_compat: string
  - playbook: string
  - report_template: string
---

Read the required local skill files and report inputs before building or starting any reviewer.
