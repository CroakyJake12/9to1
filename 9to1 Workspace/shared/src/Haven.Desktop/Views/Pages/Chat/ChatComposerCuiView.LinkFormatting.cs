using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Spaces.Chat;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerBindings
{
    // Installed by the actual shared composer view. A Link command without a live input
    // owner must fail rather than insert an unusable literal "(url)" into the draft.
    internal Func<ValueTask>? OpenLinkFormatting { get; set; }
}

/// <summary>Selection-bound Markdown edit. It retains the complete draft revision and the
/// original selection, never rediscovers a similarly named substring after the user edits.</summary>
internal sealed record ChatComposerLinkSelection(
    string Draft, int SelectionStart, int SelectionLength, int ReplacementStart,
    int ReplacementLength, string Text, string Address, bool ExistingLink, string? Error)
{
    // Bounded, non-backtracking scan. A destination may use angle brackets or one level of
    // balanced parentheses. Escaped text delimiters remain display text when editing a link.
    // Unescaped nested '[' is excluded: a linked image must be scanned at its own image
    // marker, never swallowed as the apparent label of a partially matched outer link.
    private static readonly Regex InlineLink = new(
        @"\[(?<text>(?:\\.|[^\[\]\\\r\n])*)\]\((?:<(?<angle>[^<>\r\n]+)>|(?<url>(?:\\.|[^\\()\s]|\([^()\r\n]*\))*))\)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex EscapedPunctuation = new(@"\\([\\\[\]`*_{}()#+.!<>-])",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static ChatComposerLinkSelection Capture(IChatComposerInputPort input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Text ?? string.Empty;
        var start = input.SelectionStart;
        var length = input.SelectionLength;
        if (start < 0 || length < 0 || start > draft.Length || length > draft.Length - start)
            return new(draft, start, length, 0, 0, string.Empty, string.Empty, false,
                "The selection is no longer available. Close this dialog and select the text again.");
        var replacementStart = start;
        var replacementLength = length;
        var text = draft.Substring(start, length);
        var address = string.Empty;
        var existing = false;
        string? error = null;
        var code = CodeRanges(draft);
        var codeIndex = 0;
        foreach (Match match in InlineLink.Matches(draft))
        {
            while (codeIndex < code.Count && code[codeIndex].End <= match.Index) codeIndex++;
            if (IsEscaped(draft, match.Index) || codeIndex < code.Count && code[codeIndex].Start <= match.Index) continue;
            var image = match.Index > 0 && draft[match.Index - 1] == '!' && !IsEscaped(draft, match.Index - 1);
            var atomic = image;
            var protectedStart = image ? match.Index - 1 : match.Index;
            var whollyInside = start >= match.Index && start + length <= match.Index + match.Length &&
                (length > 0 || start < match.Index + match.Length);
            var intersects = length > 0 && start < match.Index + match.Length && start + length > protectedStart;
            if (atomic && length == 0 && start >= protectedStart && start < match.Index + match.Length)
                intersects = true;
            if (!whollyInside && !intersects) continue;
            if (atomic)
            {
                error = "Attachments, images and resource references cannot be replaced by link formatting. Select ordinary text instead.";
                break;
            }
            if (!whollyInside)
            {
                error = "Select text within one existing link, or ordinary text outside links, before inserting a link.";
                break;
            }
            replacementStart = match.Index;
            replacementLength = match.Length;
            text = EscapedPunctuation.Replace(match.Groups["text"].Value, "$1");
            address = EscapedPunctuation.Replace(AddressOf(match), "$1");
            existing = true;
            break;
        }
        if (ContainsObjectMarker(draft.AsSpan(replacementStart, replacementLength)) ||
            (length == 0 && start < draft.Length && draft[start] == '\uFFFC'))
            error = "Attachment and mention references cannot be formatted as links. Select ordinary text instead.";
        return new(draft, start, length, replacementStart, replacementLength, text, address, existing, error);
    }

    internal bool IsCurrent(IChatComposerInputPort input) =>
        string.Equals(Draft, input.Text, StringComparison.Ordinal) &&
        SelectionStart == input.SelectionStart && SelectionLength == input.SelectionLength;

    internal bool TryCreateReplacement(IChatComposerInputPort input, string text, string address,
        out string replacement, out int caret, out string? error)
    {
        replacement = Draft;
        caret = SelectionStart;
        error = Error;
        if (error is not null) return false;
        if (!IsCurrent(input))
        {
            error = "The draft or selection changed. Close this dialog and select the text again; your newer draft has been retained.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Enter the text to display for this link.";
            return false;
        }
        if (text.Any(c => c is '\r' or '\n' || char.IsControl(c)) || ContainsObjectMarker(text.AsSpan()))
        {
            error = "Link text must be a single line of ordinary text, without attachment or mention references.";
            return false;
        }
        if (!TryValidateAddress(address, out var normalized, out error)) return false;
        var label = text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
        // Angle-delimited destinations preserve balanced/unbalanced URL parentheses while
        // preventing them from terminating the Markdown link. Simple addresses stay familiar.
        var destination = normalized.IndexOfAny(['(', ')']) >= 0 ? "<" + normalized + ">" : normalized;
        var markdown = "[" + label + "](" + destination + ")";
        replacement = Draft.Remove(ReplacementStart, ReplacementLength).Insert(ReplacementStart, markdown);
        caret = ReplacementStart + markdown.Length;
        return true;
    }

    internal static bool TryValidateAddress(string? value, out string address, out string? error)
    {
        address = (value ?? string.Empty).Trim();
        error = null;
        if (address.Length == 0 || address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '\\') ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            !(uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals(Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase)))
        {
            error = "Enter a complete http, https or mailto address without spaces or control characters.";
            return false;
        }
        if ((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "The web address needs a valid host name.";
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeMailto &&
            string.IsNullOrWhiteSpace(address[(address.IndexOf(':') + 1)..].Split('?')[0]))
        {
            error = "The mailto address needs a recipient.";
            return false;
        }
        return true;
    }

    private static string AddressOf(Match match) =>
        match.Groups["angle"].Success ? match.Groups["angle"].Value : match.Groups["url"].Value;

    private static bool IsEscaped(string text, int index)
    {
        var slashes = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--) slashes++;
        return slashes % 2 != 0;
    }

    private static bool ContainsObjectMarker(ReadOnlySpan<char> text) => text.Contains('\uFFFC');

    // Do not reinterpret example Markdown inside inline/fenced code as an existing link.
    // Token queues avoid repeatedly searching a long draft for unmatched backtick runs.
    private static IReadOnlyList<(int Start, int End)> CodeRanges(string text)
    {
        var tokens = new List<(int Start, int End, char Symbol, bool LineStart, bool TrailingSpace)>();
        var backticks = new Dictionary<int, Queue<int>>();
        var lineStart = 0;
        for (var i = 0; i < text.Length;)
        {
            if (text[i] == '\n') { lineStart = ++i; continue; }
            if (text[i] is not ('`' or '~')) { i++; continue; }
            var start = i;
            var symbol = text[i];
            while (i < text.Length && text[i] == symbol) i++;
            var prefix = start - lineStart;
            var atLineStart = prefix <= 3 && text.AsSpan(lineStart, prefix).IndexOfAnyExcept(' ') < 0;
            var trailingSpace = false;
            if (atLineStart && i - start >= 3)
            {
                var endOfLine = i;
                while (endOfLine < text.Length && text[endOfLine] is not ('\r' or '\n')) endOfLine++;
                trailingSpace = text.AsSpan(i, endOfLine - i).Trim().Length == 0;
            }
            tokens.Add((start, i, symbol, atLineStart, trailingSpace));
            if (symbol == '`')
            {
                var length = i - start;
                if (!backticks.TryGetValue(length, out var queue)) backticks[length] = queue = new();
                queue.Enqueue(tokens.Count - 1);
            }
        }
        var ranges = new List<(int Start, int End)>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var length = token.End - token.Start;
            if (IsEscaped(text, token.Start)) continue;
            if (token.LineStart && length >= 3)
            {
                var close = index + 1;
                while (close < tokens.Count && !(tokens[close].Symbol == token.Symbol && tokens[close].LineStart &&
                    tokens[close].TrailingSpace && tokens[close].End - tokens[close].Start >= length)) close++;
                ranges.Add((token.Start, close < tokens.Count ? tokens[close].End : text.Length));
                index = close;
            }
            else if (token.Symbol == '`')
            {
                var queue = backticks[length];
                while (queue.Count > 0 && queue.Peek() <= index) queue.Dequeue();
                if (queue.Count == 0) continue;
                var close = queue.Peek();
                ranges.Add((token.Start, tokens[close].End));
                index = close;
            }
        }
        return ranges;
    }
}

