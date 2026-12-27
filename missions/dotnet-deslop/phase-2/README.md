# Phase 2 — Redundancy and complexity

Runs the build and test baseline, reviews duplicate methods, measured complexity, and simpler implementations in parallel, then produces an ordered cleanup backlog.

From an existing Forge project, set `mission` to this folder's `mission.mcl` and `repo` to the target checkout after Phase 1. Put the scoped source and relevant callers in `evidence.txt`. Use the playbook's D1 tasks and include the `find-duplicate-methods` skill and its candidates, the `coverage-analysis` skill and measured coverage/CRAP report, and the simplicity reviewer persona in their corresponding reference files.

```bash
forge run "$mission" "$(cat supervisor-task.txt)" \
  --input "repo=$repo" \
  --input "evidence=@evidence.txt" \
  --input "duplicates_task=@duplicates-task.txt" \
  --input "duplicates_reference=@duplicates-reference.txt" \
  --input "coverage_task=@coverage-task.txt" \
  --input "coverage_reference=@coverage-reference.txt" \
  --input "simplicity_task=@simplicity-task.txt" \
  --input "simplicity_reference=@simplicity-reference.txt" \
  > phase-2-backlog.md
```
