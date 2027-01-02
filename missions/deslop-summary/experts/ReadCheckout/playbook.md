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

### D3 — Verify the benefit and size each change

Check each proposed action against the numbered source and supplied callers. Queue it
only if it produces a concrete improvement in readability, maintainability or ownership.
State what becomes clearer or easier to change. Drop proposals already implemented,
contradicted by the source, or lacking evidence of a benefit. Briefly account for
these exclusions outside the queue and STOPs.

Keep each action small enough for one green commit. Split oversized work only where
each part has independent value. Keep related edits together and preserve observable
order and side effects. Avoid mechanical extractions, cosmetic changes and a separate
row for every branch or handler just to make the code uniform.

### D4 — Sequence (foundation-first)

Order by **dependency, then severity** — not severity alone. An enabler issue (e.g.
introduce DI) comes before the issues that ride on it (extracting commands, moving owners).
Record the order in the backlog; each phase has its own Discover, so this order is per-phase.

A backlog row **is** an issue. The ordered backlog is the work for this phase.

