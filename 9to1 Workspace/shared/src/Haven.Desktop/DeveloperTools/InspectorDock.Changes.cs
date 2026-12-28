#if !ANDROID
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Core;
using Haven.CUI.DevTools;
using HavenOS.Apps.Browse;
using NineToOne.V10.Information;

namespace Haven.Desktop.DeveloperTools;

internal sealed record PaintRule(string Selector, string Property, string Value);
internal sealed record PaintPreset(string Scope, string Name, PaintRule[] Rules, bool Enabled = false, int Version = 1);
internal sealed record PaintLibrary(PaintPreset[] Items)
{
    internal static bool IsValid(PaintLibrary value) => value is { Items.Length: <= 128 } &&
        value.Items.All(ValidPreset) && value.Items.GroupBy(p => p.Scope).All(g =>
            g.Count(p => p.Enabled) <= 1 && g.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == g.Count());

    internal static bool ValidPreset(PaintPreset? preset) =>
        preset is { Version: 1, Scope.Length: > 0 and <= 512, Name.Length: > 0 and <= 56, Rules.Length: > 0 and <= 32 } &&
        !string.IsNullOrWhiteSpace(preset.Name) && !preset.Name.Any(char.IsControl) &&
        preset.Rules.All(r => r is { Selector.Length: > 0 and <= 512, Property.Length: > 0 and <= 48,
            Value.Length: > 0 and <= 240 } && !r.Selector.Any(char.IsControl) &&
            PaintValues.Valid(r, preset.Scope.StartsWith("http", StringComparison.Ordinal))) &&
        preset.Rules.GroupBy(r => (r.Selector, r.Property)).All(g => g.Count() == 1);
}

/// <summary>Preset files describe appearances. They cannot carry scripts,
/// expressions, URLs, event handlers, actions, arbitrary HTML or binding values.</summary>
internal static class PaintValues
{
    internal static bool WebProperty(string property) => property is "color" or "background-color" or "border-color" or
        "font-size" or "font-weight" or "line-height" or "letter-spacing" or "text-align" or
        "padding" or "padding-top" or "padding-left" or "padding-bottom" or "padding-right" or
        "margin" or "margin-top" or "margin-left" or "margin-bottom" or "margin-right" or
        "border-radius" or "gap" or "row-gap" or "column-gap";

    internal static string WebValue(string name, string value)
    {
        if (name is "color" or "background-color" or "border-color")
        {
            if (value.StartsWith("rgb(", StringComparison.Ordinal) && value.EndsWith(')'))
            {
                var rgb = value[4..^1].Split(',', StringSplitOptions.TrimEntries);
                if (rgb.Length == 3 && byte.TryParse(rgb[0], out var r) && byte.TryParse(rgb[1], out var g) &&
                    byte.TryParse(rgb[2], out var b)) return $"#{r:X2}{g:X2}{b:X2}";
            }
            if (value.Length == 4 && value[0] == '#' && value[1..].All(Uri.IsHexDigit))
                return "#" + string.Concat(value[1..].Select(c => new string(c, 2)));
            return value;
        }
        if (!WebProperty(name) || name is "font-weight" or "text-align" or "line-height") return value;
        return string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => double.TryParse(token, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out _) ? token + "px" : token));
    }

    internal static bool Valid(PaintRule rule, bool web)
    {
        var name = rule.Property;
        var value = rule.Value.Trim();
        if (value.Length == 0 || value.Length > 240 || value.Any(char.IsControl)) return false;
        if (web ? !WebProperty(name) : !CuiSurfaceTree.IsVisualProperty(name)) return false;
        if (name is "Background" or "Foreground" or "BorderColor" or "BorderBrush" or
            "color" or "background-color" or "border-color")
            return value.Length == 7 && value[0] == '#' && value[1..].All(Uri.IsHexDigit);
        if (name == "text-align") return value is "left" or "right" or "start" or "end" or "center" or "justify";
        if (name == "FontWeight") return value is "Normal" or "Medium" or "SemiBold" or "Bold" or "ExtraBold";
        if (name == "font-weight") return value is "400" or "500" or "600" or "700" or "800" or "normal" or "bold";
        var pieces = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var compound = name is "Padding" or "Margin" or "CornerRadius" or "BorderThickness" or "BorderWidth"
            or "margin" or "padding" or "border-radius";
        if (compound ? pieces.Length is not (1 or 2 or 4) && !(web && pieces.Length == 3) :
            pieces.Length != 1 && !(name == "gap" && pieces.Length == 2)) return false;
        foreach (var part in pieces)
        {
            var numeric = web && part.EndsWith("px", StringComparison.Ordinal) ? part[..^2] : part;
            if (!double.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ||
                !double.IsFinite(n) || n is < 0 or > 96) return false;
            if (name is "FontSize" or "font-size" && n is < 9 or > 56) return false;
            if (name == "line-height" && (part.EndsWith("px", StringComparison.Ordinal)
                ? n is < 9 or > 80 : n is < 1 or > 4)) return false;
            if (name == "letter-spacing" && n > 12) return false;
        }
        return true;
    }
}

