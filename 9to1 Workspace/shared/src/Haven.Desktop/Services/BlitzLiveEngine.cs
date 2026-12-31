#if !ANDROID
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Canvas;
using Command = Haven.Desktop.Services.Freefall.Command;
using static Haven.Application.PlatformToolRuntime;

namespace Haven.Desktop.Services;

/// <summary>A lease covers one visible branch and one surface in the same active
/// window. It never grants global input, desktop capture or document authority.</summary>
internal sealed partial class BlitzLiveEngine(DulcheRitzProvider ritz) : IPlatformToolProvider, IDisposable
{
    private sealed record Session(Guid Conversation, Guid Branch, Control Owner, Control Surface, Window Window,
        string Name, BlitzPreferences Policy, CancellationTokenSource Lifetime, BlitzWorkReference? Reference, CancellationToken Turn)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public bool Paused { get; private set; }
        public string Receipt { get; set; } = "";
        public void SetPaused(bool paused)
        {
            Paused = paused;
            Target = Guid.NewGuid().ToString("N");
        }
        public string Target { get; private set; } = Guid.NewGuid().ToString("N");
        private Size _frame = Surface.Bounds.Size;
        private double? _zoom = (Surface as CanvasNativeViewport)?.ViewZoom;
        private Vector? _pan = (Surface as CanvasNativeViewport)?.ViewPan;

