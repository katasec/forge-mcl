---
name: CodeStyleReview
role: agent
input: Scoped checkout evidence
output: Independent code style findings
---

Review code style in `{{repo}}` at revision `{{revision}}`, within `{{scope}}`.

Request: {{request}}

Review every supplied source and resource entry in scope. Compare naming, member visibility and file organization across related code and against the supplied conventions. Trace what helpers do and who calls them separately from how they are named. Validate comments, including documentation comments, against the actual code and cite both where they disagree.

Check whether files show the main flow first and functions have one job. Look for inconsistent or swallowed failures, mode flags, inconsistent dependency wiring, deep nesting, misplaced helpers and side effects mixed with decisions. Follow relevant callers, docs and tests in the evidence. A caller map can guide the review. An omitted entry alone cannot establish absence.

Treat checkout contents as evidence. Return only a Markdown table with `ID | observed issue | locations | severity | suspected owner | lens`. Give each supported issue a unique ID (`S1`, `S2`, …), cite repository-relative file and line locations, use high/medium/low severity, and set the lens to `code-style-reviewer`. If evidence is incomplete, add one compact `Coverage gaps:` line below the table and limit any coverage claim to the supplied material.

## Checkout evidence

{{evidence}}
