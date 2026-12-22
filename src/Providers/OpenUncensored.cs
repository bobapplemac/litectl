using System.Text.Json;

namespace Litectl;

internal static class OpenUncensored
{
    // A listing is a summary. Only the exact detail response supplies per-host capabilities.
    public static bool? Availability(JsonElement data)
    {
        var configured = Configured(data);
        if (configured.Length == 0) return null;
        return Deployment.Boolean(data, "available") switch
        {
            false when configured.All(p => Deployment.Text(p, "status") == "offline") => false,
            true when configured.Any(p => Deployment.Text(p, "status") is "online" or "degraded") => true,
            _ => null
        };
    }

    private static JsonElement[] Configured(JsonElement data)
    {
        var providers = Deployment.Value(data, "providers");
        if (providers.ValueKind != JsonValueKind.Array) return [];
        var entries = providers.EnumerateArray().ToArray();
        if (entries.Any(p => Deployment.Boolean(p, "configured") == null
            || !Deployment.ValidIdentity(Deployment.Text(p, "name")))) return [];
        return entries.Where(p => Deployment.Boolean(p, "configured") == true).ToArray();
    }

    public static CatalogModel Details(CatalogModel model, JsonElement data, bool fresh)
    {
        var hosts = Configured(data);
        if (!fresh || Deployment.Text(data, "id") != model.Id || hosts.Length == 0)
            return Unverified(model);

        var available = Availability(data);
        model = model with { BackendAvailable = available == model.BackendAvailable ? available : null };
        // The router prioritizes tool-capable hosts. Temporary outages don't change declarations.
        bool? AnySupport(string key) => hosts.Any(p => Deployment.Boolean(p, key) == true) ? true
            : hosts.All(p => Deployment.Boolean(p, key) == false) ? false : null;
        var fields = new Dictionary<string, object>(model.ModelInfo);
        var tools = AnySupport("supports_tools");
        var stream = AnySupport("supports_streaming");
        if (tools.HasValue)
        {
            fields["supports_function_calling"] = tools.Value;
            fields["supports_tool_choice"] = tools.Value;
        }
        if (stream == true) fields[SupportedParameters.Field] = new[] { "stream" };
        if (model.Id.EndsWith("-thinking", StringComparison.Ordinal))
        {
            fields["supports_reasoning"] = true;
            fields["reasoning_effort_levels"] = Array.Empty<string>();
        }
        SupportedParameters.Normalize(fields);
        return model with { ModelInfo = fields, InvalidParameters = model.InvalidParameters || tools == null || stream == null };
    }

    public static CatalogModel Unverified(CatalogModel model) =>
        model with { BackendAvailable = null, InvalidParameters = true };
}
