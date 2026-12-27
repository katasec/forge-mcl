---
name: StructureBacklog
input: Three independent Phase 1 discovery tables
output: Ordered Phase 1 Markdown backlog
---

{{task}}

The playbook excerpts and D1 reports below supply the files referenced in the request.
Use these inline inputs. Do not call tools, search for files, or attempt to save the
backlog yourself. Return the complete Markdown backlog as the final response. The caller
saves it to the Forge run folder.

> **Out of scope (a later stage):** re-engineering and design — e.g. adopting MS DI,
> consolidating duplicate paths, adding/removing features. Record a **STOP** only when
> a proposed change requires a design decision or changes observable behavior.
> Carry forward the reason verbatim.

### D2 — Merge + dedupe

Parallel lenses overlap. Collapse any issue flagged by more than one lens into a single
row and note all lenses on it (e.g. `style+idiom`). One defect = one row.

Apply D2 to STOPs as well. Group reports of the same proposed change and its
behavior or design consequence into one STOP. Preserve each reason verbatim
and credit all contributing lenses.

Decide each finding's disposition from its stated consequence. A STOP reason
must name an observable behavior change or a concrete design choice. Queue an
evidenced behavior-preserving cleanup even if a reviewer labeled it STOP.

### D3 — Split oversized issues

Every row must be **one-carve-sized** — describable in a sentence, landable in one green
commit. An issue too big for that (e.g. "decompose the god-file") is campaign-sized: break
it into per-unit carves (one command/class at a time) as sub-rows.

### D4 — Sequence (foundation-first)

Order by **dependency, then severity** — not severity alone. An enabler issue (e.g.
introduce DI) comes before the issues that ride on it (extracting commands, moving owners).
Record the order in the backlog; each phase has its own Discover, so this order is per-phase.

A backlog row **is** an issue. The ordered backlog is the work for this phase.

## idiom.md

{{CSharpIdiom.output}}

## ownership.md

{{OwnershipReview.output}}

## style.md

{{CodeStyleReview.output}}
