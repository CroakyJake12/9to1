using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Hugging Face CUI panel whose work is retained by the containing Discover page.</summary>
public sealed class HomeHuggingFaceBrowser : UserControl, IDisposable
{
    private readonly IHuggingFaceModelService? _service;
    private readonly Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>>? _profile;
    private readonly Func<Func<CancellationToken, Task>, CancellationToken, Task> _runOwned;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _display = new();
    private readonly Button _access = new();
    private readonly Button _details = new();
    private LocalModelRecommendation? _review;
    private bool _accessOpen, _detailsOpen;
    private readonly TextBox _query = new();
    private readonly ListBox _repositories = new();
    private readonly TextBlock _repositoryDetails = new();
    private readonly ListBox _files = new();
    private readonly TextBlock _installStatus = new();
    private readonly ProgressBar _installProgress = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly TextBox _token = new() { PasswordChar = '•', RevealPassword = false, IsUndoEnabled = false };
    private readonly TextBlock _tokenStatus = new();
    private readonly TextBlock _browserStatus = new();
    private readonly Button _searchButton = new();
    private readonly Button _installButton = new();
    private readonly Button _cancelInstallButton = new();
    private readonly Button _saveTokenButton = new();
    private readonly Button _clearTokenButton = new();
    private readonly Button _removeTokenButton = new();
    private CancellationTokenSource? _operationCancellation;
    private CancellationTokenSource? _installCancellation;
    private HuggingFaceModelDetails? _selectedDetails;
    private HuggingFaceModelFile? _selectedFile;
    private AuthenticatedResourceActor? _boundActor;
    private long _generation;
    private bool _hasToken;
    private bool _busy;
    internal bool IsInstalling => _busy;
    internal string Query => _query.Text ?? "";
    internal event Action? QueryChanged;
    internal event Action<bool>? TransferChanged;
    private bool _disposed;

