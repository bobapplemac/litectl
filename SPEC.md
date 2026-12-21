# litectl — product and engineering specification

**Status: design only.** This document describes the intended first release. There is no installable application yet. All commands, paths and examples below are targets for implementation.

## 1. Purpose and scope

`litectl` is a keyboard-first Linux terminal console for finding a model, comparing providers, registering a route in LiteLLM and keeping its metadata current. OpenCode is the primary downstream client. LiteLLM owns credentials, deployments and inference. The console uses supported management APIs only. It never handles inference traffic, accesses LiteLLM's database or manages its own grants.

One .NET 10 executable serves the interactive console and unattended cron jobs. Use a portable installation, TOML settings, JSON/JSONC provider definitions and local JSON state and caches. No daemon, Docker requirement, internal scheduler, database, web UI, client-specific model files or executable plugins. Provider-independent smart routing and failover are future work. A shared model identity does not authorize routing between offerings.

This is a new MIT-licensed successor to [litellm-model-sync](https://github.com/bobapplemac/litellm-model-sync). Reuse verified contracts, fixtures and useful code selectively. The old worker, per-field ownership, container delivery and CLI surface are out of scope.

## 2. First run and everyday navigation

Running `litectl` opens the console. With no configured connection, guide the operator through entering the gateway URL and dedicated management key, testing read access, saving settings, discovering credentials and deployments, fetching public catalogs and previewing adoption. Offer optional daily cron setup. Allow cancellation, retry and offline browsing. Discovery alone changes nothing in LiteLLM. One gateway per configuration file.

### Interaction contract

- One focused full-screen view at a time. Persistent top tabs in order **Models**, **Deployments**, **Providers**, **Settings**. No permanent sidebars, split panes, overlapping windows or banner art.
- Tab and Shift+Tab move right and left between tabs. Retain each tab's navigation stack. Up/down move the highlight, Enter selects, 1–9 activate visible numbered menu choices directly. A number may open a confirmation, never authorize a destructive action by itself.
- Type to filter a catalog immediately. Slash focuses search. While editing, printable keys including digits and Q are text. Esc clears active search or cancels editing, then backs up one level. Restore search, selection and scroll position on return. Space toggles multi-selection when offered. Q quits at the top level. Ctrl+C cancels safely or exits.
- Use terminal-native backgrounds, one accent, restrained status colors, plain-text alternatives to symbols, and a short footer with relevant shortcuts. Work at 80×24, over SSH and in tmux without special fonts or a mouse. Reflow or scroll on resize. Preserve selection by identity during refresh.
- Keep network work cancellable and the interface responsive. Show progress, the affected provider, errors and retry choices. Never render upstream text as terminal commands or trusted markup.

### Views and flows

| Tab | Primary workflow |
| --- | --- |
| Models | Search across providers by canonical name, original ID or alias. Browse by lab or provider, filter by connection, capabilities, price and context. Open one model, compare offerings, open details, then add or connect. |
| Deployments | Search and filter by provider, ownership and status. Inspect routing, mapped values, differences, last verified sync, missing evidence and replacements. Adopt individually or in bulk, sync, release, enable, disable or remove where permitted. |
| Providers | Discover named credentials, connect or update a key, validate access, browse a catalog, refresh, review associated deployments or disconnect. |
| Settings | Connection, schedule, synchronization policy, caches, identity decisions, diagnostics, updates and revision information. |

Default to model-centric browsing. Show one entry per canonical model with provider counts. Group original offerings and related derivatives distinctly. Show routers and rolling aliases separately. Offerings show exact provider, variant, registration status, cost units and service-specific limits. Unknown values are visibly distinct from zero, false and empty lists. Details include the proposed alias, upstream route, credential name, identity evidence, capabilities, reasoning choices, expiry and pricing impact before registration.

## 3. Providers and credentials

Embed OpenRouter, Openference, AI/ML API and OpenUncensored. Each ordinary provider must be addable through JSON/JSONC without recompilation. Read definitions into an immutable snapshot per operation. External files replace embedded definitions completely by ID. Duplicate or invalid identifiable overrides disable that provider with an error. If identity cannot be recovered, stop reconciliation safely. Removing an override restores the default. Removing a provider leaves its deployments untouched.

Use a versioned, validated manifest with stable ID, display name, catalog request and selectors, eligibility and completeness criteria, optional detail request, LiteLLM adapter/base/template and named credential, identity evidence paths, variant rules, metadata mappings, diagnostics and sync policy. Support comments and trailing commas. Reject unsupported properties and operations. Treat manifests as operator-controlled configuration. Keep request templates and selectors bounded and declarative. No script evaluation.

Discover existing LiteLLM named credentials on startup where permitted. Default the credential name to the provider ID. Support a configured alternative and recognize existing deployments using other explicitly associated names. Start with one primary credential per provider. Prompt on ambiguity. Never infer management from a credential or display alias. Distinguish a discovered credential, verified catalog access and verified inference access.

- Connect through masked input, create a named credential in LiteLLM and verify by name. Updating an existing credential requires a separate explicit action and dependency preview. Never persist an inference key locally.
- Disconnect releases management for the affected provider after preview and leaves credentials and deployments intact. Deleting a named credential is a separate confirmed operation. Refuse if dependencies exist or sufficient inventory coverage cannot be established.
- Prefer public catalogs. For protected catalogs, use an explicit environment secret scoped to the intended origin when the gateway only exposes masked values. Support bearer or a designated key header. Never reuse the management token or try another identity after denial.
- Use the actual inference adapter and preserve exact upstream case, spaces, revision and routing suffixes. Support adapter-prefixed models and bare IDs with explicit `custom_llm_provider`. Default new generic OpenAI-compatible definitions to bare IDs and `custom_openai`. Verify each built-in against real fixtures.

## 4. Model identity and naming

A **lab** publishes a **model**. An **offering** is a provider's specific route, potentially with distinct weights, behavior or service terms. A **deployment** is one registered LiteLLM row with a concrete ID. Multiple offerings can share a canonical model. Keep all original IDs and the evidence for each association.

Use [models.dev catalog.json](https://models.dev/catalog.json) as the naming authority. Lowercase the full canonical ID, including its lab, invariantly. Keep the full model component even when it repeats the lab. Use the canonical human-readable title with its original capitalization. Do not maintain a separate lab alias dictionary.

| Component | Example |
| --- | --- |
| Canonical ID | `deepseek/deepseek-v4.1-flash-1017` |
| LiteLLM public alias | `openrouter/deepseek/deepseek-v4.1-flash-1017:floor` |
| OpenCode identifier | `litellm/openrouter/deepseek/deepseek-v4.1-flash-1017:floor` |
| Display name | DeepSeek V4.1 Flash 1017 (Floor) |

OpenCode supplies the instance prefix. Never include it in the LiteLLM alias. Use identical titles across providers except for genuine variant distinctions.

### Resolution order and safeguards

1. Reuse a saved operator decision for the same provider and exact route. Flag changed or contradictory evidence.
2. Prefer the exact provider-specific `canonical_model_id` in models.dev. Check exact canonical IDs and original publisher weight repository references. A Hugging Face base model establishes lineage only. Community derivatives retain distinct identity.
3. Cross-reference [OpenRouter](https://openrouter.ai/api/v1/models) IDs, canonical slugs and Hugging Face references. Normalize case, whitespace and separators for unique name candidates. Preserve dates, sizes, revisions, quantization and meaningful distinctions. Identical strings from two providers can refer to different releases.
4. Try the full identity first. If needed, peel only declared composable suffixes for lookup, then restore the applicable variants exactly once in a deterministic order. Keep provider-supplied route IDs separate from standardized labels.
5. For genuinely unknown models propose a provisional identity from an original publisher repository, OpenRouter, or provider developer and title evidence. Allow confirmation or correction at registration and remember the result in durable JSON. Never require users to resolve the entire catalog.
6. Distinguish resolved, suggested and unresolved matches. Show competing evidence and require confirmation for uncertain identities. If the registry later agrees, promote a provisional identity automatically. Preview any changed name as an explicit migration. Never silently rename a registered deployment.

Distinguish selectable routing options such as OpenRouter default, `:floor` and `:nitro` from published service variants such as free or TEE and derivatives such as uncensored, thinking, heretic or abliterated. Only offer supported choices. A suffix alone cannot establish behavioral equivalence. A route derived from a base catalog row cannot inherit unverified prices or absence evidence.

For example, Openference `Qwen4-35B-A3B-Uncensored-Free` can produce `openference/alibaba/qwen4-35b-a3b-uncensored-free` with the canonical title plus “(Uncensored, Free)”. Keep independently modified weights distinguishable. If multiple routes yield the same public alias, present a choice with exact IDs and differences. Never merge them or create an accidental load-balanced alias. Keep routers and rolling aliases distinct from fixed releases, with stable provider-specific names.

## 5. Ownership and lifecycle

| State | Meaning | Permitted automatic action |
| --- | --- | --- |
| Managed | Explicitly added or adopted by litectl | Reconcile known provider metadata and apply confirmed absence policy |
| Unmanaged | Recognized deployment without litectl ownership | None. Offer adoption. |
| External | Unknown, conflicting or unsupported deployment | None. Show why it is excluded. |

Use explicit deployment-level ownership. Prefer a namespaced marker in LiteLLM if verified to persist and be removable without collateral changes. Otherwise use durable local ownership keyed by gateway, deployment ID and routing identity. Record the verified strategy in Phase 0. A prior tool's provider marker alone never confers ownership. Lost, contradictory or stale evidence must not authorize writes. A reused ID must not inherit ownership. No per-field tracking or metadata overrides.

- **Add.** Require a selected eligible offering and verified named credential. Preview name, route and metadata. Recheck visible inventory for equivalent routes and alias conflicts. Include variant in route identity. Reuse an existing managed equivalent or offer adoption of an unmanaged one. Never bulk-register a catalog.
- **Adopt.** Standardize the alias and display name on adoption. Preview old and new names, routing identity, metadata changes, billing implications, conflicts and downstream references that might break. Allow selection and exclusion per row. Require explicit confirmation. Skip unsafe renames or collisions. Preserve deployment ID, credential and route. Verify each outcome and report partial failures. Never emulate rename by deleting and recreating a deployment.
- **Release.** Remove management after confirmation. Leave the registered deployment, current alias, metadata, block status and credential intact. This is how an operator takes manual control.
- **Enable or disable.** Target one managed deployment by ID. Verify the result. Respect manual blocks and reset absence evidence after a manual enable. Require renewed evidence of presence before automatically blocking that route again.
- **Remove.** Only an explicit interactive confirmation can delete a managed deployment. Show exact ID, alias, route and retained credential. Verify the specific deletion and sibling preservation. No cron, missing-model or provider-disconnect path may delete deployments.

For all writes, restrict scope to verified writable database rows. Re-read by deployment ID immediately before mutation, compare identity and planned changes, and stop on drift. Send only approved deltas. Read back before recording success. Persist enough pending operation information to reconcile a crash or lost acknowledgement. Do not blindly retry writes. If uncertain, re-read and require review when evidence is insufficient. A local lock cannot exclude concurrent gateway edits.

## 6. Synchronization and availability

Manual sync and cron use the same reconciliation path. Fetch fresh catalogs for relevant managed deployments, fetch optional details only for selected or registered routes and isolate provider and deployment failures. A dry run performs reads and previews changes without writing to LiteLLM, state, confirmations, schedules or caches. Skip unchanged writes.

### Authoritative metadata

Use the actual inference provider's evidence for the selected offering. Registry data may enrich browsing and determine naming. Never infer limits, tools, reasoning or prices from another provider, related model or general weight repository. Apply known values even when someone edited a managed field. Preserve existing values for omitted, null, invalid or unsupported inputs. Warn on invalid mappings. Preserve explicit false, zero rates and empty effort arrays. Sync never changes routing, credentials, aliases or unrelated fields. Apply the established display title, subject to identity migration safeguards.

Support advertised context and output limits, mode, vision, function calling, parallel tools, tool choice, structured output, prompt caching, reasoning availability and explicit effort levels, default and mandatory thinking flags. Keep combined context distinct from output and avoid inventing a usable input budget. Preserve provider-specific differences. Validate positive integral limits and recognized effort names.

Use invariant decimal USD per token. Only the verified input, output, cache read and cache creation price fields may change under `litellm_params`. Other mapped discovery fields belong in `model_info`. Distinguish explicit deployment rates from gateway defaults. Treat a complete daily UTC off-peak schedule as one validated field with input/output rates and optional cache rates. Avoid mixing a schedule with unrelated base prices. Skip unsupported tiered or conditional rates. Free expiry, deprecation and quota multipliers are diagnostics. Never infer a new price from them.

### Missing models

**Automatic disabling defaults to on**, configurable globally and per provider. The default threshold is two consecutive distinct successful complete fresh catalog refreshes, with a minimum of two. Never auto-delete or auto-enable. Notify on return and offer manual enable.

1. Require prior exact eligible presence in a verified complete catalog for the same deployment, provider scope and route. Reset evidence on identity or relevant definition changes. Uncertain or lost state cannot justify blocking.
2. Count only fresh, independent complete responses. Validate unfiltered scope, HTTP completeness, unique raw IDs, total and terminal pagination evidence where applicable. Reject empty, unexpectedly contracted, partial, cached, failed or unauthorized results. Never count retries as separate confirmations. Until a provider's completeness contract is verified, warn only and show the limitation.
3. Exact presence resets the streak. An ineligible but still listed row, a variant inferred from a base ID, a changed alias or ambiguous match cannot establish absence. Failed reads never advance evidence.
4. On reaching threshold, recheck ownership, identity and current status. Block only the concrete deployment through a verified API. Persist and verify the transition. Leave siblings serving. Surface pending or disputed outcomes for review.

Only OpenRouter had a documented completeness check in the predecessor. Revalidate all four independently. Never assume enabling the setting makes every catalog safe for blocking.

## 7. Storage, security and scheduling

Use `/opt/litectl/litectl` and a symlink at `/usr/local/bin/litectl`. Resolve the actual executable directory through the symlink, independent of current directory or cron. Default to adjacent `settings.toml`. Explicit `--config` selects another file and fails when missing. Resolve relative storage paths from the settings directory.

| Location | Contents |
| --- | --- |
| `settings.toml` | Gateway, management key, sync, cache, schedule, update and logging settings |
| `providers/` | Optional operator-authored JSON/JSONC manifests |
| `data/` | Durable identities, confirmed associations, ownership, recovery and availability evidence |
| `cache/` | Disposable provider catalogs, models.dev and selective Hugging Face lookups |
| `logs/` | Optional rotated logs |

- Permit a literal management key or environment reference in private settings. Create and replace settings with mode 0600 for the designated runtime user. Warn and refuse unsafe exposure of a literal key. Document shared-user and backup implications. Keep executable installation protected and runtime files writable by the same account used for TUI and cron. Avoid requiring a privileged TUI.
- Use a dedicated revocable management key with the minimum verified grants. Never fall back to a master key. Mask secrets in forms. Exclude secrets from exports, logs, exceptions, CLI arguments, cron entries, caches, fixtures and state. Store only approved data from untrusted responses.
- Scope credentials to configured origins. Prefer HTTPS, permit explicitly configured trusted private HTTP, deny cross-origin credential forwarding. Validate destinations, encode route components, bound response sizes, timeouts and retries. Use an identifying user agent and retry only safe reads with backoff and Retry-After.
- Use versioned JSON, atomic same-filesystem replacement, bounded OS-backed cross-process locks and state reload under lock. Do not hold locks while waiting for user input. Reject stale plans. Corrupt files must never trigger adoption, disablement or deletion. Scope durable records by gateway. Do not import legacy field ownership.
- Display cached data immediately. Refresh missing or stale catalogs in the background, default lifetime 24 hours. Allow manual refresh. Invalidate on relevant definition changes. Keep stale data visibly labeled for browsing. Registry failures should leave confirmed identities usable. An unreachable gateway permits offline browsing and local diagnostics. No stale-only mutations.
- Offer an optional managed daily cron entry, suggested default 03:00 local time. Show schedule, account, executable and config path before consent. Use absolute, safely quoted paths and a predictable environment. Edit only litectl's identified entry for that installation and config. Prevent duplicates, preserve unrelated jobs, and support change/removal in Settings. Report missing cron or failed installation accurately. Document manual setup. No job until accepted.

## 8. Minimal command line

| Invocation | Behavior |
| --- | --- |
| `litectl` | Launch the TUI or first-run setup. Require an interactive terminal. |
| `litectl sync [--dry-run]` | Refresh and reconcile all managed deployments or preview the plan. |
| `litectl status` | Summarize management, last sync, stale sources, missing confirmations and pending actions. |
| `litectl doctor` | Read-only connection, permission, configuration and installation checks. Distinguish verified, failed and untested. |
| `litectl update [--check]` | Check for a newer stable revision and install unless check-only. |
| `litectl update --revision r42` | Explicitly select a published revision. Warn and require confirmation for downgrade. |
| `litectl --version`, `litectl --help` | Show revision or generated help offline. |

Global `--config <path>`. Support `--json` for sync, status and doctor. Keep stdout machine-readable when requested, logs and diagnostics on stderr, zero for success and nonzero for failure including partial sync. Cron never prompts. TUI-only management includes registration, removal, adoption, release and credential changes. No separate worker or general-purpose second CLI.

## 9. Installation and updates

When a working installer and release exist, feature this command near the top of the README followed by `litectl` and `litectl update`. Provide an inspect-before-running alternative and explain trust in the bootstrap script.

```sh
curl -fsSL https://raw.githubusercontent.com/bobapplemac/litectl/main/install.sh | bash
```

- Publish self-contained Linux x64 and ARM64 executables through GitHub Releases as `litectl-linux-x64` and `litectl-linux-arm64`, plus signed `SHA256SUMS` and signature. No installed SDK or service required. Document supported Linux environments and prerequisites. Test both architectures before claiming support.
- Release identifiers are `r1`, `r2`, …, monotonically increasing positive integers. Allocate the next number from the highest existing release/tag revision at publish time, handle concurrent publication safely, never reuse revisions, and compare numerically. Use the same revision in tag, release, binary, TUI and updater. Keep `make publish` as an operator convenience. No publication on ordinary builds or tests.
- Installer detects architecture, verifies signature with a trusted key and artifact checksum before execution, creates directories and symlink safely, and requests elevation only where necessary. Preserve existing configuration and user data. Do not overwrite unrelated files or symlinks.
- TUI checks periodically by default with an opt-out and nonblocking notification. Installation requires operator action or explicit invocation of `litectl update`. GitHub unavailability must not block startup or sync. Check-only never installs. No implicit downgrade.
- Stage and verify the selected artifact and revision, coordinate with running operations, atomically replace the executable, retain a rollback copy and recover from failed validation. Protect durable data across upgrades. Never pass the gateway configuration or management key to GitHub.

## 10. Delivery and acceptance

### Phase 0 — verify contracts before writes

Start with the [predecessor compatibility evidence](https://github.com/bobapplemac/litellm-model-sync/blob/eb9e477ec3e68e0ff79d10c96dae85947abe853c/docs/COMPATIBILITY.md) for LiteLLM 1.112.2. Record pinned versions, actual permissions, request and response shapes, limitations and unverified items in `docs/COMPATIBILITY.md` during implementation. Earlier results are evidence for planning, not litectl acceptance.

- Recheck key-scoped router inventory via GET `/model/info`, targeted reads by `litellm_model_id`, named lookup via `/credentials/by_name/{name}`, POST `/model/new` and PATCH `/model/{id}/update`. Include matching ID in a model_info delta. Test top-level blocked status and same-alias siblings. Assume no effective conditional write until verified.
- Verify credential listing, creation, update, deletion and dependency visibility, concrete grants for newly created IDs, marker persistence and removal, rename safety, deletion by ID, pricing and display-name round trips. Gate unsupported operations with actionable explanations. Never infer these abilities from successful reads.
- Use pinned source, sanitized fixtures and authorized isolated deployments. Live access requires explicit authorization. Before approved mutations on a user gateway, record a backup and cleanup plan. Never use production for routine tests.

### Implementation milestones

1. Offline configuration, provider validation, real catalog fixtures, normalization, identity candidates and collision tests. Generate reference material from source.
2. Read-only API access, first run, cached catalog browsing, minimal TUI navigation and deployment previews. Choose a maintained MIT-compatible .NET TUI library after evaluating the actual workflows.
3. Verified credential and deployment lifecycle, durable ownership and recovery, authoritative sync, default-on gated disabling, cron and diagnostics.
4. Native packaging, installer, updater, release tooling, migration documentation and live acceptance only with approval.

Keep build, xUnit tests and generated documentation checks available through native dotnet commands. Make is optional. Generate CLI help/reference, settings examples, provider schema/reference and exported examples from the implementation. Provide deterministic offline freshness checks including `make docs-check`. Normal tests and documentation require no live credentials or network after dependency restore.

### Acceptance scenarios

- Test all four built-ins and an external provider without compilation. Cover exact IDs, revision conflicts, duplicate aliases, shared routes, stacked variants, ambiguous derivatives, normalized names, unknown values, explicit zero and false, expiry and off-peak schedules.
- Exercise navigation, search with digits, backtracking, resizing, masked input, cancelled confirmations, offline startup and stale cache warnings. Verify noninteractive cron, concurrent CLI/TUI writes, crash recovery, redaction and no dry-run side effects.
- Prove unmanaged and external deployments remain untouched. Test alias migration conflicts, partial adoption, manual metadata changes, release, duplicate prevention, credential dependency safety, verified single-row removal, absence gates and no automatic re-enable.
- Verify numeric revision ordering across r9/r10, failed downloads, bad signatures, interrupted updates, rollback, reinstall, permission boundaries and cron idempotence on supported targets.
- Migration guide should stop the old worker, connect to the existing gateway, discover and preview adoption, verify results, then schedule sync. With explicit authorization, confirm OpenCode discovery, instance prefix, display names, context, reasoning and tool behavior without per-model client configuration. Document client cache refresh and any remaining gaps.
