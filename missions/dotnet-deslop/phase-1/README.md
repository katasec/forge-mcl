# Phase 1 — Structure and idiom

Converts Phase 1 of the [manual playbook](https://github.com/katasec/mission-control-language/blob/main/docs/playbooks/dotnet-deslop.md) into a mission. It runs the build and test baseline, reviews C# idiom, ownership, and style in parallel, then consolidates the three reports into an ordered Markdown backlog.

Use Forge 0.72.1 or later, a signed-in Codex CLI, Python 3, and the target's .NET SDK. Install the three skills listed in [`forge.skills.json`](forge.skills.json).

From an existing Forge project, set `mission` to the path to this sample's `mission.mcl` and `repo` to the target checkout. Put the scoped source, relevant callers, and review references in `evidence.txt`. Save the supervisor assignment and each reviewer assignment in the task files below.

```bash
forge run "$mission" "$(cat supervisor-task.txt)" \
  --input "repo=$repo" \
  --input "evidence=@evidence.txt" \
  --input "idiom_task=@idiom-task.txt" \
  --input "ownership_task=@ownership-task.txt" \
  --input "style_task=@style-task.txt" \
  > phase-1-backlog.md
```

The reviewers receive the baseline output as their user message. Each `task:` binding renders that reviewer's assignment in its expert Markdown. The consolidation expert renders the supervisor assignment and each reviewer's output in its Markdown.
