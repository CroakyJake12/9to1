using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>Only registered prefixes are routes. A colon in a native model
/// name, such as a quantisation tag, remains part of that name.</summary>
internal static class ProviderModelKey
{
    public static (string ProviderId, string ModelName) Resolve(IModelProviderRegistry? registry, string? value)
    {
        var key = value?.Trim() ?? string.Empty;
        var separator = key.IndexOf(':');
        if (separator > 0 && registry?.Find(key[..separator]) is { } provider)
        {
            var name = key[(separator + 1)..];
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("The provider-qualified model key is incomplete.", nameof(value));
            return (provider.Id, name);
        }
        // Compatibility with existing conversations saved with native, unqualified tags.
        return ("ollama", key.Length == 0 ? "unknown" : key);
    }

    public static string ForRequest(ProviderModelDescriptor descriptor) =>
        descriptor.ProviderId.Equals("ollama", StringComparison.OrdinalIgnoreCase) ? descriptor.Name : descriptor.Key;
}