        public void UpdateFrame()
        {
            var canvas = Surface as CanvasNativeViewport;
            if (_frame == Surface.Bounds.Size && _zoom == canvas?.ViewZoom && _pan == canvas?.ViewPan) return;
            _frame = Surface.Bounds.Size;
            _zoom = canvas?.ViewZoom;
            _pan = canvas?.ViewPan;
            Target = Guid.NewGuid().ToString("N");
        }
    }

    private Session? _current;
    private readonly Dictionary<Window, HavenLayoutPreferences<BlitzPreferences>> _owners = [];
    private Window? ActiveOwner => _owners.Keys.SingleOrDefault(window => window.IsVisible && window.IsActive);
    private HavenLayoutPreferences<BlitzPreferences>? Settings =>
        ActiveOwner is { } window ? _owners.GetValueOrDefault(window) : null;
    private long _sequence;
    private bool _busy;
    public string Domain => "blitz-surface";

    internal void Attach(HavenLayoutPreferences<BlitzPreferences> settings, Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        Detach(window);
        _owners.Add(window, settings);
        settings.Committed += OnPolicyChanged;
        window.Closed += OnClosed;
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (sender is Window window) Detach(window);
    }

    private void Detach(Window window)
    {
        if (!_owners.Remove(window, out var settings)) return;
        settings.Committed -= OnPolicyChanged;
        window.Closed -= OnClosed;
        if (_current?.Window == window) Retire();
    }

    private void OnPolicyChanged(HavenLayoutPreferences<BlitzPreferences>.Snapshot _)
    {
        if (_current is { } session && session.Policy != _owners.GetValueOrDefault(session.Window)?.Current?.Value)
            Retire();
    }

    public IReadOnlyList<PlatformToolDescriptor> Tools { get; } =
    [
        new(Def("blitz_start_session", "Start on this Chat or a visible attached Work tab. Begin goal with surface:chat, surface:write, surface:present, surface:canvas, surface:data or surface:boards. Append #2 for the second attachment of that type.",
            new() { ["goal"] = Str("Surface and goal.") }, "goal"), true, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_status", "Observe the current surface and obtain its latest target token.", new()), false, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_action", "Send one action on the latest target. Coordinates use 0 to 1000 across each axis. Inspect maps opposite corners into the live Canvas coordinate system without reading pixels. Drag or stroke requests a permanent Canvas mark for Home review. Arrow, circle, highlight, step and answer show temporary guidance. Type only fills an empty Chat draft.",
            new() { ["action"] = Str("observe, inspect, point, arrow, circle, highlight, step, answer, annotate_surface, clear, drag, stroke, scroll, zoom, reset_view or type"),
                ["target"] = Str("Latest target token from Blitz. Required for changes."),
                ["value"] = Str("Annotation label, practice question or draft text."),
                ["step"] = Int("Number from 1 to 99 for a temporary numbered step."),
                ["hint"] = Str("Optional hint for the answer card."),
                ["answer"] = Str("Solution hidden until the user chooses to reveal it."),
                ["points"] = Str("One Canvas stroke: 2 to 48 X Y pairs separated by spaces."),
                ["x"] = Int("Horizontal position."), ["y"] = Int("Vertical position."),
                ["x2"] = Int("Line end or opposite corner X."), ["y2"] = Int("Line end or opposite corner Y."),
                ["radius"] = Int("Circle radius on a 0 to 1000 scale, relative to the mean frame dimension."),
                ["dx"] = Int("Horizontal pan in pixels."), ["dy"] = Int("Vertical pan in pixels."),
                ["factor"] = Num("Zoom multiplier 0.25 to 4.") }, "action"), true, RestrictedModelCapability.ComputerUse),
        new(Def("annotate_surface", "Show a temporary note on the current surface. Does not edit the document.",
            new() { ["text"] = Str("Short feedback to display.") }, "text"), true, RestrictedModelCapability.ComputerUse),
        new(Def("blitz_invoke_ritz", "Run an approved Ritz command while keeping the current Blitz session open.",
            new() { ["command"] = Str("Device command to review."), ["session_id"] = Str("Optional Ritz session.") },
            "command"), true, RestrictedModelCapability.RunCommands),
        new(Def("blitz_stop_session", "Close this surface session and clear its annotation.", new()), true, RestrictedModelCapability.ComputerUse)
    ];

    public async Task<WorkspaceToolResult> ExecuteAsync(OllamaToolCall call, PlatformToolInvocation context, CancellationToken token)
    {
        var operation = await Dispatcher.UIThread.InvokeAsync(() => ExecuteHereAsync(call, context, Stopwatch.GetTimestamp(), token),
            DispatcherPriority.Normal, token);
        return await operation.ConfigureAwait(false);
    }

    private async Task<WorkspaceToolResult> ExecuteHereAsync(OllamaToolCall call, PlatformToolInvocation context,
        long start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_current is { } previous && !StillVisible(previous)) Retire();
        if (call.Name == "blitz_status" && (_current is null || _current.Turn != context.InteractionLifetime))
            return Ok(call.Name, "Blitz idle", "No active session for this turn.", start);
        if (call.Name == "blitz_stop_session")
        {
            var closing = DemandLive(context);
            if (closing.Paused) DenyRestart(closing);
            Retire();
            return Ok(call.Name, "Blitz session closed", "The annotation was cleared.", start);
        }
        if (_busy) throw new InvalidOperationException("Finish the current Blitz action first.");
        _busy = true;
        try
        {
            _bannerBinding?.SetControls(_current?.Paused, false);
            Changed?.Invoke();
            if (context.InteractionLifetime.IsCancellationRequested)
                throw new UnauthorizedAccessException("The user ended Blitz for this turn.");
            var store = Settings ?? throw new InvalidOperationException("Blitz is unavailable for this profile.");
            var policy = await ReadPolicyAsync(store, token);
            if (policy.Mode == "Off")
            {
                Retire();
                throw new UnauthorizedAccessException("Blitz is off or the active profile changed.");
            }
            if (context.InteractionLifetime.IsCancellationRequested)
                throw new UnauthorizedAccessException("The user ended Blitz for this turn.");
            if (call.Name == "blitz_start_session")
            {
                await StartAsync(context, policy, RequiredTextArg(call, "goal").Trim(), token);
                try
                {
                    if (Settings != store || store.Current?.Value != policy)
                        throw new UnauthorizedAccessException("Blitz permissions changed.");
                    await ShowBannerAsync(DemandLive(context), token);
                }
                catch { Retire(); throw; }
            }

            var session = DemandLive(context);
            if (session.Paused) throw new UnauthorizedAccessException("Blitz is paused. Only the user can resume it.");
            if (policy != session.Policy) throw new UnauthorizedAccessException("Start Blitz again after changing permissions.");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, session.Lifetime.Token);
            token = linked.Token;
            using var cancel = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (_current == session) Retire();
            }));
            token.ThrowIfCancellationRequested();
            if (session.Reference is { } source)
            {
                try
                {
                    await source.RevalidateAsync(token);
                    DemandFrame(session, session.Target, token);
                }
                catch { Retire(); throw; }
            }
            session.UpdateFrame();
            if (call.Name == "blitz_invoke_ritz")
            {
                if (policy.Mode != "On" || !context.Register.Contains("ritz_exec"))
                    throw new UnauthorizedAccessException("Ritz is unavailable in this turn.");
                return await ritz.ExecuteAsync(call with { Name = "ritz_exec" }, context, token);
            }

            var action = call.Name == "blitz_start_session" ? new Command.Observe() : Command.Parse(call, session.Surface.Bounds.Size);
            var target = session.Target;
            if (call.Name == "blitz_action" && (action is not Command.Observe { Corner: null } || call.Arguments.ContainsKey("target")) &&
                TextArg(call, "target") != target)
                throw new InvalidOperationException("Observe the current target again before acting.");
            if (policy.Mode != "On" && action is not Command.Observe)
                throw new UnauthorizedAccessException("Blitz is in View Only mode.");

            var canvas = session.Surface as CanvasNativeViewport;
            var outcome = "Visible surface";
            object? region = null;
            switch (action)
            {
                case Command.Observe { Corner: Point first, Opposite: Point last }:
                    if (canvas == null) throw new InvalidOperationException("Inspect a region of the attached Canvas.");
                    if (canvas.ToDocumentPoint(first) is not Point startPoint || canvas.ToDocumentPoint(last) is not Point endPoint)
                        throw new InvalidOperationException("Choose a region inside the displayed drawing.");
                    region = new { left = startPoint.X, top = startPoint.Y, right = endPoint.X, bottom = endPoint.Y };
                    outcome = "Canvas region mapped";
                    break;
                case Command.Observe:
                    break;
                case Command.Clear:
                    ClearAnnotation();
                    outcome = "Annotation cleared";
                    break;
                case Command.PointAt point:
                    if (policy.Annotations == "Block") throw new UnauthorizedAccessException("Annotations are blocked.");
                    if (policy.Annotations == "Ask" && !await AskAsync(session, token))
                        throw new UnauthorizedAccessException("Annotation declined.");
                    if (store != Settings || await ReadPolicyAsync(store, token) != policy)
                        throw new UnauthorizedAccessException("Blitz permissions changed.");
                    if (session.Reference is { } original) await original.RevalidateAsync(token);
                    DemandFrame(session, target, token);
                    await ShowAnnotationAsync(session, target, point, token);
                    outcome = "Feedback displayed";
                    break;
                case Command.TypeText text when policy.VirtualKeyboard && session.Surface is NewChatPage page:
                    var input = page.ComposerInput;
                    if (input.Text.Length != 0 || input.InlineItems.Count != 0 || input.IsFocused)
                        throw new InvalidOperationException("Leave the empty composer unfocused to accept a draft.");
                    input.Text = text.Text;
                    if (input.Text != text.Text) throw new InvalidOperationException("The composer did not accept the draft.");
                    input.PlaceCaretAtEnd();
                    outcome = "Draft inserted for review. No message sent.";
                    break;
                case Command.Draw line when canvas is not null:
                    var editor = canvas.FindAncestorOfType<CanvasNativeCuiSurface>() ??
                        throw new InvalidOperationException("Open the saved drawing first.");
                    var samples = line.Points.Select(position => canvas.ToDocumentPoint(position) is Point point
                        ? new RnotePointerSample(point.X, point.Y, 0.5)
                        : throw new InvalidOperationException("Keep the entire stroke inside the active drawing.")).ToArray();
                    await editor.RequestBlitzStrokeAsync(canvas, samples, token);
                    session.Receipt = "Canvas stroke sent to Home for review. No save confirmed.";
                    return Ok(call.Name, "Canvas stroke requested", "Review the requested stroke in Home. No save confirmed.", start);
                case Command.Zoom zoom when canvas is not null:
                    if (!canvas.ZoomAt(zoom.Factor, zoom.Anchor)) throw new InvalidOperationException("Zoom unavailable.");
                    outcome = "Canvas zoom applied";
                    break;
                case Command.Scroll scroll when canvas is not null:
                    if (!canvas.PanBy(scroll.Delta)) throw new InvalidOperationException("Pan unavailable.");
                    outcome = "Canvas panned";
                    break;
                case Command.Reset when canvas is not null:
                    canvas.ResetView();
                    outcome = "Canvas view reset";
                    break;
                default:
                    throw new UnauthorizedAccessException("This input is unavailable on the current surface.");
            }
            session.UpdateFrame();
            if (action is not Command.Observe) session.Receipt = outcome;
            return Ok(call.Name, outcome, JsonSerializer.Serialize(new
            {
                kind = "InAppSurface", target = session.Target, surface = session.Name, active = true, mode = policy.Mode,
                attached = session.Owner is NewChatPage chat
                    ? chat.BlitzAttachments.Select(item => item.App).ToArray() : Array.Empty<string>(),
                canvasNavigation = policy.Mode == "On" && canvas is not null,
                region, observations = canvas == null ? "layout" : "layout and document coordinates",
                session.Surface.Bounds.Width, session.Surface.Bounds.Height, zoom = canvas?.ViewZoom,
                panX = canvas?.ViewPan.X, panY = canvas?.ViewPan.Y, annotationVisible = _annotation is not null,
                keyboard = policy.Mode == "On" && policy.VirtualKeyboard && session.Surface is NewChatPage,
                annotations = policy.Mode == "On" ? policy.Annotations : "Block", sequence = ++_sequence
            }), start);
        }
        finally
        {
            _busy = false;
            _bannerBinding?.SetControls(_current?.Paused, true);
            Changed?.Invoke();
        }
    }

    private async Task<BlitzPreferences> ReadPolicyAsync(HavenLayoutPreferences<BlitzPreferences> store, CancellationToken token)
    {
        try
        {
            var current = await store.ReadAsync(token);
            if (store != Settings || current.Value != store.Current?.Value)
                throw new UnauthorizedAccessException("The active profile or Blitz permissions changed.");
            return current.Value;
        }
        catch
        {
            // Failing to verify the profile withdraws the session. Declining an
            // individual annotation does not revoke unrelated surface operations.
            Retire();
            throw;
        }
    }

    private async Task StartAsync(PlatformToolInvocation context, BlitzPreferences policy, string goal, CancellationToken token)
    {
        var prefix = goal.Split(' ', 2)[0].ToLowerInvariant();
        var parts = prefix.StartsWith("surface:", StringComparison.Ordinal) ? prefix[8..].Split('#') : new[] { "chat" };
        var app = parts[0];
        var index = 1;
        if (prefix.StartsWith("vm:", StringComparison.Ordinal) || parts.Length > 2 ||
            parts.Length == 2 && (!int.TryParse(parts[1], out index) || index < 1) ||
            app == "chat" && index != 1)
            throw new InvalidOperationException("Choose Chat or an attached Work tab.");
        var window = ActiveOwner ?? throw new InvalidOperationException("No active 9to1 window.");
        Control Unique(Func<Control, bool> matches)
        {
            var candidates = window.GetVisualDescendants().OfType<Control>()
                .Where(c => c.IsEffectivelyVisible && matches(c)).Take(2).ToArray();
            return candidates.Length == 1 ? candidates[0] :
                throw new InvalidOperationException("Show one matching Chat and keep the selected document visible beside it.");
        }
        var owner = Unique(c => MatchesChat(c, context.ConversationId, context.BranchId));
        Control surface = owner;
        BlitzWorkReference? reference = null;
        if (app != "chat")
        {
            if (owner is not NewChatPage page || page.BlitzAttachments.Where(item => item.App == app)
                .ElementAtOrDefault(index - 1) is not { } attachment)
                throw new InvalidOperationException("Attach the Work tab to this turn and keep it visible beside Chat.");
            await attachment.RevalidateAsync(token);
            token.ThrowIfCancellationRequested();
            if (!page.BlitzAttachments.Contains(attachment) || !MatchesChat(owner, context.ConversationId, context.BranchId) ||
                attachment.View() is not { } view || TopLevel.GetTopLevel(view) != window || !window.IsActive)
                throw new InvalidOperationException("Show the attached Work tab beside Chat.");
            reference = attachment;
            surface = app == "canvas" ? Unique(c => c is CanvasNativeViewport &&
                c.FindAncestorOfType<CanvasNativeCuiSurface>() is not null && c.GetVisualAncestors().Contains(view)) : view;
        }
        // A different participant in the same conversation has its own
        // interaction lease. Only the current participant can switch surfaces.
        if (_current is not null && DemandLive(context).Paused)
            throw new UnauthorizedAccessException("The user paused Blitz. Wait until they resume.");
        token.ThrowIfCancellationRequested();
        if (!context.InteractionLifetime.CanBeCanceled || context.InteractionLifetime.IsCancellationRequested ||
            _withdrawn.TryGetValue(owner, out var denied) && denied.Token == context.InteractionLifetime ||
            Settings?.Current?.Value != policy)
            throw new UnauthorizedAccessException("The original turn cannot start a session.");
        Retire();
        var started = new Session(context.ConversationId, context.BranchId, owner, surface, window,
            app, policy, new(), reference, context.InteractionLifetime);
        _current = started;
        _turnRegistration = started.Turn.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(started, _current)) Retire();
        }));
        window.Deactivated += OnDeactivated;
        surface.DetachedFromVisualTree += OnDetached;
        if (owner != surface) owner.DetachedFromVisualTree += OnDetached;
        surface.LayoutUpdated += OnLayout;
        if (surface is CanvasNativeViewport viewport) viewport.ViewChanged += OnView;
    }

    private static bool MatchesChat(Control surface, Guid conversation, Guid branch) => surface switch
    {
        NewChatPage page => page.DisplaysToolBranch(conversation, branch),
        ChatSpacePage team => team.DisplaysToolBranch(conversation, branch),
        _ => false
    };

    private static bool StillVisible(Session session) => !session.Turn.IsCancellationRequested && session.Window is { IsVisible: true, IsActive: true } &&
        session.Surface.IsEffectivelyVisible && TopLevel.GetTopLevel(session.Surface) == session.Window &&
        session.Owner.IsEffectivelyVisible && TopLevel.GetTopLevel(session.Owner) == session.Window &&
        MatchesChat(session.Owner, session.Conversation, session.Branch) &&
        (session.Reference is null || session.Owner is NewChatPage page && page.BlitzAttachments.Contains(session.Reference) &&
            session.Reference.View() is { } root && (root == session.Surface || session.Surface.GetVisualAncestors().Contains(root)));

    private Session DemandLive(PlatformToolInvocation context)
    {
        if (_current is { } prior && !StillVisible(prior)) Retire();
        if (_current is not { } session || session.Branch != context.BranchId || session.Conversation != context.ConversationId ||
            session.Turn != context.InteractionLifetime)
            throw new InvalidOperationException("Start Blitz on the visible surface of this branch first.");
        return session;
    }

    private void DemandFrame(Session session, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        session.UpdateFrame();
        if (_current != session || !StillVisible(session) || session.Target != target)
            throw new InvalidOperationException("The visible surface changed. Observe it again.");
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Retire();
    private void OnDeactivated(object? sender, EventArgs e) => Retire();
    private void OnView(object? sender, EventArgs e) => OnLayout(sender, e);
    private void OnLayout(object? sender, EventArgs e)
    {
        if (_current is not { } session) return;
        if (!StillVisible(session)) { Retire(); return; }
        var target = session.Target;
        session.UpdateFrame();
        if (session.Target != target) { ClearAnnotation(); Changed?.Invoke(); }
    }

    private void Retire()
    {
        if (_current is not { } session) return;
        _current = null;
        _turnRegistration.Dispose();
        _bannerBinding = null;
        session.Window.Deactivated -= OnDeactivated;
        session.Surface.DetachedFromVisualTree -= OnDetached;
        session.Owner.DetachedFromVisualTree -= OnDetached;
        session.Surface.LayoutUpdated -= OnLayout;
        if (session.Surface is CanvasNativeViewport viewport) viewport.ViewChanged -= OnView;
        ClearAnnotation();
        _banner?.Dispose();
        _banner = null;
        session.Lifetime.Cancel();
        session.Lifetime.Dispose();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Dispose); return; }
        foreach (var window in _owners.Keys.ToArray()) Detach(window);
        Retire();
    }
}
#endif
