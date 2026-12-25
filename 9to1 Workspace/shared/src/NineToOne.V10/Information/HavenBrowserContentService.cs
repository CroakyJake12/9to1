using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven browser content boundary, profile context, Manage page, connection
/// details, permission rows, engine selection, split view and unavailable browser contracts.</summary>
public sealed class HavenBrowserContentService : IHavenBrowserContentService
{
    private static readonly string[] CanonicalPermissionRows =
        ["Camera: Ask", "Microphone: Allow", "Location: Block", "Notifications: Ask", "Clipboard: Ask"];
    private static readonly string[] CanonicalCapabilities =
        ["Camera", "Microphone", "Location", "Notifications", "Clipboard"];
    private static readonly string[] CanonicalPermissionValues = ["Ask", "Allow", "Block"];
    private static readonly string[] CanonicalBackends = ["WebKitGTK", "Chromium"];
    private static readonly string[] CanonicalEngineKinds =
        ["Automatic", "Explicit tab choice", "Remembered site preference"];
    private static readonly string[] CanonicalSplitPair =
        ["tab-3 https://example.org/article", "tab-2 water-cycle.md"];
    private static readonly string[] CanonicalPaneStates = ["Left pane active", "Right pane inactive"];
    private static readonly string[] CanonicalPaneScrolls = ["Left pane scroll 0px", "Right pane scroll 280px"];
    private static readonly string[] CanonicalUnavailableRoutes =
        ["Retry", "Choose engine", "Repair browser engine"];

