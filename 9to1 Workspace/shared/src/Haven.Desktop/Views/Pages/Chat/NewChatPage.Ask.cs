using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using System.Text.Json;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private readonly List<ChatAppReference> _appReferences = [];

    internal async Task ReceiveAskAsync(Guid conversationId, string prompt, IReadOnlyList<ChatAppReference> references,
        IReadOnlyList<string> files, IReadOnlyList<CapabilityDefinition> capabilities, Func<bool> current,
        CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        bool SameDraft() => !_disposed && !_originalWork.IsRetiring && current() && !token.IsCancellationRequested &&
            _conversation.Id == conversationId && !IsSending && _composerInput.Text == prompt;
        if (!SameDraft()) return;

        // Resolve against this fresh chat's admitted catalogue. A reference is
        // only a relevance signal. The execution owner checks every effect.
        foreach (var selected in capabilities)
        {
            var capability = _availableCapabilities.FirstOrDefault(item => item.Id == selected.Id &&
                item.Key == selected.Key && item.ProviderId == selected.ProviderId &&
                item.ImplementationKey == selected.ImplementationKey && item.OwnerAppKey == selected.OwnerAppKey &&
                item.IsEnabled && item.IsAttachable &&
                item.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired);
            if (capability is null || capability.OwnerAppKey != CapabilityRegistryCatalog.GeneralOwner &&
                !_availableApps.Any(app => app.IsEnabled && app.Key.Equals(capability.OwnerAppKey, StringComparison.OrdinalIgnoreCase)))
            {
                SetProjectionStatus("One reference is no longer available. Review your question before sending.");
                return;
            }
            AttachCapability(capability);
        }
        _appReferences.AddRange(references);
        RefreshAttachmentStatus();
        if (files.Count > 0)
        {
            if (_messageAttachments is null)
            {
                SetProjectionStatus("File attachments are unavailable. Your question is saved.");
                return;
            }
            SetProjectionStatus("Attaching files…");
            await AddFilesAsync(files);
            if (!SameDraft()) return;
            if (files.Any(path => !_attachmentSourcePaths.Values.Contains(path, StringComparer.Ordinal)))
            {
                SetProjectionStatus("Some files could not be attached. Review the draft before sending.");
                return;
            }
        }
        if (!SameDraft()) return;
        FocusComposer();
        if (!CanUseSelectedModel)
        {
            SetProjectionStatus("Your question is saved. Choose a model to send it.");
            return;
        }
        await SubmitOriginalInstructionAsync(prompt);
    }

#if !ANDROID
    // Keep an explicitly requested live interaction in the draft when Ask opens
    // a new tab over the requested document. Never send a different text-only
    // request or silently include document data in a cloud review.
    private string? WorkInteractionNotice(ModelDescriptor model)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_appReferences.Count == 0 || !_taskAttachments.Capabilities.Any(item => item.Key == "blitz-surface")) return null;
        if (IsTemporary || _conversation.Mode != HavenMode.Chat || _dual is { IsActive: true } || _activeAgent != null)
            return "Use a regular single-model Chat for live document help, or remove Blitz.";
        if (_scene.ComposerSource.ConversationActions?.Current?.ApprovalPolicy?.Level == ConversationApprovalLevel.BlockAllActions)
            return "Actions are blocked in this chat. Remove Blitz to send a document question.";
        if (EffectiveChatActionMode != ChatActionMode.AllowAllActions)
            return "Blitz needs the full tool set. Review Permissions or remove Blitz to send a document question.";
        if (model.ProviderIdentity is not { IsLocal: true } || !model.Supports(ToolCapability.Tools))
            return "Choose a local model with tool support for this interaction. Remove Blitz to ask a document question instead.";
        if (_pendingAttachmentIds.Count > 0 || _persistedAttachments.Count > 0 || _attachedImages.Count > 0 || _attachedContext.Count > 0 ||
            _taskAttachments.Capabilities.Any(item => item.Key != "blitz-surface"))
            return "Keep only Blitz and the Work tabs you want to use. Send other attachments and tools in a separate message.";
        var surfaces = Haven.Desktop.Services.BlitzWorkReference.Capture(_appReferences);
        if (surfaces.Length != _appReferences.Count)
            return "Choose an open Work document for Blitz. Reattach it if the tab changed.";
        var host = Avalonia.Controls.TopLevel.GetTopLevel(this);
        return host != null && surfaces.Any(item => item.View() is { } view && Avalonia.Controls.TopLevel.GetTopLevel(view) == host)
            ? null : "Show the attached document beside Chat in a split tab, then send your draft.";
    }
