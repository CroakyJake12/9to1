using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Core;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views.Pages.StudioProject;

public sealed partial class StudioProjectPage : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiSceneReadiness
{
    private readonly CuiSceneHost _host = new();
    private readonly bool _canReturn, _canOpenChat;
    private string _tab = "Summary", _section = "Changes", _search = "";
    private int _limit = 50;
    private bool _busy;

    public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "Project", "Project available."));
    }

    private async void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        try
        {
            using var stream = typeof(StudioProjectPage).Assembly.GetManifestResourceStream("Haven.Desktop.Project.cui")
                ?? throw new InvalidDataException("Missing project scene.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "Project.cui");
            var ready = await _host.ShowAsync(new("studio.project", "Project", "Studio", document, this, this, this), CancellationToken.None);
            if (ready.State == CuiSceneAvailabilityState.Ready) await DispatchAsync("Refresh", null);
        }
        catch (Exception) { Status = "The project could not be opened. Reopen it from Projects."; }
    }

    public Task CloseAsync() => _host.CloseOriginalAsync();

    private sealed record Entry(string Id, string Title, string Action, object Source) : ICuiBindingContext
    {
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Id" => Id, "Title" => Title, "Action" => Action,
                "CanStage" => Source is ProjectSourceControlChange { HasWorkingTreeChange: true } or ProjectSourceControlChange { IsUntracked: true },
                "CanUnstage" => Source is ProjectSourceControlChange { IsStaged: true },
                _ => null
            };
            return value is not null;
        }
    }

    private IEnumerable<WorkspaceFileItemViewModel> FilteredFiles() => Files.Where(f =>
        f.RelativePath.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private Entry[] Entries() => _tab switch
    {
        "Files" => FilteredFiles().Take(_limit).Select(f => new Entry(f.RelativePath, f.RelativePath, "Open file", f)).ToArray(),
        "Chats" => ProjectConversations.Select(c => new Entry(c.Id.ToString(), c.Title, "Open chat", c)).ToArray(),
        "Git" when _section == "Branches" => SourceControl?.Branches.Where(b => !b.IsCurrent)
            .Select(b => new Entry(b.Name, b.Name, "Switch branch", b)).ToArray() ?? [],
        "Git" when _section == "Stashes" => SourceControl?.Stashes
            .Select(s => new Entry(s.Reference, $"{s.Reference} · {s.Message}", "Apply stash", s)).ToArray() ?? [],
        _ => []
    };

    private Entry[] Changes() => SourceControl?.Changes.Select(c =>
        new Entry(c.Path, $"{c.Path} · {c.Summary}", "", c)).ToArray() ?? [];

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "ProjectName" => ProjectName, "ProjectContext" => ProjectContext, "Status" => Status,
            "ProjectNameDraft" => ProjectNameDraft, "ProjectContextDraft" => ProjectContextDraft,
            "ConfigureStatus" => ConfigureStatus, "Settings" => IsInConfigureMode, "Overview" => !IsInConfigureMode,
            "CanDraft" => _draftWithDulche is not null && ProjectConversations.Count > 0,
            "HasRoot" => HasRoot, "CanReturn" => _canReturn, "CanChat" => _canOpenChat,
            "Summary" or "Files" or "Chats" or "Git" => path == _tab,
            "Changes" or "Branches" or "Stashes" or "History" => path == _section,
            "Search" => _search, "Items" => Entries(), "ChangesList" => Changes(),
            "HasMore" => _tab == "Files" && FilteredFiles().Skip(_limit).Any(),
            "Empty" => _tab == "Files" ? "No matching files." : "No project chats yet.",
            "IsEmpty" => (_tab is "Files" or "Chats") && Entries().Length == 0,
            "Details" => $"{Branch} · {WorkState}\nLast commit · {LastCommit}\nLast build · {LastBuild}\n{RecommendedAction}\n{Files.Count} indexed files · {ProjectConversations.Count} chats",
            "RiskDetails" => _risk is null ? "" : $"{RiskSummary}\n{RiskDetails}",
            "HasError" => !string.IsNullOrWhiteSpace(_state?.MostRecentError),
            "StashMessage" => StashMessage, "CanStash" => SourceControl?.Changes.Count > 0,
            "Repository" => SourceControl?.IsRepository == true,
            "GitDetail" => SourceControl is { } git ? $"{git.CurrentBranch} · {git.Message}" : "Source control is unavailable.",
            "HistoryText" => string.Join("\n", SourceControl?.History.Select(c => $"{c.ShortSha} · {c.Subject} · {c.Author}") ?? []),
            "Diff" => $"{SourceControl?.WorkingDiff}\n{SourceControl?.StagedDiff}",
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy) return false;
        var text = value as string ?? "";
        switch (path)
        {
            case "ProjectNameDraft": ProjectNameDraft = text; break;
            case "ProjectContextDraft": ProjectContextDraft = text; break;
            case "StashMessage": StashMessage = text; break;
            case "Search":
                if (_search == text) return true;
                _search = text;
                _limit = 50;
                RaisePropertyChanged("");
                break;
            default: return false;
        }
        return true;
    }

    public bool? IsActionAvailable(string command) => !_busy && (command != "Save" || SaveProjectSettingsCommand.CanExecute(null));

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (IsActionAvailable(command) != true) return;
        _busy = true;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (command)
            {
                case "Back": await BackToProjectsCommand.ExecuteAsync(); break;
                case "Summary": case "Files": case "Chats": _tab = command; break;
                case "Changes": case "Branches": case "Stashes": case "History": _section = command; break;
                case "More": _limit += 50; break;
                case "Settings": SwitchToConfigureCommand.Execute(null); break;
                case "Cancel": CancelProjectSettingsCommand.Execute(null); break;
                case "Save": await SaveProjectSettingsCommand.ExecuteAsync(); break;
                case "Generate": await GenerateProjectContextCommand.ExecuteAsync(); break;
                case "Discuss": await _startChat("Help me draft project context for review. Ask me for any missing details."); break;
                case "NewChat": await StartChatCommand.ExecuteAsync(); break;
                case "Editor": await OpenEditorCommand.ExecuteAsync(); break;
                case "Terminal": await OpenTerminalCommand.ExecuteAsync(); break;
                case "Server": await StartServerCommand.ExecuteAsync(); break;
                case "Build": await BuildCommand.ExecuteAsync(); break;
                case "Test": await TestCommand.ExecuteAsync(); break;
                case "Risk": await ForecastRiskCommand.ExecuteAsync(); break;
                case "Review": await _startChat($">Debug Help me review the latest project error safely.\n{LatestError}"); break;
                case "Refresh":
                    await RefreshCommand.ExecuteAsync();
                    if (_tab == "Git") await RefreshSourceControlCommand.ExecuteAsync();
                    break;
                case "Git":
                    _tab = "Git";
                    await RefreshSourceControlCommand.ExecuteAsync();
                    break;
                case "Stash": await CreateSourceControlStashCommand.ExecuteAsync(); break;
                case "OpenItem" when parameter is Entry entry && Entries().Contains(entry):
                    switch (entry.Source)
                    {
                        case WorkspaceFileItemViewModel file: await OpenFileCommand.ExecuteAsync(file); break;
                        case Conversation chat: await OpenConversationCommand.ExecuteAsync(chat); break;
                        case ProjectGitBranch branch: await CheckoutSourceControlBranchCommand.ExecuteAsync(branch); break;
                        case ProjectGitStash stash: await ApplySourceControlStashCommand.ExecuteAsync(stash); break;
                    }
                    break;
                case "Stage" or "Unstage" when parameter is Entry { Source: ProjectSourceControlChange change } row && Changes().Contains(row):
                    if (command == "Stage") await StageSourceControlCommand.ExecuteAsync(change);
                    else await UnstageSourceControlCommand.ExecuteAsync(change);
                    break;
            }
        }
        catch (OperationCanceledException) { Status = "Cancelled. Refresh to check the latest project state."; }
        catch (Exception) { Status = "Couldn’t finish the project action. Check access and try again."; }
        finally
        {
            _busy = false;
            RaisePropertyChanged("");
        }
    }
}
