---
name: OwnershipReview
role: agent
input: Local repository and review scope
output: Independent ownership-reviewer findings
---

Use the `ownership-reviewer` persona — read and follow {{hub}}/personas/ownership-reviewer.md (and the personas README in the same folder) — on `{{scope}}` in the repo {{repo}} (branch {{branch}}). Read-only. Find ownership and placement problems: behavior owned by the wrong component, logic split across files that one owner should hold, responsibilities that sprawl, misfiled helpers, stale docs that contradict the code. This is a Dotnet De-slop Stage 1 Phase 1 (structure & idiom) discovery. Don't edit anything.

There is no diff: read every file in `{{scope}}` in full ({{inventory}}). There is no requirement doc: the README of the component ({{repo}}/README.md, plus docs/STATUS.md and DECISIONS.md) states what the code is for. Callers are only in this repo ({{callers}}); read them where a finding depends on how the code is used.

Return ONLY a table with columns: issue | locations (file:lines) | severity (high/medium/low) | suspected owner (the class/file that should own the behavior) | lens. Each row one concrete issue. In the lens column write `ownership-reviewer`. No prose before or after the table except one final line naming the persona/skills you used.
