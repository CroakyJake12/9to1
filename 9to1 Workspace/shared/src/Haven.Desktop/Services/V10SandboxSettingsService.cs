using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

internal sealed record V10SandboxDestinationView(string Key, string Label, string Icon, string Description, bool OpensDestinationOnly);
internal sealed record V10SandboxPageView(string Heading, IReadOnlyList<string> SupportedBoundaries, string? SelectedBoundary,
    string Message, IReadOnlyList<V10SandboxDestinationView> DestinationLinks);

/// <summary>Canonical V10 Sandbox page projection. It reads the real sandbox contract and
/// returns the destination links without creating a sandbox or activating a test.</summary>
internal sealed class V10SandboxSettingsService(V10FoundationService foundation)
{
    private readonly V10FoundationService _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));

    public async Task<V10SandboxPageView> InspectAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var page = await runtime.SandboxSettings.OpenPageAsync(new SandboxPageRequest(), runtime.OwnerContext, token)
            .ConfigureAwait(false);
        return new(page.Heading, page.SupportedBoundaries, page.SelectedBoundary, page.Message,
            page.DestinationLinks.Select(link => new V10SandboxDestinationView(
                link.DestinationId, link.Label, link.Icon, link.ControlsDescription, link.OpensDestinationOnly)).ToArray());
    }
}
