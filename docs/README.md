# Cure Please documentation

This index groups the permanent project documentation by subject. Documents retain their detailed implementation contracts, design history, and verification results; this index is the preferred starting point for navigation.

For a first read, start with [Hybrid architecture](architecture/hybrid-architecture.md), [Multi-instance design](architecture/multi-instance-design.md), [Settings UI design](application/settings-ui-design.md), and [PL Buff Upkeep design](modules/buff-upkeep-design.md).

## Architecture and runtime

- [Hybrid architecture](architecture/hybrid-architecture.md) — native memory reads, Windower event transport, command delivery, trust boundaries, and long-term direction.
- [Multi-instance design](architecture/multi-instance-design.md) — tabbed PL attachments, monitored clients, process ownership, profile isolation, and name-keyed addon routing.
- [Casting priority](architecture/casting-priority.md) — legacy evaluation order, cure-tier selection, and the scored-candidate replacement design.

## Application and settings

- [Settings UI design](application/settings-ui-design.md) — profiles, job-combo filtering, settings pages, capability auditing, validation, and per-character buff entry points.

## Support modules

- [Bard design notes](modules/bard-design-notes.md) — packet-based cast verification, instruments, song slots, rotations, recipients, durations, and recovery behavior.
- [Bard rotation review](modules/bard-issues.md) — original rotation pitfalls, required scenarios, and their resolution status.
- [PL Buff Upkeep design](modules/buff-upkeep-design.md) — self-buffs, priorities, stratagems, family exclusivity, party coverage repair, and per-player assignments.
- [GEO design notes](modules/geo-design-notes.md) — Indicolure, Geocolure, luopan tracking, Full Circle, and offensive placement.

## QA and live verification

Each job plan is available as editable Markdown and a matching Word document.

- General: [Markdown](qa/qa-test-plan.md) · [DOCX](qa/qa-test-plan.docx)
- Bard: [Markdown](qa/qa-bard-test-plan.md) · [DOCX](qa/qa-bard-test-plan.docx)
- Geomancer: [Markdown](qa/qa-geo-test-plan.md) · [DOCX](qa/qa-geo-test-plan.docx)
- Red Mage: [Markdown](qa/qa-redmage-test-plan.md) · [DOCX](qa/qa-redmage-test-plan.docx)
- Scholar: [Markdown](qa/qa-scholar-test-plan.md) · [DOCX](qa/qa-scholar-test-plan.docx)
- White Mage: [Markdown](qa/qa-whm-test-plan.md) · [DOCX](qa/qa-whm-test-plan.docx)

## Research and reviews

- [Legacy assessment](research/legacy-assessment.md) — legacy CurePlease 2.0.4.4 correctness, threading, performance, and design findings.
- [Code review and runtime issues](research/code-review-issues.md) — prioritized static-review findings and November 2026 runtime evidence.
- [November 18 code review](research/Claude-Sonnet5_5-Review-November18.md) — original broad review of the rewrite's architecture, correctness, and code health.

Local working reviews, external-model specifications, and response drafts under `docs/temp` are intentionally outside the permanent documentation hierarchy and are not moved or maintained by this index.

## Project tracking

- [Changelog](../CHANGELOG.md) — notable changes and verification history.
- [Todo](../TODO.md) — planned work and release-hardening tasks.
- [Backlog](../backlog.md) — explicitly deferred feature requests and lower-priority code-health work.
