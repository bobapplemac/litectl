using System.Text.Json;
using static Litectl.Deployment;

namespace Litectl;

internal sealed record FieldChange(string Field, object? Before, JsonElement After)
{
    public bool Billing => Metadata.BasePricing.Contains(Field) || Field == "off_peak_pricing";
}

// Only values derived from the current exact offering and the accepted display title enter this type.
internal sealed record Changes(Dictionary<string, JsonElement> Desired, FieldChange[] Delta, string[] Notes)
{
    public static readonly Changes None = new([], [], []);
    public static JsonElement Current(Deployment row, string field) =>
        Value(Metadata.BasePricing.Contains(field) ? row.Parameters : row.Info, field);

    public static Changes Build(Deployment? row, string? displayName, CatalogModel? exact, bool exposeTemperature = false)
    {
        var desired = new Dictionary<string, JsonElement>();
        if (displayName != null) desired[Metadata.DisplayNameField] = JsonSerializer.SerializeToElement(displayName);
        var notes = exact?.Warnings.ToList() ?? ["No exact published metadata. Limits and prices stay unchanged."];
        if (exact != null)
        {
            foreach (var (field, value) in exact.ModelInfo)
                if (field != "off_peak_pricing") desired[field] = JsonSerializer.SerializeToElement(value);

            if (exact.InvalidParameters)
            {
                desired.Remove(SupportedParameters.Field);
                notes.Add("OpenAI parameters unchanged · invalid provider data");
            }
            else SupportedParameters.Apply(desired, exposeTemperature);
            if (exact.Expiry != null) notes.Add((exact.FreeRoute ? "Free until " : "Provider expiry ") + exact.Expiry);
            if (exact.Retirement != null) notes.Add("Retires " + exact.Retirement);
            if (exact.Replacement != null) notes.Add("Suggested replacement " + exact.Replacement);
            bool expired = exact.Expired;
            var overrides = row == null ? default : Value(row.Info, "pricing_overrides");
            bool advanced = Metadata.Present(overrides) && (overrides.ValueKind != JsonValueKind.Array
                || overrides.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !Metadata.BasePricing.Contains(x.GetString())));
            bool hasSchedule = exact.ModelInfo.TryGetValue("off_peak_pricing", out var schedule);
            bool existingSchedule = row != null && Metadata.Present(Current(row, "off_peak_pricing"));
            bool compatible = row == null || Metadata.BasePricing.All(f => exact.Pricing.ContainsKey(f)
                || !Metadata.Present(Current(row, f)) && !Metadata.Present(Value(row.Info, f)));
            if (expired)
                notes.Add("Expired rate · check existing LiteLLM pricing before serving");
            else if (advanced)
                notes.Add("Pricing unchanged · custom LiteLLM overrides");
            else if (exact.ConditionalPricing)
            {
                if (!notes.Any(n => n.StartsWith("Pricing "))) notes.Add("Pricing unavailable · variable rates");
                if (row != null && Metadata.BasePricing.Any(f => Metadata.Present(Current(row, f))))
                    notes.Add("Review existing LiteLLM prices · current rates unverified");
            }
            else if (existingSchedule && (!hasSchedule || !compatible))
                notes.Add("Preserved existing schedule and base prices together.");
            else
            {
                if (row != null && Metadata.BasePricing.Any(f => !exact.Pricing.ContainsKey(f) && Metadata.Present(Current(row, f))))
                    notes.Add("Review existing LiteLLM prices · some rates are no longer published");
                foreach (var (field, value) in exact.Pricing)
                    desired[field] = JsonSerializer.SerializeToElement(value);
                if (hasSchedule && compatible) desired["off_peak_pricing"] = JsonSerializer.SerializeToElement(schedule);
                else if (hasSchedule) notes.Add("Schedule skipped due to unrelated base rates.");
            }
        }

        var changes = new List<FieldChange>();
        foreach (var (field, value) in desired)
        {
            var before = row == null ? default : Current(row, field);
            if (!Equal(before, value, field))
                changes.Add(new(field, Metadata.Present(before) ? Metadata.SafeCurrent(field, before) : null, value));
        }
        return new(desired, [.. changes], [.. notes]);
    }

    public object Payload(Deployment row, string alias, bool create)
    {
        Dictionary<string, object> payload = [], info = [], parameters = [];
        if (create)
            foreach (var item in row.Parameters.EnumerateObject()) parameters.Add(item.Name, item.Value);
        foreach (var change in Delta)
        {
            if (!Metadata.Fields.ContainsKey(change.Field)) throw new ConfigurationError("Unapproved metadata field.");
            var target = Metadata.BasePricing.Contains(change.Field) ? parameters : info;
            target.Add(change.Field, change.After);
        }
        if (create || row.Alias != alias) payload["model_name"] = alias;
        if (create || info.Count != 0)
        {
            info["id"] = row.Id;
            payload["model_info"] = info;
        }
        if (parameters.Count != 0) payload["litellm_params"] = parameters;
        return payload;
    }

    public bool Applied(Deployment row) => Desired.All(k => Equal(Current(row, k.Key), k.Value, k.Key));

    public static bool Same(Deployment before, Deployment current) =>
        before.Id == current.Id && before.Alias == current.Alias && before.CanWrite == current.CanWrite
        && JsonElement.DeepEquals(before.Parameters, current.Parameters)
        && Metadata.Fields.Keys.Concat([AssociationKey, "db_model", "team_id", "team_public_model_name", "member_auto_router",
            "blocked", "access_groups", "access_via_team_ids", "direct_access", "model_access_group", "pricing_overrides"])
            .All(field => Equal(Value(before.Info, field), Value(current.Info, field), field));

    public static bool Equal(JsonElement a, JsonElement b, string field)
    {
        if (!Metadata.Present(a) || !Metadata.Present(b))
            return !Metadata.Present(a) && !Metadata.Present(b);
        if (field is "reasoning_effort_levels" or SupportedParameters.Field && a.ValueKind == JsonValueKind.Array && b.ValueKind == JsonValueKind.Array)
        {
            try { return Metadata.Strings(a).ToHashSet(StringComparer.Ordinal).SetEquals(Metadata.Strings(b)); }
            catch (FormatException) { return false; }
        }
        return JsonElement.DeepEquals(a, b);
    }
}
