using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Haven.Desktop.Services;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Desktop.ViewModels;
using HavenOS.Home;
using HavenOS.Home.Discover;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Home's provider catalogue view, backed by the registered model providers.</summary>
public sealed partial class HomeDiscoverPage : UserControl, IActivatablePage, IDisposable
{
    private readonly HomeDiscoverCatalog _catalog;
    private readonly HomeHuggingFaceBrowser _huggingFace;
    private readonly HomeDulchePanel? _dulche;
    private HavenLayoutPreferences<ChatDiagnostics>? _diagnostics;
    private bool ShowDiagnostics => _diagnostics?.Current?.Value.Enabled == true;

    internal HomeDiscoverPage WithDiagnostics(HavenLayoutPreferences<ChatDiagnostics> preferences)
    {
        _diagnostics = preferences;
        return this;
    }

    private void DiagnosticsChanged(HavenLayoutPreferences<ChatDiagnostics>.Snapshot snapshot)
    {
        if (!_active || _disposed || !ReferenceEquals(snapshot, _diagnostics?.Current)) return;
        RefreshPresentation();
        _presentationChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(null));
    }
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly CuiControlLoader _loader;
    private readonly CuiViewModel _bindings = new();
    private readonly Button _browse = new();
    private bool _browsing = true;
    private bool _huggingFaceActivated;
    private readonly TextBox _search = new();
    private readonly ComboBox _category = new() { ItemsSource = new[] { "All categories", "Chat", "Image", "Voice", "Audio (advanced)", "Video (advanced)" }, SelectedIndex = 0 };
    private readonly ComboBox _locality = new() { ItemsSource = new[] { "All locations", "Local", "Cloud", "Remote" }, SelectedIndex = 0 };
    private readonly ListBox _models = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ListBox _inferenceDevices = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _status = new();
    private readonly TextBlock _details = new();
    private readonly Button _refresh = new();
    private readonly Button _manage = new();
    private readonly Button _compare = new();
    private CancellationTokenSource? _readCancellation;
    private long _generation;
    private bool _disposed;

    public HomeDiscoverPage(HomeDiscoverCatalog catalog, IHuggingFaceModelService? huggingFace = null,
        HomeLocalProfileIdentity? homeProfiles = null) : this(catalog, huggingFace, homeProfiles, null) { }

    public HomeDiscoverPage(HomeDiscoverCatalog catalog, IHuggingFaceModelService? huggingFace,
        HomeLocalProfileIdentity? homeProfiles, DulcheLocalClient? dulche, ICatalogRepository? specialists = null,
        CuiThemePreferenceContext? theme = null, Func<CancellationToken, Task<bool>>? openModelPicker = null,
        Func<HomeDiscoverIdentity, CancellationToken, Task<HomeDiscoverModelUseResult>>? useModel = null,
        IHomeModelProfileRepository? modelProfiles = null,
        IHomeModelContextPolicyRepository? contextPolicies = null,
        IHomeModelProviderSetupRepository? providerSetups = null,
        Func<string, bool>? localArtifactValidator = null,
        IHomeModelMeshPreferenceRepository? meshPreferences = null,
        IHomeModelResponsePreferenceRepository? responsePreferences = null,
        IHomeModelRoleSettingsRepository? roleSettings = null,
        IHomeModelInferenceSettingsRepository? inferenceSettings = null,
        Func<CancellationToken, Task<HomeModelInferenceDevicePool?>>? inferenceDevicePool = null,
        IHomeModelResponseSettingsRepository? responseSettings = null,
        IHomeModelAdvancedInferenceSettingsRepository? advancedInferenceSettings = null,
        IHomeModelPermissionSettingsRepository? permissionSettings = null,
        IHomeModelApplicationRepository? modelApplications = null,
        IHomeModelApplicationSessionSource? applicationSessions = null,
        HomeDashboardModelSource? recommendations = null)
    {
        _catalog = catalog;
        _recommendations = recommendations;
        _openModelPicker = openModelPicker;
        _useModel = useModel;
        _modelProfiles = modelProfiles;
        _contextPolicies = contextPolicies;
        _providerSetups = providerSetups;
        _localArtifactValidator = localArtifactValidator;
        _meshPreferences = meshPreferences;
        _responsePreferences = responsePreferences;
        _roleSettings = roleSettings;
        _inferenceSettings = inferenceSettings;
        _inferenceDevicePool = inferenceDevicePool;
        _responseSettings = responseSettings;
        _advancedInferenceSettings = advancedInferenceSettings;
        _permissionSettings = permissionSettings;
        _modelApplications = modelApplications;
        _applicationSessions = applicationSessions;
        _currentProfile = homeProfiles is null ? null : token => homeProfiles.GetCurrentAsync(token).AsTask();
        _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _work = new(StopDiscoverAsync, DetachDiscoverAsync);
        Func<CancellationToken, ValueTask<AuthenticatedResourceActor?>>? currentProfile = homeProfiles is null
            ? null
            : token => homeProfiles.GetCurrentAsync(token);
        _huggingFace = new HomeHuggingFaceBrowser(huggingFace, recommendations?.Profile ?? currentProfile, RunDiscoverAsync);
        _huggingFace.ConfigureInstalled = (id, ct) => OpenAddedModelAsync(DulcheSocketModelProvider.ProviderId, id, ct);
        _huggingFace.QueryChanged += PublishRecommendations;
        _huggingFace.TransferChanged += busy => _bindings.Set("models.canChangeSource", !busy);
        using var stream = typeof(HomeDiscoverPage).Assembly.GetManifestResourceStream("Haven.Desktop.Home.Discover.cui")
            ?? throw new InvalidDataException("The Home Discover CUI document is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "Discover.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Home Discover CUI document is invalid: " +
                string.Join("; ", parser.Diagnostics.Diagnostics
                    .Where(item => item.Severity == CuiDiagnosticSeverity.Error)
                    .Select(item => item.ToString())));
        _loader.BindAuthoredControl("cloud-limit", _ => _cloudBudget);
        _loader.BindAuthoredControl("cloud-model-id", _ => _cloudModelId);
        _loader.BindAuthoredControl("cloud-model-title", _ => _cloudTitle);
        _loader.BindAuthoredControl("cloud-address", _ => _cloudAddress);
        _loader.BindAuthoredControl("cloud-key", _ => _cloudKey);
        _loader.BindAuthoredControl("discover-browse", _ => _browse);
        _loader.BindAuthoredControl("discover-search", _ => _search);
        _loader.BindAuthoredControl("discover-category", _ => _category);
        _loader.BindAuthoredControl("discover-locality", _ => _locality);
        _loader.BindAuthoredControl("discover-models", _ => _models);
        _loader.BindAuthoredControl("profile-inference-devices", _ => _inferenceDevices);
        _loader.BindAuthoredControl("discover-status", _ => _status);
        _loader.BindAuthoredControl("discover-details", _ => _details);
        _loader.BindAuthoredControl("discover-refresh", _ => _refresh);
        _loader.BindAuthoredControl("discover-manage", _ => _manage);
        _loader.BindAuthoredControl("discover-compare", _ => _compare);
        _loader.BindAuthoredControl("discover-huggingface-mount", _ => _huggingFace);
        if (dulche is not null)
        {
            _dulche = new HomeDulchePanel(dulche, RunDiscoverAsync, specialists, theme);
            _dulche.ConfigureInstalled = (id, ct) => _catalogueSource == "local" && !_reviewingDownload
                ? OpenAddedModelAsync(DulcheSocketModelProvider.ProviderId, id, ct) : Task.CompletedTask;
            _dulche.ModelDetailsRequested += OnLocalModelDetails;
            _dulche.CatalogueQueryChanged += PublishRecommendations;
            _loader.BindAuthoredControl("discover-dulche-mount", _ => _dulche);
        }
        _bindings.Set("HasDulche", dulche is not null);
        InitializePresentation();
        _loader.SetBindingContext(this);
        _loader.SetActionDispatcher(this);
        var loaded = _loader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Home Discover could not be rendered. " + string.Join(" ", loaded.Diagnostics
                .Where(item => item.Severity == CuiDiagnosticSeverity.Error).Take(6)
                .Select(item => $"{item.Code} at Discover.cui line {item.Span.Start.Line}.")));
        Content = loaded.Root;
        _loader.WireBindings(loaded.Root);
        _models.ItemTemplate = new FuncDataTemplate<HomeDiscoverModel>((model, _) => new TextBlock
        {
            Text = model is null ? string.Empty : ModelLabel(model) + " · " + ModelSource(model),
            TextWrapping = TextWrapping.Wrap
        });
        _models.SelectionChanged += (_, _) =>
        {
            var selected = SelectedModels();
            SetDiscoverValue(_compare, "IsEnabled", selected.Length is > 0 and <= 20);
            SetDiscoverValue(_details, "Text", selected.Length > 0 ? string.Join("\n\n", selected.Select(Describe)) : "Select a model to inspect its reported metadata.");
            RefreshPresentation();
        };
        _inferenceDevices.ItemTemplate = new FuncDataTemplate<HomeModelInferenceDeviceChoice>(
            (device, _) => new TextBlock
            {
                Text = device is null ? string.Empty : device.Label,
                TextWrapping = TextWrapping.Wrap,
            });
        _inferenceDevices.SelectionChanged += (_, _) =>
        {
            if (_profileInferenceUpdatingDevices || !IsProfileView) return;
            var selected = _inferenceDevices.SelectedItems?
                .OfType<HomeModelInferenceDeviceChoice>().Select(choice => choice.DeviceId).ToArray() ?? [];
            if (_profileInferenceDevices.ToHashSet(StringComparer.Ordinal).SetEquals(selected)) return;
            SetInferencePreference(ref _profileInferenceDevices, selected);
            RefreshModelProfile();
        };
        _browse.Click += async (_, _) => await RunDiscoverEventAsync(OpenCatalogueAsync);
        _refresh.Click += async (_, _) => await RunDiscoverEventAsync(() => ActivateAsync(CancellationToken.None));
        _manage.Click += (_, _) => { if (!_work.IsRetiring) ManageProvidersRequested?.Invoke(this, EventArgs.Empty); };
        _compare.Click += async (_, _) => await RunDiscoverEventAsync(CompareSelectedAsync);
        _search.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            await RunDiscoverEventAsync(() => ActivateAsync(CancellationToken.None));
        };
        _search.TextChanged += (_, _) => RefreshPresentation();
        _category.SelectionChanged += (_, _) =>
        {
            if (_settingQuickFilter) return;
            _capabilityFilter = null;
            RefreshPresentation();
        };
        _locality.SelectionChanged += (_, _) => RefreshPresentation();
        SizeChanged += OnDiscoverSizeChanged;
        AttachedToVisualTree += OnDiscoverAttached;
        DetachedFromVisualTree += OnDiscoverDetached;
        ApplyDiscoverWidth();
        RefreshPresentation();
    }

    public event EventHandler? ManageProvidersRequested;

    private async Task RunDiscoverEventAsync(Func<Task> body)
    {
        try { await body(); }
        catch (Exception error)
        {
            // The original work owner keeps source/operation failures for its external close.
            // UI events report them without escaping through async-void on tab retirement.
            if (!_disposed && !_work.IsRetiring) SetDiscoverValue(_status, "Text", error.Message);
        }
    }

    public Task ActivateAsync(CancellationToken cancellationToken) => RunDiscoverAsync(ActivateCoreAsync, cancellationToken);

    private async Task ActivateCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        _active = true;
        if (_diagnostics is not null)
        {
            _diagnostics.Committed -= DiagnosticsChanged;
            _diagnostics.Committed += DiagnosticsChanged;
        }
        _dulche?.Activate();
        if (!_browsing) return;
        var selected = SelectedModels().Select(model => model.Identity.StableKey).ToHashSet(StringComparer.Ordinal);
        var (generation, token) = StartRead(cancellationToken);
        _models.ItemsSource = Array.Empty<HomeDiscoverModel>();
        SetDiscoverValue(_details, "Text", "Reading registered providers…");
        SetDiscoverValue(_status, "Text", "Reading registered providers…");
        try
        {
            var page = await AwaitDiscoverSourceAsync(_catalog.SearchAsync(CurrentQuery(), token));
            if (!Current(generation, token)) return;
            PublishCatalogue(page);
            await ReadSavedModelsAsync(generation, token);
            if (!Current(generation, token)) return;
            await ReadSavedProfilesAsync(++_savedProfilesEpoch, token);
            if (!Current(generation, token)) return;
            foreach (var model in _catalogueModels.Where(model => selected.Contains(model.Identity.StableKey)))
                _models.SelectedItems?.Add(model);
            var offline = page.Providers.Where(provider => provider.ErrorMessage is not null)
                .Select(provider => ShowDiagnostics ? provider.ProviderId : HomeModelLabels.Provider(provider.DisplayName))
                .Distinct(StringComparer.Ordinal).ToArray();
            var problem = offline.Length > 0 ? "Unavailable providers · " + string.Join(", ", offline) : "";
            SetDiscoverValue(_status, "Text", _observedModelCount <= MaximumObservedModels ? problem :
                $"Showing up to {MaximumObservedModels} of {_observedModelCount} models. Narrow your search and refresh.\n" + problem);
            if (_view is ("catalogue" or "discover") && _shortlist is null)
                await ReadRecommendationsAsync(token);
            if (Current(generation, token) && _view == "catalogue" && _catalogueSource == "huggingface" && !_huggingFaceActivated && !_reviewingDownload)
            {
                await _huggingFace.ActivateAsync(token);
                if (Current(generation, token)) _huggingFaceActivated = true;
            }
            if (SelectedModels().Length == 0) SetDiscoverValue(_details, "Text", "Select models to compare. Only capabilities reported by providers are shown.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current(generation, token)) SetDiscoverValue(_status, "Text", "Model discovery failed. Refresh to query the registered providers again.");
        }
    }

    private Task CompareSelectedAsync() => RunDiscoverAsync(CompareSelectedCoreAsync, CancellationToken.None);

    private async Task CompareSelectedCoreAsync(CancellationToken cancellationToken)
    {
        var selected = SelectedModels();
        if (selected.Length is < 1 or > 20) return;
        var (generation, token) = StartRead(cancellationToken);
        SetDiscoverValue(_details, "Text", "Refreshing selected models…");
        try
        {
            var compared = await AwaitDiscoverSourceAsync(_catalog.CompareAsync(selected.Select(model => model.Identity).ToArray(), token));
            if (!Current(generation, token)) return;
            if (!SelectedModels().Select(model => model.Identity.StableKey)
                    .SequenceEqual(selected.Select(model => model.Identity.StableKey), StringComparer.Ordinal)) return;
            var details = string.Join("\n\n", compared.Models.Select(Describe));
            if (compared.MissingIdentities.Count > 0)
                details += $"\n{compared.MissingIdentities.Count} selected models are no longer available to this catalogue.";
            SetDiscoverValue(_details, "Text", details);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current(generation, token)) SetDiscoverValue(_details, "Text", "The model comparison could not be refreshed. Search again before choosing a model.");
        }
    }

    private HomeDiscoverModel[] SelectedModels() => _models.SelectedItems?.OfType<HomeDiscoverModel>().ToArray() ?? [];
    private static void SetDiscoverValue(Control control, string property, object? value) =>
        CuiPropertyPresentation.Set(control, property, value, CuiPropertyLevel.Instance, "Home Discover state", order: 1);
    private (long Generation, CancellationToken Token) StartRead(CancellationToken cancellationToken)
    {
        _readCancellation?.Cancel();
        _readCancellation?.Dispose();
        _readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        return (++_generation, _readCancellation.Token);
    }
    private bool Current(long generation, CancellationToken token) => !_disposed && !_work.IsRetiring && !token.IsCancellationRequested && generation == _generation;
    private static string ModelLabel(HomeDiscoverModel model) =>
        HomeModelLabels.Name(model.DisplayName ?? model.Name, model.Identity.ModelId);

    private string ModelSource(HomeDiscoverModel model)
    {
        if (ShowDiagnostics) return $"{model.Identity.ProviderId} · {model.Identity.ModelId}";
        if (model.Identity.ProviderId == DulcheSocketModelProvider.ProviderId) return "This device";
        return _providerFilter.ItemsSource?.OfType<ProviderChoice>().FirstOrDefault(item =>
            item.Id == model.Identity.ProviderId)?.Name ?? LocationLabel(model.Locality);
    }

    private string Describe(HomeDiscoverModel model)
    {
        var lines = new List<string> { ModelLabel(model) + " · " + ModelSource(model),
            AvailabilityLabel(model.InstallState) + " · " + ConnectionLabel(model.ConnectionState) };
        void Fact(string label, string? value)
        {
            if (ShowDiagnostics || !string.IsNullOrWhiteSpace(value) &&
                value.ToLowerInvariant() is not ("unknown" or "not reported" or "unreported"))
                lines.Add(label + " · " + (value ?? "Unknown"));
        }
        Fact("Architecture", model.Architecture);
        Fact("Parameters", model.ParameterInformation);
        Fact("Format", model.QuantizationOrFormat);
        Fact("Context", ContextSummary(model));
        Fact("Cost", model.CostClass);
        Fact("Residency", model.Residency);
        Fact("Capabilities", HomeModelLabels.Capabilities(model.Capabilities));
        return string.Join(Environment.NewLine, lines);
    }

    public void Deactivate()
    {
        if (_diagnostics is not null) _diagnostics.Committed -= DiagnosticsChanged;
        _catalogueLimits.Clear();
        ClearCloudInput();
        _active = false;
        _shortlist = null;
        _reviewingDownload = false;
        _recommendationGeneration++;
        _huggingFaceActivated = false;
        _generation++;
        _modelDetailsEpoch++;
        _savedProfilesEpoch++;
        _readCancellation?.Cancel();
        _huggingFace.Deactivate();
        _dulche?.Deactivate();
        RefreshPresentation();
    }
    public Task? OriginalClose => _work.OriginalClose;
    public Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken)
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        _work.DemandExternalClose();
        cancellationToken.ThrowIfCancellationRequested();
        if (_preparation is null || _preparation.IsCompletedSuccessfully) _preparation = PrepareDiscoverAsync();
        return _preparation.WaitAsync(cancellationToken);
    }
    private async Task<bool> PrepareDiscoverAsync()
    { await _loader.WhenActionsIdleAsync(); await _work.JoinAdmittedOriginalsAsync(); return true; }
    public Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();
    public void Dispose() => _work.RequestRetirement();

    private Task<T> AwaitDiscoverSourceAsync<T>(Task<T> actual) =>
        (_work.Executing ?? throw new InvalidOperationException("Discover source work requires its owning operation.")).AwaitAsync(actual);

    private Task RunDiscoverAsync(Func<CancellationToken, Task> body, CancellationToken token) => RunDiscoverAsync(body, token, null);

    private Task RunDiscoverAsync(Func<CancellationToken, Task> body, CancellationToken token, Action? completed) => _work.RunAsync(async original =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, token);
        Exception? failure = null;
        try
        {
            if (_admit is { } admit) await original.AwaitAsync(admit(linked.Token)).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            Task? source = null;
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => { source = body(linked.Token); }).GetTask()).ConfigureAwait(false);
            await original.AwaitAsync(source ?? throw new InvalidOperationException("The Discover read was not acquired.")).ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            if (completed is not null)
            {
                try { await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(completed).GetTask()).ConfigureAwait(false); }
                catch (Exception cleanup) when (failure is not null)
                { throw new AggregateException("The original Models action and final publication failed.", failure, cleanup); }
            }
        }
    });
    private async Task StopDiscoverAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { _disposed = true; Deactivate(); });
        if (_preparation is { } preparation) await preparation.ConfigureAwait(false);
    }
    private async Task DetachDiscoverAsync()
    {
        Task? actions = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            SizeChanged -= OnDiscoverSizeChanged;
            AttachedToVisualTree -= OnDiscoverAttached;
            DetachedFromVisualTree -= OnDiscoverDetached;
            StopDiscoverThemeObservation();
            _bindings.PropertyChanged -= OnDiscoverBindingChanged;
            if (_dulche is not null) _dulche.ModelDetailsRequested -= OnLocalModelDetails;
            _dulche?.Dispose(); _huggingFace.Dispose(); _loader.Dispose(); actions = _loader.WhenActionsIdleAsync();
        });
        if (actions is not null) await actions.ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() => { _readCancellation?.Dispose(); Content = null; });
    }
}
