/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Desktop/Views/PlanView.axaml.cs, in the Desktop view layer, where Avalonia controls connect XAML interaction to view models.
 * What: This file owns PlanView. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The file keeps one cohesive responsibility in a predictable location so callers can find and replace it without unrelated changes.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views;

/// <summary>
/// Represents plan view and keeps its related state and behavior together.
/// </summary>
public sealed partial class PlanView : UserControl
{
    /// <summary>
    /// Stores automation control locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private PlanScheduledTaskControl? _automationControl;

    public PlanView()
    {
        InitializeComponent();
        SizeChanged += (_, args) => ApplyResponsiveLayout(args.NewSize.Width);
        AttachedToVisualTree += (_, _) =>
        {
            InstallAutomationControl();
            ApplyResponsiveLayout(Bounds.Width);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _automationControl?.Dispose();
            _automationControl = null;
        };
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;
        var compact = width < 900;
        CollectionSidebar.IsVisible = !compact;
        CompactCollectionPicker.IsVisible = compact;
        RootGrid.ColumnDefinitions = new ColumnDefinitions(compact ? "0,*" : "220,*");
        PlannerInspector.Width = compact ? double.NaN : 360;
        PlannerInspector.HorizontalAlignment = compact ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        PlannerInspector.Margin = compact ? new Thickness(12) : new Thickness(0);
    }

    /// <summary>
    /// Performs the install automation control step owned by this component.
    /// </summary>
    private void InstallAutomationControl()
    {
        if (_automationControl is not null) return;
        var host = this.FindControl<Grid>("ScheduledTaskHost");
        if (host is null) return;
        _automationControl = new PlanScheduledTaskControl
        {
            Margin = new Thickness(0),
            ZIndex = 20
        };
        host.Children.Add(_automationControl);
    }

    // The native drag itself owns an exact source-bound record. A text
    // payload naming a task or event id is not adequate mutation authority,
    // particularly if a refresh replaces the displayed row during the drag.
    private sealed record PlannerDrag(string Token, PlanPageViewModel Owner,
        PlannerTaskTarget? Task, PlannerEventTarget? Event, PlannerEvent? Projection, DateOnly? DisplayDay);
    private PlannerDrag? _drag;

    private async void TaskDrag_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not PlanPageViewModel planner ||
            sender is not Control { DataContext: PlannerTaskItemViewModel task } ||
            planner.CaptureDraggedTask(task) is not { } target) return;
        await StartDragAsync(e, new("haven-plan:" + Guid.NewGuid().ToString("N"), planner, target, null, null, null));
    }

    private async void CalendarEntryDrag_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not PlanPageViewModel planner ||
            sender is not Control { DataContext: PlannerCalendarEntryViewModel item }) return;
        if (item is { IsEvent: true, EventTarget: { } target, EventProjection: { } projection, EventDisplayDay: { } displayDay })
            await StartDragAsync(e, new("haven-plan:" + Guid.NewGuid().ToString("N"), planner, null, target, projection, displayDay));
        else if (!item.IsEvent && item.TaskTarget is { } task)
            await StartDragAsync(e, new("haven-plan:" + Guid.NewGuid().ToString("N"), planner, task, null, null, null));
    }

    private async Task StartDragAsync(PointerPressedEventArgs e, PlannerDrag drag)
    {
        if (_drag is not null) return;
        _drag = drag;
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(drag.Token));
            await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Move);
        }
        finally { if (ReferenceEquals(_drag, drag)) _drag = null; }
    }

    private void PlannerDropTarget_OnDragOver(object? sender, DragEventArgs e)
    {
        var drag = ReadDrag(e.DataTransfer);
        e.DragEffects = drag is not null &&
            (sender is not Control { DataContext: PlannerBoardColumnViewModel } || drag.Task is not null)
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void CalendarDay_OnDrop(object? sender, DragEventArgs e)
    {
        if (sender is not Control { DataContext: PlannerCalendarDayViewModel day } ||
            ReadDrag(e.DataTransfer) is not { } drag) return;
        e.Handled = true;
        if (drag.Task is { } task) await drag.Owner.RescheduleTaskAsync(task, day.Date);
        else if (drag.Event is { } target && drag.Projection is { } projection && drag.DisplayDay is { } sourceDay)
            await drag.Owner.RescheduleEventAsync(target, projection, day.Date, sourceDay);
    }

    private async void BoardColumn_OnDrop(object? sender, DragEventArgs e)
    {
        if (sender is not Control { DataContext: PlannerBoardColumnViewModel column } ||
            ReadDrag(e.DataTransfer) is not { Task: { } task } drag) return;
        e.Handled = true;
        await drag.Owner.MoveTaskToStatusAsync(task, column.Status);
    }

    private PlannerDrag? ReadDrag(IDataTransfer data) =>
        _drag is { } drag && ReferenceEquals(DataContext, drag.Owner) &&
        string.Equals(data.TryGetText(), drag.Token, StringComparison.Ordinal) ? drag : null;
}
