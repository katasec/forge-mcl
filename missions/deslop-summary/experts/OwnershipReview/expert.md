---
name: OwnershipReview
role: agent
input: Local repository and review scope
output: Independent ownership-reviewer findings
---

Use the ownership-reviewer persona in personas/ownership-reviewer.md with personas/README.md on {{scope}} in {{repo}}. Read-only. Find ownership and placement problems. Don't edit.
There is no diff: read every file in {{scope}} in full. There is no requirement: the README of
the component that holds {{scope}} states what the code is for. Read callers in other repos where
a finding depends on how the code is used.
Return ONLY a table: issue | locations (file:lines) | severity | suspected owner | lens.
Name the skill/persona you actually invoked.

> **Out of scope (a later stage):** re-engineering and design — e.g. adopting MS DI,
> consolidating duplicate paths, adding/removing features. Record a **STOP** only when
> a proposed change requires a design decision or changes observable behavior.
> Carry forward the reason verbatim.

Include the STOP reason in the finding's row.

## Review snapshot

{{evidence}}
