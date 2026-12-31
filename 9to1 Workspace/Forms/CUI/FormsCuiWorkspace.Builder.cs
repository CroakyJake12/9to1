using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Core.Forms;

namespace HavenOS.Forms;

/// <summary>The host provides a read-authorised snapshot and the chosen destination identities.
/// This interface deliberately has no write, approval, journal or submission operation.</summary>
public sealed record FormBindingSelection(Guid StoreID, DataWorkbook Workbook, Guid TableID,
    Guid RecordID, Guid ColumnID, Func<CancellationToken, Task<bool>> StillAuthorised);

public sealed partial class FormsCuiWorkspace
{
    private string _lower = "", _upper = "";
    private bool _boundsDirty;

    private FormField WithBounds(FormField field)
    {
        FormAnswerValidation.RequireSupported(field);
        var schema = new Dictionary<string, decimal>();
        decimal Parse(string input) => NumberKey
            ? decimal.Parse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : int.Parse(input, NumberStyles.None, CultureInfo.InvariantCulture);
        if (_lower.Length != 0) schema[NumberKey ? "minimum" : "minLength"] = Parse(_lower);
        if (_upper.Length != 0) schema[NumberKey ? "maximum" : "maxLength"] = Parse(_upper);
        var updated = field with { ResponseSchema = JsonSerializer.SerializeToElement(schema) };
        FormAnswerValidation.RequireSupported(updated);
        return updated;
    }

    private bool _compact;
    private int _pane;
    private string Columns => !_compact ? "246 1fr 300" : _pane switch
    {
        0 => "1fr 0 0", 1 => "0 1fr 0", _ => "0 0 1fr"
    };

    private int _mode;
    private string _minutes = "", _attemptLimit = "1";
    private bool _afterQuestion;
    private string _marks = "1", _weight = "1", _key = "";
    private int _keyIndex, _destination;
    private bool _assessmentDirty;
    private FormField[] OrderedFields => _project is null ? [] : _project.Pages
        .SelectMany(page => page.Children).Where(child => child.Kind == FormChildKind.Field)
        .Join(_project.Fields, child => child.ID, field => field.FieldID, (_, field) => field).ToArray();
    private int Number => Array.FindIndex(OrderedFields, field => field.FieldID == _fieldID) + 1;
    private bool ChoiceKey => Field?.Kind is FormFieldKind.SingleChoice or FormFieldKind.Dropdown;
    private bool NumberKey => Field?.Kind is FormFieldKind.Number or FormFieldKind.Decimal or FormFieldKind.Currency or FormFieldKind.Rating;
    private bool TextKey => Field?.Kind is FormFieldKind.ShortText or FormFieldKind.LongText;
    private bool Assessable => _project?.ModeDefinition.Kind is FormModeKind.Quiz or FormModeKind.Test &&
        (ChoiceKey || NumberKey || TextKey) && (Field?.Assessment is null || Field.Assessment.Rules is
            [{ Kind: FormMarkingRuleKind.AcceptedText, AcceptedTexts.Length: 1 } or
             { Kind: FormMarkingRuleKind.NumberWithinTolerance, Tolerance: 0 } or
             { Kind: FormMarkingRuleKind.ChoiceSet, ChoiceIDs.Length: 1 }]);
    private bool CanSetRelease => _project?.ModeDefinition.Kind == FormModeKind.Quiz &&
        Field?.Assessment?.Release is null or FormResultRelease.AfterSubmission or FormResultRelease.AfterQuestion;
    private bool CanBranch => _project?.ModeDefinition.Kind == FormModeKind.Quiz && ChoiceKey;
    private bool CanTestBinding => PickBinding is not null && showPreview is not null &&
        (TextKey || NumberKey || Field?.Kind is FormFieldKind.Date or FormFieldKind.DateTime or FormFieldKind.Email or FormFieldKind.Phone);