internal sealed class ChatComposerLinkBindings(Action apply, Action cancel)
    : ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    internal ChatComposerLinkSelection? Selection { get; private set; }
    internal string Text { get; private set; } = string.Empty;
    internal string Address { get; private set; } = string.Empty;
    internal string? Error { get; private set; }
    private double _width = 720, _height = 560;
    internal bool IsActive => Selection is not null;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Begin(ChatComposerLinkSelection selection)
    {
        Selection = selection; Text = selection.Text; Address = selection.Address; Error = selection.Error;
        Refresh();
    }
    internal void End() { Selection = null; Refresh(); }
    internal void Fail(string message) { Error = message; Refresh(); }
    internal void Fit(double width, double height)
    {
        if (_width == width && _height == height) return;
        _width = Math.Max(1, width); _height = Math.Max(1, height); Refresh();
    }
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Link.Title" => Selection?.ExistingLink == true ? "Edit link" : "Insert link",
            "Link.ApplyLabel" => Selection?.ExistingLink == true ? "Save link" : "Insert link",
            "Link.Text" => Text,
            "Link.Address" => Address,
            "Link.Error" => Error ?? string.Empty,
            "Link.HasError" => !string.IsNullOrEmpty(Error),
            "Link.CanEdit" => IsActive && Selection?.Error is null,
            "Link.ViewportWidth" => _width,
            "Link.ViewportHeight" => _height,
            "Link.CardWidth" => Math.Max(1, Math.Min(480, _width - 24)),
            "Link.CardMaxHeight" => Math.Max(1, _height - 24),
            _ => null
        };
        return value is not null;
    }
    public bool TrySetValue(string path, object? value)
    {
        if (!IsActive) return false;
        if (path == "Link.Text") Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        else if (path == "Link.Address") Address = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        else return false;
        return true;
    }
    public bool? IsActionAvailable(string command) => command switch
    {
        "link.apply" => IsActive && Selection?.Error is null,
        "link.cancel" => IsActive,
        _ => false
    };
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsActive) return ValueTask.FromException(new InvalidOperationException("The link editor is no longer open."));
        if (command == "link.apply") apply();
        else if (command == "link.cancel") cancel();
        else return ValueTask.FromException(new InvalidOperationException("Unknown link editor action."));
        return ValueTask.CompletedTask;
    }
}

