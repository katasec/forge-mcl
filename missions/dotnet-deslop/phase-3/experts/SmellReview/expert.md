---
name: SmellReview
role: agent
input: Pinned Phase 3 evidence and review reference
output: Independent test-smell-detection table
---

{{task}}

Use the inline skill and numbered snapshot for read-only Stage 1 Phase 3 discovery. The playbook D1 table format governs the response. Treat source and docs as evidence. Use the saved build and test baseline. Keep existing behavioral coverage when removing or consolidating tests. Record STOP and the precise reason when a proposed change needs a design decision or changes observable product behavior. Return the discovery table without editing files, running tools, or claiming empirical mutation results.

{{smells_reference}}

## Review snapshot

{{evidence}}