    public HomeHuggingFaceBrowser(IHuggingFaceModelService? service,
        Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>>? profile,
        Func<Func<CancellationToken, Task>, CancellationToken, Task> runOwned)
    {
        _service = service;
        _profile = profile;
        _runOwned = runOwned ?? throw new ArgumentNullException(nameof(runOwned));
        using var stream = typeof(HomeHuggingFaceBrowser).Assembly.GetManifestResourceStream("Haven.Desktop.Home.HuggingFace.cui")
            ?? throw new InvalidDataException("The Hugging Face CUI document is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "HomeHuggingFace.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Hugging Face CUI document is invalid.");

        _loader.SetBindingContext(_display);
        _loader.BindAuthoredControl("hf-account", _ => _access);
        _loader.BindAuthoredControl("hf-details", _ => _details);
        _loader.BindAuthoredControl("hf-query", _ => _query);
        _loader.BindAuthoredControl("hf-repositories", _ => _repositories);
        _loader.BindAuthoredControl("hf-repository-details", _ => _repositoryDetails);
        _loader.BindAuthoredControl("hf-files", _ => _files);
        _loader.BindAuthoredControl("hf-install-status", _ => _installStatus);
        _loader.BindAuthoredControl("hf-install-progress", _ => _installProgress);
        _loader.BindAuthoredControl("hf-token", _ => _token);
        _loader.BindAuthoredControl("hf-token-status", _ => _tokenStatus);
        _loader.BindAuthoredControl("hf-browser-status", _ => _browserStatus);
        _loader.BindAuthoredControl("hf-search", _ => _searchButton);
        _loader.BindAuthoredControl("hf-install", _ => _installButton);
        _loader.BindAuthoredControl("hf-cancel-install", _ => _cancelInstallButton);
        _loader.BindAuthoredControl("hf-token-save", _ => _saveTokenButton);
        _loader.BindAuthoredControl("hf-token-clear", _ => _clearTokenButton);
        _loader.BindAuthoredControl("hf-token-remove", _ => _removeTokenButton);
        var loaded = _loader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Hugging Face browser could not be rendered: " +
                string.Join("; ", loaded.Diagnostics.Select(item => item.Message)));
        _loader.WireBindings(loaded.Root);
        Content = loaded.Root;
        _access.Click += (_, _) =>
        {
            _accessOpen = !_accessOpen;
            if (!_accessOpen) ClearTokenInput();
            PublishPanel();
            if (_accessOpen) _token.Focus();
        };
        _details.Click += (_, _) => { _detailsOpen = !_detailsOpen; PublishPanel(); };

        _repositories.ItemTemplate = new FuncDataTemplate<HuggingFaceModelSummary>((model, _) => new TextBlock
        {
            Text = model is null ? string.Empty : $"{model.RepositoryId}  ·  {model.Downloads:N0} downloads{(model.Gated ? "  ·  Gated" : "")}",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        _files.ItemTemplate = new FuncDataTemplate<HuggingFaceModelFile>((file, _) => new TextBlock
        {
            Text = file is null ? string.Empty : $"{file.Path}  ·  {FormatBytes(file.Size)}",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        _query.TextChanging += (_, _) =>
        {
            if (_review is not null || _disposed || _busy) return;
            _generation++;
            CancelAndDispose(ref _operationCancellation);
            CuiListSource.Replace(_repositories, Array.Empty<HuggingFaceModelSummary>());
            ClearSelectedRepository();
            SetText(_browserStatus, "");
            QueryChanged?.Invoke();
        };
        _query.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter || _busy || _review is not null) return;
            args.Handled = true;
            await DispatchOwnedAsync(SearchCoreAsync);
        };
        _searchButton.Click += async (_, _) => await DispatchOwnedAsync(SearchCoreAsync);
        _repositories.SelectionChanged += async (_, _) =>
        {
            if (!_busy && _review is null && _repositories.SelectedItem is HuggingFaceModelSummary item)
                await DispatchOwnedAsync(token => LoadDetailsCoreAsync(item, token));
        };
        _files.SelectionChanged += (_, _) =>
        {
            if (_busy) return;
            _selectedFile = _files.SelectedItem as HuggingFaceModelFile;
            _detailsOpen = false;
            SetText(_installStatus, "");
            _installProgress.IsVisible = false;
            UpdateInstallAvailability();
        };
        _installButton.Click += async (_, _) => await DispatchOwnedAsync(InstallCoreAsync);
        _cancelInstallButton.Click += (_, _) => CancelInstall();
        _saveTokenButton.Click += async (_, _) => await DispatchOwnedAsync(SaveTokenCoreAsync);
        _clearTokenButton.Click += (_, _) => ClearTokenInput("Unsaved token input cleared.");
        _removeTokenButton.Click += async (_, _) => await DispatchOwnedAsync(RemoveTokenCoreAsync);
        SetText(_browserStatus, _service is null || _profile is null
            ? "Hugging Face browsing is unavailable in this Home session."
            : "");
        UpdateInstallAvailability();
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_disposed || _busy) return;
        if (!ReadyForHuggingFace()) { SetText(_tokenStatus, "Secure Hugging Face access is unavailable in this Home session."); return; }
        var (generation, token) = BeginOperation(cancellationToken);
        try
        {
            var actor = await CurrentActorAsync(token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState(_boundActor is null ? "" : "The active profile changed. Search again to continue.");
                _boundActor = actor;
            }
            var hasToken = _review is null && await _service!.HasTokenAsync(actor.ProfileId, token);
            if (!await IsCurrentActorAsync(actor, token)) { ClearProfileState("The active profile changed. Reopen Discover to continue."); return; }
            if (IsCurrent(generation, token))
            {
                _hasToken = hasToken;
                SetText(_tokenStatus, hasToken ? "A token is saved securely for this profile." : "No token is saved. Public search remains available.");
                UpdateInstallAvailability();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { if (IsCurrent(generation, token)) ClearProfileState("Secure token status could not be checked."); }
        finally { EndOperation(generation); }
    }

    public void Deactivate()
    {
        _generation++;
        _review = null;
        _accessOpen = _detailsOpen = false;
        CancelAndDispose(ref _operationCancellation);
        CancelAndDispose(ref _installCancellation);
        _boundActor = null;
        _hasToken = false;
        _repositories.ItemsSource = Array.Empty<HuggingFaceModelSummary>();
        ClearSelectedRepository();
        ClearTokenInput();
        _busy = false;
        TransferChanged?.Invoke(false);
        _installProgress.IsVisible = false;
        _installProgress.Value = 0;
        SetText(_installStatus, "");
        SetText(_tokenStatus, "Profile-bound token status is unavailable.");
        SetText(_browserStatus, "");
        SetEnabled(_cancelInstallButton, false);
        UpdateInstallAvailability();
    }

    /// <summary>Review a dashboard selection through the same profile-bound catalogue/install
    /// surface. Re-fetch metadata and preselect only the exact inspected revision and file.</summary>
    public async Task ReviewAsync(LocalModelRecommendation recommendation, AuthenticatedResourceActor expectedActor,
        CancellationToken cancellationToken)
    {
        if (_busy || _disposed) return;
        _review = recommendation;
        _accessOpen = _detailsOpen = false;
        ClearTokenInput();
        ClearSelectedRepository();
        SetText(_browserStatus, "Checking the release…");
        await ActivateAsync(cancellationToken);
        if (!ReferenceEquals(_review, recommendation)) return;
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || !Equals(_boundActor, expectedActor) || !await IsCurrentActorAsync(expectedActor, cancellationToken))
        {
            ClearProfileState("The active profile changed. Refresh recommendations to continue.");
            return;
        }
        await LoadDetailsCoreAsync(new HuggingFaceModelSummary(recommendation.Repository.RepositoryId,
            recommendation.Downloads, 0, recommendation.Repository.Gated), cancellationToken, recommendation);
    }

    private async Task SearchCoreAsync(CancellationToken cancellationToken)
    {
        if (!ReadyForHuggingFace()) return;
        var query = _query.Text?.Trim() ?? string.Empty;
        if (query.Length == 0) { SetText(_browserStatus, "Enter a repository search phrase."); return; }
        if (QueryChanged is not null && new ModelCatalogueSearch(query).IsDescription)
        {
            QueryChanged.Invoke();
            return;
        }
        if (query.Length > 200) { SetText(_browserStatus, "Search phrases can be at most 200 characters."); return; }
        var (generation, token) = BeginOperation(cancellationToken);
        _repositories.ItemsSource = Array.Empty<HuggingFaceModelSummary>();
        ClearSelectedRepository();
        SetText(_browserStatus, "Searching public Hugging Face GGUF repositories…");
        try
        {
            var actor = await CurrentActorAsync(token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState(_boundActor is null ? "" : "The active profile changed. Search again to continue.");
                _boundActor = actor;
            }
            var result = await _service!.SearchAsync(actor.ProfileId, query, token);
            if (!await IsCurrentActorAsync(actor, token)) { ClearProfileState("The active profile changed. Search again to continue."); return; }
            if (!IsCurrent(generation, token)) return;
            CuiListSource.Replace(_repositories, result);
            SetText(_browserStatus, result.Count == 0 ? "No matching models. Try another name." : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (IsCurrent(generation, token)) SetText(_browserStatus, SafeMessage(error, "Hugging Face search is temporarily unavailable.")); }
        finally { EndOperation(generation); }
    }

    private async Task LoadDetailsCoreAsync(HuggingFaceModelSummary repository, CancellationToken cancellationToken,
        LocalModelRecommendation? recommendation = null)
    {
        if (!ReadyForHuggingFace()) return;
        var (generation, token) = BeginOperation(cancellationToken);
        ClearSelectedRepository();
        SetText(_browserStatus, "");
        SetText(_repositoryDetails, "Checking files…");
        try
        {
            var actor = await CurrentActorAsync(token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState("The active profile changed. Search again before choosing a repository.");
                _boundActor = actor;
                return;
            }
            var details = recommendation is null
                ? await _service!.GetDetailsAsync(actor.ProfileId, repository.RepositoryId, token)
                : await _service!.GetRecommendationAsync(actor.ProfileId, recommendation, token);
            if (!await IsCurrentActorAsync(actor, token)) { ClearProfileState("The active profile changed. Search again to continue."); return; }
            if (!IsCurrent(generation, token)) return;
            if (recommendation is not null && (!details.ForRecommendation || details.Files.Count != 1 ||
                details.CommitSha != recommendation.Repository.CommitSha || details.RepositoryId != recommendation.Repository.RepositoryId ||
                details.Files[0] != recommendation.File || !ApprovedLocalModels.Contains(details, recommendation.File)))
            {
                SetText(_repositoryDetails, "The recommended file could not be verified. Refresh suggestions.");
                return;
            }
            _selectedDetails = details;
            CuiListSource.Replace(_files, details.Files);
            SetText(_repositoryDetails, recommendation is null ? details.RepositoryId : "");
            SetText(_browserStatus, details.Gated && !_hasToken ? "This model requires access. Add a read token under Access."
                : details.Files.Count == 0 ? "No supported GGUF files found." : "");
            if (details.Files.Count == 1) _files.SelectedItem = details.Files[0];
            UpdateInstallAvailability();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (IsCurrent(generation, token)) SetText(_repositoryDetails, SafeMessage(error, "Repository details could not be read.")); }
        finally { EndOperation(generation); }
    }

    private async Task SaveTokenCoreAsync(CancellationToken cancellationToken)
    {
        if (!ReadyForHuggingFace()) return;
        var value = _token.Text ?? string.Empty;
        ClearTokenInput();
        if (string.IsNullOrWhiteSpace(value)) { SetText(_tokenStatus, "Paste a token into the masked field before saving."); return; }
        var (generation, token) = BeginOperation(cancellationToken);
        SetText(_tokenStatus, "Saving token to secure storage…");
        try
        {
            var actor = await CurrentActorAsync(token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState("The active profile changed. Reopen Discover before saving a token.");
                _boundActor = actor;
                return;
            }
            await RunActorBoundAsync(actor, generation, token,
                operationToken => _service!.SaveTokenAsync(actor.ProfileId, value.Trim(), operationToken));
            if (!await IsCurrentActorAsync(actor, token)) { ClearProfileState("The active profile changed. Reopen Discover to continue."); return; }
            if (!IsCurrent(generation, token)) return;
            _hasToken = true;
            SetText(_tokenStatus, "Token saved securely for this profile. It cannot be displayed again.");
            SetText(_browserStatus, "Gated repositories can be installed only when this account already has access.");
            UpdateInstallAvailability();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { if (IsCurrent(generation, token)) SetText(_tokenStatus, "Could not save the token securely. The input was cleared."); }
        finally
        {
            if (generation == _generation) ClearTokenInput();
            EndOperation(generation);
        }
    }

    private async Task RemoveTokenCoreAsync(CancellationToken cancellationToken)
    {
        if (!ReadyForHuggingFace()) return;
        var (generation, token) = BeginOperation(cancellationToken);
        SetText(_tokenStatus, "Removing saved token…");
        try
        {
            var actor = await CurrentActorAsync(token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState("The active profile changed. Reopen Discover before changing token access.");
                _boundActor = actor;
                return;
            }
            await RunActorBoundAsync(actor, generation, token,
                operationToken => _service!.RemoveTokenAsync(actor.ProfileId, operationToken));
            if (!await IsCurrentActorAsync(actor, token)) { ClearProfileState("The active profile changed. Reopen Discover to continue."); return; }
            if (!IsCurrent(generation, token)) return;
            _hasToken = false;
            SetText(_tokenStatus, "Saved token removed. Public search remains available.");
            UpdateInstallAvailability();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { if (IsCurrent(generation, token)) SetText(_tokenStatus, "Could not remove the saved token from secure storage."); }
        finally { EndOperation(generation); }
    }

    internal Func<string, CancellationToken, Task>? ConfigureInstalled { get; set; }

    private async Task InstallCoreAsync(CancellationToken cancellationToken)
    {
        if (_busy || !ReadyForHuggingFace() || _selectedDetails is not { } details ||
            _selectedFile is not { } file || !details.Files.Contains(file)) return;
        var (generation, token) = BeginOperation(cancellationToken);
        var installCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _installCancellation = installCancellation;
        _busy = true;
        TransferChanged?.Invoke(true);
        _installProgress.Value = 0;
        _installProgress.IsVisible = true;
        SetText(_installStatus, "Checking the file…");
        SetEnabled(_cancelInstallButton, true);
        UpdateInstallAvailability();
        try
        {
            var actor = await CurrentActorAsync(installCancellation.Token);
            if (actor is null) { ClearProfileState("The active Home profile is unavailable."); return; }
            if (!Equals(_boundActor, actor))
            {
                ClearProfileState("The active profile changed. Search again before installing.");
                _boundActor = actor;
                return;
            }
            var hasToken = !details.ForRecommendation && await _service!.HasTokenAsync(actor.ProfileId, installCancellation.Token);
            if (!await IsCurrentActorAsync(actor, installCancellation.Token))
            {
                ClearProfileState("The active profile changed. Installation was cancelled.");
                return;
            }
            if (!IsCurrent(generation, installCancellation.Token)) return;
            _hasToken = hasToken;
            SetText(_tokenStatus, hasToken ? "A token is saved securely for this profile." : "No token is saved. Public search remains available.");
            UpdateInstallAvailability();
            if (details.Gated && !hasToken)
            {
                SetText(_browserStatus, "This repository is gated. Save a token for an account that already has access before installing.");
                SetText(_installStatus, "Installation requires an authorized account token for this repository.");
                return;
            }
            var progress = new Progress<HuggingFaceInstallProgress>(value =>
            {
                if (_disposed || generation != _generation || installCancellation.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() => ApplyProgress(value, file, generation));
            });
            var result = await RunActorBoundAsync(actor, generation, installCancellation.Token,
                operationToken => _service!.InstallAsync(actor.ProfileId, details, file, progress, operationToken));
            if (!await IsCurrentActorAsync(actor, installCancellation.Token)) { ClearProfileState("The active profile changed. Reopen Discover to continue."); return; }
            if (!IsCurrent(generation, installCancellation.Token)) return;
            SetText(_installStatus, (result.RuntimeObserved ? "Model installed." : "Installed. Waiting for Dulche to refresh.") +
                (result.CleanupPending ? " Temporary file cleanup is pending." : ""));
            SetText(_browserStatus, "");
            if (result.RuntimeObserved && ConfigureInstalled != null)
                await ConfigureInstalled(result.ModelId, cancellationToken);
        }
        catch (OperationCanceledException) when (installCancellation.IsCancellationRequested)
        {
            if (IsCurrent(generation, CancellationToken.None)) SetText(_installStatus, "Installation cancelled.");
        }
        catch (Exception error)
        {
            if (IsCurrent(generation, CancellationToken.None)) SetText(_installStatus, SafeMessage(error, "The model could not be installed."));
        }
        finally
        {
            if (ReferenceEquals(_installCancellation, installCancellation))
            {
                _installCancellation = null;
                installCancellation.Dispose();
                _busy = false;
                TransferChanged?.Invoke(false);
                _installProgress.IsVisible = false;
                SetEnabled(_cancelInstallButton, false);
                UpdateInstallAvailability();
            }
            EndOperation(generation);
        }
    }

    private void ApplyProgress(HuggingFaceInstallProgress progress, HuggingFaceModelFile file, long generation)
    {
        if (!_busy || !IsCurrent(generation, CancellationToken.None)) return;
        var phase = progress.Phase switch
        {
            HuggingFaceInstallPhase.Downloading => "Downloading",
            HuggingFaceInstallPhase.Validating => "Verifying file integrity",
            HuggingFaceInstallPhase.Importing => "Importing into Dulche",
            HuggingFaceInstallPhase.Installed => "Installed",
            _ => "Working"
        };
        if (progress.TotalBytes > 0)
        {
            _installProgress.Value = Math.Clamp((double)progress.ReceivedBytes / progress.TotalBytes, 0d, 1d) * 100d;
            SetText(_installStatus, $"{phase}: {FormatBytes(progress.ReceivedBytes)} of {FormatBytes(progress.TotalBytes)} · {file.Path}");
        }
        else
        {
            _installProgress.Value = 0;
            SetText(_installStatus, $"{phase}: {FormatBytes(progress.ReceivedBytes)} received · {file.Path}");
        }
    }

    private void CancelInstall()
    {
        if (_installCancellation is null || _installCancellation.IsCancellationRequested) return;
        SetText(_installStatus, "Cancelling installation…");
        _installCancellation.Cancel();
    }

    private async Task DispatchOwnedAsync(Func<CancellationToken, Task> operation)
    {
        if (_disposed) return;
        try { await _runOwned(operation, CancellationToken.None); }
        catch { if (!_disposed) SetText(_browserStatus, "The Hugging Face action could not be completed in the current Home session."); }
    }

    private async Task<AuthenticatedResourceActor?> CurrentActorAsync(CancellationToken token)
    {
        if (_profile is null) return null;
        token.ThrowIfCancellationRequested();
        return await _profile(token);
    }

    private async Task<bool> IsCurrentActorAsync(AuthenticatedResourceActor expected, CancellationToken token) =>
        Equals(await CurrentActorAsync(token), expected);

    private async Task<T> RunActorBoundAsync<T>(AuthenticatedResourceActor actor, long generation,
        CancellationToken cancellationToken, Func<CancellationToken, Task<T>> action)
    {
        using var changed = new CancellationTokenSource();
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, changed.Token);
        using var monitorStop = new CancellationTokenSource();
        var monitor = MonitorActorAsync(actor, generation, cancellationToken, changed, monitorStop.Token);
        try { return await action(bound.Token); }
        finally
        {
            monitorStop.Cancel();
            try { await monitor; } catch (OperationCanceledException) { }
        }
    }

    private async Task RunActorBoundAsync(AuthenticatedResourceActor actor, long generation,
        CancellationToken cancellationToken, Func<CancellationToken, Task> action) =>
        await RunActorBoundAsync(actor, generation, cancellationToken, async operationToken =>
        {
            await action(operationToken);
            return true;
        });

    private async Task MonitorActorAsync(AuthenticatedResourceActor expected, long generation,
        CancellationToken operationToken, CancellationTokenSource changed, CancellationToken stopToken)
    {
        try
        {
            while (!stopToken.IsCancellationRequested && !operationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), stopToken);
                if (Equals(await CurrentActorAsync(stopToken), expected)) continue;
                changed.Cancel();
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrent(generation, operationToken))
                        ClearProfileState("The active profile changed. The operation was cancelled.");
                });
                return;
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested || operationToken.IsCancellationRequested) { }
        catch
        {
            changed.Cancel();
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent(generation, operationToken))
                    ClearProfileState("The active profile could not be verified. The operation was cancelled.");
            });
        }
    }

    private bool ReadyForHuggingFace()
    {
        if (_disposed) return false;
        if (_service is not null && _profile is not null) return true;
        SetText(_browserStatus, "Hugging Face browsing is unavailable in this Home session.");
        return false;
    }

    private (long Generation, CancellationToken Token) BeginOperation(CancellationToken parent)
    {
        CancelAndDispose(ref _operationCancellation);
        _operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(parent);
        return (++_generation, _operationCancellation.Token);
    }

    private void EndOperation(long generation)
    {
        if (generation != _generation) return;
        CancelAndDispose(ref _operationCancellation);
        PublishPanel();
    }

    private bool IsCurrent(long generation, CancellationToken token) => !_disposed && !token.IsCancellationRequested && generation == _generation;

    private void ClearSelectedRepository()
    {
        _selectedDetails = null;
        _selectedFile = null;
        _files.ItemsSource = Array.Empty<HuggingFaceModelFile>();
        _detailsOpen = false;
        SetText(_repositoryDetails, "");
        SetText(_installStatus, "");
        UpdateInstallAvailability();
    }

    private void ClearProfileState(string status)
    {
        _accessOpen = false;
        _boundActor = null;
        _repositories.ItemsSource = Array.Empty<HuggingFaceModelSummary>();
        ClearSelectedRepository();
        _hasToken = false;
        _installProgress.Value = 0;
        _installProgress.IsVisible = false;
        SetText(_installStatus, "");
        ClearTokenInput();
        SetText(_tokenStatus, "Profile-bound token status is unavailable.");
        SetText(_browserStatus, status);
        UpdateInstallAvailability();
    }

    private void ClearTokenInput(string? status = null)
    {
        _token.Text = string.Empty;
        _token.RevealPassword = false;
        if (status is not null) SetText(_tokenStatus, status);
    }

    private void UpdateInstallAvailability()
    {
        SetEnabled(_installButton, !_busy && _service is not null && _profile is not null && _boundActor is not null &&
            _selectedDetails is not null && _selectedFile is not null && (!_selectedDetails.Gated || _hasToken));
        SetEnabled(_removeTokenButton, _hasToken && !_busy);
        SetEnabled(_saveTokenButton, !_busy && _service is not null && _profile is not null);
        SetEnabled(_searchButton, !_busy && _service is not null && _profile is not null);
        SetEnabled(_query, !_busy);
        SetEnabled(_repositories, !_busy);
        SetEnabled(_files, !_busy);
        PublishPanel();
    }

    private void PublishPanel()
    {
        if (_disposed) return;
        var model = _selectedDetails;
        var file = _selectedFile;
        _display.Set("Heading", _review?.Name ?? "Hugging Face");
        _display.Set("Byline", _review is null ? "" : $"{_review.Publisher}  ·  Hugging Face");
        _display.Set("HasByline", _review is not null);
        _display.Set("SearchMode", _review is null);
        _display.Set("ShowRepositories", _review is null && _repositories.ItemCount != 0);
        _display.Set("ShowFiles", _review is null && model?.Files.Count > 1);
        _display.Set("ShowAccess", _review is null && _accessOpen);
        _display.Set("HasToken", _hasToken);
        _display.Set("AccessChevron", _accessOpen ? "icon:chevron-up" : "icon:chevron-down");
        _display.Set("HasFile", file is not null && model is not null);
        _display.Set("ShowDetails", _detailsOpen && file is not null);
        _display.Set("DetailsChevron", _detailsOpen ? "icon:chevron-up" : "icon:chevron-down");
        _display.Set("FileSummary", file is null ? "" : file.Path);
        _display.Set("Verification", file is null || model is null ? "" :
            $"{model.RepositoryId}  ·  {model.License}\nRevision  {model.CommitSha}\nSHA-256  {file.Sha256}");
        _display.Set("DownloadLabel", file is null ? "Download and install" : $"Download and install · {FormatBytes(file.Size)}");
        _display.Set("ShowDownload", !_busy && file is not null);
        _display.Set("Downloading", _busy);
    }

    private static string SafeMessage(Exception error, string fallback) => error is HuggingFaceModelException typed
        ? typed.Code switch
        {
            HuggingFaceModelError.AuthenticationRequired => "Hugging Face access could not be verified. Check the saved account access, then retry.",
            HuggingFaceModelError.AccessDenied => "Hugging Face access could not be verified for this repository. Check account access, then retry.",
            HuggingFaceModelError.InvalidRequest => "The repository request is invalid; search again and choose a current result.",
            HuggingFaceModelError.Unavailable => "Hugging Face is temporarily unavailable. Retry the operation.",
            HuggingFaceModelError.InvalidMetadata => "The repository did not provide valid model-file metadata.",
            HuggingFaceModelError.DownloadRejected => "Hugging Face rejected this file download.",
            HuggingFaceModelError.IntegrityFailure => "The downloaded file failed integrity verification and was not installed.",
            HuggingFaceModelError.ImportFailed => "The verified model could not be imported into Dulche.",
            HuggingFaceModelError.SecureStorageUnavailable => "Secure token storage is unavailable. The token was not saved.",
            _ => fallback
        }
        : fallback;

    private static string FormatBytes(long bytes) => bytes < 0 ? "Unknown size"
        : bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB"
        : bytes >= 1024L * 1024 ? $"{bytes / (1024d * 1024):0.##} MiB" : $"{bytes:N0} bytes";

    private static string ShortCommit(string value) => value.Length <= 12 ? value : value[..12];
    private void SetText(Control control, string value)
    {
        CuiPropertyPresentation.Set(control, "Text", value, CuiPropertyLevel.Instance, "Home Hugging Face state", order: 1);
        if (_disposed) return;
        if (control == _browserStatus) _display.Set("HasNotice", value.Length != 0);
        if (control == _repositoryDetails) _display.Set("HasRepositoryInfo", value.Length != 0);
        if (control == _installStatus) _display.Set("HasTransfer", value.Length != 0);
    }
    private static void SetEnabled(Control control, bool value) =>
        CuiPropertyPresentation.Set(control, "IsEnabled", value, CuiPropertyLevel.Instance, "Home Hugging Face state", order: 1);

    private static void CancelAndDispose(ref CancellationTokenSource? source)
    {
        var current = source;
        source = null;
        if (current is null) return;
        try { current.Cancel(); } catch (ObjectDisposedException) { }
        current.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TransferChanged = null;
        QueryChanged = null;
        _generation++;
        _review = null;
        _accessOpen = _detailsOpen = false;
        CancelAndDispose(ref _operationCancellation);
        CancelAndDispose(ref _installCancellation);
        ClearTokenInput();
        _loader.Dispose();
        Content = null;
    }
}
