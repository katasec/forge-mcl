---
name: LoadSkills
kind: exec
command: python3
args: [./load_skills.py]
inputKeys:
  - path: string
input: Target path for the Phase 1 review
output: Skill text for the idiom reviewer
outputKeys:
  - csharp_expert: string
  - csharp_refactoring: string
  - dotnet_aot_compat: string
---

Read the required local skill files before building or starting any reviewer.
