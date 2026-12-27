---
name: CleanupBacklog
input: Three independent Phase 2 tables
output: Ordered Phase 2 Markdown backlog
---

{{task}}

Work only from these supplied reports, without tools. Return only the backlog. A STOP requires an observable behavior change or design decision. Keep safe extractions in the queue. Deduplicate STOPs as well, retaining every reason verbatim. Distinct policies must stay distinct.

### D2 — Merge + dedupe

Parallel lenses overlap. Collapse any issue flagged by more than one lens into a single
row and note all lenses on it (e.g. `style+idiom`). One defect = one row.

### D3 — Split oversized issues

Every row must be **one-carve-sized** — describable in a sentence, landable in one green
commit. An issue too big for that (e.g. "decompose the god-file") is campaign-sized: break
it into per-unit carves (one command/class at a time) as sub-rows.

### D4 — Sequence (foundation-first)

Order by **dependency, then severity** — not severity alone. An enabler issue (e.g.
introduce DI) comes before the issues that ride on it (extracting commands, moving owners).
Record the order in the backlog; each phase has its own Discover, so this order is per-phase.

A backlog row **is** an issue. The ordered backlog is the work for this phase.

## duplicates.md

{{DuplicateReview.output}}

## coverage.md

{{ComplexityReview.output}}

## simplicity.md

{{SimplicityReview.output}}
