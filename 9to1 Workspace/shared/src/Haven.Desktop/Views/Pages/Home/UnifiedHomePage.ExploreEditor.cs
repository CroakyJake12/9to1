using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    private NewTabLayoutPreference? _exploreDraft;
    private readonly List<NewTabLayoutPreference> _exploreUndo = [], _exploreRedo = [];
    private bool _exploreConflict, _publishingExplore;
    private readonly Image _clockDrawing = new();
    private readonly Dictionary<string, NewTabBackgroundImageCandidate> _draftImages = new(StringComparer.Ordinal);

    private void RegisterExplorePreview()
    {
        _loader.BindAuthoredControl("explore-analogue", _ => _clockDrawing);
        if (_newTabClock is null) return;
        _newTabEditor.PropertyChanged += OnExploreSettingChanged;
        AddHandler(PointerPressedEvent, BeginExploreGesture, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, UpdateExploreGesture, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, ReleaseExploreGesture, RoutingStrategies.Tunnel, handledEventsToo: true);
        DetachedFromVisualTree += ExploreDetached;
    }

    private void DetachExplorePreview()
    {
        _newTabEditor.PropertyChanged -= OnExploreSettingChanged;
        RemoveHandler(PointerPressedEvent, BeginExploreGesture);
        RemoveHandler(PointerMovedEvent, UpdateExploreGesture);
        RemoveHandler(PointerReleasedEvent, ReleaseExploreGesture);
        DetachedFromVisualTree -= ExploreDetached;
        EndClockResize();
        EndSectionDrag();
    }

    private void StartExplorePreview()
    {
        _exploreDraft = _newTabSavedLayout!.Layout;
        _exploreUndo.Clear();
        _exploreRedo.Clear();
        _exploreConflict = false;
        _newTabEditorStatus = null;
        _railBindings.ShowEditor(true);
        RefreshExploreGeometry();
        PublishNewTabLayout();
    }

    private void ClearPreviewImages()
    {
        foreach (var image in _draftImages.Values) image.Dispose();
        _draftImages.Clear();
    }

    private void RefreshExploreGeometry()
    {
        var width = InterfaceWidth(Bounds.Width);
        var height = InterfaceWidth(Bounds.Height);
        var side = IsNewTabCustomising && width >= 700;
        var panel = side ? width >= 960 ? 364 : 320 : 0;
        var below = IsNewTabCustomising && !side ? (int)Math.Clamp(height * .5, 174, 344) : 0;
        var previewWidth = width - panel - (!IsNewTabCustomising && width >= 820 ? 246 : 0);
        var shortPage = height - below < 665;
        var top = IsNewTabCustomising ? shortPage ? 4 : 46 :
            (int)Math.Clamp((height - 503) * .3, 6, 178);
        _railBindings.Set("newTab.hostColumns", $"1fr {panel}");
        _railBindings.Set("newTab.hostRows", $"Auto Auto 1fr Auto {below}");
        _railBindings.Set("newTab.editorColumn", side ? 1 : 0);
        _railBindings.Set("newTab.editorRow", side ? 0 : 4);
        _railBindings.Set("newTab.editorSpan", side ? 5 : 1);
        _railBindings.Set("newTab.clockTracks", IsNewTabCustomising ? "34 Auto 34" : "0 Auto 0");
        _railBindings.Set("newTab.heroMargin", $"0 {top} 0 0");
        _railBindings.Set("newTab.blockSpacing", shortPage ? "0 0 0 20" : "0 0 0 30");
        _railBindings.Set("newTab.greetingSpacing", shortPage ? "0 0 0 24" : "0 0 0 38");
        _railBindings.Set("newTab.searchSpacing", shortPage ? "0 0 0 32" : "0 0 0 48");
        UpdateModeMetrics(previewWidth - (width < 820 ? 44 : 74));
    }

    private void UpdateModeMetrics(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return;
        var compact = width < 515;
        _railBindings.Set("newTab.modePadding", compact ? "11 7" : "16 8");
        _railBindings.Set("newTab.modeLabels", width >= 304);
        var shortPrompt = width < 455;
        _compactSearchPrompt = shortPrompt;
        UpdateSearchPrompt();
        _railBindings.Set("newTab.WebLabel", compact ? "Web" : "Web Search");
        _railBindings.Set("newTab.AskLabel", "Ask AI");
        _railBindings.Set("newTab.ContentLabel", compact ? "Content" : "Search Your Content");
    }

    private void PaintExploreClock(DateTimeOffset now)
    {
        if (_newTabClock is null) return;
        var layout = EffectiveNewTabLayout;
        var analogue = layout.ClockStyle == ExploreClock.Analogue;
        var size = layout.ClockSize switch { ExploreClockSize.Small => 46d, ExploreClockSize.Large => 88d, _ => 68d };
        var space = InterfaceWidth(_newTabHero?.Bounds.Width ?? Bounds.Width);
        if (space > 0) size = Math.Min(size, Math.Max(26, Math.Max(100, space - (IsNewTabCustomising ? 68 : 0)) / (layout.TwelveHour ? 5.55 : 3.8)));
        Set(_newTabTime, "IsVisible", !analogue);
        Set(_clockDrawing, "IsVisible", analogue);
        Set(_newTabDate, "IsVisible", layout.ShowDate);
        Set(_greeting, "IsVisible", layout.ShowGreeting);
        if (analogue)
        {
            var diameter = Math.Round(size * 1.82 * _interfaceScale);
            Set(_clockDrawing, "Width", diameter);
            Set(_clockDrawing, "Height", diameter);
            var primary = _clockDrawing.TryFindResource("CuiTextBrush", out var ink) && ink is IBrush text ? text : Brushes.Gray;
            var accent = _clockDrawing.TryFindResource("CuiAccentTextForegroundBrush", out var color) && color is IBrush hue ? hue : primary;
            _clockDrawing.Source = DrawAnalogue(now, primary, accent);
            Avalonia.Automation.AutomationProperties.SetName(_clockDrawing, now.ToString("t", CultureInfo.CurrentCulture));
            return;
        }
        var stacked = layout.ClockStyle == ExploreClock.Stacked;
        var hour = now.ToString(layout.TwelveHour ? "%h" : "HH", CultureInfo.CurrentCulture);
        var suffix = layout.TwelveHour ? now.ToString(" tt", CultureInfo.CurrentCulture) : string.Empty;
        Set(_newTabTime, "FontSize", size * (stacked ? .80 : 1) * _interfaceScale);
        Set(_newTabTime, "Text", hour + (stacked ? "\n" : ":") + now.ToString("mm", CultureInfo.CurrentCulture) + suffix);
    }

    private static DrawingImage DrawAnalogue(DateTimeOffset now, IBrush ink, IBrush accent)
    {
        var drawing = new DrawingGroup();
        var centre = new Point(60, 60);
        static Point At(double hours, double radius)
        {
            var angle = hours * Math.PI / 6;
            return new(60 + radius * Math.Sin(angle), 60 - radius * Math.Cos(angle));
        }
        using (var context = drawing.Open())
        {
            context.DrawEllipse(null, new Pen(ink, 2), centre, 57, 57);
            for (var index = 0; index < 12; index++)
                context.DrawLine(new Pen(ink, index % 3 == 0 ? 3 : 1.5, lineCap: PenLineCap.Round),
                    At(index, index % 3 == 0 ? 44 : 48), At(index, 51));
            context.DrawLine(new Pen(ink, 5, lineCap: PenLineCap.Round), centre, At(now.Hour + now.Minute / 60d, 26));
            context.DrawLine(new Pen(accent, 3, lineCap: PenLineCap.Round), centre, At(now.Minute / 5d, 40));
            context.DrawEllipse(accent, null, centre, 4, 4);
        }
        return new DrawingImage(drawing) { Viewbox = new Rect(0, 0, 120, 120) };
    }

    private static void RememberPreview(List<NewTabLayoutPreference> history, NewTabLayoutPreference value)
    {
        if (history.Count == 48) history.RemoveAt(0);
        history.Add(value);
    }

    private void PreviewExplore(NewTabLayoutPreference next)
    {
        if (_exploreDraft is not { } previous || _exploreConflict || next == previous) return;
        RememberPreview(_exploreUndo, previous);
        _exploreRedo.Clear();
        _exploreDraft = next.Validate();
        _newTabEditorStatus = null;
        PublishNewTabLayout();
    }

    private void StepExploreHistory(List<NewTabLayoutPreference> from, List<NewTabLayoutPreference> to)
    {
        if (from.Count == 0 || _exploreDraft is not { } current || _exploreConflict) return;
        RememberPreview(to, current);
        _exploreDraft = from[^1];
        from.RemoveAt(from.Count - 1);
        _newTabEditorStatus = null;
        PublishNewTabLayout();
    }

    private void MoveExploreSection(string section, int delta)
    {
        if (_exploreDraft is not { } draft || !CanChangeNewTabLayout) return;
        var index = draft.Sections.IndexOf(section);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= draft.Sections.Length || next == index) return;
        PreviewExplore(draft with { Sections = draft.Sections.RemoveAt(index).Insert(next, section) });
    }

    private async Task SaveExploreAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (_exploreDraft is not { } preview || _newTabSavedLayout is not { } before ||
            _newTabLayoutPreferences is not { } owner || _exploreConflict || !CanChangeNewTabLayout) return;
        if (preview == before.Layout) { CloseNewTabCustomisation(); return; }
        _newTabLayoutSaving = true;
        _newTabEditorStatus = "Saving…";
        PublishNewTabLayout();
        try
        {
            if (preview.BackgroundImageId is { } imageId && _draftImages.TryGetValue(imageId, out var pending))
            {
                var assets = owner.Assets ?? throw new InvalidDataException("The background store is unavailable.");
                var adopted = await original.AwaitAsync(assets.AdoptAsync(pending, token));
                if (adopted != imageId) throw new InvalidDataException("Background image changed during save.");
            }
            if (!original.IsAcceptedPublicationCurrent) return;
            var result = await original.AwaitAsync(owner.SaveAsync(before, preview, token));
            if (!original.IsAcceptedPublicationCurrent) return;
            _newTabSavedLayout = result.Current;
            if (!result.Saved)
            {
                _exploreConflict = true;
                _newTabEditorStatus = "Another tab saved a different layout. Reload it before editing again.";
                return;
            }
            await RefreshSavedNewTabImageAsync(original, token);
            if (original.IsAcceptedPublicationCurrent) CloseNewTabCustomisation();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            _newTabEditorStatus = error is UnauthorizedAccessException
                ? "Check profile and storage access in Settings before saving."
                : "Couldn’t save Explore. Your preview is still here.";
        }
        finally
        {
            _newTabLayoutSaving = false;
            if (original.IsAcceptedPublicationCurrent) PublishNewTabLayout();
        }
    }

    private void PublishExploreOptions(NewTabLayoutPreference layout)
    {
        PaintExploreClock(DateTimeOffset.Now);
        for (var index = 0; index < layout.Sections.Length; index++)
            _railBindings.Set("newTab." + layout.Sections[index] + "Row", index);
        RefreshNewTabSearchActions();
        if (_exploreDraft is null) return;
        _publishingExplore = true;
        try
        {
            _newTabEditor.Set("DateVisible", layout.ShowDate);
            _newTabEditor.Set("GreetingVisible", layout.ShowGreeting);
            _newTabEditor.Set("ClockVisible", layout.ShowClock);
            _newTabEditor.Set("ShortcutsVisible", layout.ShowShortcuts);
            _newTabEditor.Set("SuggestionsVisible", layout.ShowSuggestions);
            foreach (var face in Enum.GetValues<ExploreClock>()) _newTabEditor.Set(face.ToString(), layout.ClockStyle == face);
            foreach (var size in Enum.GetValues<ExploreClockSize>()) _newTabEditor.Set(size.ToString(), layout.ClockSize == size);
            _newTabEditor.Set("FormatVisible", layout.ClockStyle != ExploreClock.Analogue);
            _newTabEditor.Set("Twelve", layout.TwelveHour);
            _newTabEditor.Set("TwentyFour", !layout.TwelveHour);
            _newTabEditor.Set("CanUndo", CanChangeNewTabLayout && _exploreUndo.Count > 0 && !_exploreConflict);
            _newTabEditor.Set("CanRedo", CanChangeNewTabLayout && _exploreRedo.Count > 0 && !_exploreConflict);
            _newTabEditor.Set("HasConflict", _exploreConflict);
            _newTabEditor.Set("CanCancel", !NewTabLayoutBusy && !ShortcutSurfaceOpen);
            _newTabEditor.Set("SaveAllowed", CanChangeNewTabLayout && !_exploreConflict && !ShortcutSurfaceOpen);
            _newTabEditor.Set("OrderedSections", layout.Sections.Select((key, index) =>
            {
                var name = key switch { "search" => "Search", "clock" => "Clock", "greeting" => "Greeting", _ => "Shortcuts" };
                return new Dictionary<string, object?>
                {
                    ["Key"] = key, ["Name"] = name,
                    ["MoveLabel"] = "Move " + name, ["Earlier"] = "Move " + name + " up", ["Later"] = "Move " + name + " down",
                    ["CanEarlier"] = index > 0 && CanChangeNewTabLayout, ["CanLater"] = index < 3 && CanChangeNewTabLayout
                };
            }).ToArray());
        }
        finally { _publishingExplore = false; }
    }

    private void OnExploreSettingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_publishingExplore || _exploreDraft is not { } draft || !CanChangeNewTabLayout ||
            args.PropertyName is not { } key || _newTabEditor.Get(key) is not bool value) return;
        PreviewExplore(key switch
        {
            "ClockVisible" => draft with { ShowClock = value },
            "DateVisible" => draft with { ShowDate = value },
            "GreetingVisible" => draft with { ShowGreeting = value },
            "SuggestionsVisible" => draft with { ShowSuggestions = value },
            "ShortcutsVisible" => draft with { ShowShortcuts = value },
            _ => draft
        });
    }
}
