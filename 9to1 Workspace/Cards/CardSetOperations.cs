using System.Text.Json;

namespace HavenOS.Apps.Cards;

/// <summary>
/// Pure revision-aware Cards domain operations. Callers must first obtain Home/Files
/// permission, provide trusted actor/scope, commit with the owning store's CAS,
/// and use the existing Study and shared-document engines. No I/O or grants here.
/// </summary>
public static class CardSetOperations
{
    public static CardSet Create(string ownerScope, string title, Guid? setId = null, Guid? artifactId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerScope) || string.IsNullOrWhiteSpace(title))
            throw Fail(CardFailureCode.InvalidState, "Owner/scope and title are required.");
        if (setId == Guid.Empty || artifactId == Guid.Empty)
            throw Fail(CardFailureCode.InvalidState, "Stable IDs must not be empty.");
        return new CardSet
        {
            SetId = setId ?? Guid.NewGuid(),
            ArtifactId = artifactId ?? Guid.NewGuid(),
            OwnerScope = ownerScope,
            Title = title.Trim(),
        };
    }

    // An atomic bulk operation: invalid inputs produce no changed CardSet.
    // The persistence owner commits the returned revision using compare-and-swap.
    public static CardSet AddCards(CardSet set, IEnumerable<(CardSide Front, CardSide Back)> draftCards,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        ArgumentNullException.ThrowIfNull(draftCards);
        var drafts = draftCards.ToArray();
        if (drafts.Length == 0)
            throw Fail(CardFailureCode.InvalidState, "At least one card is required.");
        foreach (var (front, back) in drafts)
        {
            if (front is null || back is null)
                throw Fail(CardFailureCode.InvalidContent, "Both card sides are required.");
            front.Validate();
            back.Validate();
        }

        var result = set.Cards.ToList();
        foreach (var (front, back) in drafts)
        {
            result.Add(new CardEntry
            {
                CardId = Guid.NewGuid(),
                Front = CloneSide(front),
                Back = CloneSide(back),
            });
        }
        return Next(set, result);
    }

    /// <summary>
    /// Register canonical Files assets as metadata only. The Files authority must
    /// confirm each referenced asset and its hash before invoking this operation.
    /// No bytes are uploaded and no external permission is granted here.
    /// </summary>
    public static CardSet RegisterAssets(CardSet set, IEnumerable<CardAssetReference> assets,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        ArgumentNullException.ThrowIfNull(assets);
        CardAssetReference[] incoming = assets.ToArray();
        if (incoming.Length == 0)
            throw Fail(CardFailureCode.InvalidContent, "At least one asset is required.");

        var seen = new HashSet<Guid>(set.Assets.Select(asset => asset.AssetId));
        foreach (CardAssetReference asset in incoming)
        {
            if (asset is null)
                throw Fail(CardFailureCode.InvalidContent, "Asset entries cannot be null.");
            asset.Validate();
            if (!seen.Add(asset.AssetId))
                throw Fail(CardFailureCode.DuplicateAsset, "An AssetID may only appear once in a set.");
        }
        return set with
        {
            Revision = checked(set.Revision + 1),
            Assets = set.Assets.Concat(incoming.Select(asset => asset with
            {
                Extensions = asset.Extensions?.ToDictionary(pair => pair.Key,
                    pair => pair.Value.Clone(), StringComparer.Ordinal),
            })).ToArray(),
        };
    }

    public static CardSet EditSide(CardSet set, Guid cardId, bool isFront, CardSide replacement,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        ArgumentNullException.ThrowIfNull(replacement);
        replacement.Validate();
        var cards = set.Cards.ToArray();
        int index = ActiveCardIndex(cards, cardId);
        var original = cards[index];
        var content = CloneSide(replacement);
        cards[index] = isFront
            ? original with { Front = content, Revision = checked(original.Revision + 1) }
            : original with { Back = content, Revision = checked(original.Revision + 1) };
        return Next(set, cards);
    }

    /// <summary>
    /// Apply multiple side edits as one atomic set revision. An invalid or stale
    /// card rejects the entire batch; no caller-owned source is modified.
    /// </summary>
    public static CardSet BulkEditSides(CardSet set, IEnumerable<CardSideEdit> edits,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        ArgumentNullException.ThrowIfNull(edits);
        CardSideEdit[] batch = edits.ToArray();
        if (batch.Length == 0)
            throw Fail(CardFailureCode.InvalidContent, "At least one side edit is required.");

        var updated = set.Cards.ToArray();
        var seen = new HashSet<Guid>();
        foreach (CardSideEdit edit in batch)
        {
            if (edit is null || !seen.Add(edit.CardId))
                throw Fail(CardFailureCode.DuplicateCard, "Each CardID may occur only once in an atomic edit.");
            if (edit.Front is null && edit.Back is null)
                throw Fail(CardFailureCode.InvalidContent, "A side edit must replace at least one side.");
            edit.Front?.Validate();
            edit.Back?.Validate();

            int index = ActiveCardIndex(updated, edit.CardId);
            CardEntry original = updated[index];
            if (original.Revision != edit.ExpectedCardRevision)
                throw Fail(CardFailureCode.RevisionConflict,
                    $"Card {edit.CardId:D} is at revision {original.Revision}, not {edit.ExpectedCardRevision}.");

            updated[index] = original with
            {
                Front = edit.Front is null ? original.Front : CloneSide(edit.Front),
                Back = edit.Back is null ? original.Back : CloneSide(edit.Back),
                Revision = checked(original.Revision + 1),
            };
        }

        return Next(set, updated);
    }

    public static CardSet Duplicate(CardSet set, Guid cardId, long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        var cards = set.Cards.ToList();
        int index = ActiveCardIndex(cards, cardId);
        CardEntry original = cards[index];
        cards.Insert(index + 1, original with
        {
            CardId = Guid.NewGuid(),
            Front = CloneSide(original.Front),
            Back = CloneSide(original.Back),
            Revision = 1,
            Extensions = CloneExtensions(original.Extensions),
            CustomGroups = original.CustomGroups is null ? null
                : original.CustomGroups.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        });
        return Next(set, cards);
    }

    public static CardSet AssignGrouping(CardSet set, Guid cardId, string? subjectId, string? topicId,
        IReadOnlyDictionary<string, string>? customGroups, long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        var cards = set.Cards.ToArray();
        int index = ActiveCardIndex(cards, cardId);
        CardEntry original = cards[index];
        cards[index] = original with
        {
            SubjectId = subjectId,
            TopicId = topicId,
            CustomGroups = customGroups?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            Revision = checked(original.Revision + 1),
        };
        return Next(set, cards);
    }

    public static CardSet RenameSet(CardSet set, string title,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        if (string.IsNullOrWhiteSpace(title))
            throw Fail(CardFailureCode.InvalidState, "A set title is required.");
        string renamed = title.Trim();
        return string.Equals(set.Title, renamed, StringComparison.Ordinal)
            ? set
            : set with { Title = renamed, Revision = checked(set.Revision + 1) };
    }

    /// <summary>
    /// Reorder by visible position, without moving a hidden tombstone into a
    /// visible viewport or changing its original physical membership slot.
    /// </summary>
    public static CardSet MoveVisible(CardSet set, Guid cardId, int destinationIndex,
        long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        var live = set.Cards.Where(card => !card.IsDeleted).ToList();
        int currentIndex = live.FindIndex(card => card.CardId == cardId);
        if (currentIndex < 0)
        {
            _ = ActiveCardIndex(set.Cards, cardId);
            throw Fail(CardFailureCode.CardNotFound, "CardID is not present in this set.");
        }
        if (destinationIndex < 0 || destinationIndex >= live.Count)
            throw Fail(CardFailureCode.InvalidOrdering, "Visible destination is outside the live card list.");
        if (destinationIndex == currentIndex)
            return set;
        CardEntry moving = live[currentIndex];
        live.RemoveAt(currentIndex);
        live.Insert(destinationIndex, moving);
        int liveIndex = 0;
        CardEntry[] reordered = set.Cards.Select(card =>
            card.IsDeleted ? card : live[liveIndex++]).ToArray();
        return Next(set, reordered);
    }

    // newIndex addresses the entire ordered membership including hidden tombstones.
    public static CardSet Move(CardSet set, Guid cardId, int newIndex, long expectedRevision,
        CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        var cards = set.Cards.ToList();
        int oldIndex = ActiveCardIndex(cards, cardId);
        if (newIndex < 0 || newIndex >= cards.Count)
            throw Fail(CardFailureCode.InvalidOrdering, "The destination index is outside the set.");
        var card = cards[oldIndex];
        cards.RemoveAt(oldIndex);
        cards.Insert(newIndex, card);
        return Next(set, cards);
    }

    public static CardDeletePreview PreviewDelete(CardSet set, IEnumerable<Guid> cardIds)
    {
        Validate(set);
        ArgumentNullException.ThrowIfNull(cardIds);
        Guid[] ids = cardIds.ToArray();
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length)
            throw Fail(CardFailureCode.DuplicateCard, "A nonempty set of distinct CardIDs is required.");
        foreach (Guid id in ids)
            _ = ActiveCardIndex(set.Cards, id);
        return new CardDeletePreview(set.Revision, ids);
    }

    // Callers MUST obtain the inherited destructive-operation approval before committing.
    public static CardSet SoftDelete(CardSet set, CardDeletePreview preview, CardInteractionMode mode)
    {
        ArgumentNullException.ThrowIfNull(preview);
        EnsureWritable(set, preview.ExpectedSetRevision, mode);
        var cards = set.Cards.ToArray();
        if (preview.CardIds.Count == 0 || preview.CardIds.Distinct().Count() != preview.CardIds.Count)
            throw Fail(CardFailureCode.DuplicateCard, "A nonempty set of distinct CardIDs is required.");
        foreach (Guid id in preview.CardIds)
        {
            int index = ActiveCardIndex(cards, id);
            cards[index] = cards[index] with
            {
                IsDeleted = true,
                Revision = checked(cards[index].Revision + 1),
            };
        }
        return Next(set, cards);
    }

    public static CardSet Restore(CardSet set, Guid cardId, long expectedRevision, CardInteractionMode mode)
    {
        EnsureWritable(set, expectedRevision, mode);
        var cards = set.Cards.ToArray();
        int index = Array.FindIndex(cards, card => card.CardId == cardId);
        if (index < 0)
            throw Fail(CardFailureCode.CardNotFound, "CardID is not present in this set.");
        if (!cards[index].IsDeleted)
            throw Fail(CardFailureCode.InvalidState, "Card has not been deleted.");
        cards[index] = cards[index] with
        {
            IsDeleted = false,
            Revision = checked(cards[index].Revision + 1),
        };
        return Next(set, cards);
    }

    public static IReadOnlyList<CardEntry> Search(CardSet set, string searchText)
    {
        Validate(set);
        ArgumentNullException.ThrowIfNull(searchText);
        string query = searchText.Trim();
        return set.Cards.Where(card => !card.IsDeleted
            && MatchesSearch(card, query))
            .ToArray();
    }

    // One predicate for list, paged and navigation search. Search only the
    // caller-authorised set's known side hints and visible grouping values;
    // never traverse opaque documents, extension data or review history.
    internal static bool MatchesSearch(CardEntry card, string query)
    {
        if (card.IsDeleted) return false;
        if (query.Length == 0) return true;
        bool Contains(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        return Contains(card.Front.SearchText) || Contains(card.Back.SearchText)
            || Contains(card.SubjectId) || Contains(card.TopicId)
            || (card.CustomGroups?.Values.Any(Contains) ?? false);
    }

    /// <summary>
    /// Return at most 100 visible entries and one has-more flag, suitable for
    /// a virtualised viewport. SearchText is a derived index, not rich content.
    /// </summary>
    public static CardPage GetPage(CardSet set, int offset, int pageSize,
        string? query = null, string? subjectId = null, string? topicId = null,
        long? expectedRevision = null)
    {
        Validate(set);
        if (expectedRevision is not null && set.Revision != expectedRevision.Value)
            throw Fail(CardFailureCode.RevisionConflict,
                $"The requested page belongs to revision {expectedRevision}, not {set.Revision}.");
        if (offset < 0 || pageSize < 1 || pageSize > 100)
            throw Fail(CardFailureCode.InvalidPage, "Page offset must be nonnegative and size must be 1–100.");

        string search = query?.Trim() ?? string.Empty;
        IEnumerable<CardEntry> filtered = set.Cards.Where(card => !card.IsDeleted
            && (subjectId is null || string.Equals(card.SubjectId, subjectId, StringComparison.Ordinal))
            && (topicId is null || string.Equals(card.TopicId, topicId, StringComparison.Ordinal))
            && MatchesSearch(card, search));
        CardEntry[] window = filtered.Skip(offset).Take(pageSize + 1).ToArray();
        bool hasMore = window.Length > pageSize;
        return new CardPage(set.SetId, set.Revision, offset,
            hasMore ? window[..pageSize] : window, hasMore);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<CardEntry>> Group(
        CardSet set, CardGroupingKind kind, string? customGroupKey = null)
    {
        Validate(set);
        if (kind == CardGroupingKind.Custom && string.IsNullOrWhiteSpace(customGroupKey))
            throw Fail(CardFailureCode.InvalidState, "Custom grouping requires a key.");
        return set.Cards.Where(card => !card.IsDeleted)
            .GroupBy(card => kind switch
            {
                CardGroupingKind.Subject => card.SubjectId ?? "Unassigned",
                CardGroupingKind.Topic => card.TopicId ?? "Unassigned",
                CardGroupingKind.Custom => card.CustomGroups is not null
                    && card.CustomGroups.TryGetValue(customGroupKey!, out string? label)
                    && !string.IsNullOrWhiteSpace(label) ? label : "Unassigned",
                _ => set.SetId.ToString("D"),
            }, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<CardEntry>)group.ToArray(), StringComparer.Ordinal);
    }

    // Rating is allowed in View but never mutates the shared CardSet. The caller
    // must persist this via the user's review store and issue Study evidence when
    // a valid canonical TopicID has been established by Study.
    public static CardReviewRecord PreparePersonalReview(
        CardSet set, Guid cardId, string principalId, CardReviewRating rating, DateTimeOffset reviewedAt)
    {
        Validate(set);
        if (string.IsNullOrWhiteSpace(principalId))
            throw Fail(CardFailureCode.InvalidState, "An authenticated principal is required.");
        if (!Enum.IsDefined(rating))
            throw Fail(CardFailureCode.InvalidState, "Unknown review rating.");
        CardEntry card = set.Cards[ActiveCardIndex(set.Cards, cardId)];
        return new CardReviewRecord(principalId, cardId, set.SetId, card.TopicId, rating,
            "CardsReview", reviewedAt) { ReviewedCardRevision = card.Revision };
    }

    public static string ExportJson(CardSet set)
    {
        Validate(set);
        string json = JsonSerializer.Serialize(set);
        try
        {
            // Extension metadata and opaque rich documents can themselves emit
            // duplicate names. Never return an export that our importer cannot
            // interpret without silently choosing one of those values.
            using JsonDocument document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            return json;
        }
        catch (JsonException exception)
        {
            throw new CardOperationException(CardFailureCode.InvalidContent,
                $"Invalid Cards JSON export: {exception.Message}");
        }
    }

    public static CardSet ImportJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            // Reject ambiguous members at every depth, including decoded names
            // inside opaque rich content and extension metadata, before admission.
            using JsonDocument document = JsonDocument.Parse(json,
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(nameof(CardSet.SchemaVersion), out JsonElement version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out _))
                throw Fail(CardFailureCode.InvalidContent,
                    "Import requires an explicit integer SchemaVersion and a Cards object.");
            CardSet? set = JsonSerializer.Deserialize<CardSet>(json);
            if (set is null)
                throw Fail(CardFailureCode.InvalidContent, "The Cards payload is empty.");
            Validate(set);
            return set;
        }
        catch (JsonException exception)
        {
            throw new CardOperationException(CardFailureCode.InvalidContent,
                $"Invalid Cards JSON payload: {exception.Message}");
        }
    }

    /// <summary>
    /// Lossy delimited export (f.vii.3): Front/Back search text with an
    /// explicit loss note. Rich formatting, assets and review history are
    /// lost; Native JSON remains the editable copy.
    /// </summary>
    public static string ExportDelimited(CardSet set, char delimiter)
    {
        Validate(set);
        if (delimiter is not (',' or '\t' or ';'))
            throw Fail(CardFailureCode.InvalidContent, "Delimited export requires a comma, tab or semicolon delimiter.");
        string Escape(string value) =>
            value.Contains(delimiter) || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
                ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        string kind = delimiter == '\t' ? "TSV" : "CSV";
        var lines = new List<string>
        {
            $"# {kind} export loses rich formatting, assets and review history; use Native JSON for an editable copy.",
            $"Front{delimiter}Back"
        };
        lines.AddRange(set.Cards.Where(card => !card.IsDeleted)
            .Select(card => $"{Escape(card.Front.SearchText)}{delimiter}{Escape(card.Back.SearchText)}"));
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Mapping-page preview for delimited import (f.vii.2): resolves column
    /// mapping (explicit indices win; -1 auto-maps from header names when
    /// <see cref="CardDelimitedMapping.HasHeader"/> is set, then Front=0/
    /// Back=1) and reports a per-row outcome without creating anything.
    /// </summary>
    public static CardDelimitedImportPreview PreviewDelimitedImport(string text, char delimiter,
        CardDelimitedMapping mapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(mapping);
        if (delimiter is not (',' or '\t' or ';'))
            throw Fail(CardFailureCode.InvalidContent, "Delimited import requires a comma, tab or semicolon delimiter.");
        if (mapping.FrontColumn < -1 || mapping.BackColumn < -1 || mapping.LabelColumn < -1
            || mapping.SubjectColumn < -1 || mapping.TopicColumn < -1 || mapping.AssetColumn < -1)
            throw Fail(CardFailureCode.InvalidContent, "Mapping columns must be -1 (auto/unmapped) or a nonnegative index.");

        var rows = ParseDelimitedRows(text, delimiter);
        // Leading "# ..." rows are export loss notes (see ExportDelimited);
        // they are not data and must not become the heading row.
        var dataStart = 0;
        while (dataStart < rows.Count && rows[dataStart].Length > 0
            && rows[dataStart][0].TrimStart().StartsWith('#'))
            dataStart++;
        string[]? header = null;
        if (mapping.HasHeader)
        {
            if (dataStart >= rows.Count || rows[dataStart].All(string.IsNullOrWhiteSpace))
                throw Fail(CardFailureCode.InvalidContent, "The first row must contain column headings.");
            header = rows[dataStart];
            dataStart++;
        }

        int HeaderIndex(string name) => header is null ? -1
            : Array.FindIndex(header, cell => string.Equals(cell.Trim(), name, StringComparison.OrdinalIgnoreCase));
        int Resolve(int explicitColumn, string name, int fallback)
        {
            if (explicitColumn >= 0) return explicitColumn;
            int fromHeader = HeaderIndex(name);
            return fromHeader >= 0 ? fromHeader : fallback;
        }
        var resolved = new CardDelimitedMapping(
            FrontColumn: Resolve(mapping.FrontColumn, "Front", 0),
            BackColumn: Resolve(mapping.BackColumn, "Back", 1),
            LabelColumn: Resolve(mapping.LabelColumn, "Label", -1),
            SubjectColumn: Resolve(mapping.SubjectColumn, "Subject", -1),
            TopicColumn: Resolve(mapping.TopicColumn, "Topic", -1),
            AssetColumn: Resolve(mapping.AssetColumn, "Asset", -1),
            HasHeader: mapping.HasHeader);
        var mapped = new[] { resolved.FrontColumn, resolved.BackColumn, resolved.LabelColumn,
            resolved.SubjectColumn, resolved.TopicColumn, resolved.AssetColumn }
            .Where(column => column >= 0).ToArray();
        if (mapped.Distinct().Count() != mapped.Length)
            throw Fail(CardFailureCode.InvalidContent, "Each source column may be mapped only once.");

        int needed = Math.Max(resolved.FrontColumn, resolved.BackColumn) + 1;
        var outcomes = new List<CardDelimitedRowOutcome>();
        for (int index = dataStart; index < rows.Count; index++)
        {
            var cells = rows[index];
            int rowNumber = index + 1;
            if (cells.All(cell => string.IsNullOrWhiteSpace(cell)))
            {
                outcomes.Add(new CardDelimitedRowOutcome(rowNumber, false, "Empty row excluded.", null, null));
                continue;
            }
            if (cells.Length < needed)
            {
                outcomes.Add(new CardDelimitedRowOutcome(rowNumber, false,
                    $"Row has {cells.Length} column(s); Front/Back mapping needs at least {needed}.", null, null));
                continue;
            }
            string front = cells[resolved.FrontColumn];
            string back = cells[resolved.BackColumn];
            if (string.IsNullOrWhiteSpace(front) || string.IsNullOrWhiteSpace(back))
            {
                outcomes.Add(new CardDelimitedRowOutcome(rowNumber, false,
                    string.IsNullOrWhiteSpace(front) ? "Front is empty." : "Back is empty.", front, back));
                continue;
            }
            string? Cell(int column) => column >= 0 && column < cells.Length
                && !string.IsNullOrWhiteSpace(cells[column]) ? cells[column].Trim() : null;
            string note = cells.Length > mapped.Max() + 1
                ? $" Extra unmapped columns ignored ({cells.Length - mapped.Length} of {cells.Length})."
                : string.Empty;
            if (Cell(resolved.AssetColumn) is { } asset)
                note += $" Asset reference \u201c{asset}\u201d is not imported from delimited text (unsupported).";
            outcomes.Add(new CardDelimitedRowOutcome(rowNumber, true, "Valid." + note, front, back,
                Cell(resolved.LabelColumn), Cell(resolved.SubjectColumn), Cell(resolved.TopicColumn)));
        }
        return new CardDelimitedImportPreview(resolved, outcomes);
    }

    /// <summary>
    /// Create a new set from delimited Front/Back data (f.vii.2). Invalid
    /// non-empty rows block the import unless the caller explicitly chooses
    /// Include valid rows only; either way no partial set is created.
    /// Simplified imports carry plain text blocks: unsupported formatting
    /// in the source is identified in the preview outcomes, never hidden.
    /// </summary>
    public static CardSet ImportDelimited(string text, char delimiter, string ownerScope, string title,
        CardDelimitedMapping mapping, bool includeValidRowsOnly)
    {
        var preview = PreviewDelimitedImport(text, delimiter, mapping);
        var invalid = preview.Rows.Where(row => !row.IsValid
            && !row.Message.StartsWith("Empty row", StringComparison.Ordinal)).ToArray();
        if (invalid.Length > 0 && !includeValidRowsOnly)
            throw Fail(CardFailureCode.InvalidContent,
                $"Import has {invalid.Length} invalid row(s); first is row {invalid[0].RowNumber}: {invalid[0].Message} " +
                "Choose Include valid rows only to import the valid rows.");
        var valid = preview.Rows.Where(row => row.IsValid).ToArray();
        if (valid.Length == 0)
            throw Fail(CardFailureCode.InvalidContent, "No valid rows to import.");

        var created = Create(ownerScope, title);
        var added = AddCards(created,
            valid.Select(row => (TextSide(row.Front!), TextSide(row.Back!))).ToArray(),
            created.Revision, CardInteractionMode.Edit);
        var grouped = added with
        {
            Cards = added.Cards.Select((card, index) => valid[index] is { } row
                && (row.Subject is not null || row.Topic is not null || row.Label is not null)
                ? card with
                {
                    SubjectId = row.Subject ?? card.SubjectId,
                    TopicId = row.Topic ?? card.TopicId,
                    CustomGroups = row.Label is null ? card.CustomGroups :
                        new Dictionary<string, string> { ["Label"] = row.Label }
                }
                : card).ToArray()
        };
        Validate(grouped);
        return grouped;
    }

    /// <summary>
    /// Plain-text draft for simplified Front/Back entry (bulk create grid and
    /// Paste TSV, f.vii.5; delimited import, f.vii.2). The side is a real
    /// structured text block, honestly carrying no rich formatting.
    /// </summary>
    public static CardDraft PlainTextDraft(string front, string back)
    {
        ArgumentNullException.ThrowIfNull(front);
        ArgumentNullException.ThrowIfNull(back);
        return new CardDraft(TextSide(front), TextSide(back));
    }

    internal static CardSide TextSide(string value)
    {
        var document = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["blocks"] = new object[] { new Dictionary<string, object> { ["type"] = "text", ["value"] = value } }
        });
        return new CardSide { DocumentFormat = "9to1.shared-productivity/1", Document = document, SearchText = value };
    }

    /// <summary>
    /// Preview bulk-create rows (f.vii.5): each row needs both Front and Back;
    /// completely empty rows are excluded with a visible count, never created.
    /// </summary>
    public static CardBulkCreatePreview PreviewBulkCreateRows(
        IEnumerable<(string Front, string Back, string? Note)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var previewRows = new List<CardBulkCreateRow>();
        var excludedEmpty = 0;
        var rowNumber = 0;
        foreach (var (front, back, note) in rows)
        {
            rowNumber++;
            if (string.IsNullOrWhiteSpace(front) && string.IsNullOrWhiteSpace(back))
            {
                excludedEmpty++;
                continue;
            }
            string? error = string.IsNullOrWhiteSpace(front) ? "Front is empty."
                : string.IsNullOrWhiteSpace(back) ? "Back is missing or empty." : null;
            previewRows.Add(new CardBulkCreateRow(rowNumber, front ?? string.Empty, back ?? string.Empty, error, note));
        }
        return new CardBulkCreatePreview(previewRows, excludedEmpty);
    }

    /// <summary>
    /// Parse Paste-TSV bulk-create text (f.vii.5): the first two tab columns
    /// map to Front and Back; extra columns are reported on the row, rows
    /// without both columns are malformed, and empty rows are excluded.
    /// </summary>
    public static CardBulkCreatePreview PreviewBulkCreateTsv(string tsv)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tsv);
        var parsed = new List<(string, string, string?)>();
        foreach (var line in tsv.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'))
        {
            if (line.Length == 0)
            {
                parsed.Add((string.Empty, string.Empty, null));
                continue;
            }
            var cells = line.Split('\t');
            var note = cells.Length > 2
                ? $"Extra columns ignored: {cells.Length - 2} beyond Front/Back." : null;
            parsed.Add((cells[0], cells.Length > 1 ? cells[1] : string.Empty, note));
        }
        return PreviewBulkCreateRows(parsed);
    }

    private static List<string[]> ParseDelimitedRows(string text, char delimiter)
    {
        var rows = new List<string[]>();
        var cells = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        var fieldStarted = false;
        void EndField() { cells.Add(field.ToString()); field.Clear(); fieldStarted = false; }
        void EndRow() { EndField(); rows.Add(cells.ToArray()); cells.Clear(); }
        for (int index = 0; index < text.Length; index++)
        {
            char current = text[index];
            if (inQuotes)
            {
                if (current == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"') { field.Append('"'); index++; }
                    else inQuotes = false;
                }
                else field.Append(current);
                continue;
            }
            if (current == '"' && !fieldStarted) { inQuotes = true; fieldStarted = true; }
            else if (current == delimiter) EndField();
            else if (current == '\n') EndRow();
            else if (current == '\r') { /* handled by \n or trailing flush */ }
            else { field.Append(current); fieldStarted = true; }
        }
        if (inQuotes)
            throw Fail(CardFailureCode.InvalidContent, "Delimited text has an unterminated quoted field.");
        if (fieldStarted || field.Length > 0 || cells.Count > 0) EndRow();
        return rows;
    }

    private static CardSet Next(CardSet set, IEnumerable<CardEntry> cards) =>
        set with { Revision = checked(set.Revision + 1), Cards = cards.ToArray() };

    private static void EnsureWritable(CardSet set, long expectedRevision, CardInteractionMode mode)
    {
        Validate(set);
        if (mode != CardInteractionMode.Edit)
            throw Fail(CardFailureCode.ViewIsReadOnly, "Card content cannot be changed from View mode.");
        if (set.Revision != expectedRevision)
            throw Fail(CardFailureCode.RevisionConflict,
                $"Expected set revision {expectedRevision}, but current revision is {set.Revision}.");
    }

    private static int ActiveCardIndex(IReadOnlyList<CardEntry> cards, Guid cardId)
    {
        int index = -1;
        for (int i = 0; i < cards.Count; i++)
        {
            if (cards[i].CardId != cardId) continue;
            index = i;
            break;
        }
        if (index < 0)
            throw Fail(CardFailureCode.CardNotFound, "CardID is not present in this set.");
        if (cards[index].IsDeleted)
            throw Fail(CardFailureCode.CardAlreadyDeleted, "This card is deleted.");
        return index;
    }

    public static void Validate(CardSet? set)
    {
        if (set is null || set.SetId == Guid.Empty || set.ArtifactId == Guid.Empty
            || string.IsNullOrWhiteSpace(set.Title) || string.IsNullOrWhiteSpace(set.OwnerScope)
            || set.Cards is null || set.Assets is null || set.Revision < 1)
            throw Fail(CardFailureCode.InvalidState, "The card set has invalid identity or metadata.");
        if (set.SchemaVersion != 1)
            throw Fail(CardFailureCode.UnsupportedSchema, "This Cards schema requires migration.");
        var assetIds = new HashSet<Guid>();
        foreach (CardAssetReference asset in set.Assets)
        {
            if (asset is null)
                throw Fail(CardFailureCode.InvalidContent, "Asset entries cannot be null.");
            asset.Validate();
            if (!assetIds.Add(asset.AssetId))
                throw Fail(CardFailureCode.DuplicateAsset, "Duplicate asset identities are not valid.");
        }
        var unique = new HashSet<Guid>();
        foreach (CardEntry card in set.Cards)
        {
            if (card is null || card.CardId == Guid.Empty || !unique.Add(card.CardId)
                || card.Revision < 1 || card.Front is null || card.Back is null)
                throw Fail(CardFailureCode.InvalidState, "Invalid or duplicated card membership.");
            card.Front.Validate();
            card.Back.Validate();
        }
    }

    private static CardSide CloneSide(CardSide side) => side with
    {
        Document = side.Document.Clone(),
        Extensions = CloneExtensions(side.Extensions),
    };

    private static Dictionary<string, JsonElement>? CloneExtensions(Dictionary<string, JsonElement>? source) =>
        source?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);

    private static CardOperationException Fail(CardFailureCode code, string message) => new(code, message);
}

