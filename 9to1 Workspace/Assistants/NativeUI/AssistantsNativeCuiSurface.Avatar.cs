using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Assistants.NativeUI;

public interface IAssistantPortraitSource
{
    Avalonia.Media.IImage? Resolve(string key);
    Task PrepareAsync(IReadOnlyList<string> ids, CancellationToken token);
    Task<string?> PickAsync(CancellationToken token);
    Task PersistAsync(string key, CancellationToken token);
}

public sealed partial class AssistantsNativeCuiSurface
{
    private readonly IAssistantPortraitSource? _portraits;
    private async Task ImportAvatarAsync(CancellationToken token)
    {
        var draft = Bindings.OriginalDraft;
        if (draft is null || _portraits is null) return;
        var generation = draft.OriginalGeneration;
        string? key = null;
        string? message = null;
        try { key = await SourceAsync(() => _portraits.PickAsync(token)); }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        { message = "Choose a readable PNG, JPEG or WebP under 20 MB and 32 megapixels."; }
        PublishSynchronous(() =>
        {
            if (!ReferenceEquals(draft, Bindings.OriginalDraft) || draft.OriginalGeneration != generation) return;
            Bindings.SetPhotoError(message);
            if (key is not null) Bindings.SetDraftAvatar(key);
        });
    }

    internal static CuiControlRegistry CreateAvatarRegistry(IAssistantPortraitSource? portraits = null)
    {
        var registry = new CuiControlRegistry();
        registry.RegisterObjectRenderer("AssistantAvatar", _ => new AssistantAvatarIcon(key => portraits?.Resolve(key)));
        return registry;
    }
}
