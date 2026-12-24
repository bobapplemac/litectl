# litectl — product and engineering specification

**Product specification.** This document describes the current behavior of the source tree. See [the compatibility report](COMPATIBILITY.md) for verified behavior and limitations.

## 1. Purpose and scope

`litectl` is a keyboard-first Linux terminal console for finding a model, comparing providers, registering a route in LiteLLM and keeping its metadata current. OpenCode is the primary downstream client. LiteLLM owns provider credentials, deployments and inference. The console calls supported LiteLLM management APIs only. It never handles inference traffic, accesses LiteLLM's database or manages its own grants.

One .NET 10 executable serves the interactive console and unattended cron jobs. Use a portable installation, TOML settings, JSON/JSONC provider definitions and local JSON state and caches. No daemon, Docker requirement, internal scheduler, database, web UI, client-specific model files or executable plugins. Provider-independent smart routing and failover are future work. A shared model identity does not authorize routing between offerings.

This is the MIT-licensed successor to the archived `litellm-model-sync` project. Reuse verified contracts, fixtures and useful code selectively. The old worker, per-field ownership, container delivery and CLI surface are out of scope. This specification governs where behavior differs. The console uses XenoAtom.Terminal. The interaction contract below is independent of that choice.

## 2. First run and everyday navigation

Running `litectl` opens the console. With no configured connection, guide the operator through entering the gateway URL and dedicated management key, testing read access, saving settings, discovering credentials and deployments, fetching public catalogs and previewing sync. Offer optional daily cron setup. Allow cancellation, retry and offline browsing. Discovery alone changes nothing in LiteLLM. One gateway per configuration file. Starting the TUI never runs sync. A failed connection offers correction or offline mode without replacing working settings. Cron, CLI subcommands and redirected input never trigger setup prompts.

### Interaction contract

- One focused full-screen view at a time. Persistent top tabs in order **Models**, **Catalog**, **Providers**, **Settings**. No permanent sidebars, split panes, persistent overlays or banner art.
- Tab and Shift+Tab move right and left between tabs, preserving each navigation stack. Up/down move the highlight. Enter opens the selection. Only single-choice menus with up to ten items use direct numbers (1–9, then 0). Hide and disable them during search, multi-selection and confirmations. A shortcut may open a confirmation but cannot approve it. Confirmations default to Cancel.
- On catalog results, typing filters immediately. Slash opens menu search. While searching, all printable characters including digits, Space and Q are text and Enter opens the highlighted result. In multi-select lists, even while filtering, Space toggles the highlighted row, Ctrl+A selects all matches or clears them if all are selected, and Enter reviews the whole selection. F2 also reviews in naming lists. Keep hidden selections. Q is ordinary text in fields and searches and has no quit shortcut. During an active operation, Ctrl+C or Esc requests safe cancellation.
- Esc cancels an edit or clears active search before leaving a view. Esc at a tab root and Ctrl+C from any idle screen open the same centered quit prompt with Cancel selected. Esc or Enter on Cancel preserves the current screen, query, selection and any active edit. Left/Right or Up/Down choose and Enter confirms. Show a single breadcrumb line below the tabs in submenus and editors. Dim ancestors, highlight the current screen and collapse intermediate levels with ... on narrow terminals. Keep queries and typed values out of the path.
- Fields, including identity and masked credential entry, support Left/Right, Home/End, Backspace/Delete, Ctrl+U, and inserting or pasting at the cursor. Keep the cursor visible while scrolling. Back from details restores the previous query, highlight and scroll position. Restore the terminal on exit, including error paths. Clear secret inputs on cancellation. Never retain them in the navigation stack.
- Use terminal-native backgrounds, one accent, restrained status colors, plain-text alternatives to symbols, and a short footer with relevant shortcuts. Work at 80×24, over SSH and in tmux without special fonts or a mouse. Reflow or scroll on resize. Preserve selection by identity during refresh.
- Keep network work cancellable and the interface responsive. After 250 ms of foreground work, show a centered animated dialog with the action, current stage, elapsed seconds after one second and [Esc] Cancel. Show the current provider or model when known. Count completed items within each measured stage of sync and bulk work. Use a spinner alone for unknown totals. Show cancellation while work settles, without promising rollback. Animate background refresh in the status line while navigation stays available. Show errors and retry choices. Never render upstream text as terminal commands or trusted markup.

### Views and flows

| Tab | Primary workflow |
| --- | --- |
| Models | Search every visible deployment. Filter by provider or sync status. Inspect metadata and availability, preview sync, include or exclude a row, review canonical names individually or in bulk, enable, disable or remove by ID. |
| Catalog | Search across providers by canonical name, original ID or alias. Browse by lab or provider, filter by connection, capabilities, price and context. Open one model, compare offerings, open details, then add or connect. |
| Providers | Show connection status and model counts. Browse models, inspect deployments, sync one provider, manage credentials, refresh its catalog or pause and resume. |
| Settings | LiteLLM connection, Synchronization, Naming, Appearance, Maintenance, About and updates. Use current values, preview colors before saving and show technical paths under Maintenance. Provider suffix belongs under Naming. |

With a configured gateway open Models with **Sync all models**, **View models** and **Refresh** in that order. Focus sync. It previews current inventory with the same eligibility rules as CLI sync. Require confirmation before writing. Summarize unchanged models and group duplicate notices. Keep filters together and show pending actions only when relevant. In deployment lists show the live LiteLLM display name and public alias in aligned columns, stacking them on narrow screens. Label only exceptional statuses per row. F2 cycles display name, model path and exceptions-first status order while retaining the selection and query. F3 filters the same list by provider or status. F4 enters selection mode. Space and Ctrl+A select only sync-eligible rows. Enter previews all selected IDs including hidden ones. Esc exits selection mode while preserving the list. Enclose footer shortcuts in square brackets. On a deployment show the alias, availability, sync status, upstream route, token limits, reasoning, vision and tool support, known base rates, verification age and actionable warnings. Put complete metadata and identifiers in Technical details and less frequent actions in Manage model.

