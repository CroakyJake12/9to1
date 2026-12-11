using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record CsharpExportTarget(GodotProjectSnapshot Project, GodotSourceSnapshot SavedScene,
        GodotSceneDocument Draft, GodotSceneNodeIdentity Node, GodotProjectFile Script, long Revision);
    private sealed record CsharpExportInspection(CsharpExportTarget Target, IGodotAttachedScriptReadWitness Witness,
        GodotSourceSnapshot SavedScript, ImmutableArray<GodotCsharpExportLiteral> Exports);
    private sealed record CsharpExportAction(CsharpExportTarget Target, CsharpExportInspection? Inspection, string? Name, object? Value);
    private sealed record CsharpExportChoice(GodotCsharpExportLiteral Export)
    { public override string ToString() => Export.Name; }
    private sealed record CsharpExportBoolean(bool Value)
    { public override string ToString() => Value ? "On" : "Off"; }

    private CsharpExportInspection? _csharpExportInspection;
    private string? _csharpExportNotice;
    private CsharpExportTarget? _csharpExportNoticeTarget;
    private ImmutableArray<GodotCsharpExportLiteral> _presentedCsharpExports;
    private bool _presentingCsharpExports;

    private static bool IsAuthoringScriptLiteralCandidate(GodotSceneDocumentNode node) =>
        node.Type == "Node2D" && node.ScriptPath is { } script
        && Path.GetExtension(script).Equals(".cs", StringComparison.OrdinalIgnoreCase)
        && node.Properties.Any(property => property is { IsEditable: true, Name.Length: > 0 }
            && char.IsAsciiLetterUpper(property.Name[0]));

    private async Task<GamesAuthoringScriptLiterals?> ReadAuthoringScriptLiteralsAsync(
        GodotSceneDocument document, CancellationToken token)
    {
        if (_workspace is not IGodotAttachedScriptReadOwner { SupportsAttachedCsharpReadWitness: true } owner
            || _project is not { Truncated: false } project || project.Root != document.ProjectRoot
            || !ReferenceEquals(_sceneDocument, document)) return null;
        var candidates = document.Nodes.Where(IsAuthoringScriptLiteralCandidate).Take(33).ToArray();
        if (candidates.Length is 0 or > 32) return null; // Fall through to the existing exact refusal.
        var groups = candidates.GroupBy(node => node.ScriptPath!, StringComparer.Ordinal).Take(9).ToArray();
        if (groups.Length > 8) return null;
        var revision = _sourceRevision;
        var evidence = new GamesAuthoringScriptLiterals(document);
        try
        {
            await _authorize(token);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                if (project.Files.FirstOrDefault(file => file.RelativePath == group.Key && IsProjectCsharpScript(file)) is not { } file)
                    continue;
                try
                {
                    IGodotAttachedScriptReadWitness? witness = owner.RetainAttachedCsharpRead(project.Root, file, token);
                    try
                    {
                        var saved = await witness.ReadSavedAsync(token);
                        var proposed = evidence.Count;
                        foreach (var node in group)
                        {
                            try { evidence.Admit(node, saved); }
                            catch (InvalidDataException) { /* No proof for this node. Keep the existing exact refusal. */ }
                        }
                        if (evidence.Count != proposed) { evidence.Own(witness); witness = null; }
                    }
                    finally { witness?.Dispose(); }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                { /* No substitution of default geometry if a saved script cannot be witnessed. */ }
            }
            await _authorize(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_project, project) || !ReferenceEquals(_sceneDocument, document)
                || _sourceRevision != revision || !WantsEngineAuthoring)
                throw new InvalidOperationException("The original scene changed while its saved script properties were being checked.");
            if (!evidence.HasValues) { evidence.Dispose(); return null; }
            evidence.DemandCurrent();
            return evidence;
        }
        catch { evidence.Dispose(); throw; }
    }

    private void MountCsharpExportControls()
    {
        Mount("csharp-export-note", new TextBlock());
        Mount("csharp-export-choice", new ComboBox());
        Mount("csharp-export-boolean", new ComboBox { ItemsSource = new[] { new CsharpExportBoolean(true), new CsharpExportBoolean(false) } });
        Mount("csharp-export-integer", new NumericUpDown { Minimum = int.MinValue, Maximum = int.MaxValue,
            Increment = 1, FormatString = "0", ShowButtonSpinner = false });
        Mount("csharp-export-text", new TextBox { MaxLength = 4096 });
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !_retiring) PresentCsharpExportInspector();
        }, DispatcherPriority.Loaded);
        DetachedFromVisualTree += (_, _) => ReleaseCsharpExportInspection();
        Select("csharp-export-choice").SelectionChanged += (_, _) =>
        {
            if (!_presentingCsharpExports) PresentCsharpExportValue(preserveInput: false);
        };
        foreach (var action in new[] { "inspect-csharp-exports", "apply-csharp-export" })
        {
            var button = new Button();
            Mount(action, button);
            button.Click += async (_, _) => await ActAsync(action);
        }
    }

    private CsharpExportTarget? CurrentCsharpExportTarget()
    {
        if (!_initialized || _disposed || _retiring || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()
            || IsPreview || !IsAuthoring || !IsSceneSource
            || _workspace is not IGodotAttachedScriptReadOwner { SupportsAttachedCsharpReadWitness: true }
            || _project is not { Truncated: false } project || _source is not { } saved
            || _sceneDocument is not { IsEditable: true } draft
            || draft.ProjectRoot != project.Root || saved.RelativePath != draft.SceneRelativePath
            || SelectedSceneNode() is not { IsEditable: true, ScriptPath: { } script } node
            || project.Files.FirstOrDefault(file => file.RelativePath == script && IsProjectCsharpScript(file)) is not { } file)
            return null;
        return new(project, saved, draft, node.Identity, file, _sourceRevision);
    }

    private static bool SameCsharpExportTarget(CsharpExportTarget? current, CsharpExportTarget? expected) =>
        current is not null && expected is not null
        && ReferenceEquals(current.Project, expected.Project) && ReferenceEquals(current.SavedScene, expected.SavedScene)
        && ReferenceEquals(current.Draft, expected.Draft)
        && current.Revision == expected.Revision && current.Node == expected.Node && current.Script == expected.Script;

    private const string NoSupportedCsharpExportMessage =
        "No supported literal properties in this saved script. This editor supports explicitly qualified C# properties with fixed On/Off, whole-number or text defaults.";

    private void DemandCsharpExportTarget(CsharpExportTarget expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SameCsharpExportTarget(CurrentCsharpExportTarget(), expected)
            || (Input("source").Text ?? "") != expected.Draft.SourceText)
            throw new InvalidOperationException("The scene, selected entity or attached script changed. No scene changes were made.");
    }

    private CsharpExportAction? CaptureCsharpExportAction(string action)
    {
        var target = CurrentCsharpExportTarget();
        if (target is null) return null;
        if (action == "inspect-csharp-exports") return new(target, null, null, null);
        var inspection = _csharpExportInspection;
        if (!SameCsharpExportTarget(target, inspection?.Target)
            || Select("csharp-export-choice").SelectedItem is not CsharpExportChoice selected)
            return null;
        object? value = selected.Export.Kind switch
        {
            GodotCsharpExportLiteralKind.Boolean when Select("csharp-export-boolean").SelectedItem is CsharpExportBoolean toggle => toggle.Value,
            GodotCsharpExportLiteralKind.Int32 when Number("csharp-export-integer").Value is { } number
                && number == decimal.Truncate(number) && number is >= int.MinValue and <= int.MaxValue => (int)number,
            GodotCsharpExportLiteralKind.String => Input("csharp-export-text").Text ?? "",
            _ => null
        };
        return value is null ? null : new(target, inspection, selected.Export.Name, value);
    }

    private void ReleaseCsharpExportInspection()
    {
        var retired = _csharpExportInspection;
        _csharpExportInspection = null;
        retired?.Witness.Dispose();
        _csharpExportNotice = null;
        _csharpExportNoticeTarget = null;
    }

    private void PresentCsharpExportInspector()
    {
        var target = CurrentCsharpExportTarget();
        if (_csharpExportInspection is { } inspected && !SameCsharpExportTarget(target, inspected.Target))
            ReleaseCsharpExportInspection();
        if (_csharpExportNoticeTarget is { } noticed && !SameCsharpExportTarget(target, noticed))
        { _csharpExportNoticeTarget = null; _csharpExportNotice = null; }
        _bindings.Set("Games.CanInspectCsharpExports", target is not null);
        Enabled("inspect-csharp-exports", target is not null && !_busy && !_loadingProject);
        Label("csharp-export-note", _csharpExportNotice ?? "");
        var current = _csharpExportInspection?.Exports ?? [];
        var changed = !_presentedCsharpExports.Equals(current);
        if (changed)
        {
            var field = Select("csharp-export-choice");
            var prior = (field.SelectedItem as CsharpExportChoice)?.Export.Name;
            var choices = current.Select(export => new CsharpExportChoice(export)).ToArray();
            _presentedCsharpExports = current;
            _presentingCsharpExports = true;
            try
            {
                field.ItemsSource = choices;
                field.SelectedItem = choices.FirstOrDefault(choice => choice.Export.Name == prior) ?? choices.FirstOrDefault();
            }
            finally { _presentingCsharpExports = false; }
        }
        _bindings.Set("Games.HasCsharpExportValues", !current.IsEmpty);
        PresentCsharpExportValue(preserveInput: !changed);
    }

    private void PresentCsharpExportValue(bool preserveInput)
    {
        var export = (Select("csharp-export-choice").SelectedItem as CsharpExportChoice)?.Export;
        _bindings.Set("Games.CsharpBooleanExport", export?.Kind == GodotCsharpExportLiteralKind.Boolean);
        _bindings.Set("Games.CsharpIntegerExport", export?.Kind == GodotCsharpExportLiteralKind.Int32);
        _bindings.Set("Games.CsharpStringExport", export?.Kind == GodotCsharpExportLiteralKind.String);
        var enabled = export is not null && !_busy && !_loadingProject && _csharpExportInspection is not null;
        foreach (var key in new[] { "csharp-export-choice", "csharp-export-boolean", "csharp-export-integer",
            "csharp-export-text", "apply-csharp-export" }) Enabled(key, enabled);
        if (preserveInput || export is null) return;
        Select("csharp-export-boolean").SelectedItem = Select("csharp-export-boolean").Items.OfType<CsharpExportBoolean>()
            .FirstOrDefault(choice => choice.Value == export.BooleanValue);
        Number("csharp-export-integer").Value = export.IntegerValue is { } integer ? integer : null;
        Input("csharp-export-text").Text = export.StringValue ?? "";
    }

    private async Task ActCsharpExportsAsync(string action, CsharpExportAction? captured, CancellationToken token)
    {
        if (captured is null || _workspace is not IGodotAttachedScriptReadOwner owner)
            throw new InvalidOperationException("Select an attached C# script property and enter a value of its displayed type.");
        var target = captured.Target;
        DemandCsharpExportTarget(target, token);
        if (action == "inspect-csharp-exports")
        {
            ReleaseCsharpExportInspection();
            IGodotAttachedScriptReadWitness? witness = owner.RetainAttachedCsharpRead(target.Project.Root, target.Script, token);
            try
            {
                var saved = await witness.ReadSavedAsync(token);
                await _authorize(token);
                DemandCsharpExportTarget(target, token);
                witness.DemandCurrent();
                ImmutableArray<GodotCsharpExportLiteral> exports;
                try { exports = target.Draft.InspectLocalCsharpExportLiterals(target.Draft.SourceText, target.Node, saved); }
                catch (InvalidDataException)
                {
                    _csharpExportNoticeTarget = target;
                    _csharpExportNotice = NoSupportedCsharpExportMessage;
                    return;
                }
                if (exports.IsEmpty)
                {
                    _csharpExportNoticeTarget = target;
                    _csharpExportNotice = NoSupportedCsharpExportMessage;
                    return;
                }
                _csharpExportInspection = new(target, witness, saved, exports);
                _csharpExportNoticeTarget = target;
                _csharpExportNotice = "Apply changes the scene draft. Save scene keeps the new value.";
                witness = null;
            }
            finally { witness?.Dispose(); }
            return;
        }

        var ready = captured.Inspection;
        if (ready is null || !ReferenceEquals(ready, _csharpExportInspection) || captured.Name is null || captured.Value is null)
            throw new InvalidOperationException("Inspect the saved script properties before applying a value.");
        try
        {
            var saved = await ready.Witness.ReadSavedAsync(token);
            if (saved != ready.SavedScript)
                throw new IOException("The saved attached script changed. Inspect its properties again.");
            await _authorize(token);
            DemandCsharpExportTarget(target, token);
            ready.Witness.DemandCurrent();
            var previous = target.Draft.SourceText;
            var next = target.Draft.ApplyLocalCsharpExportLiteral(previous, target.Node, ready.SavedScript, captured.Name, captured.Value);
            if (next == previous) return;
            var parsed = GodotSceneDocument.Parse(target.Project.Root, target.Draft.SceneRelativePath, next);
            var refreshed = parsed.InspectLocalCsharpExportLiterals(next, target.Node, ready.SavedScript);
            if (!refreshed.Any(export => export.Name == captured.Name))
                throw new InvalidDataException("The edited scene could not re-read the same script property.");
            token.ThrowIfCancellationRequested();
            ready.Witness.DemandCurrent();
            PushUndo(previous);
            Input("source").Text = next;
            UpdateAuthoringDocument();
            if (CurrentCsharpExportTarget() is { } updated && updated.Node == target.Node && updated.Script == target.Script
                && ReferenceEquals(ready, _csharpExportInspection))
            {
                _csharpExportInspection = new(updated, ready.Witness, ready.SavedScript, refreshed);
                _csharpExportNoticeTarget = updated;
            }
            else ReleaseCsharpExportInspection();
            PresentAuthoring(); PresentSource();
            Label("status", "Script property updated in the scene draft. Save scene publishes the change.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReleaseCsharpExportInspection();
            throw new IOException("The saved attached script could not be verified. Inspect it again before applying a value.", error);
        }
    }
}
