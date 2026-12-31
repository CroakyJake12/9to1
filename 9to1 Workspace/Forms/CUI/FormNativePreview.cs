using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Avalonia.Automation;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core.Forms;

namespace HavenOS.Forms;

public enum FormPreviewViewportKind { Desktop, Tablet, Mobile, Embedded }

/// <summary>Native CUI Object renderers over the same canonical response engine as published Forms.
/// This author preview never creates a durable respondent or performs linked Data writes.</summary>
public sealed class FormNativePreview : ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    private readonly FormProject _project;
    private readonly FormScreens _screens;
    private bool _started;
    private readonly FormResponseRuntime _runtime;
    private readonly List<(Guid FieldID, Control Input)> _inputs = [];
    private readonly List<Action> _detach = [];
    private readonly Dictionary<Guid, string> _invalidDrafts = [];
    private readonly Dictionary<Guid, TextBlock> _validationLabels = [];
    private readonly Dictionary<Guid, TextBlock> _markLabels = [];
    private readonly Dictionary<Guid, Control> _groups = [];
    private bool _disposed;
    public event EventHandler? Changed;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool SampleAnswers { get; init; }
    public string? ValidationCode { get; private set; }
    public FormPreviewViewportKind Viewport { get; private set; } = FormPreviewViewportKind.Desktop;
    public double PreviewWidth => Viewport switch
    { FormPreviewViewportKind.Desktop => 1200, FormPreviewViewportKind.Tablet => 768, FormPreviewViewportKind.Mobile => 390, _ => 280 };
    public FormResponse Response => _runtime.Read();

    public FormNativePreview(FormProject project, TimeProvider? clock = null) : this(project, null, clock) { }
    public FormNativePreview(FormProject project, FormResponseRuntime runtime) : this(project, runtime, null) { }
    private FormNativePreview(FormProject project, FormResponseRuntime? runtime, TimeProvider? clock)
    {
        _project = FormProjectCodec.Capture(project);
        _screens = FormScreens.Read(_project);
        RequireNativeLayout(_project.Fields, _project.Pages, FormScreens.OtherComponentCount(_project), _project.Theme);
        _runtime = runtime ?? new(_project, Guid.NewGuid(), clock);
        var response = _runtime.Read();
        if (response.FormID != _project.FormID || response.ProjectRevision != _project.Revision)
            throw new InvalidDataException("The preview runtime belongs to a different form revision.");
    }

    internal static void RequireNativeLayout(IReadOnlyList<FormField> fields, IReadOnlyList<FormPage> pages,
        int componentCount, FormThemeReference theme, bool originalReferenceProviderAvailable = false)
    {
        var placements = pages.SelectMany(page => page.Children).ToArray();
        if (componentCount != 0 || placements.Any(child => child.Kind != FormChildKind.Field)
            || placements.Select(child => child.ID).Distinct().Count() != placements.Length || fields.Any(field => !CanRender(field.Kind)
                || !originalReferenceProviderAvailable && field.Table?.Columns.Any(column => column.Type == FormTableCellType.Reference) == true)
            || fields.Any(field => field.Layout.Columns != 1)
            || theme.ThemeID != "default" || theme.StyleAssetID is not null)
            throw new NotSupportedException("CapabilityUnavailable: this form needs an additional native renderer, layout or theme provider.");
    }

    public static bool CanRender(FormFieldKind kind) => kind is FormFieldKind.ShortText or FormFieldKind.LongText
        or FormFieldKind.Email or FormFieldKind.Phone or FormFieldKind.Date or FormFieldKind.Time
        or FormFieldKind.DateTime or FormFieldKind.Duration or FormFieldKind.Number or FormFieldKind.Decimal
        or FormFieldKind.Currency or FormFieldKind.Rating or FormFieldKind.SingleChoice or FormFieldKind.Dropdown
        or FormFieldKind.MultipleChoice or FormFieldKind.CheckboxSet or FormFieldKind.TableInput or FormFieldKind.Ranking;

    public void Register(CuiControlRegistry registry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        registry.RegisterObjectRenderer("forms.welcome", _ =>
            new CuiMarkdownView { Text = _screens.ShowWelcome ? _screens.Introduction : "" });
        registry.RegisterObjectRenderer("forms.finish", _ => new CuiMarkdownView { Text = _screens.Completion });
        registry.RegisterObjectRenderer("forms.page-title", component =>
        {
            if (component.Name is not { } name || !name.StartsWith("title-", StringComparison.Ordinal)
                || !Guid.TryParseExact(name[6..], "N", out var id)) throw new InvalidDataException("Preview page identity is missing.");
            return FormControls.Label(_project.Pages.Single(page => page.PageID == id).Title);
        });
        registry.RegisterObjectRenderer("forms.page-columns", component =>
        {
            if (component.Name is not { } name || !name.StartsWith("page-", StringComparison.Ordinal)
                || !Guid.TryParseExact(name[5..], "N", out var id)) throw new InvalidDataException("Preview page identity is missing.");
            var page = _project.Pages.Single(item => item.PageID == id);
            var columns = new FormNativePageColumns(page.Layout.Columns, (double)page.Layout.Gap);
            foreach (var child in page.Children)
            {
                var field = CreateField(child.ID); field.Name = "field-" + child.ID.ToString("N");
                columns.AddChild(field);
            }
            return columns;
        });
        registry.RegisterObjectRenderer("forms.answer", component =>
        {
            if (component.Name is not { } name || !name.StartsWith("field-", StringComparison.Ordinal)
                || !Guid.TryParseExact(name[6..], "N", out var id)) throw new InvalidDataException("Preview field identity is missing.");
            return CreateField(id);
        });
    }

    public CuiDocument CreateDocument()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            writer.WriteStartElement("Cui"); writer.WriteStartElement("Container"); writer.WriteAttributeString("Type", "Vertical Stack"); writer.WriteAttributeString("CellGap", "12");
            writer.WriteAttributeString("id", "forms-preview-viewport");
            writer.WriteAttributeString("max-width", "{Binding PreviewWidth}");
            writer.WriteStartElement("Text"); writer.WriteAttributeString("text", "{Binding ViewportLabel}"); writer.WriteEndElement();
            foreach (var viewport in Enum.GetValues<FormPreviewViewportKind>())
            {
                writer.WriteStartElement("Button");
                writer.WriteAttributeString("action", "9to1.Forms.Preview.Viewport." + viewport);
                writer.WriteAttributeString("content", viewport + " layout"); writer.WriteEndElement();
            }
            writer.WriteStartElement("Text"); writer.WriteAttributeString("id", "preview-title");
            writer.WriteAttributeString("Text", "{Binding Title}"); writer.WriteEndElement();
            writer.WriteStartElement("Object"); writer.WriteAttributeString("id", "preview-welcome");
            writer.WriteAttributeString("Type", "forms.welcome");
            writer.WriteAttributeString("IsVisible", "{Binding ShowWelcome}"); writer.WriteEndElement();
            writer.WriteStartElement("Button"); writer.WriteAttributeString("id", "preview-begin");
            writer.WriteAttributeString("action", "9to1.Forms.Preview.Begin");
            writer.WriteAttributeString("Content", "{Binding BeginLabel}");
            writer.WriteAttributeString("IsVisible", "{Binding CanBegin}"); writer.WriteEndElement();
            writer.WriteStartElement("Object"); writer.WriteAttributeString("id", "preview-finish");
            writer.WriteAttributeString("Type", "forms.finish");
            writer.WriteAttributeString("IsVisible", "{Binding Finished}"); writer.WriteEndElement();
            foreach (var page in _project.Pages)
            {
                writer.WriteStartElement("Container");
                writer.WriteAttributeString("id", "section-" + page.PageID.ToString("N"));
                writer.WriteAttributeString("IsVisible", "{Binding Page" + page.PageID.ToString("N") + "}"); writer.WriteAttributeString("Type", "Vertical Stack");
                writer.WriteAttributeString("CellGap", page.Layout.Gap.ToString(CultureInfo.InvariantCulture));
                if (page.Layout.MinimumWidth is { } minimum) writer.WriteAttributeString("min-width", minimum.ToString(CultureInfo.InvariantCulture));
                if (page.Layout.MaximumWidth is { } maximum) writer.WriteAttributeString("max-width", maximum.ToString(CultureInfo.InvariantCulture));
                writer.WriteStartElement("Object");
                writer.WriteAttributeString("id", "title-" + page.PageID.ToString("N"));
                writer.WriteAttributeString("Type", "forms.page-title");
                writer.WriteEndElement();
                if (page.Layout.Columns > 1)
                {
                    writer.WriteStartElement("Object"); writer.WriteAttributeString("id", "page-" + page.PageID.ToString("N"));
                    writer.WriteAttributeString("type", "forms.page-columns"); writer.WriteEndElement();
                }
                else
                {
                    foreach (var child in page.Children)
                    {
                        writer.WriteStartElement("Object"); writer.WriteAttributeString("id", "field-" + child.ID.ToString("N"));
                        writer.WriteAttributeString("type", "forms.answer"); writer.WriteEndElement();
                    }
                }
                writer.WriteEndElement();
            }
            writer.WriteStartElement("Text"); writer.WriteAttributeString("id", "preview-feedback");
            writer.WriteAttributeString("Text", "{Binding ReleasedFeedback}"); writer.WriteEndElement();
            writer.WriteStartElement("Button"); writer.WriteAttributeString("action", "9to1.Forms.Preview.Advance");
            writer.WriteAttributeString("IsVisible", "{Binding CanAdvance}"); writer.WriteAttributeString("content", "Next question"); writer.WriteEndElement();
            writer.WriteStartElement("Button"); writer.WriteAttributeString("action", "9to1.Forms.Preview.Submit");
            writer.WriteAttributeString("IsVisible", "{Binding CanSubmit}"); writer.WriteAttributeString("content", "Submit preview"); writer.WriteEndElement();
            writer.WriteStartElement("Text"); writer.WriteAttributeString("text", "{Binding Status}"); writer.WriteEndElement();
            writer.WriteStartElement("Text"); writer.WriteAttributeString("text", "{Binding Score}"); writer.WriteEndElement();
            writer.WriteEndElement(); writer.WriteEndElement();
        }
        return new CuiRichParser().Parse(text.ToString(), "FormsPreview.cui");
    }

    private Control CreateField(Guid fieldID)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var definition = _project.Fields.Single(item => item.FieldID == fieldID);
        var response = Response;
        var answer = response.Answers.SingleOrDefault(item => item.FieldID == fieldID)?.Value;
        var ownedInput = FormNativeAnswerInput.Create(definition, answer, value => Answer(fieldID, value));
        var input = ownedInput.Control;
        _detach.Add(ownedInput.Dispose);
        AutomationProperties.SetName(input, definition.Label);
        AutomationProperties.SetHelpText(input, string.Join(" ",
            new[] { definition.Required ? "Required." : null, definition.Help }.Where(text => !string.IsNullOrWhiteSpace(text))));
        _inputs.Add((fieldID, input));
        var detachInput = _detach[^1];
        void Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
        {
            detachInput(); input.DetachedFromVisualTree -= Detached;
            _inputs.RemoveAll(item => ReferenceEquals(item.Input, input));
            input.IsEnabled = false;
        }
        input.DetachedFromVisualTree += Detached;
        _detach.Add(() => input.DetachedFromVisualTree -= Detached);
        var group = FormControls.Group(definition.Layout);
        _groups[fieldID] = group;
        group.AddChild(FormControls.Label(definition.Label + (definition.Required ? " *" : "")));
        if (!string.IsNullOrWhiteSpace(definition.Help)) group.AddChild(FormControls.Label(definition.Help));
        group.AddChild(input);
        var validation = FormControls.Label(); _validationLabels[fieldID] = validation; group.AddChild(validation);
        var mark = FormControls.Label(); _markLabels[fieldID] = mark; group.AddChild(mark);
        RefreshInputs();
        return group;
    }

    private void Answer(Guid fieldID, JsonElement value)
    {
        if (_disposed || !_started) return;
        var result = _runtime.Answer(Response.Revision, fieldID, value);
        if (result.Success) _invalidDrafts.Remove(fieldID); else _invalidDrafts[fieldID] = result.Code ?? "ValidationFailed";
        if (_validationLabels.TryGetValue(fieldID, out var label)) label.Text = result.Success ? "" : "Check this answer.";
        ValidationCode = _invalidDrafts.Values.FirstOrDefault();
        RefreshInputs(); Notify();
    }
    public FormResponseOperation Advance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_invalidDrafts.Count > 0) return new(false, "ValidationFailed", Response);
        var result = _runtime.Advance(Response.Revision); ValidationCode = result.Code;
        RefreshInputs(); Notify(); return result;
    }
    public FormResponseOperation Submit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_invalidDrafts.Count > 0) return new(false, "ValidationFailed", Response);
        var result = _runtime.Submit(Response.Revision); ValidationCode = result.Code;
        RefreshInputs(); Notify(); return result;
    }
    private void RefreshInputs()
    {
        var response = Response;
        foreach (var (fieldID, input) in _inputs)
            input.IsEnabled = _started && !_disposed && response.State == FormResponseState.InProgress
                && (_project.ModeDefinition.Kind != FormModeKind.Quiz || response.CurrentFieldID == fieldID);
        foreach (var (fieldID, group) in _groups)
            group.IsVisible = _project.ModeDefinition.Kind != FormModeKind.Quiz || response.CurrentFieldID == fieldID
                || response.State == FormResponseState.Submitted && (response.Answers.Any(answer => answer.FieldID == fieldID)
                    || response.ReleasedResults.ContainsKey(fieldID));
        foreach (var (fieldID, label) in _markLabels)
            label.Text = response.ReleasedResults.TryGetValue(fieldID, out var mark)
                ? $"{mark.AwardedPoints} / {mark.MaximumPoints}" : "";
    }
    public bool TryGetValue(string path, out object? value)
    {
        var response = Response;
        if (path.StartsWith("Page", StringComparison.Ordinal) && Guid.TryParseExact(path[4..], "N", out var pageID))
        {
            var page = _project.Pages.Single(item => item.PageID == pageID);
            value = _started && (_project.ModeDefinition.Kind != FormModeKind.Quiz ||
                page.Children.Any(child => response.State == FormResponseState.Submitted
                    ? response.Answers.Any(answer => answer.FieldID == child.ID) || response.ReleasedResults.ContainsKey(child.ID)
                    : response.CurrentFieldID == child.ID));
            return true;
        }
        value = path switch
        {
            "ReleasedFeedback" => _project.ModeDefinition.Kind == FormModeKind.Quiz ? FormResponseReview.ReleasedFeedback(_project.Fields, response) : "",
            "Title" => _project.Title, "CanBegin" => !_started,
            "BeginLabel" => _screens.BeginLabel, "ShowWelcome" => !_started && _screens.ShowWelcome,
            "Finished" => response.State == FormResponseState.Submitted,
            "PreviewWidth" => PreviewWidth, "ViewportLabel" => (SampleAnswers ? "Sample answers · No Data writes · " : "Preview · ") + Viewport,
            "CanAdvance" => IsActionAvailable("9to1.Forms.Preview.Advance"), "CanSubmit" => IsActionAvailable("9to1.Forms.Preview.Submit"),
            "Status" => ValidationCode is not null ? "Check your answers before continuing." : response.State == FormResponseState.Submitted ? "Preview submitted" : "Preview in progress",
            "Score" => _project.ModeDefinition.Kind == FormModeKind.Form ? "" : response.AwardedPoints is { } score ? $"{score} / {response.MaximumPoints}" : "Results are not released yet",
            _ => null
        };
        return value is not null;
    }
    private static FormPreviewViewportKind? ViewportForAction(string action) => action switch
    {
        "9to1.Forms.Preview.Viewport.Desktop" => FormPreviewViewportKind.Desktop,
        "9to1.Forms.Preview.Viewport.Tablet" => FormPreviewViewportKind.Tablet,
        "9to1.Forms.Preview.Viewport.Mobile" => FormPreviewViewportKind.Mobile,
        "9to1.Forms.Preview.Viewport.Embedded" => FormPreviewViewportKind.Embedded,
        _ => null
    };
    public bool? IsActionAvailable(string action) => !_disposed && (ViewportForAction(action) is not null
        || action == "9to1.Forms.Preview.Begin" && !_started
        || _started && _invalidDrafts.Count == 0 && Response.State == FormResponseState.InProgress
        && (action == "9to1.Forms.Preview.Submit" && Response.CurrentFieldID is null || action == "9to1.Forms.Preview.Advance" && _project.ModeDefinition.Kind == FormModeKind.Quiz && Response.CurrentFieldID is not null));
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parameter is not null || IsActionAvailable(command) != true) throw new InvalidOperationException("Preview action is unavailable.");
        if (ViewportForAction(command) is { } viewport) { Viewport = viewport; Notify(); }
        else if (command == "9to1.Forms.Preview.Begin") { _started = true; RefreshInputs(); Notify(); }
        else if (command == "9to1.Forms.Preview.Advance") Advance(); else Submit();
        return ValueTask.CompletedTask;
    }
    private void Notify() { Changed?.Invoke(this, EventArgs.Empty); PropertyChanged?.Invoke(this, new(null)); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var detach in _detach) detach();
        _detach.Clear(); RefreshInputs(); _inputs.Clear(); _validationLabels.Clear(); _markLabels.Clear(); _groups.Clear(); Changed = null; PropertyChanged = null;
    }
}
