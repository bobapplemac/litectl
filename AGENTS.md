# Working on litectl

Read [SPEC.md](SPEC.md) in full before making changes. It defines the product and delivery order. This repository starts with design documents only. Do not start implementation, publish a release or change an installation when asked only for design work. Distinguish planned features from implemented and verified behavior.

## Keep it small

- One .NET 10 executable project and one xUnit test project. Prefer ordinary, readable C#. Keep application operations independent of the TUI so cron and the console share the same behavior.
- Use System.CommandLine, System.Text.Json, Tomlyn and NLog. Select a maintained .NET 10 TUI library compatible with MIT distribution. Check transitive licenses and retain required notices. Verify keyboard handling, masked input, resize behavior and self-contained Linux x64 and ARM64 publishing before committing to a framework. Pin compatible versions.
- Follow the single-view navigation in the spec. Tab changes top-level sections. Preserve edit focus, search, position and selection. No split panes or requirement for special fonts.
- Use TOML settings, declarative JSON/JSONC providers and separate durable and disposable JSON. No database, resident worker, HTTP service, Docker dependency, scripting engine or plugin framework. Avoid new dependencies and abstractions without a concrete need.

## Start with evidence

1. Begin implementation with Phase 0. Read the linked predecessor evidence and verify the pinned LiteLLM contracts. Record results and gaps in `docs/COMPATIBILITY.md`. Never claim discovery, rename, ownership markers, credential management or deletion works based on assumptions.
2. Build fixture-driven normalization and identity tests first, then read-only browsing and previews, verified mutations and synchronization, and finally installation and release workflows. Keep milestones independently testable. Reuse predecessor fixtures and code selectively with attribution. The new specification supersedes old behavior.
3. Use sanitized real fixtures and fake HTTP handlers. Label synthetic failures. Keep ordinary tests, help and documentation offline and free of live secrets. No production access, inference, model or credential mutations without explicit authorization. Follow backup and cleanup requirements for approved live tests.

## Protect the gateway and operator

- Use supported LiteLLM APIs and a dedicated key. Never access the database, internal encryption or master credentials. Protect local settings with mode 0600. Never persist provider keys locally. Redact headers, bodies, URLs, errors and secrets at every log level. Avoid raw dumps and terminal control injection.
- Resolve identity separately from routing. Use lowercase models.dev canonical IDs, retain exact upstream IDs and meaningful variants, and surface collisions. Never silently rename or infer management from a credential. Provider metadata alone governs advertised inference behavior and prices.
- Require explicit adoption with a rename preview. Reconcile only managed deployments. Known mapped values are authoritative. Preserve unknowns, false, zero and empty arrays correctly. No field-level overrides. Release ends management without deletion.
- Re-read before writing, send narrow deltas, verify by ID and reconcile uncertain outcomes. Never blindly retry mutations. Never automatically delete or re-enable. Removal requires interactive confirmation of the exact managed deployment. Protect aliases, siblings and credentials.
- Default-on automatic disabling is conditional on verified completeness and prior exact presence. Require at least two distinct fresh complete absence confirmations. Fail closed on uncertainty. Cached or failed reads cannot count. A dry run writes nothing.
- Use atomic file replacement and bounded cross-process locking. Respect gateway and installation boundaries. Never hold a lock during user interaction. Do not edit unrelated cron entries or silently install updates.

## Verification and delivery

- Keep native dotnet build, test and documentation commands available. Generate examples, reference material and schemas from source. Check staleness offline without rewriting. Use UTF-8 and LF. Keep stdout clean for data, diagnostics on stderr and nonzero status for partial failure.
- Test both Linux architectures and the signed update path before claiming support. Use increasing integer revisions beginning at r1. Never publish from routine CI or fabricate a working install command before releases exist.
- Report files changed, checks actually run, failures, assumptions, blocked operations and unverified live behavior at each milestone. Explain material design changes before proceeding. Keep unrelated repositories and existing user work untouched.
