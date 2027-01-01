using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;
using Haven.Infrastructure.Games;
using static Haven.Desktop.Tests.GamesNativeProjectTaskInput;

namespace Haven.Desktop.Tests;

/// <summary>Authoring evidence only. UE6 runtime qualification is a separate operation.</summary>
internal static class GamesNativeProjectTaskEditValidation
{
    internal sealed record Context(GamesWorkspacePage Page, Window Window, GamesNativeProjectTaskInput Input,
        string ProjectRoot, string ProjectId, string SourceName, string ExpectedSource,
        IReadOnlyDictionary<string, string> OriginalFileHashes,
        Func<CancellationToken, Task<(GamesWorkspacePage Page, Window Window)>> ReopenAsync,
        CancellationToken Token);

    internal sealed record Receipt(bool ExactSourceChange, bool NativePageReopen, bool RuntimeVerified,
        string SourceSha256, string ProjectId);

    internal static async Task<Receipt> RunAsync(Context context)
    {
        Dispatcher.UIThread.VerifyAccess();
        GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        var token = context.Token;
        var expected = HashText(context.ExpectedSource);
        Require(context.OriginalFileHashes[context.SourceName] != expected,
            "The saved source must differ from its original reviewed bytes.");
        async Task CheckProjectAsync()
        {
            GamesProjectPaths.DemandUnlinkedPath(Path.Combine(context.ProjectRoot, context.SourceName));
            GamesNativeProjectTaskEditProbe.DemandFixtureAfterDecision(context.ProjectRoot, context.OriginalFileHashes,
                context.SourceName, context.ExpectedSource, requireChanged: true);
            var project = await new GamesCanonicalProjectStore().OpenProjectAsync(context.ProjectRoot, token);
            Require(project.Id == context.ProjectId, "The reviewed project identity changed.");
        }
        await CheckProjectAsync();
        await SettleAsync(context.Window, token);
        var (page, window) = await context.ReopenAsync(token);
        Require(!ReferenceEquals(page, context.Page) && !ReferenceEquals(window, context.Window),
            "A new Games session is required to check the saved project.");
        await SettleAsync(window, token);
        await context.Input.VerifyWindowAsync(window, token);
        var editor = page.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "games-source");
        Require(editor.IsEffectivelyVisible && editor.Text == context.ExpectedSource && !page.HasDirtySource,
            "The new Games session did not display the exact reviewed source.");
        await context.Input.CaptureAsync(window, "edit-reopened", token);
        await CheckProjectAsync();
        return new(true, true, false, expected, context.ProjectId);
    }
}
