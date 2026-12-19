# .NET De-slop

Run the discovery step from the [Stage 1 .NET playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md). Each run takes one phase of one scoped review and returns a backlog in dependency order, plus the first carve's handoff.

| Phase | Include in the review file |
|---|---|
| 1. Structure and idiom | Complete scoped source files, their component README, and relevant callers. |
| 2. Redundancy and complexity | The updated source, findings from the `find-duplicate-methods` skill, and the coverage and CRAP report. |
| 3. Tests | The updated tests, source they cover, coverage or test-gap evidence, and any test work deferred from Phases 1 or 2. |

Include the source commit, relative paths, and line numbers with the source. Add the baseline build and test results if available. Forge sends the review file you supply to the hosted mission.

Run the checked-out mission from the Forge project folder:

```powershell
cd ~/forge-projects/dotnet-deslop
forge run ~/progs/forge-mcl/missions/dotnet-deslop/mission.mcl "Repo: forge-mcl. Scope: src/ForgeMission.Cli/Commands/RunInputs.cs. Branch: main." --input phase=1 --input "evidence=@./forge-mcl-review.md"
```

For a saved comparison, create a directory before running the command:

```powershell
$run = New-Item -ItemType Directory -Path "findings/dotnet-deslop/forge-mcl/$(Get-Date -Format 'yyyy-MM-dd-HHmmss-fff')" -ErrorAction Stop
```

Append `> "$($run.FullName)/phase-1-mission.md" 2> "$($run.FullName)/phase-1-forge.log"` to the run command.
The report contains the final Markdown answer. The log contains the Forge conversation ID.
Save the corresponding manual pass as `phase-1-manual.md` in the same folder.

The published mission is available at `ghcr.io/katasec/forge-mission-dotnet-deslop:0.1.0`.

Run discovery once per phase. Use the backlog locally to address one issue at a time, building with `dotnet build -warnaserror` before each commit and comparing group test results against the baseline. Verify the existing backlog before moving on to the next phase with fresh evidence. The mission reads supplied evidence and drafts the handoff. The local supervisor runs the skills, build, tests, and Git commands.
