using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Browser;

/// <summary>
/// Production host for the Haven/browser contextual-agent entry. Owns the
/// single shared CUI composer view and binds the Browser workspace's real
/// tab/group/workspace/artifact state to the canonical
/// IHavenBrowserContextService. No context identity, target, captured source,
/// permission decision or stale state is owned here: every visible pill,
/// details view, operation choice and fresh target comes from the canonical
/// service through BrowserContextualAgentSource.
/// </summary>
internal sealed class BrowserContextualAgentHost : IBrowseContextualAgentHost
{
    private readonly BrowseChrome _chrome;
    private readonly V10HavenBrowserContextService? _service;
    private readonly IOllamaClient? _ollama;
    private readonly UserPreferencesService? _preferences;
    private readonly BrowserContextualAgentSource _source;
    private readonly ChatComposerCuiView _view;
    private readonly Dictionary<Guid, string> _observedAddresses = [];
    private bool _isOpen;
    private bool _disposed;
    private string _status = "Open the Haven contextual agent to attach this page, group, workspace or downloaded artifacts as explicit browser context.";

    public BrowserContextualAgentHost(BrowseChrome chrome, V10HavenBrowserContextService? service,
        IOllamaClient? ollama = null, UserPreferencesService? preferences = null)
    {
        _chrome = chrome ?? throw new ArgumentNullException(nameof(chrome));
        _service = service;
        _ollama = ollama;
        _preferences = preferences;
        _source = new BrowserContextualAgentSource(service, BuildCandidates, CaptureFreshTargetAsync, SendAsync);
        _source.Changed = OnSourceChanged;
        _view = ChatComposerCuiView.CreateDeferred(_source);
        RememberTabs();
        _chrome.StateChanged += OnChromeStateChanged;
    }

    public Control View => _view;
    public bool IsOpen => _isOpen;
    public string Status => _status;
    public event Action? Changed;

    public async Task ToggleAsync(CancellationToken token = default)
    {
        if (_isOpen)
        {
            await CloseAsync(token);
            return;
        }
        if (_service is null)
        {
            SetStatus("The Haven contextual agent is unavailable in this host.");
            return;
        }
        if (!_source.IsStarted)
        {
            SetStatus("Starting the Haven contextual agent...");
            var targets = await BuildTargetsAsync(token);
            var error = await _source.StartAsync("Ask about this page.", targets, token);
            if (error is not null)
            {
                SetStatus(error);
                return;
            }
            RememberTabs();
        }
        try { await _view.InitializeAsync(token); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            SetStatus("Couldn't initialize the shared composer: " + exception.Message);
            return;
        }
        _isOpen = true;
        PublishSummary();
    }

    public Task CloseAsync(CancellationToken token = default)
    {
        if (!_isOpen) return Task.CompletedTask;
        _isOpen = false;
        _status = "Context agent closed; the explicit browser context remains recorded for this conversation.";
        NotifyChanged();
        return Task.CompletedTask;
    }

    private void SetStatus(string status)
    {
        _status = status;
        NotifyChanged();
    }

    private void OnSourceChanged()
    {
        if (_disposed) return;
        if (_source.IsStarted) PublishSummary();
        else NotifyChanged();
    }

    private void PublishSummary()
    {
        if (_source.FreshTargetRequested)
        {
            _status = string.IsNullOrWhiteSpace(_source.StaleMessage)
                ? "A browser context target is stale after navigation; choose a fresh target. Your instruction is preserved."
                : _source.StaleMessage!;
            NotifyChanged();
            return;
        }
        var pills = _source.Pills;
        _status = pills.Count == 0
            ? "No browser context targets remain; the draft instruction is retained."
            : pills.Count == 1
                ? "1 explicit browser context target attached: " + pills[0].Title + "."
                : $"{pills.Count} explicit browser context targets attached: " +
                    string.Join(", ", pills.Select(pill => pill.Title)) + ".";
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke();
        else Dispatcher.UIThread.Post(() => { if (!_disposed) Changed?.Invoke(); });
    }

    private void RememberTabs()
    {
        _observedAddresses.Clear();
        foreach (var tab in _chrome.State.Tabs)
            _observedAddresses[tab.Id] = tab.Address.ToString();
    }

    private void OnChromeStateChanged(object? sender, BrowseChromeSnapshot snapshot)
    {
        if (_disposed) return;
        var changed = new List<(Guid Id, string Address)>();
        foreach (var tab in snapshot.Tabs)
        {
            var address = tab.Address.ToString();
            if (_observedAddresses.TryGetValue(tab.Id, out var previous) &&
                !string.Equals(previous, address, StringComparison.OrdinalIgnoreCase))
                changed.Add((tab.Id, address));
            _observedAddresses[tab.Id] = address;
        }
        var live = snapshot.Tabs.Select(tab => tab.Id).ToHashSet();
        foreach (var removed in _observedAddresses.Keys.Where(id => !live.Contains(id)).ToArray())
            _observedAddresses.Remove(removed);
        if (!_source.IsStarted || changed.Count == 0) return;
        foreach (var (id, address) in changed)
            _ = InvalidateTabAsync(id, address);
    }

