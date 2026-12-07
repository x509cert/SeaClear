using System.Globalization;
using System.Text.Json.Serialization;

namespace DiveClear.App;

internal sealed record LlmModelInfo(
    string Key,
    string Value,
    DateTimeOffset? ModelDate = null,
    string? DateKind = null,
    DateTimeOffset? FetchedAt = null,
    long? InputTokenLimit = null,
    long? OutputTokenLimit = null,
    bool? ImageInput = null,
    bool? ImageOutput = null,
    string? Version = null,
    string? Lifecycle = null,
    DateTimeOffset? RetiresAt = null,
    string? Methods = null,
    decimal? InputPricePerMillion = null,
    decimal? OutputPricePerMillion = null)
{
    [JsonIgnore]
    public string Summary
    {
        get
        {
            var parts = new List<string> { DateSummary };
            if (ImageInput is { } input)
                parts.Add(input ? "Image input" : "No image input");
            if (ImageOutput == true)
                parts.Add("Image output");
            if (InputTokenLimit is { } tokens)
                parts.Add($"Input/context: {Count(tokens)} tokens");
            if (Lifecycle is { Length: > 0 } lifecycle && !lifecycle.Equals("active", StringComparison.OrdinalIgnoreCase))
                parts.Add(lifecycle);
            if (RetiresAt is { } retirement)
                parts.Add($"Retires {Date(retirement)}");
            return string.Join(" | ", parts);
        }
    }

    [JsonIgnore]
    public string Details
    {
        get
        {
            var parts = new List<string> { Key, Value, DateSummary };
            if (FetchedAt is { } fetched)
                parts.Add($"Catalog fetched: {fetched.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}");
            if (Version is { Length: > 0 })
                parts.Add($"Version: {Version}");
            parts.Add($"Image input: {Support(ImageInput)}; image output: {Support(ImageOutput)}");
            if (InputTokenLimit is { } input)
                parts.Add($"Input/context limit: {Count(input)} tokens");
            if (OutputTokenLimit is { } output)
                parts.Add($"Output limit: {Count(output)} tokens");
            if (Methods is { Length: > 0 })
                parts.Add($"Supported methods: {Methods}");
            if (Lifecycle is { Length: > 0 })
                parts.Add($"Lifecycle: {Lifecycle}");
            if (RetiresAt is { } retirement)
                parts.Add($"Scheduled retirement/shutdown: {Date(retirement)}");
            if (InputPricePerMillion is { } inputPrice)
                parts.Add($"Input text: {Price(inputPrice)} USD per 1M tokens");
            if (OutputPricePerMillion is { } outputPrice)
                parts.Add($"Output text: {Price(outputPrice)} USD per 1M tokens");
            if (InputPricePerMillion is not null || OutputPricePerMillion is not null)
                parts.Add("Provider-listed standard token prices; account rates and other charges may differ.");
            parts.Add("Model dates are not training-data cutoffs. Missing metadata does not mean a feature is unsupported.");
            return string.Join(Environment.NewLine, parts);
        }
    }

    private string DateSummary => ModelDate is { } date
        ? $"{DateKind ?? "Created"} {Date(date)}" : "Model date not supplied";

    private static string Date(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Price(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Support(bool? value) => value is { } supported ? supported ? "yes" : "no" : "not supplied";
}
