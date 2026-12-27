using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Presentation only. The opaque Home observation stays with its
/// mounted host and is rechecked before every individual step.</summary>
public sealed record AssistantLibraryReview(bool Ready, string Message, string? Action);

public sealed partial class AssistantsCuiBindings
{
    private AssistantLibraryReview? _libraryReview;
    private AssistantConfigurationDraft? _libraryDraft;
    private bool _libraryBusy;
    private bool _libraryTools;
    internal AssistantLibraryReview? ReviewedLibrary =>
        ReferenceEquals(_libraryDraft, _draft) && ShowingConfiguration ? _libraryReview : null;
    internal bool CheckingLibraryForTools => _libraryTools;

    internal void CheckingLibrary(AssistantConfigurationDraft owner, bool tools, bool busy,
        AssistantLibraryReview? state)
    {
        if (!ReferenceEquals(owner, _draft)) return;
        _libraryDraft = owner;
        _libraryTools = tools;
        _libraryBusy = busy;
        _libraryReview = state;
        Refresh();
    }

    private void DisplayLibrary()
    {
        var state = ReviewedLibrary;
        var visible = _libraryBusy || state is { Ready: false };
        Set("LibraryWithIntegrations", visible && !_libraryTools);
        Set("LibraryWithTools", visible && _libraryTools);
        Set("LibraryStatus", _libraryBusy ? "Checking with Home…" : state?.Message ?? "");
        Set("LibraryAction", state?.Action ?? "");
        Set("ShowLibraryAction", !_libraryBusy && state?.Action != null);
        Set("ShowIntegrationHint", !visible || _libraryTools);
        Set("ShowToolHint", !visible || !_libraryTools);
    }
}

public sealed partial class AssistantsNativeCuiSurface
{
    private Func<AssistantLibraryReview?, CancellationToken, Task<AssistantLibraryReview>>? _reviewLibrary;
    private Func<string, CancellationToken, Task>? _presentToolSetup;
    public void BindLibraryReview(Func<AssistantLibraryReview?, CancellationToken, Task<AssistantLibraryReview>> handler,
        Func<string, CancellationToken, Task>? presentToolSetup = null)
    {
        if (IsRetiring || _initialization != null || _reviewLibrary != null)
            throw new InvalidOperationException("Bind the original Home library once before opening Assistants.");
        _reviewLibrary = handler ?? throw new ArgumentNullException(nameof(handler));
        _presentToolSetup = presentToolSetup;
    }

    private async Task<bool> CheckLibraryAsync(bool tools, AssistantLibraryReview? previous, CancellationToken token)
    {
        if (_reviewLibrary is not { } review) return previous == null;
        if (!Bindings.ShowingConfiguration || Bindings.OriginalDraft is not { Identity: not null } draft) return false;
        var submitted = draft.CaptureSubmission();
        bool Current() => !IsRetiring && Bindings.ShowingConfiguration &&
            AssistantConfigurationCapabilityPreferences.IsCurrent(Bindings.OriginalDraft, submitted);
        AssistantLibraryReview? result = null;
        PublishSynchronous(() => Bindings.CheckingLibrary(draft, tools, true, previous));
        try
        {
            result = await SourceAsync(() => review(previous, token));
            return Current() && result.Ready;
        }
        finally
        {
            if (!IsRetiring) PublishSynchronous(() => Bindings.CheckingLibrary(draft, tools, false,
                Current() ? result : null));
        }
    }

    private async Task AdvanceLibraryAsync(CancellationToken token)
    {
        if (Bindings.IsActionAvailable("assistant.library.advance") != true ||
            Bindings.ReviewedLibrary is not { Ready: false, Action: not null } review) return;
        var tools = Bindings.CheckingLibraryForTools;
        if (!await CheckLibraryAsync(tools, review, token)) return;
        if (tools) await ReviewConfigurationCapabilityInitializationAsync(token);
        else await ReadConfigurationCapabilitiesAsync(token);
    }
}
