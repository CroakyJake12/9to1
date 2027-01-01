using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Data.RecordsUI;

public sealed partial class DataRecordViewControl
{
    private readonly Dictionary<Guid, string> _drafts = [];
    private int _draftCount, _editorGeneration;
    private bool _editing;
    private DataRecordViewRow? _record;
    private DataArtifactReference? _editOrigin;
    private string[] _groups = [];
    public bool HasUnsavedDrafts => Volatile.Read(ref _draftCount) > 0;

    public void DiscardDrafts()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_busy || _closed) return;
        ClearEditor();
        Render();
    }

    private void ClearEditor()
    {
        _editorGeneration++;
        _editing = false;
        _editOrigin = null;
        _record = null;
        _drafts.Clear();
        PublishDrafts();
    }

    private void PublishDrafts()
    {
        var pending = _drafts.Count > 0;
        Volatile.Write(ref _draftCount, _drafts.Count);
        _model.Set("SaveReady", pending && !_busy && !IsReadOnly);
        _model.Set("LeaveLabel", pending ? "Discard edits" : "Back");
        _model.Set("CanMove", _editing && _record is not null && _groups.Length > 1 && !IsReadOnly && !pending);
    }

    private void OpenRecord(DataRecordViewRow? row)
    {
        if (_editing || _table is null || _observed is null || _observed != _session.Reference ||
            row is null && IsReadOnly) return;
        _record = row;
        _editOrigin = _observed;
        _editing = true;
        _filtering = false;
        Render();
    }

    private void PaintEditor(DataRecordViewDefinition? view)
    {
        _model.Set("RecordLabel", _record is null ? "Add record" : IsReadOnly ? "Record details" : "Edit record");
        _model.Set("Choices", _groups.Select((group, i) => new Dictionary<string, object?>
        {
            ["Index"] = i, ["Name"] = group.Length == 0 ? "Unassigned" : group
        }).Where((_, i) => _groups[i] != _record?.Group).ToArray());
        var generation = ++_editorGeneration;
        var fields = new List<CuiViewModel>();
        if (_editing && view is not null && _table is { } table)
        {
            foreach (var id in view.FieldIDs)
            {
                var field = new CuiViewModel();
                var rule = table.RelationalSchema?.Fields.FirstOrDefault(f => f.FieldID == id);
                var cell = _record?.Cells.GetValueOrDefault(id);
                var original = cell?.Value ?? "";
                var value = _drafts.GetValueOrDefault(id, original);
                var locked = IsReadOnly || cell?.Kind == DataCellKind.Formula || !string.IsNullOrWhiteSpace(cell?.Formula);
                var name = NameOf(id);
                var categories = rule?.Type == DataFieldType.Boolean ? new[] { "true", "false" } : rule?.Categories;
                var choices = new[] { "" }.Concat(categories ?? []).Distinct(StringComparer.Ordinal).ToArray();
                var pick = !locked && choices.Length > 1 && choices.Contains(value, StringComparer.Ordinal);
                field.Set("ID", id);
                field.Set("Name", name);
                field.Set("Title", name + (rule?.Nullable == false ? " (required)" : ""));
                field.Set("Hint", rule?.Type switch
                {
                    DataFieldType.Date => "YYYY-MM-DD",
                    DataFieldType.DateTime => "2026-01-01T09:00:00.0000000+00:00",
                    DataFieldType.Boolean => "true or false",
                    _ => rule?.DefaultValue ?? name
                });
                field.Set("Value", value);
                field.Set("Locked", locked);
                field.Set("Pick", pick);
                field.Set("TextInput", !locked && !pick);
                field.Set("Choices", choices.Select(choice => choice.Length == 0 ? "No value" : choice).ToArray());
                field.Set("Index", Math.Max(0, Array.IndexOf(choices, value)));

                void Change(string text)
                {
                    if (locked || _busy || _closed || IsReadOnly || !_editing || generation != _editorGeneration) return;
                    if (text == original) _drafts.Remove(id); else _drafts[id] = text;
                    field.Set("Value", text);
                    PublishDrafts();
                }

                field.OnInput("Value", next => { if (!pick) Change(next?.ToString() ?? ""); });
                field.OnInput("Index", next =>
                {
                    if (!pick || !int.TryParse(next?.ToString(), out var index) || index < 0 || index >= choices.Length ||
                        _busy || _closed || IsReadOnly || generation != _editorGeneration) return;
                    field.Set("Index", index);
                    Change(choices[index]);
                });
                fields.Add(field);
            }
            Status(IsReadOnly ? "Read only" : "Save writes to the original workbook in Data.");
        }
        _model.Set("Editors", fields.ToArray());
        PublishDrafts();
    }

    private async Task SaveRecordAsync(CancellationToken token)
    {
        if (IsReadOnly || !_editing || _editOrigin is not { } before || _table is not { } table ||
            _drafts.Count == 0) return;
        if (_session.Reference != before) throw new InvalidOperationException("DataRevisionConflict");
        var input = _drafts.Select(item => new DataRecordDraftField(item.Key, true, item.Value)).ToArray();
        var captured = DataRecordCreationDraft.Capture(table, input);
        if (!captured.Success)
        {
            var fields = captured.Issues.Where(issue => issue.FieldID is not null)
                .Select(issue => NameOf(issue.FieldID!.Value)).Distinct().ToArray();
            Status(fields.Length == 0 ? "Check your field values." : "Check " + string.Join(", ", fields) + ".");
            return;
        }
        if (_record is { } row)
            await _session.UpdateRecordAsync(before, table.Id, row.RecordID, captured.Values!, token);
        else
            await _session.CreateRecordAsync(before, table.Id, captured.Values!, token);
        ClearEditor();
        Render();
        Status($"Saved in Data · version {_session.Reference.Version}");
    }

    private async Task MoveAsync(int index, CancellationToken token)
    {
        if (!_editing || IsReadOnly || HasUnsavedDrafts || _record is not { } row ||
            _shown?.View.GroupFieldID is not { } group || _editOrigin is not { } before ||
            index < 0 || index >= _groups.Length || _groups[index] == row.Group) return;
        if (_session.Reference != before) throw new InvalidOperationException("DataRevisionConflict");
        var value = new DataScalarRecordValue(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement(_groups[index]));
        await _session.UpdateRecordAsync(before, _shown.View.TableID, row.RecordID,
            new Dictionary<Guid, DataScalarRecordValue> { [group] = value }, token);
        ClearEditor();
        Render();
        Status($"Moved in Data · version {_session.Reference.Version}");
    }
}
