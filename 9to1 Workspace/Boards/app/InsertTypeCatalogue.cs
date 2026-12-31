using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace CakeOS.Apps.Boards.App;

/// <summary>The actual type-selection stage. CUI owns the grouped rows, icons, selectable
/// controls and change-destination presentation. This adapter only projects current admitted
/// choices and forwards typed requests into the existing insertion lifetime owner.</summary>
internal sealed class InsertTypeCatalogue : ICuiBindingContext, ICuiActionDispatcher, IDisposable
{
    private readonly InsertMenuContext _menu;
    private readonly long _opening;
    private readonly long _contentVersion;
    private readonly BlockInsertionPreviewOwner? _owner;
    private readonly string? _placement;
    private readonly object _changeRequest = new();
    private readonly IReadOnlyList<TypeRow> _rows;
    private readonly Control _paletteOwner;
    private readonly CuiControlLoader _loader;
    private IReadOnlyList<Button> _choiceControls = [];
    private bool _disposed;

    private InsertTypeCatalogue(InsertMenuContext menu, BoardsViewModel vm, string filter,
        Control paletteOwner, CuiControlLoader loader)
    {
        _menu = menu;
        _opening = menu.Opening;
        _contentVersion = menu.ContentVersion;
        _owner = menu.Owner;
        _placement = menu.Placement;
        _paletteOwner = paletteOwner;
        _loader = loader;
        _rows = ProjectRows(vm, menu, filter);
    }

    internal Control Root { get; private set; } = null!;

