---
name: CleanupBacklog
input: Three independent Phase 3 tables and deferred test work
output: Ordered Phase 3 Markdown backlog
---

{{task}}

Use only the supplied material and return only the backlog.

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

## Deferred test work

{{deferred}}

## anti_patterns.md

{{AntiPatternReview.output}}

## smells.md

{{SmellReview.output}}

## gaps.md

{{GapReview.output}}