Use typed sync actions for counts and permanent-removal warnings. Preserve 30 recent committed summaries, separately tracking the most recent successful full and scheduled runs. Show scoped history, conditional issue review, automatic block reasons, expected host-local cron times and overdue warnings after a 15-minute grace period. Persist Models and Catalog preferences per gateway on exit. F5 explicitly requests OSC 52 clipboard transfer of the selected model path. Offer release notes for available updates.

Open Catalog directly into incremental search. Show aligned model, lab and distinct provider counts. Mark a catalog row with ✓ when at least one visible offering matches an existing deployment by provider and route. Omit marks without inventory. For a single provider (including a provider filter), replace the count with sortable context and listed input and output USD per million tokens. Prefer the default offering and mark variable prices, estimates and unknowns. Hide lab on narrow terminals. Keep listing prices separate from verified endpoint billing. Accept SS3, CSI and Linux console F2–F4 sequences. Accept Ctrl+2, Ctrl+3 and Ctrl+4 as unlisted alternatives where distinguishable. Preserve plain Esc and ordinary digits. F2 sorts, F3 filters by provider, lab, registration, connection, capabilities, listed price, context or dynamic routes and F4 refreshes. In both catalogs, show [Enter] Details for a single offering after filtering and open it directly. For multiple offerings show [Enter] Compare and compare provider, variant, context, input and output per million tokens with registration markers. Esc returns to the previous screen with search and selection intact. Enter on an existing route offers management. Default the configured global Catalog to connected, unpaused providers. Offer All providers or one named provider explicitly. Unconfigured and offline browsing retain public or cached results. A provider-specific catalog always uses that provider, independent of the global provider selector. Mark unconnected offerings, allow connection and return to the selected offering. Filter checkboxes toggle with Space or Enter and update the matching model count including the search query. Reset restores connected-only browsing without clearing the query. The old unrestricted r6 default does not opt a profile into All providers. Show one entry per canonical model with distinct provider counts. In global and provider-specific results, give each distinct model derivative its own searchable row. Group service and routing options under the corresponding derivative or original. Preserve derivative labels when truncating long titles. Show routers and rolling aliases separately. Offerings show exact provider, variant, registration status, cost units and service-specific limits. Unknown values are visibly distinct from zero, false and empty lists. Details include the proposed alias, upstream route, credential name, identity evidence, capabilities, reasoning choices, expiry and pricing impact before registration.

## 3. Providers and credentials

Embed OpenRouter, Openference, AI/ML API and OpenUncensored. Each ordinary provider must be addable through JSON/JSONC without recompilation. Read definitions into an immutable snapshot per operation. External files replace embedded definitions completely by ID. Duplicate or invalid identifiable overrides disable that provider with an error. If identity cannot be recovered, stop reconciliation safely. Removing an override restores the default. Disabling or removing a definition suspends its reconciliation and leaves registered deployments untouched. This differs from explicit provider pause.

### Manifest contract

Use a versioned, validated manifest with a stable lowercase provider ID, display name, enable flag, catalog and optional detail request, LiteLLM adapter/base/template, credential name, identity paths, variants, metadata mappings, diagnostics and sync policy. Accept comments and trailing commas. Reject unknown properties, duplicate keys, unsafe destinations and incompatible operations. Treat manifests as operator-controlled. Never execute expressions or fetch schema references at runtime.

- Retain bounded JSON GET/POST, model list and ID paths, eligibility filters, optional completeness evidence, alternate IDs and published alias arrays. Distinguish all observed IDs from eligible offerings. Index exact IDs before filtering. Reject duplicate or missing IDs. Only request details for selected or registered offerings. AI/ML API chat schemas use a fixed public same-origin path with the exact ID encoded as a query value. For a manifest detail URL, substitute the encoded model ID in a single `{modelId}` path token on the catalog origin.
- Keep the mapping language small. Support root, property and array-index selectors, one of path/constant/ordered non-null coalesce, optional contains/exists/equals or enum mapping, numeric scaling, typed conversion and range checks. Document composition and defaults. Zero counts as present. A missing array or unknown enum cannot imply support. A `contains` non-match means false only for an explicitly exhaustive list. A mapping failure must not discard other valid fields. Allowlist writable fields in code.
- Declare paths for identity evidence and provider-specific variant rules separately from metadata. Distinguish literal selectable routing options from suffixes observed on published rows. Do not invent combinations. Publish a generic template and a validated example for each built-in.

### Discover and connect

Present each provider as one connection. Keep connected, paused and attention-required entries visible. Under Add provider, selecting an available provider goes straight to masked key entry after checking the default name. For an unused name, Enter creates the credential. Preview dependencies before populating a missing name used by existing deployments. Provide direct browsing and linking to an existing name from the picker. Put key updates and pause/resume on the provider page, with credential links and diagnostics under Advanced.

Discover LiteLLM named credentials on startup where permitted. Show each provider's connection state, credential name, catalog freshness and deployment counts. Match names to known definitions, defaulting to the provider ID. Support a configured alternative. Allow the user to associate a differently named existing credential. Retain one primary name per provider for new deployments and recognize explicitly associated alternatives on existing routes. Never silently switch a deployment to the primary credential.

