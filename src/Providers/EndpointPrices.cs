using System.Text.Json;

namespace Litectl;

// A per-field maximum across published token rates. Never use a parent model for a variant.
internal static class EndpointPrices
{
    public const string Estimate = "Estimated rates · highest published price per token category";
    public static string? Summary(IReadOnlyDictionary<string, object> prices)
    {
        static string Rate(decimal amount) => amount == 0 ? "Free"
            : "$" + (amount * 1_000_000).ToString("0.######################", System.Globalization.CultureInfo.InvariantCulture);
        return prices.GetValueOrDefault("input_cost_per_token") is decimal input &&
               prices.GetValueOrDefault("output_cost_per_token") is decimal output
            ? $"{Rate(input)} in · {Rate(output)} out" : null;
    }

    public static CatalogModel Unknown(CatalogModel model) => model with
    {
        ConditionalPricing = true, Pricing = new Dictionary<string, object>(),
        Warnings = [.. model.Warnings, "Pricing unavailable · incomplete published rates"]
    };

    public static CatalogModel Read(CatalogModel model, JsonElement source, bool router)
    {
        try
        {
            var data = router ? Metadata.Read(source, "$.data") : source;
            if (Deployment.Text(data, "id") != model.Id) return Unknown(model);
            var endpoints = Metadata.Read(data, router ? "$.endpoints" : "$.providers");
            if (endpoints.ValueKind != JsonValueKind.Array || endpoints.GetArrayLength() == 0) return Unknown(model);
            Dictionary<string, object> prices = [];
            foreach (var endpoint in endpoints.EnumerateArray())
            {
                var rates = Metadata.Read(endpoint, "$.pricing");
                if (!router && Deployment.Boolean(rates, "known") != true) return Unknown(model);
                Include(rates);
                var tiers = Metadata.Read(rates, "$.overrides");
                if (!Metadata.Present(tiers)) continue;
                if (!router || tiers.ValueKind != JsonValueKind.Array) return Unknown(model);
                foreach (var tier in tiers.EnumerateArray()) Include(tier);
            }
            return model with { Pricing = prices, ConditionalPricing = false, Warnings = [.. model.Warnings, Estimate] };

            void Include(JsonElement rates)
            {
                if (rates.ValueKind != JsonValueKind.Object) throw new FormatException();
                Take("input_cost_per_token", router ? "prompt" : "input_per_mtok", true);
                Take("output_cost_per_token", router ? "completion" : "output_per_mtok", true);
                Take("cache_read_input_token_cost", router ? "input_cache_read" : "cache_read_per_mtok");
                if (router)
                {
                    Take("cache_creation_input_token_cost", "input_cache_write");
                    Take("cache_creation_input_token_cost", "input_cache_write_1h");
                }

                void Take(string field, string key, bool required = false)
                {
                    var value = Metadata.Evaluate(field, new(Path: "$." + key), rates);
                    if (value is decimal amount)
                    {
                        if (!router)
                        {
                            decimal perToken = amount / 1_000_000;
                            if (amount > 0 && perToken == 0) throw new FormatException();
                            amount = perToken;
                        }
                        if (amount > decimal.MaxValue / 1_000_000) throw new FormatException();
                        prices[field] = Math.Max(amount, (decimal)prices.GetValueOrDefault(field, 0m));
                    }
                    else if (required) throw new FormatException();
                }
            }
        }
        catch (Exception e) when (e is FormatException or OverflowException or InvalidOperationException)
        {
            return Unknown(model);
        }
    }
}
