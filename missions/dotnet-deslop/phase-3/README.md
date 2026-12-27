# Phase 3 — Tests

Runs the build and test baseline, reviews test anti-patterns, smells, and gaps in parallel, then produces an ordered test cleanup backlog.

From an existing Forge project, set `mission` to this folder's `mission.mcl` and `repo` to the target checkout after Phase 2. Put the tests, exercised production code, and fixtures in `evidence.txt`. Use the playbook's D1 tasks and put the `test-anti-patterns`, `test-smell-detection`, and `test-gap-analysis` skill text and applicable test-analysis references in the corresponding reference files. List deferred test work in `deferred.txt`, or write `None`.

```bash
forge run "$mission" "$(cat supervisor-task.txt)" \
  --input "repo=$repo" \
  --input "evidence=@evidence.txt" \
  --input "deferred=@deferred.txt" \
  --input "anti_patterns_task=@anti-patterns-task.txt" \
  --input "anti_patterns_reference=@anti-patterns-reference.txt" \
  --input "smells_task=@smells-task.txt" \
  --input "smells_reference=@smells-reference.txt" \
  --input "gaps_task=@gaps-task.txt" \
  --input "gaps_reference=@gaps-reference.txt" \
  > phase-3-backlog.md
```