internal sealed record InspectorChange(string Key, PaintRule Rule, string Where, string Before, string After,
    Control? Native = null, BrowseInspectorTarget? Web = null, string? EditId = null,
    InspectorDock.SourceLink? Source = null)
{
    internal string Delta => $"{Rule.Property}    {Before}   →   {After}";
}

internal sealed partial class InspectorDock
{
    private bool _overwrite;
    private bool _forget;
    private int _overlayId;
    private string? _applied;
    private PaintPreset? _imported;
    private static readonly JsonSerializerOptions PresetJson = new()
    { WriteIndented = true, MaxDepth = 10, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    private PaintPreset[] Presets => _target is { Privacy: BrowserTabPrivacy.Standard } target
        ? _library.Current?.Value.Items.Where(p => p.Scope == target.Scope).ToArray() ?? [] : [];
    private PaintPreset? Active => Presets.SingleOrDefault(p => p.Enabled);
    private bool MayPersist => _target is { Privacy: BrowserTabPrivacy.Standard } && _library.Current != null;
    private PaintRule[] Edits => _changes.Where(c => c.Rule.Property != "text")
        .GroupBy(c => (c.Rule.Selector, c.Rule.Property)).Select(g => g.Last().Rule).ToArray();

    private void ResetPaintSelection()
    {
        _imported = null; _applied = null;
        _overwrite = _forget = false;
    }

    private static void ReleaseNativePaint(IEnumerable<InspectorChange> edits)
    {
        foreach (var change in edits.Reverse())
            if (change.Native is { } original && CuiPropertyPresentation.TryGetExisting(original, out var properties))
                properties!.RemoveSource(CuiPropertyLevel.Overlay, change.Key);
    }

    private void PublishEdits()
    {
        var edits = Edits;
        var count = _changes.Count;
        _view.Set("CanUndo", count > 0);
        _view.Set("CanStageInBuild", CanStageInBuild);
        _view.Set("ChangesLabel", count > 0 ? $"Changes · {count}" : "Changes");
        _view.Set("ChangesHint", count == 0 ? "Changes you make in Rules will appear here." :
            "Only your edits are included. Select one to reveal the element.");
        _view.Set("Changes", _changes.AsEnumerable().Reverse().Select(c => new Dictionary<string, object?>
            { ["Key"] = c.Key, ["Location"] = c.Where, ["Delta"] = c.Delta }).ToArray());
        _view.Set("Presets", Presets.Select(p => new Dictionary<string, object?>
        {
            ["Key"] = p.Name, ["Title"] = $"{p.Name}   ·   {p.Rules.Length} style{(p.Rules.Length == 1 ? "" : "s")}" +
                (p.Enabled ? "   ·   Active" : ""), ["Active"] = p.Enabled
        }).ToArray());
        _view.Set("HasActivePaint", Active != null && MayPersist);
        _view.Set("HasImport", _imported != null);
        _view.Set("ShowShare", _imported == null && MayPersist);
        _view.Set("ShowPaintActions", _imported == null && Active != null && MayPersist);
        _view.Set("MayPersist", MayPersist);
        _view.Set("MaySave", MayPersist && (edits.Length > 0 || _imported != null));
        _view.Set("ForgetTitle", _forget ? "Confirm removal" : "Remove preset");
        _view.Set("SaveTitle", _overwrite ? "Replace preset" : _imported != null ? "Import and apply" : "Save preset");
        _view.Set("PaintSummary", !MayPersist ? "Presets are unavailable in private browsing or without local settings." :
            _imported is { } file ? $"Review {file.Name} for {file.Scope}\n" +
                string.Join("\n", file.Rules.Select(r => $"{r.Selector}   {r.Property} = {r.Value}")) :
            _overwrite ? "Replace the existing preset with these styles? Click Replace preset to confirm." :
            _forget ? "Remove the active preset? Its original source will stay intact." :
            $"Save styles for {_target?.Caption}. They apply automatically on this device. Text edits stay in Changes.");
    }

    private async Task ChangeAsync(CancellationToken token)
    {
        if (!Editable || _target == null || Picked is not { } selected) return;
        var selector = selected.Selector;
        var name = _property.Text?.Trim() ?? "";
        var value = _value.Text?.Trim() ?? "";
        if (_target.IsWeb)
        {
            name = name.ToLowerInvariant();
            value = name == "text" ? _value.Text ?? "" : PaintValues.WebValue(name, value);
        }
        else name = selected.Styles.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
        if (!await ApplyRuleAsync(new(selector, name, value), token)) return;
        await CaptureAsync(token);
        var now = _nodes.FirstOrDefault(n => n.Selector == selector);
        if (now != null)
        {
            Select(now.Id, true);
            SelectRule(name);
        }
        Message(name == "text" ? "Text changed on this page. Undo or export it in Changes." :
            "Applied locally. Undo or save the style in Haven Paint.");
    }

    private async Task<bool> ApplyRuleAsync(PaintRule rule, CancellationToken token, bool preset = false)
    {
        var target = _target;
        if (target == null || !Current(_generation)) return false;
        if (_changes.Count >= BrowseInspectorLimits.MaximumEditHistory)
        { Message("Review or undo changes before adding more."); return false; }
        var matches = _nodes.Where(n => n.Selector == rule.Selector).Take(2).ToArray();
        if (matches.Length != 1) { Message("This element changed. Refresh and choose it again."); return false; }
        var node = matches[0];
        if (rule.Property == "text")
        {
            if (rule.Value.Length is < 1 or > BrowseInspectorLimits.MaximumEditTextLength ||
                preset || (target.IsWeb ? WebNode(node.Id) is not { SafeTextTruncated: false, SafeText.Length: > 0 }
                    : !node.Styles.ContainsKey("text")))
            { Message("Choose a short, visible text element."); return false; }
        }
        else if (!PaintValues.Valid(rule, target.IsWeb))
        {
            Message("Use a listed style with a six-digit hex colour, spacing from 0 to 96 or a readable font size.");
            return false;
        }
        var generation = _generation;
        var key = "Haven Paint " + Guid.NewGuid().ToString("N");
        var site = node.Location.Length == 0 || node.Selector.Contains("@" + node.Location, StringComparison.Ordinal)
            ? node.Selector : node.Location + "  ·  " + node.Selector;
        if (target.IsWeb && _web is { } page && target.Browser is { } browser)
        {
            var handle = new BrowseInspectorTarget(page.DocumentId, page.Origin, node.Id, rule.Selector, page.DocumentRevision);
            var response = rule.Property == "text"
                ? await browser.ApplyTextEditAsync(new(handle, rule.Value), token)
                : await browser.ApplyStyleEditAsync(new(handle, BrowseInspectorStyleEditKind.Set, rule.Property, rule.Value), token);
            if (!Current(generation)) return false;
            if (response is not { Status: BrowseInspectorStatus.Ok, Target: { } actual, EditId: { } editId } ||
                actual.DocumentId != page.DocumentId || !SameOrigin(actual.Origin, target.Scope))
            {
                Message(response.Status switch
                {
                    BrowseInspectorStatus.Conflict or BrowseInspectorStatus.StaleSelection or BrowseInspectorStatus.DocumentChanged
                        => "The page has changed. Refresh and select the element again.",
                    BrowseInspectorStatus.Rejected => "Check the CSS value. If the element has individual overrides, edit each separately.",
                    _ => "The page did not accept this change. Check the property and refresh."
                });
                return false;
            }
            var before = response.TextBefore ?? response.StyleBefore?.Value;
            var after = response.TextAfter ?? response.StyleAfter?.Value ?? rule.Value;
            if (rule.Property != "text")
            {
                if (string.IsNullOrEmpty(before))
                    before = node.Styles.TryGetValue(rule.Property, out var computed)
                        ? PaintValues.WebValue(rule.Property, computed) + " (computed)" : "(inherited)";
                else before = PaintValues.WebValue(rule.Property, before);
                after = PaintValues.WebValue(rule.Property, after);
            }
            _web = page with { DocumentRevision = response.DocumentRevision };
            _changes.Add(new(key, rule, site, before ?? "", after, Web: actual, EditId: editId));
        }
        else
        {
            var native = _native?.Nodes.FirstOrDefault(n => n.Id.Value == node.Id);
            if (native?.Declaration == null || !Attached(target, native.Element) ||
                !CuiPropertyPresentation.TryGetExisting(native.Element, out var store) || store == null)
            { Message("Choose an authored element."); return false; }
            var previous = CuiSurfaceTree.VisualProperties(native).GetValueOrDefault(rule.Property);
            var captured = node.Styles.GetValueOrDefault(rule.Property);
            if (previous != captured)
            { Message("That value changed. Refresh before editing it."); return false; }
            token.ThrowIfCancellationRequested();
            try
            {
                var source = preset ? null : BuildLink(native.Element);
                if (!CuiPropertyPresentation.TrySetLiteral(native.Element, rule.Property == "text" ? "Text" : rule.Property, rule.Value, CuiPropertyLevel.Overlay,
                    key, 1000L + ++_overlayId)) { Message("This property is read-only."); return false; }
                _changes.Add(new(key, rule, site, previous ?? "(inherited)", rule.Value, native.Element, Source: source));
            }
            catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException or OverflowException)
            {
                store.RemoveSource(CuiPropertyLevel.Overlay, key);
                Message("That value is not supported for this style.");
                return false;
            }
        }
        return true;
    }