/// <summary>Delimited import column mapping (f.vii.2). A column of -1 means
/// auto (from header names, then Front/Back defaults) or unmapped.</summary>
public sealed record CardDelimitedMapping(
    int FrontColumn = -1,
    int BackColumn = -1,
    int LabelColumn = -1,
    int SubjectColumn = -1,
    int TopicColumn = -1,
    int AssetColumn = -1,
    bool HasHeader = false);

/// <summary>One delimited row's import outcome; invalid rows stay inspectable.</summary>
public sealed record CardDelimitedRowOutcome(
    int RowNumber,
    bool IsValid,
    string Message,
    string? Front,
    string? Back,
    string? Label = null,
    string? Subject = null,
    string? Topic = null);

/// <summary>One bulk-create row (f.vii.5). RowNumber is the stable row
/// identity within the draft; Error blocks creation unless the caller
/// explicitly includes valid rows only. Note reports non-blocking issues.</summary>
public sealed record CardBulkCreateRow(int RowNumber, string Front, string Back, string? Error, string? Note = null);

/// <summary>Bulk-create preview: reviewable rows plus the excluded-empty count.</summary>
public sealed record CardBulkCreatePreview(IReadOnlyList<CardBulkCreateRow> Rows, int ExcludedEmptyCount)
{
    public IReadOnlyList<CardBulkCreateRow> ValidRows => Rows.Where(row => row.Error is null).ToArray();
    public IReadOnlyList<CardBulkCreateRow> ErrorRows => Rows.Where(row => row.Error is not null).ToArray();
}

/// <summary>Resolved mapping plus per-row outcomes from the mapping-page preview.</summary>
public sealed record CardDelimitedImportPreview(
    CardDelimitedMapping Mapping,
    IReadOnlyList<CardDelimitedRowOutcome> Rows)
{
    public int ValidCount => Rows.Count(row => row.IsValid);
    public int InvalidCount => Rows.Count(row => !row.IsValid
        && !row.Message.StartsWith("Empty row", StringComparison.Ordinal));
}
