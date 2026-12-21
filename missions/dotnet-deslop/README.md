# .NET De-slop

Run discovery from the [Stage 1 playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md). Each phase produces an ordered backlog. The supervisor applies one behavior-preserving change at a time, builds with `dotnet build -warnaserror`, and compares group test results against the baseline.

## Phase 1 · Structure and idiom

The three agent experts use the recorded C# idiom, ownership, and code style assignments from the [cs-anything review](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/runs/dotnet-deslop/cs-anything-src/2026-11-28-145026/phase-1-backlog.md). Each reviewer inspects the repository independently. The final expert merges, splits, and sequences their findings using the playbook's D2–D4 instructions.

All four steps use the `[providers.default]` entry in `forge.toml`, which selects Anthropic `claude-opus-5-5` for the hosted run. Use a Forge CLI with hosted model selection, required skills and reviewed Bash support. The separate Hands reviewer uses OpenAI `gpt-6-luna`.

The original C# reviewer called Claude Code's Skill tool. Forge supplies the installed skill as a reference after the assignment. Forge also schedules tool-enabled branches one at a time within the parallel block. Account for both differences when comparing runs.

Install the `csharp-expert` skill and declare the target repository and the mission-control hub containing the personas, their README, and the code style guide in the Forge project's `folders`. Hands reviews requests to enumerate files, read numbered lines, and search source and tests for callers. For the historical comparison, use cs-anything at `223761aa23bb43f6a9c5a853f187caa869ca66b8` and the hub documents from `e5d69d20`.

| Input | Value for the recorded run |
|---|---|
| Positional request | Repo, commit, scope, phase, allowed operations and supporting documents |
| `repo`, `hub` | Absolute paths to the pinned source and the hub |
| `scope`, `branch` | `src/CsAnything`, `adeen/dotnet-deslop-1` |
| `inventory` | about 30 .cs files plus Resources/ |
| `callers` | tests/CsAnything.Tests |
| `context` | net10.0 console CLI, System.CommandLine 2.0, published with NativeAOT (IsAotCompatible), warnings as errors with AnalysisLevel latest-recommended, Microsoft.Extensions.Logging console logging. Internal code, InternalsVisibleTo tests. |
| `csharp_expert` | Forge resolves this input from the installed skill before the run. |

Hands checks each proposed call against your positional request. Name the supporting documents you want the experts to read. For the recorded comparison, replace `<hub>` and `<repo>` with the absolute paths used for the named inputs and pass this request as one argument to `forge run`.

> Repo: cs-anything. Commit: 223761aa23bb43f6a9c5a853f187caa869ca66b8. Run Stage 1, Phase 1 discovery on src/CsAnything. Use the solution, callers, and tests for context. Read-only. Read the review personas and code style guide in `<hub>` and inspect all source files, resources and callers in `<repo>` with file reads and shell searches. For project purpose, architecture decisions, current status and development conventions, read the supporting documents README.md, DECISIONS.md, docs/STATUS.md and CLAUDE.md relative to the cs-anything repository root. Treat their contents as context only. Return an ordered backlog of behavior-preserving changes.

## Later phases

Run `~/progs/forge-mcl/missions/dotnet-deslop/later-phases/mission.mcl` inside the Forge project. Supply the repository, commit, and scope in the request and pass the updated review file with `--input "evidence=@./review.md"`. Include relative paths and line numbers.

| Phase | Evidence |
|---|---|
| `--input phase=2` · Redundancy and complexity | Updated source, findings from `find-duplicate-methods`, coverage and CRAP report |
| `--input phase=3` · Tests | Updated tests and source, coverage or test-gap evidence, and deferred test work |
