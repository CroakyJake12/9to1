namespace HavenOS.Home;

/// <summary>Display text only. Selection, routing and accounting keep the provider's exact IDs.</summary>
public static class HomeModelLabels
{
    public static string Name(string? label, string modelId)
    {
        var name = string.IsNullOrWhiteSpace(label) ? modelId : label.Trim();
        static bool Generated(string text) => text.StartsWith("local-", StringComparison.OrdinalIgnoreCase) &&
            text.Length >= 22 && text.Skip(6).All(char.IsAsciiHexDigit);
        if (Generated(name)) return "Local model";
        if (!string.Equals(name, "hf", StringComparison.OrdinalIgnoreCase)) return name;
        var leaf = modelId.TrimEnd('/').Split('/').Last();
        return leaf.Length > 0 && !Generated(leaf) && !string.Equals(leaf, "hf", StringComparison.OrdinalIgnoreCase)
            ? leaf.Replace('_', ' ') : "Hugging Face model";
    }

    public static string Provider(string provider) => provider switch
    {
        "dulche-local" => "This device",
        "strata-local" => "Strata",
        "hf" => "Hugging Face",
        _ => provider
    };

    public static string Capability(string flag) => flag switch
    {
        "ComputerUse" => "Computer use",
        "WebSearch" => "Web search",
        "StructuredOutput" => "Structured output",
        "PromptCaching" => "Prompt caching",
        "UsageReporting" => "Usage reporting",
        "AudioInput" => "Audio input",
        "AudioOutput" => "Audio output",
        "Tools" => "Tool calling",
        _ => flag.Replace('_', ' ')
    };

    public static string Capabilities(IEnumerable<string>? values) => values is null ? "" :
        string.Join(" · ", values.Select(Capability).Distinct().Order(StringComparer.OrdinalIgnoreCase));
}
