#if !ANDROID
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.NativeUI;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private ChatComposerCuiView? _setupBar;
    private SetupComposer? _setupSource;
    private CancellationTokenSource? _suggestion;
    private long _routeRead;

    private sealed class SetupComposer(NativeAssistantsDesktopPage owner, AssistantsCuiBindings bindings) : IChatComposerSource
    {
        private AssistantConfigurationDraft? _draft;
        private string _prompt = "";
        internal void ObserveForm()
        {
            var next = bindings.ShowingConfiguration ? bindings.Draft : null;
            if (ReferenceEquals(_draft, next)) return;
            _draft = next;
            _prompt = "";
            owner._suggestion?.Cancel();
            owner._setupBar?.RefreshSurface();
        }
        public object? ActionIdentity => _draft;
        public string Draft
        {
            get => _prompt;
            set { if (!IsSafetyLocked) _prompt = value; }
        }
        public string Placeholder => IsSending ? "Drafting instructions…" : "Ask AI to help write instructions";
        public bool IsSending => owner._suggestion != null;
        public bool IsSafetyLocked => owner._work.IsRetiring || owner._window.IsCancellationRequested ||
            _draft == null || !bindings.ShowingConfiguration || !ReferenceEquals(bindings.Draft, _draft);
        public bool CanSend => !IsSafetyLocked && !IsSending && !string.IsNullOrWhiteSpace(_prompt);
        public bool HasAdd => false;
        public bool HasSettings => false;
        public bool HasFormatting => false;
        public bool HasQueueAction => false;
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips => [];
        public ValueTask Send() => !CanSend || _draft == null ? ValueTask.CompletedTask :
            new(owner.PrepareSetupProposalAsync(bindings, _draft, _prompt.Trim()));
        public ValueTask Stop()
        {
            owner._suggestion?.Cancel();
            return ValueTask.CompletedTask;
        }
        public ValueTask Add() => ValueTask.CompletedTask;
        public ValueTask OpenSettings() => ValueTask.CompletedTask;
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => ValueTask.CompletedTask;
        public ValueTask SetResponseMode(string mode) => ValueTask.CompletedTask;
        public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
        public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
        public ValueTask FormatSelection(string command) => ValueTask.CompletedTask;
        public ValueTask InsertEmoji(string emoji) => ValueTask.CompletedTask;
        public ValueTask CancelEdit() => ValueTask.CompletedTask;
    }

    private async Task MountSetupBarAsync(DesktopOriginalWorkLifetime.Original original,
        AssistantsNativeCuiSurface surface, CancellationToken token)
    {
        if (_provider.GetService<HomeModelSelectionSource>() is null || _provider.GetService<IProviderModelClient>() is null) return;
        var bar = Acquire(original, () =>
        {
            var source = _setupSource = new SetupComposer(this, surface.Bindings);
            _setupBar = ChatComposerCuiView.CreateDeferred(source);
            surface.BindSetupComposer(_setupBar);
            surface.Bindings.ComposerChanged += source.ObserveForm;
            return _setupBar;
        });
        await original.AwaitAsync(Acquire(original, () => bar.InitializeAsync(token)));
    }

    private Task PrepareSetupProposalAsync(AssistantsCuiBindings bindings, AssistantConfigurationDraft draft, string input) =>
        _work.RunAsync(async original =>
        {
            if (_suggestion != null || !bindings.BeginSuggestion(draft)) return;
            using var call = CancellationTokenSource.CreateLinkedTokenSource(original.Token, _window.Token);
            _suggestion = call;
            _setupBar?.RefreshSurface();
            var token = call.Token;
            var version = draft.Revision;
            string? result = null;
            var message = "";
            try
            {
                var config = draft.Configuration;
                if (input.Length is < 1 or > 1500 || config.Name.Length > 180 ||
                    config.Description.Length > 1600 || config.Instructions.Length > 12000)
                { message = "Shorten the request or instructions to use the setup helper."; return; }
                await RequireReadyAsync(original, token);
                var selection = _provider.GetRequiredService<HomeModelSelectionSource>();
                var model = _provider.GetRequiredService<IProviderModelClient>();
                var before = await original.AwaitAsync(Acquire(original, () => selection.ResolveAsync(
                    Interlocked.Increment(ref _routeRead), token)));
                if (before?.Actor?.ProfileId != _den.Actor.ProfileId || before is not { LocalityKnown: true, IsLocal: true,
                    ProviderId: "dulche-local" or "llama-cpp", ModelId.Length: > 0 } ||
                    model is not IOriginalPrivateContextModelClient)
                { message = "Choose a local model in the toolbar first. Setup text stays on this device."; return; }
                if (!ReferenceEquals(bindings.Draft, draft) || !bindings.ShowingConfiguration || version != draft.Revision)
                    return;
                // Only the three visible identity fields and the typed request.
                // No tools, caller history, connected content, or permission changes.
                var payload = JsonSerializer.Serialize(new { request = input, assistantName = config.Name,
                    description = config.Description, currentInstructions = config.Instructions });
                var request = new OllamaChatRequest(before.ProviderId + ":" + before.ModelId,
                    [new OllamaMessage("user", payload)], EffortLevel.Low,
                    "Write instructions addressed to the assistant as you. The assistantName field names the assistant. Follow the request carefully, retaining useful preferences. " +
                    "Return only the new instructions in ordinary text, without a preamble, claims of access, or tool calls.",
                    Options: new GenerationOptions(0.25, 8192, 0)
                    {
                        RequestedContextConstraints = new(AllowPersistentMemoryRead: false),
                        RequestedRoutingConstraints = new(false, false) { AllowMesh = false },
                        RequireOriginalPrivateContext = true,
                        OriginalPrivateContext = new SetupGuard(selection, before)
                    })
                {
                    ReasoningId = before.SelectedReasoningId,
                    ReasoningTargetProviderId = before.ProviderId,
                    ReasoningTargetModelName = before.ModelId
                };
                var response = await original.AwaitAsync(Acquire(original, () => SuggestAsync(model, request, token)));
                token.ThrowIfCancellationRequested();
                await RequireReadyAsync(original, token);
                if (!await original.AwaitAsync(Acquire(original, () => selection.CanPublishResultAsync(before, token))))
                { message = "The model choice changed. Ask again to use the current model."; return; }
                if (response.Length is < 1 or > 12000)
                { message = "The model didn’t return usable instructions. Try a shorter request."; return; }
                result = response;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { message = "Stopped."; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { message = "The local model couldn’t prepare instructions. Your draft is unchanged."; }
            finally
            {
                if (ReferenceEquals(_suggestion, call)) _suggestion = null;
                if (!_work.IsRetiring && !_window.IsCancellationRequested && _surface is { IsRetiring: false })
                {
                    if (result != null && ReferenceEquals(bindings.Draft, draft) && draft.Revision == version &&
                        _setupSource is { } source && source.Draft.Trim() == input)
                        source.Draft = "";
                    bindings.EndSuggestion(draft, result, message);
                    _setupBar?.RefreshSurface();
                }
            }
        });

    private sealed class SetupGuard(HomeModelSelectionSource selection, HavenModelProjectionSnapshot original) :
        IOriginalPrivateContextDispatchGuard
    {
        public async Task ValidateAsync(bool actualProviderIsLocal, CancellationToken token)
        {
            if (!actualProviderIsLocal || !await selection.CanPublishResultAsync(original, token).ConfigureAwait(false))
                throw new UnauthorizedAccessException("The assistant setup model changed.");
        }
    }

    private static async Task<string> SuggestAsync(IProviderModelClient models, OllamaChatRequest request, CancellationToken token)
    {
        var text = new StringBuilder();
        await foreach (var delta in models.StreamChatAsync(request, token).ConfigureAwait(false))
        {
            if (delta.StartsWith("\0T:", StringComparison.Ordinal)) continue;
            if (text.Length + delta.Length > 12000) return "";
            text.Append(delta);
        }
        return text.ToString().Trim();
    }
}
#endif
