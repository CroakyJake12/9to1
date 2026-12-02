using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Home.Core;

namespace HavenOS.Home.NativeUI;

/// <summary>A synchronous observation from the mounting owner, not permission to edit or save.
/// The owner must observe its current artifact, object and selection together on the UI thread.</summary>
public sealed record HomeProductivityNotesRunObservation(HomeProductivityContext Context,
    HomeProductivityObject Paragraph, Guid SelectedRunId);

/// <summary>
/// Binds one explicitly selected, existing paragraph-v2 run to the existing native CUI input.
/// This is a selected-run editor, not a paragraph layout or a multi-run split/merge implementation.
/// The complete original object remains intact, including siblings and unknown JSON.
/// </summary>
/// <remarks>
/// Text changes are an unsaved local draft. CaptureTextProposal returns only an immutable typed
/// proposal; it never executes an action, grants authority, changes the source, or marks a save.
/// The owning Home/Files provider must re-admit revision, selection, current source and permission
/// when executing it. A saved result requires a fresh owner observation and a new session.
/// The owner must call RefreshSource when its source/selection changes, and keep this session and
/// its draft until its save/recovery/close decision is resolved. Cancellation retires editing;
/// it does not discard the draft. Close decisions must include IsDirty and HasActiveComposition.
/// All UI methods, including CloseAndDrainAsync, belong to the mounting UI thread. The owner must
/// await actual creation and terminal close; cancelling an await does not replace either receipt.
/// </remarks>
public sealed class HomeProductivityCuiNotesRunSession : IAsyncDisposable
{
    private const int MaximumCuiCharacters = 16 * 1024;
    private const string InputCui = """
        <Cui><Input Type="Text" Value="{Binding DraftText, Mode=TwoWay}"
            FormattedText="{Binding Rich}" Interactive="{Binding CanEdit}"
            FontFamily="{Binding RunFontFamily}" FontSize="{Binding RunFontSize}"
            FontWeight="{Binding RunFontWeight}" FontStyle="{Binding RunFontStyle}"
            Foreground="{Binding RunForeground}" AcceptsReturn="true" TextWrapping="Wrap"
            AccessibleName="Selected paragraph run"
            AccessibleDescription="Unsaved text edits for the selected run." /></Cui>
        """;

    private readonly HomeProductivityNotesRunObservation _original;
    private readonly Func<HomeProductivityNotesRunObservation?> _observeCurrent;
    private readonly CancellationToken _presentationLifetime;
    private readonly HomeProductivityNotesBinding _binding;
    private readonly string _cuiSource;
    private readonly CuiViewModel _model = new();
    private readonly CuiFormattedTextRun _runStyle;
    private readonly string _originalText;
    private string _draftText;
    private CuiControlLoader? _objectLoader;
    private CuiControlLoader? _inputLoader;
    private TextBox? _input;
    private Control? _view;
    private CancellationTokenRegistration _lifetimeRegistration;
    private bool _disposed;
    private Task? _closeTask;

    public Guid ObjectId => _original.Paragraph.ObjectId;
    public Guid RunId => _original.SelectedRunId;
    public HomeProductivityContext Context => _original.Context;
    public string DraftText => _draftText;
    public bool IsDirty => !string.Equals(_originalText, _draftText, StringComparison.Ordinal);
    public string? RetiredReason { get; private set; }
    public IReadOnlyList<string> RetainedUnsupportedProperties { get; }
    public Control View => _view ?? throw new ObjectDisposedException(nameof(HomeProductivityCuiNotesRunSession));