- If listing is denied, try authorized by-name checks for known names. Report denied or untested separately from absent. Never prompt to replace a credential merely because it could not be read. Ambiguous names require operator selection. A public catalog response, a masked named lookup and successful inference establish different facts. Never run inference probes during discovery or diagnostics.
- Connect using an existing name or masked key input to create a named credential in LiteLLM. Verify by name. Use the optional `litellm.credentialProvider` for creation metadata, defaulting to the routing adapter. AI/ML API and OpenRouter use `AIML` and `Openrouter` for new credentials. Openference and OpenUncensored use `OpenAI_Compatible` for new credentials and `custom_openai` for routing. Key rotation preserves existing metadata. Updating an existing credential is a separate confirmed action with a dependency preview. A masked read verifies the name only. Report unverified key changes honestly. Never persist provider keys locally.
- Pause is a confirmed provider-wide availability action. Preview visible recognized writable models by ID including excluded routes. Stop sync and registrations, clear absence evidence, retain credentials and exclusions, block enabled deployments individually and verify each write. Persist ownership by provider, ID and routing fingerprint. Resume only on explicit confirmation. Restore only verified blocks from this pause and preserve earlier blocks. Do not enable changed or missing routes. If interrupted, keep sync paused, recover pending writes and let the operator review remaining models. Outside additions are not blocked automatically.
- Credential deletion requires separate confirmation. Include every visible dependency in checks. Refuse when dependencies exist or coverage is uncertain. Never delete a credential as part of deployment removal.
- Prefer public catalogs. For protected catalogs use a separate environment secret scoped to the intended origin when the gateway exposes only masked values. Support bearer or a designated key header. Never use the management token or try another identity after denial.

### Recognize routes

Match routing evidence using explicit association, a recognized named credential, adapter plus normalized API base, or a unique native adapter on a prefixed or bare model. Require agreement between signals. Shared generic adapters, public aliases and display names alone prove nothing. A saved model name cannot establish a provider.

Preserve upstream case, spaces, revisions and routing suffixes exactly. Support adapter-prefixed models and bare IDs with explicit `custom_llm_provider`. Strip only a configured adapter prefix for lookup after checking the full ID. All built-ins register the exact upstream ID with a separate `custom_llm_provider` field. Default new generic OpenAI-compatible definitions to bare IDs and `custom_openai`. Verify built-ins against real fixtures and retain existing routing through sync and renaming.

## 4. Model identity and naming

A **lab** publishes a **model**. An **offering** is a provider's specific route, potentially with distinct weights, behavior or service terms. A **deployment** is one registered LiteLLM row with a concrete ID. Multiple offerings can share a canonical model. Keep all original IDs and the evidence for each association.

