# .NET De-slop

Run the discovery step from the [Stage 1 .NET playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md). Each run takes one phase of one scoped review and returns a backlog in dependency order.

| Phase | Include in the review file |
|---|---|
| 1. Structure and idiom | Complete scoped source files, their component README, and relevant callers. |
| 2. Redundancy and complexity | The updated source, findings from the `find-duplicate-methods` skill, and the coverage and CRAP report. |
| 3. Tests | The updated tests, source they cover, coverage or test-gap evidence, and any test work deferred from Phases 1 or 2. |

Include relative paths and line numbers with the source. Supply the repository, commit,
and scope in the run request. Forge sends the evidence and the installed skill text to the
hosted mission. Phase 1 uses the three playbook lenses independently and checks the
required local skill before opening a conversation.

```powershell
cd ~/forge-projects/dotnet-deslop
forge run ~/progs/forge-mcl/missions/dotnet-deslop/mission.mcl "Repo: cs-anything. Commit: 223761a. Scope: src/CsAnything." --input "evidence=@./cs-anything-223761a-evidence.md"
```

Run Phase 1 using a Forge CLI build that supports the package's required skills. Its
required skill is `csharp-expert`. The Phase 1 entry is set up for the C# library
replay. The manual playbook also invokes `dotnet-webapi` for applicable Web API scopes.

For Phases 2 and 3, use `~/progs/forge-mcl/missions/dotnet-deslop/later-phases/mission.mcl`
with `--input phase=2` or `--input phase=3` and the corresponding evidence from the table.

Run discovery once per phase. Use the backlog locally to address one issue at a time, building with `dotnet build -warnaserror` before each commit and comparing group test results against the baseline. Verify the existing backlog before moving on to the next phase with fresh evidence. The mission reads the supplied evidence and produces the backlog. The local supervisor runs the skills, build, tests, and Git commands.