public sealed partial class ChatComposerCuiView
{
    private CuiSceneHost? _linkHost;
    private ChatComposerLinkBindings? _linkBindings;
    private Task<CuiSceneAvailability>? _linkShow;
    private Task? _linkClose;
    private Popup? _linkPopup;
    private TopLevel? _linkOwner;
    private TextBox? _linkInput;
    private object? _linkIdentity;
    private bool _linkRetiring;
    private double _linkInterfaceScale;
    private long _linkGeneration;
    internal Popup? LinkFormattingPopup => _linkPopup;

    internal async ValueTask OpenLinkFormattingAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closing || _linkRetiring || Source.IsSafetyLocked || !Source.HasFormatting ||
            FindComposerTextBox() is not { } input || TopLevel.GetTopLevel(this) is not { } owner)
            throw new InvalidOperationException("The original composer is unavailable. The draft has been retained.");
        if (_linkPopup is not null) return;
        var generation = ++_linkGeneration;
        var selection = ChatComposerLinkSelection.Capture(_input);
        _linkInput = input;
        _linkIdentity = Source.ActionIdentity;
        _linkOwner = owner;
        _linkBindings ??= new(ApplyLinkFormatting, () => DismissLinkFormatting(restoreFocus: true));
        _linkBindings.Begin(selection);
        _bindings.DismissOptions();
        if (_linkHost is null)
        {
            var document = LoadLinkFormattingDocument();
            var host = new CuiSceneHost(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
            var scene = new CuiNativeScene(_owningAppId ?? "spaces.chat.composer.link", "Insert link", "Chat",
                document, _linkBindings, _linkBindings, ChatComposerReadiness.Instance)
            {
                ThemePreference = _themePreference,
                IsPublicationCurrent = () => !_closing && !_linkRetiring
            };
            _linkHost = host;
            _linkShow = host.ShowAsync(scene);
        }
        try
        {
            var availability = await _linkShow!;
            if (availability.State != CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException("The link editor is unavailable: " + availability.Message);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_closing || _linkRetiring || generation != _linkGeneration || !_linkBindings.IsActive) return;
                if (!ReferenceEquals(TopLevel.GetTopLevel(this), owner))
                {
                    DismissLinkFormatting(restoreFocus: false); return;
                }
                ShowLinkFormatting(owner);
            }).GetTask();
        }
        catch (Exception openingFailure)
        {
            try { await Dispatcher.UIThread.InvokeAsync(() => DismissLinkFormatting(restoreFocus: false)).GetTask(); }
            catch (Exception cleanupFailure) { throw new AggregateException(openingFailure, cleanupFailure); }
            throw;
        }
    }

    private static CuiDocument LoadLinkFormattingDocument() =>
        LoadComposerPopupDocument("UI/Chat/ChatComposerLinkDialog.cui");

    internal static CuiDocument LoadComposerPopupDocument(string source)
    {
        // Stateless documents are packaged separately from the stateful composer. Recover
        // genuine V1 typed semantics through the canonical Core reader, admit the whole bundle,
        // and fail closed. There is no raw-source parser or stateful-bundle fallback.
        var span = CuiSourceSpan.At(source, 1, 1);
        using var stream = typeof(ChatComposerCuiDocument).Assembly.GetManifestResourceStream("CUI.Compilation.v1")
            ?? throw new InvalidDataException("The compiled Spaces stateless bundle is unavailable.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        CuiV1LoadedArtifact artifact;
        try { artifact = CuiV1ArtifactReader.ReadArtifact(buffer.ToArray()); }
        catch (CuiV1AdmissionException error)
        {
            throw new CuiRuntimeLoadException(new CuiDiagnostic(error.Code, CuiDiagnosticSeverity.Error, error.Message, span));
        }
        CuiRuntimeCompatibility.ValidateArtifactHostSupport(artifact, span);
        var document = artifact.Documents.SingleOrDefault(item => item.Source == source)
            ?? throw new InvalidDataException("The requested composer panel is missing from the compiled Spaces bundle.");
        if (document.Semantics.Components.Count == 0)
            throw new InvalidDataException("The compiled composer panel contains no controls.");
        return document.Semantics;
    }

    private void ShowLinkFormatting(TopLevel owner)
    {
        if (_linkHost is null || _linkBindings is null) return;
        var popup = new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupPositioning.PopupAnchor.TopLeft,
            PlacementGravity = PopupPositioning.PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositioning.PopupPositionerConstraintAdjustment.None,
            IsLightDismissEnabled = true,
            OverlayDismissEventPassThrough = false,
            WindowManagerAddShadowHint = false
        };
        _linkPopup = popup;
        FitLinkFormatting();
        KeyboardNavigation.SetTabNavigation(_linkHost, KeyboardNavigationMode.Cycle);
        CuiPopupPresentation.RequestTransparency(popup);
        _linkHost.AddHandler(InputElement.KeyDownEvent, OnLinkFormattingKeyDown, RoutingStrategies.Tunnel);
        _linkHost.LayoutUpdated += OnLinkLayoutUpdated;
        owner.SizeChanged += OnLinkOwnerSizeChanged;
        popup.Closed += OnLinkPopupClosed;
        ((ISetLogicalParent)popup).SetParent(this);
        popup.Child = _linkHost;
        try
        {
            popup.Open();
            _linkHost.UpdateLayout();
            var initialId = string.IsNullOrEmpty(_linkBindings.Text) ? "link-dialog-text" : "link-dialog-address";
            _linkHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == initialId)?.Focus();
        }
        catch
        {
            DismissLinkFormatting(restoreFocus: false);
            throw;
        }
    }

    private void OnLinkOwnerSizeChanged(object? sender, SizeChangedEventArgs args) => FitLinkFormatting();

    private void OnLinkLayoutUpdated(object? sender, EventArgs args)
    {
        if (_linkPopup is not null && _linkHost is not null && _linkInterfaceScale != CuiInterfaceScale.For(_linkHost))
            FitLinkFormatting();
    }

    private void FitLinkFormatting()
    {
        if (_linkPopup is null || _linkOwner is null || _linkHost is null || _linkBindings is null) return;
        var width = Math.Max(1, _linkOwner.ClientSize.Width);
        var height = Math.Max(1, _linkOwner.ClientSize.Height);
        var scale = CuiInterfaceScale.For(_linkHost);
        _linkInterfaceScale = scale;
        _linkHost.Width = width;
        _linkHost.Height = height;
        _linkBindings.Fit(width / scale, height / scale);
    }

    private void OnLinkFormattingKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.Handled) return;
        args.Handled = true;
        DismissLinkFormatting(restoreFocus: true);
    }

    private void ApplyLinkFormatting()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_linkBindings?.Selection is not { } selection) return;
        if (_closing || _linkRetiring || Source.IsSafetyLocked || !Source.HasFormatting ||
            !Equals(_linkIdentity, Source.ActionIdentity) || !ReferenceEquals(_linkInput, FindComposerTextBox()) ||
            !ReferenceEquals(_linkOwner, TopLevel.GetTopLevel(this)))
        {
            _linkBindings.Fail("The original conversation or composer changed. Close this dialog and select the text again.");
            return;
        }
        if (!selection.TryCreateReplacement(_input, _linkBindings.Text, _linkBindings.Address,
            out var replacement, out var caret, out var error))
        {
            _linkBindings.Fail(error!);
            return;
        }
        var identity = _linkIdentity;
        var input = _linkInput;
        // The real input's normal synchronous change/binding pipeline persists this as an
        // ordinary draft edit. No source Send/FormatSelection call or alternate draft is used.
        _input.Text = replacement;
        DismissLinkFormatting(restoreFocus: false);
        if (!_closing && !_linkRetiring && Equals(identity, Source.ActionIdentity) &&
            ReferenceEquals(input, FindComposerTextBox()) && _input.Text == replacement)
        {
            _input.SetSelection(caret, caret);
            _input.Focus();
        }
    }

    internal void DismissLinkFormatting(bool restoreFocus)
    {
        Dispatcher.UIThread.VerifyAccess();
        ++_linkGeneration;
        var selection = _linkBindings?.Selection;
        var identity = _linkIdentity;
        var input = _linkInput;
        var popup = _linkPopup;
        _linkPopup = null;
        if (_linkOwner is not null) _linkOwner.SizeChanged -= OnLinkOwnerSizeChanged;
        if (_linkHost is not null)
        {
            _linkHost.RemoveHandler(InputElement.KeyDownEvent, OnLinkFormattingKeyDown);
            _linkHost.LayoutUpdated -= OnLinkLayoutUpdated;
        }
        if (popup is not null)
        {
            popup.Closed -= OnLinkPopupClosed;
            popup.Close();
            popup.Child = null;
            ((ISetLogicalParent)popup).SetParent(null);
        }
        _linkBindings?.End();
        _linkOwner = null; _linkInput = null; _linkIdentity = null;
        if (restoreFocus && !_closing && !_linkRetiring && selection is not null &&
            Equals(identity, Source.ActionIdentity) && ReferenceEquals(input, FindComposerTextBox()))
        {
            if (selection.IsCurrent(_input))
                _input.SetSelection(selection.SelectionStart, selection.SelectionStart + selection.SelectionLength);
            _input.Focus();
        }
    }

    private void OnLinkPopupClosed(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _linkPopup)) DismissLinkFormatting(restoreFocus: true);
    }

    internal Task CaptureLinkFormattingActionSettlement()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_linkHost is null || _linkShow?.IsCompletedSuccessfully != true ||
            _linkShow.Result.State != CuiSceneAvailabilityState.Ready || _linkRetiring)
            throw new InvalidOperationException("No live link editor action owner is available.");
        return _linkHost.CaptureOriginalActionSettlement(_linkShow);
    }

    private Task CloseLinkFormattingAsync()
    {
        lock (_closeGate)
        {
            if (_linkClose is not null) return _linkClose;
            _linkRetiring = true;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _linkClose = CloseLinkFormattingCoreAsync(start.Task);
            start.SetResult();
            return _linkClose;
        }
    }

    private async Task CloseLinkFormattingCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var errors = new List<Exception>();
        try { await Dispatcher.UIThread.InvokeAsync(() => DismissLinkFormatting(restoreFocus: false)).GetTask().ConfigureAwait(false); }
        catch (Exception error) { errors.Add(error); }
        // Popup retirement and original scene/show settlement are independent obligations.
        // A presentation fault must not strand the owned loader or hide its failure.
        if (_linkHost is not null)
        {
            try { await _linkHost.CloseOriginalAsync().ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        }
        if (_linkShow is not null)
        {
            try { await _linkShow.ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count == 1) throw errors[0];
        if (errors.Count > 1) throw new AggregateException(errors);
    }
}