    private static bool Attached(InspectorTarget target, Control element)
    {
        if (!element.IsEffectivelyVisible || !InspectorTarget.Allowed(element)) return false;
        if (ReferenceEquals(target.Root, element)) return true;
        foreach (var ancestor in element.GetVisualAncestors())
        {
            if (ReferenceEquals(ancestor, target.Root)) return true;
            if (ancestor is Control c && !InspectorTarget.Allowed(c)) return false;
        }
        return false;
    }

    private async Task<bool> RevertAsync(int keep, CancellationToken token)
    {
        var generation = _generation;
        while (_changes.Count > keep)
        {
            var last = _changes[^1];
            if (!Current(generation)) return false;
            if (last.Native is { } native)
            {
                if (CuiPropertyPresentation.TryGetExisting(native, out var store))
                    store!.RemoveSource(CuiPropertyLevel.Overlay, last.Key);
            }
            else if (last.Web is { } handle && _target?.Browser is { } browser && _web is { } page &&
                page.DocumentId == handle.DocumentId && last.EditId is { } editId)
            {
                var result = await browser.UndoAsync(new(handle with { DocumentRevision = page.DocumentRevision }, editId), token);
                if (!Current(generation)) return false;
                if (result.Status != BrowseInspectorStatus.Ok)
                {
                    Message("The page has changed. Reload the page to discard its temporary edits.");
                    return false;
                }
                _web = page with { DocumentRevision = result.DocumentRevision };
            }
            else return false;
            _changes.RemoveAt(_changes.Count - 1);
        }
        return true;
    }

