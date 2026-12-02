using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Spaces.Builder;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Spaces;

public sealed partial class SpaceBuilderPage
{
    private sealed record SavedFilesReferenceSnapshot(SpaceBuilderSavedFilesReferenceRequest Request,
        SpaceBuilderDraft Draft, long Generation);
    private sealed record SavedFilesReferenceDisplay(SavedFilesReferenceSnapshot Snapshot,
        HomePreparedArtifactReference Prepared, CuiControlLoader Loader);

    private readonly ContentControl _savedFilesReferenceContent = new()
    { Name = "space-builder-saved-file-reference", IsVisible = false };
    private readonly List<Task> _savedFilesReferenceCloses = [];
    private SavedFilesReferenceDisplay? _savedFilesReferenceDisplay;
    private long _savedFilesReferenceGeneration;
    private bool _savedFilesReferenceBusy;

    private bool CanInspectSavedFilesReference()
    {
        lock (_gate)
        {
            var state = _controller.State;
            return CanMutate() && _filesSource is not null && !_savedFilesReferenceBusy &&
                !state.IsBusy && !state.HasChanges && !state.HasConflict &&
                state.EditorView == SpaceBuilderEditorView.Expert && state.ExpertSection == SpaceBuilderExpertSection.Files;
        }
    }

    private bool SavedFilesReferenceIsCurrent(SavedFilesReferenceSnapshot snapshot)
    {
        lock (_gate)
        {
            var state = _controller.State;
            var request = snapshot.Request;
            return CanMutate() && !state.IsBusy && !state.HasChanges && !state.HasConflict &&
                state.EditorView == SpaceBuilderEditorView.Expert && state.ExpertSection == SpaceBuilderExpertSection.Files &&
                snapshot.Generation == _savedFilesReferenceGeneration && ReferenceEquals(state.Draft, snapshot.Draft) &&
                state.SpaceId == request.Source.SpaceId && state.SpaceRevision == request.Source.SpaceRevision &&
                state.DraftRevision == request.DraftRevision && state.ActiveRevision == request.ActiveRevision &&
                state.Draft.ContextReferences.Count(reference => reference.ContextId == request.Source.Context.ContextId) == 1 &&
                state.Draft.ContextReferences.Single(reference => reference.ContextId == request.Source.Context.ContextId) == request.Source.Context;
        }
    }

    internal Task InspectSavedFilesReferenceAsync(SpaceBuilderSavedFilesReferenceRequest request,
        CancellationToken caller = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        ArgumentNullException.ThrowIfNull(request.Source.Context);
        lock (_gate)
        {
            if (!CanInspectSavedFilesReference() || _filesSource is not { } source)
                throw new InvalidOperationException("Save the current Builder changes before inspecting a saved Files reference.");
            var snapshot = new SavedFilesReferenceSnapshot(request, _controller.State.Draft,
                checked(++_savedFilesReferenceGeneration));
            if (!SavedFilesReferenceIsCurrent(snapshot))
                throw new InvalidOperationException("This Files reference row belongs to another Space or saved draft revision.");
            _savedFilesReferenceBusy = true;
            _controllerOperations++;
            try { return _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => SavedFilesReferenceIsCurrent(snapshot));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
                HomePreparedArtifactReference? prepared = null;
                var transferred = 0;
                try
                {
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        original.DemandPublication();
                        RetireSavedFilesReferenceOnUi();
                        _bindings.Refresh();
                    }).GetTask()).ConfigureAwait(false);
                    void Own(Action body) => Source(() => { body(); return true; });
                    bool Current() => original.IsPublicationCurrent && SavedFilesReferenceIsCurrent(snapshot);
                    prepared = await original.AwaitAsync(Source(() => source.PrepareOriginalSavedFilesReferenceAsync(
                        _originalRegistry, request.Source, request.DraftRevision, request.ActiveRevision,
                        Current, Own, linked.Token))).ConfigureAwait(false);

