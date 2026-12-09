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
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;

namespace Haven.Desktop.Services;

internal sealed partial class StacksBuildContentBinding
{
    private sealed record PendingDocument(AppContentAddress Address,
        NativeHomeFilesStackReadSource.SelectedVirtualSource Original, BuildStackVirtualReadAdmission.ReadOnlyDocument Document);
    private readonly ConcurrentDictionary<string, PendingDocument> _pendingBuildDocuments = new(StringComparer.Ordinal);

    private async Task<string> OpenSelectedInBuildAsync(BrowseAppContentRequest originatingTab,
        NativeHomeFilesStackReadSource.SelectedVirtualSource selected, Task originalSettlement, CancellationToken token)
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
            if (_pendingBuildDocuments.Count >= 16 || !_pendingBuildDocuments.TryAdd(lookup, new(address, selected, document)))
                return "Finish the existing Build openings before trying again.";
            var queued = false;
            try
            {
                var transition = _queueOriginal(new(originatingTab.TabId, address, OpenInNewTab: true), originalSettlement);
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
            throw new UnauthorizedAccessException("Open this file in Build from its original Stacks tab.");
        return new BuildSourceSession(this, request, exact);
    }

    private sealed class BuildSourceSession(StacksBuildContentBinding owner, BrowseAppContentRequest request,
        PendingDocument admission) : IBrowseNativeAppContentSession, IBrowseAppUnavailableStatus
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

        private void Withdraw(bool notify = true)
        {
            Dispatcher.UIThread.VerifyAccess();
            Volatile.Write(ref _hasDrawableContent, 0);
            if (_view is { Child: not null } view)
            {
                view.IsVisible = false;
                view.Child = null;
                _bindings?.Set("Source", "");
                _bindings = null;
                if (notify) StateChanged?.Invoke(this, EventArgs.Empty);
                else Dispatcher.UIThread.Post(() => StateChanged?.Invoke(this, EventArgs.Empty), DispatcherPriority.Send);
            }
        }

        public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        }

        public Task CloseAndDrainAsync()
        {
            lock (_gate) return _close ??= CloseOriginalAsync(_initialization);
        }

        private async Task CloseOriginalAsync(Task? initialization)
        {
            await Task.Yield();
            await Dispatcher.UIThread.InvokeAsync(() => Withdraw());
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