    private async Task UndoAsync(bool all, CancellationToken token)
    {
        if (_changes.Count == 0 || !await RevertAsync(all ? 0 : _changes.Count - 1, token)) return;
        await CaptureAsync(token);
        Message(Active != null ? "Reverted locally. Turn off the preset in Haven Paint to stop reapplying it." : "Change undone.");
    }

    private string ChangesText()
    {
        if (_changes.Count == 0) return "";
        return $"9to1 changes · {_target?.Caption}\n\n" + string.Join("\n\n", _changes.Select(c =>
            $"{c.Where}\nProperty  {c.Rule.Property}\nBefore    {c.Before}\nAfter     {c.After}"));
    }

    private async Task CopyAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || _window.Clipboard is not { } clipboard)
        { Message("Nothing to copy."); return; }
        await clipboard.SetTextAsync(text);
        Message("Copied to clipboard.");
    }

    private async Task ExportAsync(string contents, string name, CancellationToken token)
    {
        if (_target == null || contents.Length == 0 || !_window.StorageProvider.CanSave)
        { Message("No export is available."); return; }
        var generation = _generation;
        using var file = await _window.StorageProvider.SaveFilePickerAsync(new()
        { Title = "Save a copy", SuggestedFileName = name, ShowOverwritePrompt = true });
        if (file == null || !Current(generation) || !await _authorise(token) || !Current(generation)) return;
        var bytes = Encoding.UTF8.GetBytes(contents);
        await using var output = await file.OpenWriteAsync();
        if (output.CanSeek) output.SetLength(0);
        await output.WriteAsync(bytes, token);
        await output.FlushAsync(token);
        Message("Export saved.");
    }

    private async Task ImportAsync(CancellationToken token)
    {
        var generation = _generation;
        if (!MayPersist || !_window.StorageProvider.CanOpen) return;
        var files = await _window.StorageProvider.OpenFilePickerAsync(new()
        { Title = "Import Haven Paint", AllowMultiple = false, FileTypeFilter = [new("Haven Paint") { Patterns = ["*.json"] }] });
        using var file = files.FirstOrDefault();
        if (file == null || !Current(generation)) return;
        await using var input = await file.OpenReadAsync();
        var bytes = new byte[65537];
        var count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: token);
        if (!Current(generation)) return;
        PaintPreset? data;
        try { data = count < bytes.Length ? JsonSerializer.Deserialize<PaintPreset>(bytes.AsSpan(0, count), PresetJson) : null; }
        catch (JsonException) { data = null; }
        if (data == null || !PaintLibrary.ValidPreset(data) || data.Scope != _target?.Scope)
        { Message("Choose a valid style preset for this site or app. No changes were made."); return; }
        _imported = data with { Enabled = false };
        _presetName.Text = data.Name;
        _overwrite = false;
        Message("Check each rule before applying it.");
    }

    private async Task<bool> StorePresetsAsync(PaintPreset[] items, CancellationToken token)
    {
        if (_library.Current is not { } current || !MayPersist) return false;
        var generation = _generation;
        var saved = await _library.SaveAsync(current, new(items), token);
        if (!Current(generation)) return false;
        if (saved.Saved) return true;
        Message(saved.Message ?? "Couldn’t save this preset.");
        return false;
    }

    private async Task PaintActionAsync(string command, string? parameter, CancellationToken token)
    {
        if (_target is not { } target) return;
        if (command == "inspect.reveal")
        {
            var rule = _changes.FirstOrDefault(c => c.Key == parameter)?.Rule;
            if (rule == null) return;
            SwitchTab("Inspector");
            Select(_nodes.FirstOrDefault(r => r.Selector == rule.Selector)?.Id, true);
            RevealSelected(false);
            return;
        }
        if (command == "inspect.exportText") { await ExportAsync(ChangesText(), "9to1 changes.txt", token); return; }
        if (command == "inspect.copyText") { await CopyAsync(ChangesText()); return; }
        if (command == "inspect.saveOpen")
        {
            SwitchTab("Paint");
            Dispatcher.UIThread.Post(() =>
            {
                if (Visible && _tab == "Paint" && Current(_generation)) _presetName.Focus();
            }, DispatcherPriority.Loaded);
            return;
        }
        if (!MayPersist || _library.Current is not { Value: { } library }) return;
        if (command == "inspect.export" && Active is { } export)
        { await ExportAsync(JsonSerializer.Serialize(export with { Enabled = false }, PresetJson), "Haven Paint.json", token); return; }
        if (command == "inspect.dismissImport")
        {
            _imported = null;
            _presetName.Text = Active?.Name ?? "";
            _overwrite = false;
            return;
        }
        if (command == "inspect.import") { await ImportAsync(token); return; }
        if (command == "inspect.forget" && !_forget) { _forget = true; return; }
        if (command is "inspect.disable" or "inspect.forget")
        {
            if (Active is not { } active) return;
            var items = library.Items.Where(p => command != "inspect.forget" || p != active)
                .Select(p => p == active ? p with { Enabled = false } : p).ToArray();
            if (!await StorePresetsAsync(items, token)) return;
            _forget = false; _applied = null;
            if (await RevertAsync(0, token)) { await CaptureAsync(token); Message("Haven Paint is off here."); }
            return;
        }
        _forget = false;
        PaintPreset preset;
        if (command == "inspect.save")
        {
            var name = _presetName.Text?.Trim();
            if (string.IsNullOrWhiteSpace(name)) { Message("Name your preset first."); return; }
            preset = new(target.Scope, name, _imported?.Rules ?? Edits, true);
            if (!PaintLibrary.ValidPreset(preset)) { Message("Apply a supported style before saving."); return; }
            if (!_overwrite && Presets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            { _overwrite = true; return; }
        }
        else if (command == "inspect.preset" && Presets.FirstOrDefault(p => p.Name == parameter) is { } selected)
            preset = selected with { Enabled = true };
        else return;

        var apply = command == "inspect.preset" || _imported != null;
        if (apply && !MatchesCurrentPage(preset))
        { Message("This page is missing one or more preset targets. Refresh the snapshot first."); return; }
        var updated = library.Items.Where(p => p.Scope != preset.Scope || !p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Scope == preset.Scope && p.Enabled ? p with { Enabled = false } : p).Append(preset).ToArray();
        if (apply && !await ApplyPresetAsync(preset, token)) return;
        if (!await StorePresetsAsync(updated, token))
        {
            if (apply) await RevertAsync(0, token);
            return;
        }
        _presetName.Text = preset.Name;
        _overwrite = false; _imported = null; _applied = preset.Name;
        Message("Preset active on this device.");
    }

    private bool MatchesCurrentPage(PaintPreset preset) =>
        preset.Rules.All(rule => _nodes.Count(row => row.Selector == rule.Selector) == 1);

    private async Task<bool> ApplyPresetAsync(PaintPreset preset, CancellationToken token)
    {
        if (!MatchesCurrentPage(preset) || !await RevertAsync(0, token)) return false;
        await CaptureAsync(token);
        foreach (var rule in preset.Rules)
        {
            if (await ApplyRuleAsync(rule, token, preset: true)) continue;
            await RevertAsync(0, token);
            return false;
        }
        await CaptureAsync(token);
        _applied = preset.Name;
        return true;
    }

    private Task TryRestorePaintAsync() => RunAsync(async token =>
    {
        if (!_libraryRead)
        {
            await _library.RestoreAsync(token);
            _libraryRead = true;
        }
        if (_closing || _operationCount != 1 || _locate() is not { Privacy: BrowserTabPrivacy.Standard } target ||
            _library.Current?.Value.Items.FirstOrDefault(p => p.Enabled && p.Scope == target.Scope) is not { } preset ||
            _target?.Same(target) == true && (_changes.Count > 0 || _applied != null)) return;
        if (!await _authorise(token) || !target.Same(_locate())) return;
        _target = target;
        RecoverEdits(target);
        if (_changes.Count > 0) return;
        await CaptureAsync(token);
        if (_target?.Same(target) == true && MatchesCurrentPage(preset))
            await ApplyPresetAsync(preset, token);
        if (Visible) Update();
    });
}
#endif
