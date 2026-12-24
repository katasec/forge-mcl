# .NET De-slop

Run discovery from the [Stage 1 playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md). Each phase produces an ordered backlog. The supervisor applies one behavior-preserving change at a time, builds with `dotnet build -warnaserror`, and compares group test results against the baseline.

## Phase 1 · Structure and idiom

Three reviewers independently check C# idiom, ownership, and code style against a supplied checkout snapshot. The final expert combines their findings into an ordered backlog with source citations and a verification handoff for the first change.

Sign in to Forge and Codex, and install the `csharp-expert` skill. Forge reads the installed skill for the C# reviewer. The default profile uses Codex with `gpt-6.3-astra`.

Prepare a UTF-8 evidence file from the checkout at the revision you want to review. Include the source and resources in scope with repository-relative paths and line numbers, the project and dependency versions, and relevant callers, tests, documentation, and generated output. The report shows gaps when the supplied material is incomplete.

Run from your existing Forge project directory. Replace the mission and evidence paths, repository name, revision, and scope with your own values.

```powershell
forge run "/path/to/dotnet-deslop/mission.mcl" "Review structure and idiom for behavior-preserving cleanup." `
  --input "repo=<repository>" --input "revision=<commit>" --input "scope=<relative path>" `
  --input "evidence=@./checkout-evidence.md"
```

## Later phases

Run `~/progs/forge-mcl/missions/dotnet-deslop/later-phases/mission.mcl` inside the Forge project. Supply the repository, commit, and scope in the request and pass the updated review file with `--input "evidence=@./review.md"`. Include relative paths and line numbers.

| Phase | Evidence |
|---|---|
| `--input phase=2` · Redundancy and complexity | Updated source, findings from `find-duplicate-methods`, coverage and CRAP report |
| `--input phase=3` · Tests | Updated tests and source, coverage or test-gap evidence, and deferred test work |
