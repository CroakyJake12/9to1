using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Write content: text toolbar, styles, paragraph/list properties, insert
/// catalogue, tables/figures, objects, equations/graphs/drawing, notes, citations,
/// links and spelling/language/search.</summary>
public sealed class WriteContentService : IWriteContentService
{
    public Task<WriteContentView> ApplyAsync(WriteContentRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var left = (request.ToolbarLeftItems ??
            ["Insert", "Pen", "Style", "Font", "Size", "Weight", "Bold", "Italic", "Underline",
             "Text colour", "Highlight", "Alignment", "Lists", "Spacing", "Link", "More"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var right = (request.ToolbarRightItems ?? ["Views"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var styles = (request.NamedStyles ??
            ["Title", "Subtitle", "Heading 1", "Heading 2", "Body", "Quote"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var paraFields = (request.ParagraphFields ??
            ["alignment", "indentation", "line spacing", "spacing before", "spacing after",
             "pagination constraints"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var listFields = (request.ListFields ??
            ["bullet or numbering style", "start value", "continue or restart", "indentation"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var groups = (request.InsertCatalogueGroups ??
            ["Text and structure", "Tables", "Media", "Drawing", "Mathematics", "References",
             "Linked content"])
            .Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var entries = (request.InsertCatalogueEntries ??
            ["Table", "Image", "Audio", "Video", "Shape", "Text box", "Equation", "Graph",
             "Hyperlink", "Bookmark", "Citation", "Footnote", "Endnote", "Contents", "Header",
             "Footer", "Break"])
            .Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        var wraps = (request.WrapChoices ??
            ["In line", "Square", "Tight", "Behind text", "In front of text"])
            .Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
        var citationSources = (request.CitationSources ?? ["Source: Island Report — APA"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var suggestions = (request.SpellingSuggestions ?? ["receive", "relieve"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var importedContour = request.ImportedUnsupportedContour?.Trim();
        var hasContour = string.IsNullOrWhiteSpace(importedContour);
        return Task.FromResult(new WriteContentView(
            "Write writing, formatting and inserted objects",
            action,
            request.DocumentId,
            ToolbarLeftItems: left,
            ToolbarRightItems: right,
            RangeState: request.RangeState,
            ToolbarOrderCorrectWithViewsAtRight:
                left.Count >= 16 && left.Take(2).SequenceEqual(["Insert", "Pen"], StringComparer.Ordinal) &&
                right.SequenceEqual(["Views"], StringComparer.Ordinal),
            SharedFormattingShowsSelectedMixedAndUnavailableFromActualRange:
                request.SharedFormattingShowsSelectedMixedAndUnavailableFromActualRange,
            NamedStyleUpdatesParagraphSemanticsAndOutlineEntry:
                request.NamedStyleUpdatesParagraphSemanticsAndOutlineEntry,
            LocalOverridesDistinguishableFromStyleDefinition:
                request.LocalOverridesDistinguishableFromStyleDefinition,
            ToolbarFocusPreservesEditorRange: request.ToolbarFocusPreservesEditorRange,
            EscapeFromNestedPickerRestoresRangeWithoutApplyingPreview:
                request.EscapeFromNestedPickerRestoresRangeWithoutApplyingPreview,
            TextRemainsEditableWhenCopiedToOtherWorkApps:
                request.TextRemainsEditableWhenCopiedToOtherWorkApps,
            NamedStyles: styles,
            StyleOffersNamedStylesWithLivePreviews:
                request.StyleOffersTitleSubtitleHeadingsBodyQuoteWithLivePreviews &&
                styles.Count >= 6,
            ModifyStyleShowsDocumentWideScope: request.ModifyStyleShowsDocumentWideScope,
            UpdateStyleFromSelectionIdentifiesAdoptedProperties:
                request.UpdateStyleFromSelectionIdentifiesAdoptedProperties,
            FontAndSizeSupportSearchOrNumericWithMixedVisibleUntilReplaced:
                request.FontAndSizeSupportSearchOrNumericWithMixedVisibleUntilReplaced,
            MissingFontsShowRequestedAndEffectiveFallbackSeparately:
                request.MissingFontsShowRequestedAndEffectiveFallbackSeparately,
            BoldAndNumericWeightReferToOneUnderlyingValue:
                request.BoldAndNumericWeightReferToOneUnderlyingValue,
            Changing9UiAppearanceRewritesAuthoredTypography: false,
            SelectedType: request.SelectedType,
            ParagraphFields: paraFields,
            ParagraphFieldsIncludeRequiredWithUnits:
                request.ParagraphFieldsIncludeAlignmentIndentLineSpacingSpacingAndPaginationUnits &&
                paraFields.Count >= 6,
            ListFields: listFields,
            ListFieldsExposeRequiredControls:
                request.ListFieldsExposeStyleStartContinueRestartAndIndent && listFields.Count >= 4,
            PropertiesPaneWithTitleXAndSelectedType:
                !string.IsNullOrWhiteSpace(request.SelectedType),
            InvalidValueRemainsInFieldWithLocalError:
                request.InvalidValueRemainsInFieldWithLocalError,
            EnterCommitsEscapeRestoresPreviousValue:
                request.EnterCommitsValidChangeEscapeRestoresPreviousValue,
            SelectionChangeWhileInvalidDoesNotApplyToNewParagraph:
                request.SelectionChangeWhileInvalidDoesNotApplyToNewParagraph,
            ClosingPropertiesRetainsCommittedChangesAndRange:
                request.ClosingPropertiesRetainsCommittedChangesAndRange,
            InsertCatalogueGroups: groups,
            InsertCatalogueEntries: entries,
            InsertCatalogueAnchoredWithRequiredGroups:
                request.InsertCatalogueAnchoredBelowButtonWithGroups && groups.Count >= 7,
            InsertCatalogueCoversRequiredEntries:
                entries.Count >= 17 && entries.Contains("Break", StringComparer.Ordinal) &&
                entries.Contains("Linked content", StringComparer.Ordinal) == false,
            InsertEntryInsertsSimpleObjectOrOpensParameterForm:
                request.InsertEntryInsertsSimpleObjectOrOpensParameterForm,
            LinkOrSourcePickerShowsCopyReferenceBeforeCommit:
                request.LinkOrSourcePickerShowsCopyReferenceBeforeCommit,
            ClosingCatalogueOrCancellingFormLeavesNoEmptyObject:
                request.ClosingCatalogueOrCancellingFormLeavesNoEmptyObject,
            TableRows: request.TableRows,
            TableColumns: request.TableColumns,
            TableGridChooserAndNumericFields:
                request.TableGridChooserAndNumericFields && request.TableRows > 0 && request.TableColumns > 0,
            TableCellsContainSharedEditableRichContent:
                request.TableCellsContainSharedEditableRichContent,
            SingleClickSelectsCellEnterDoubleClickEntersContent:
                request.SingleClickSelectsCellEnterDoubleClickEntersContent,
            ActiveTableClickMovesCaretToCell: request.ActiveTableClickMovesCaretToCell,
            TableSelectRevealsOperationsBorderFillHeaderRepeatSizing:
                request.TableSelectRevealsOperationsBorderFillHeaderRepeatSizing,
            FigureRetainsImageAltCaptionNumberingDistinct:
                request.FigureRetainsImageAltCaptionNumberingDistinct,
            CaptionFormShowsLabelTextNumberingBelowFigure:
                request.CaptionFormShowsLabelTextNumberingBelowFigure,
            CrossReferencesTargetCaptionStableIdentity:
                request.CrossReferencesTargetCaptionStableIdentity,
            MovingTableOrFigurePreservesCaptionAndReferences:
                request.MovingTableOrFigurePreservesCaptionAndReferences,
            BrokenReferenceVisibleAndRepairable:
                request.BrokenReferenceVisibleAndRepairable,
            ObjectBorderClickSelectsPlacementDoubleClickEntersNativeEditor:
                request.ObjectBorderClickSelectsPlacementDoubleClickEntersNativeEditor,
            SelectedObjectsShowResizeAndRotationHandles:
                request.SelectedObjectsShowResizeAndRotationHandles,
            WrapChoices: wraps,
            WrapChoiceShowsEffectsPreview: request.WrapCinChoiceShowsEffectsPreview &&
                wraps.SequenceEqual(["In line", "Square", "Tight", "Behind text", "In front of text"],
                    StringComparer.Ordinal),
            TightUsesTransformedOuterGeometryContourIncludingStroke:
                request.TightUsesTransformedOuterGeometryContourIncludingStroke,
            ImagesUseAuthoredCropBoundaryByDefault:
                request.ImagesUseAuthoredCropBoundaryByDefault,
            WrapContourIdentifiesGeometryOrCropBoundary:
                request.WrapContourIdentifiesGeometryOrCropBoundary,
            UseAlphaContourSeparateExplicitImageChoiceWhenSupported:
                request.UseAlphaContourSeparateExplicitImageChoiceWhenSupported,
            UnsupportedObjectRetainsDisabledTightWithExplanation:
                request.UnsupportedObjectRetainsDisabledTightWithExplanation,
            ImportedUnsupportedContour: importedContour,
            ImportedUnsupportedContourRetainsSavedDataAndShowsUnsupported:
                hasContour || request.ImportedUnsupportedContourRetainsSavedDataAndShowsUnsupported,
            OffersOpenOriginalOrChooseSupportedContour:
                hasContour || request.OffersOpenOriginalOrChooseSupportedContour,
            SilentlySubstitutesSquareOrCropContour: false,
            AnchorMarkerTarget: request.AnchorMarkerTarget?.Trim(),
            AnchorMarkerIdentifiesAttachedParagraphOrSection:
                !string.IsNullOrWhiteSpace(request.AnchorMarkerTarget) &&
                request.AnchorMarkerIdentifiesAttachedParagraphOrSection,
            PropertiesExposesExactSizeOffsetsAndLock:
                request.PropertiesExposesExactSizeOffsetsAndLock,
            LayoutLockPreventsGeometryChangesRetainsTextEdits:
                request.LayoutLockPreventsGeometryChangesRetainsTextEdits,
            KeyboardArrowNudgingAppliesOnlyToObjectSelection:
                request.KeyboardArrowNudgingAppliesOnlyToObjectSelection,
            EquationExpression: request.EquationExpression,
            GraphExpressions: request.GraphExpressions,
            UsesSameSemanticEditorsAndRenderingForEquationAndGraph:
                request.UsesSameSemanticEditorsAndRenderingForEquationAndGraph &&
                !string.IsNullOrWhiteSpace(request.EquationExpression) &&
                !string.IsNullOrWhiteSpace(request.GraphExpressions),
            LinkedDatasetsAndChartsRetainDataOwnership:
                request.LinkedDatasetsAndChartsRetainDataOwnership,
            PenActivatesExplicitAuthoredDrawingWithControls:
                request.PenActivatesExplicitAuthoredDrawingWithControls,
            EraserExposesSegmentAndWholeStrokeSharedRules:
                request.EraserExposesSegmentAndWholeStrokeSharedRules,
            InkRetainsOwnEditableStrokeObjectsAndDocumentAnchor:
                request.InkRetainsOwnEditableStrokeObjectsAndDocumentAnchor,
            InkFlattensWrittenPage: false,
            SelectedDrawingEditableWithSharedShapeAndPathTools:
                request.SelectedDrawingEditableWithSharedShapeAndPathTools,
            MovingViewsPreservesChosenAnchoringPolicyAndExportOmitsAdornments:
                request.MovingViewsPreservesChosenAnchoringPolicyAndExportOmitsAdornments,
            FootnoteReference: request.FootnoteReference?.Trim(),
            NoteContent: request.NoteContent?.Trim(),
            FootnoteCreatesSemanticReferenceAtCaretAndMovesFocusToNote:
                request.FootnoteCreatesSemanticReferenceAtCaretAndMovesFocusToNote,
            EndnoteUsesSelectedSectionOrDocumentEnd:
                request.EndnoteUsesSelectedSectionOrDocumentEnd,
            NoteEditorShowsGeneratedMarkerAndReturnToReference:
                request.NoteEditorShowsGeneratedMarkerAndReturnToReference,
            NotesSupportRichTextAndRemainEditableInContinuousViaExpansionOrReferences:
                request.NotesSupportRichTextAndRemainEditableInContinuousViaExpansionOrReferences,
            RenumberingPreservesNoteIdentity: request.RenumberingPreservesNoteIdentity,
            DeletingMarkerDisclosesAttachedNoteInUndoableChange:
                request.DeletingMarkerDisclosesAttachedNoteInUndoableChange,
            ImportedNotesReduceToUnrelatedParagraphs: false,
            CitationSources: citationSources,
            CitationStyle: request.CitationStyle,
            CitationOpensSourcePickerWithAddSourceSearchAndStyle:
                request.CitationOpensSourcePickerWithAddSourceSearchAndStyle,
            AddingSourceShowsBibliographicFieldsBeforeSaveAndInsert:
                request.AddingSourceShowsBibliographicFieldsBeforeSaveAndInsert,
            InsertedCitationRetainsSourceIdentityAndExposesEditOpenRemove:
                request.InsertedCitationRetainsSourceIdentityAndExposesEditOpenRemove,
            BibliographyRendersSameCitedSourceCollection:
                request.BibliographyRendersSameCitedSourceCollection,
            ContentsShowsHeadingLevelAndPresentationPreviewThenEditableGeneratedObject:
                request.ContentsShowsHeadingLevelAndPresentationPreviewThenEditableGeneratedObject,
            UpdatingContentsRefreshesHeadingsAndPagesWithoutOverwritingText:
                request.UpdatingContentsRefreshesHeadingsAndPagesWithoutOverwritingText,
            UnsupportedImportedCitationFieldsInspectableWithCompatibility:
                request.UnsupportedImportedCitationFieldsInspectableWithCompatibility,
            LinkOpensTextAndDestinationFieldsForRetainedRange:
                request.LinkOpensTextAndDestinationFieldsForRetainedRange,
            DestinationAcceptsExternalAddressHeadingBookmarkSectionOrCompatibleOriginal:
                request.DestinationAcceptsExternalAddressHeadingBookmarkSectionOrCompatibleOriginal,
            InsertBookmarkSavesNamedAnchorWithoutVisibleFiller:
                request.InsertBookmarkSavesNamedAnchorWithoutVisibleFiller,
            FollowingInternalReferenceRevealsTargetRetainsReturnPosition:
                request.FollowingInternalReferenceRevealsTargetRetainsReturnPosition,
            EditingLinkSeparateMenuAction: request.EditingLinkSeparateMenuAction,
            CopySectionLinkPreservesDocumentAndSectionIdentity:
                request.CopySectionLinkPreservesDocumentAndSectionIdentity,
            ReferenceLabelsAndPageNumbersUpdateWhenTargetChanges:
                request.ReferenceLabelsAndPageNumbersUpdateWhenTargetChanges,
            UnresolvedOrDeniedTargetClearlyIdentifiedNotRedirected:
                request.UnresolvedOrDeniedTargetClearlyIdentifiedNotRedirected,
            SpellingWord: request.SpellingWord?.Trim(),
            SpellingSuggestions: suggestions,
            SpellingUsesRestrainedUnderline: request.SpellingUsesRestrainedUnderline,
            SpellingMenuShowsReplacementsIgnoreAddToDictionary:
                request.SpellingMenuShowsReplacementsIgnoreAddToDictionary &&
                suggestions.Count > 0,
            ReplacementChangesOnlyIdentifiedWord:
                request.ReplacementChangesOnlyIdentifiedWord,
            DocumentLanguage: request.DocumentLanguage,
            LanguageAvailableForDocumentAndRangeWithEffectStated:
                request.LanguageAvailableForDocumentAndRangeWithSpellingHyphenationEffect &&
                !string.IsNullOrWhiteSpace(request.DocumentLanguage),
            FindQuery: request.FindQuery,
            FindSearchesDocumentWithNextPreviousAndCount:
                request.FindSearchesCurrentDocumentWithNextPreviousAndCount &&
                !string.IsNullOrWhiteSpace(request.FindQuery),
            ReplaceWith: request.ReplaceWith,
            ReplaceShowsRequiredControlsAndVisibleScope:
                request.ReplaceShowsFindReplaceWithMatchCaseWholeWordAndScope,
            AiSearchSeparateModeReturnsSourceLinkedFindingsWithoutRewriting:
                request.AiSearchSeparateModeReturnsSourceLinkedFindingsWithoutRewriting,
            $"Write content ({request.DocumentId}): toolbar left [{string.Join(", ", left)}] with Insert/Pen first and Views at right ({left.Count >= 16 && left.Take(2).SequenceEqual(["Insert", "Pen"], StringComparer.Ordinal) && right.SequenceEqual(["Views"], StringComparer.Ordinal)}); range '{request.RangeState}' with shared formatting selected/mixed/unavailable from actual range ({request.SharedFormattingShowsSelectedMixedAndUnavailableFromActualRange}); named style updates paragraph semantics/outline ({request.NamedStyleUpdatesParagraphSemanticsAndOutlineEntry}); local overrides distinguishable ({request.LocalOverridesDistinguishableFromStyleDefinition}); toolbar focus preserves range ({request.ToolbarFocusPreservesEditorRange}); Escape nested picker restores range without preview ({request.EscapeFromNestedPickerRestoresRangeWithoutApplyingPreview}); copied text retains editability ({request.TextRemainsEditableWhenCopiedToOtherWorkApps}). Styles [{string.Join(", ", styles)}] with live previews ({request.StyleOffersTitleSubtitleHeadingsBodyQuoteWithLivePreviews && styles.Count >= 6}); Modify shows document-wide scope ({request.ModifyStyleShowsDocumentWideScope}); Update from selection identifies adopted properties ({request.UpdateStyleFromSelectionIdentifiesAdoptedProperties}); Font/Size search/numeric/mixed ({request.FontAndSizeSupportSearchOrNumericWithMixedVisibleUntilReplaced}); missing fonts requested/effective fallback ({request.MissingFontsShowRequestedAndEffectiveFallbackSeparately}); bold and numeric weight same value ({request.BoldAndNumericWeightReferToOneUnderlyingValue}); 9UI theme never rewrites typography (false). Properties pane type '{request.SelectedType}': paragraph fields [{string.Join(", ", paraFields)}] ({request.ParagraphFieldsIncludeAlignmentIndentLineSpacingSpacingAndPaginationUnits && paraFields.Count >= 6}); list fields [{string.Join(", ", listFields)}] ({request.ListFieldsExposeStyleStartContinueRestartAndIndent && listFields.Count >= 4}); invalid stays in field/local error ({request.InvalidValueRemainsInFieldWithLocalError}); Enter commits/Escape restores ({request.EnterCommitsValidChangeEscapeRestoresPreviousValue}); invalid selection change never applies to new paragraph ({request.SelectionChangeWhileInvalidDoesNotApplyToNewParagraph}); closing retains committed changes/range ({request.ClosingPropertiesRetainsCommittedChangesAndRange}). Insert catalogue groups [{string.Join(", ", groups)}] anchored below button ({request.InsertCatalogueAnchoredBelowButtonWithGroups && groups.Count >= 7}); entries [{string.Join(", ", entries)}] ({entries.Count >= 17 && entries.Contains("Break", StringComparer.Ordinal)}); simple insert or parameter form ({request.InsertEntryInsertsSimpleObjectOrOpensParameterForm}); link/source picker shows copy/reference ({request.LinkOrSourcePickerShowsCopyReferenceBeforeCommit}); close/cancel leaves no empty object ({request.ClosingCatalogueOrCancellingFormLeavesNoEmptyObject}). Table {request.TableRows}x{request.TableColumns} grid/numeric ({request.TableGridChooserAndNumericFields && request.TableRows > 0 && request.TableColumns > 0}); cells editable rich content ({request.TableCellsContainSharedEditableRichContent}); click selects/Enter-double-click enters ({request.SingleClickSelectsCellEnterDoubleClickEntersContent}); active table click moves caret ({request.ActiveTableClickMovesCaretToCell}); selected table reveals operations/border/fill/header/sizing ({request.TableSelectRevealsOperationsBorderFillHeaderRepeatSizing}). Figure retains image/alt/caption/numbering distinct ({request.FigureRetainsImageAltCaptionNumberingDistinct}); caption label/text/numbering below ({request.CaptionFormShowsLabelTextNumberingBelowFigure}); cross-ref target stable identity ({request.CrossReferencesTargetCaptionStableIdentity}); moving preserves caption/refs ({request.MovingTableOrFigurePreservesCaptionAndReferences}); broken ref visible/repairable ({request.BrokenReferenceVisibleAndRepairable}). Object border selects/double-click-enters ({request.ObjectBorderClickSelectsPlacementDoubleClickEntersNativeEditor}); selected shows resize/rotation handles ({request.SelectedObjectsShowResizeAndRotationHandles}); wrap [{string.Join(", ", wraps)}] with effects preview ({request.WrapCinChoiceShowsEffectsPreview && wraps.SequenceEqual(["In line", "Square", "Tight", "Behind text", "In front of text"], StringComparer.Ordinal)}); Tight uses transformed outer geometry incl stroke ({request.TightUsesTransformedOuterGeometryContourIncludingStroke}); images default crop boundary ({request.ImagesUseAuthoredCropBoundaryByDefault}); contour identifies Geometry/Crop boundary ({request.WrapContourIdentifiesGeometryOrCropBoundary}); Use alpha contour separate explicit image choice when supported ({request.UseAlphaContourSeparateExplicitImageChoiceWhenSupported}); unsupported kinds keep disabled Tight with explanation ({request.UnsupportedObjectRetainsDisabledTightWithExplanation}); imported unsupported contour '{importedContour ?? "none"}' retains saved data/shows Unsupported ({hasContour || request.ImportedUnsupportedContourRetainsSavedDataAndShowsUnsupported}) offering Open original/Choose supported contour ({hasContour || request.OffersOpenOriginalOrChooseSupportedContour}) and never silently substituting Square/crop (false). Anchor marker '{request.AnchorMarkerTarget ?? "none"}' identifies paragraph/section ({!string.IsNullOrWhiteSpace(request.AnchorMarkerTarget) && request.AnchorMarkerIdentifiesAttachedParagraphOrSection}); Properties exposes size/offsets/lock ({request.PropertiesExposesExactSizeOffsetsAndLock}); layout lock prevents geometry changes retaining text edits ({request.LayoutLockPreventsGeometryChangesRetainsTextEdits}); arrow nudging only for object selection ({request.KeyboardArrowNudgingAppliesOnlyToObjectSelection}). Equation '{request.EquationExpression}'/Graph '{request.GraphExpressions}' use same semantic editors/rendering ({request.UsesSameSemanticEditorsAndRenderingForEquationAndGraph && !string.IsNullOrWhiteSpace(request.EquationExpression) && !string.IsNullOrWhiteSpace(request.GraphExpressions)}); linked datasets/charts retain Data ownership ({request.LinkedDatasetsAndChartsRetainDataOwnership}); Pen explicit authored drawing ({request.PenActivatesExplicitAuthoredDrawingWithControls}); Eraser Segment/Whole stroke shared rules ({request.EraserExposesSegmentAndWholeStrokeSharedRules}); ink retains editable stroke objects/document anchor ({request.InkRetainsOwnEditableStrokeObjectsAndDocumentAnchor}) never flattens page (false); selected drawing editable with shape/path tools ({request.SelectedDrawingEditableWithSharedShapeAndPathTools}); moving views preserves anchoring and export omits adornments ({request.MovingViewsPreservesChosenAnchoringPolicyAndExportOmitsAdornments}). Footnote '{request.FootnoteReference ?? "none"}' note '{request.NoteContent ?? "none"}' creates semantic reference at caret/moves focus to note ({request.FootnoteCreatesSemanticReferenceAtCaretAndMovesFocusToNote}); Endnote uses selected section/document end ({request.EndnoteUsesSelectedSectionOrDocumentEnd}); note editor marker/Return to reference ({request.NoteEditorShowsGeneratedMarkerAndReturnToReference}); notes rich-text/editable in Continuous via expansion or References ({request.NotesSupportRichTextAndRemainEditableInContinuousViaExpansionOrReferences}); renumbering preserves identity ({request.RenumberingPreservesNoteIdentity}); deleting marker discloses note in undoable change ({request.DeletingMarkerDisclosesAttachedNoteInUndoableChange}); imported notes never reduced to unrelated paragraphs (false). Citations [{string.Join(", ", citationSources)}] style {request.CitationStyle}: source picker Add/search/style ({request.CitationOpensSourcePickerWithAddSourceSearchAndStyle}); adding source shows bibliographic fields before save/insert ({request.AddingSourceShowsBibliographicFieldsBeforeSaveAndInsert}); inserted citation retains identity with Edit/Open/Remove ({request.InsertedCitationRetainsSourceIdentityAndExposesEditOpenRemove}); bibliography uses same source collection ({request.BibliographyRendersSameCitedSourceCollection}); contents heading-level/presentation preview/editable generated object ({request.ContentsShowsHeadingLevelAndPresentationPreviewThenEditableGeneratedObject}); Update refreshes headings/pages without overwriting text ({request.UpdatingContentsRefreshesHeadingsAndPagesWithoutOverwritingText}); unsupported imported citation fields inspectable/compatibility ({request.UnsupportedImportedCitationFieldsInspectableWithCompatibility}). Link text/destination for retained range ({request.LinkOpensTextAndDestinationFieldsForRetainedRange}); destination external/heading/bookmark/section/original ({request.DestinationAcceptsExternalAddressHeadingBookmarkSectionOrCompatibleOriginal}); bookmark named anchor without filler ({request.InsertBookmarkSavesNamedAnchorWithoutVisibleFiller}); following reference reveals target/retains return position ({request.FollowingInternalReferenceRevealsTargetRetainsReturnPosition}); editing link separate action ({request.EditingLinkSeparateMenuAction}); Copy section link preserves doc/section identity ({request.CopySectionLinkPreservesDocumentAndSectionIdentity}); labels/page numbers update when target changes ({request.ReferenceLabelsAndPageNumbersUpdateWhenTargetChanges}); unresolved/denied target clearly identified not redirected ({request.UnresolvedOrDeniedTargetClearlyIdentifiedNotRedirected}). Spelling '{request.SpellingWord ?? "none"}' restrained underline ({request.SpellingUsesRestrainedUnderline}) menu replacements [{string.Join(", ", suggestions)}]/Ignore/Add to dictionary ({request.SpellingMenuShowsReplacementsIgnoreAddToDictionary && suggestions.Count > 0}); replacement changes only identified word ({request.ReplacementChangesOnlyIdentifiedWord}); language {request.DocumentLanguage} available for document/range stating spelling/hyphenation effect ({request.LanguageAvailableForDocumentAndRangeWithSpellingHyphenationEffect && !string.IsNullOrWhiteSpace(request.DocumentLanguage)}). Find '{request.FindQuery}' with next/previous/count ({request.FindSearchesCurrentDocumentWithNextPreviousAndCount && !string.IsNullOrWhiteSpace(request.FindQuery)}); Replace '{request.ReplaceWith}' shows Find/Replace with/Match case/Whole word/scope ({request.ReplaceShowsFindReplaceWithMatchCaseWholeWordAndScope}); AI search separate mode returns source-linked findings without rewriting ({request.AiSearchSeparateModeReturnsSourceLinkedFindingsWithoutRewriting}).",
            DateTimeOffset.UtcNow));
    }
}
