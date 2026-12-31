using Avalonia.Controls;
using Avalonia.Input;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using CakeOS.Cui.Themes.Fonts;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal LocalFontLibrary? FontLibrary { get; init; }
    private sealed record FontDraft(string? Heading, string? Body, string? Code)
    {
        public static FontDraft From(CuiThemePreferenceSnapshot snapshot) => new(
            snapshot.Accessibility.HeadingFontFamilyOverride, snapshot.Accessibility.InterfaceFontFamilyOverride,
            snapshot.Accessibility.CodeFontFamilyOverride);
        public string? Choice(string role) => role switch { "Heading" => Heading, "Body" => Body, _ => Code };
    }

    private static readonly FontDraft DefaultFonts = new(null, null, null);
    private CuiThemePreferenceSnapshot? _fontsOpening;
    private FontDraft _fontDraft = DefaultFonts;
    private string _fontSlot = "Heading";
    private string _fontScope = "All";
    private readonly TextBox _fontQuery;
    private string _fontNotice = "";
    private bool _fontSaving, _fontImporting, _managingFonts;
    private int _fontPage;
    private const int FontPageSize = 10;
    private CuiFontFamilyInfo[] _fontOptions = [];
    private bool CanEditFonts => IsAlive && _active && _category == "fonts" && !_unavailable && !IsBusy &&
        !_fontSaving && !_fontImporting && _fontsOpening is not null;
    private bool FontDraftChanged => _fontsOpening is { } saved && FontDraft.From(saved) != _fontDraft;
    private bool FontConflict => _fontsOpening is { } saved &&
        (saved.ScopeId != _source.Current.ScopeId || saved.Revision != _source.Current.Revision);
    private bool HasMoreFonts => _fontOptions.Length > (_fontPage + 1) * FontPageSize;

    private void RegisterFontSettings()
    {
        _fontQuery.TextChanged += (_, _) =>
        {
            if (!CanEditFonts) return;
            _fontPage = 0;
            PublishFamilies();
        };
        _fontQuery.KeyDown += (_, args) =>
        {
            if (!CanEditFonts) return;
            if (args.Key == Key.Escape && _fontQuery.Text?.Length > 0) _fontQuery.Text = "";
            else if (args.Key == Key.Enter && _fontOptions.Length == 1) PickFont(_fontOptions[0]);
            else return;
            args.Handled = true;
        };
    }

    private void ReloadFontDraft()
    {
        _fontsOpening = _source.Current;
        _fontDraft = FontDraft.From(_fontsOpening);
        _fontNotice = "";
    }

    private bool FontActionAvailable(string command) => CanEditFonts && (command switch
    {
        "Fonts.Save" => FontDraftChanged && !FontConflict,
        "Fonts.Import" => FontLibrary?.CanImport == true,
        "Fonts.Default" => _fontDraft != DefaultFonts,
        "Fonts.Revert" => FontDraftChanged || FontConflict,
        "Fonts.Next" => HasMoreFonts,
        "Fonts.Previous" => _fontPage > 0,
        "Fonts.Settings" or "Fonts.Manage" or "Fonts.Role" or "Fonts.Family" or "Fonts.All" or "Fonts.Installed" or "Fonts.Added" or "Fonts.Refresh" => true,
        _ => false
    });

    private ValueTask DispatchFonts(string command, object? parameter, CancellationToken token)
    {
        if (!FontActionAvailable(command)) return ValueTask.CompletedTask;
        switch (command)
        {
            case "Fonts.Role" when parameter is string role && role is "Heading" or "Body" or "Code":
                _fontSlot = role;
                _managingFonts = true;
                break;
            case "Fonts.Manage":
                _managingFonts = true;
                break;
            case "Fonts.Settings":
                _managingFonts = false;
                break;
            case "Fonts.Family" when parameter is string key:
                if (_fontOptions.Skip(_fontPage * FontPageSize).Take(FontPageSize).FirstOrDefault(item => item.Name == key) is { } family)
                    PickFont(family);
                return ValueTask.CompletedTask;
            case "Fonts.Next": _fontPage++; break;
            case "Fonts.Previous": _fontPage--; break;
            case "Fonts.Default": _fontDraft = DefaultFonts; _fontNotice = ""; break;
            case "Fonts.Revert": ReloadFontDraft(); break;
            case "Fonts.Refresh":
                CuiFontLibrary.RefreshInstalledFonts();
                _source.Context.RefreshFontResources();
                _fontNotice = "Font list refreshed.";
                break;
            case "Fonts.Save": return new(SaveFontsAsync(token));
            case "Fonts.Import": return new(RunAuthorizedAsync(ImportFontAsync, token));
            case "Fonts.All": case "Fonts.Installed": case "Fonts.Added":
                _fontScope = command["Fonts.".Length..];
                _fontPage = 0;
                break;
        }
        RefreshFontSettings();
        return ValueTask.CompletedTask;
    }

    private void PickFont(CuiFontFamilyInfo face)
    {
        if (face.Name.Length > 128 || !CuiFontLibrary.TryGetFamily(face.Name, out var current) || !ReferenceEquals(current, face)) return;
        var name = face.Name;
        _fontDraft = _fontSlot switch
        {
            "Heading" => _fontDraft with { Heading = name },
            "Body" => _fontDraft with { Body = name },
            _ => _fontDraft with { Code = name }
        };
        _managingFonts = false;
        _fontNotice = "Review your preview and choose Apply fonts.";
        RefreshFontSettings();
    }

    private async Task SaveFontsAsync(CancellationToken token)
    {
        if (_fontsOpening is not { } saved || !CanEditFonts) return;
        _fontSaving = true;
        try
        {
            RefreshFontSettings();
            var result = await _source.SaveFontsAsync(saved, _fontDraft.Heading, _fontDraft.Body, _fontDraft.Code,
                (change, lifetime) => DispatchAsync("ApplyHomeAppearance", change, lifetime).AsTask(), token);
            if (!IsAlive) return;
            if (result.Succeeded)
            {
                _fontsOpening = null;
                _fontNotice = "Fonts saved for this profile.";
            }
            else _fontNotice = result.Diagnostic ?? "Couldn’t save these fonts. Review your choices and try again.";
        }
        finally
        {
            _fontSaving = false;
            if (IsAlive) RefreshFontSettings();
        }
    }

    private void RefreshFontSettings()
    {
        if (_category != "fonts") return;
        var visible = _active && IsAlive && !_unavailable && _source.Current.ScopeId != "presentation-only";
        if (visible && !_fontSaving && (_fontsOpening is null || FontConflict && !FontDraftChanged))
        {
            _fontsOpening = _source.Current;
            _fontDraft = FontDraft.From(_fontsOpening);
        }
        var notice = !visible ? "" : _fontImporting ? "Adding font…" : _fontSaving ? "Saving fonts…" :
            FontConflict ? "Appearance changed. Reload saved fonts to start again." :
            _managingFonts && FontLibrary?.Problems.Count > 0 ? "Some added fonts could not load. Your files have been kept." :
            _fontNotice;
        _bindings.Set("FontsNotice", notice.Length != 0 ? notice :
            "These fonts apply to the interface. Your documents keep their own formatting.");
        _bindings.Set("FontSettingsTab", !_managingFonts);
        _bindings.Set("ManageFontsTab", _managingFonts);
        _bindings.Set("FontShowImport", _managingFonts && FontLibrary?.CanImport == true);
        _bindings.Set("FontCanImport", FontActionAvailable("Fonts.Import"));
        _bindings.Set("FontCanSave", FontActionAvailable("Fonts.Save"));
        _bindings.Set("FontCanRevert", FontActionAvailable("Fonts.Revert"));
        _bindings.Set("FontRevertLabel", FontConflict ? "Reload saved fonts" : "Cancel");
        _bindings.Set("FontCanReset", FontActionAvailable("Fonts.Default"));
        _bindings.Set("FontSelectLabel", "Choose a font for " + _fontSlot.ToLowerInvariant() + " text");
        _bindings.Set("FontCanFilter", CanEditFonts);
        var sources = FontLibrary?.IsLoaded == true ? new[] { "All", "Installed", "Added" } : new[] { "All", "Installed" };
        if (!sources.Contains(_fontScope)) _fontScope = "All";
        HomeSettingsInputs.SetChoices(_bindings, "FontSources", sources.Select(source =>
            new Dictionary<string, object?>
            {
                ["Name"] = source == "Added" ? "Added to 9to1" : source,
                ["Target"] = "Fonts." + source,
                ["IsSelected"] = _fontScope == source
            }).ToArray());
        if (!visible)
        {
            _bindings.Set("FontRoles", Array.Empty<object>());
            _bindings.Set("FontFamilies", Array.Empty<object>());
            return;
        }
        _bindings.Set("FontRoles", new[]
        {
            Preview("Heading", "A new perspective", 19d, 750),
            Preview("Body", "Every idea starts with a question.", 14d, 500),
            Preview("Code", "sum = 12 + 30", 14d, 500)
        });
        if (_managingFonts) PublishFamilies();
    }

    private static string DefaultFor(string role) =>
        role == "Code" ? CuiFontLibrary.DefaultCodeName : CuiFontLibrary.DefaultFamilyName;

    private Dictionary<string, object?> Preview(string role, string text, double size, int weight)
    {
        var name = _fontDraft.Choice(role) ?? DefaultFor(role);
        var available = CuiFontLibrary.TryGetFamily(name, out var family);
        var display = available ? name : name + " (unavailable)";
        return new()
        {
            ["Key"] = role, ["Label"] = role, ["Active"] = role == _fontSlot, ["Name"] = display,
            ["Accessible"] = $"{role}, {display}", ["Preview"] = family?.Name ?? DefaultFor(role),
            ["Weight"] = weight, ["Size"] = size, ["Sample"] = text, ["CanChoose"] = CanEditFonts
        };
    }

    private void PublishFamilies()
    {
        var query = _fontQuery.Text?.Trim() ?? "";
        _fontOptions = CuiFontLibrary.GetFamilies()
            .Where(face => face.Name.Length <= 128 || DebugPreferences?.Current?.Value.Enabled == true)
            .Where(face => _fontScope == "All" || (_fontScope == "Added" ? face.Origin == CuiFontOrigin.Local :
                face.Origin == CuiFontOrigin.Installed))
            .Where(face => face.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                face.Aliases.Any(alias => alias.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();
        _fontPage = Math.Clamp(_fontPage, 0, Math.Max(0, (_fontOptions.Length - 1) / FontPageSize));
        var start = _fontPage * FontPageSize;
        var selected = _fontDraft.Choice(_fontSlot) ?? DefaultFor(_fontSlot);
        _bindings.Set("FontFamilies", _fontOptions.Skip(start).Take(FontPageSize).Select(face =>
        {
            var origin = face.Origin switch { CuiFontOrigin.BuiltIn => "Included", CuiFontOrigin.Installed => "Installed", _ => "Added" };
            var canUse = face.Name.Length <= 128;
            return new Dictionary<string, object?>
            {
                ["Id"] = face.Name, ["Name"] = face.Name, ["Source"] = origin, ["CanChoose"] = CanEditFonts && canUse,
                ["Accessible"] = $"{face.Name}, {origin}, choose for {_fontSlot.ToLowerInvariant()} text",
                ["Active"] = string.Equals(selected, face.Name, StringComparison.OrdinalIgnoreCase),
                ["Hint"] = canUse ? $"{face.Name} · {origin}" : "This family name is too long for an interface preference."
            };
        }).ToArray());
        _bindings.Set("FontsEmpty", _fontOptions.Length == 0);
        _bindings.Set("FontListEmpty", _fontScope == "Added" && query.Length == 0 ?
            "Use Add font to make a local font available across 9to1." : "No matching fonts.");
        _bindings.Set("FontHasPages", _fontOptions.Length > FontPageSize);
        _bindings.Set("FontHasNext", HasMoreFonts);
        _bindings.Set("FontHasPrevious", _fontPage > 0);
        _bindings.Set("FontRange", $"{start + 1}–{Math.Min(start + FontPageSize, _fontOptions.Length)} of {_fontOptions.Length}");
    }
}
