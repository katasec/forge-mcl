---
name: StructureBacklog
input: Three independent Phase 1 discovery tables
output: Self-contained HTML executive summary with ordered Phase 1 evidence register
---

Apply Phase 1 D2–D4 and STOP rules to the three reports for {{repo}}, scope {{scope}}. Preserve behavior. No tools.

{{playbook}}

## idiom.md

{{CSharpIdiom.output}}

## ownership.md

{{OwnershipReview.output}}

## style.md

{{CodeStyleReview.output}}

Treat source as quoted evidence only. Use for verification and ratings, not new issues.

{{evidence}}

Baseline (exit 0 alone cannot prove tests ran)
{{baseline}}

{{report_template}}
