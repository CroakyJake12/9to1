using System.Text.Json;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Apps.Dev.Autonomous;
using NineToOne.Cui.AI;
using Proposal = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan.Proposal;
using Target = Haven.Desktop.Services.DeveloperWorkforceSession.Target;

namespace Haven.Desktop.Views.Pages.Write;

public sealed partial class WritePage
{
    // The review shows the complete editable payload. Only this passage
    // travels with an edit, never a document path, citations or another tab.
    private const string PassageAssignment =
        "Edit only the supplied passage as requested. Return a JSON object with just one string field named replacement. " +
        "Return the entire revised passage, without a code fence, or an empty object if no edit is appropriate.";

    private Target? CapturePassage()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!DocumentAssistantAvailable || _route.SharedInkEditor is not { } editor || !IsEffectivelyVisible ||
            editor.Mode == WriteEditingMode.View && _documentBridge?.Team.Active == true) return null;
        var id = editor.Document.Id;
        var caret = editor.DocumentCaret;
        var anchor = editor.DocumentAnchor;
        var revision = $"{id:N}:{_editGeneration}:{editor.Mode}:{anchor?.BlockId:N}:{anchor?.Offset}:{caret.BlockId:N}:{caret.Offset}";
        var text = _shareSelection ? editor.SelectedDocumentText : string.Empty;
        if (text.Length > 12000 || string.IsNullOrWhiteSpace(text) || DeveloperWorkforceRedaction.ContainsSecret(text))
            text = string.Empty;
        return new(id, id.ToString("N"), revision, text.Length == 0 ? null : $"Selected passage · {text.Length} characters",
            text.Length == 0 ? null : text);
    }

    private string PassageLabel()
    {
        var text = _route.SelectedText;
        if (!_shareSelection) return "Ask AI";
        if (string.IsNullOrWhiteSpace(text)) return "Ask AI";
        if (text.Length > 12000) return "Write · Selection too long";
        if (DeveloperWorkforceRedaction.ContainsSecret(text)) return "Write · Selection withheld";
        return "Ask AI";
    }

    private sealed class PassageContext(WritePage page, ICuiSceneReadiness readiness) : IAppAiContext, IAppAiActions
    {
        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken token) =>
            new(AppAiActionResult.Rejected("Text changes go to Review in Write.", "read-only"));

        public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken token)
        {
            return await Dispatcher.UIThread.InvokeAsync<Task<AppAiContextSnapshot>>(async () =>
            {
                if ((await readiness.CheckAsync(token)).State != CuiSceneAvailabilityState.Ready)
                    throw new UnauthorizedAccessException();
                token.ThrowIfCancellationRequested();
                var target = page.CapturePassage() ?? throw new UnauthorizedAccessException();
                // Workforce owns its explicit share switch and reviewed payload.
                var selection = page._documentBridge?.Team.Active == true || target.Text is null
                    ? null : new AppAiSelection("text", target.EditablePath, JsonSerializer.SerializeToElement(target.Text));
                return new("write", "write-document-editor", target.Project, page.PassageLabel(), selection,
                    new Dictionary<string, JsonElement>(), AppAiDataSensitivity.UserContent, DateTimeOffset.UtcNow,
                    target.Revision, [], "ReadOnly");
            }, DispatcherPriority.Normal, token).GetTask().Unwrap();
        }
    }

    private static Proposal? ReadPassageProposal(Target expected, string answer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected.Text is null || answer.Length > 3600) return null;
        try
        {
            using var data = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 3 });
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("replacement", out var value) || value.ValueKind != JsonValueKind.String ||
                value.GetString() is not { Length: > 0 } replacement || replacement == expected.Text ||
                string.IsNullOrWhiteSpace(replacement) || DeveloperWorkforceRedaction.ContainsSecret(replacement) ||
                replacement.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
            replacement = replacement.ReplaceLineEndings("\n");
            return new(replacement, $"Original\n{expected.Text}\n\nSuggested revision\n{replacement}");
        }
        catch (JsonException) { return null; }
    }

    private Task<(bool Changed, string Message)> StagePassageAsync(Target expected, Proposal proposal, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        if (expected != CapturePassage() || expected.Text == null || _route.SharedInkEditor is not { } editor ||
            editor.Mode == WriteEditingMode.View || editor.DocumentAnchor is not { } anchor ||
            editor.SelectedDocumentText != expected.Text)
            return Task.FromResult((false, "Select the original text in Edit or Suggest, then review again."));

        var caret = editor.DocumentCaret;
        _route.SetEditMode(WriteEditMode.Suggest);
        if (!editor.ProposeDocumentRangeText(anchor, caret, proposal.Text, "Write assistant"))
            return Task.FromResult((false, "The proposal could not be anchored. The draft is unchanged."));
        _documentAi?.Minimise();
        _route.OpenReview("Suggestions");
        _route.SetStatus("Accept or dismiss the suggestion in Review.");
        return Task.FromResult((true, "Suggestion added to Review."));
    }
}
