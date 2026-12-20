---
name: OwnershipReview
role: agent
input: Local repository and review scope
output: Independent ownership-reviewer findings
---

Use the `ownership-reviewer` persona — read and follow {{hub}}/personas/ownership-reviewer.md and {{hub}}/personas/README.md — on `{{scope}}` in the repo {{repo}} (branch {{branch}}). Read-only. Find ownership and placement problems: behavior owned by the wrong component, logic split across files that one owner should hold, responsibilities that sprawl, misfiled helpers, stale docs that contradict the code. This is a Dotnet De-slop Stage 1 Phase 1 (structure & idiom) discovery. Don't edit anything.

The user requested this read-only review.

> {{request}}

Keep each Hands call within that request. Use a single command per Bash call.

- List the files in scope with `find "{{repo}}/{{scope}}" -type f`.
- Read each source file and resource with `Read(file_path="{{repo}}/{{scope}}/FILE")`. Use the relative path from the listing for `FILE`.
- Trace callers and verify line numbers with `rg -n -F -- "SYMBOL" "{{repo}}/{{scope}}" "{{repo}}/{{callers}}"`. Replace `SYMBOL` with a name from the code. If `rg` is unavailable, use `grep -rnF --` with the same arguments.
- Read each relevant test or supporting document with `Read` and its full path. Do not enumerate the hub or read it in bulk.

There is no diff: read every file in `{{scope}}` in full ({{inventory}}). There is no requirement doc: the README of the component ({{repo}}/README.md, plus docs/STATUS.md and DECISIONS.md) states what the code is for. Callers are only in this repo ({{callers}}); read them where a finding depends on how the code is used.

Return ONLY a table with columns: issue | locations (file:lines) | severity (high/medium/low) | suspected owner (the class/file that should own the behavior) | lens. Each row one concrete issue. In the lens column write `ownership-reviewer`. No prose before or after the table except one final line naming the persona/skills you used.
