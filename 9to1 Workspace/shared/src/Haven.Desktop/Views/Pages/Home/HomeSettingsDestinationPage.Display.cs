using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private bool _applyingDisplayBindings;
    private Task _displaySave = Task.CompletedTask;

    private void AttachLiveDisplay()
    {
        if (_bindings.Get("ContentWidthValue") is double width) ShowWidthChoice(width);
        _bindings.Set("HomeDisplaySaveFailed", false);
        _bindings.Set("HomeDisplaySaveAction", "Retry saving display settings");
        _bindings.Set("HomeDisplayStatus", "Changes preview immediately and save when you finish adjusting.");
        _bindings.PropertyChanged += OnDisplayDraftChanged;
        AddHandler(PointerReleasedEvent, OnDisplayPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnDisplayPointerWheelChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnDisplayKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnDisplayFocusLost, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDisplayDraftChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == "ContentWidthValue" && _bindings.Get("ContentWidthValue") is double width)
        {
            ShowWidthChoice(width);
            return;
        }
        if (_applyingDisplayBindings || !_active || !IsAlive || IsBusy || _unavailable ||
            args.PropertyName is not ("HomeBrightness" or "HomeColourContrast" or "HomeBackgroundTint") ||
            _bindings.Get("HomeDisplayLevelsAvailable") is not true) return;
        if (_bindings.Get("HomeCanApplyLevels") is not true)
        {
            _source.EndDisplayPreview(this);
            return;
        }
        if (_source.TryPreviewDisplay(this, _bindings.Get("HomeDisplayTarget"), _bindings))
        {
            _bindings.Set("HomeDisplaySaveFailed", false);
            _bindings.Set("HomeDisplayStatus", "Preview · saved when you finish adjusting");
        }
    }

    private void CommitWidthGesture(object? source)
    {
        if (source is not Visual visual || !CanSetContentWidth || _category != "layout") return;
        var slider = visual.GetVisualAncestors().Prepend(visual).OfType<Slider>()
            .FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == "settings-content-width");
        if (slider is null || !double.IsFinite(slider.Value)) return;
        var option = (ConversationWidth)(int)Math.Clamp(Math.Round(slider.Value), 0, 2);
        _ = SetContentWidthAsync(option.ToString(), default);
    }

    private static bool IsDisplaySlider(object? source)
    {
        if (source is not Visual visual) return false;
        return visual.GetVisualAncestors().Prepend(visual).OfType<Slider>()
            .Any(slider => AutomationProperties.GetAutomationId(slider) is "home-brightness" or "home-colour-contrast"
                or "home-background-tint" or "settings-background-tint");
    }

    private void OnDisplayPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (IsDisplaySlider(args.Source)) CommitDisplayGesture();
        else CommitWidthGesture(args.Source);
    }

    private void OnDisplayPointerWheelChanged(object? sender, PointerWheelEventArgs args)
    {
        if (IsDisplaySlider(args.Source)) CommitDisplayGesture();
        else CommitWidthGesture(args.Source);
    }

    private void OnDisplayFocusLost(object? sender, RoutedEventArgs args)
    {
        if (IsDisplaySlider(args.Source)) CommitDisplayGesture();
        else CommitWidthGesture(args.Source);
    }

    private void OnDisplayKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
        if (IsDisplaySlider(args.Source)) CommitDisplayGesture();
        else CommitWidthGesture(args.Source);
    }

    private void CommitDisplayGesture()
    {
        if (!_displaySave.IsCompleted || IsActionAvailable("ApplyHomeAppearance") != true ||
            _bindings.Get("HomeDisplayLevelsAvailable") is not true ||
            _bindings.Get("HomeCanApplyLevels") is not true || _bindings.Get("HomeDisplayTarget") is not { } target) return;
        _displaySave = SaveDisplayGestureAsync(target);
    }

    private async Task SaveDisplayGestureAsync(object target)
    {
        _bindings.Set("HomeDisplayStatus", "Saving display settings…");
        var previousWrite = LastWrite;
        try
        {
            // Use the same admitted, revision-scoped write as the other appearance
            // controls. Preview never writes the preference file or owns a new scope.
            await DispatchAsync("ApplyHomeAppearance", target);
            var saved = !ReferenceEquals(LastWrite, previousWrite) && LastWrite?.ConfirmedWrite?.Succeeded == true;
            if (_active && IsAlive)
            {
                _bindings.Set("HomeDisplaySaveFailed", !saved);
                _bindings.Set("HomeDisplayStatus", saved ? "Display settings saved" : "Display settings could not be saved. Retry or reload saved levels.");
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Display settings gesture failed: {0}", error);
            if (_active && IsAlive)
            {
                var saved = !ReferenceEquals(LastWrite, previousWrite) && LastWrite?.ConfirmedWrite?.Succeeded == true;
                _bindings.Set("HomeDisplaySaveFailed", !saved);
                _bindings.Set("HomeDisplayStatus", saved ? "Display settings saved. Reopen Settings to refresh the view." : "Display settings could not be saved. Retry or reload saved levels.");
            }
        }
        finally { _source.EndDisplayPreview(this); }
    }

    private void RetireLiveDisplay()
    {
        _bindings.PropertyChanged -= OnDisplayDraftChanged;
        RemoveHandler(PointerReleasedEvent, OnDisplayPointerReleased);
        RemoveHandler(PointerWheelChangedEvent, OnDisplayPointerWheelChanged);
        RemoveHandler(KeyUpEvent, OnDisplayKeyUp);
        RemoveHandler(LostFocusEvent, OnDisplayFocusLost);
        _source.EndDisplayPreview(this);
    }
}
