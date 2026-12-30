#if !ANDROID
using Avalonia.Controls;
using Avalonia.VisualTree;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal Func<OriginalToolLibraryHost?>? ToolLibrary { get; init; }
    private OriginalToolLibraryReview? _libraryReview;
    private string? _libraryKey;
    private long _libraryVisit;
    private bool _checkingLibrary;
    private string? _libraryError;

    private bool CanInspectLibrary => ToolLibrary is not null && _category == "security-permissions" &&
        SettingsTabSelected && !_checkingLibrary && !_unavailable && !IsBusy && _active && IsAlive;

    private void InvalidateLibraryReview()
    {
        ++_libraryVisit;
        ResetLibraryReview();
    }

    private void ResetLibraryReview()
    {
        _libraryKey = null;
        _libraryReview = null;
        _libraryError = null;
    }

    private void PresentToolLibrary()
    {
        var visible = _category == "security-permissions" && ToolLibrary is not null;
        var status = _checkingLibrary ? "Checking the local library…" : _libraryError ?? _libraryReview?.Message;
        _bindings.Set("ToolLibraryVisible", visible);
        _bindings.Set("ToolLibraryCanCheck", CanInspectLibrary);
        _bindings.Set("ToolLibraryHasStatus", visible && status is not null);
        _bindings.Set("ToolLibraryStatus", status ?? "");
        Dictionary<string, object?>[] steps = CanInspectLibrary && _libraryKey is { } key &&
            _libraryReview?.ActionLabel is { } label
            ? [new() { ["Key"] = key, ["Label"] = label }] : [];
        _bindings.Set("ToolLibrarySteps", steps);
    }

    private Task ReviewToolLibraryAsync(bool advance, object? key, CancellationToken caller)
    {
        if (!CanInspectLibrary || advance && (key is not string id || id != _libraryKey ||
                _libraryReview?.ActionLabel is null)) return Task.CompletedTask;
        var expected = advance ? _libraryReview : null;
        var generation = _generation;
        var visit = _libraryVisit;
        var request = _libraryKey;
        return _work.RunAsync(async original =>
        {
            if (generation != _generation || visit != _libraryVisit || !CanInspectLibrary || request != _libraryKey) return;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation &&
                _category == "security-permissions" && visit == _libraryVisit && SettingsTabSelected);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            var token = linked.Token;
            _checkingLibrary = true;
            ResetLibraryReview();
            PresentToolLibrary();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)) || !original.IsAcceptedPublicationCurrent) return;
                OriginalToolLibraryHost? host = null;
                original.RunAcceptedSourceCallback(() => host = ToolLibrary?.Invoke());
                if (host is null)
                {
                    _libraryError = "Reopen Settings in the original profile.";
                    return;
                }
                bool Current() => original.IsAcceptedPublicationCurrent && this.IsAttachedToVisualTree() &&
                    IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(this), host.Owner);
                var result = await original.AwaitAsync(host.ObserveAsync(original, expected,
                    Current, original.RunAcceptedSourceCallback, token));
                if (!Current() || !await original.AwaitAsync(IsAdmittedAsync(token)) || !Current()) return;
                original.RunAcceptedPublicationCallback(() =>
                {
                    _libraryReview = result;
                    if (result is null) _libraryError = "The profile changed. Check the tool library again.";
                    else if (result.ActionLabel is not null) _libraryKey = Guid.NewGuid().ToString("N");
                });
            }
            catch
            {
                if (original.IsAcceptedPublicationCurrent)
                    _libraryError = "Home could not verify this library. Check its status before continuing.";
                throw;
            }
            finally
            {
                _checkingLibrary = false;
                if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(PresentToolLibrary);
                else if (_active && IsAlive)
                    _work.RunSynchronous(now => now.RunAcceptedPublicationCallback(PresentToolLibrary));
            }
        });
    }
}
#endif
