# Phase 1 · C# structure and idiom

Pass one absolute path to a Git checkout, a directory inside it or a tracked file. The mission derives the scope and Git root automatically. The mission collects numbered source, runs the build and tests, then runs three reviews in parallel. The supervisor checks the findings against the source and returns an ordered Markdown backlog. Behavior changes and design decisions appear separately as STOPs.

## Run from PowerShell

```powershell
$repo = (Resolve-Path ./my-repo).Path
$mission = "ghcr.io/katasec/forge-mission-dotnet-deslop-phase-1:0.6.0"

# Whole repository
forge run $mission $repo --project ./forge.project.json > phase-1-backlog.md

# One component
forge run $mission "$repo/src/MyProject" --project ./forge.project.json > component-backlog.md
```

The mission reads tracked working files, including local edits. It includes repository documentation, relevant parent build files and conventionally named .NET test sources and projects even outside the scope. Untracked files and external repositories are excluded. Missing, linked, binary or non-UTF-8 files in the selected set stop collection. Source may appear in Forge history and verbose logs.

## Prerequisites

Use an existing Forge project, Forge CLI (tested with 0.72.1), a signed-in Codex CLI, Git, Python 3 and the target .NET SDK. The mission runs `dotnet build -warnaserror` and `dotnet test` at the checkout root. Install csharp-expert, csharp-refactoring and dotnet-aot-compat for the account running Forge. The mission checks each skill’s SKILL.md under ~/.agents/skills, ~/.codex/skills and ~/.claude/skills in that order. Missing or invalid files stop the run before the build.

The mission bundles the four review references from mission-control-language revision 673078a66f45fbd25000b206b79089d85ec22b81. It needs no external evidence file or Roslyn index.
