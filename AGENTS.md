# Working on litectl

Read [SPEC.md](docs/SPEC.md) in full before making changes. It defines the first release, implementation order and acceptance criteria. It takes precedence over behavior in the predecessor. Keep design tasks documentation-only. Do not publish a release, edit cron, change an installation or touch the predecessor as a side effect of development.

## Start with evidence

1. For implementation, begin with Phase 0 in section 10. Use the linked predecessor evidence, pinned LiteLLM source, sanitized fixtures and fake HTTP. Create `docs/COMPATIBILITY.md` in that phase. Track evidence, permissions and remaining gaps by operation. Do not infer write grants from reads or broad visibility from a filtered inventory.
2. Access to a live gateway, including inference and test mutations, requires explicit authorization. Prefer an isolated target. Follow the backup and cleanup requirements in section 10. When a contract cannot be verified, gate that operation and continue independent offline work. Never require live credentials for normal tests, builds or documentation.
3. Follow the incremental milestones in section 10. Reuse predecessor code and fixtures selectively with attribution. Do not import its worker, Docker release workflow, per-field ownership, CLI or naming policy. Update the design-only status when implementation actually changes it.

## Keep it small

- One .NET 10 executable project and one xUnit project. Prefer readable ordinary C#. Use System.CommandLine, System.Text.Json, Tomlyn and NLog. Pin compatible versions. Avoid new dependencies and abstractions without a concrete need.
- The implementing agent selects the TUI library. Check maintenance, .NET 10 support and MIT-compatible distribution, including transitive dependencies. Retain required notices. Verify keyboard navigation, masked input, resizing and self-contained Linux x64 and ARM64 publishing. Document the choice. The workflow in section 2 takes priority over framework defaults.
- Use one focused screen per view. Tab and Shift+Tab switch top-level sections. Support incremental search and numbered choices without intercepting typed digits. No split panes or special fonts. Show a single breadcrumb line for the active tab’s navigation path. Confirm Esc at a tab root, use the same confirmation for Ctrl+C outside active operations and support in-place cursor editing. Restore terminal state on cancellation and errors.
- Share application operations across the TUI and the minimal CLI in section 8. Cron invokes the same executable. Use TOML settings, declarative JSON/JSONC providers and separate durable and disposable JSON. No database, resident worker, HTTP service, Docker requirement, scripting engine or plugin framework.

## Protect the gateway and operator

- Use supported management APIs and a dedicated key. Never access the database, internal encryption or master credentials. Permit the management key in private settings (0600) or by environment reference. Never persist provider keys locally. Redact secrets at every log level and guard against terminal control injection.
- Keep canonical identity, exact offering route and deployment ID separate. Default to lowercase models.dev IDs. Apply explicit gateway-scoped lab mappings across providers and preserve operator model overrides. Never infer a global rule from an isolated correction. Registry data supports names and browsing. Only the actual provider can establish inference capabilities, limits and prices. Preserve meaningful variants. Show uncertain matches and collisions for review.
- Discovery is read-only. Sync recognized global database deployments by default, including those created through LiteLLM. Honor per-deployment exclusions and provider pauses. Explicit provider pause also blocks confirmed serving deployments including sync exclusions. Explicit resume can restore only verified blocks from that pause on unchanged routes. Retain partial results and recovery evidence. Keep routing and public aliases stable during sync. Require a preview and confirmation for renames. Restore known provider values and established display titles. Preserve unknowns and distinguish false, zero and empty arrays. Ambiguous routes and pending writes require review.
- Follow the write protocol in section 5. Never hold a lock across a prompt. Reload state under a bounded OS lock, recheck targets and authority, send minimal changes and verify the result. Persist nonsecret recovery evidence atomically. Never blindly retry a mutation or trust a stale plan.
- Only committed sync can count absences. Do not treat cache refresh as sync. Automatic disabling is on by default. Require the catalog safeguards in section 6, prior exact presence and the configured threshold of one or more consecutive qualifying absences. Explicit expiry and retirement use fresh exact evidence independently of absence counts. Only the opt-in retirement policy in `docs/SPEC.md` permits unattended deletion. Automatic recovery requires a verified litectl outage or disappearance block and fresh recovery evidence under section 6. Never automatically enable other blocks. Any visible database deployment can be removed with the necessary permission and explicit interactive confirmation of one exact target. Never offer an arbitrary bulk deletion action. Protect siblings and credentials.
- Use the side-effect table in section 6. Keep browsing independent of reconciliation. Dry runs must not write files, advance evidence or mutate LiteLLM. Cron must never prompt. Never edit unrelated jobs or silently install updates.

## Verify and report

- Turn section 10's scenarios into offline regression tests. Test failure paths, partial results and no-op behavior. Keep stdout clean for command results, diagnostics on stderr and nonzero status for failed or partial operations.
- Keep native dotnet build, test and documentation commands available without Make. Generate help, reference material, examples and schema from source. Check freshness offline without rewriting, through both native tooling and `make docs-check`. Use UTF-8 and LF.
- Use increasing integer revisions beginning at r1. Test both Linux architectures and the update path before claiming support. Never publish from routine CI or advertise a working install command before the installer and release exist.
- At each milestone report files changed, checks run, failures, assumptions, blockers and unverified live behavior. Explain material design changes before proceeding. Preserve unrelated user work. Verify display titles at both LiteLLM and the resolved OpenCode model list. The plugin cache alone cannot prove what the user sees.

## Architectural Decisions and Reversibility

- Obtain explicit approval before introducing cryptographic signing,
  certificate management, key pinning, or other mechanisms that create
  ongoing key management or trust migration obligations.
- Obtain explicit approval before introducing new mandatory external
  services, infrastructure dependencies, or recurring maintenance
  obligations.
- If an implementation decision would be difficult or impossible for
  you to reverse under your operating restrictions, disclose that
  limitation and obtain explicit approval before implementing it.
- General authorization to implement, prepare, publish, or release
  software does not constitute approval for these decisions.
- Prefer the simplest architecture that satisfies the agreed
  requirements. Present optional security enhancements separately
  with their benefits, costs, and operational implications.
