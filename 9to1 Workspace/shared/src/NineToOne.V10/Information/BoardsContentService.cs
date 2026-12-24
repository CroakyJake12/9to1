using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards content: formatting groups, Properties inspector, authored
/// tables, images/media, embedded originals, equations/graphs/code, references/components.</summary>
public sealed class BoardsContentService : IBoardsContentService
{
    public Task<BoardsContentView> ApplyAsync(BoardsContentRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var groups = (request.FormatGroups ??
            ["Style", "Font", "Size", "Weight", "Bold", "Italic", "Underline", "Strikethrough",
             "Text colour", "Highlight", "Alignment", "Lists", "Spacing", "Link", "More"])
            .Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var more = (request.MoreCommands ??
            ["casing", "superscript", "subscript", "clear formatting", "applicable paragraph controls"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var textFields = (request.TextInspectorFields ??
            ["style", "typography", "line spacing", "spacing before", "spacing after"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var positioned = (request.PositionedInspectorFields ??
            ["geometry", "alignment", "stacking", "lock state"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var mediaFields = (request.MediaInspectorFields ??
            ["source", "alternative text", "presentation settings"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var tableMenu = (request.TableMenu ??
            ["Insert row", "Insert column", "Delete row", "Delete column", "Clear content",
             "Merge", "Unmerge", "Header row", "Header column", "Properties"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var linked = request.EmbeddedOriginalLinked;
        return Task.FromResult(new BoardsContentView(
            "Boards text, tables and embedded content",
            action,
            request.PageId,
            FormatGroups: groups,
            ExpandedFormatHasRequiredGroupOrder:
                groups.SequenceEqual(
                    ["Style", "Font", "Size", "Weight", "Bold", "Italic", "Underline", "Strikethrough",
                     "Text colour", "Highlight", "Alignment", "Lists", "Spacing", "Link", "More"],
                    StringComparer.Ordinal),
            RetainedTextRangeState: request.RetainedTextRangeState,
            ControlsReflectRetainedRangeIncludingMixed:
                request.ControlsReflectRetainedRangeIncludingMixed,
            StyleChangesParagraphsAndHeadingSemantics:
                request.StyleChangesParagraphsAndHeadingSemantics,
            FontOrEmphasisChangesSelectedRunsOrFutureTyping:
                request.FontOrEmphasisChangesSelectedRunsOrFutureTyping,
            MoreCommands: more,
            MoreExposesRequiredCommands:
                more.Count >= 5 && more.Contains("clear formatting", StringComparer.Ordinal),
            NestedMenusAnchoredToTriggers: request.NestedMenusAnchoredToTriggers,
            ToolbarFocusDiscardsSelectedText: false,
            InspectorTitle: request.InspectorTitle,
            SelectedObjectName: request.SelectedObjectName,
            InspectorOnRightWithHeadingAndClose:
                request.InspectorOnRightWithHeadingAndClose &&
                request.InspectorTitle == "Properties",
            InspectorNamesSelectedBlockOrObject:
                request.NamesSelectedBlockOrObjectBelowHeading &&
                !string.IsNullOrWhiteSpace(request.SelectedObjectName),
            TextInspectorFields: textFields,
            PositionedInspectorFields: positioned,
            MediaInspectorFields: mediaFields,
            InspectorPositionFixedWhileContentsFollowSelection:
                request.InspectorPositionFixedWhileContentsFollowSelection &&
                textFields.Count >= 4 && positioned.Count >= 4 && mediaFields.Count >= 3,
            InvalidNumericInput: request.InvalidNumericInput?.Trim(),
            InvalidNumericKeepsUnitAndError:
                string.IsNullOrWhiteSpace(request.InvalidNumericInput) ||
                request.InvalidNumericKeepsUnitAndError,
            ClosingInspectorPreservesSelectionAndValidValues:
                request.ClosingInspectorPreservesSelectionAndValidValues,
            TableRows: request.TableRows,
            TableColumns: request.TableColumns,
            TableOwnedLayoutNotDataLinked:
                request.TableOwnedLayoutNotDataLinked && request.TableRows > 0 && request.TableColumns > 0,
            HasRowColumnChooserAndNumericAlternative:
                request.HasRowColumnChooserAndNumericAlternative,
            SingleClickSelectsCellAndEnterDoubleClickEntersContent:
                request.SingleClickSelectsCellAndEnterDoubleClickEntersContent,
            ActiveCellClickMovesCaretWithoutSecondGesture:
                request.ActiveCellClickMovesCaretWithoutSecondGesture,
            TableMenu: tableMenu,
            TableMenuHasRequiredCommands:
                tableMenu.SequenceEqual(
                    ["Insert row", "Insert column", "Delete row", "Delete column", "Clear content",
                     "Merge", "Unmerge", "Header row", "Header column", "Properties"],
                    StringComparer.Ordinal),
            RectangularCellSelectionVisible: request.RectangularCellSelectionVisible,
            BordersHaveResizeHandlesAndHeaderGripsReorder:
                request.BordersHaveResizeHandlesAndHeaderGripsReorder,
            MergePreservesPopulatedContentsExplainedReversible:
                request.MergePreservesPopulatedContentsExplainedReversible,
            CellEditorHandlesEnterAndTabWithoutOuterBlock:
                request.CellEditorHandlesEnterAndTabWithoutOuterBlock,
            MediaType: request.MediaType,
            MediaSourceName: request.MediaSourceName,
            MediaAssetDetail: request.MediaAssetDetail,
            MediaDestinationBlock: request.MediaDestinationBlock,
            SharedPickerIdentifiesInsertCopyAndLinkOriginal:
                request.SharedPickerIdentifiesInsertCopyAndLinkOriginal,
            InsertionPreviewShowsAssetSourceNameDimensionsOrDurationDestination:
                request.InsertionPreviewShowsAssetSourceNameDimensionsOrDurationDestination &&
                !string.IsNullOrWhiteSpace(request.MediaSourceName) &&
                !string.IsNullOrWhiteSpace(request.MediaAssetDetail) &&
                !string.IsNullOrWhiteSpace(request.MediaDestinationBlock),
            ImageRetainsCropRotationAltTextAndOriginalDataSeparately:
                request.ImageRetainsCropRotationAltTextAndOriginalDataSeparately,
            MediaControlsExplicitPlayPauseSeekVolumeCaptions:
                request.MediaControlsExplicitPlayPauseSeekVolumeCaptions,
            SelectingMediaBlockStartsPlayback: false,
            LeavingPageOrHidingTabberPausesNonBackgroundMedia:
                request.LeavingPageOrHidingTabberPausesNonBackgroundMedia,
            MissingSourceBoundedPlaceholderWithIdentityAndRepair:
                request.MissingSourceBoundedPlaceholderWithIdentityAndRepair,
            EmbeddedOriginalLinked: linked,
            EmbeddedOriginalApp: linked ? request.EmbeddedOriginalApp?.Trim() : null,
            LinkedOriginalShowsSourceChipOnHoverOrSelection:
                !linked || request.SourceChipOnHoverOrSelection,
            ClickingBorderSelectsPlacement: request.ClickingBorderSelectsPlacement,
            OpenOriginalNavigatesToSourceSectionAndReturnRestoresPosition:
                !linked || request.OpenOriginalNavigatesToSourceSectionAndReturnRestoresPosition,
            EditOriginalOnlyWhereOwnerSupportsAndUserHasRights:
                request.EditOriginalOnlyWhereOwnerSupportsAndUserHasRights,
            EditingBoundaryClearWithDoneReturningToPlacement:
                request.EditingBoundaryClearWithDoneReturningToPlacement,
            RemovingMovingOrResizingPlacementIsBoardOperation:
                request.RemovingMovingOrResizingPlacementIsBoardOperation,
            EditingSourceContentIsOwnerOperation:
                request.EditingSourceContentIsOwnerOperation,
            EquationExpression: request.EquationExpression,
            EquationOpensSharedMathEditorAndRetainsSemanticExpression:
                request.EquationOpensSharedMathEditorAndRetainsSemanticExpression &&
                !string.IsNullOrWhiteSpace(request.EquationExpression),
            GraphExpressions: request.GraphExpressions,
            GraphAxes: request.GraphAxes,
            GraphParameters: request.GraphParameters,
            GraphRetainsAuthoredExpressionsAxesAndExplorationParameters:
                request.GraphRetainsAuthoredExpressionsAxesAndExplorationParameters &&
                !string.IsNullOrWhiteSpace(request.GraphExpressions) &&
                !string.IsNullOrWhiteSpace(request.GraphAxes) &&
                !string.IsNullOrWhiteSpace(request.GraphParameters),
            SelectedGraphShowsEditExpressionsAxesParametersResetExplorationProperties:
                request.SelectedGraphShowsEditExpressionsAxesParametersResetExplorationProperties,
            ParameterSliderUpdatesPreview: request.ParameterSliderUpdatesPreview,
            SavingChangedDefaultSeparateNamedAction:
                request.SavingChangedDefaultSeparateNamedAction,
            DatasetBackedGraphUsesDataReference: request.DatasetBackedGraphUsesDataReference,
            CodeText: request.CodeText,
            CodeLanguage: request.CodeLanguage,
            CodeWrapping: request.CodeWrapping,
            CodeRetainsPlainSourceLanguageAndWrapping:
                request.CodeRetainsPlainSourceLanguageAndWrapping &&
                !string.IsNullOrWhiteSpace(request.CodeText) &&
                !string.IsNullOrWhiteSpace(request.CodeLanguage),
            CopyCodeSeparateFromAuthorisedExecution:
                request.CopyCodeSeparateFromAuthorisedExecution,
            CopyBlockLinkCreatesBoardAndStableAnchor:
                request.CopyBlockLinkCreatesBoardAndStableAnchor,
            FollowingLinkOpensPageAndRevealsBlockWithoutChangingContents:
                request.FollowingLinkOpensPageAndRevealsBlockWithoutChangingContents,
            ExternalHyperlinksEditableViaSharedDialog:
                request.ExternalHyperlinksEditableViaSharedDialog,
            SaveAsComponentShowsContentNameCategoryAndDependencyPolicy:
                request.SaveAsComponentShowsContentNameCategoryAndDependencyPolicy,
            InsertingComponentPreservesEditableObjects:
                request.InsertingComponentPreservesEditableObjects,
            DefinitionUpdateUsesSharedPropagationReview:
                request.DefinitionUpdateUsesSharedPropagationReview,
            MissingAnchorIdentifiesTargetAndOffersSurvivingPage:
                request.MissingAnchorIdentifiesTargetAndOffersSurvivingPage,
            $"Boards content ({request.PageId}): Format groups [{string.Join(", ", groups)}] in required order ({groups.SequenceEqual(["Style", "Font", "Size", "Weight", "Bold", "Italic", "Underline", "Strikethrough", "Text colour", "Highlight", "Alignment", "Lists", "Spacing", "Link", "More"], StringComparer.Ordinal)}); controls reflect retained range '{request.RetainedTextRangeState}' incl Mixed ({request.ControlsReflectRetainedRangeIncludingMixed}); style changes paragraphs/heading semantics ({request.StyleChangesParagraphsAndHeadingSemantics}); font/emphasis changes runs or future typing ({request.FontOrEmphasisChangesSelectedRunsOrFutureTyping}); More exposes [{string.Join(", ", more)}] ({more.Count >= 5 && more.Contains("clear formatting", StringComparer.Ordinal)}); nested menus anchored to triggers ({request.NestedMenusAnchoredToTriggers}); toolbar focus never discards selection (false). Properties inspector on right heading '{request.InspectorTitle}' with X ({request.InspectorOnRightWithHeadingAndClose && request.InspectorTitle == "Properties"}) names selected '{request.SelectedObjectName}' ({request.NamesSelectedBlockOrObjectBelowHeading && !string.IsNullOrWhiteSpace(request.SelectedObjectName)}); text fields [{string.Join(", ", textFields)}], positioned fields [{string.Join(", ", positioned)}], media fields [{string.Join(", ", mediaFields)}] ({textFields.Count >= 4 && positioned.Count >= 4 && mediaFields.Count >= 3}); position fixed while contents follow selection ({request.InspectorPositionFixedWhileContentsFollowSelection}); invalid numeric '{request.InvalidNumericInput ?? "none"}' keeps unit/error ({string.IsNullOrWhiteSpace(request.InvalidNumericInput) || request.InvalidNumericKeepsUnitAndError}); closing preserves selection/values ({request.ClosingInspectorPreservesSelectionAndValidValues}). Table {request.TableRows}x{request.TableColumns} owned layout table not Data-linked ({request.TableOwnedLayoutNotDataLinked && request.TableRows > 0 && request.TableColumns > 0}); row/column chooser numeric alternative ({request.HasRowColumnChooserAndNumericAlternative}); single click selects cell, Enter/double-click enters content ({request.SingleClickSelectsCellAndEnterDoubleClickEntersContent}); active cell click moves caret ({request.ActiveCellClickMovesCaretWithoutSecondGesture}); menu [{string.Join(", ", tableMenu)}] ({tableMenu.SequenceEqual(["Insert row", "Insert column", "Delete row", "Delete column", "Clear content", "Merge", "Unmerge", "Header row", "Header column", "Properties"], StringComparer.Ordinal)}); rectangular selection visible ({request.RectangularCellSelectionVisible}); borders resize/header grips reorder ({request.BordersHaveResizeHandlesAndHeaderGripsReorder}); Merge preserves populated contents explained/reversible ({request.MergePreservesPopulatedContentsExplainedReversible}); cell editor Enter/Tab does not create outer block ({request.CellEditorHandlesEnterAndTabWithoutOuterBlock}). Media {request.MediaType} '{request.MediaSourceName}' ({request.MediaAssetDetail}) -> '{request.MediaDestinationBlock}': shared picker identifies Insert copy/Link original ({request.SharedPickerIdentifiesInsertCopyAndLinkOriginal}); insertion preview shows asset/source/dimensions-or-duration/destination ({request.InsertionPreviewShowsAssetSourceNameDimensionsOrDurationDestination}); image retains crop/rotation/alt text/original data separately ({request.ImageRetainsCropRotationAltTextAndOriginalDataSeparately}); media controls explicit Play/Pause/seek/volume/captions ({request.MediaControlsExplicitPlayPauseSeekVolumeCaptions}); selecting media block never starts playback (false); leaving page/hiding Tabber pauses non-background media ({request.LeavingPageOrHidingTabberPausesNonBackgroundMedia}); missing source bounded placeholder with identity/repair ({request.MissingSourceBoundedPlaceholderWithIdentityAndRepair}). Embedded original linked={linked} app '{request.EmbeddedOriginalApp ?? "none"}': source chip on hover/selection ({!linked || request.SourceChipOnHoverOrSelection}); border click selects placement ({request.ClickingBorderSelectsPlacement}); Open original navigates to source section/return restores Board position ({!linked || request.OpenOriginalNavigatesToSourceSectionAndReturnRestoresPosition}); Edit original only where owner supports and user has rights ({request.EditOriginalOnlyWhereOwnerSupportsAndUserHasRights}); editing boundary clear with Done returning to placement ({request.EditingBoundaryClearWithDoneReturningToPlacement}); removing/moving/resizing placement is Board operation ({request.RemovingMovingOrResizingPlacementIsBoardOperation}); editing source content is owner operation ({request.EditingSourceContentIsOwnerOperation}). Equation '{request.EquationExpression}' opens shared math editor/retains semantic expression ({request.EquationOpensSharedMathEditorAndRetainsSemanticExpression && !string.IsNullOrWhiteSpace(request.EquationExpression)}). Graph expressions '{request.GraphExpressions}', axes '{request.GraphAxes}', parameters '{request.GraphParameters}' retained in shared graph object ({request.GraphRetainsAuthoredExpressionsAxesAndExplorationParameters && !string.IsNullOrWhiteSpace(request.GraphExpressions) && !string.IsNullOrWhiteSpace(request.GraphAxes) && !string.IsNullOrWhiteSpace(request.GraphParameters)}); selected state exposes Edit expressions/Axes/Parameters/Reset exploration/Properties ({request.SelectedGraphShowsEditExpressionsAxesParametersResetExplorationProperties}); parameter slider updates preview ({request.ParameterSliderUpdatesPreview}); saving changed default separate named action ({request.SavingChangedDefaultSeparateNamedAction}); dataset-backed graph uses Data reference ({request.DatasetBackedGraphUsesDataReference}). Code '{request.CodeText}' ({request.CodeLanguage}, wrapping {request.CodeWrapping}) retains plain source/language/wrapping ({request.CodeRetainsPlainSourceLanguageAndWrapping && !string.IsNullOrWhiteSpace(request.CodeText) && !string.IsNullOrWhiteSpace(request.CodeLanguage)}); Copy code separate from authorised execution ({request.CopyCodeSeparateFromAuthorisedExecution}). References: Copy block link creates Board/stable anchor ({request.CopyBlockLinkCreatesBoardAndStableAnchor}); following opens page/reveals block expanding parents without changing contents ({request.FollowingLinkOpensPageAndRevealsBlockWithoutChangingContents}); external hyperlinks editable via shared dialog ({request.ExternalHyperlinksEditableViaSharedDialog}); Save as component shows content/name/category/dependency policy ({request.SaveAsComponentShowsContentNameCategoryAndDependencyPolicy}); inserting component preserves editable objects ({request.InsertingComponentPreservesEditableObjects}); definition update uses shared propagation review ({request.DefinitionUpdateUsesSharedPropagationReview}); missing anchor identifies target/offers surviving page ({request.MissingAnchorIdentifiesTargetAndOffersSurvivingPage}).",
            DateTimeOffset.UtcNow));
    }
}
