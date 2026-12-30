#if !ANDROID
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Canvas;
using static Haven.Application.PlatformToolRuntime;

namespace Haven.Desktop.Services;

/// <summary>Blitz InAppSurface sessions are bound to a visible 9to1 control and branch.
/// No desktop capture, synthesised mouse events, audio or document changes are implied.</summary>
internal sealed class BlitzLiveEngine(DulcheRitzProvider ritz) : IPlatformToolProvider, IDisposable
{
    private sealed record Session(Guid Conversation, Guid Branch, Control Surface, string Name);
    private Session? _current;
    private CuiSceneHost? _annotation;
    private AdornerLayer? _layer;
    private long _sequence;
    public string Domain => "blitz-surface";
    public IReadOnlyList<PlatformToolDescriptor> Tools { get; } =
    [
        new(Def("blitz_start_session", "Open a visible in-app surface for this turn. The goal may begin with surface:chat or surface:canvas.",
            new() { ["goal"] = Str("Short goal for the current surface.") }, "goal"), true, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_status", "Check the selected 9to1 surface and current dimensions.", new()), false, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_action", "Observe or annotate the current in-app surface.",
            new() { ["action"] = Str("observe or annotate_surface"), ["target"] = Str("Current surface name"),
                ["value"] = Str("Annotation text") }, "action"), true, RestrictedModelCapability.ComputerUse),
        new(Def("annotate_surface", "Show temporary feedback on the active surface. Does not edit the user's document.",
            new() { ["text"] = Str("Short feedback to display.") }, "text"), true, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_invoke_ritz", "Run an approved Ritz command while keeping the current Blitz session open.",
            new() { ["command"] = Str("Device command to review."), ["session_id"] = Str("Optional Ritz session.") },
            "command"), true, RestrictedModelCapability.RunCommands),
        new(Def("blitz_stop_session", "Close this surface session and clear its annotation.", new()), true, RestrictedModelCapability.ComputerUse)
    ];

    public async Task<WorkspaceToolResult> ExecuteAsync(OllamaToolCall call, PlatformToolInvocation context, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        if (call.Name == "blitz_invoke_ritz")
        {
            await Dispatcher.UIThread.InvokeAsync(() => DemandLive(context), DispatcherPriority.Normal, token);
            if (!context.Register.Contains("ritz_exec"))
                throw new UnauthorizedAccessException("Ritz is unavailable in this turn.");
            // The caller admitted these exact arguments as a Ritz command. The model
            // must also have Computer Use, and the same branch must still be visible.
            return await ritz.ExecuteAsync(call with { Name = "ritz_exec" }, context, token).ConfigureAwait(false);
        }
        var operation = await Dispatcher.UIThread.InvokeAsync(() => ExecuteHereAsync(call, context, start, token),
            DispatcherPriority.Normal, token);
        return await operation.ConfigureAwait(false);
    }

    private async Task<WorkspaceToolResult> ExecuteHereAsync(OllamaToolCall call, PlatformToolInvocation context,
        long start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (call.Name == "blitz_start_session")
        {
            var goal = RequiredTextArg(call, "goal").Trim();
            var canvas = goal.StartsWith("surface:canvas", StringComparison.OrdinalIgnoreCase);
            if (!canvas && (goal.StartsWith("vm:", StringComparison.OrdinalIgnoreCase) ||
                goal.StartsWith("surface:", StringComparison.OrdinalIgnoreCase) && !goal.StartsWith("surface:chat", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Choose the visible Chat or Canvas surface.");
            var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?
                .Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? throw new InvalidOperationException("No active 9to1 window.");
            var candidates = window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible &&
                (canvas ? c is CanvasNativeViewport : MatchesChat(c, context.ConversationId, context.BranchId))).Take(2).ToArray();
            if (candidates.Length != 1)
                throw new InvalidOperationException("Show exactly one matching Chat or Canvas surface to start Blitz.");
            var target = candidates[0];
            if (_current is { } prior && !StillVisible(prior)) Retire();
            if (_current is not null && (_current.Branch != context.BranchId || _current.Conversation != context.ConversationId))
                throw new InvalidOperationException("Another conversation owns the visible surface.");
            Retire();
            _current = new(context.ConversationId, context.BranchId, target, canvas ? "canvas" : "chat");
            target.DetachedFromVisualTree += OnDetached;
        }
        if (call.Name == "blitz_status" && _current is null) return Ok(call.Name, "Blitz idle", "No active session.", start);
        var current = DemandLive(context);
        if (call.Name == "blitz_stop_session")
        {
            Retire();
            return Ok(call.Name, "Blitz session closed", "The annotation was cleared.", start);
        }
        var action = call.Name == "blitz_action" ? RequiredTextArg(call, "action") :
            call.Name == "annotate_surface" ? call.Name : "observe";
        if (action == "annotate_surface")
        {
            var text = RequiredTextArg(call, call.Name == "blitz_action" ? "value" : "text");
            if (text.Length > 320) throw new ArgumentException("Keep feedback to 320 characters.");
            var layer = AdornerLayer.GetAdornerLayer(current.Surface) ?? throw new InvalidOperationException("No annotation layer.");
            ClearAnnotation();
            var note = new Note(SensitiveTextRedactor.Redact(text, 320));
            var host = new CuiSceneHost { IsHitTestVisible = false };
            var scene = new CuiNativeScene("blitz.feedback", "Blitz", "Chat", new CuiRichParser().Parse(
                Feedback, "BlitzFeedback.cui"), note, note, ChatSpacePage.ImmediateReadinessInstance);
            try
            {
                var state = await host.ShowAsync(scene, token);
                token.ThrowIfCancellationRequested();
                if (state.State != CuiSceneAvailabilityState.Ready || !ReferenceEquals(DemandLive(context), current))
                    throw new InvalidOperationException("The surface is no longer available.");
                AdornerLayer.SetAdornedElement(host, current.Surface);
                layer.Children.Add(host);
                _layer = layer;
                _annotation = host;
            }
            catch { host.Dispose(); throw; }
        }
        else if (action != "observe") throw new ArgumentException("Choose observe or annotate_surface.");
        return Ok(call.Name, action == "observe" ? "Visible surface" : "Feedback displayed",
            JsonSerializer.Serialize(new { target = "InAppSurface", surface = current.Name, active = true,
                current.Surface.Bounds.Width, current.Surface.Bounds.Height, annotationVisible = _annotation is not null,
                sequence = ++_sequence }), start);
    }

    private static bool MatchesChat(Control surface, Guid conversation, Guid branch) => surface switch
    {
        NewChatPage page => page.DisplaysToolBranch(conversation, branch),
        ChatSpacePage team => team.DisplaysToolBranch(conversation, branch),
        _ => false
    };

    private static bool StillVisible(Session session) => session.Surface.IsAttachedToVisualTree() &&
        session.Surface.IsEffectivelyVisible && TopLevel.GetTopLevel(session.Surface) is Window { IsVisible: true, IsActive: true } &&
        (session.Name == "canvas" ? session.Surface is CanvasNativeViewport :
            MatchesChat(session.Surface, session.Conversation, session.Branch));

    private Session DemandLive(PlatformToolInvocation context)
    {
        if (_current is { } prior && !StillVisible(prior)) Retire();
        if (_current is not { } session || session.Branch != context.BranchId || session.Conversation != context.ConversationId)
            throw new InvalidOperationException("Start Blitz on the visible surface of this branch first.");
        return session;
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Retire();

    private void ClearAnnotation()
    {
        if (_annotation is null) return;
        _layer?.Children.Remove(_annotation);
        AdornerLayer.SetAdornedElement(_annotation, null);
        _annotation.Dispose();
        _annotation = null;
        _layer = null;
    }

    private void Retire()
    {
        if (_current is { } session) session.Surface.DetachedFromVisualTree -= OnDetached;
        ClearAnnotation();
        _current = null;
    }

    public void Dispose()
    {
        if (Dispatcher.UIThread.CheckAccess()) Retire();
        else Dispatcher.UIThread.Post(Retire);
    }

    private sealed class Note(string text) : ICuiBindingContext, ICuiActionDispatcher
    {
        public bool TryGetValue(string path, out object? value)
        {
            value = path == "Feedback" ? text : null;
            return value is not null;
        }

        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new InvalidOperationException("The annotation is read-only."));
    }

    private const string Feedback = """
        <Cui id="blitz.feedback" version="1">
          <Page id="blitz-feedback-root" AccessibleName="Blitz feedback">
            <Container Type="Vertical Stack" Background="{Resource CuiPanelBrush}" Padding="14" Margin="16 56 16 16"
                       CornerRadius="12" HorizontalAlignment="Right" VerticalAlignment="Top" MaxWidth="360" CellGap="4">
              <Text Text="Blitz" FontWeight="650" />
              <Text Text="{Binding Feedback}" TextWrapping="Wrap" />
            </Container>
          </Page>
        </Cui>
        """;
}
#endif