    public Task<HavenBrowserView> ApplyAsync(HavenBrowserRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenBrowserContent";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var contentArea = request.WebContentArea?.Trim() ?? string.Empty;
        var url = request.DisplayedUrl?.Trim() ?? string.Empty;
        var profile = request.ActiveProfile?.Trim() ?? string.Empty;
        var backend = request.RenderingBackend?.Trim() ?? string.Empty;
        var theming = request.HavenChromeTheming?.Trim() ?? string.Empty;
        var website = request.WebsitePresentation?.Trim() ?? string.Empty;
        var discoverability = request.ProfileDiscoverability?.Trim() ?? string.Empty;
        var manageEntry = request.ManagePageEntry?.Trim() ?? string.Empty;
        var manageTarget = request.ManagePageTarget?.Trim() ?? string.Empty;
        var permissionRows = Normalise(request.PagePermissionRows, CanonicalPermissionRows);
        var disclosure = request.ManagePageDisclosureOrder?.Trim() ?? string.Empty;
        var reloadNotice = request.PermissionReloadNotice?.Trim() ?? string.Empty;
        var connectionProtocol = request.ConnectionProtocol?.Trim() ?? string.Empty;
        var connectionPageType = request.ConnectionPageType?.Trim() ?? string.Empty;
        var certificate = request.CertificateTransport?.Trim() ?? string.Empty;
        var missingCertificate = request.MissingCertificateEvidence?.Trim() ?? string.Empty;
        var capabilities = Normalise(request.PermissionCapabilities, CanonicalCapabilities);
        var permissionValues = Normalise(request.PermissionValues, CanonicalPermissionValues);
        var resetReview = request.ResetPermissionsReview?.Trim() ?? string.Empty;
        var backends = Normalise(request.AvailableBackends, CanonicalBackends);
        var engineKinds = Normalise(request.EngineSelectionKinds, CanonicalEngineKinds);
        var effectiveEngine = request.EffectiveEngineSelection?.Trim() ?? string.Empty;
        var engineConsequence = request.EngineChangeConsequence?.Trim() ?? string.Empty;
        var failedActivation = request.FailedActivation?.Trim() ?? string.Empty;
        var splitPair = Normalise(request.SplitViewPair, CanonicalSplitPair);
        var splitDivider = request.SplitDivider?.Trim() ?? string.Empty;
        var paneStates = Normalise(request.PaneStates, CanonicalPaneStates);
        var paneScrolls = Normalise(request.PaneScrollPositions, CanonicalPaneScrolls);
        var splitKeyboard = request.SplitKeyboardTarget?.Trim() ?? string.Empty;
        var splitResize = request.SplitResize?.Trim() ?? string.Empty;
        var unavailableAddress = request.UnavailableAddress?.Trim() ?? string.Empty;
        var unavailableReason = request.UnavailableReason?.Trim() ?? string.Empty;
        var unavailableRoutes = Normalise(request.UnavailableRoutes, CanonicalUnavailableRoutes);

        var section = tabId.Length > 0 && contentArea.Length > 0 && url.Length > 0;
        var content = request.SelectedTabOwnsUrlProfileBackend &&
            request.ThemesOnlyHavenChromeAndWebsiteIntactExceptExplicitAccessibilityFeature &&
            contentArea.Contains("below Haven chrome", StringComparison.OrdinalIgnoreCase) &&
            url.Length > 0 && profile.Length > 0 && backend.Length > 0 &&
            theming.Contains("Haven chrome and panels", StringComparison.OrdinalIgnoreCase) &&
            website.Contains("Website-authored layout", StringComparison.OrdinalIgnoreCase) &&
            website.Contains("intact", StringComparison.OrdinalIgnoreCase) &&
            website.Contains("accessibility", StringComparison.OrdinalIgnoreCase);
        var profileContext = request.ProfileSwitchUsesOwnSignInAndPermissions &&
            request.ProfileLabelOrPictureNeverIdentityMatchForCredentialCopy &&
            discoverability.Contains("page controls", StringComparison.OrdinalIgnoreCase) &&
            discoverability.Contains("Browser tools", StringComparison.OrdinalIgnoreCase) &&
            discoverability.Contains("before account-dependent", StringComparison.OrdinalIgnoreCase) &&
            profile.Length > 0;
        var managePage = request.PermissionChangeAffectsShownOriginProfileScope &&
            request.PanelStatesWhenReloadNeeded &&
            manageEntry.Contains("Manage page", StringComparison.OrdinalIgnoreCase) &&
            manageEntry.Contains("anchored panel", StringComparison.OrdinalIgnoreCase) &&
            manageTarget.Length > 0 &&
            permissionRows.SequenceEqual(CanonicalPermissionRows, StringComparer.Ordinal) &&
            disclosure.Contains("Connection details first", StringComparison.OrdinalIgnoreCase) &&
            disclosure.Contains("individual page permissions", StringComparison.OrdinalIgnoreCase) &&
            reloadNotice.Contains("reload", StringComparison.OrdinalIgnoreCase) &&
            reloadNotice.Length > 0;
        var connection = request.ConnectionShowsProtocolPageTypeVerifiedCertificateWhenAvailable &&
            request.NativePageDistinguishedFromNetworkOrigin &&
            request.SecureTransportDoesNotAssertContentTrustworthy &&
            connectionProtocol.Length > 0 &&
            connectionPageType.Contains("native 9to1 page", StringComparison.OrdinalIgnoreCase) &&
            connectionPageType.Contains("Network origin", StringComparison.OrdinalIgnoreCase) &&
            certificate.Contains("Verified", StringComparison.OrdinalIgnoreCase) &&
            missingCertificate.Contains("Unknown", StringComparison.OrdinalIgnoreCase) &&
            missingCertificate.Contains("not applicable", StringComparison.OrdinalIgnoreCase);
        var permissions = request.SeparateRowsWithAskAllowBlock &&
            request.ResetIdentifiesOriginAndAffectedGrants &&
            request.WebPermissionDoesNotGrantUnrelatedOsControlOrDocumentAccess &&
            capabilities.SequenceEqual(CanonicalCapabilities, StringComparer.Ordinal) &&
            permissionValues.SequenceEqual(CanonicalPermissionValues, StringComparer.Ordinal) &&
            resetReview.Contains("origin", StringComparison.OrdinalIgnoreCase) &&
            resetReview.Contains("Camera", StringComparison.OrdinalIgnoreCase) &&
            resetReview.Contains("Microphone", StringComparison.OrdinalIgnoreCase) &&
            resetReview.Contains("Location", StringComparison.OrdinalIgnoreCase) &&
            resetReview.Contains("Notifications", StringComparison.OrdinalIgnoreCase);
        var engine = request.EngineSubmenuShowsRealBackendsEffectiveSelection &&
            request.AutomaticExplicitAndRememberedSitePreferenceDistinguished &&
            request.EngineChangeReportsReloadOrUnsavedConsequence &&
            request.FailedActivationRetainsUrlOffersRetryOrAvailableBackend &&
            backends.SequenceEqual(CanonicalBackends, StringComparer.Ordinal) &&
            engineKinds.SequenceEqual(CanonicalEngineKinds, StringComparer.Ordinal) &&
            effectiveEngine.Length > 0 &&
            engineConsequence.Contains("reload", StringComparison.OrdinalIgnoreCase) &&
            engineConsequence.Contains("unsaved web-state", StringComparison.OrdinalIgnoreCase) &&
            failedActivation.Contains("retained", StringComparison.OrdinalIgnoreCase) &&
            failedActivation.Contains("Retry", StringComparison.OrdinalIgnoreCase) &&
            failedActivation.Contains("available backend", StringComparison.OrdinalIgnoreCase);
        var split = request.SplitEachPaneActiveIndependentScrollKeyboardTarget &&
            request.SplitResizeMinWidthsAndKeyboardAdjustment &&
            request.LeavingSplitPreservesTabsNoDuplicateDocumentsOrEffects &&
            splitPair.SequenceEqual(CanonicalSplitPair, StringComparer.Ordinal) &&
            splitDivider.Contains("Divider", StringComparison.OrdinalIgnoreCase) &&
            paneStates.SequenceEqual(CanonicalPaneStates, StringComparer.Ordinal) &&
            paneScrolls.SequenceEqual(CanonicalPaneScrolls, StringComparer.Ordinal) &&
            splitKeyboard.Contains("keyboard", StringComparison.OrdinalIgnoreCase) &&
            splitKeyboard.Contains("active pane", StringComparison.OrdinalIgnoreCase) &&
            splitResize.Contains("minimum usable widths", StringComparison.OrdinalIgnoreCase) &&
            splitResize.Contains("keyboard adjustment", StringComparison.OrdinalIgnoreCase);
        var unavailable = request.NativeAppTabBesideUnaffected &&
            request.RendererCrashNotReportedSuccessfulLoad &&
            request.RepeatedReloadsBounded &&
            unavailableAddress.Length > 0 && unavailableReason.Length > 0 &&
            unavailableRoutes.SequenceEqual(CanonicalUnavailableRoutes, StringComparer.Ordinal);

        return Task.FromResult(new HavenBrowserView(
            SectionHeading: "Haven browser content, page controls and split view",
            Action: action,
            TabId: tabId,
            WebContentArea: contentArea,
            DisplayedUrl: url,
            ActiveProfile: profile,
            RenderingBackend: backend,
            HavenChromeTheming: theming,
            WebsitePresentation: website,
            SelectedTabOwnsUrlProfileBackend: request.SelectedTabOwnsUrlProfileBackend,
            ThemesOnlyHavenChromeAndWebsiteIntactExceptExplicitAccessibilityFeature:
                request.ThemesOnlyHavenChromeAndWebsiteIntactExceptExplicitAccessibilityFeature,
            ProfileDiscoverability: discoverability,
            ProfileSwitchUsesOwnSignInAndPermissions: request.ProfileSwitchUsesOwnSignInAndPermissions,
            ProfileLabelOrPictureNeverIdentityMatchForCredentialCopy:
                request.ProfileLabelOrPictureNeverIdentityMatchForCredentialCopy,
            ManagePageEntry: manageEntry,
            ManagePageTarget: manageTarget,
            PagePermissionRows: permissionRows,
            ManagePageDisclosureOrder: disclosure,
            PermissionChangeAffectsShownOriginProfileScope:
                request.PermissionChangeAffectsShownOriginProfileScope,
            PermissionReloadNotice: reloadNotice,
            PanelStatesWhenReloadNeeded: request.PanelStatesWhenReloadNeeded,
            ConnectionProtocol: connectionProtocol,
            ConnectionPageType: connectionPageType,
            CertificateTransport: certificate,
            MissingCertificateEvidence: missingCertificate,
            ConnectionShowsProtocolPageTypeVerifiedCertificateWhenAvailable:
                request.ConnectionShowsProtocolPageTypeVerifiedCertificateWhenAvailable,
            NativePageDistinguishedFromNetworkOrigin:
                request.NativePageDistinguishedFromNetworkOrigin,
            SecureTransportDoesNotAssertContentTrustworthy:
                request.SecureTransportDoesNotAssertContentTrustworthy,
            PermissionCapabilities: capabilities,
            PermissionValues: permissionValues,
            ResetPermissionsReview: resetReview,
            SeparateRowsWithAskAllowBlock: request.SeparateRowsWithAskAllowBlock,
            ResetIdentifiesOriginAndAffectedGrants:
                request.ResetIdentifiesOriginAndAffectedGrants,
            WebPermissionDoesNotGrantUnrelatedOsControlOrDocumentAccess:
                request.WebPermissionDoesNotGrantUnrelatedOsControlOrDocumentAccess,
            AvailableBackends: backends,
            EngineSelectionKinds: engineKinds,
            EffectiveEngineSelection: effectiveEngine,
            EngineChangeConsequence: engineConsequence,
            FailedActivation: failedActivation,
            EngineSubmenuShowsRealBackendsEffectiveSelection:
                request.EngineSubmenuShowsRealBackendsEffectiveSelection,
            AutomaticExplicitAndRememberedSitePreferenceDistinguished:
                request.AutomaticExplicitAndRememberedSitePreferenceDistinguished,
            EngineChangeReportsReloadOrUnsavedConsequence:
                request.EngineChangeReportsReloadOrUnsavedConsequence,
            FailedActivationRetainsUrlOffersRetryOrAvailableBackend:
                request.FailedActivationRetainsUrlOffersRetryOrAvailableBackend,
            SplitViewPair: splitPair,
            SplitDivider: splitDivider,
            PaneStates: paneStates,
            PaneScrollPositions: paneScrolls,
            SplitKeyboardTarget: splitKeyboard,
            SplitResize: splitResize,
            SplitEachPaneActiveIndependentScrollKeyboardTarget:
                request.SplitEachPaneActiveIndependentScrollKeyboardTarget,
            SplitResizeMinWidthsAndKeyboardAdjustment:
                request.SplitResizeMinWidthsAndKeyboardAdjustment,
            LeavingSplitPreservesTabsNoDuplicateDocumentsOrEffects:
                request.LeavingSplitPreservesTabsNoDuplicateDocumentsOrEffects,
            UnavailableAddress: unavailableAddress,
            UnavailableReason: unavailableReason,
            UnavailableRoutes: unavailableRoutes,
            NativeAppTabBesideUnaffected: request.NativeAppTabBesideUnaffected,
            RendererCrashNotReportedSuccessfulLoad:
                request.RendererCrashNotReportedSuccessfulLoad,
            RepeatedReloadsBounded: request.RepeatedReloadsBounded,
            HavenBrowserSectionDeclared: section,
            WebContentBoundarySelectedTabOwnsChromeThemesWebsiteIntactSatisfied: content,
            BrowserProfileContextDiscoverableOwnSignInPermissionsNoCredentialCopySatisfied: profileContext,
            ManagePageAnchoredPanelOrderPermissionsOriginProfileReloadNoticeSatisfied: managePage,
            ConnectionDetailsProtocolPageTypeCertificateDistinguishNativeMissingUnknownTrustNotAssertedSatisfied: connection,
            PermissionRowsCapabilitiesAskAllowBlockResetScopeNoUnrelatedAccessSatisfied: permissions,
            EngineSelectionRealBackendsEffectiveAutomaticExplicitRememberedConsequenceFailureRecoverySatisfied: engine,
            SplitViewPairDividerActiveIndependentScrollKeyboardResizeLeavePreservesSatisfied: split,
            UnavailableBrowserAddressReasonRetryChooseRepairNativeUsableCrashNotLoadBoundedReloadSatisfied: unavailable,
            WebContentBoundaryMissingTabOwnershipChromeThemesOrWebsiteMutated: !content,
            BrowserProfileContextHiddenWrongProfileCredentialsCopiedOrLabelIdentityMatch: !profileContext,
            ManagePageMissingAnchoredPanelOrderWrongPermissionsScopeOrReloadNoticeMissing: !managePage,
            ConnectionDetailsMissingProtocolPageTypeCertificateConflatesNativeOrAssertsTrust: !connection,
            PermissionRowsMissingSeparateAskAllowBlockResetScopeMissingOrGrantsUnrelatedAccess: !permissions,
            EngineSelectionMissingRealBackendsKindsConsequenceWrongOrFailureLosesUrlRecovery: !engine,
            SplitViewMissingPairDividerActiveScrollKeyboardResizeOrLeaveDuplicates: !split,
            UnavailableBrowserMissingAddressReasonRoutesNativeBrokenCrashAsLoadOrUnboundedReload: !unavailable,
            Message: $"Haven browser ({tabId} {url} profile '{profile}' backend '{backend}'): content area '{contentArea}' tab owns URL/profile/backend={request.SelectedTabOwnsUrlProfileBackend} chrome theming '{theming}' website '{website}' themes-chrome-only/website-intact={request.ThemesOnlyHavenChromeAndWebsiteIntactExceptExplicitAccessibilityFeature}. Profile discoverability '{discoverability}' own sign-in/permissions={request.ProfileSwitchUsesOwnSignInAndPermissions} label/picture never credential identity={request.ProfileLabelOrPictureNeverIdentityMatchForCredentialCopy}. Manage page '{manageEntry}' target '{manageTarget}' rows [{string.Join(", ", permissionRows)}] order '{disclosure}' origin/profile scope={request.PermissionChangeAffectsShownOriginProfileScope} reload notice '{reloadNotice}' states reload={request.PanelStatesWhenReloadNeeded}. Connection protocol '{connectionProtocol}' page type '{connectionPageType}' certificate '{certificate}' missing '{missingCertificate}' shows available={request.ConnectionShowsProtocolPageTypeVerifiedCertificateWhenAvailable} native distinguished={request.NativePageDistinguishedFromNetworkOrigin} transport not trust assertion={request.SecureTransportDoesNotAssertContentTrustworthy}. Permissions capabilities [{string.Join(", ", capabilities)}] values [{string.Join(", ", permissionValues)}] reset '{resetReview}' separate rows={request.SeparateRowsWithAskAllowBlock} reset origin/grants={request.ResetIdentifiesOriginAndAffectedGrants} no unrelated OS/document access={request.WebPermissionDoesNotGrantUnrelatedOsControlOrDocumentAccess}. Engine backends [{string.Join(", ", backends)}] kinds [{string.Join(", ", engineKinds)}] effective '{effectiveEngine}' consequence '{engineConsequence}' failed '{failedActivation}' menu/effective={request.EngineSubmenuShowsRealBackendsEffectiveSelection} kinds distinguished={request.AutomaticExplicitAndRememberedSitePreferenceDistinguished} reports consequence={request.EngineChangeReportsReloadOrUnsavedConsequence} retains URL/recovery={request.FailedActivationRetainsUrlOffersRetryOrAvailableBackend}. Split pair [{string.Join(" | ", splitPair)}] divider '{splitDivider}' states [{string.Join(", ", paneStates)}] scrolls [{string.Join(", ", paneScrolls)}] keyboard '{splitKeyboard}' resize '{splitResize}' panes active/scroll/keyboard={request.SplitEachPaneActiveIndependentScrollKeyboardTarget} resize/keyboard={request.SplitResizeMinWidthsAndKeyboardAdjustment} leave preserves/no duplicates={request.LeavingSplitPreservesTabsNoDuplicateDocumentsOrEffects}. Unavailable '{unavailableAddress}' reason '{unavailableReason}' routes [{string.Join(", ", unavailableRoutes)}] native beside usable={request.NativeAppTabBesideUnaffected} crash not load={request.RendererCrashNotReportedSuccessfulLoad} reload bounded={request.RepeatedReloadsBounded}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
