using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using Haven.Core;
using HavenOS.Apps.Cards;
using HavenOS.Apps.Cards.HomeIntegration;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace Haven.Desktop.Views.Pages.Decks;

public sealed partial class DecksPage
{
    private static readonly Regex Cloze = new(@"\{\{c1::([^{}]+)\}\}", RegexOptions.NonBacktracking);
    private static readonly string[] BlockStyles = ["Paragraph", "Heading", "Code", "Equation (LaTeX)", "Cloze"];

    private static NotesBlock ReadBlock(CardSide side)
    {
        if (side.DocumentFormat == CardHomeProductivityBridge.BundleFormat)
        {
            var bundle = side.Document.Deserialize<HomeProductivityObjectBundle>();
            if (bundle is not { FormatVersion: 1, Objects: [{ } item], Styles.Count: 0, AssetReferences.Count: 0 }
                || bundle.Extensions is { Count: > 0 } || item.Extensions is { Count: > 0 })
                throw new NotSupportedException("This side needs its original editor.");
            if (item.ObjectType == "math.equation")
            {
                var data = HomeEquationObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                return new() { Id = item.ObjectId, Kind = NotesBlockKind.Equation, Equation = data, PlainText = data.Source };
            }
            if (item.ObjectType is not null && WorkTransfer.TextTypes.Contains(item.ObjectType)) return WorkTransfer.ReadNotes(item);
        }
        if (side.DocumentFormat == "9to1.shared-productivity/1" &&
            side.Document.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array &&
            blocks.GetArrayLength() == 1 && blocks[0].ValueKind == JsonValueKind.Object &&
            blocks[0].TryGetProperty("type", out var type) && type.GetString() == "text" &&
            blocks[0].TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
            return NotesBlock.CreateParagraph(value.GetString()!);
        throw new NotSupportedException("Open this card with its original editor.");
    }

    private Control RenderSide(CardSide? side, bool front)
    {
        if (side is null) return Message("No cards in this selection.");
        try
        {
            var block = ReadBlock(side);
            if (block.Equation is { } equation)
                return new CuiMarkdownView { Text = "$$" + equation.Source + "$$", IsHitTestVisible = false };
            if (block.Table is { } table)
                return WorkTableView.Create(table, Loader(), (cell, _) => cell.IsReadOnly = true);
            if (Cloze.IsMatch(block.PlainText))
                block = NotesBlock.CreateParagraph(Cloze.Replace(block.PlainText, front ? "[…]" : "$1"));
            var text = WorkBlockView.CreateText(block, Loader());
            text.IsReadOnly = true;
            text.IsHitTestVisible = false;
            text.Focusable = false;
            if (Color.TryParse(side.BackgroundColor ?? "", out var colour) && colour.A == 255)
                text.Background = new SolidColorBrush(colour);
            return text;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or
            ArgumentException or NotSupportedException or KeyNotFoundException)
        {
            return Message(string.IsNullOrWhiteSpace(side.SearchText) ? "This side needs its original editor." : side.SearchText);
        }
    }

    private TextBlock Message(string message)
    {
        var loader = Loader();
        var label = loader.LoadMarkup("""<Cui><Text TextWrapping="Wrap" /></Cui>""").Root as TextBlock
            ?? throw new InvalidDataException();
        label.Text = message;
        label.DetachedFromVisualTree += (_, _) => loader.Dispose();
        return label;
    }

    public async Task<CardDraft?> CreateAsync(Guid setId, CancellationToken token)
    {
        var front = await EditAsync(setId, Guid.Empty, true, null, token);
        if (front is null) return null;
        var back = await EditCoreAsync(setId, false, null,
            Cloze.IsMatch(front.SearchText) ? Cloze.Replace(front.SearchText, "$1") : null, token);
        return back is null ? null : new(front, back);
    }

    public bool CanEditSide(CardSide side)
    {
        try
        {
            var block = ReadBlock(side);
            return block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Code or NotesBlockKind.Heading or NotesBlockKind.Equation
                && block.Runs.Count <= 1 && block.ListMarker is null && block.PlainText.Length <= 32768 &&
                (block.Equation is not { } equation || equation.VisualStructureJson is "" or "{}" &&
                    equation.SourceStrokes.Count == 0 && equation.References.Count == 0 && equation.Macros.Count == 0);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or
            ArgumentException or NotSupportedException or KeyNotFoundException) { return false; }
    }

    public Task<CardSide?> EditAsync(Guid setId, Guid cardId, bool front, CardSide? current, CancellationToken token) =>
        EditCoreAsync(setId, front, current, null, token);

    public Task<CardSide?> EditProposedAsync(Guid setId, Guid cardId, bool front, CardSide current,
        string proposedText, CancellationToken token) => EditCoreAsync(setId, front, current, proposedText, token);

    private async Task<CardSide?> EditCoreAsync(Guid setId, bool front, CardSide? current, string? proposed, CancellationToken token)
    {
        if (_reader is null || _set?.SetId != setId || !_set.IsEditing ||
            current is not null && !CanEditSide(current) || proposed?.Length > 32768) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var block = current is null ? NotesBlock.CreateParagraph() : ReadBlock(current);
        var sideName = front ? "Front" : "Back";
        using var panel = new CuiContainerControl("Vertical Stack");
        panel.SetCellGap(12);
        panel.SetScrolling(false, true);
        panel.AddChild(Message(sideName));
        using var menu = Loader();
        var style = menu.LoadMarkup("""<Cui><Input Type="Select" AccessibleName="Block style" /></Cui>""").Root as ComboBox
            ?? throw new InvalidDataException();
        style.ItemsSource = BlockStyles;
        style.SelectedIndex = block.Kind switch
        {
            NotesBlockKind.Heading => 1, NotesBlockKind.Code => 2, NotesBlockKind.Equation => 3,
            _ => Cloze.IsMatch(block.PlainText) ? 4 : 0
        };
        panel.AddChild(style);
        var text = WorkBlockView.CreateText(block, Loader());
        text.MinHeight = 144;
        text.MaxLength = 32768;
        if (proposed is not null) text.Text = proposed;
        AutomationProperties.SetName(text, sideName + " content");
        panel.AddChild(text);
        var help = Message("For a cloze, put the missing words inside {{c1::…}}. Use the full text on Back to reveal it.");
        panel.AddChild(help);
        using var controls = Loader();
        var actions = controls.LoadMarkup("""
            <Cui><Container Type="Wrap" CellGap="8">
              <Button Content="Cancel" />
              <Button Content="Apply side" AccentRole="Primary" />
            </Container></Cui>
            """).Root as CuiContainerControl ?? throw new InvalidDataException();
        panel.AddChild(actions);
        var chosen = new TaskCompletionSource<CardSide?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ((Button)actions.AuthoredChildren[0]).Click += (_, _) => chosen.TrySetResult(null);
        ((Button)actions.AuthoredChildren[1]).Click += (_, _) =>
        {
            var source = text.Text ?? "";
            if (string.IsNullOrWhiteSpace(source) || style.SelectedIndex == 4 && !Cloze.IsMatch(source))
            {
                help.Text = style.SelectedIndex == 4 ? "Mark the missing text as {{c1::answer}}." : "Enter content for this side.";
                return;
            }
            var kind = style.SelectedIndex switch
            {
                1 => NotesBlockKind.Heading, 2 => NotesBlockKind.Code, 3 => NotesBlockKind.Equation, _ => NotesBlockKind.Paragraph
            };
            var edited = new NotesBlock
            {
                Id = block.Id, Kind = kind, PlainText = source, Paragraph = block.Paragraph,
                StyleId = kind switch { NotesBlockKind.Heading => "heading-1", NotesBlockKind.Code => "code", _ => "normal" }
            };
            if (kind == NotesBlockKind.Equation)
            {
                edited.StyleId = "";
                edited.Equation = new NotesEquationData { Source = source, AccessibleAlternative = source[..Math.Min(4096, source.Length)] };
            }
            else
            {
                var run = kind == block.Kind && block.Runs.Count == 1 ? block.Runs[0] : WorkTransfer.DefaultCharacter(edited);
                run.Text = source;
                edited.Runs = [run];
            }
            HomeProductivityObject item;
            try { item = edited.Equation is null ? WorkTransfer.Project(edited) : HomeEquationObjectHandler.Project(edited); }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                help.Text = "Check the block type and content before applying this side.";
                return;
            }
            var accessibility = current?.DocumentFormat == CardHomeProductivityBridge.BundleFormat
                ? current.Document.Deserialize<HomeProductivityObjectBundle>()!.Accessibility
                : JsonSerializer.SerializeToElement(new { });
            var bundle = new HomeProductivityObjectBundle(1, [item], [], [], accessibility,
                JsonSerializer.SerializeToElement(new { text = source }));
            var side = CardHomeProductivityBridge.CaptureBundle(bundle, source, current?.FontFamily, current?.BackgroundColor);
            chosen.TrySetResult(side with { Extensions = current?.Extensions });
        };
        _reader.IsVisible = false;
        AddChild(panel);
        text.Focus();
        try { return await chosen.Task.WaitAsync(lifetime.Token); }
        finally
        {
            if (!_disposed)
            {
                RemoveChild(panel);
                _reader.IsVisible = true;
            }
        }
    }
}
