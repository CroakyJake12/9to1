using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core.Forms;

namespace HavenOS.Forms;

/// <summary>Owning authoring surface over canonical revisioned Forms services. Host availability
/// controls affordances only; every persisted operation still checks the store's actual authority.</summary>
public sealed partial class FormsCuiWorkspace(FormPublicationService publications, FormAuthoringService authoring,
    Func<Guid?> selectedForm, Func<string, bool> available,
    Func<FormNativePreview, CancellationToken, Task>? showPreview,
    FormResponseSessionService? responseSessions,
    Func<FormNativeResponseSurface, CancellationToken, Task>? showResponse,
    IFormDataReferenceLookupSource? referenceLookup) : ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    public FormsCuiWorkspace(FormPublicationService publications, FormAuthoringService authoring,
        Func<Guid?> selectedForm, Func<string, bool> available,
        Func<FormNativePreview, CancellationToken, Task>? showPreview = null,
        FormResponseSessionService? responseSessions = null,
        Func<FormNativeResponseSurface, CancellationToken, Task>? showResponse = null)
        : this(publications, authoring, selectedForm, available, showPreview, responseSessions, showResponse, null) { }

    private IReadOnlyList<(Guid FormID, string Title)> _forms = [];
    private IReadOnlyList<FormAttemptSummary> _attempts = [];
    private int _formIndex = -1, _attemptIndex = -1;
    private Guid? SelectedFormID => _formIndex >= 0 && _formIndex < _forms.Count ? _forms[_formIndex].FormID : selectedForm();
    private FormAttemptSummary? Attempt => _attemptIndex >= 0 && _attemptIndex < _attempts.Count ? _attempts[_attemptIndex] : null;
    private long? _publishReview;
    private int? _remainingAttempts;
    private FormScreens _screens = new();
    private FormScreens? _publishedScreens;
    private bool _screenDirty;
    private string _section = "Questions";
    private bool OnQuestions => _section == "Questions";
    public Func<string, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? SaveCsv { get; init; }
    private FormPublication? _opened;
    private FormProject? _project;
    private Guid? _pageID, _fieldID, _optionID, _columnID, _fixedRowID;
    private int _paletteIndex;
    private int _columnTypeIndex;
    private static readonly FormTableCellType[] ColumnTypes = [FormTableCellType.Text, FormTableCellType.Number, FormTableCellType.Boolean, FormTableCellType.Date];
    private readonly Dictionary<Guid, (string Minimum, string Maximum)> _tableDrafts = [];
    private readonly Dictionary<Guid, string> _columnDrafts = [];
    private readonly Dictionary<Guid, string> _optionDrafts = [];
    private readonly Dictionary<Guid, (string Label, string Help)> _fieldDrafts = [];
    private bool HasDirtyInspector => _screenDirty || _boundsDirty || _assessmentDirty || _settingsDirty || _optionDrafts.Count != 0 || _fieldDrafts.Count != 0 || _columnDrafts.Count != 0 || _tableDrafts.Count != 0;
    private static readonly (FormFieldKind Kind, string Label)[] Palette =
    [
        (FormFieldKind.ShortText, "Short text"), (FormFieldKind.LongText, "Long text"),
        (FormFieldKind.Number, "Number"), (FormFieldKind.Decimal, "Decimal"), (FormFieldKind.Currency, "Currency"),
        (FormFieldKind.Email, "Email"), (FormFieldKind.Phone, "Phone"), (FormFieldKind.Date, "Date"),
        (FormFieldKind.Time, "Time"), (FormFieldKind.DateTime, "Date and time"), (FormFieldKind.Duration, "Duration"),
        (FormFieldKind.SingleChoice, "Single choice"), (FormFieldKind.MultipleChoice, "Multiple choice"),
        (FormFieldKind.Dropdown, "Dropdown"), (FormFieldKind.CheckboxSet, "Checkbox set"), (FormFieldKind.Rating, "Rating"),
        (FormFieldKind.TableInput, "Table input"), (FormFieldKind.Ranking, "Ranking")
    ];
    private string _title = "Untitled form", _label = "Question", _help = "";
    private string _status = "Create a form or open a selected form";
    private bool _busy, _settingsDirty;
    private string _regexPattern = "", _regexExample = "", _regexResult = "Enter a pattern and example.";
    private int _regexMatchMode, _regexCaseMode;
    private void TestRegexDraft()
    {
        try
        {
            _regexResult = FormMarking.TestRegex(_regexPattern, _regexExample, _regexMatchMode == 0, _regexCaseMode == 1)
                ? "Example matches." : "Example does not match.";
        }
        catch (RegexMatchTimeoutException) { _regexResult = "Pattern exceeded the runtime time limit."; }
        catch (ArgumentException) { _regexResult = "Invalid or unsupported pattern."; }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public Guid? FormID => _opened?.FormID;
    public bool CanLeave => !_busy && !HasDirtyInspector;
    private FormPage? Page => _project?.Pages.SingleOrDefault(page => page.PageID == _pageID);
    private (FormPage Page, int Index)? FieldPosition
    {
        get
        {
            if (_project is null || _fieldID is not { } fieldID) return null;
            foreach (var page in _project.Pages)
                for (var index = 0; index < page.Children.Count; index++)
                    if (page.Children[index].Kind == FormChildKind.Field && page.Children[index].ID == fieldID) return (page, index);
            return null;
        }
    }
    private FormField? Field => _project?.Fields.SingleOrDefault(item => item.FieldID == _fieldID);

    private FormChoiceOption? Choice => Field?.Options?.SingleOrDefault(option => option.OptionID == _optionID);
    private string ChoiceLabel => Choice is { } choice ? _optionDrafts.GetValueOrDefault(choice.OptionID, choice.Label) : "";
    private FormTableColumn? Column => Field?.Table?.Columns.SingleOrDefault(column => column.ColumnID == _columnID);
    private string ColumnLabel => Column is { } column ? _columnDrafts.GetValueOrDefault(column.ColumnID, column.Label) : "";
    private (string Minimum, string Maximum) TableBounds => Field?.Table is { } table
        ? _tableDrafts.GetValueOrDefault(Field.FieldID, (table.MinimumRows.ToString(CultureInfo.InvariantCulture), table.MaximumRows.ToString(CultureInfo.InvariantCulture)))
        : ("", "");
    private void LoadFieldInspector()
    {
        if (Field is not { } current) return;
        var values = _fieldDrafts.GetValueOrDefault(current.FieldID, (current.Label, current.Help ?? ""));
        _label = values.Item1; _help = values.Item2;
        LoadRules();
        if (!_boundsDirty)
        {
            _lower = current.ResponseSchema.TryGetProperty(NumberKey ? "minimum" : "minLength", out var min) ? min.ToString() : "";
            _upper = current.ResponseSchema.TryGetProperty(NumberKey ? "maximum" : "maxLength", out var max) ? max.ToString() : "";
        }
    }
    private void SelectCurrentOption()
    {
        if (Choice is null) _optionID = Field?.Options?.FirstOrDefault()?.OptionID;
        if (Column is null) _columnID = Field?.Table?.Columns.FirstOrDefault()?.ColumnID;
        if (_fixedRowID is null || Field?.Table?.FixedRowIDs?.Contains(_fixedRowID.Value) != true)
            _fixedRowID = Field?.Table?.FixedRowIDs?.FirstOrDefault() is { } row && row != Guid.Empty ? row : null;
    }

    public static CuiDocument LoadDocument()
    {
        const string name = "HavenOS.Forms.UI.FormsWorkspace.cui";
        using var stream = typeof(FormsCuiWorkspace).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Forms CUI source is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException(string.Join(Environment.NewLine, parser.Diagnostics.Diagnostics));
        return document;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "SectionTitle" => _section,
            "ShowWelcome" => _screens.ShowWelcome,
            "Introduction" => _screens.Introduction,
            "BeginLabel" => _screens.BeginLabel,
            "Completion" => _screens.Completion,
            "ReturnLabel" => _screens.ReturnToAttempts ? "Return to responses" : "Return to builder",
            "ReturnIndex" => _screens.ReturnToAttempts ? 1 : 0,
            "ReturnOptions" => new[] { "Builder", "My responses" },
            "ShowEntry" => _section == "Welcome",
            "ShowFinish" => _section == "Finish",
            "ShowScreenSettings" => !OnQuestions && (!_compact || _pane == 2),
            "ShowFields" => OnQuestions,
            "ShowQuestionsPreview" => OnQuestions,
            "CanSaveScreens" => IsActionAvailable("9to1.Forms.SaveScreens"),
            "WelcomeToggle" => _screens.ShowWelcome ? "Welcome shown · Hide" : "Welcome hidden · Show",
            "HasIntroduction" => _publishedScreens is { ShowWelcome: true, Introduction.Length: > 0 },
            "StartInstructions" => _publishedScreens?.Introduction ?? "",
            "CanBrowse" => IsActionAvailable("9to1.Forms.Browse"),
            "FormNames" => _forms.Select(item => item.Title).ToArray(), "FormIndex" => _formIndex,
            "HasForms" => _forms.Count > 0,
            "CanListResponses" => IsActionAvailable("9to1.Forms.ListResponses"),
            "AttemptNames" => _attempts.Select(item => $"Version {item.Version} · {item.StartedAt.ToLocalTime():g} · " +
                (item.SubmittedAt is null ? "In progress" : "Submitted")).ToArray(),
            "AttemptIndex" => _attemptIndex,
            "HasAttempts" => _attempts.Count > 0,
            "CanExport" => IsActionAvailable("9to1.Forms.Export"),
            "RespondLabel" => Attempt?.SubmittedAt is null ? "Resume" : "Review",
            "StartLabel" => _attempts.Count == 0 ? _publishedScreens?.BeginLabel ?? "Begin" : "Start another response",
            "PublishLabel" => _publishReview is not null ? "Publish this version" : "Publish",
            "ReviewingPublication" => _publishReview is not null,
            "Modes" => new[] { "Form", "Test", "Quiz" }, "Mode" => _mode,
            "CanNew" => IsActionAvailable("9to1.Forms.New"),
            "CanSetup" => _opened is null && IsActionAvailable("9to1.Forms.Create") == true,
            "Columns" => Columns, "Compact" => _compact && _project is not null,
            "Panes" => Field is null && OnQuestions ? new[] { "Questions", "Form" } : new[] { "Questions", "Form", "Answer settings" },
            "Pane" => _pane, "ShowQuestions" => !_compact || _pane == 0,
            "ShowBody" => !_compact || _pane == 1,
            "ShowInspector" => OnQuestions && Field is not null && (!_compact || _pane == 2),
            "HasForm" => _project is not null,
            "SettingsDirty" => IsActionAvailable("9to1.Forms.Settings"),
            "Minutes" => _minutes, "AttemptLimit" => _attemptLimit,
            "ReleaseChoices" => new[] { "After submission", "After question" },
            "ReleaseIndex" => _afterQuestion ? 1 : 0,
            "CanSetRelease" => CanSetRelease,
            "CanAssess" => IsActionAvailable("9to1.Forms.Assess"),
            "CanClearKey" => IsActionAvailable("9to1.Forms.ClearKey"),
            "Marks" => _marks, "Weight" => _weight, "Key" => _key, "KeyIndex" => _keyIndex,
            "KeyText" => !ChoiceKey, "KeyChoice" => ChoiceKey,
            "CanBranch" => IsActionAvailable("9to1.Forms.Branch"),
            "Destinations" => DestinationNames(),
            "Destination" => _destination,
            "BranchSummary" => Field?.Branch is { } rule
                ? $"When {Field.Options?.FirstOrDefault(option => option.OptionID == rule.OptionID)?.Label} → " +
                    (OrderedFields.FirstOrDefault(item => item.FieldID == rule.DestinationFieldID)?.Label ?? "Finish")
                : "All answers continue to the next question.",
            "CanTestBinding" => IsActionAvailable("9to1.Forms.TestBinding"),
            "CanMovePage" => !HasDirtyInspector && FieldPosition is { } position && position.Page.PageID != _pageID,
            "CanSetBounds" => IsActionAvailable("9to1.Forms.SetBounds"),
            "BoundsLabel" => NumberKey ? "Allowed range" : "Answer length",
            "Lower" => _lower, "Upper" => _upper,
            "HasTable" => Field?.Table is not null,
            "QuestionNumber" => $"Question {Number}",
            "RegexPattern" => _regexPattern, "RegexExample" => _regexExample, "RegexResult" => _regexResult,
            "RegexMatchModes" => new[] { "Full match", "Partial match" }, "RegexMatchMode" => _regexMatchMode,
            "RegexCaseModes" => new[] { "Case sensitive", "Ignore case" }, "RegexCaseMode" => _regexCaseMode,
            "CanTestRegex" => TextKey && IsActionAvailable("9to1.Forms.SaveField") == true,
            "PaletteNames" => Palette.Select(item => item.Label).ToArray(), "SelectedPaletteIndex" => _paletteIndex,
            "OptionNames" => Field?.Options?.Select(option => option.Label).ToArray() ?? [],
            "SelectedOptionIndex" => Field?.Options?.ToList().FindIndex(option => option.OptionID == _optionID) ?? -1,
            "OptionLabel" => ChoiceLabel,
            "MinimumRows" => TableBounds.Minimum, "MaximumRows" => TableBounds.Maximum,
            "CanEditTableBounds" => IsActionAvailable("9to1.Forms.SaveTableBounds"),
            "FixedRowNames" => Field?.Table?.FixedRowIDs?.Select((_, index) => $"Fixed row {index + 1}").ToArray() ?? [],
            "SelectedFixedRowIndex" => Field?.Table?.FixedRowIDs?.ToList().FindIndex(row => row == _fixedRowID) ?? -1,
            "AddedRows" => Field?.Table?.AllowAddedRows == true ? "Respondents may add rows" : "Fixed rows only",
            "CanAddFixedRow" => IsActionAvailable("9to1.Forms.AddFixedRow"),
            "CanRemoveFixedRow" => IsActionAvailable("9to1.Forms.RemoveFixedRow"),
            "CanToggleAddedRows" => IsActionAvailable("9to1.Forms.ToggleAddedRows"),
            "ColumnNames" => Field?.Table?.Columns.Select(column => column.Label).ToArray() ?? [],
            "SelectedColumnIndex" => Field?.Table?.Columns.ToList().FindIndex(column => column.ColumnID == _columnID) ?? -1,
            "ColumnLabel" => ColumnLabel, "ColumnType" => Column?.Type.ToString() ?? "",
            "ColumnRequired" => Column?.Required == true ? "Required cell" : "Optional cell",
            "ColumnTypeNames" => ColumnTypes.Select(type => type.ToString()).ToArray(), "SelectedColumnTypeIndex" => _columnTypeIndex,
            "CanAddColumn" => IsActionAvailable("9to1.Forms.AddColumn"), "CanEditColumn" => IsActionAvailable("9to1.Forms.SaveColumn"),
            "CanRemoveColumn" => IsActionAvailable("9to1.Forms.RemoveColumn"),
            "CanAddField" => IsActionAvailable("9to1.Forms.AddField"),
            "CanDiscard" => IsActionAvailable("9to1.Forms.DiscardInspector"),
            "CanAddChoice" => IsActionAvailable("9to1.Forms.AddChoice"), "CanEditChoice" => IsActionAvailable("9to1.Forms.UpdateChoice"),
            "Title" => _title, "Label" => _label, "Help" => _help, "Status" => HasDirtyInspector ? _status + " — unsaved inspector edits" : _status,
            "PreviewLabel" => showPreview is null ? "Validate preview" : "Preview form",
            "Page" => Page?.Title ?? "No page selected", "Field" => Field?.Label ?? "No field selected",
            "FieldType" => Palette.FirstOrDefault(pair => pair.Kind == Field?.Kind).Label ?? "", "Required" => Field?.Required == true ? "Required" : "Optional",
            "PageNames" => _project?.Pages.Select(page => page.Title).ToArray() ?? [],
            "FieldNames" => OrderedFields.Select((field, i) => $"{i+1}. {field.Label}").ToArray(),
            "SelectedPageIndex" => _project?.Pages.ToList().FindIndex(page => page.PageID == _pageID) ?? -1,
            "SelectedFieldIndex" => Number - 1,
            "Contents" => Page is null ? "" : string.Join(Environment.NewLine, Page.Children.Select(child =>
                child.Kind == FormChildKind.Field ? _project!.Fields.Single(field => field.FieldID == child.ID).Label : "Content component")),
            "CanCreate" => IsActionAvailable("9to1.Forms.Create"), "CanOpen" => IsActionAvailable("9to1.Forms.Open"),
            "CanAdd" => IsActionAvailable("9to1.Forms.AddText"), "CanEdit" => IsActionAvailable("9to1.Forms.SaveField"),
            "CanSelectPage" => IsActionAvailable("9to1.Forms.NextPage"), "CanSelectField" => IsActionAvailable("9to1.Forms.NextField"),
            "CanPreview" => IsActionAvailable("9to1.Forms.Preview"),
            "CanNewResponse" => IsActionAvailable("9to1.Forms.NewResponse"),
            "CanMoveEarlier" => IsActionAvailable("9to1.Forms.MoveEarlier"),
            "CanMoveLater" => IsActionAvailable("9to1.Forms.MoveLater"),
            "CanRespond" => IsActionAvailable("9to1.Forms.Respond"),
            "CanPublish" => IsActionAvailable("9to1.Forms.Publish"), "CanClose" => IsActionAvailable("9to1.Forms.Close"),
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy) return false;
        if (path is "Introduction" or "BeginLabel" or "Completion" && !OnQuestions && value is string copy && copy.Length <= 8192)
        {
            _screens = path switch
            {
                "Introduction" => _screens with { Introduction = copy },
                "BeginLabel" => _screens with { BeginLabel = copy },
                _ => _screens with { Completion = copy }
            };
            _screenDirty = true;
            Changed(); return true;
        }
        if (path == "ReturnIndex" && !OnQuestions && value is int target and >= 0 and <= 1)
        {
            if (_screens.ReturnToAttempts == (target == 1)) return true;
            _screens = _screens with { ReturnToAttempts = target == 1 };
            _screenDirty = true;
            Changed(); return true;
        }
        if (path == "Pane" && value is int pane && pane >= 0 && pane <= (Field is null && OnQuestions ? 1 : 2))
        { _pane = pane; Changed(); return true; }
        if (path == "FormIndex" && value is int formIndex && formIndex >= 0 && formIndex < _forms.Count)
        { _formIndex = formIndex; Changed(); return true; }
        if (path == "AttemptIndex" && value is int attemptIndex && attemptIndex >= 0 && attemptIndex < _attempts.Count)
        { _attemptIndex = attemptIndex; Changed(); return true; }
        if (path is "Lower" or "Upper" && value is string bound && bound.Length <= 64 && (NumberKey || TextKey))
        {
            if (path == "Lower") _lower = bound; else _upper = bound;
            _boundsDirty = true;
            Changed(); return true;
        }
        if (path == "Mode" && _opened is null && value is int modeIndex and >= 0 and <= 2)
        { _mode = modeIndex; Changed(); return true; }
        if (path == "Destination" && CanBranch && value is int destination && destination >= 0 &&
            destination <= OrderedFields.Length - Number + 1)
        { _destination = destination; Changed(); return true; }
        if (path == "ReleaseIndex" && Assessable && CanSetRelease && value is int release and >= 0 and <= 1)
        {
            if (_afterQuestion == (release == 1)) return true;
            _afterQuestion = release == 1;
            _assessmentDirty = true;
            Changed(); return true;
        }
        if (path == "KeyIndex" && Assessable && ChoiceKey && value is int keyIndex && keyIndex >= 0 && keyIndex < Field!.Options!.Count)
        { if (_keyIndex == keyIndex) return true; _keyIndex = keyIndex; _assessmentDirty = true; Changed(); return true; }
        if (path is "Marks" or "Weight" or "Key" && Assessable && value is string entry && entry.Length <= 4096)
        {
            if (path == "Marks") _marks = entry;
            else if (path == "Weight") _weight = entry;
            else _key = entry;
            _assessmentDirty = true;
            Changed(); return true;
        }
        if (path is "Title" or "Minutes" or "AttemptLimit" && _project is not null && value is string setting && setting.Length <= 4096)
        {
            if (path == "Title") _title = setting;
            else if (path == "Minutes") _minutes = setting;
            else _attemptLimit = setting;
            _settingsDirty = _title != _project.Title ||
                _attemptLimit != _project.RuntimeSettings.MaximumAttempts.ToString(CultureInfo.InvariantCulture) ||
                _minutes != (_project.RuntimeSettings.TimeLimit?.TotalMinutes.ToString(CultureInfo.InvariantCulture) ?? "");
            Changed(); return true;
        }
        if (path is "RegexPattern" or "RegexExample" or "RegexMatchMode" or "RegexCaseMode")
        {
            if (IsActionAvailable("9to1.Forms.SaveField") != true) return false;
            if (path is "RegexPattern" or "RegexExample")
            {
                if (value is not string draft || draft.Length > 4096) return false;
                if (path == "RegexPattern") _regexPattern = draft; else _regexExample = draft;
            }
            else
            {
                if (value is not int mode || mode is < 0 or > 1) return false;
                if (path == "RegexMatchMode") _regexMatchMode = mode; else _regexCaseMode = mode;
            }
            TestRegexDraft();
            PropertyChanged?.Invoke(this, new(path));
            PropertyChanged?.Invoke(this, new("RegexResult"));
            return true;
        }
        if (!_busy && value is int index && index >= 0 && _project is not null)
        {
            if (path == "SelectedPaletteIndex" && IsActionAvailable("9to1.Forms.AddField") == true && index < Palette.Length)
                _paletteIndex = index;
            else if (path == "SelectedOptionIndex" && IsActionAvailable("9to1.Forms.UpdateChoice") == true && index < Field!.Options!.Count)
            {
                _optionID = Field.Options[index].OptionID;
                LoadRules();
            }
            else if (path == "SelectedFixedRowIndex" && IsActionAvailable("9to1.Forms.RemoveFixedRow") == true && index < Field!.Table!.FixedRowIDs!.Count)
                _fixedRowID = Field.Table.FixedRowIDs[index];
            else if (path == "SelectedColumnIndex" && IsActionAvailable("9to1.Forms.SaveColumn") == true && index < Field!.Table!.Columns.Count)
                _columnID = Field.Table.Columns[index].ColumnID;
            else if (path == "SelectedColumnTypeIndex" && IsActionAvailable("9to1.Forms.AddColumn") == true && index < ColumnTypes.Length)
                _columnTypeIndex = index;
            else if (path == "SelectedPageIndex" && IsActionAvailable("9to1.Forms.NextPage") == true && index < _project.Pages.Count)
                _pageID = _project.Pages[index].PageID;
            else if (path == "SelectedFieldIndex" && IsActionAvailable("9to1.Forms.NextField") == true && !_assessmentDirty && index < OrderedFields.Length)
            {
                var field = OrderedFields[index];
                _fieldID = field.FieldID;
                _pageID = FieldPosition?.Page.PageID;
                _optionID = field.Branch?.OptionID;
                LoadFieldInspector();
                SelectCurrentOption();
            }
            else return false;
            Changed(); return true;
        }
        if (_busy || value is not string text || text.Length > 4096) return false;
        if (path == "Title" && IsActionAvailable("9to1.Forms.Create") == true) _title = text;
        else if (path is "MinimumRows" or "MaximumRows" && IsActionAvailable("9to1.Forms.SaveTableBounds") == true)
        {
            var bounds = TableBounds;
            if (path == "MinimumRows") bounds.Minimum = text; else bounds.Maximum = text;
            var table = Field!.Table!;
            if (bounds.Minimum == table.MinimumRows.ToString(CultureInfo.InvariantCulture)
                && bounds.Maximum == table.MaximumRows.ToString(CultureInfo.InvariantCulture)) _tableDrafts.Remove(Field.FieldID);
            else _tableDrafts[Field.FieldID] = bounds;
        }
        else if (path == "OptionLabel" && IsActionAvailable("9to1.Forms.UpdateChoice") == true)
        { if (text == Choice!.Label) _optionDrafts.Remove(Choice.OptionID); else _optionDrafts[Choice.OptionID] = text; }
        else if (path == "ColumnLabel" && IsActionAvailable("9to1.Forms.SaveColumn") == true)
        { if (text == Column!.Label) _columnDrafts.Remove(Column.ColumnID); else _columnDrafts[Column.ColumnID] = text; }
        else if (path is "Label" or "Help" && IsActionAvailable("9to1.Forms.SaveField") == true)
        {
            if (path == "Label") _label = text; else _help = text;
            if (_label == Field!.Label && _help == (Field.Help ?? "")) _fieldDrafts.Remove(Field.FieldID);
            else _fieldDrafts[Field.FieldID] = (_label, _help);
        }
        else return false;
        Changed(); return true;
    }

    public bool? IsActionAvailable(string command) => !_busy && available(command) && (command switch
    {
        "9to1.Forms.SetBounds" => NumberKey || TextKey,
        "9to1.Forms.Settings" => _settingsDirty,
        "9to1.Forms.Assess" => Assessable,
        "9to1.Forms.ClearKey" => Assessable && Field?.Assessment is not null,
        "9to1.Forms.Branch" => CanBranch && Choice is not null && !HasDirtyInspector,
        "9to1.Forms.TestBinding" => CanTestBinding && !HasDirtyInspector,
        "9to1.Forms.Welcome" or "9to1.Forms.Questions" or "9to1.Forms.Finish" => _project is not null,
        "9to1.Forms.ToggleWelcome" => _project is not null && _section == "Welcome",
        "9to1.Forms.SaveScreens" => _screenDirty && _opened is not null,
        "9to1.Forms.New" => _opened is not null && !HasDirtyInspector,
        "9to1.Forms.Browse" => !HasDirtyInspector,
        "9to1.Forms.CancelPublish" => _publishReview is not null,
        "9to1.Forms.ListResponses" => responseSessions is not null && _opened?.Versions.Count > 0 && !HasDirtyInspector,
        "9to1.Forms.Export" => responseSessions is not null && SaveCsv is not null && Attempt?.SubmittedAt is not null && !HasDirtyInspector,
        "9to1.Forms.NewResponse" => responseSessions is not null && showResponse is not null && _opened?.State == FormPublicationState.Published &&
            !HasDirtyInspector && _remainingAttempts > 0,
        "9to1.Forms.MoveEarlier" => _opened is not null && !HasDirtyInspector && FieldPosition is { Index: > 0 },
        "9to1.Forms.MoveLater" => _opened is not null && !HasDirtyInspector && FieldPosition is { } position && position.Index < position.Page.Children.Count - 1,
        "9to1.Forms.Respond" => responseSessions is not null && showResponse is not null &&
            Attempt is not null && (_opened?.State == FormPublicationState.Published || Attempt.SubmittedAt is not null) && !HasDirtyInspector,
        "9to1.Forms.Create" => !HasDirtyInspector, "9to1.Forms.Open" => SelectedFormID is not null && !HasDirtyInspector,
        "9to1.Forms.Close" => _opened?.State == FormPublicationState.Published && !HasDirtyInspector,
        "9to1.Forms.NextField" => !_assessmentDirty && !_boundsDirty && OrderedFields.Length > 0,
        "9to1.Forms.NextPage" => _project?.Pages.Count > 1,
        "9to1.Forms.AddField" or "9to1.Forms.AddText" or "9to1.Forms.AddNumber" or "9to1.Forms.AddPage" => _opened is not null && !HasDirtyInspector,
        "9to1.Forms.Preview" => OrderedFields.Length > 0 && !HasDirtyInspector,
        "9to1.Forms.Publish" => OrderedFields.Length > 0 && !HasDirtyInspector && _project!.DataBindings.Count == 0,
        "9to1.Forms.DiscardInspector" => _opened is not null && HasDirtyInspector,
        "9to1.Forms.AddChoice" => Field?.Options is { Count: < 4096 },
        "9to1.Forms.UpdateChoice" => Choice is not null,
        "9to1.Forms.SaveTableBounds" => Field?.Table is not null,
        "9to1.Forms.AddFixedRow" => Field?.Table is { } addTable && (addTable.FixedRowIDs?.Count ?? 0) < addTable.MaximumRows,
        "9to1.Forms.RemoveFixedRow" => _fixedRowID is { } row && Field?.Table is { } removeTable && removeTable.FixedRowIDs?.Contains(row) == true
            && (removeTable.AllowAddedRows || removeTable.FixedRowIDs.Count - 1 >= removeTable.MinimumRows),
        "9to1.Forms.ToggleAddedRows" => Field?.Table is { } toggleTable
            && (!toggleTable.AllowAddedRows || (toggleTable.FixedRowIDs?.Count ?? 0) >= toggleTable.MinimumRows),
        "9to1.Forms.AddColumn" => Field?.Table?.Columns is { Count: < 256 },
        "9to1.Forms.SaveColumn" or "9to1.Forms.ToggleColumnRequired" => Column is not null,
        "9to1.Forms.RemoveColumn" => Column is not null && Field!.Table!.Columns.Count > 1
            && !(Field.Table.UniqueColumnIDs?.Contains(Column.ColumnID) ?? false),
        "9to1.Forms.SaveField" or "9to1.Forms.ToggleRequired" or "9to1.Forms.MoveToPage" => Field is not null,
        _ => false
    });

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true) throw new InvalidOperationException("Forms action is unavailable.");
        var opened = _opened; var project = _project; var page = Page; var field = Field;
        var selected = SelectedFormID; var title = _title; var label = _label; var help = _help;
        var paletteKind = Palette[_paletteIndex].Kind; var choice = Choice; var choiceLabel = ChoiceLabel;
        var fixedRowID = _fixedRowID; var tableBounds = TableBounds;
        var column = Column; var columnLabel = ColumnLabel; var columnType = ColumnTypes[_columnTypeIndex];
        _busy = true; Changed();
        try
        {
            if (command != "9to1.Forms.Publish") _publishReview = null;
            FormPublicationResult? result = null;
            switch (command)
            {
                case "9to1.Forms.Welcome":
                case "9to1.Forms.Questions":
                case "9to1.Forms.Finish":
                    _section = command["9to1.Forms.".Length..];
                    if (_compact) _pane = OnQuestions ? 0 : 2;
                    return;
                case "9to1.Forms.ToggleWelcome":
                    _screens = _screens with { ShowWelcome = !_screens.ShowWelcome };
                    _screenDirty = true;
                    return;
                case "9to1.Forms.SaveScreens":
                    result = await authoring.SaveScreensAsync(opened!.FormID, opened.Revision, _screens, cancellationToken);
                    if (result.Success) _screenDirty = false;
                    break;
                case "9to1.Forms.New":
                    _project = null;
                    _opened = null;
                    _screens = new();
                    _section = "Questions";
                    _publishedScreens = null;
                    _pageID = _fieldID = _optionID = _columnID = _fixedRowID = null;
                    _title = "Untitled form";
                    _minutes = "";
                    _attemptLimit = "1";
                    _mode = _pane = 0;
                    _attempts = [];
                    _remainingAttempts = null;
                    _attemptIndex = -1;
                    ReleaseSampleInputs();
                    if (_live is not null) FormControls.Clear(_live);
                    _status = "Choose a mode and enter a title.";
                    return;
                case "9to1.Forms.Browse":
                    _forms = [];
                    _formIndex = -1;
                    _forms = await publications.ListAsync(cancellationToken);
                    if (_forms.Count > 0) _formIndex = 0;
                    _status = _forms.Count == 0 ? "No forms available." : "Choose a form to open.";
                    return;
                case "9to1.Forms.ListResponses":
                    await LoadAttemptsAsync(opened!.FormID, cancellationToken);
                    _status = $"{_attempts.Count} attempts · {_attempts.Count(entry => entry.SubmittedAt is not null)} submitted";
                    if (opened.State == FormPublicationState.Published && opened.ActiveVersionID is { } live)
                    {
                        var definition = FormProjectCodec.Decode(Encoding.UTF8.GetBytes(
                            opened.Versions.Single(item => item.FormVersionID == live).Project.GetRawText()));
                        _publishedScreens = FormScreens.Read(definition);
                        var settings = definition.RuntimeSettings;
                        _remainingAttempts = settings.MaximumAttempts - _attempts.Count;
                        var time = settings.TimeLimit is { } limit ? $"{limit.TotalMinutes:g} minutes from start" : "Untimed";
                        _status += $" · {definition.ModeDefinition.Kind} · {definition.Fields.Count} questions · {time} · " +
                            $"{Math.Max(0, _remainingAttempts.Value)} attempts left";
                    }
                    return;
                case "9to1.Forms.Export":
                    var export = await responseSessions!.ReadSessionAsync(opened!.FormID, Attempt!.ResponseID, cancellationToken);
                    if (!export.Success || export.Response?.State != FormResponseState.Submitted)
                        throw new UnauthorizedAccessException();
                    _status = await SaveCsv!(export.Presentation!.Title, ResponseCsv(export.Presentation, export.Response), cancellationToken)
                        ? "Response exported." : "Export cancelled.";
                    return;
                case "9to1.Forms.SetBounds":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision, WithBounds(field!), cancellationToken);
                    if (result.Success) _boundsDirty = false;
                    break;
                case "9to1.Forms.Settings":
                    if (!int.TryParse(_attemptLimit, NumberStyles.None, CultureInfo.InvariantCulture, out var attempts)
                        || attempts is < 1 or > 10000)
                    { _status = "Enter a maximum of 1 to 10,000 attempts."; return; }
                    var minutes = _minutes.Length == 0 ? 0 : double.Parse(_minutes, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                    if (!double.IsFinite(minutes) || _minutes.Length > 0 && (minutes <= 0 || minutes > 43200))
                    { _status = "Use a positive time limit of at most 30 days, or leave it blank."; return; }
                    result = await authoring.UpdateSettingsAsync(opened!.FormID, opened.Revision, _title,
                        _minutes.Length == 0 ? null : TimeSpan.FromMinutes(minutes), cancellationToken, attempts);
                    if (result.Success) _settingsDirty = false;
                    break;
                case "9to1.Forms.TestBinding":
                    await TestBindingAsync(project!, field!, cancellationToken);
                    return;
                case "9to1.Forms.Branch":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision, WithBranch(field!), cancellationToken);
                    break;
                case "9to1.Forms.Assess":
                case "9to1.Forms.ClearKey":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Assessment = command == "9to1.Forms.ClearKey" ? null : AssessmentFor(field!) }, cancellationToken);
                    if (result.Success) _assessmentDirty = false;
                    break;
                case "9to1.Forms.Create": result = await authoring.CreateAsync(title, (FormModeKind)_mode, cancellationToken); if (result.Success) { _pageID = null; _fieldID = null; } break;
                case "9to1.Forms.Open": result = await publications.ReadAsync(selected!.Value, cancellationToken); if (result.Success) { _pageID = null; _fieldID = null; } break;
                case "9to1.Forms.AddPage":
                    var addedPage = new FormPage(Guid.NewGuid(), $"Page {project!.Pages.Count + 1}", [], new());
                    result = await authoring.AddPageAsync(opened!.FormID, opened.Revision, addedPage, cancellationToken);
                    if (result.Success) _pageID = addedPage.PageID;
                    break;
                case "9to1.Forms.AddField":
                case "9to1.Forms.AddText":
                case "9to1.Forms.AddNumber":
                    var kind = command == "9to1.Forms.AddField" ? paletteKind
                        : command.EndsWith("AddNumber", StringComparison.Ordinal) ? FormFieldKind.Number : FormFieldKind.ShortText;
                    var options = kind is FormFieldKind.SingleChoice or FormFieldKind.MultipleChoice or FormFieldKind.Dropdown or FormFieldKind.CheckboxSet or FormFieldKind.Ranking
                        ? new[] { new FormChoiceOption(Guid.NewGuid(), "Option 1"), new FormChoiceOption(Guid.NewGuid(), "Option 2") } : null;
                    var addedFieldID = Guid.NewGuid();
                    var addedField = new FormField(addedFieldID, kind, "Question", null,
                        JsonSerializer.SerializeToElement(new { }), false, new(), Options: options,
                        Table: kind == FormFieldKind.TableInput ? new(addedFieldID, [new(Guid.NewGuid(), "Column 1", FormTableCellType.Text)]) : null);
                    result = await authoring.AddFieldAsync(opened!.FormID, opened.Revision, page!.PageID, addedField, cancellationToken);
                    if (result.Success)
                    {
                        _fieldID = addedField.FieldID;
                        if (_compact) _pane = 2;
                    }
                    break;
                case "9to1.Forms.AddChoice":
                    var addedChoice = new FormChoiceOption(Guid.NewGuid(), $"Option {field!.Options!.Count + 1}");
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field with { Options = field.Options.Append(addedChoice).ToArray() }, cancellationToken);
                    if (result.Success) _optionID = addedChoice.OptionID;
                    break;
                case "9to1.Forms.UpdateChoice":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Options = field!.Options!.Select(item => item.OptionID == choice!.OptionID ? item with { Label = choiceLabel } : item).ToArray() }, cancellationToken);
                    if (result.Success) _optionDrafts.Remove(choice!.OptionID);
                    break;
                case "9to1.Forms.DiscardInspector":
                    _screenDirty = _boundsDirty = _assessmentDirty = _settingsDirty = false;
                    _fieldDrafts.Clear(); _optionDrafts.Clear(); _columnDrafts.Clear(); _tableDrafts.Clear(); break;
                case "9to1.Forms.SaveTableBounds":
                    if (!int.TryParse(tableBounds.Minimum, NumberStyles.None, CultureInfo.InvariantCulture, out var minimumRows)
                        || !int.TryParse(tableBounds.Maximum, NumberStyles.None, CultureInfo.InvariantCulture, out var maximumRows))
                        throw new ArgumentException("Enter whole-number table row limits.");
                    var boundedTable = field!.Table! with { MinimumRows = minimumRows, MaximumRows = maximumRows };
                    FormTableInput.ValidateDefinition(boundedTable);
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision, field with { Table = boundedTable }, cancellationToken);
                    if (result.Success) _tableDrafts.Remove(field.FieldID);
                    break;
                case "9to1.Forms.AddFixedRow":
                    var addedRowID = Guid.NewGuid();
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Table = field!.Table! with { FixedRowIDs = (field.Table!.FixedRowIDs ?? []).Append(addedRowID).ToArray() } }, cancellationToken);
                    if (result.Success) _fixedRowID = addedRowID;
                    break;
                case "9to1.Forms.RemoveFixedRow":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Table = field!.Table! with { FixedRowIDs = field.Table!.FixedRowIDs!.Where(row => row != fixedRowID).ToArray() } }, cancellationToken);
                    if (result.Success) _fixedRowID = null;
                    break;
                case "9to1.Forms.ToggleAddedRows":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Table = field!.Table! with { AllowAddedRows = !field.Table!.AllowAddedRows } }, cancellationToken);
                    break;
                case "9to1.Forms.AddColumn":
                    var addedColumn = new FormTableColumn(Guid.NewGuid(), $"Column {field!.Table!.Columns.Count + 1}", columnType);
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field with { Table = field.Table with { Columns = field.Table.Columns.Append(addedColumn).ToArray() } }, cancellationToken);
                    if (result.Success) _columnID = addedColumn.ColumnID;
                    break;
                case "9to1.Forms.SaveColumn":
                case "9to1.Forms.ToggleColumnRequired":
                    var replacementColumn = command == "9to1.Forms.SaveColumn" ? column! with { Label = columnLabel }
                        : column! with { Required = !column!.Required };
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Table = field!.Table! with { Columns = field.Table!.Columns.Select(item => item.ColumnID == column!.ColumnID
                            ? replacementColumn : item).ToArray() } }, cancellationToken);
                    if (result.Success && command == "9to1.Forms.SaveColumn") _columnDrafts.Remove(column!.ColumnID);
                    break;
                case "9to1.Forms.RemoveColumn":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision,
                        field! with { Table = field!.Table! with { Columns = field.Table!.Columns.Where(item => item.ColumnID != column!.ColumnID).ToArray() } }, cancellationToken);
                    if (result.Success) { _columnDrafts.Remove(column!.ColumnID); _columnID = null; }
                    break;
                case "9to1.Forms.SaveField":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision, field! with { Label = label, Help = help }, cancellationToken);
                    if (result.Success) _fieldDrafts.Remove(field!.FieldID);
                    break;
                case "9to1.Forms.ToggleRequired":
                    result = await authoring.UpdateFieldAsync(opened!.FormID, opened.Revision, field! with { Required = !field!.Required }, cancellationToken); break;
                case "9to1.Forms.MoveToPage":
                    result = await authoring.MoveFieldAsync(opened!.FormID, opened.Revision, field!.FieldID, page!.PageID,
                        page.Children.Count(child => child != new FormChildReference(FormChildKind.Field, field.FieldID)), cancellationToken); break;
                case "9to1.Forms.NextPage":
                    _pageID = project!.Pages[(project.Pages.ToList().FindIndex(item => item.PageID == _pageID) + 1) % project.Pages.Count].PageID; break;
                case "9to1.Forms.NextField":
                    if (project!.Fields.Count > 0) _fieldID = project.Fields[(project.Fields.ToList().FindIndex(item => item.FieldID == _fieldID) + 1) % project.Fields.Count].FieldID;
                    break;
                case "9to1.Forms.Preview":
                    var runtime = await authoring.PreviewAsync(opened!.FormID, opened.Revision, cancellationToken);
                    if (showPreview is not null)
                    {
                        using var preview = new FormNativePreview(project!, runtime);
                        await showPreview(preview, cancellationToken);
                        _status = $"Preview closed at revision {opened.Revision}";
                    }
                    else _status = $"Preview validated at revision {opened.Revision}: {runtime.Read().State}";
                    return;
                case "9to1.Forms.NewResponse":
                case "9to1.Forms.Respond":
                    var requested = Attempt?.ResponseID;
                    await LoadAttemptsAsync(opened!.FormID, cancellationToken);
                    Guid responseID;
                    if (command == "9to1.Forms.NewResponse")
                    {
                        var started = await responseSessions!.StartAsync(opened.FormID, opened.Revision, cancellationToken);
                        if (!started.Success) throw new InvalidOperationException(started.Code);
                        responseID = started.Response!.ResponseID;
                    }
                    else responseID = requested ?? throw new InvalidOperationException();
                    var responseOpen = await FormNativeResponseSurface.OpenAsync(responseSessions!, opened.FormID, responseID, cancellationToken, referenceLookup);
                    if (!responseOpen.Success) throw new InvalidOperationException(responseOpen.Code);
                    bool returnToAttempts;
                    using (var responseSurface = responseOpen.Surface!)
                    {
                        await showResponse!(responseSurface, cancellationToken);
                        returnToAttempts = responseSurface.ReturnToAttempts;
                    }
                    await LoadAttemptsAsync(opened.FormID, cancellationToken, responseID);
                    if (!returnToAttempts)
                    {
                        _attempts = [];
                        _attemptIndex = -1;
                    }
                    _status = returnToAttempts ? "Choose a response to review." : "Response closed. Use Attempts and responses to reopen it.";
                    return;
                case "9to1.Forms.MoveEarlier":
                case "9to1.Forms.MoveLater":
                    var originalPosition = FieldPosition!.Value;
                    result = await authoring.MoveFieldAsync(opened!.FormID, opened.Revision, field!.FieldID,
                        originalPosition.Page.PageID, originalPosition.Index + (command == "9to1.Forms.MoveEarlier" ? -1 : 1), cancellationToken);
                    if (result.Success) _pageID = originalPosition.Page.PageID;
                    break;
                case "9to1.Forms.CancelPublish":
                    _publishReview = null;
                    _status = "Publication cancelled.";
                    return;
                case "9to1.Forms.Publish":
                    if (_publishReview != opened!.Revision)
                    {
                        _publishReview = opened.Revision;
                        _status = $"Review {project!.Title} · revision {opened.Revision} · {project.Fields.Count} questions · " +
                            $"{project.ModeDefinition.Kind} · Only you can respond. Earlier responses keep their original version.";
                        return;
                    }
                    _publishReview = null;
                    result = await publications.PublishAsync(opened.FormID, opened.Revision, cancellationToken);
                    break;
                case "9to1.Forms.Close": result = await publications.CloseAsync(opened!.FormID, opened.Revision, cancellationToken); break;
            }
            if (result is not null)
            {
                if (!result.Success) throw new InvalidOperationException(result.Code);
                if (_opened?.FormID != result.Publication!.FormID) { _fieldDrafts.Clear(); _optionDrafts.Clear(); _columnDrafts.Clear(); _tableDrafts.Clear(); }
                _publishReview = null;
                if (_opened?.FormID != result.Publication!.FormID)
                {
                    _attempts = [];
                    _attemptIndex = -1;
                    _pane = 0;
                    _section = "Questions";
                }
                _publishedScreens = null;
                _remainingAttempts = null;
                _opened = result.Publication!;
                _project = FormProjectCodec.Decode(Encoding.UTF8.GetBytes(_opened.Draft.GetRawText()));
            }
            if (_project is not null && !_screenDirty) _screens = FormScreens.Read(_project);
            if (_project is not null && !_settingsDirty)
            {
                _title = _project.Title;
                _minutes = _project.RuntimeSettings.TimeLimit?.TotalMinutes.ToString(CultureInfo.InvariantCulture) ?? "";
                _attemptLimit = _project.RuntimeSettings.MaximumAttempts.ToString(CultureInfo.InvariantCulture);
            }
            _pageID ??= _project?.Pages[0].PageID;
            _fieldID ??= OrderedFields.FirstOrDefault()?.FieldID;
            LoadFieldInspector();
            if (Field?.Branch is { } savedBranch && command is "9to1.Forms.Open" or "9to1.Forms.Branch")
                _optionID = savedBranch.OptionID;
            SelectCurrentOption();
            _status = _opened is null ? "No form" : $"{_project!.Title}: {_opened.State}, revision {_opened.Revision}";
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or FormatException or OverflowException or InvalidDataException or KeyNotFoundException or JsonException)
        {
            _status = error switch
            {
                UnauthorizedAccessException => "Access changed. Reopen this form to continue.",
                FormatException or OverflowException => "Enter valid numbers for limits, marks and weight.",
                InvalidOperationException { Message: "RevisionConflict" } => "This form changed elsewhere. Reopen it before editing.",
                _ => "The change could not be confirmed. Check the question and its settings."
            };
        }
        finally { _busy = false; Changed(); }
    }
    private async Task LoadAttemptsAsync(Guid id, CancellationToken token, Guid? selected = null)
    {
        _remainingAttempts = null;
        _publishedScreens = null;
        _attempts = [];
        _attemptIndex = -1;
        _attempts = await responseSessions!.ListMineAsync(id, token);
        _attemptIndex = _attempts.ToList().FindIndex(item => item.ResponseID == selected);
        if (_attemptIndex < 0 && _attempts.Count != 0) _attemptIndex = 0;
    }

    private static byte[] ResponseCsv(FormResponsePresentation definition, FormResponse response)
    {
        static string Cell(string text)
        {
            if (text.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        var result = new StringBuilder("Question,Answer,Released marks,Maximum marks\r\n");
        foreach (var entry in FormResponseReview.Entries(definition, response))
        {
            var mark = entry.Mark is { Outcome: not FormMarkingOutcome.NeedsReview } released ? released : null;
            result.Append(Cell(entry.Question)).Append(',').Append(Cell(entry.Answer)).Append(',')
                .Append(mark?.AwardedPoints.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(mark?.MaximumPoints.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }
        return Encoding.UTF8.GetBytes(result.ToString());
    }

    public void RefreshAvailability() => Changed();
    private void Changed()
    {
        UpdateBody();
        PropertyChanged?.Invoke(this, new(null));
    }
}
