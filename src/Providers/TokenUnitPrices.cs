using System.Text.Json;

namespace Litectl;

// AI/ML API prices are charges per declared unit count. Batch and non-text charges are separate.
internal static class TokenUnitPrices
{
    public static CatalogModel Read(CatalogModel model, JsonElement pricing)
    {
        Dictionary<string, object> prices = [];
        bool extras = false;
        try
        {
            bool scheduled = pricing.TryGetProperty("schedule", out var schedule) && Metadata.Present(schedule);
            string? kind = Deployment.Text(pricing, "kind");
            if (Deployment.Text(pricing, "currency") != "USD" || kind is not ("fixed" or "variable")
                || kind == "variable" && !scheduled && Metadata.Read(pricing, "$.billing.fallback").ToString() != "listed-token-estimate")
                throw new FormatException();
            foreach (string key in new[] { "dimensions", "variants" })
                if (pricing.TryGetProperty(key, out var values) && values.GetArrayLength() != 0) throw new FormatException();

            Include(pricing);
            if (scheduled)
            {
                Include(schedule, "defaultUnits", "defaultThresholds");
                var rules = schedule.GetProperty("rules");
                if (rules.GetArrayLength() == 0) throw new FormatException();
                foreach (var rule in rules.EnumerateArray()) Include(rule);
            }
            return model with
            {
                Pricing = prices, ConditionalPricing = false,
                Warnings = [.. model.Warnings, EndpointPrices.Estimate,
                    .. extras ? new[] { "Pricing excludes separate tool or non-text charges" } : []]
            };
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            return EndpointPrices.Unknown(model);
        }

        void Include(JsonElement group, string units = "units", string thresholds = "thresholds")
        {
            Rates(group.GetProperty(units));
            if (group.TryGetProperty(thresholds, out var tiers))
                foreach (var tier in tiers.EnumerateArray()) Rates(tier.GetProperty("units"));
        }

        void Rates(JsonElement units)
        {
            bool input = false, output = false;
            foreach (var unit in units.EnumerateArray())
            {
                if (Deployment.Text(unit, "name") != "token" || Deployment.Text(unit, "content") != "text")
                {
                    extras = true;
                    continue;
                }
                if (Deployment.Text(unit, "type") != "charge" || Deployment.Text(unit, "measure") != "output"
                    || Deployment.Boolean(unit, "variable") != false) throw new FormatException();
                string field = (Deployment.Text(unit, "origin"), Deployment.Text(unit, "author"), Deployment.Text(unit, "phase")) switch
                {
                    ("provided", "user", "inference") => "input_cost_per_token",
                    ("generated", "model", "inference" or "reasoning") => "output_cost_per_token",
                    ("cached", "user", "inference") => "cache_read_input_token_cost",
                    ("cache_write" or "cache_write_1h", "user", "inference") => "cache_creation_input_token_cost",
                    _ => throw new FormatException()
                };
                input |= field == "input_cost_per_token";
                output |= field == "output_cost_per_token" && Deployment.Text(unit, "phase") == "inference";
                if (Metadata.Evaluate(field, new(Path: "$.price"), unit) is not decimal price ||
                    Metadata.Evaluate(field, new(Path: "$.per"), unit) is not decimal per ||
                    per <= 0 || per != decimal.Truncate(per)) throw new FormatException();
                decimal rate = price / per;
                if (price > 0 && rate == 0 || rate > decimal.MaxValue / 1_000_000) throw new FormatException();
                prices[field] = Math.Max(rate, (decimal)prices.GetValueOrDefault(field, 0m));
            }
            if (!input || !output) throw new FormatException();
        }
    }
}
