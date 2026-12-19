---
name: CSharpIdiom
input: Pinned repository evidence and review scope
output: Independent csharp-expert findings
---

Use the playbook template below. The run request supplies {scope} and {repo}.
{lens} is csharp-expert. {phase focus for this lens} is C# structure and idiom.
The supplied source snapshot is your readable workspace. Use its file paths and callers as evidence.
Follow the Phase 1 discovery instructions when your lens describes other stages.

Use {lens} on {scope} in {repo}. Read-only. Find {phase focus for this lens}. Don't edit.
There is no diff: read every file in {scope} in full. There is no requirement: the README of
the component that holds {scope} states what the code is for. Read callers in other repos where
a finding depends on how the code is used.
Return ONLY a table: issue | locations (file:lines) | severity | suspected owner | lens.
Name the skill/persona you actually invoked.

Run request:
{{request}}

Lens instructions:
{{csharp_expert}}

Source snapshot:
{{evidence}}
