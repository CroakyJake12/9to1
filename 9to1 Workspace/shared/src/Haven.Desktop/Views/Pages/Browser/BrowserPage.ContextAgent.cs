using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Browser;

public sealed partial class BrowserPage
{
    private V10HavenBrowserContextService? _havenContextService;
    private BrowserNativeControlResolver _nativeControls = null!;
    private BrowserContextualAgentSource? _contextSource;
    private ChatComposerCuiView? _contextComposerView;
    private bool _isContextAgentOpen;
    private string _contextAgentStatus = "Open the Haven contextual agent to attach this page as explicit browser context.";

    public bool IsContextAgentOpen { get => _isContextAgentOpen; private set => SetProperty(ref _isContextAgentOpen, value); }
    public string ContextAgentStatus { get => _contextAgentStatus; private set => SetProperty(ref _contextAgentStatus, value); }
    public AsyncRelayCommand ToggleContextAgentCommand { get; private set; } = null!;

    private void InitializeContextAgent()
    {
        _contextSource = new BrowserContextualAgentSource(_havenContextService,
            BuildHavenContextCandidates, CaptureHavenContextTargetAsync,
            (instruction, _) => SendContextAgentAsync(instruction));
        _contextComposerView = new ChatComposerCuiView(_contextSource, "browser.contextual-agent");
        _contextSource.Changed = () => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _contextComposerView?.RefreshSurface();
            RefreshContextAgentSummary();
        });
        _nativeControls.Register(_havenScene.ContextAgentHost, _contextComposerView);
        ToggleContextAgentCommand = new AsyncRelayCommand(ToggleContextAgentAsync);
    }

    private void DisposeContextAgent()
    {
        if (_contextSource is not null) _contextSource.Changed = null;
        if (_contextComposerView is not null && _havenScene is not null)
        {
            try { _nativeControls.Unregister(_havenScene.ContextAgentHost, _contextComposerView); }
            catch (InvalidOperationException) { /* host already retired with the scene */ }
            _contextComposerView.Dispose();
        }
    }

    private async Task ToggleContextAgentAsync()
    {
        if (IsContextAgentOpen)
        {
            TogglePanel(nameof(IsContextAgentOpen));
            return;
        }
        if (_contextSource is null || _contextComposerView is null)
        {
            ContextAgentStatus = "The Haven contextual agent is unavailable in this host.";
            return;
        }
        if (!_contextSource.IsStarted)
        {
            ContextAgentStatus = "Starting the Haven contextual agent...";
            var instruction = string.IsNullOrWhiteSpace(AssistantInput)
                ? "Ask about this page."
                : AssistantInput.Trim();
            var targets = await BuildHavenContextTargetsAsync(CancellationToken.None).ConfigureAwait(false);
            var error = await _contextSource.StartAsync(instruction, targets).ConfigureAwait(false);
            if (error is not null)
            {
                ContextAgentStatus = error;
                return;
            }
        }
        try { await _contextComposerView.InitializeAsync().ConfigureAwait(false); }
        catch (Exception exception)
        {
            ContextAgentStatus = "Couldn't initialize the shared composer: " + exception.Message;
            return;
        }
        TogglePanel(nameof(IsContextAgentOpen));
        RefreshContextAgentSummary();
    }

    private void RefreshContextAgentSummary()
    {
        if (_contextSource is null) return;
        var pills = _contextSource.Pills;
        if (!_contextSource.HasContext)
        {
            if (!string.IsNullOrWhiteSpace(_contextSource.UnavailableMessage))
                ContextAgentStatus = _contextSource.UnavailableMessage!;
            return;
        }
        var summary = pills.Count == 0
            ? "No browser context targets remain; the draft instruction is retained."
            : pills.Count == 1
                ? "1 browser context target attached: " + pills[0].Title + "."
                : $"{pills.Count} browser context targets attached: " +
                    string.Join(", ", pills.Select(pill => pill.Title)) + ".";
        ContextAgentStatus = summary + " Type the instruction in the shared composer.";
    }

    private async Task SendContextAgentAsync(string instruction)
    {
        ContextAgentStatus = "Sending the instruction with the attached browser context...";
        await AskAssistantAsync(instruction).ConfigureAwait(false);
        ContextAgentStatus = string.IsNullOrWhiteSpace(AssistantOutput)
            ? "The contextual agent finished without a final explanation."
            : AssistantOutput;
    }

    private async Task<IReadOnlyList<HavenContextTargetInput>> BuildHavenContextTargetsAsync(CancellationToken token)
    {
        var targets = new List<HavenContextTargetInput>();
        if (SelectedTab is { } tab)
        {
            var title = string.IsNullOrWhiteSpace(tab.DisplayTitle) ? "Current tab" : tab.DisplayTitle;
            var source = await CaptureVisibleTextAsync(title, tab.Address, token).ConfigureAwait(false);
            targets.Add(new HavenContextTargetInput("tab", tab.Id.ToString("N"), title, null,
                "tab:" + tab.Id.ToString("N") + ":captured", source));
            if (!string.IsNullOrWhiteSpace(tab.Group))
            {
                var group = tab.Group.Trim();
                targets.Add(new HavenContextTargetInput("group", GroupTargetId(group), group, null,
                    "group:" + GroupTargetId(group) + ":captured",
                    $"Captured group '{group}' containing {Tabs.Count(item => string.Equals(item.Group, group, StringComparison.OrdinalIgnoreCase))} open tab(s)."));
            }
        }
        targets.Add(new HavenContextTargetInput("workspace", "browse-workspace", "Browse workspace", null,
            "workspace:browse-workspace:captured",
            $"Captured Browse workspace with {Tabs.Count} open tab(s) and {Downloads.Count} completed download(s)."));
        if (Downloads.OrderByDescending(item => item.CompletedAt).FirstOrDefault() is { } artifact)
            targets.Add(new HavenContextTargetInput("artifact", artifact.Id.ToString("N"), artifact.FileName, null,
                ArtifactRevision(artifact), ArtifactSource(artifact)));
        return targets;
    }

    internal IReadOnlyList<HavenBrowserContextCandidate> BuildHavenContextCandidates()
    {
        var candidates = new List<HavenBrowserContextCandidate>();
        foreach (var tab in Tabs)
            candidates.Add(new HavenBrowserContextCandidate("tab", tab.Id.ToString("N"),
                string.IsNullOrWhiteSpace(tab.DisplayTitle) ? "Untitled tab" : tab.DisplayTitle));
        foreach (var group in TabGroups)
            candidates.Add(new HavenBrowserContextCandidate("group", GroupTargetId(group), group));
        candidates.Add(new HavenBrowserContextCandidate("workspace", "browse-workspace", "Browse workspace"));
        foreach (var download in Downloads.OrderByDescending(item => item.CompletedAt).Take(5))
            candidates.Add(new HavenBrowserContextCandidate("artifact", download.Id.ToString("N"), download.FileName));
        return candidates;
    }

    private async Task<(string Revision, string Source)> CaptureHavenContextTargetAsync(
        HavenBrowserContextCandidate candidate, CancellationToken token)
    {
        switch (candidate.Kind)
        {
            case "tab":
            {
                var tab = Tabs.FirstOrDefault(item => string.Equals(item.Id.ToString("N"), candidate.ItemId,
                    StringComparison.Ordinal));
                var title = tab is not null && !string.IsNullOrWhiteSpace(tab.DisplayTitle)
                    ? tab.DisplayTitle : candidate.Title;
                var address = tab?.Address ?? string.Empty;
                var source = tab is not null && SelectedTab?.Id == tab.Id
                    ? await CaptureVisibleTextAsync(title, address, token).ConfigureAwait(false)
                    : $"Captured tab '{title}' at {address}.";
                return ("tab:" + candidate.ItemId + ":fresh", source);
            }
            case "group":
            {
                var group = candidate.Title;
                var count = Tabs.Count(item => string.Equals(GroupTargetId(item.Group.Trim()), candidate.ItemId,
                    StringComparison.Ordinal));
                return ("group:" + candidate.ItemId + ":fresh",
                    $"Captured fresh group '{group}' containing {count} open tab(s).");
            }
            case "workspace":
                return ("workspace:browse-workspace:fresh",
                    $"Captured fresh Browse workspace with {Tabs.Count} open tab(s) and {Downloads.Count} completed download(s).");
            case "artifact":
            {
                var download = Downloads.FirstOrDefault(item => string.Equals(item.Id.ToString("N"), candidate.ItemId,
                    StringComparison.Ordinal));
                return download is not null
                    ? (ArtifactRevision(download), ArtifactSource(download))
                    : ("artifact:" + candidate.ItemId + ":fresh", "Captured artifact '" + candidate.Title + "'.");
            }
            default:
                throw new InvalidOperationException("The selected browser context target kind is not supported.");
        }
    }

    private async Task<string> CaptureVisibleTextAsync(string title, string address, CancellationToken token)
    {
        var text = string.Empty;
        try { text = await _browser.ExtractVisibleTextAsync(token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException) { }
        if (string.IsNullOrWhiteSpace(text))
            return $"Page '{title}' at {address}.";
        text = text.Trim();
        return text.Length <= 4000 ? text : text[..4000] + "…";
    }

    private static string GroupTargetId(string group)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(group.Trim().ToLowerInvariant())));
        return "group-" + digest[..8].ToLowerInvariant();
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
        return $"Captured downloaded artifact '{download.FileName}' from {origin} ({FormatDownloadSize(download.SizeBytes)}).";
    }
}
