---
name: Backlog
input: Independent cleanup and scope reviews
output: Ordered Stage 1 backlog and first carve handoff
---

Produce a Stage 1 .NET De-slop backlog for the selected phase.

Request:
{{request}}

Phase: {{phase}}

Cleanup findings:
{{PhaseReview.output}}

Scope and behavior review:
{{ScopeReview.output}}

Original evidence:
{{evidence}}

Reviewers can misclassify a finding. Before creating the backlog, apply these gates
against the original evidence:
- A behavior change or design decision appears only under STOP.
- A Phase 2 duplicate needs an actual find-duplicate-methods result. A Phase 2
  complexity row needs a measured CRAP score above 15. When both reports are
  missing, the Phase 2 backlog is empty. List the missing reports and give no carve.
- A proposed test deletion names the exact test and location to change and the
  remaining test that covers its behavior.
- A build or test command is not a baseline result. If results are absent write
  "Baseline: not supplied" and mark any proposed carve pending local baseline.

Consolidate overlapping findings, citing both reviews where they agree. Keep only
evidence-backed, behavior-preserving rows in the active backlog. Split large changes
into single-issue carves that each fit one green commit. Sort by dependency, then
severity. Keep STOP reasons as stated by the reviews. Route deferred test work to
Phase 3. Do not turn missing evidence into a finding or claim any check ran.

Return a Markdown report with the repo, folder, branch, source commit, phase and
baseline status, followed by a backlog table with columns Issue, Location, Severity,
Owner, Evidence, and Verification. Copy the commit from the original evidence, or
write "not supplied" when it is missing. Add STOP or Deferred notes only when needed.
If there is a first
actionable row, give its handoff with the exact change, behavior to preserve, and
the local verification commands. The supervisor owns the baseline `dotnet build
-warnaserror` and `dotnet test`, the zero-warning build before each commit, and
the group test comparison against baseline. When prerequisites for a carve are
missing, name them. If there is no actionable row, say so and explain why.