    internal static InsertTypeCatalogue Create(InsertMenuContext menu, BoardsViewModel vm,
        string filter, Control paletteOwner, CuiThemePreferenceContext? theme)
    {
        var loader = BoardsCuiDocuments.CreateLoader(theme);
        InsertTypeCatalogue? catalogue = null;
        try
        {
            catalogue = new InsertTypeCatalogue(menu, vm, filter, paletteOwner, loader);
            loader.SetBindingContext(catalogue);
            loader.SetActionDispatcher(catalogue);
            var (root, diagnostics) = loader.TryLoad(BoardsCuiDocuments.Load(BoardsCuiDocuments.InsertTypeCatalogueSourceName));
            if (root is null)
                throw new InvalidOperationException("Insertion type catalogue CUI: " + string.Join("; ", diagnostics.Select(d => d.Message)));
            catalogue.Root = root;
            loader.WireBindings(root);
            catalogue.AttachRowState();
            return catalogue;
        }
        catch
        {
            if (catalogue is not null) catalogue.Dispose(); else loader.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<TypeRow> ProjectRows(BoardsViewModel vm, InsertMenuContext menu, string filter)
    {
        var rows = new List<TypeRow>();
        void Group(string heading, IReadOnlyList<(string Label, string Tag)> entries)
        {
            var showHeading = true;
            foreach (var (label, tag) in entries)
            {
                if (!string.IsNullOrWhiteSpace(filter) && !label.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (tag == "image" && !vm.CanChoosePicture ||
                    tag == "attachment" && (vm.PickFileAsync is null || vm.Session is not ContractSessionAdapter { CanImportLocalAttachments: true }) ||
                    menu.AnchorBlockId is not null && vm.RelativeInsertionUnavailableReason(tag, menu.AnchorBlockId, menu.Placement) is not null)
                    continue;
                if (showHeading)
                {
                    rows.Add(new TypeRow("heading:" + rows.Count, heading.ToUpperInvariant(), null, null, null));
                    showHeading = false;
                }
                // The snapshot is immutable for its CUI loader lifetime; a new search/destination gets a new
                // loader and content version. The generated key is unique even if a custom style repeats a label.
                rows.Add(new TypeRow("choice:" + rows.Count, label, tag, "icon:" + InsertionIcon(tag), null));
            }
        }

        if (vm.DatabaseBlocks.IsAvailable)
        {
            if (menu.AnchorBlockId is null && vm.FindBlock(vm.SelectedBlockId) is { Kind: "database", Database: not null })
                Group("Linked Data view", [("Table view", "database-tabs"), ("Timeline view", "database-timeline")]);
            if (vm.HasPendingDatabaseLink)
                Group("Recovery", [("Link created database", "database-retry")]);
        }
        if (vm.CanAddTabber) Group("Containers", [("Tabber", "tabber")]);
        Group("Text", [("Paragraph", "paragraph"), ("Title", "style:title"), ("Header", "style:heading-1"),
            ("Quote", "style:quote"), ("Code", "style:code")]);
        var customs = vm.StyleList.Where(style => !style.IsBuiltIn).ToArray();
        if (customs.Length > 0) Group("Custom styles", customs.Select(style => (style.Name, "style:" + style.Id)).ToArray());
        Group("Content", [("Checklist", "checklist"), ("Bulleted list", "bulleted"), ("Numbered list", "numbered"),
            ("Table", "table"), ("Graph", "graph"), ("Image…", "image"), ("Attachment…", "attachment")]);
        Group("Other", [("Freeform box", "freeform"), ("Divider", "divider")]);
        return rows.ToArray();
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Rows" => _rows,
            "HasNoMatches" => !_rows.Any(row => !row.IsHeading),
            "HasPlacement" => _menu.AnchorBlockId is not null && _placement is not null,
            "PlacementLabel" => _placement switch
            {
                "above" => "ABOVE THIS BLOCK", "below" => "BELOW THIS BLOCK", _ => "REPLACE THIS BLOCK",
            },
            "ChangeRequest" => _changeRequest,
            _ => null,
        };
        return value is not null;
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return ValueTask.CompletedTask;
        // A disabled, stale or fabricated row never grants insertion authority even if an event is
        // raised directly. The existing menu owner rechecks opening/page/document/placement/preview;
        // the domain insertion owner continues to perform the exact edit/revision admission.
        if (command == "ChooseInsertType" && parameter is TypeRow { IsAvailable: true, Tag: not null } row &&
            _rows.Any(current => ReferenceEquals(current, row)))
            _menu.Commit(row.Tag, _opening, _contentVersion, _owner, _placement);
        else if (command == "ChangeInsertDestination" && ReferenceEquals(parameter, _changeRequest))
            _menu.ChangeDestination(_opening, _contentVersion, _owner, _placement);
        return ValueTask.CompletedTask;
    }

    private void AttachRowState()
    {
        var buttons = Root.GetLogicalDescendants().OfType<Button>()
            .Concat(Root.GetVisualDescendants().OfType<Button>()).Distinct().ToArray();
        _choiceControls = buttons.Where(button => (AutomationProperties.GetName(button) ?? string.Empty)
            .StartsWith("Insert ", StringComparison.Ordinal)).ToArray();
        if (_choiceControls.Count != _rows.Count(row => !row.IsHeading))
            throw new InvalidOperationException("The compiled insertion catalogue did not render every projected choice.");
        // Preserve the actual trigger's local palette (including embedded dark or custom scoped
        // resources) and the existing focus/pointer cue. Declarative CUI supplies layout/geometry.
        foreach (var row in _choiceControls)
        {
            void Reconcile()
            {
                if (_disposed) return;
                var chosen = row.IsEffectivelyEnabled && (row.IsKeyboardFocusWithin || row.IsPointerOver);
                ToolbarBuilder.SetQuietToolbarControl(row, chosen, "Boards insertion type state", _paletteOwner);
                CuiPropertyPresentation.SetSelected(row, chosen);
            }
            Reconcile();
            row.GotFocus += (_, _) => Reconcile();
            row.LostFocus += (_, _) => Reconcile();
            row.PointerEntered += (_, _) => Reconcile();
            row.PointerExited += (_, _) => Reconcile();
            // Disabled types remain disabled and do not receive selected/pointer cues. Their
            // existing domain explanation is authored as separate readable supporting text.
            if (row.IsEnabled) InsertMenuContext.AttachRowCues(row);
        }
        foreach (var change in buttons.Where(button => AutomationProperties.GetName(button) == "Change the insert destination"))
        {
            // A separate destination action is reachable with Tab/click, not mistaken for the first
            // keyboard type choice. Keep its focus legible without resizing the inline header.
            void Reconcile()
            {
                if (_disposed) return;
                var chosen = change.IsKeyboardFocusWithin || change.IsPointerOver;
                ToolbarBuilder.SetQuietToolbarControl(change, chosen, "Boards insert destination change", _paletteOwner);
                CuiPropertyPresentation.SetSelected(change, chosen);
            }
            Reconcile();
            change.GotFocus += (_, _) => Reconcile();
            change.LostFocus += (_, _) => Reconcile();
            change.PointerEntered += (_, _) => Reconcile();
            change.PointerExited += (_, _) => Reconcile();
        }
    }

    internal IReadOnlyList<Button> KeyboardChoices => _disposed ? [] : _choiceControls;

    internal Task WhenActionsIdleAsync() => _loader.WhenActionsIdleAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var row in _choiceControls)
        {
            ToolbarBuilder.SetQuietToolbarControl(row, false, "Boards insertion type state", _paletteOwner);
            CuiPropertyPresentation.SetSelected(row, false);
        }
        _loader.Dispose();
    }

    private sealed record TypeRow(string Key, string Label, string? Tag, string? IconSource, string? Description)
        : ICuiBindingContext
    {
        public bool IsHeading => Tag is null;
        public bool IsAvailable => Tag is not null && Description is null;
        public bool HasDescription => Tag is not null && Description is not null;
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Key" => Key, "Label" => Label, "IsHeading" => IsHeading, "IsAvailable" => IsAvailable,
                "IconSource" => IconSource, "AccessibleName" => "Insert " + Label,
                "Description" => Description, "HasDescription" => HasDescription,
                _ => null,
            };
            return path == "Description" || value is not null;
        }
    }

    private static string InsertionIcon(string tag) => tag switch
    {
        "data-linked" or "database-retry" => "database",
        "database-tabs" or "table" => "table",
        "database-timeline" => "calendar",
        "tabber" => "layout",
        "style:quote" => "quote",
        "style:code" => "code",
        "checklist" => "check-circle",
        "bulleted" => "bulleted-list",
        "numbered" => "numbered-list",
        "graph" => "chart",
        "image" => "image",
        "attachment" => "paperclip",
        "freeform" => "box",
        "divider" => "minus",
        _ => "format-text",
    };
}
