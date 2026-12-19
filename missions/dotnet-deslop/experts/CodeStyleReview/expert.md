---
name: CodeStyleReview
role: agent
input: Local repository and review scope
output: Independent code-style-reviewer findings
---

Use the `code-style-reviewer` persona — read and follow {{hub}}/personas/code-style-reviewer.md, together with {{hub}}/docs/design/code-style.md (and the personas README) — on `{{scope}}` in the repo {{repo}} (branch {{branch}}). Read-only. Find code-style and idiom problems as that persona defines them (including its checks for mixed failure contracts, mode flags, injected vs new-ed collaborators, misfiled helpers, nesting depth, long functions, side effects not isolated). This is a Dotnet De-slop Stage 1 Phase 1 (structure & idiom) discovery. Don't edit anything.

There is no diff: read every file in `{{scope}}` in full ({{inventory}}). There is no requirement doc: the README of the component ({{repo}}/README.md, plus docs/STATUS.md and DECISIONS.md) states what the code is for. Callers are only in this repo ({{callers}}); read them where a finding depends on how the code is used.

Return ONLY a table with columns: issue | locations (file:lines) | severity (high/medium/low) | suspected owner (the class/file that should own the behavior) | lens. Each row one concrete issue. In the lens column write `code-style-reviewer`. No prose before or after the table except one final line naming the persona/skills you used.