#endif

    private async Task<ReviewedDocumentTurn?> ReviewDocumentAsync(ModelDescriptor model, string question,
        IReadOnlyList<string> sections, OriginalResponseRegeneration? retry)
    {
        var profile = ProfileContexts;
        if (profile is null || model.ProviderIdentity is not { IsLocal: false } ||
            _conversation.Mode != HavenMode.Chat || _dual is { IsActive: true } ||
            (retry is null ? _attachedImages.Count > 0 : retry.Images is { Count: > 0 }))
        {
            SetProjectionStatus("Choose one connected text model for this document. Remove images before sharing text.");
            return null;
        }
        var target = CaptureOriginalConversationTarget();
        var revision = Volatile.Read(ref _originalComposerRevision);
        var selection = _modelSelectionRevision;
        var references = _appReferences.ToArray();
        var ids = _pendingAttachmentIds.Order().ToArray();
        var token = RequireChatOriginal().Token;
        bool Current() => !_disposed && !_originalWork.IsRetiring && !_safetyLocked &&
            target == CaptureOriginalConversationTarget() && ReferenceEquals(profile, ProfileContexts) &&
            selection == _modelSelectionRevision && _selectedModel?.ProviderIdentity == model.ProviderIdentity &&
            (retry is not null || revision == Volatile.Read(ref _originalComposerRevision) &&
             _composerInput.Text.Trim() == question && ids.SequenceEqual(_pendingAttachmentIds.Order()) &&
             sections.SequenceEqual(_attachedContext.Values)) && references.SequenceEqual(_appReferences);

        try
        {
            var recipient = await AwaitChatOriginalAsync(profile.DocumentRecipientAsync(model, token));
            if (!Current()) return null;
            var files = sections.ToArray();
            var quoted = JsonSerializer.Serialize(new
            {
                documents = references.Select(item => new { name = item.Title, text = item.Excerpt }),
                extractedText = files
            });
            var names = references.Select(entry => entry.Title)
                .Concat(retry is null ? _persistedAttachments.Select(item => item.OriginalName) : [])
                .Select(name => Path.GetFileName(name).ReplaceLineEndings(" ")).ToArray();
            var source = names.Length == 0 ? "Attached text" : string.Join(", ", names.Take(2));
            if (source.Length > 96) source = source[..95] + "…";
            if (names.Length > 2) source += $" and {names.Length - 2} more";
            var count = sections.Sum(value => (long)value.Length) + references.Sum(item => (long)item.Excerpt.Length);
            var host = new Uri(recipient.Endpoint).Authority;
            var summary = $"{source} ({count:N0} characters) will be sent with your question and chat history to " +
                $"{model.Label} at {host}. This approval covers one reply without tools.";
            var answer = Dispatcher.UIThread.InvokeAsync<Task<bool>>(() =>
                Current() ? _scene.ComposerView.Bindings.ReviewDocumentAsync(summary, token) : Task.FromResult(false));
            if (!await AwaitChatOriginalAsync(answer.GetTask().Unwrap())) return null;
            async Task Validate(CancellationToken ct)
            {
                foreach (var reference in references) await reference.Revalidate(ct).ConfigureAwait(false);
                if (await profile.DocumentRecipientAsync(model, ct).ConfigureAwait(false) != recipient)
                    throw new UnauthorizedAccessException("The selected cloud connection changed.");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || _originalWork.IsRetiring || _safetyLocked || selection != _modelSelectionRevision ||
                        target != CaptureOriginalConversationTarget() || !ReferenceEquals(profile, ProfileContexts) ||
                        _selectedModel?.ProviderIdentity != model.ProviderIdentity || !references.SequenceEqual(_appReferences))
                        throw new UnauthorizedAccessException("The document or selected model changed.");
                }).GetTask().ConfigureAwait(false);
            }
            await AwaitChatOriginalAsync(Validate(token));
            if (!Current())
            {
                SetProjectionStatus("The draft changed. Review it before sharing.");
                return null;
            }
            return new(target.ConversationId, question, quoted, recipient.Provider, recipient.Model,
                profile.ProfileId, recipient.Endpoint, recipient.Revision, Validate);
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            RetainHandledOriginalChatCause(error);
            if (target == CaptureOriginalConversationTarget())
                SetProjectionStatus("Couldn’t confirm this document and cloud connection. Check Local Only, the selected model and the attached document.");
            return null;
        }
    }

    private GenerationOptions WithAppReferences(GenerationOptions options, ReviewedDocumentTurn? document = null)
    {
        if (document is not null) return document.Bind(options);
        // Keep the admitted provider and model for the whole request,
        // including any tool turns. Additional Space and attachment rules
        // can only narrow this choice.
        if (_appReferences.Count == 0) return options with
        {
            RequestedRoutingConstraints = (options.RequestedRoutingConstraints ?? new()) with { AllowFallback = false }
        };
        if (options.RequireOriginalPrivateContext && options.OriginalPrivateContext is null)
            throw new UnauthorizedAccessException("The original private context is unavailable.");
        var guard = new ChatAppReferenceGuard(_appReferences, options.OriginalPrivateContext);
        return options with
        {
            RequestedRoutingConstraints = new ModelRequestRoutingConstraints(AllowCloud: false, AllowFallback: false)
            {
                AllowMesh = guard.RequestsBlitz(options.InlineInput) ? false : options.RequestedRoutingConstraints?.AllowMesh
            },
            OriginalPrivateContext = guard,
            RequireOriginalPrivateContext = true
        };
    }
}