Use [models.dev catalog.json](https://models.dev/catalog.json) as the naming authority. Lowercase the full canonical ID, including its lab, invariantly. Keep the full model component even when it repeats the lab. Use the canonical human-readable title with its original capitalization. Under **Settings → Naming**, show Lab mappings, Model overrides and Needs review. Hide routine decisions and internal confidence flags. Keep explicit lab mappings in gateway state. Replace only the lab segment, across providers and variants, leaving the model, title and inference route intact. Reject invalid labs, chains and cycles. Offer a global lab rule or a single-model change when editing a lab. Preview eligible existing renames with conflicts and allow saving the mapping alone. Renames always require a separate verified plan. Prefer explicit model corrections over registry suggestions. Reuse corrections only for unambiguous matching full canonical IDs, preserving distinct variants and inferred identities. Surface uncertain deployments, changed evidence and collisions for review.

| Component | Example |
| --- | --- |
| Canonical ID | `deepseek/deepseek-v4.1-flash-1017` |
| LiteLLM public alias | `openrouter/deepseek/deepseek-v4.1-flash-1017:floor` |
| OpenCode identifier | `litellm/openrouter/deepseek/deepseek-v4.1-flash-1017:floor` |
| Display name | DeepSeek V4.1 Flash 1017 (Floor) · OpenRouter |

The default LiteLLM alias is `<provider>/<lab>/<full-model><variant-suffixes>`. With `naming.include_lab = false`, omit the lab from ordinary public aliases only. Preserve canonical IDs, grouping, variants, upstream routes, dynamic route namespaces and titles. Apply the preference to adds and approved renames, and reject collisions after formatting. The canonical ID already includes the lab. OpenCode supplies the configurable instance prefix. Never include it in the LiteLLM alias. Use the provider ID regardless of credential name. Set `model_info.display_name` to the shared canonical title with any distinct variant labels in parentheses. Append ` · <provider display name>` after any variants when `sync.provider_suffix` is `"always"` (default). In `"duplicates"` mode append it only to repeated titles. Compare trimmed titles case-insensitively after stripping their own provider suffix, using proposed titles for the batch and existing display names for other visible deployments. Count excluded rows without modifying them. Keep the suffix out of canonical names and routing. Recompute on each full sync. Use the same field as the predecessor. Client display depends on how the active OpenCode provider reads this field. Check the resolved model name and ID separately. Document how to avoid two competing LiteLLM providers. Never rewrite aliases or edit a user's client configuration to compensate during sync.

### Resolution order and safeguards

1. Look for a saved decision for this provider and exact route. Validate it against current evidence. A changed or contradictory association goes to review without silently retargeting a deployment.
2. Try the full offering first. Check the models.dev provider entry's `canonical_model_id`, exact canonical IDs and unique original-publisher weight repository references. Use [OpenRouter](https://openrouter.ai/api/v1/models) IDs, canonical slugs and [Hugging Face](https://huggingface.co/) references as cross-checks. A shared slug can span multiple offerings. A base repository establishes lineage only.
3. If the full ID has no match, peel only declared suffixes for lookup and retry. Normalize case, whitespace and separators for suggestions. Preserve dates, model sizes, revisions, quantization and meaningful distinctions. Never merge models on similarity alone.
4. For models missing from models.dev, propose a provisional lab, model and title from an original publisher repository, OpenRouter, or provider developer and title evidence, in that order. Let the operator correct or complete these fields in the TUI.

| Result | Decision |
| --- | --- |
| Resolved | A consistent saved decision or unique explicit mapping without contrary evidence can be used automatically. |
| Suggested | Show the candidate and evidence for name-only, inferred lineage or provisional matches. Confirm or correct when adding or reviewing a name. |
| Unresolved | For conflicts, multiple candidates or missing evidence, allow explicit selection, entry of a new identity or skip. Never guess in cron. |

Remember accepted associations in durable JSON. Never require resolution of the whole catalog. Provisional means locally established pending registry agreement. Promote a matching identity without changing its public name. Keep established names during registry outages. A later disagreement about the ID or title requires a separate migration preview and approval. Continue safe exact-route metadata sync independently of naming suggestions.

### Variants and collisions

Track the model release, the exact provider route and the client-facing alias separately. Retain independently modified weights as distinct offerings even when grouped under the same base model. Declare suffix and display label order in the manifest. Preserve each variant exactly once in the final name, including when the registry maps a full variant route directly to its base. Never strip a genuine part of a canonical model name.

| Example | Required behavior |
| --- | --- |
| OpenRouter default, `:floor`, `:nitro` | Offer supported choices on one model. Preserve the choice in both route and alias. A base listing cannot establish variant-specific prices or absence. |
| Openference `Qwen4-35B-A3B-Uncensored-Free` | Compose `openference/alibaba/qwen4-35b-a3b-uncensored-free` and append “(Uncensored, Free)” to the canonical title. |
| OpenUncensored `-uncensored-thinking` | Preserve both labels. Keep the derivative's repository distinct from the base. A 0910 route referencing a 1017 base requires review. |
| DeepSeek V4.1 Flash, 1017 and 1214 | Keep three distinct releases even when browsing them together. The same `deepseek/deepseek-chat` ID across providers cannot establish equivalence. |
| AI/ML API `google/gemini-3-8-flash` and `google/gemini-3.8-flash` | When both yield one alias, show both exact routes, costs and limits. Save the selected route. Never silently register the other under the same alias. |

Default routes add no suffix. For example, selecting Floor adds `:floor` to the OpenRouter model ID for inference and to the public alias. It adds “(Floor)” to the display name. Prefer advertised offerings over synthesized duplicates. Treat commercial or execution variants such as free, TEE and batch separately from derivatives such as thinking, uncensored, heretic and abliterated. Keep routers and rolling aliases in their own list. Preserve their provider-specific route names and label them as dynamic. Do not assign the identity of today's backing release. No invented prices, capabilities or automatic failover.

## 5. Deployment lifecycle

Each sync reads the current LiteLLM inventory. A deployment's creator has no bearing on eligibility. The operator can add a model without enrolling a provider's catalog. Browsing and discovery alone never mutate a deployment.

| Sync status | Meaning |
| --- | --- |
| Included | Unambiguous supported global database deployment with sync enabled. Include by default, even on a new installation or if created in LiteLLM. |
| Excluded | Explicit local opt-out. Skip metadata and availability changes until the operator includes the deployment again. |
| Paused | Provider paused, definition unavailable for an established route, or sync disabled. Resume only after the cause is resolved. |
| Unsupported | Unsupported scope, configuration-only, generated, unknown or ambiguous routing. Show the reason. |
| Review | Pending write, conflicting history or changed routing identity. Resolve before automatic changes. |

Keep local history and exclusions scoped to gateway and concrete deployment ID. Bind history to the exact provider, model, variant, adapter, API base and credential. The alias is mutable. A provider tag from the predecessor is only a recognition hint. Never inherit history from another deployment sharing an alias. On disappearance or a conflicting or reused identity, suspend writes and reset absence evidence. Clearing suspended history requires checking the current route and leaves a visible survivor excluded. A changed route cannot undo an exclusion.

### Operator actions

- **Add.** Require an eligible exact route or selectable variant and a verified named credential. Preview the alias, route, title, metadata and unknowns. Check equivalent routes including published aliases, and check public names separately, case-insensitively. Open the existing deployment if equivalent. Stop on ambiguity or collision. Confirm one selected offering before creation.
- **Change path format.** Preview both directions automatically online. List old and new aliases, skipped rows and conflicts. Allow all eligible, a selection, preference only or cancel. Offer the same review later for the saved format. Restrict migrations to included deployments with known identities and matching ordinary paths. Check all visible aliases, pending targets and other proposed aliases case-insensitively. Confirm and revalidate before sending only `model_name` by ID. Verify each write. Save a combined preference change only after every selected update verifies. Keep successful writes on partial failure.
- **Review canonical name and alias.** Optional for included deployments, individually or in a batch. Show old and proposed names, exact route, metadata changes, billing impact, conflicts and possible broken downstream references. Check existing and proposed aliases for collisions. Require explicit approval. Skip unsafe changes. Never delete and recreate to rename. Verify the original ID, credential and route survived. Declining a rename has no effect on sync eligibility.
- **Exclude or include.** Recheck the deployment under the local lock. Toggle only the local preference. Leave the alias, display title, serving metadata, routing, block status, named credential and saved identity decisions intact. Clear absence history. Require neither a catalog fetch nor a gateway write. Inclusion takes effect at the next sync.
- **Enable or disable.** Target one recognized deployment by ID, including an excluded one. Preserve its sync preference. Respect manual blocks. After a manual enable, reset absence history and require renewed exact presence before automatic blocking.
- **Remove.** Allow any visible database deployment the key can delete, regardless of provider, origin, sync preference, team or connection. Require interactive confirmation of one ID. Show its alias, route, retained credential, relevant team or router warnings and siblings, including team public aliases. Check current inventory and reread the target before deletion. Require acknowledgement of the exact ID, absence from fresh inventory and targeted reads, and preservation of siblings. Recheck a previously verifiable credential. Resolve pending writes first. Explain how to remove configuration-only models at their source. The only unattended removal is the explicit retirement policy in section 6. Exclusion and provider pause never delete.

### Write protocol

Build interactive previews without holding a lock. Recheck live data before acting on a cached selection. For every committed mutation, including unattended sync, acquire the mutation lock, reload state and revalidate the selected target, planned changes and authority. For a create, check current inventory and credential immediately before POST. For changes to an existing deployment, re-read by ID and compare identity, alias and affected fields. For a credential, recheck the selected name and dependencies. If the plan changed, skip it and require a new preview in the TUI. Cron reports the conflict.

Persist minimal nonsecret recovery information before a gateway write. Send only approved deltas. Verify by targeted read-back before recording success. Never blindly retry a mutation, including after cancellation or timeout. Recover uncertain operations by reading current state first. An uncertain write suspends the affected deployment until the result is verified or the operator clears the record after checking LiteLLM. Isolate incomplete operations for review. Report each success, skip and failure in a batch. Document the residual race with concurrent LiteLLM GUI edits.

## 6. Synchronization and availability

TUI sync, CLI sync and cron share one reconciliation path. The TUI can scope sync to a selection. CLI sync targets all included deployments, even when there is no local history. Load current gateway inventory and fetch one fresh catalog per relevant provider, even with a warm cache. Fetch details only where needed. Isolate failures by provider and deployment. Compare JSON semantically, including numeric equivalence and order-insensitive effort sets. Skip unchanged writes.

| Operation | Side effects |
| --- | --- |
| Browse, search or refresh catalogs | May refresh disposable cache. Never changes sync preferences, absence evidence or LiteLLM. |
| Add or rename | Write only the selected and approved plan. No absence counting. |
| Pause or resume | Explicitly confirmed serving changes for verified provider deployments and local sync preferences. |
| Include or exclude | Save local settings or evidence only. Never change LiteLLM. |
| Sync preview or `sync --dry-run` | Read current sources and project metadata, block and retirement decisions in memory. Only produce the requested output and stderr diagnostics. No gateway or filesystem writes, including logs or lock files. |
| Committed sync | Apply verified metadata deltas and evaluate the absence policy once per selected deployment. Only remove a confirmed retired deployment under the explicit opt-in policy below. Only re-enable a verified outage or disappearance block under the recovery policy below. Never add, rename a public alias or change a sync preference. |

### Authoritative metadata

Use the selected inference provider's evidence for this exact offering. For a selectable routing option absent from the catalog, apply only fields the provider confirms are shared with that specific option. Otherwise leave them unknown. Registry data may enrich browsing and determine naming. Never infer limits, tools, reasoning or prices from another provider, related model or general weight repository. Apply known values even after a manual edit or clear. Synced fields have no individual overrides or force flag. Preserve existing values for omitted, null, invalid or unsupported inputs. Warn on invalid mappings. Preserve explicit false, zero rates and empty effort arrays. Metadata updates never change routing, credentials, public aliases or unrelated fields. Restore the established display title even if manually edited. On first sync use only a confirmed decision or definite match for the title. Without a confirmed title, preserve the gateway title and sync the provider's known fields. A registry outage cannot block provider metadata. Require approval for identity changes.

Support advertised context and output limits, mode, vision, function calling, parallel tools, tool choice, structured output, prompt caching, reasoning availability and explicit effort levels, default and mandatory thinking flags. For the pinned discovery contract, map advertised context to `max_input_tokens` and advertised output to `max_output_tokens` and legacy `max_tokens`. Track combined context separately. Never subtract maximum output to guess the input budget. Verify actual enforcement separately. An explicit effort list takes precedence over descriptive prose. Never infer a default effort. Validate positive integral limits and recognized effort names.

On registration and sync, rebuild the entire `model_info.supported_openai_params` list from the exact offering's published request parameters and capability mappings. Compare as sets. Drop withdrawn, unsupported, inferred and manually added entries. Send an explicit empty array when a valid offering has no applicable evidence. Preserve the existing list on catalog failure, invalid parameter data or absence of an exact offering. Omit temperature unless `sync.expose_temperature` is enabled, the provider advertises it and thinking is not mandatory. Never set a sampling value. Show the stored list in Technical details.

For Openference, preserve the live intensity list. Supplement a nonempty list with `none` only for documented and verified exact IDs that report supported effort control. Never infer a toggle from a related release, an alias or a description. Honor explicit upstream levels and skip supplementation when the reasoning format changes. Clear stale choices on explicit always-on or unsupported reasoning.

For AI/ML API, enrich selected and registered chat models with the public request schema for the exact ID. Use the fixed docs-json endpoint without credentials. Do not follow supplied URLs or references. Accept a single request definition or exact-model anyOf alternatives. Add supported ordinary parameters shared across alternatives to catalog capabilities. Combine validated top-level reasoning_effort enums when every alternative declares the selector. Clear stale effort choices when a valid schema omits the selector entirely. Unavailable, malformed, mismatched or ambiguous schemas preserve existing request parameters and effort choices. No inference probes run in litectl.

Use invariant decimal USD per token. The sync allowlist under `litellm_params` is `input_cost_per_token`, `output_cost_per_token`, `cache_read_input_token_cost` and `cache_creation_input_token_cost`. Other mapped discovery fields belong in `model_info`. Distinguish explicit deployment rates from gateway defaults. Write `model_info.off_peak_pricing` as one validated daily UTC schedule. Require nonempty windows and both input and output rates. End hour 24 maps to midnight. Missing cache rates inherit base rates. Avoid mixing a schedule with unrelated base prices. For exact OpenRouter and OpenUncensored routes, use independent decimal maxima for each supported category across published endpoints and applicable tiers. Require matching IDs and valid input/output prices from each endpoint. For AI/ML API use the maximum USD text price per token in each category across listed units, tiers and schedules. Include reasoning in output. Require an explicit listed fallback for unscheduled variable prices. Exclude tool charges and non-text units. Label the estimate and keep partial or failed evidence from changing prices. Preserve custom overrides and incompatible schedules. Other unsupported conditional rates stay unknown. Never infer a rate from expiry or retirement. Group passive notices in selectable pricing and expiration reviews, keeping changes, failures and permanent removals visible in the main preview.

### Missing models

**Automatic disabling defaults to on**, configurable globally and per provider. The default threshold is one verified absence, configurable from 1 to 100. Existing explicit settings take precedence. Only verified outage and disappearance blocks qualify for automatic recovery.

1. Start with zero evidence. Require a complete fresh listing containing this exact eligible route before counting absences. Track history by gateway, deployment, route and catalog scope, including relevant definition changes. Reset on exclusion, provider pause, scope or identity change, manual enable, or turning the policy off. While off, warn only. Never count prior absences when switched back on.
2. Require an independent HTTP 200 response for the full configured scope and unique raw IDs before eligibility filtering. Check declared counts and end markers. For explicitly declared single-page providers require the verified list envelope with no pagination signals. Reject empty, unexpectedly contracted, partial, cached, failed or unauthorized responses. Until the provider's contract is verified, warn only. Retries never count separately.
3. Exact presence resets the streak. An observed but newly ineligible row is still present. A fallback match, ambiguous alias or variant inferred from a base ID cannot establish disappearance. Failed or inconclusive reads do not advance the streak. Record at most one absence per eligible committed sync. Never substitute a stale cache for a failed fetch.
4. At threshold, recheck sync eligibility, enabled status, identity and grants. Block only the concrete deployment by verified API. Record and verify the transition independently from metadata edits. Leave siblings serving. If already blocked, never claim the block. Surface uncertain outcomes for review.

For OpenUncensored, a confirmed outage is separate from absence and retirement. Respect automatic disabling and provider policy. Require fresh exact listing and detail responses, each reporting `available=false` with one or more configured hosts and every configured host offline. Disable only that ID, independently of absence thresholds. Never delete for an outage. Persist outage ownership only after verifying the transition. Store its timestamp in the existing gateway-scoped deployment history, separate from the general automatic block flag. Never infer ownership from status text, legacy automatic blocks or an already blocked deployment.

When the automatic policy is on, restore an included deployment blocked for absence only when the exact eligible route returns in a qualifying catalog under the same scope. OpenUncensored requires fresh listing and detail responses reporting availability with a configured online host for both kinds of recovery. A degraded host alone is inconclusive. Recheck the unchanged route, adapter, API base, credential reference, ID, provider, scope, eligibility, current block and siblings. Journal and verify the enable independently. Clear ownership after recovery, observed enable or manual action. Never enable paused, excluded, expired, retired, missing, manually disabled or unverified deployments automatically. Offer **Keep disabled** for both kinds of recoverable blocks. Confirm it, recheck the live deployment and ownership under lock and relinquish recovery locally without a gateway write or sync exclusion.

Derive OpenUncensored tools and tool choice from any configured backend advertising tool support, and stream from any advertising streaming. Ignore transient host health for capabilities. Preserve parameter evidence on failed or unverified detail reads. Mark the explicit `-thinking` variant as reasoning capable with an empty effort list. Never extrapolate selectable levels from a variant.

Explicit dates are independent of absence counts. Require a fresh response and the exact eligible route. A date without a time includes that full UTC day. Disable a past OpenRouter expiration, expired Openference free route with explicit free flag and zero input/output, or explicit retirement on the next sync when disabling is enabled. Do not disable paid routes for a promotional deadline.

`sync.auto_remove_retired_models` defaults to false. Its TUI toggle requires explicit confirmation to enable, applies independently to interactive and unattended sync, and permits permanent removal only for an included writable exact route with a past `retirementPath` date. Never delete based on absence, free expiry, generic expiration, or an unverified read. Display removal count and IDs prominently. Revalidate the preview, scope, binding, siblings and target, then follow the same per-ID journal, acknowledgement and read-back protocol as direct removal.

For example, with a threshold of two, a committed sync establishes presence. The next complete sync finds the ID absent and records one. A failed refresh leaves the count at one. A dry run projects a block without advancing the count. The next qualifying committed absence reaches two. An intervening committed sync that sees the ID resets the count.

Revalidate each provider independently. OpenRouter requires matching raw count to `total_count` and explicit null `links.next`. Openference, OpenUncensored and AI/ML API (chat scope) use guarded single-page lists. For all four reject drops larger than the greater of one row or 10% of the last accepted count. Do not lower the baseline on a rejected response. Show effective status and reasons per provider even when the global setting is on.

## 7. Storage, security and scheduling

Use `/opt/litectl/litectl` and a symlink at `/usr/local/bin/litectl`. Resolve the actual executable directory through the symlink, independent of working directory or cron. Default to adjacent `settings.toml`. For commands that load settings, an explicit `--config` selects another file and fails when missing. Resolve relative storage paths from the selected settings directory. Keep each gateway's state, credential associations, private catalogs and schedules isolated even when configurations share a directory.

| Location | Contents |
| --- | --- |
| `settings.toml` | Gateway, management key, sync, cache, schedule, update and logging settings |
| `providers/` | Optional operator-authored JSON/JSONC manifests |
| `data/` | Durable identities, confirmed associations, exclusions, sync history, recovery and availability evidence |
| `cache/` | Disposable provider catalogs, models.dev and selective Hugging Face lookups |
| `logs/` | Optional rotated logs |

### Settings contract

Use one source for defaults, validation and generated examples. Support these operator-facing TOML values. The management key has no built-in value.

| Key | Default | Meaning |
| --- | --- | --- |
| `litellm.base_url` | `http://localhost:4000` | Suggested gateway URL during setup |
| `litellm.management_key` | unset | Literal dedicated key or single environment reference such as `${LITELLM_MANAGEMENT_KEY}` |
| `naming.include_lab` | `true` | Include lab in new or explicitly renamed ordinary model paths |
| `sync.provider_suffix` | `"always"` | Append provider to every title or use `"duplicates"` for repeated titles only |
| `sync.auto_disable_missing_models` | `true` | Subject to the evidence gates in section 6 |
| `sync.missing_model_confirmations` | `1` | Integer, 1–100 |
| `sync.expose_temperature` | `false` | Advertise published temperature support when thinking is optional |
| `sync.auto_remove_retired_models` | `false` | Remove explicitly retired models during sync |
| `cache.refresh_interval_hours` | `24` | Positive lifetime for browsing, independent of sync |
| `schedule.enabled` | `false` | No cron entry before explicit consent |
| `schedule.cron` | `0 3 * * *` | Daily at 03:00 in the cron host's local time |
| `updates.check_automatically` | `true` | Check and notify in the TUI only |
| `logging.level` | `Info` | Standard NLog level, including Off |
| `logging.file_enabled` | `false` | Optional rotated file output |

A provider manifest's sync settings override the global absence policy and threshold when supplied. No setting bypasses eligibility checks. Reject invalid values and unknown settings. Resolve environment references only when needed, without shell evaluation, recursive expansion or a .env parser. Report missing variable names only. Preserve unresolved references when editing other settings.

### Local data and trust boundaries

- Create and replace settings with mode 0600 for the designated runtime user. Refuse to use a literal key from an insecure file. Keep the executable and symlink protected from runtime writes. Permit that user to save private settings atomically without write permission to replace the binary. One option is an installer-managed settings link into a private writable directory, with paths relative to the logical settings location. Document permissions, backup and recovery. Allow the console, sync, cron and updates as root for a root-owned installation (r3 onward). Default to the account running Bash. Root may designate another user with `--user USER`. Require the same owner on upgrades and refuse root access to regular-user runtime state.
- Use a dedicated revocable management key with the minimum verified grants. Never fall back to a master key. Changing gateway origin requires explicit key selection for the new origin. Mask secrets. Keep keys out of diagnostics, logs, exceptions, arguments, cron, caches, fixtures and JSON state. Explicit private profile backups preserve literal settings and unresolved references. Store only approved response fields.
- Restrict credentials to intended origins. Prefer HTTPS and allow explicitly trusted private HTTP. Validate destinations, deny cross-origin credential forwarding, encode path components, bound response sizes and timeouts, and identify the application in requests. Limit automatic retries to safe reads with bounded backoff, jitter and Retry-After.
- Use versioned JSON, UTC timestamps, atomic same-filesystem replacement and bounded OS-backed cross-process locks. Reload durable state under lock. Do not wait for user input while holding a lock. On lock timeout skip the mutation, report contention and return a nonzero CLI status. Keep the TUI usable. Reject corrupt or incompatible state. Upgrade version 1 in memory, preserving names, associations, interrupted operations and matching history. Persist version 2 with a required exclusions map on the next committed state change. New configurations and version 1 have no recorded exclusions. A missing state file loses opt-outs. Document backup and restore before unattended sync. Keep caches disposable. Do not import legacy field ownership.
- Load cached catalogs immediately and refresh missing or stale entries in the background. Allow explicit refresh. Invalidate on relevant definition or authorization-scope changes. Do not refresh merely because definitions were reread. Preserve and label the last successful cache on failure. Never use stale data alone to authorize a mutation. Fetch Hugging Face data selectively and cache results. Failed registries or update checks must not prevent browsing, diagnostics or otherwise safe sync.

### Cron

Offer setup during first run and change or removal in Settings. Support hourly, 6-hour, 12-hour, daily and weekly local-time presets and custom cron. Show the installed status separately from saved preferences. When cron is unavailable, allow manual schedule preview only. Show the account, executable, config path and proposed schedule before consent. Use the same runtime account as the TUI. The job runs `litectl sync` with absolute, safely quoted executable and configuration paths. Validate the schedule as time fields only. Never put secrets in the job. Flag environment references that need separate provisioning for cron.

Manage only the entry identified by this installation and configuration. Preserve unrelated jobs and prevent duplicates. No automatic crontab changes when loading settings. Show actual installation status and any mismatch with saved preferences. On missing cron or failure, explain manual setup and never report an uninstalled job as active.

## 8. Minimal command line

| Invocation | Behavior |
| --- | --- |
| `litectl` | Launch the TUI or first-run setup. Require an interactive terminal. |
| `litectl sync [--dry-run]` | Refresh and reconcile all included deployments or preview the plan. |
| `litectl backup FILE.json` | Export one private profile without overwriting a file. |
| `litectl restore FILE.json [--dry-run]` | Validate and preview the local replacement. Require interactive confirmation to write. |
| `litectl status` | Summarize management, last sync, stale sources, missing confirmations and pending actions. |
| `litectl doctor` | Read-only connection, permission, configuration and installation checks. Distinguish verified, failed and untested. |
| `litectl update [--check]` | Check for a newer stable revision and install unless check-only. |
| `litectl update --revision r42` | Explicitly select a published revision. Warn and require confirmation for downgrade. |
| `litectl --version`, `litectl --help` | Show revision or generated help offline. |

Keep backup and restore CLI-only. Validate state scope and provider definitions, preserve private permissions, refuse concurrent sync under the profile lock, and revalidate after confirmation. Retain a recovery copy before replacement. Never activate cron, resolve an environment reference or contact LiteLLM during restore. See [backup contents](OPERATIONS.md#portable-json-backup).

Global `--config <path>`. Help, version and the standalone updater do not require gateway settings or credentials. With no default configuration, `sync` fails with setup guidance and `status` reports unconfigured. Status reads local state only and labels unknowns. Doctor may make safe reads, never test writes. A missing credential for an unused provider is not a gateway outage.

Support `--json` for sync, status and doctor. With this flag emit a single JSON result on stdout, including per-target outcomes on partial failure. Keep logs and diagnostics on stderr. Return zero on success including a no-op or successful check for updates. Return nonzero on invalid arguments, operational failure, cancellation or incomplete requested sync. A valid missing-model warning alone is success. A failed refresh, unverified write or skipped conflict on a requested target is a failure. No prompts in cron. Keep add, remove, rename, sync preference changes and credential management in the TUI.

## 9. Installation and updates

Ship `install.sh` in the repository root on `main`. When a working installer and release exist, feature this command near the top of the README followed by `litectl` and `litectl update`. Provide an inspect-before-running alternative and explain trust in the bootstrap script.

```sh
curl -fsSL https://raw.githubusercontent.com/bobapplemac/litectl/main/install.sh | bash
```

- Publish self-contained Linux x64 and ARM64 executables through GitHub Releases as `litectl-linux-x64` and `litectl-linux-arm64`, plus `SHA256SUMS`. No installed SDK or service required. Document supported Linux environments and prerequisites. Test both architectures before claiming support.
- Release identifiers are `r1`, `r2`, …, monotonically increasing positive integers. Allocate the next number from the highest existing release/tag revision at publish time, handle concurrent publication safely, never reuse revisions, and compare numerically. Use the same revision in tag, release, binary, TUI and updater. Keep `make publish` as an operator convenience. No publication on ordinary builds or tests.
- By default the installer and updater select the highest published stable revision for this repository, ignoring drafts and prereleases. An installed current or newer revision needs no update. Fetch assets from that specific revision. Verify the `SHA256SUMS` revision and asset list and the exact architecture's binary checksum before executing it. Fail safely on missing assets, invalid manifests or checksums, or mismatched revisions. Create directories and symlink safely and request elevation only for protected installation steps. Preserve existing configuration and user data. Do not overwrite unrelated files or symlinks.
- The TUI checks periodically by default with an opt-out, a nonblocking notification and an update action in Settings. Installation requires operator action or explicit invocation of `litectl update`. GitHub unavailability must not block startup or sync. Check-only never installs. Treat `--check` and `--revision` as mutually exclusive. A specific target must be an existing published revision. Refuse noninteractive downgrades. No implicit downgrade.
- Stage and verify the selected artifact and revision, coordinate with running operations, atomically replace the executable, retain a rollback copy and recover from failed validation. Protect durable data across upgrades. Never pass the gateway configuration or management key to GitHub.

## 10. Delivery and acceptance

### Verify contracts before writes

Start with the [compatibility evidence](COMPATIBILITY.md) for LiteLLM 1.112.2. Record pinned versions, actual permissions, request and response shapes, limitations and unverified items in `docs/COMPATIBILITY.md` during implementation. Earlier results guide the tests. Record litectl results separately.

- Recheck key-scoped router inventory via GET `/model/info`, targeted reads by `litellm_model_id`, named lookup via `/credentials/by_name/{name}`, POST `/model/new` and PATCH `/model/{id}/update`. Include matching ID in a model_info delta. Test top-level blocked status and same-alias siblings. Assume no effective conditional write until verified.
- Verify credential listing, creation, update, deletion and dependency visibility, concrete grants for newly created IDs, marker persistence and removal, rename safety, deletion by ID, pricing and display-name round trips. Gate unsupported operations with actionable explanations. Never infer these abilities from successful reads.
- Document required permissions per operation. The predecessor's key allowed by-name reads without listing or deletion rights. Path grants can cover more methods than expected. Report missing capabilities. Never expand grants automatically.
- Start with pinned source and sanitized fixtures. Use an isolated deployment for live tests with explicit authorization. For any separately approved user-gateway mutations, require a recorded backup before testing, plan cleanup and verify it afterward. Never use production for routine tests.
- Record a decision for each unverified contract. If safe rename cannot be established, skip renames. If credential listing is unavailable, try known names. Retain sync preferences locally. If completeness or targeted blocking is unverified, warn only. Document unsupported actions and continue independent milestones.

### Build and verification

Keep build, xUnit tests and documentation available through native dotnet commands. Generate help and the CLI reference from command definitions, commented TOML from settings definitions, and the provider reference, JSON Schema and unresolved examples from source. Keep generation separate from checking. Both `make docs-check` and its documented native equivalent must detect stale or missing files without rewriting. Keep developer tooling outside the user-facing command list. Run tests and the deterministic freshness check in CI. Normal tests and documentation require no live credentials or network after dependency restore.

### Acceptance scenarios

Use sanitized fixtures, fake HTTP and temporary directories. Test behavior and observable outcomes, including the examples in sections 4 and 6. Catalog counts from earlier research are snapshots, never live acceptance thresholds.

| Scenario | Required result |
| --- | --- |
| Four built-ins, new external provider, bad override | Normalize without recompilation. An invalid override cannot silently restore an embedded default. |
| Identity refresh, expired free rate, malformed schedule | Keep public names stable pending approval. Never guess replacement prices or write a partial schedule. |
| Search for a model with digits, switch tabs, resize and return | Exact selection and query survive. Numeric shortcuts never interrupt search or bypass confirmation. |
| Enter a key, cancel, restart offline | No secret in logs, cache or navigation history. Cached data is labeled and read-only for browsing. |
| Discover, pause, restart, resume | Sync defaults on for supported deployments from any source. Preserve deliberate exclusions. Never reconnect silently or delete a credential. |
| Review multiple names with one conflict | Preview all changes. Rename only approved, verified targets in place. Preserve other rows and credentials. |
| Edit, clear, sync and exclude | Restore known values until excluded. Preserve unknowns. Respect false, zero and empty lists. A repeated unchanged sync sends no PATCH. |
| Esc on each root, deep search and edit | Default to Cancel. Ctrl+C asks before quitting. Q never quits. Breadcrumbs track each tab’s navigation stack. Editing the lab preserves the rest of the model. |
| Missing model, dry run, real sync, return | Simulated decisions leave state byte-for-byte unchanged. Only qualified committed absences count. Verify one block and automatic restoration on eligible return. Keep disabled overrides recovery. |
| Corrupt state, changed route or reused deployment ID | Reject invalid state. Suspend conflicting routes. Never transfer absence history or undo an exclusion. |
| Concurrent TUI and cron, interrupted create or lost acknowledgement | Never repeat an uncertain create or identify a deployment by alias alone. Show unresolved outcomes in status. |
| Shared credential or shared alias | Reject unsafe credential deletion. Removing any one database deployment leaves its siblings and credential available. |
| Run setup twice and change the schedule | One job, unrelated jobs preserved. Run from another working directory with no terminal. |
| Update from r9 to r10, reinstall, interrupt download or supply an invalid checksum | Use numeric ordering. A bad download leaves the previous version usable. Preserve settings, verify rollback and test permissions on both architectures. |

### Migration and client verification

Document a migration that stops the old worker first, checks the dedicated key's actual grants, discovers existing routes, checks exclusions and previews sync, verifies results and only then schedules sync. Do not run two reconcilers. Include how to back up local data and how to refresh OpenCode's cache after an alias change. With explicit authorization, confirm OpenCode discovery, instance prefix, display names, context, reasoning and tool behavior without per-model client configuration. Record downstream limitations, including Paseo when tested. Any deprecation notice or archival of the predecessor is a separate future operator decision.