    public Func<FormField, CancellationToken, Task<FormBindingSelection?>>? PickBinding { get; init; }

    private string[] DestinationNames()
    {
        var start = Number;
        return new[] { "Next question", "Finish" }.Concat(OrderedFields.Skip(start)
            .Select((field, i) => $"{start + i + 1}. {field.Label}")).ToArray();
    }

    private void LoadRules()
    {
        if (_assessmentDirty || Field is not { } field) return;
        var rule = field.Assessment?.Rules.FirstOrDefault();
        _key = rule?.ExpectedNumber?.ToString(CultureInfo.InvariantCulture) ?? rule?.AcceptedTexts?.FirstOrDefault() ?? "";
        _afterQuestion = field.Assessment?.Release == FormResultRelease.AfterQuestion;
        _marks = (field.Assessment?.MaximumPoints ?? 1m).ToString(CultureInfo.InvariantCulture);
        _weight = (field.Assessment?.Weight ?? 1m).ToString(CultureInfo.InvariantCulture);
        _keyIndex = Math.Max(0, field.Options?.ToList().FindIndex(item =>
            item.OptionID.ToString("D") == rule?.ChoiceIDs?.FirstOrDefault()) ?? 0);
        _destination = field.Branch is not { } branch ? 0 : branch.DestinationFieldID is null ? 1 :
            Array.FindIndex(OrderedFields.Skip(Number).ToArray(), target => target.FieldID == branch.DestinationFieldID) + 2;
    }

