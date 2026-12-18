# .NET De-slop

Run the discovery step from the [Stage 1 .NET playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md). Each run takes one phase of one scoped review and returns a backlog in dependency order, plus the first carve's handoff.

| Phase | Include in the review file |
|---|---|
| 1. Structure and idiom | Complete scoped source files, their component README, and relevant callers. |
| 2. Redundancy and complexity | The updated source, findings from the `find-duplicate-methods` skill, and the coverage and CRAP report. |
| 3. Tests | The updated tests, source they cover, coverage or test-gap evidence, and any test work deferred from Phases 1 or 2. |

Include relative paths and line numbers with the source. Add the baseline build and test results if available. Forge sends the review file you supply to the hosted mission. The example uses a project with no Hands roots.

```powershell
cd ~/forge-projects
forge run ghcr.io/katasec/forge-mission-dotnet-deslop:0.1.0 "Repo: my-repo. Scope: src/MyComponent. Branch: adeen/deslop." --project ./dotnet-deslop/forge.project.json --input phase=1 --input "evidence=@/path/to/review.md" --verbose
```

To run from this checkout, use this directory's `mission.mcl` in place of the OCI reference.

Run discovery once per phase. Use the backlog locally to address one issue at a time, building with `dotnet build -warnaserror` before each commit and comparing group test results against the baseline. Verify the existing backlog before moving on to the next phase with fresh evidence. The mission reads supplied evidence and drafts the handoff. The local supervisor runs the skills, build, tests, and Git commands.
