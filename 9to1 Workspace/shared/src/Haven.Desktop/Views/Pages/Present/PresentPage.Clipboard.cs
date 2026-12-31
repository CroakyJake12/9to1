using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Canvas;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace Haven.Desktop.Views.Pages.Present;

internal enum PresentClipboardCommand { Copy, Cut, Paste }

public sealed partial class PresentPage
{
    // Preserve slide-only details (grouping, layout and existing asset links)
    // on this clipboard item for its owning document. Never deserialize native slide
    // JSON supplied by another process. Cross-editor copies use the Home schema.
    private sealed record SlideOriginal(Guid Document, WeakReference<HomeProductivityEngine> Owner, string Snapshot);
    private static readonly DataFormat<SlideOriginal> SlideDetails =
        DataFormat.CreateInProcessFormat<SlideOriginal>("9to1.Present.Selection");

    private void OnObjectClipboard(PresentClipboardCommand command) => ObserveOriginalPresentEvent(async () =>
    {
        if (_editor is not { } editor || _sharedInkEngine is not { } engine || _playback is not null ||
            editor.IsLiveTextEditActive || _route.SlideCanvas.IsTextEditing || _busy || _closePreparing) return;
        void Status(string message)
        {
            if (!_disposed && !_originalPresentWork.IsRetiring && CanAdmitOriginalPresentation)
                PublishOriginalPresentSource(() => _route.SetStatus(message));
        }
        if (TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } window)
        { Status("The clipboard is unavailable in this window."); return; }
        if (command != PresentClipboardCommand.Copy && Volatile.Read(ref _saveRunning) != 0)
        { Status("Wait for the current save to finish."); return; }
        var document = editor.Document;
        var selection = editor.Selection;
        var generation = _editGeneration;
        var location = _documentLocationEpoch;
        var context = WorkTransfer.Context("present", document.Id, document.Version, "drawing.vector", "drawing.ink");
        bool Current() => !_disposed && !_originalPresentWork.IsRetiring && CanAdmitOriginalPresentation &&
            !_busy && !_closePreparing && _playback is null && !editor.IsLiveTextEditActive &&
            (command == PresentClipboardCommand.Copy || Volatile.Read(ref _saveRunning) == 0) &&
            !_route.SlideCanvas.IsTextEditing && ReferenceEquals(_editor, editor) &&
            ReferenceEquals(document, editor.Document) && document.Version == context.Revision &&
            generation == _editGeneration && location == _documentLocationEpoch && IsEffectivelyVisible &&
            ReferenceEquals(window, TopLevel.GetTopLevel(this)) && selection.SlideId == editor.Selection.SlideId &&
            selection.ElementIds.SequenceEqual(editor.Selection.ElementIds);
        try
        {
            if (command != PresentClipboardCommand.Paste)
            {
                var snapshot = editor.CopySelection();
                if (snapshot.Length == 0) { Status("Select an object to copy."); return; }
                if (snapshot.Length > WorkTransfer.MaxBytes) { Status("Choose a smaller selection."); return; }
                var elements = JsonSerializer.Deserialize<List<PresentElement>>(snapshot, JsonSerializerOptions.Web)!;
                if (command == PresentClipboardCommand.Cut && elements.Any(element => element.Locked))
                { Status("Unlock the selected objects before cutting them."); return; }
                var (text, portable) = PresentTransfer.Export(engine, context, elements, document.SlideSize);
                var native = elements.All(element => element.Kind != PresentElementKind.SharedObject);
                if (!native && portable is null)
                { Status("Copy the drawing separately from linked objects."); return; }
                var copy = WorkClipboard.Create(text, portable, attachOriginal: item =>
                {
                    if (native) item.Set(SlideDetails, new SlideOriginal(document.Id, new(engine), snapshot));
                });
                await AwaitOriginalPresentSource(() => clipboard.SetDataAsync(copy));
                if (!Current()) return;
                if (command == PresentClipboardCommand.Cut)
                {
                    PublishOriginalPresentSource(() =>
                    {
                        if (!editor.RemoveSelectedElements()) _route.SetStatus("Copied. The selection could not be removed.");
                    });
                }
                else Status(portable is null ? "Copied for use in this presentation." : "Selection copied.");
                return;
            }

            using var data = await AwaitOriginalPresentSource(clipboard.TryGetDataAsync);
            if (!Current()) return;
            if (data is null) { Status("The clipboard is empty."); return; }
            var original = data.Contains(SlideDetails)
                ? await AwaitOriginalPresentSource(() => data.TryGetValueAsync(SlideDetails)) : null;
            if (!Current()) return;
            if (original is not null && original.Document == document.Id &&
                original.Owner.TryGetTarget(out var owner) && ReferenceEquals(owner, engine))
            {
                PublishOriginalPresentSource(() => Inserted(editor.Paste(original.Snapshot).Count));
                return;
            }
            var raw = await WorkClipboard.ReadAsync(data);
            if (!Current()) return;
            if (raw is not null)
            {
                var incoming = WorkTransfer.Decode(engine, raw, context);
                var inkCount = incoming.Count(item => item.ObjectType == "drawing.ink");
                if (inkCount > 0 && inkCount + editor.SelectedSlide.Elements.Count(item => item.Kind == PresentElementKind.SharedObject)
                    > MaximumSharedInkViews)
                { Status("Choose fewer strokes or paste them on another slide."); return; }
                var values = PresentTransfer.Import(engine, context, incoming, selection.SlideId, document.SlideSize);
                if (!Current()) return;
                var bridge = new CanvasPresentInkBridge(engine, document.Id, document.Version);
                PublishOriginalPresentSource(() => Inserted(editor.PasteWorkSelection(values, bridge).Count));
                return;
            }
            if (original is not null) { Status("This selection belongs to another presentation."); return; }
            var textValue = await AwaitOriginalPresentSource(() => data.TryGetTextAsync());
            if (!Current()) return;
            if (string.IsNullOrWhiteSpace(textValue) || textValue.Length > 500_000)
            { Status("Copy a text selection or an editable object first."); return; }
            PublishOriginalPresentSource(() =>
            {
                editor.AddText(selection.SlideId, textValue);
                Inserted(1);
            });
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or
            InvalidOperationException or JsonException or InvalidDataException)
        {
            Status(command == PresentClipboardCommand.Paste
                ? "This selection can’t be pasted here. Try copying one object at a time."
                : "Couldn’t copy this selection. Your slide is unchanged.");
        }

        void Inserted(int count)
        {
            if (count == 0) { _route.SetStatus("Select an editable slide to paste here."); return; }
            Scene.FocusElement(_route.SlideCanvas);
            _bus.Fire("Present.Object.Pasted");
        }
    });
}
