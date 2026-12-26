using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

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
        if (references.Count > 0 && _selectedModel?.ProviderIdentity is not { IsLocal: true })
        {
            SetProjectionStatus("Choose a verified local model for the attached tab, or remove the reference.");
            return;
        }
        await SubmitOriginalInstructionAsync(prompt);
    }

    private GenerationOptions WithAppReferences(GenerationOptions options)
    {
        // Keep the admitted provider and model for the whole request,
        // including any tool turns. Additional Space and attachment rules
        // can only narrow this choice.
        if (_appReferences.Count == 0) return options with
        {
            RequestedRoutingConstraints = (options.RequestedRoutingConstraints ?? new()) with { AllowFallback = false }
        };
        if (options.RequireOriginalPrivateContext && options.OriginalPrivateContext is null)
            throw new UnauthorizedAccessException("The original private context is unavailable.");
        return options with
        {
            RequestedRoutingConstraints = new ModelRequestRoutingConstraints(AllowCloud: false, AllowFallback: false),
            OriginalPrivateContext = new ChatAppReferenceGuard(_appReferences, options.OriginalPrivateContext),
            RequireOriginalPrivateContext = true
        };
    }
}
