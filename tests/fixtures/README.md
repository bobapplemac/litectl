# Fixture provenance

The four provider samples were adapted from the MIT-licensed [litellm-model-sync fixtures](https://github.com/bobapplemac/litellm-model-sync/tree/eb9e477ec3e68e0ff79d10c96dae85947abe853c/tests/fixtures). These are partial selections with no credentials. Do not use their sizes to infer completeness, current offerings or availability.

- `aimlapi-models.json` and `openuncensored-models.json` contain selected public chat listings. The AI/ML API request included expanded modalities and capabilities.
- `openference-models.json` includes user-supplied records and public additions from December 6, 2026. Examples include missing cache prices, no output limit, an ineligible image route and an explicit false vision flag.
- `openrouter-models.json` includes a reduced DeepSeek record and public examples from the same date. The batch-only and chat TEE variants share a slug. Other examples include a cache-write rate and reasoning support with no explicit effort list.

`registry.json` is a reduced selection of public models.dev names, repository links and OpenRouter mappings retrieved December 21, 2026. The failure cases and gateway responses constructed in tests are synthetic.
