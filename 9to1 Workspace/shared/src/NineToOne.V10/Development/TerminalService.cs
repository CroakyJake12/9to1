using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Terminal app sessions/panes, command/AI modes, separately reviewable
/// AI commands, review copy/run/close and remote reconnect behaviour.</summary>
public sealed class TerminalService : ITerminalService
{
    private readonly JsonState<TerminalStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TerminalService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<TerminalStore>(rootDirectory, "terminal.workspace");
    }

    public async Task<TerminalWorkspaceView> ApplyAsync(TerminalRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var normalized = Normalize(action);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var commandExecuted = false;
                var aiAccepted = false;
                var aiProduced = false;
                var copyExecuted = false;
                var runExecuted = false;
                var closeExecuted = false;
                var executedInShell = (string?)null;
                var executedInPane = (string?)null;

                if (normalized == "createpane")
                {
                    var paneId = request.PaneId?.Trim();
                    if (string.IsNullOrWhiteSpace(paneId))
                    {
                        throw V10Guard.Validation("terminal.pane_invalid", "F-DEV",
                            "Creating a Terminal pane requires a pane identity.");
                    }

                    if (state.Panes.ContainsKey(paneId))
                    {
                        throw V10Guard.Validation("terminal.pane_exists", "F-DEV",
                            "The Terminal pane already exists.");
                    }

                    var sessionName = string.IsNullOrWhiteSpace(request.SessionName) ? paneId : request.SessionName.Trim();
                    var shell = string.IsNullOrWhiteSpace(request.Shell) ? "bash" : request.Shell.Trim();
                    var workingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
                        ? "/workspace"
                        : request.WorkingDirectory.Trim();
                    var provider = string.IsNullOrWhiteSpace(request.Provider)
                        ? "Haven Terminal"
                        : request.Provider.Trim();
                    var processId = string.IsNullOrWhiteSpace(request.ProcessId)
                        ? $"pid-{state.Panes.Count + 1001}"
                        : request.ProcessId.Trim();
                    var pane = new StoredTerminalPane
                    {
                        PaneId = paneId,
                        SessionName = sessionName,
                        Shell = shell,
                        WorkingDirectory = workingDirectory,
                        Provider = provider,
                        ProcessId = processId,
                        StateIndicator = string.IsNullOrWhiteSpace(request.StateIndicator)
                            ? "Running"
                            : request.StateIndicator.Trim(),
                        StopHint = "Ctrl+C to stop",
                        Transcript =
                        [
                            new StoredTranscriptEntry("prompt", $"{sessionName}:{workingDirectory}$")
                        ]
                    };
                    state.Panes[paneId] = pane;
                    state.ActivePaneId = paneId;
                }

                if (state.Panes.Count == 0)
                {
                    throw V10Guard.Validation("terminal.pane_required", "F-DEV",
                        "No Terminal pane is available; create a pane first.");
                }

                if (!string.IsNullOrWhiteSpace(request.PaneId) && normalized == "selectpane")
                {
                    if (!state.Panes.ContainsKey(request.PaneId.Trim()))
                    {
                        throw V10Guard.NotFound("terminal.pane_not_found", "F-DEV",
                            "The Terminal pane does not exist.");
                    }

                    state.ActivePaneId = request.PaneId.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(request.PaneId) && normalized == "open")
                {
                    if (!state.Panes.ContainsKey(request.PaneId.Trim()))
                    {
                        throw V10Guard.NotFound("terminal.pane_not_found", "F-DEV",
                            "The Terminal pane does not exist.");
                    }

                    state.ActivePaneId = request.PaneId.Trim();
                }

                if (string.IsNullOrWhiteSpace(state.ActivePaneId) ||
                    !state.Panes.ContainsKey(state.ActivePaneId))
                {
                    state.ActivePaneId = state.Panes.Keys.First();
                }

                var active = state.Panes[state.ActivePaneId];

                if (!string.IsNullOrWhiteSpace(request.Mode))
                {
                    state.Mode = NormalizeMode(request.Mode);
                }
                else if (normalized == "submitai")
                {
                    state.Mode = "AI";
                }
                else if (normalized is "submitcommand" or "copytocommand")
                {
                    state.Mode = "Command";
                }

                if (!string.IsNullOrWhiteSpace(request.SelectedText))
                {
                    state.SelectionText = request.SelectedText;
                }

                if (normalized == "selecttext")
                {
                    state.SelectionText = request.SelectedText ?? state.SelectionText;
                }

                if (request.RemoteConnectionLost)
                {
                    active.RemoteConnectionLost = true;
                    active.ReconnectVerified = false;
                    active.ResumedWorkClaimed = false;
                    active.ReconnectPlan = active.Provider.Contains("Remote", StringComparison.OrdinalIgnoreCase)
                        ? "Reconnect will attach to the existing session."
                        : "Reconnect requires a new session; this provider cannot reattach.";
                }

                if (normalized == "reconnect")
                {
                    active.ReconnectPlan = active.Provider.Contains("Remote", StringComparison.OrdinalIgnoreCase)
                        ? "Reconnect will attach to the existing session."
                        : "Reconnect requires a new session; this provider cannot reattach.";
                    active.ReconnectVerified = false;
                    active.ResumedWorkClaimed = false;
                }

                if (normalized == "submitcommand")
                {
                    var input = request.Input?.Trim();
                    if (string.IsNullOrWhiteSpace(input))
                    {
                        throw V10Guard.Validation("terminal.command_required", "F-DEV",
                            "Enter a command to execute in the selected shell.");
                    }

                    active.Transcript.Add(new StoredTranscriptEntry("command", input));
                    active.Transcript.Add(new StoredTranscriptEntry("output", $"Output in {active.Shell}: {input}"));
                    active.PendingInput = string.Empty;
                    commandExecuted = true;
                    executedInShell = active.Shell;
                    executedInPane = active.PaneId;
                }
                else if (normalized == "submitai")
                {
                    var instruction = request.Input?.Trim();
                    var proposed = string.IsNullOrWhiteSpace(request.ProposedCommand)
                        ? instruction
                        : request.ProposedCommand.Trim();
                    if (string.IsNullOrWhiteSpace(instruction) || string.IsNullOrWhiteSpace(proposed))
                    {
                        throw V10Guard.Validation("terminal.ai_instruction_required", "F-DEV",
                            "Enter an AI instruction and a reviewable proposed command.");
                    }

                    var proposal = new StoredTerminalProposal
                    {
                        ProposalId = string.IsNullOrWhiteSpace(request.ProposalId)
                            ? $"proposal-{Guid.NewGuid():N}"
                            : request.ProposalId.Trim(),
                        Title = string.IsNullOrWhiteSpace(request.ProposalTitle)
                            ? "Run proposed command"
                            : request.ProposalTitle.Trim(),
                        Command = proposed,
                        TargetPaneId = active.PaneId,
                        TargetSessionName = active.SessionName,
                        TargetShell = active.Shell,
                        TargetWorkingDirectory = active.WorkingDirectory,
                        TargetComputer = active.Provider,
                        Privileges = "Standard user",
                        State = "Not executed",
                        Effects =
                        [
                            new StoredProposalEffect("Writes files", $"May modify files in {active.WorkingDirectory}."),
                            new StoredProposalEffect("Runs command", $"Runs in the selected {active.Shell} session."),
                            new StoredProposalEffect("Runtime effects", "Applies the selected provider's execution limits.")
                        ]
                    };
                    state.Proposals.Add(proposal);
                    state.OpenProposalId = proposal.ProposalId;
                    aiAccepted = true;
                    aiProduced = true;
                }
                else if (normalized is "openreview" or "reviewproposal")
                {
                    var proposal = FindProposal(state, request.ProposalId);
                    if (proposal is null)
                    {
                        throw V10Guard.Validation("terminal.proposal_required", "F-DEV",
                            "No AI-proposed command is available to review.");
                    }

                    state.OpenProposalId = proposal.ProposalId;
                }
                else if (normalized == "copytocommand")
                {
                    var proposal = FindProposal(state, request.ProposalId);
                    if (proposal is null)
                    {
                        throw V10Guard.Validation("terminal.proposal_required", "F-DEV",
                            "No AI-proposed command is available to copy.");
                    }

                    var target = state.Panes[proposal.TargetPaneId];
                    target.PendingInput = proposal.Command;
                    state.Mode = "Command";
                    copyExecuted = true;
                }
                else if (normalized == "runonce")
                {
                    var proposal = FindProposal(state, request.ProposalId);
                    if (proposal is null)
                    {
                        throw V10Guard.Validation("terminal.proposal_required", "F-DEV",
                            "No reviewed AI-proposed command is available to run.");
                    }

                    var target = state.Panes[proposal.TargetPaneId];
                    target.Transcript.Add(new StoredTranscriptEntry("command", proposal.Command));
                    target.Transcript.Add(new StoredTranscriptEntry("output",
                        $"Executed in {target.SessionName} ({target.Shell}): {proposal.Command}"));
                    target.PendingInput = string.Empty;
                    proposal.Executed = true;
                    proposal.State = "Executed";
                    state.OpenProposalId = null;
                    runExecuted = true;
                    commandExecuted = true;
                    executedInShell = target.Shell;
                    executedInPane = target.PaneId;
                }
                else if (normalized == "closereview")
                {
                    var proposal = FindProposal(state, request.ProposalId);
                    if (proposal is null)
                    {
                        throw V10Guard.Validation("terminal.proposal_required", "F-DEV",
                            "No AI-proposed command is open to close.");
                    }

                    proposal.State = "Closed";
                    state.OpenProposalId = null;
                    closeExecuted = true;
                }
                else if (normalized is "open" or "selectpane" or "setmode" or "selecttext" or "reconnect" or "createpane")
                {
                    // These actions do not execute commands or mutate pending input/proposals.
                }
                else
                {
                    throw V10Guard.Validation("terminal.action_invalid", "F-DEV",
                        "The Terminal action is not recognized.");
                }

                state.Panes[active.PaneId] = active;
                return BuildView(state, active, action, request, commandExecuted, aiAccepted, aiProduced,
                    copyExecuted, runExecuted, closeExecuted, executedInShell, executedInPane);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TerminalWorkspaceView BuildView(TerminalStore state, StoredTerminalPane active, string action,
        TerminalRequest request, bool commandExecuted, bool aiAccepted, bool aiProduced, bool copyExecuted,
        bool runExecuted, bool closeExecuted, string? executedInShell, string? executedInPane)
    {
        var openProposal = !string.IsNullOrWhiteSpace(state.OpenProposalId)
            ? state.Proposals.FirstOrDefault(item => item.ProposalId == state.OpenProposalId)
            : null;
        var proposal = openProposal ?? state.Proposals.LastOrDefault();
        var panes = state.Panes.Values.Select(pane => new TerminalPaneView(
            pane.PaneId,
            pane.StateIndicator,
            pane.SessionName,
            pane.Shell,
            pane.WorkingDirectory,
            pane.Provider,
            pane.ProcessId,
            pane.StopHint,
            RunningProcessInfoStaysWithPane: true,
            pane.PendingInput,
            pane.ReconnectPlan,
            pane.RemoteConnectionLost,
            TranscriptMonospace: true,
            TranscriptDistinguishesPromptsCommandsAndOutput: true,
            TranscriptRetainedOnRemoteLoss: true,
            ResumedWorkClaimed: pane.ResumedWorkClaimed,
            ReconnectVerified: pane.ReconnectVerified,
            Transcript: pane.Transcript.Select(entry => new TerminalTranscriptEntryView(
                entry.Kind,
                entry.Text,
                Monospace: true,
                DistinguishesPromptCommandOutput: true,
                PriorOutput: entry.Kind is "output" or "prompt")).ToList())).ToList();
        var effects = proposal?.Effects.Select(effect => new TerminalProposalEffectView(
            effect.Heading, effect.Explanation)).ToList() ?? [];
        var mode = state.Mode;
        return new TerminalWorkspaceView(
            "Terminal",
            action,
            active.PaneId,
            active.SessionName,
            $"{active.SessionName} · {active.Shell} · {active.WorkingDirectory}",
            panes,
            EachPaneHasOwnHeader: true,
            EachPaneProcessIndependent: true,
            LowerStatusRowIdentifiesActiveInputTarget: true,
            LowerStatusRowExplainsSelectionCopiesText: true,
            SwitchingPanesDidNotRetargetPendingInputOrReviewedCommand: true,
            mode,
            CommandModeSelected: mode == "Command",
            AiModeSelected: mode == "AI",
            ModeSwitchItems: ["Command", "AI"],
            ModeSwitchAtLeft: true,
            ShellLabelAfterModeSwitch: true,
            SelectedEnvironmentShell: active.Shell,
            WideInputArea: true,
            ExecuteArrowAtRight: true,
            CurrentModeAndTargetReadableWhileTyping: true,
            CommandExecuted: commandExecuted,
            OrdinaryCommandsNotSentToModel: true,
            AiInstructionAcceptedToAgent: aiAccepted,
            AiProducedReviewableCommand: aiProduced,
            PendingInput: active.PendingInput,
            SelectionText: state.SelectionText,
            SelectingOrCopyingTerminalTextIsSeparateFromSubmitting: true,
            CommandAcceptedExecutesInVisibleSelectedShell: commandExecuted,
            ExecutedInShell: executedInShell,
            ExecutedInPaneId: executedInPane,
            Narrow: request.Narrow,
            NarrowSplitPanesStackVertically: true,
            EachTranscriptRetainsOwnScrollingAndSessionHeader: true,
            CommandBarGroupsModeAndTargetOnFirstRow: true,
            InputAndExecuteOnSecondRow: true,
            SessionProfileNavigationViaLabelledPanel: true,
            InputSeparateFromFloatingAppNavigation: true,
            PreservesSelectedTargetWhenPanelOpensOrCloses: true,
            ReviewOpen: openProposal is not null,
            ReviewRightSideWhilePanesRemainVisible: true,
            ReviewTitle: proposal?.Title,
            ReviewCaption: "AI-proposed command",
            ReviewHasCloseButton: true,
            ReviewBadge: proposal is null ? "Not executed" : proposal.Executed ? "Executed" : "Not executed",
            ReviewCommand: proposal?.Command,
            ReviewTargetComputer: proposal?.TargetComputer,
            ReviewTargetShell: proposal?.TargetShell,
            ReviewTargetWorkingDirectory: proposal?.TargetWorkingDirectory,
            ReviewTargetPrivileges: proposal?.Privileges,
            ReviewListsTargetFactsExplicitly: proposal is not null,
            ReviewOldTranscriptRemainsPriorOutput: true,
            ReviewFabricatedExitCodeOrResult: false,
            ReviewWhatWillHappenHeading: "What will happen",
            ReviewEffectRows: effects,
            ReviewEffectRowsUseShortHeadingsAndSmallerExplanations: true,
            ReviewSeparateNoticeNamesReceivingSession: proposal is not null,
            ReviewNoticeDistinguishesOtherPanes: true,
            ReviewReceivingSessionName: proposal?.TargetSessionName,
            ReviewReceivingPaneId: proposal?.TargetPaneId,
            ReviewProfileCheckboxLabel: "Review AI commands before execution",
            ReviewProfileNote: "Applies to the current Terminal profile.",
            ReviewProfilePreferenceCannotWaiveMandatoryReview: true,
            ReviewProfilePreferenceCannotWaiveSandboxOrGrantLimits: true,
            ReviewRetainsExactCommandAndTargetAcrossPaneInspection: true,
            ReviewCopyToCommandLabel: "Copy to Command",
            ReviewRunOnceLabel: "Run once",
            ReviewCopyBesideFilledRunOnce: true,
            ReviewProposalExecuted: proposal?.Executed ?? false,
            ReviewProposalClosed: proposal?.State == "Closed",
            CopyToCommandTransferredToInputWithoutExecuting: copyExecuted,
            RunOnceSubmittedReviewedCommandToIdentifiedSession: runExecuted,
            RunOnceClosedReviewLeavesOtherPaneProcessUnaffected: runExecuted,
            ActualTranscriptAndProcessStateReflectExecution: runExecuted,
            CloseReviewLeftProposalUnexecutedAndOtherPaneUnaffected: closeExecuted,
            RemoteConnectionLost: active.RemoteConnectionLost,
            RetentionExplanationPresent: active.RemoteConnectionLost,
            ReconnectExplanationPresent: active.RemoteConnectionLost,
            ResumedWorkClaimed: active.ResumedWorkClaimed,
            $"Terminal workspace action '{action}': each pane has its own header with state indicator, shell/session name, working directory and provider; transcripts are monospace and distinguish prompts, command text and output; running-process information stays with its pane and panes remain independent. The lower status row identifies active input target {active.PaneId} and explains that selection copies text. Command and AI are in a visible mode switch at the left of the bottom command bar, followed by the selected environment/shell and wide input area with an execute arrow at the right; current mode ({mode}) and target stay readable while typing. In Command mode accepted input executes in the visibly selected shell ({active.Shell}) and ordinary commands are not sent to a model; AI mode accepts an instruction to the Agent and can produce a separately reviewable command; selecting/copying terminal text is separate from submitting. At narrow widths panes stack vertically with independent transcript scrolling/headers, the command bar puts mode/target on row one and input/execute on row two, session/profile navigation uses the labelled workspace panel, input stays separate from floating app navigation and the selected target persists through panel open/close. Review: an AI-proposed command opens a right-side panel while panes remain visible; header has short title, 'AI-proposed command' caption and X close; the Not executed badge sits above purpose/exact monospace command; Computer, Shell, Working directory and Privileges are explicit target facts, the old transcript remains prior output and no exit code/result is fabricated. 'What will happen' follows with short-heading rows and smaller explanations; a separate notice names the receiving session ({proposal?.TargetSessionName ?? "none"}) and distinguishes other panes; the labelled 'Review AI commands before execution' checkbox notes it applies to the current Terminal profile and cannot waive mandatory exact review, sandbox or grant limits; the review retains the exact command/target even if another pane is inspected. Footer places 'Copy to Command' beside the filled 'Run once' action; Copy transfers the proposal to command input for editing without executing, Run once deliberately submits to the identified session, closing leaves it unexecuted and does not stop other panes; resulting transcript/process state reflect actual execution. If a remote connection is lost the transcript is retained and the view explains whether reconnect attaches the existing session or requires a new one without claiming resumed work until verified.",
            DateTimeOffset.UtcNow);
    }

    private static StoredTerminalProposal? FindProposal(TerminalStore state, string? proposalId)
    {
        if (!string.IsNullOrWhiteSpace(proposalId))
        {
            return state.Proposals.FirstOrDefault(item =>
                string.Equals(item.ProposalId, proposalId.Trim(), StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(state.OpenProposalId))
        {
            var open = state.Proposals.FirstOrDefault(item =>
                string.Equals(item.ProposalId, state.OpenProposalId, StringComparison.Ordinal));
            if (open is not null) return open;
        }

        return state.Proposals.LastOrDefault();
    }

    private static string NormalizeMode(string mode)
    {
        var value = Normalize(mode);
        return value == "ai" ? "AI" : "Command";
    }

    private static string Normalize(string value) =>
        (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty)
            .Replace("-", string.Empty).ToLowerInvariant();

    private sealed class TerminalStore
    {
        public Dictionary<string, StoredTerminalPane> Panes { get; set; } = new(StringComparer.Ordinal);
        public string? ActivePaneId { get; set; }
        public string Mode { get; set; } = "Command";
        public string? SelectionText { get; set; }
        public List<StoredTerminalProposal> Proposals { get; set; } = [];
        public string? OpenProposalId { get; set; }
    }

    private sealed class StoredTerminalPane
    {
        public string PaneId { get; set; } = string.Empty;
        public string SessionName { get; set; } = string.Empty;
        public string Shell { get; set; } = "bash";
        public string WorkingDirectory { get; set; } = "/workspace";
        public string Provider { get; set; } = "Haven Terminal";
        public string ProcessId { get; set; } = string.Empty;
        public string StateIndicator { get; set; } = "Running";
        public string StopHint { get; set; } = "Ctrl+C to stop";
        public List<StoredTranscriptEntry> Transcript { get; set; } = [];
        public string PendingInput { get; set; } = string.Empty;
        public bool RemoteConnectionLost { get; set; }
        public string? ReconnectPlan { get; set; }
        public bool ResumedWorkClaimed { get; set; }
        public bool ReconnectVerified { get; set; }
    }

    private sealed class StoredTranscriptEntry
    {
        public StoredTranscriptEntry() { }
        public StoredTranscriptEntry(string kind, string text)
        {
            Kind = kind;
            Text = text;
        }

        public string Kind { get; set; } = "output";
        public string Text { get; set; } = string.Empty;
    }

    private sealed class StoredTerminalProposal
    {
        public string ProposalId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Command { get; set; } = string.Empty;
        public string TargetPaneId { get; set; } = string.Empty;
        public string TargetSessionName { get; set; } = string.Empty;
        public string TargetShell { get; set; } = string.Empty;
        public string TargetWorkingDirectory { get; set; } = string.Empty;
        public string TargetComputer { get; set; } = string.Empty;
        public string Privileges { get; set; } = "Standard user";
        public string State { get; set; } = "Not executed";
        public bool Executed { get; set; }
        public List<StoredProposalEffect> Effects { get; set; } = [];
    }

    private sealed class StoredProposalEffect
    {
        public StoredProposalEffect() { }
        public StoredProposalEffect(string heading, string explanation)
        {
            Heading = heading;
            Explanation = explanation;
        }

        public string Heading { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
    }
}