    private async Task InvalidateTabAsync(Guid tabId, string address)
    {
        try
        {
            await _source.InvalidateTabAsync(tabId, $"Navigation moved the tab to {address}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            SetStatus("Couldn't mark the navigated browser target stale: " + exception.Message);
        }
    }

    private async Task<IReadOnlyList<HavenContextTargetInput>> BuildTargetsAsync(CancellationToken token)
    {
        var snapshot = _chrome.State;
        var targets = new List<HavenContextTargetInput>();
        var selected = snapshot.SelectedTab;
        if (!selected.IsHome)
        {
            var title = TitleOf(selected);
            var source = await ReadTabSourceAsync(selected, title, token).ConfigureAwait(false);
            targets.Add(new HavenContextTargetInput("tab", selected.Id.ToString("N"), title, null,
                "tab:" + selected.Id.ToString("N") + ":captured", source));
            if (selected.GroupId is { } groupId || !string.IsNullOrWhiteSpace(selected.GroupName))
            {
                var groupName = GroupNameOf(snapshot, selected);
                var groupTargetId = selected.GroupId is { } id
                    ? "group-" + id.ToString("N")
                    : "group-" + StableToken(groupName);
                var count = selected.GroupId is { } gid
                    ? snapshot.Tabs.Count(tab => tab.GroupId == gid)
                    : snapshot.Tabs.Count(tab => string.Equals(tab.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
                targets.Add(new HavenContextTargetInput("group", groupTargetId, groupName, null,
                    "group:" + groupTargetId + ":captured",
                    $"Captured group '{groupName}' containing {count} open tab(s)."));
            }
        }
        targets.Add(new HavenContextTargetInput("workspace", "browse-workspace", "Browse workspace", null,
            "workspace:browse-workspace:captured",
            $"Captured Browse workspace with {snapshot.Tabs.Count} open tab(s) and {snapshot.Downloads.Items.Count} completed download(s)."));
        if (snapshot.Downloads.Items.OrderByDescending(item => item.CompletedAt).FirstOrDefault() is { } artifact)
            targets.Add(new HavenContextTargetInput("artifact", artifact.Id.ToString("N"), artifact.FileName, null,
                ArtifactRevision(artifact), ArtifactSource(artifact)));
        return targets;
    }

    private IReadOnlyList<HavenBrowserContextCandidate> BuildCandidates()
    {
        var snapshot = _chrome.State;
        var candidates = new List<HavenBrowserContextCandidate>();
        foreach (var tab in snapshot.Tabs.Where(tab => !tab.IsHome))
            candidates.Add(new HavenBrowserContextCandidate("tab", tab.Id.ToString("N"), TitleOf(tab)));
        foreach (var group in snapshot.Groups)
            candidates.Add(new HavenBrowserContextCandidate("group", "group-" + group.Id.ToString("N"), group.Name));
        candidates.Add(new HavenBrowserContextCandidate("workspace", "browse-workspace", "Browse workspace"));
        foreach (var download in snapshot.Downloads.Items.OrderByDescending(item => item.CompletedAt).Take(5))
            candidates.Add(new HavenBrowserContextCandidate("artifact", download.Id.ToString("N"), download.FileName));
        return candidates;
    }

    private async Task<(string Revision, string Source)> CaptureFreshTargetAsync(HavenBrowserContextCandidate candidate,
        CancellationToken token)
    {
        var snapshot = _chrome.State;
        switch (candidate.Kind)
        {
            case "tab":
            {
                var tab = snapshot.Tabs.FirstOrDefault(item => string.Equals(item.Id.ToString("N"), candidate.ItemId,
                    StringComparison.Ordinal));
                if (tab is null) return ("tab:" + candidate.ItemId + ":fresh", "Captured tab '" + candidate.Title + "'.");
                var title = TitleOf(tab);
                var source = tab.Id == snapshot.SelectedTabId && !tab.IsHome
                    ? await ReadTabSourceAsync(tab, title, token).ConfigureAwait(false)
                    : $"Captured tab '{title}' at {tab.Address}.";
                return ("tab:" + candidate.ItemId + ":fresh", source);
            }
            case "group":
            {
                var group = snapshot.Groups.FirstOrDefault(item => "group-" + item.Id.ToString("N") == candidate.ItemId);
                var name = group?.Name ?? candidate.Title;
                var count = group is null ? 0 : snapshot.Tabs.Count(tab => tab.GroupId == group.Id);
                return ("group:" + candidate.ItemId + ":fresh",
                    $"Captured fresh group '{name}' containing {count} open tab(s).");
            }
            case "workspace":
                return ("workspace:browse-workspace:fresh",
                    $"Captured fresh Browse workspace with {snapshot.Tabs.Count} open tab(s) and {snapshot.Downloads.Items.Count} completed download(s).");
            case "artifact":
            {
                var download = snapshot.Downloads.Items.FirstOrDefault(item => string.Equals(item.Id.ToString("N"),
                    candidate.ItemId, StringComparison.Ordinal));
                return download is not null
                    ? (ArtifactRevision(download), ArtifactSource(download))
                    : ("artifact:" + candidate.ItemId + ":fresh", "Captured artifact '" + candidate.Title + "'.");
            }
            default:
                throw new InvalidOperationException("The selected browser context target kind is not supported.");
        }
    }

    private async Task<string> ReadTabSourceAsync(BrowseTabSnapshot tab, string title, CancellationToken token)
    {
        var text = string.Empty;
        try { text = await _chrome.ReadTabTextAsync(tab.Id, token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException) { }
        if (string.IsNullOrWhiteSpace(text))
            return $"Page '{title}' at {tab.Address}.";
        text = text.Trim();
        return text.Length <= 4000 ? text : text[..4000] + "…";
    }

    private async Task SendAsync(string instruction, CancellationToken token)
    {
        if (_ollama is null)
            throw new InvalidOperationException("Local models are unavailable in this host, so the instruction was retained.");
        if (_service is null)
            throw new InvalidOperationException("The Haven contextual agent is unavailable, so the instruction was retained.");
        var models = await _ollama.GetModelsAsync(token).ConfigureAwait(false);
        var model = models.FirstOrDefault(item => _preferences is not null &&
                item.Name.Equals(_preferences.DefaultModel, StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault();
        if (model is null)
            throw new InvalidOperationException("Install or select a local model before sending; the draft was retained.");
        var context = new StringBuilder();
        foreach (var pill in _source.Pills)
        {
            var details = await _service.TryOpenTargetDetailsAsync(_source.ContextId, pill.PillId, token).ConfigureAwait(false);
            if (details is null) continue;
            context.AppendLine($"[{details.Kind}:{details.ItemId}] {details.Title}");
            if (!string.IsNullOrWhiteSpace(details.CapturedSource))
                context.AppendLine(details.CapturedSource);
        }
        _status = "Sending the instruction with the attached browser context...";
        NotifyChanged();
        var response = await _ollama.CompleteAsync(new OllamaChatRequest(
            model.Name,
            [new OllamaMessage("user", $"Instruction: {instruction}\n\nExplicit browser context:\n{context}")],
            _preferences?.DefaultEffort ?? EffortLevel.Medium,
            "You are the Haven/browser contextual agent. Use only the supplied explicit browser context, report uncertainty honestly and do not claim actions that were not performed."),
            token).ConfigureAwait(false);
        _status = string.IsNullOrWhiteSpace(response) ? "The contextual agent finished without a final explanation." : response;
        NotifyChanged();
    }

    private static string TitleOf(BrowseTabSnapshot tab) =>
        string.IsNullOrWhiteSpace(tab.Title) ? "Current tab" : tab.Title;

    private static string GroupNameOf(BrowseChromeSnapshot snapshot, BrowseTabSnapshot tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.GroupName)) return tab.GroupName.Trim();
        var group = tab.GroupId is { } id ? snapshot.Groups.FirstOrDefault(item => item.Id == id) : null;
        return string.IsNullOrWhiteSpace(group?.Name) ? "Group" : group.Name;
    }

    private static string StableToken(string value)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant())));
        return digest[..8].ToLowerInvariant();
    }

    private static string ArtifactRevision(BrowserDownloadRecord download)
    {
        if (!string.IsNullOrWhiteSpace(download.Sha256))
            return "sha256:" + download.Sha256[..Math.Min(12, download.Sha256.Length)];
        return "artifact:" + download.Id.ToString("N");
    }

    private static string ArtifactSource(BrowserDownloadRecord download)
    {
        var origin = Uri.TryCreate(download.Address, UriKind.Absolute, out var address) && !string.IsNullOrWhiteSpace(address.Host)
            ? address.Host : download.Address;
        return $"Captured downloaded artifact '{download.FileName}' from {origin} ({FormatSize(download.SizeBytes)}).";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024):0.#} MB";
        return $"{bytes / (1024d * 1024 * 1024):0.#} GB";
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _chrome.StateChanged -= OnChromeStateChanged;
        if (_source is not null) _source.Changed = null;
        await _view.DisposeAsync().ConfigureAwait(false);
    }
}
