using System.Text.Json;

namespace Litectl.Tests;

public class TokenUnitPricesTests
{
    private static CatalogModel Read(object? pricing) => Catalog.Normalize(ProviderFiles.BuiltIns()["aimlapi"].Definition,
        JsonSerializer.SerializeToElement(new { data = new[] { new { id = "lab/test", modalities = new { output = new[] { "text" } }, pricing } } })).Models.Single();

    private static object Unit(string origin, decimal price, int per = 1000000, string phase = "inference") =>
        new { type = "charge", name = "token", content = "text", measure = "output", origin, phase,
            author = origin == "generated" ? "model" : "user", price, per, variable = false };

    [Fact]
    public void MaximaAcrossSchedulesTiersAndReasoningAreIndependent()
    {
        object[] units = [Unit("provided", 1), Unit("generated", 2), Unit("cached", 0), new { name = "call", price = 1 }];
        var model = Read(new { currency = "USD", kind = "variable", units,
            thresholds = new[] { new { units = new[] { Unit("provided", .004m, 1000), Unit("generated", 1) } } },
            schedule = new { defaultUnits = units, rules = new[] { new { units = new[] {
                Unit("provided", 3), Unit("generated", 5), Unit("generated", 6, phase: "reasoning") } } } } });
        Assert.Equal(.000004m, model.Pricing["input_cost_per_token"]);
        Assert.Equal(.000006m, model.Pricing["output_cost_per_token"]);
        Assert.Equal(0m, model.Pricing["cache_read_input_token_cost"]);
        Assert.Equal(3, model.Pricing.Count);
        Assert.Contains(EndpointPrices.Estimate, model.Warnings);
        Assert.Contains(model.Warnings, w => w.Contains("tool"));
    }

    [Fact]
    public void ExplicitFreeAndProviderFallbackAreUsable()
    {
        var units = new[] { Unit("provided", 0), Unit("generated", 0) };
        Assert.Equal(2, Read(new { currency = "USD", kind = "fixed", units }).Pricing.Count);
        Assert.Equal(2, Read(new { currency = "USD", kind = "variable", units,
            billing = new { fallback = "listed-token-estimate" } }).Pricing.Count);
    }

    [Fact]
    public void IncompleteOrUnreliableRatesDoNotChangePricing()
    {
        var units = new[] { Unit("provided", 1), Unit("generated", 2) };
        object?[] invalid = [null, new { currency = "USD", kind = "variable", units },
            new { currency = "EUR", kind = "fixed", units },
            new { currency = "USD", kind = "fixed", units, thresholds = new[] { new { units = units.Take(1) } } },
            new { currency = "USD", kind = "fixed", units = new[] { Unit("provided", -1), units[1] } },
            new { currency = "USD", kind = "fixed", units = new[] { Unit("provided", 1, 0), units[1] } }];
        foreach (var value in invalid)
        {
            var model = Read(value);
            Assert.Empty(model.Pricing);
            Assert.True(model.ConditionalPricing);
        }
    }
}
