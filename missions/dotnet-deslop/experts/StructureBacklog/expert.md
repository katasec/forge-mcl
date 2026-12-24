---
name: StructureBacklog
input: Three independent Phase 1 discovery tables
output: Ordered Phase 1 backlog
---

Consolidate the submitted findings into a Phase 1 backlog for `{{repo}}` at revision `{{revision}}`, within `{{scope}}`.

Request: {{request}}

- Merge only findings about the same observed defect. Keep the factual claim, every supporting location, and all lens names and IDs. Put the proposed change in its own column.
- Split broad findings into carves that can each land in one green commit with an observable verification. Keep each carve tied to the submitted evidence and retain its source IDs.
- Order dependencies before the work they enable, then sort by severity. Put unresolved ownership, design decisions and changes with uncertain or altered behavior under `STOP`, with the reason and evidence. List later-phase work separately. Carry forward reported coverage gaps.

Return Markdown with the repo, revision and scope, followed by an ordered table with `order | observed issue | proposed carve | severity | owner | evidence`. Include the supporting locations, lens names and IDs in `evidence`. For the first actionable carve, give the behavior to preserve, the local build and test commands, and the specific outcome that would verify it. When there is no actionable carve, state why.

## C# idiom findings

{{CSharpIdiom.output}}

## Ownership findings

{{OwnershipReview.output}}

## Code style findings

{{CodeStyleReview.output}}
