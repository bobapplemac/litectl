using System.Text;

namespace Litectl.Tests;

public class ReferenceTests
{
    private const string Template = """
        {
          "schemaVersion": 1,
          "id": "example",
          "displayName": "Example",
          "enabled": true,
          "catalog": {
            "url": "https://api.example.org/v1/models",
            "method": "GET",
            "authentication": { "type": "bearer", "source": "environment", "value": "${EXAMPLE_CATALOG_KEY}" },
            "modelsPath": "$.data",
            "modelIdPath": "$.id"
          },
          "litellm": {
            "adapter": "custom_openai",
            "apiBase": "https://api.example.org/v1",
            "modelTemplate": "{modelId}"
          },
          "sync": { "enabled": true },
          "identity": { "titlePath": "$.name", "developerPath": "$.developer" },
          "metadata": {
            "mode": { "constant": "chat" },
            "max_input_tokens": { "coalesce": ["$.context_length", "$.limits[0].input"] },
            "supports_vision": { "path": "$.input_modalities", "contains": "image", "exhaustive": true },
            "input_cost_per_token": { "path": "$.prices.input_per_million", "divide": 1000000 }
          }
        }
        """;

    // Developer-only. The same test renders in memory, writes explicitly or compares byte for byte.
    [Fact]
    public async Task ReferenceFiles()
    {
        var providers = ProviderFiles.BuiltIns();
        var files = new Dictionary<string, string>
        {
            ["docs/CLI.md"] = await Help(),
            ["examples/settings.toml"] = Settings.Example(),
            ["examples/providers/example.json"] = ProviderManifest.Parse(Template).Unresolved,
            ["docs/provider.schema.json"] = ProviderSchema.Generate(),
            ["docs/PROVIDERS.md"] = ProviderReference(providers)
        };
        foreach (var (id, manifest) in providers)
            files.Add($"examples/providers/{id}.json", manifest.Unresolved);

        string? mode = Environment.GetEnvironmentVariable("LITECTL_DOCS");
        if (mode == null) return;
        Assert.True(mode is "check" or "write");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Litectl.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var stale = new List<string>();
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(root.FullName, name);
            var bytes = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"));
            if (mode == "write")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            else if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) stale.Add(name);
        }
        Assert.True(stale.Count == 0, "Missing or stale generated files — " + string.Join(", ", stale));
    }

    private static async Task<string> Help()
    {
        var doc = new StringBuilder("# Command line\n\nGenerated from the application help. Run `make docs` to refresh.\n");
        var root = Program.Commands(TextWriter.Null);
        string currentName = root.Name;
        foreach (string command in root.Subcommands.Select(c => c.Name).Prepend(""))
        {
            using var output = new StringWriter();
            string[] args = command.Length == 0 ? ["--help"] : [command, "--help"];
            Assert.Equal(0, await Program.Run(args, output, output));
            var help = output.ToString().Replace("  " + currentName + " ", "  litectl ");
            doc.AppendLine().AppendLine(("## litectl " + command).TrimEnd()).AppendLine().AppendLine("```text");
            foreach (var line in help.TrimEnd().Split('\n')) doc.AppendLine(line.TrimEnd());
            doc.AppendLine("```");
        }
        return doc.ToString();
    }

    private static string ProviderReference(IDictionary<string, Manifest> providers)
    {
        var doc = new StringBuilder("""
            # Provider reference

            Generated from the embedded manifests and mapping allowlist. Run `make docs` to refresh.

            Start with [the template](../examples/providers/example.json) or one of the examples below. Place a `.json` or `.jsonc` file in `providers/` beside the logical settings file. An external definition replaces the entire built-in with the same ID. Removing the file restores that default. Use `enabled` for the whole definition, `sync.enabled` to suspend reconciliation only. Invalid or duplicate overrides disable the ID. An unidentified file stops reconciliation.

            ## Built-in definitions

            | Example | Adapter | Model template | Default credential | Count and end check |
            | --- | --- | --- | --- | --- |
            """).AppendLine();
        foreach (var (id, manifest) in providers)
        {
            var p = manifest.Definition;
            string count = p.Catalog.SinglePage ? "Guarded single page" : p.Catalog.Completeness == null ? "Warn only" : "Eligible if fresh and complete";
            doc.AppendLine($"| [{p.DisplayName}](../examples/providers/{id}.json) | `{p.LiteLlm.Adapter}` | `{p.LiteLlm.ModelTemplate}` | `{p.Credential}` | {count} |");
        }
        doc.AppendLine("""

            ## Requests and identity

            Use the [schema](provider.schema.json) for editing. The loader also checks paths, types, origins, headers, duplicates and combinations at runtime. Comments and trailing commas are accepted. Schema links are never fetched. Treat overrides as trusted operator input.

            - `catalog` selects an array and exact IDs. Eligibility tests a string array before display. All raw IDs must be unique. `matching.aliasIdsPath` supplies published aliases. Alternate ID paths such as canonical slugs give evidence only.
            - GET has no body. POST can carry a JSON array or object. `modelDetails` takes one `{modelId}` path token on the catalog origin and uses the same authentication. Explicit header or JSON body variables must use `${PUBLIC_NAME}`. Use `${PUBLIC_NAME:-fallback}` for a default or `$${NAME}` for literal text. Variables never expand recursively.
            - Choose `none`, `bearer` or `api-key` with a designated `header`. Protected catalogs use `source` set to `environment` and a single `${NAME}` reference in `value`. Use a separate credential for this origin. Provider inference keys live in LiteLLM.
            - `litellm` binds a literal API base, routing template, adapter and optional `credentialName`. Set `credentialProvider` to the case-sensitive LiteLLM UI provider identifier for new credentials when it differs from the routing adapter. It defaults to the adapter. New generic providers should use `custom_openai` and `{modelId}`. Specify only supported routing options. Ordering in `variants` determines suffix and display order. Only `routing` variants may be selectable. Match dynamic routes using `identity.dynamicIds`, `dynamicPrefixes` or `dynamicSuffixes`.
            - `identity` paths and optional diagnostics support browsing. They never supply capabilities. `sync.autoDisableMissingModels` and `sync.missingModelConfirmations` override global policy. Only declare `catalog.completeness` on a verified unfiltered GET with accurate raw count and explicit null end marker. Alternatively use `catalog.singlePage` for a verified public single-page GET with `object=list` and a `data` array. Only enable `catalog.refreshQuery` for public catalogs that accept a cache-busting sync query. Rejected responses cannot advance the streak.

            ## Mapping evaluation

            1. Select a `path`, a `constant` or an ordered `coalesce` of paths. Paths start at `$`, with dot properties and zero-based `[0]` array indices. Coalescing skips only missing or null values. An explicit `default` supplies a final non-boolean value on missing input, with no scaling. Only use it for documented provider defaults.
            2. Optional predicates are `exists` (present, including zero), `equals` (a JSON scalar) or `contains` (exact string array membership). A missing input stays unknown. Nonmembership becomes false only with `exhaustive`. Alternatively apply `enumMap`, with unknown keys left unknown.
            3. Map `supported_openai_params` to a published parameter or capability array. Only recognized parameters are imported. Streaming, structured outputs and tool calling map to `stream`, `response_format` and `tools`. Explicit tool, schema and effort metadata also contributes. Replace the entire list from valid exact provider evidence, including an empty list when nothing maps. Temperature requires `sync.expose_temperature` and is suppressed for mandatory thinking.
            4. Numeric rules may multiply then divide before final conversion. The target fixes the type. Invalid fields produce warnings without clearing existing values. Publish USD per token. Map unconditional rates directly. For supported endpoint formats, set `diagnostics.endpointPricing` to `openrouter` or `openuncensored` with a matching `modelDetails` endpoint. For AI/ML API token units, set `diagnostics.tokenUnitsPath` to `$.pricing` instead. The `openuncensored` format also checks configured backend capabilities and verifies full outages against the exact catalog listing. For AI/ML API set `diagnostics.aimlChatSchema` to read the public Chat Completions request schema for each selected ID. The highest published rate per category is an estimate. Only use `retirementPath` for an explicit route retirement date because opt-in sync can permanently remove that deployment. Use `diagnostics.reasoningToggleIds` only for exact IDs with a separately verified off switch and Openference-style reasoning metadata. See Openference for a complete daily UTC off-peak schedule. No partial schedules or guessed prices.
            5. Canonical naming owns `display_name`. Credential bindings, route, alias and sync exclusions never come from the mapping language.

            | Field | Required result | LiteLLM destination |
            | --- | --- | --- |
            """);
        foreach (var (field, type) in Metadata.Fields)
            if (field != Metadata.DisplayNameField)
                doc.AppendLine($"| `{field}` | `{type}` | `{(Metadata.BasePricing.Contains(field) ? "litellm_params" : "model_info")}` |");
        return doc.ToString();
    }
}
