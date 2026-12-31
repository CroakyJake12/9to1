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

    private static bool Unsupported(Exception error) => error is InvalidDataException or JsonException or
        InvalidOperationException or ArgumentException or NotSupportedException or KeyNotFoundException;

    private Control RenderSide(CardSide? side, bool front)
    {
        if (side is null) return Message("No cards in this selection.");
        try
        {
            var draft = new CardSideComposition(side, _set!.Revision);
            var panel = new CuiContainerControl("Vertical Stack");
            panel.SetCellGap(12);
            foreach (var item in draft.Items) panel.AddChild(RenderBlock(item, front, side.BackgroundColor));
            return panel;
        }
        catch (Exception error) when (Unsupported(error))
        {
            return Message("Open this side with its original editor.");
        }
    }

    private Control RenderBlock(HomeProductivityObject item, bool front, string? background)
    {
        try
        {
            if (item.ObjectType == "drawing.vector" && item.SchemaVersion == 1)
            {
                var shape = HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId);
                var view = WorkBlockView.CreateShape(shape);
                view.Height = Math.Clamp(shape.ViewBox.Height, 24, 480);
                view.MaxWidth = Math.Clamp(shape.ViewBox.Width, 24, 1200);
                return view;
            }
            var block = CardSideComposition.Read(item);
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
            if (Color.TryParse(background ?? "", out var colour) && colour.A == 255)
                text.Background = new SolidColorBrush(colour);
            return text;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or
            ArgumentException or NotSupportedException or KeyNotFoundException)
        {
            return Message("This block is retained. Open it in its original editor to view it.");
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
            var draft = new CardSideComposition(side, _set!.Revision);
            return draft.CanAppend || draft.Items.Any(CardSideComposition.CanEdit);
        }
        catch (Exception error) when (Unsupported(error)) { return false; }
    }

    public Task<CardSide?> EditAsync(Guid setId, Guid cardId, bool front, CardSide? current, CancellationToken token) =>
        EditCoreAsync(setId, front, current, null, token);

    public Task<CardSide?> EditProposedAsync(Guid setId, Guid cardId, bool front, CardSide current,
        string proposedText, CancellationToken token) => EditCoreAsync(setId, front, current, proposedText, token);

    private async Task<CardSide?> EditCoreAsync(Guid setId, bool front, CardSide? current, string? proposed, CancellationToken token)
    {
        if (_reader is null || _set?.SetId != setId || !_set.IsEditing || proposed?.Length > 32768) return null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var draft = new CardSideComposition(current, _set.Revision);
        var index = 0;
        if (current is not null && proposed is not null &&
            (draft.Items.Count != 1 || !CardSideComposition.CanEdit(draft.Items[0]) ||
                CardSideComposition.Read(draft.Items[0]).Runs.Count > 1)) return null;
        if (current is null || proposed is not null)
        {
            if (!await EditBlockAsync(draft, current is null ? null : 0, front, proposed, lifetime.Token)) return null;
        }
        while (true)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var command = await ChooseBlockAsync(draft, index, front, current?.BackgroundColor, lifetime.Token);
            index = command.Index;
            switch (command.Action)
            {
                case "cancel": return null;
                case "apply": return draft.Capture();
                case "add":
                    if (await EditBlockAsync(draft, null, front, null, lifetime.Token)) index = draft.Items.Count - 1;
                    break;
                case "edit": await EditBlockAsync(draft, index, front, null, lifetime.Token); break;
                case "up": draft.Move(index, -1); index--; break;
                case "down": draft.Move(index, 1); index++; break;
                case "remove": draft.Remove(index); index = Math.Min(index, draft.Items.Count - 1); break;
            }
        }
    }

    private async Task<(string Action, int Index)> ChooseBlockAsync(CardSideComposition draft, int index,
        bool front, string? background, CancellationToken token)
    {
        using var loader = Loader();
        var panel = loader.LoadMarkup("""
            <Cui>
              <Container id="side-editor" Type="Vertical Stack" CellGap="10" VerticalScrolling="True">
                <Text id="side-heading" FontSize="20" />
                <Input id="blocks" Type="Select" AccessibleName="Block in reading order" />
                <Container id="commands" Type="Wrap" CellGap="8">
                  <Button id="add" Content="Add block" />
                  <Button id="edit" Content="Edit block" />
                  <Button id="up" Content="Move earlier" />
                  <Button id="down" Content="Move later" />
                  <Button id="remove" Content="Remove block" />
                  <Button id="cancel" Content="Cancel" />
                  <Button id="apply" Content="Apply side" AccentRole="Primary" />
                </Container>
                <Container id="side-preview" Type="Vertical Stack" CellGap="8" />
              </Container>
            </Cui>
            """, "DecksSideEditor.cui").Root as CuiContainerControl ?? throw new InvalidDataException();
        var children = panel.AuthoredChildren;
        ((TextBlock)children[0]).Text = front ? "Front" : "Back";
        var selection = (ComboBox)children[1];
        selection.ItemsSource = draft.Items.Select((item, i) =>
        {
            var text = CardSideComposition.Text(item) ?? "Retained block";
            return $"{i+1}. {text[..Math.Min(45, text.Length)].ReplaceLineEndings(" ")}";
        }).ToArray();
        selection.SelectedIndex = index;
        var actions = ((CuiContainerControl)children[2]).AuthoredChildren.Cast<Button>()
            .ToDictionary(button => button.Name!);
        var preview = (CuiContainerControl)children[3];
        foreach (var item in draft.Items) preview.AddChild(RenderBlock(item, front, background));
        var result = new TaskCompletionSource<(string, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmRemove = false;
        void Select()
        {
            var selected = selection.SelectedIndex;
            var valid = selected >= 0 && selected < draft.Items.Count;
            var canEdit = valid && CardSideComposition.CanEdit(draft.Items[selected]);
            actions["add"].IsVisible = draft.CanAppend;
            actions["edit"].IsVisible = canEdit;
            actions["up"].IsVisible = valid && selected > 0;
            actions["down"].IsVisible = valid && selected + 1 < draft.Items.Count;
            actions["remove"].IsVisible = canEdit && draft.Items.Count > 1;
            actions["remove"].Content = "Remove block";
            actions["apply"].IsVisible = draft.Changed;
            confirmRemove = false;
        }
        selection.SelectionChanged += (_, _) => Select();
        Select();
        foreach (var (action, button) in actions)
            button.Click += (_, _) =>
            {
                if (action == "remove" && !confirmRemove)
                {
                    confirmRemove = true;
                    button.Content = "Confirm removal";
                    return;
                }
                result.TrySetResult((action, selection.SelectedIndex));
            };
        _reader!.IsVisible = false;
        AddChild(panel);
        try { return await result.Task.WaitAsync(token); }
        finally
        {
            if (!_disposed)
            {
                RemoveChild(panel);
                _reader.IsVisible = true;
            }
        }
    }

    private async Task<bool> EditBlockAsync(CardSideComposition draft, int? index, bool front, string? proposed,
        CancellationToken token)
    {
        var block = index is { } position ? CardSideComposition.Read(draft.Items[position]) : NotesBlock.CreateParagraph();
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
            _ => block.Runs.Count <= 1 && Cloze.IsMatch(block.PlainText) ? 4 : 0
        };
        style.IsVisible = index is null;
        panel.AddChild(style);
        using var segments = Loader();
        var selectedRun = 0;
        var segment = segments.LoadMarkup("""<Cui><Input Type="Select" AccessibleName="Formatted text segment" /></Cui>""").Root as ComboBox
            ?? throw new InvalidDataException();
        segment.IsVisible = block.Runs.Count > 1;
        segment.ItemsSource = block.Runs.Select((run, i) =>
            $"{i+1}. {run.Text[..Math.Min(45, run.Text.Length)].ReplaceLineEndings(" ")}").ToArray();
        if (segment.IsVisible) segment.SelectedIndex = 0;
        panel.AddChild(segment);
        NotesBlock SelectedText() => block.Runs.Count < 2 ? block : new NotesBlock
        {
            Id = block.Id, Kind = block.Kind, StyleId = block.StyleId, Paragraph = block.Paragraph,
            Runs = [block.Runs[selectedRun]], PlainText = block.Runs[selectedRun].Text
        };
        var text = WorkBlockView.CreateText(SelectedText(), Loader());
        segment.SelectionChanged += (_, _) =>
        {
            if (segment.SelectedIndex < 0 || segment.SelectedIndex >= block.Runs.Count) return;
            selectedRun = segment.SelectedIndex;
            var part = SelectedText();
            text.Text = part.PlainText;
            WorkBlockView.ApplyText(text, part);
        };
        text.PropertyChanged += (_, change) =>
        {
            if (segment.IsVisible && change.Property == TextBox.TextProperty)
                segment.IsEnabled = text.Text == block.Runs[selectedRun].Text;
        };
        text.MinHeight = 144;
        text.MaxLength = 32768;
        if (proposed is not null) text.Text = proposed;
        AutomationProperties.SetName(text, sideName + " content");
        panel.AddChild(text);
        var help = Message("For a cloze, put the missing words inside {{c1::…}}. Use the full text on Back to reveal it.");
        if (segment.IsVisible) help.Text = "Choose a formatted segment. Apply or cancel its edit before switching.";
        panel.AddChild(help);
        using var controls = Loader();
        var actions = controls.LoadMarkup("""
            <Cui><Container Type="Wrap" CellGap="8">
              <Button Content="Cancel" />
              <Button Content="Apply block" AccentRole="Primary" />
            </Container></Cui>
            """).Root as CuiContainerControl ?? throw new InvalidDataException();
        panel.AddChild(actions);
        var chosen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ((Button)actions.AuthoredChildren[0]).Click += (_, _) => chosen.TrySetResult(false);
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
            try
            {
                if (index is { } selected) draft.Update(selected, source, selectedRun);
                else draft.Append(edited);
                chosen.TrySetResult(true);
            }
            catch (Exception error) when (Unsupported(error))
            {
                help.Text = "Check the block type and content before applying this block.";
            }
        };
        _reader!.IsVisible = false;
        AddChild(panel);
        text.Focus();
        try { return await chosen.Task.WaitAsync(token); }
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
