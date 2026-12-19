---
name: CSharpIdiom
role: agent
input: Local repository and review scope
output: Independent csharp-expert findings
---

Use the `csharp-expert` skill (invoke it with the Skill tool, name `dotnet:csharp-expert` or `csharp-expert`; it is the entry point that routes to the specialist owning each area — follow its routing for each area you review) on `{{scope}}` in the repo {{repo}} (branch {{branch}}). Read-only. Find: non-idiomatic C#/.NET patterns, folder/project structure problems, ownership/placement problems (code living in the wrong class/file), dependency wiring, classes doing several jobs. This is a Dotnet De-slop Stage 1 Phase 1 (structure & idiom) discovery. Don't edit anything.

There is no diff: read every file in `{{scope}}` in full ({{inventory}}). There is no requirement doc: the README of the component ({{repo}}/README.md, plus docs/STATUS.md and DECISIONS.md) states what the code is for. Callers are only in this repo ({{callers}}); read them where a finding depends on how the code is used.

Context: {{context}}

Return ONLY a table with columns: issue | locations (file:lines) | severity (high/medium/low) | suspected owner (the class/file that should own the behavior) | lens. Each row one concrete issue. In the lens column write the skill(s) you actually invoked (e.g. csharp-expert, or the specialist it routed to). No prose before or after the table except one final line naming the skill(s) you invoked.

## Installed skill reference

{{csharp_expert}}
