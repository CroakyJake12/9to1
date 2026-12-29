global using HavenOS.Apps.Spaces.Chat.Presentation;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Themes;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Desktop supplies its avatar store and packaged images. Spaces owns the transcript.</summary>
internal sealed class ChatTranscriptCuiView : ConversationTranscriptView
{
    internal ChatTranscriptCuiView(Func<ChatTranscriptActionRequest, ValueTask> dispatchAction,
        CuiThemePreferenceContext? theme = null, Func<Guid, Control?>? generatedContentFactory = null)
        : base(ChatSpacePage.ImmediateReadinessInstance, dispatchAction, theme, generatedContentFactory,
            CreateImageResolver()) { }

    private static Func<string, Control, IImage?> CreateImageResolver()
    {
        var avatars = new HavenDesktopImageResolver();
        return (source, target) => source.StartsWith("avatar://", StringComparison.OrdinalIgnoreCase) &&
            avatars.TryResolve(source, out var image) ? image : HavenPackagedSvgResolver.Resolve(source, target);
    }
}
