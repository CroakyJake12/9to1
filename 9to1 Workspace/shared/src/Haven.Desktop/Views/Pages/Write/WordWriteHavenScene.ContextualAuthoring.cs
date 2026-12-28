using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private void AddContextualAuthoringControls(NotesBlock? block)
    {
        if (_editor is null || block is null) return;
        switch (block.Kind)
        {
            case NotesBlockKind.Table when block.Table is not null:
                AddTableContextControls(block);
                break;
            case NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video when block.Media is not null:
                AddMediaContextControls(block);
                break;
            case NotesBlockKind.Shape when block.VectorShape is not null:
                AddVectorContextControls(block);
                break;
        }
    }

    private void AddTableContextControls(NotesBlock block)
    {
        var editor = _editor!;
        RibbonContent.Add(Caption("Table"));
        AddContextButton("Write.Table.AddRow", "+ Row", () => editor.AddTableRow());
        AddContextButton("Write.Table.RemoveRow", "− Row", () => editor.RemoveTableRow());
        AddContextButton("Write.Table.AddColumn", "+ Column", () => editor.AddTableColumn());
        AddContextButton("Write.Table.RemoveColumn", "− Column", () => editor.RemoveTableColumn());

        if (DocumentSurface.ActiveTableCellId is not { } cellId) return;
        var cell = block.Table!.Rows.SelectMany(row => row.Cells).FirstOrDefault(value => value.Id == cellId);
        if (cell is null) return;

        AddContextButton("Write.Table.MergeRight", "Merge right", () => editor.MergeTableCellRight(cellId));
        AddContextButton("Write.Table.SplitCell", "Split cell", () => editor.SplitTableCell(cellId));
        foreach (var colour in new[]
        {
            ("Clear", "#00000000"),
            ("Blue cell", "#FFEAF2FF"),
            ("Gold cell", "#FFFFF1C7"),
            ("Mint cell", "#FFE3F7EC")
        })
        {
            var captured = colour;
            AddContextButton("Write.Table.CellBackground." + captured.Item1.Replace(" ", string.Empty), captured.Item1,
                () => editor.SetTableCellBackground(cellId, captured.Item2));
        }
        RibbonContent.Add(Caption($"Cell span {Math.Max(1, cell.RowSpan)}×{Math.Max(1, cell.ColumnSpan)}"));
    }

    private void AddMediaContextControls(NotesBlock block)
    {
        if (_editor is not { } editor || block.Media is null) return;
        RibbonContent.Add(Caption(block.Kind == NotesBlockKind.Image ? "Image" : "Media"));
        var options = Btn("Write.Media.Options", "Options");
        DocumentOmnibar.ConfigureCommand(options, "sliders", "Media options", "Options");
        options.Invoked += (_, _) => OwnOriginalCallback(() => OpenMediaOptions(options, editor, block));
        RibbonContent.Add(options);
    }

    private void OpenMediaOptions(HavenElement anchor, Haven.Application.WriteDocumentEditor editor, NotesBlock block)
    {
        if (!ReferenceEquals(_editor, editor) || editor.SelectedBlockId != block.Id || block.Media is not { } media || _hostReadOnly) return;
        bool CurrentMedia() => ReferenceEquals(_editor, editor) &&
            ReferenceEquals(editor.SelectedBlock, block) && ReferenceEquals(block.Media, media);
        var popup = ToolCard(anchor, "Write.Media.OptionsMenu", "Media options", 300, 540);
        var card = popup.Card;
        card.Add(Caption("Text wrapping"));
        var wrapItems = new[] { "Inline", "Square", "Tight", "Behind text", "In front of text" };
        var wrap = Choice("Write.Media.Wrap", "Text wrapping", wrapItems, Math.Max(0, Array.IndexOf(wrapItems, media.Wrapping)));
        card.Add(wrap);
        card.Add(Caption("Alternative text"));
        var alt = Field("Write.Media.Alt", "Image alternative text", "Describe image…");
        alt.Text = media.AltText;
        card.Add(alt);
        card.Add(Caption("Caption"));
        var caption = Field("Write.Media.Caption", "Image caption", "Caption…");
        caption.Text = media.Caption;
        card.Add(caption);
        var wrapChanged = false;
        void SaveProperties()
        {
            // Preserve an imported wrapping value that is not in this UI's
            // choices until the user explicitly selects a replacement.
            var wrapping = wrapChanged ? wrap.SelectedItem ?? media.Wrapping : media.Wrapping;
            if (alt.Text != media.AltText || caption.Text != media.Caption || wrapping != media.Wrapping)
                editor.UpdateMedia(alt.Text, caption.Text, wrapping);
        }
        void PublishProperties()
        {
            if (ReferenceEquals(_openPopup, popup) && CurrentMedia() &&
                !_hostReadOnly && _editMode == WriteEditMode.Edit)
                SaveProperties();
        }
        // Retain edits even if the user dismisses the popup rather than pressing Apply.
        wrap.SelectionChanged += (_, _) => OwnOriginalCallback(() => { wrapChanged = true; PublishProperties(); });
        alt.TextChanged += (_, _) => OwnOriginalCallback(PublishProperties);
        caption.TextChanged += (_, _) => OwnOriginalCallback(PublishProperties);
        var apply = Btn("Write.Media.ApplyProperties", "Done", ButtonVariant.Primary);
        apply.Invoked += (_, _) => OwnOriginalCallback(() =>
        {
            if (!CurrentMedia()) { popup.Dismiss(); SetStatus("Select the media again to edit its properties."); return; }
            CommitTool(popup, editor, SaveProperties);
        });
        card.Add(apply);
        card.Add(Caption($"Size and rotation · {media.Width:0}×{media.Height:0} · {media.Rotation:0.#}°"));
        void Action(string id, string label, Func<bool> change)
        {
            var button = Btn(id, label);
            button.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (!CurrentMedia()) { popup.Dismiss(); SetStatus("Select the media again to edit it."); return; }
                CommitTool(popup, editor, () => { SaveProperties(); change(); });
            });
            card.Add(button);
        }
        Action("Write.Media.Smaller", "Reduce size 10%", () => editor.ResizeSelectedMedia(media.Width * .9, media.Height * .9));
        Action("Write.Media.Larger", "Increase size 10%", () => editor.ResizeSelectedMedia(media.Width * 1.1, media.Height * 1.1));
        Action("Write.Media.RotateLeft", "Rotate left 15°", () => editor.RotateSelectedMedia(-15));
        Action("Write.Media.RotateRight", "Rotate right 15°", () => editor.RotateSelectedMedia(15));
        Action("Write.Media.CropReset", "Reset crop", () => editor.SetSelectedMediaCrop(0, 0, 0, 0));
        Action("Write.Media.Crop5", "Crop 5%", () => editor.SetSelectedMediaCrop(.05, .05, .05, .05));
        Action("Write.Media.Crop10", "Crop 10%", () => editor.SetSelectedMediaCrop(.1, .1, .1, .1));
        Root.Add(popup);
    }

    private void AddVectorContextControls(NotesBlock block)
    {
        var editor = _editor!;
        var shape = block.VectorShape!;
        RibbonContent.Add(Caption("Shape"));
        AddContextButton("Write.Shape.RotateLeft", "Rotate −15°", () => TransformShape(editor, shape, rotation: -15));
        AddContextButton("Write.Shape.RotateRight", "Rotate +15°", () => TransformShape(editor, shape, rotation: 15));
        AddContextButton("Write.Shape.Smaller", "90%", () => TransformShape(editor, shape, scale: .9));
        AddContextButton("Write.Shape.Larger", "110%", () => TransformShape(editor, shape, scale: 1.1));
        RibbonContent.Add(Caption($"{shape.Name} · {shape.Transform.RotationDegrees:0.#}°"));
    }

    private void AddContextButton(string name, string label, Func<bool> mutate)
    {
        var button = Btn(name, label);
        button.Invoked += (_, _) =>
        OwnOriginalCallback(() => {
            if (!mutate()) return;
            DocumentSurface.InvalidateDocument();
            RebuildRibbon();
        });
        RibbonContent.Add(button);
    }

    private void AddContextButton(string name, string label, Action mutate)
    {
        var button = Btn(name, label);
        button.Invoked += (_, _) =>
        OwnOriginalCallback(() => {
            mutate();
            DocumentSurface.InvalidateDocument();
            RebuildRibbon();
        });
        RibbonContent.Add(button);
    }

    private static bool TransformShape(Haven.Application.WriteDocumentEditor editor, DocumentVectorShape shape, double rotation = 0, double scale = 1)
    {
        var current = shape.Transform;
        return editor.UpdateSelectedCustomShape(value => value.SetTransform(new DocumentVectorTransform
        {
            TranslateX = current.TranslateX,
            TranslateY = current.TranslateY,
            ScaleX = current.ScaleX * scale,
            ScaleY = current.ScaleY * scale,
            RotationDegrees = current.RotationDegrees + rotation,
            OriginX = current.OriginX,
            OriginY = current.OriginY
        }));
    }
}