    private FormFieldAssessment AssessmentFor(FormField field)
    {
        static decimal Parse(string input) => decimal.Parse(input, NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        if (TextKey && string.IsNullOrWhiteSpace(_key)) throw new ArgumentException("Enter an answer.");
        var points = Parse(_marks);
        var previous = field.Assessment;
        var existing = previous?.Rules.FirstOrDefault();
        var id = existing?.RuleID ?? Guid.NewGuid();
        var rule = ChoiceKey
            ? new FormMarkingRule(id, FormMarkingRuleKind.ChoiceSet, points,
                ChoiceIDs: [field.Options![_keyIndex].OptionID.ToString("D")])
            : NumberKey
                ? new FormMarkingRule(id, FormMarkingRuleKind.NumberWithinTolerance, points, ExpectedNumber: Parse(_key))
                : new FormMarkingRule(id, FormMarkingRuleKind.AcceptedText, points, AcceptedTexts: [_key],
                    Normalisation: existing?.Normalisation ?? new FormTextNormalisation(Trim: true));
        var release = CanSetRelease
            ? _afterQuestion ? FormResultRelease.AfterQuestion : FormResultRelease.AfterSubmission
            : previous?.Release ?? FormResultRelease.AfterSubmission;
        return new(points, Parse(_weight), [rule], release);
    }

    private FormField WithBranch(FormField field)
    {
        if (_destination == 0) return field with { Branch = null };
        Guid? target = _destination == 1 ? null : OrderedFields[Number + _destination - 2].FieldID;
        return field with { Branch = new FormBranch(field.Branch?.RuleID ?? Guid.NewGuid(), Choice!.OptionID, target) };
    }

    private async Task TestBindingAsync(FormProject project, FormField field, CancellationToken token)
    {
        var target = await PickBinding!(field, token);
        if (target is null) { _status = "No destination selected."; return; }
        if (!await target.StillAuthorised(token)) throw new UnauthorizedAccessException();
        var table = target.Workbook.Tables.Single(value => value.Id == target.TableID);
        var column = table.Fields.Single(value => value.FieldID == target.ColumnID);
        var name = table.RelationalSchema?.Fields.SingleOrDefault(value => value.FieldID == column.FieldID)?.Name
            ?? $"Column {column.SheetColumn + 1}";
        var record = table.Records.Single(value => value.RecordID == target.RecordID);
        var mapping = new FormDataBinding(field.DataBindingID ?? Guid.NewGuid(), field.FieldID,
            target.Workbook.Id, table.Id, column.FieldID, FormDataBindingKind.UpdateRecord);
        var sample = FormProjectEditor.BindData(project, project.Revision, mapping, DateTimeOffset.UtcNow);
        using var preview = new FormNativePreview(sample) { SampleAnswers = true };
        await showPreview!(preview, token);
        if (preview.Response.State != FormResponseState.Submitted)
        { _status = "Test cancelled. No record was changed."; return; }
        if (!await target.StillAuthorised(token)) throw new UnauthorizedAccessException();
        if (!preview.Response.Answers.Any(answer => answer.FieldID == field.FieldID))
        { _status = "Enter a sample answer for the selected question to test this binding."; return; }
        var result = FormDataRecordUpdateProjection.Prepare(sample, preview.Response, target.StoreID,
            target.Workbook, table.Id, record.RecordID);
        var projected = result.Intent.Values[column.FieldID];
        _status = $"Sample only · {target.Workbook.Title} / {table.Name}, row {record.SheetRow + 1} · " +
            $"{field.Label} → {name} ({projected.Kind}) · No record was changed.";
    }

    private readonly List<FormNativeAnswerInput> _samples = [];
    private CuiContainerControl? _live;
    private FormProject? _displayed;
    private Guid? _selection;
    private readonly Dictionary<Guid, TextBlock> _headings = [];

    public Control Mount(CuiControlLoader loader)
    {
        loader.SetBindingContext(this);
        loader.SetActionDispatcher(this);
        loader.BindAuthoredControl("form-body", _ => _live = FormControls.Group());
        var root = loader.Load(LoadDocument()) ?? throw new InvalidDataException("Could not display the builder.");
        loader.WireBindings(root);
        root.SizeChanged += (_, change) =>
        {
            var compact = change.NewSize.Width < 900;
            if (_compact == compact) return;
            _compact = compact;
            Changed();
        };
        root.DetachedFromVisualTree += (_, _) => ReleaseSampleInputs();
        root.AttachedToVisualTree += (_, _) => UpdateBody();
        return root;
    }

    private void ReleaseSampleInputs()
    {
        foreach (var sample in _samples) sample.Dispose();
        _samples.Clear();
        _headings.Clear();
        _displayed = null;
    }

    private void UpdateBody()
    {
        if (_live is null || _busy || _project is not { } project) return;
        if (_displayed != project)
        {
            ReleaseSampleInputs();
            FormControls.Clear(_live);
            var fields = project.Fields.ToDictionary(item => item.FieldID);
            foreach (var page in project.Pages)
            {
                _live.AddChild(FormControls.Label(page.Title));
                foreach (var child in page.Children)
                {
                    if (child.Kind != FormChildKind.Field) continue;
                    var item = fields[child.ID];
                    var header = _headings[item.FieldID] = FormControls.Label();
                    _live.AddChild(header);
                    if (!string.IsNullOrWhiteSpace(item.Help)) _live.AddChild(FormControls.Label(item.Help));
                    if (!FormNativePreview.CanRender(item.Kind) ||
                        item.Table?.Columns.Any(column => column.Type == FormTableCellType.Reference) == true) continue;
                    var sample = FormNativeAnswerInput.Create(item, null, _ => { });
                    _samples.Add(sample);
                    sample.Control.IsEnabled = false;
                    _live.AddChild(sample.Control);
                }
            }
            _displayed = project;
        }
        var number = 0;
        foreach (var field in OrderedFields)
            if (_headings.TryGetValue(field.FieldID, out var header))
                header.Text = $"{++number}. {_fieldDrafts.GetValueOrDefault(field.FieldID, (field.Label, "")).Item1}" +
                    (field.Required ? " *" : "");
        if (_selection != _fieldID && _fieldID is { } id && _headings.TryGetValue(id, out var active))
            active.BringIntoView();
        _selection = _fieldID;
    }
}