                    // Revalidate the SAME prepared acquisition again at UI publication.
                    // No CUI markup, persisted label or object ID supplies resource authority.
                    var actualPrepared = prepared;
                    var dispatch = Dispatcher.UIThread.InvokeAsync<Task>(async () =>
                    {
                        await original.AwaitAsync(Source(() => source.RevalidateOriginalSavedFilesReferenceAsync(
                            actualPrepared, request.Source, Current, Own, linked.Token)));
                        linked.Token.ThrowIfCancellationRequested();
                        original.DemandPublication();
                        var handler = new HomeArtifactReferenceObjectHandler(actualPrepared);
                        var shared = handler.Create(request.Source.Context.ContextId,
                            HomeArtifactReferenceObjectHandler.ReferenceContent(request.Source));
                        var rendered = handler.Render(shared);
                        var loader = new CuiControlLoader();
                        try
                        {
                            loader.SetSurface("Spaces", "app.spaces");
                            var content = loader.Load(new CuiRichParser().Parse(rendered.CuiSource))
                                ?? throw new InvalidOperationException("The shared saved-reference renderer produced no display.");
                            var display = new SavedFilesReferenceDisplay(snapshot, actualPrepared, loader);
                            var close = new Button { Name = "space-builder-hide-saved-file-reference", Content = "Hide reference" };
                            close.Click += (_, _) =>
                            {
                                lock (_gate)
                                {
                                    if (!_live || _work.IsRetiring || !ReferenceEquals(_savedFilesReferenceDisplay, display)) return;
                                    _work.RunSynchronous(operation =>
                                    {
                                        operation.BindPublicationGuard(IsPresentationCurrent);
                                        operation.DemandPublication();
                                        RetireSavedFilesReferenceOnUi();
                                    });
                                }
                            };
                            var panel = new StackPanel
                            {
                                Spacing = 6, Margin = new Avalonia.Thickness(24, 8),
                                Children =
                                {
                                    new TextBlock { Text = "Saved file reference", FontWeight = FontWeight.SemiBold },
                                    content,
                                    new TextBlock { Text = "Reference metadata only. File contents and access remain with Files." },
                                    close
                                }
                            };
                            linked.Token.ThrowIfCancellationRequested();
                            original.DemandPublication();
                            _savedFilesReferenceDisplay = display;
                            Interlocked.Exchange(ref transferred, 1);
                            _savedFilesReferenceContent.Content = panel;
                            _savedFilesReferenceContent.IsVisible = true;
                        }
                        catch
                        {
                            if (ReferenceEquals(_savedFilesReferenceDisplay?.Loader, loader)) RetireSavedFilesReferenceOnUi();
                            else RetireSavedFilesReferenceLoader(loader);
                            throw;
                        }
                    }).GetTask();
                    var publication = await original.AwaitAsync(dispatch).ConfigureAwait(false);
                    await original.AwaitAsync(publication).ConfigureAwait(false);
                    prepared = null; // The mounted display now owns this exact acquisition.
                }
                catch (Exception error)
                {
                    if (original.IsPublicationCurrent && SavedFilesReferenceIsCurrent(snapshot) && !linked.IsCancellationRequested)
                    {
                        try
                        {
                            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                if (original.IsPublicationCurrent && SavedFilesReferenceIsCurrent(snapshot) && !linked.IsCancellationRequested)
                                    original.RunAcceptedPublicationCallback(() => Source(() =>
                                    {
                                        _controller.ReportSourceStatus("Could not inspect the saved Files reference; the Builder draft is preserved: " + error.Message);
                                        return true;
                                    }));
                            }).GetTask()).ConfigureAwait(false);
                        }
                        catch (Exception publicationFailure) { original.Retain(publicationFailure); }
                    }
                    throw;
                }
                finally
                {
                    // UI publication transfers custody synchronously. A caller canceled
                    // after that transfer must not dispose an acquisition still mounted.
                    if (Volatile.Read(ref transferred) == 0) prepared?.Dispose();
                    lock (_gate) { _savedFilesReferenceBusy = false; _controllerOperations--; }
                    RefreshBindings();
                }
            }); }
            catch { _savedFilesReferenceBusy = false; _controllerOperations--; throw; }
        }
    }

    private void RetireStaleSavedFilesReferenceOnUi()
    {
        if (_savedFilesReferenceDisplay is { } display && !SavedFilesReferenceIsCurrent(display.Snapshot))
            RetireSavedFilesReferenceOnUi();
    }

    private void RetireSavedFilesReferenceOnUi()
    {
        Dispatcher.UIThread.VerifyAccess();
        var display = _savedFilesReferenceDisplay;
        _savedFilesReferenceDisplay = null;
        List<Exception> failures = [];
        try { _savedFilesReferenceContent.IsVisible = false; } catch (Exception error) { failures.Add(error); }
        try { _savedFilesReferenceContent.Content = null; } catch (Exception error) { failures.Add(error); }
        if (display is not null)
        {
            display.Prepared.Dispose();
            try { RetireSavedFilesReferenceLoader(display.Loader); } catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) throw new AggregateException("The saved Files reference display did not retire cleanly.", failures);
    }

    private void RetireSavedFilesReferenceLoader(CuiControlLoader loader)
    {
        try { loader.Dispose(); }
        finally
        {
            _savedFilesReferenceCloses.RemoveAll(task => task.IsCompletedSuccessfully);
            _savedFilesReferenceCloses.Add(loader.WhenActionsIdleAsync());
        }
    }
}