    /// <summary>Native IME preedit is not committed draft text. Finish or cancel composition before
    /// capturing a proposal; an owning close decision must not silently discard it.</summary>
    public bool HasActiveComposition
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            return _input?.GetVisualDescendants().OfType<CuiFormattedTextPresenter>()
                .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText)) == true;
        }
    }

    /// <summary>Validates the source and materializes the actual CUI input. If initialization
    /// fails after acquiring loaders, this task joins their genuine cleanup before failing.</summary>
    public static Task<HomeProductivityCuiNotesRunSession> CreateAsync(HomeProductivityObjectRenderResult rendered,
        HomeProductivityNotesRunObservation original,
        Func<HomeProductivityNotesRunObservation?> observeCurrent,
        CancellationToken presentationLifetime) =>
        CreateCoreAsync(rendered, original, observeCurrent, presentationLifetime, null);

    /// <summary>Creates a fresh binding to the supplied canonical source with separately retained
    /// unsaved text. The text never changes the canonical paragraph or its saved baseline and
    /// conveys no authority. The owner must resolve the previous input's IME/close custody and
    /// re-admit its source before transferring this local draft into the new presentation.</summary>
    public static Task<HomeProductivityCuiNotesRunSession> CreateAsync(HomeProductivityObjectRenderResult rendered,
        HomeProductivityNotesRunObservation original,
        Func<HomeProductivityNotesRunObservation?> observeCurrent,
        CancellationToken presentationLifetime, string initialUnsavedText)
    {
        ArgumentNullException.ThrowIfNull(initialUnsavedText);
        return CreateCoreAsync(rendered, original, observeCurrent, presentationLifetime, initialUnsavedText);
    }

    private static async Task<HomeProductivityCuiNotesRunSession> CreateCoreAsync(HomeProductivityObjectRenderResult rendered,
        HomeProductivityNotesRunObservation original,
        Func<HomeProductivityNotesRunObservation?> observeCurrent,
        CancellationToken presentationLifetime, string? initialUnsavedText)
    {
        var session = new HomeProductivityCuiNotesRunSession(rendered, original, observeCurrent, presentationLifetime, initialUnsavedText);
        try
        {
            session.Materialize();
            return session;
        }
        catch (Exception initializationFailure)
        {
            try { await session.CloseAndDrainAsync(); }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("The Notes input could not open and its original cleanup also failed.",
                    initializationFailure, cleanupFailure);
            }
            throw;
        }
    }

    private HomeProductivityCuiNotesRunSession(HomeProductivityObjectRenderResult rendered,
        HomeProductivityNotesRunObservation original,
        Func<HomeProductivityNotesRunObservation?> observeCurrent,
        CancellationToken presentationLifetime, string? initialUnsavedText)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(rendered);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(observeCurrent);
        if (!presentationLifetime.CanBeCanceled)
            throw new ArgumentException("A mounting-owner lifetime is required.", nameof(presentationLifetime));
        presentationLifetime.ThrowIfCancellationRequested();
        _presentationLifetime = presentationLifetime;
        _observeCurrent = observeCurrent;
        _original = Snapshot(original);
        ValidateOriginal(_original);
        _binding = ValidateBinding(rendered, _original.Paragraph);
        _cuiSource = rendered.CuiSource;
        var block = HomeNotesSharedObjects.Read(_original.Paragraph);
        var run = block.Runs.Single(item => item.Id == RunId);
        var canonicalRun = _original.Paragraph.Content.GetProperty("Runs").EnumerateArray()
            .Single(item => item.GetProperty("Id").GetGuid() == RunId);
        if (!canonicalRun.TryGetProperty("Text", out var text) || text.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(run.FontFamily) || !Color.TryParse(run.Foreground, out var foreground) ||
            !Color.TryParse(run.Background, out var background))
            throw new InvalidDataException("The selected run requires explicit text and supported native font/colour values.");
        _originalText = text.GetString()!;
        _draftText = initialUnsavedText ?? _originalText;
        _runStyle = new("", run.Bold ? FontWeight.Bold : FontWeight.Normal,
            run.Italic ? FontStyle.Italic : FontStyle.Normal, run.FontFamily, run.FontSize,
            run.Underline, run.StrikeThrough, Foreground: foreground, Background: background);
        RetainedUnsupportedProperties = Array.AsReadOnly(rendered.RetainedUnsupportedProperties.ToArray());

        _model.Set("DraftText", _draftText);
        _model.Set("Rich", Presentation(_draftText));
        _model.Set("CanEdit", true);
        _model.Set("RunFontFamily", run.FontFamily);
        _model.Set("RunFontSize", run.FontSize);
        _model.Set("RunFontWeight", run.Bold ? "Bold" : "Normal");
        _model.Set("RunFontStyle", run.Italic ? "Italic" : "Normal");
        _model.Set("RunForeground", foreground.ToString());
    }

    private void Materialize()
    {
        RequireCurrent();
        var registry = new CuiControlRegistry();
        registry.RegisterObjectRenderer("spe.notes", component =>
        {
            if (component.Name != _binding.ControlId || _input is not null)
                throw new InvalidDataException("The CUI attempted to reuse or replace the captured Notes binding.");
            _inputLoader = new CuiControlLoader();
            _inputLoader.SetBindingContext(_model);
            var loadedInput = _inputLoader.LoadMarkup(InputCui, "home-notes-run-input.cui");
            if (loadedInput.Root is not TextBox input || HasErrors(loadedInput.Diagnostics))
                throw new InvalidDataException("The selected Notes run could not bind to the native CUI input.");
            _input = input;
            return input;
        });
        _objectLoader = new CuiControlLoader(registry);
        var loaded = _objectLoader.LoadMarkup(_cuiSource, "home-notes-run-object.cui");
        if (loaded.Root is null || _input is null || HasErrors(loaded.Diagnostics) ||
            !string.Equals(_input.Text, _draftText, StringComparison.Ordinal))
            throw new InvalidDataException("Home's Notes CUI could not materialize its exact selected run.");
        _view = loaded.Root;
        _input.PropertyChanged += OnInputPropertyChanged;
        _lifetimeRegistration = _presentationLifetime.Register(static state =>
        {
            var session = (HomeProductivityCuiNotesRunSession)state!;
            // No async work or owner callback escapes the session. Capture also checks the
            // token synchronously, so the UI dispatcher delay cannot admit a late proposal.
            Dispatcher.UIThread.Post(() =>
            {
                if (!session._disposed) session.Retire("The editing lifetime has ended. Your draft is retained.");
            });
        }, this);
        _presentationLifetime.ThrowIfCancellationRequested();
        RequireCurrent();
    }

    /// <summary>A defensive full source snapshot for the owner's draft/recovery flow. No edits are
    /// applied to it; only the typed proposal may be submitted through the existing engine.</summary>
    public HomeProductivityObject CaptureOriginalParagraph() => SnapshotObject(_original.Paragraph);

    /// <summary>Rechecks the current owner observation and permanently retires this session if it
    /// differs. A retired session keeps its draft and cannot silently rebase when the owner returns.</summary>
    public bool RefreshSource()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CheckLifetime()) return false;
        try
        {
            var current = _observeCurrent();
            var captured = current is null ? null : Snapshot(current);
            // The observer is owner code. It may close/cancel the mount reentrantly;
            // returning an otherwise equal source cannot revive that editing lifetime.
            if (!CheckLifetime()) return false;
            if (captured is null || !SameObservation(_original, captured))
            {
                Retire("The source or selection changed. Your draft is retained against its original revision.");
                return false;
            }
            return CheckLifetime();
        }
        catch (Exception observationFailure)
        {
            try { Retire("The current source could not be observed. Your draft is retained."); }
            catch (Exception retirementFailure)
            {
                throw new AggregateException("The source observation and its input retirement both failed.",
                    observationFailure, retirementFailure);
            }
            throw;
        }
    }

    /// <summary>Captures committed native input as text.run.text v1 for the exact original GUID
    /// revision/object/run/selection. It is still unsaved and carries no Home or Files authority.
    /// A subsequent input change cannot alter the returned proposal.</summary>
    public HomeProductivityAction CaptureTextProposal()
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireCurrent();
        if (HasActiveComposition)
            throw new InvalidOperationException("Finish or cancel text composition before capturing this edit.");
        var proposal = new HomeProductivityAction("text.run.text", 1, "text.paragraph", Array.AsReadOnly(new[] { ObjectId }),
            JsonSerializer.SerializeToElement(new { runId = RunId, text = _draftText }), Context.Revision)
        { ExpectedArtifactRevision = Context.CanonicalRevision };
        if (!CheckLifetime()) throw new InvalidOperationException(RetiredReason);
        return proposal;
    }

    private void RequireCurrent()
    {
        if (!RefreshSource()) throw new InvalidOperationException(RetiredReason);
    }

    private bool CheckLifetime()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_presentationLifetime.IsCancellationRequested)
            Retire("The editing lifetime has ended. Your draft is retained.");
        return RetiredReason is null;
    }

    private void OnInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != TextBox.TextProperty || _disposed || RetiredReason is not null || _input is null) return;
        // Observe committed native Text only. Never set it back, rebuild the control, or replace
        // its caret/selection/IME state while updating the typed formatting snapshot.
        _draftText = _input.Text ?? "";
        _model.Set("Rich", Presentation(_draftText));
        if (_presentationLifetime.IsCancellationRequested)
            Retire("The editing lifetime has ended. Your draft is retained.");
    }

    private CuiFormattedText Presentation(string text) =>
        new(text, text.Length == 0 ? [] : new[] { _runStyle with { Text = text } });

    private void Retire(string reason)
    {
        RetiredReason ??= reason;
        _model.Set("CanEdit", false);
    }

    private static bool HasErrors(IReadOnlyList<CuiDiagnostic> diagnostics) =>
        diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error);

    private static void ValidateOriginal(HomeProductivityNotesRunObservation value)
    {
        var context = value.Context;
        var source = value.Paragraph;
        if (string.IsNullOrWhiteSpace(context.AppId) || string.IsNullOrWhiteSpace(context.ArtifactId) ||
            !context.CanonicalRevision.IsValid || context.CanonicalRevision.VersionId is null ||
            context.SelectedObjectIds.Count != 1 || context.SelectedObjectIds[0] != source.ObjectId ||
            !context.SupportedObjectTypes.Contains("text.paragraph") || source.ObjectType != "text.paragraph" ||
            source.SchemaVersion != 2 || value.SelectedRunId == Guid.Empty)
            throw new InvalidDataException("Select one canonical paragraph-v2 run at an explicit artifact GUID revision.");
        // Reuse the shared owner's strict payload/child-identity validation. Deserialisation
        // alone must never invent missing run IDs or accept ambiguous children.
        _ = new HomeNotesObjectHandler("text.paragraph").Create(source.ObjectId, source.Content);
        if (HomeNotesSharedObjects.Read(source).Runs.Count(run => run.Id == value.SelectedRunId) != 1)
            throw new InvalidDataException("The selected canonical run is missing or ambiguous.");
    }

    private static HomeProductivityNotesBinding ValidateBinding(HomeProductivityObjectRenderResult rendered,
        HomeProductivityObject source)
    {
        if (rendered.NotesBindings.Count != 1 || rendered.RasterBindings.Count != 0 ||
            rendered.VectorBindings.Count != 0 || rendered.EquationBindings.Count != 0)
            throw new InvalidDataException("This session requires one exact canonical Notes binding.");
        var binding = rendered.NotesBindings[0];
        if (binding.ObjectId != source.ObjectId || binding.ControlId != "notes-" + source.ObjectId.ToString("N") ||
            !JsonElement.DeepEquals(binding.CanonicalBlock, source.Content))
            throw new InvalidDataException("The Home Notes binding does not match the captured paragraph.");
        if (string.IsNullOrWhiteSpace(rendered.CuiSource) || rendered.CuiSource.Length > MaximumCuiCharacters)
            throw new InvalidDataException("The Home Notes CUI is empty or exceeds its bound.");
        using var text = new StringReader(rendered.CuiSource);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumCuiCharacters });
        var root = XDocument.Load(reader).Root;
        if (root is null || root.Name != "Cui" || root.Attributes().Any() || root.Elements().Count() != 1)
            throw new InvalidDataException("Only the emitted single-object Home Notes CUI is supported.");
        var element = root.Elements().Single();
        if (element.Name != "Object" || element.Elements().Any() || element.Attribute("Type")?.Value != "spe.notes" ||
            element.Attribute("id")?.Value != binding.ControlId ||
            element.Attributes().Any(attribute => attribute.Name != "Type" && attribute.Name != "id") ||
            root.DescendantNodes().OfType<XText>().Any(node => !string.IsNullOrWhiteSpace(node.Value)))
            throw new InvalidDataException("The Home Notes CUI contains an unbound object or extra action/resource content.");
        return binding with { CanonicalBlock = binding.CanonicalBlock.Clone() };
    }

    private static HomeProductivityNotesRunObservation Snapshot(HomeProductivityNotesRunObservation value)
    {
        ArgumentNullException.ThrowIfNull(value.Context);
        ArgumentNullException.ThrowIfNull(value.Paragraph);
        ArgumentNullException.ThrowIfNull(value.Context.SelectedObjectIds);
        ArgumentNullException.ThrowIfNull(value.Context.SupportedObjectTypes);
        return value with
        {
            Context = value.Context with
            {
                SelectedObjectIds = Array.AsReadOnly(value.Context.SelectedObjectIds.ToArray()),
                SupportedObjectTypes = value.Context.SupportedObjectTypes.ToFrozenSet(StringComparer.Ordinal)
            },
            Paragraph = SnapshotObject(value.Paragraph)
        };
    }

    private static HomeProductivityObject SnapshotObject(HomeProductivityObject value) => value with
    {
        Content = value.Content.Clone(), Formatting = value.Formatting.Clone(), Accessibility = value.Accessibility.Clone(),
        Layout = value.Layout.Clone(), AssetReferences = Array.AsReadOnly(value.AssetReferences.ToArray()),
        Extensions = value.Extensions is null ? null : new ReadOnlyDictionary<string, JsonElement>(
            value.Extensions.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal))
    };

    private static bool SameObservation(HomeProductivityNotesRunObservation expected, HomeProductivityNotesRunObservation current)
    {
        var a = expected.Context; var b = current.Context;
        var left = expected.Paragraph; var right = current.Paragraph;
        return expected.SelectedRunId == current.SelectedRunId && a.AppId == b.AppId && a.ArtifactId == b.ArtifactId &&
            a.Revision == b.Revision && a.CanonicalRevision == b.CanonicalRevision &&
            a.SelectedObjectIds.SequenceEqual(b.SelectedObjectIds) && a.SupportedObjectTypes.SetEquals(b.SupportedObjectTypes) &&
            left.ObjectId == right.ObjectId && left.ObjectType == right.ObjectType && left.SchemaVersion == right.SchemaVersion &&
            JsonElement.DeepEquals(left.Content, right.Content) && JsonElement.DeepEquals(left.Formatting, right.Formatting) &&
            JsonElement.DeepEquals(left.Accessibility, right.Accessibility) && JsonElement.DeepEquals(left.Layout, right.Layout) &&
            left.AssetReferences.SequenceEqual(right.AssetReferences, StringComparer.Ordinal) &&
            SameExtensions(left.Extensions, right.Extensions);
    }

    private static bool SameExtensions(IDictionary<string, JsonElement>? left, IDictionary<string, JsonElement>? right) =>
        left is null ? right is null : right is not null && left.Count == right.Count &&
            left.All(pair => right.TryGetValue(pair.Key, out var value) && JsonElement.DeepEquals(pair.Value, value));

    /// <summary>Retires input immediately and returns the once-only terminal task joining BOTH
    /// loaders' actual disposal/action/physical-close receipts. Failures do not skip the other
    /// loader, erase the draft, or permit a replacement close. No cancellation shortcut is used.</summary>
    public Task CloseAndDrainAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closeTask is not null) return _closeTask;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipts = new List<Task>();
        var failures = new List<Exception>();
        // Publish the actual terminal task before any native/owner callback can re-enter close.
        _closeTask = CompleteCloseAsync(start.Task, receipts, failures);
        _disposed = true;
        void Attempt(Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) { AddFailure(failures, error); }
        }
        void CloseLoader(CuiControlLoader? loader)
        {
            if (loader is null) return;
            Attempt(loader.Dispose);
            Attempt(() => receipts.Add(loader.WhenActionsIdleAsync()));
        }
        try
        {
            Attempt(() => Retire("The editing session has closed. Your draft is retained."));
            Attempt(_lifetimeRegistration.Dispose);
            var input = _input; _input = null;
            _view = null;
            if (input is not null) Attempt(() => input.PropertyChanged -= OnInputPropertyChanged);
            var objectLoader = _objectLoader; _objectLoader = null;
            var inputLoader = _inputLoader; _inputLoader = null;
            CloseLoader(objectLoader);
            CloseLoader(inputLoader);
            // A stale borrower cannot continue typing into the control after its CUI value
            // ownership is released. The native control itself is not reused by a new session.
            if (input is not null) Attempt(() => input.IsReadOnly = true);
        }
        catch (Exception error) { AddFailure(failures, error); }
        finally { start.SetResult(); }
        return _closeTask;
    }

    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());

    private static async Task CompleteCloseAsync(Task start, List<Task> receipts, List<Exception> failures)
    {
        await start;
        foreach (var receipt in receipts)
        {
            try { await receipt; }
            catch (Exception caught)
            {
                if (receipt.Exception is { InnerExceptions.Count: > 0 } group)
                    foreach (var error in group.InnerExceptions) AddFailure(failures, error);
                else AddFailure(failures, caught);
            }
        }
        if (failures.Count == 0) return;
        if (failures.Count != 1 || failures[0] is OperationCanceledException)
            throw new AggregateException("Original Notes input cleanup failures were retained.", failures);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
    }

    private static void AddFailure(List<Exception> failures, Exception error)
    {
        if (!failures.Any(prior => ReferenceEquals(prior, error))) failures.Add(error);
    }
}
