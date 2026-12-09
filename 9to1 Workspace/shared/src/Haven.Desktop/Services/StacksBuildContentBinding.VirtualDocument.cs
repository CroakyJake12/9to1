#if !ANDROID
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Core;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Stacks;
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Services;

internal sealed partial class StacksBuildContentBinding
{
    private sealed record PendingDocument(AppContentAddress Address,
        NativeHomeFilesStackReadSource.SelectedVirtualSource Original, BuildStackVirtualReadAdmission.ReadOnlyDocument Document,
        AuthoringOrigin? Authoring);
    private readonly ConcurrentDictionary<string, PendingDocument> _pendingBuildDocuments = new(StringComparer.Ordinal);

    private async Task<string> OpenSelectedInBuildAsync(BrowseAppContentRequest originatingTab,
        NativeHomeFilesStackReadSource.SelectedVirtualSource selected, AuthoringOrigin? authoring,
        Task originalSettlement, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        Demand(originatingTab);
        if (selected.Actor != _actor || !selected.IsOriginalCurrent ||
            !selected.StackSelection.IsStillSelectedForInitialPublication())
            return "The selected file changed. Select it again to open it in Build.";
        using var reviewLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _windowLifetime,
            selected.StackSelection.OriginalRevocation);
        var current = reviewLifetime.Token;
        BuildStackVirtualReadAdmission.Prepared? review = null;
        try
        {
            review = await _buildReads.PrepareAsync(selected, $"native-stacks-{originatingTab.TabId:D}", current);
            if (review is null)
                return "Build was not allowed to read this file.";
            if (review.Review.State == HomePermissionRequestState.PendingApproval)
                await _presentBuildReview(review.Review.RequestId, originalSettlement, current);
            if (!selected.StackSelection.IsStillSelectedForInitialPublication())
                return "The selected file changed. Select it again to open it in Build.";
            var document = await _buildReads.ReadAfterReviewAsync(review, current);
            if (document is null)
                return "Build did not open this file.";
            Demand(originatingTab);
            current.ThrowIfCancellationRequested();
            if (!selected.IsOriginalCurrent || !selected.StackSelection.IsStillSelectedForInitialPublication())
                return "The selected file changed. Select it again to open it in Build.";
            var identity = document.Source.Identity;
            var pathIdentity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.Path))).ToLowerInvariant();
            var sequence = identity.RevisionSequence.ToString(CultureInfo.InvariantCulture);
            // This is a deterministic source location, never a request ID, grant or
            // bearer token. It cannot open anything without this live window admission.
            var address = AppContentAddress.Parse($"9to1://dev/stacks-source/{identity.ProjectId:D}/{identity.DomainId:D}/{identity.RevisionId:D}/{sequence}/{pathIdentity}");
            var lookup = address.Value;
            var pending = new PendingDocument(address, selected, document, authoring);
            if (_pendingBuildDocuments.Count >= 16 || !_pendingBuildDocuments.TryAdd(lookup, pending))
                return "Finish the existing Build openings before trying again.";
            var queued = false;
            try
            {
                var transition = _queueOriginal(new(originatingTab.TabId, address, OpenInNewTab: true)
                {
                    HasPendingOriginalStacksRead = () => !document.OriginalRevocation.IsCancellationRequested &&
                        _pendingBuildDocuments.TryGetValue(lookup, out var issued) && ReferenceEquals(issued, pending)
                }, originalSettlement);
                if (transition is null)
                    return "Finish opening the current tab, then try again.";
                queued = true;
                _retainOriginal(ReleaseUnclaimedBuildSourceAsync(transition, lookup));
                return "Opening read-only in Build…";
            }
            finally { if (!queued) _pendingBuildDocuments.TryRemove(lookup, out _); }
        }
        catch (HomePendingStacksReadDismissedException) { return "Review cancelled. Build did not open this file."; }
        catch (HomeInlineReviewExpiredException) { return "The review expired. Open the file again to request access."; }
        catch (UnauthorizedAccessException) { return "The selected file or its access changed. Select it again to open it in Build."; }
        finally { if (review is not null) await _buildReads.WithdrawUnclaimedAsync(review); }
    }

    private async Task ReleaseUnclaimedBuildSourceAsync(Task transition, string lookup)
    {
        try { await transition.ConfigureAwait(false); }
        finally { _pendingBuildDocuments.TryRemove(lookup, out _); }
    }

    private IBrowseNativeAppContentSession TakeBuildSource(BrowseAppContentRequest request)
    {
        Demand(request);
        var lookup = request.Address.Value;
        if (request.Address.ResourceSegments.Count != 6 ||
            !_pendingBuildDocuments.TryGetValue(lookup, out var pending) || pending.Address.Value != lookup ||
            !_pendingBuildDocuments.TryRemove(lookup, out var exact) || !ReferenceEquals(exact, pending) ||
            !exact.Original.IsOriginalCurrent || exact.Document.OriginalRevocation.IsCancellationRequested)
            throw new BrowseStacksRouteReopenRequired(isSourceFile: true);
        return new BuildSourceSession(this, request, exact);
    }

    private sealed class BuildSourceSession(StacksBuildContentBinding owner, BrowseAppContentRequest request,
        PendingDocument admission) : IBrowseNativeAppContentSession, IBrowseAppUnavailableStatus, IBrowseOriginalStacksFilePublication
    {
        private readonly object _gate = new();
        private readonly CancellationToken _originalLifetime = admission.Document.OriginalRevocation;
        private PendingDocument? _unpublished = admission;
        private Task? _initialization, _close;
        private Border? _view;
        private CuiSceneHost? _scene;
        private CuiViewModel? _bindings;
        private CancellationTokenRegistration _revocation;
        private int _hasDrawableContent;
        private readonly CancellationTokenSource _branchReviewCancellation = new();
        private Task? _branchSave;
        private string? _branchBaseline;
        private PendingDocument? _branchAdmission;
        private bool HasDirtyBranchDraft => _bindings?.Get("BranchEditing") is true &&
            !string.Equals(_bindings.Get("BranchDraft") as string, _branchBaseline, StringComparison.Ordinal);
        public AppContentAddress Address => request.Address;
        public string Title => "Build";
        public string? UnavailableStatus => _originalLifetime.IsCancellationRequested
            ? "This file is no longer available in Build. Open it again from Stacks." : null;
        public string IconKey => "code";
        public event EventHandler? StateChanged;
        public Task? OriginalInitialization { get { lock (_gate) return _initialization; } }
        public Task? OriginalClose { get { lock (_gate) return _close; } }
        private bool IsCurrent => owner.Alive && !_originalLifetime.IsCancellationRequested && OriginalClose is null;
        public bool IsPublicationCurrent => IsCurrent && OriginalInitialization?.IsCompletedSuccessfully == true && Volatile.Read(ref _hasDrawableContent) == 1;
        public bool CanRetireOriginalView => OriginalClose?.IsCompletedSuccessfully == true;
        public bool IsOriginalStacksReadRevoked => _originalLifetime.IsCancellationRequested;
        public Control OriginalNativeView
        {
            get
            {
                Dispatcher.UIThread.VerifyAccess();
                if (!IsPublicationCurrent) throw new UnauthorizedAccessException("The original Stacks source closed.");
                return _view!;
            }
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate)
                return _initialization ??= _close is null ? InitializeOriginalAsync(cancellationToken)
                    : Task.FromException(new ObjectDisposedException(nameof(BuildSourceSession)));
        }

        private async Task InitializeOriginalAsync(CancellationToken token)
        {
            await Task.Yield();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _originalLifetime, owner._windowLifetime);
            var current = lifetime.Token;
            var admitted = Interlocked.Exchange(ref _unpublished, null)
                ?? throw new UnauthorizedAccessException("Open this file again from Stacks.");
            await admitted.Original.StackSelection.ValidateOriginalAsync(current).ConfigureAwait(false);
            var source = admitted.Document.Source;
            if (source.IsBinary || source.Content.IsDefault || source.Content.Length > StackNativeSourceDiff.MaximumSourceBytes)
                throw new UnauthorizedAccessException("The selected Stacks file cannot be displayed as text.");
            var content = new UTF8Encoding(false, true).GetString(source.Content.AsSpan());
            if (content.Contains('\0'))
                throw new UnauthorizedAccessException("The selected Stacks file cannot be displayed as text.");
            var show = await Dispatcher.UIThread.InvokeAsync<Task<CuiSceneAvailability>>(() =>
            {
                owner.Demand(request); current.ThrowIfCancellationRequested();
                if (!IsCurrent || !admitted.Original.IsOriginalCurrent ||
                    !admitted.Original.StackSelection.IsStillSelectedForInitialPublication())
                    throw new UnauthorizedAccessException("The selected Stacks file changed.");
                var model = _bindings = new CuiViewModel();
                model.Set("Path", source.Identity.Path);
                model.Set("Context", $"{admitted.Original.StackSelection.ProjectName} / {admitted.Original.StackSelection.DomainName}");
                model.Set("Source", content);
                AddBranchEditBindings(model, admitted, content);
                _scene = new CuiSceneHost();
                var view = _view = new Border { Child = _scene };
                Volatile.Write(ref _hasDrawableContent, 1);
                // Browse initialization and actual attach are separately scheduled.
                // Guard the physical first mount as well as the detached scene build.
                view.AttachedToVisualTree += CheckOriginalAtAttach;
                void CheckOriginalAtAttach(object? sender, VisualTreeAttachmentEventArgs e)
                {
                    view.AttachedToVisualTree -= CheckOriginalAtAttach;
                    if (!IsCurrent || !admitted.Original.StackSelection.IsStillSelectedForInitialPublication())
                        Withdraw(notify: false);
                }
                _revocation = _originalLifetime.UnsafeRegister(static s =>
                    Dispatcher.UIThread.Post(() => ((BuildSourceSession)s!).Withdraw(), DispatcherPriority.Send), this);
                return _scene.ShowAsync(new("dev", "Build", "StacksSourceReadOnly", LoadSourceDocument(),
                    model, model, owner._readiness)
                {
                    ThemePreference = owner._theme,
                    IsPublicationCurrent = () => IsCurrent
                }, current);
            });
            if ((await show.ConfigureAwait(false)).State != CuiSceneAvailabilityState.Ready)
                throw new UnauthorizedAccessException("Build cannot display the selected Stacks file.");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (admitted.Original.StackSelection.IsStillSelectedForInitialPublication()) return;
                Withdraw();
                throw new UnauthorizedAccessException("The selected Stacks file changed before Build displayed it.");
            });
            current.ThrowIfCancellationRequested();
        }

        private void AddBranchEditBindings(CuiViewModel model, PendingDocument admitted, string content)
        {
            var offer = admitted.Authoring is not null && admitted.Original.StackSelection.HasOwnedWorkingEditCandidate;
            model.Set("OfferBranchEdit", offer);
            model.Set("BranchEditing", false);
            model.Set("BranchReading", true);
            model.Set("BranchEditable", false);
            model.Set("BranchCanSave", false);
            model.Set("SourceViewName", "Read-only Stacks file in Build");
            model.Set("BranchDraft", "");
            model.Set("BranchSaveStatus", "");
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName is "BranchDraft" or "BranchEditable" or "BranchEditing")
                    model.Set("BranchCanSave", IsCurrent && model.Get("BranchEditable") is true && HasDirtyBranchDraft);
            };
            model.On("dev.stacks.begin-branch-edit", _ =>
            {
                if (!IsCurrent || !offer || model.Get("OfferBranchEdit") is not true || !admitted.Original.IsOriginalCurrent) return;
                Volatile.Write(ref _branchAdmission, admitted);
                _branchBaseline = content;
                model.Set("OfferBranchEdit", false);
                model.Set("BranchDraft", content);
                model.Set("BranchEditing", true);
                model.Set("BranchReading", false);
                model.Set("SourceViewName", "Stacks branch editor in Build");
                model.Set("BranchEditable", true);
                model.Set("BranchSaveStatus", "Save records a working change in this branch only. Keep the original Stacks tab open.");
            });
            model.On("dev.stacks.discard-branch-edit", _ =>
            {
                if (!IsCurrent || _branchSave?.IsCompleted == false) return;
                Volatile.Write(ref _branchAdmission, null);
                _branchBaseline = null;
                model.Set("BranchEditable", false);
                model.Set("BranchEditing", false);
                model.Set("BranchReading", true);
                model.Set("SourceViewName", "Read-only Stacks file in Build");
                model.Set("BranchDraft", "");
                model.Set("BranchSaveStatus", "");
                model.Set("OfferBranchEdit", offer);
            });
            model.On("dev.stacks.save-branch-edit", _ =>
            {
                if (!IsCurrent || _branchSave?.IsCompleted == false || !HasDirtyBranchDraft ||
                    model.Get("BranchDraft") is not string draft || _branchAdmission is not { } original) return;
                model.Set("BranchEditable", false);
                var operation = _branchSave = SaveOriginalBranchAsync(model, original, draft);
                owner._retainOriginal(operation);
            });
        }

        private async Task SaveOriginalBranchAsync(CuiViewModel model, PendingDocument original, string draft)
        {
            // The original dispatcher callback retains the operation before publishing or asking Home.
            await Task.Yield();
            Dispatcher.UIThread.VerifyAccess();
            try
            {
                var authoring = original.Authoring;
                if (!IsCurrent || authoring is null || owner._branchWrites is not { } writer ||
                    owner._presentBranchWriteReview is not { } present || !original.Original.IsOriginalCurrent) return;
                bool Current() => IsCurrent && ReferenceEquals(Volatile.Read(ref _branchAdmission), original) && original.Original.IsOriginalCurrent;
                using var ownedReview = CancellationTokenSource.CreateLinkedTokenSource(
                    _originalLifetime, owner._windowLifetime, _branchReviewCancellation.Token);
                var lifetime = ownedReview.Token;
                var proof = await authoring.Issuer.ObserveAsync(authoring.Page, authoring.Folder, owner._actor,
                    original.Document.Source.Identity.ProjectId, Current, lifetime, lifetime);
                if (!Current()) return;
                model.Set("BranchSaveStatus", "Reviewing this branch’s working change…");
                var result = await authoring.Issuer.SaveReviewedOriginalBranchAsync(proof, original.Original, original.Document,
                    new UTF8Encoding(false, true).GetBytes(draft), writer, Current,
                    async (approval, token) =>
                    {
                        var actual = await Dispatcher.UIThread.InvokeAsync<Task>(() => present(approval.RequestId, token));
                        await actual.ConfigureAwait(false);
                    }, $"native-stacks-branch-{request.TabId:D}", lifetime);
                if (!Current()) return;
                if (result is null)
                {
                    model.Set("BranchSaveStatus", "Not saved. Your draft is still here.");
                    return;
                }
                // The saved original pair has advanced. Never keep writing using the old observation.
                Volatile.Write(ref _branchAdmission, null);
                _branchBaseline = null;
                model.Set("Source", draft);
                model.Set("BranchDraft", "");
                model.Set("BranchEditing", false);
                model.Set("BranchReading", true);
                model.Set("SourceViewName", "Read-only Stacks file in Build");
                model.Set("BranchSaveStatus", "Saved to this branch. Reopen the project in Stacks to see the new working change.");
            }
            catch (OperationCanceledException) when (_originalLifetime.IsCancellationRequested || owner._windowLifetime.IsCancellationRequested ||
                _branchReviewCancellation.IsCancellationRequested) { }
            catch (StackFailureException failure)
            {
                if (IsCurrent) model.Set("BranchSaveStatus", failure.Message);
            }
            catch (Exception)
            {
                if (IsCurrent) model.Set("BranchSaveStatus", "Could not confirm this save. Reopen the original in Stacks before trying again.");
            }
            finally
            {
                if (IsCurrent) model.Set("BranchEditable", model.Get("BranchEditing") is true);
            }
        }

        private void Withdraw(bool notify = true)
        {
            Dispatcher.UIThread.VerifyAccess();
            Volatile.Write(ref _hasDrawableContent, 0);
            if (_view is { Child: not null } view)
            {
                view.IsVisible = false;
                view.Child = null;
                _bindings?.Set("Source", "");
                _bindings?.Set("BranchDraft", "");
                Volatile.Write(ref _branchAdmission, null);
                _branchBaseline = null;
                _bindings = null;
                if (notify) StateChanged?.Invoke(this, EventArgs.Empty);
                else Dispatcher.UIThread.Post(() => StateChanged?.Invoke(this, EventArgs.Empty), DispatcherPriority.Send);
            }
        }

        public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Dispatcher.UIThread.CheckAccess() ? Task.FromResult(PrepareToClose())
                : Dispatcher.UIThread.InvokeAsync(PrepareToClose, DispatcherPriority.Normal, cancellationToken).GetTask();
        }

        private bool PrepareToClose()
        {
            if (_branchSave?.IsCompleted == false) return false;
            if (!HasDirtyBranchDraft) return true;
            _bindings?.Set("BranchSaveStatus", "Save or discard the branch draft before closing this file.");
            return false;
        }

        public Task CloseAndDrainAsync()
        {
            lock (_gate) return _close ??= CloseOriginalAsync(_initialization);
        }

        private async Task CloseOriginalAsync(Task? initialization)
        {
            await Task.Yield();
            await _branchReviewCancellation.CancelAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => Withdraw());
            if (_branchSave is { } save) await save.ConfigureAwait(false);
            _branchReviewCancellation.Dispose();
            _revocation.Dispose();
            Interlocked.Exchange(ref _unpublished, null);
            if (initialization is not null)
                try { await initialization.ConfigureAwait(false); }
                catch (OperationCanceledException) when (_originalLifetime.IsCancellationRequested || owner._windowLifetime.IsCancellationRequested) { }
                finally { if (_scene is { } scene) await scene.CloseOriginalAsync().ConfigureAwait(false); }
        }

        private static CakeOS.Cui.CuiDocument LoadSourceDocument()
        {
            using var resource = typeof(BuildSourceSession).Assembly.GetManifestResourceStream("Haven.Desktop.Dev.StacksSourceReadOnly.cui")
                ?? throw new InvalidDataException("Build's Stacks source view is unavailable.");
            using var reader = new StreamReader(resource);
            var parser = new CuiRichParser();
            var loaded = parser.Parse(reader.ReadToEnd(), "StacksSourceReadOnly.cui");
            if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("Build's Stacks source view could not load.");
            return loaded;
        }
    }
}
#endif
