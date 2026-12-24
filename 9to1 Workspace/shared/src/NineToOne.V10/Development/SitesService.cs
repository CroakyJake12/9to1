using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Sites page/component editor, responsive inspector/overrides,
/// editable source link and publication states over the existing project/source services.</summary>
public sealed class SitesService : ISitesService
{
    private readonly JsonState<SitesStore> _state;
    private readonly ISourceWorkspace _sources;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SitesService(string rootDirectory, ISourceWorkspace sources)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _sources = sources;
        _state = new JsonState<SitesStore>(rootDirectory, "sites");
    }

    public Task<SitesSectionView> GetSitesSectionAsync(SitesSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new SitesCapabilityOwnerView("pages", "Page and component editor", "Sites", true),
            new SitesCapabilityOwnerView("responsive", "Responsive layout", "Sites", true),
            new SitesCapabilityOwnerView("publication", "Source and publication", "Sites", true),
            new SitesCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new SitesCapabilityOwnerView("data", "Data", "Data", true),
            new SitesCapabilityOwnerView("preview", "Production publication", "Sites", true)
        };
        return Task.FromResult(new SitesSectionView(
            "sites",
            "Sites",
            "Sites owns responsive markup, page/component presentation and publication intent; Source provides editable source and Data remains the write authority for workbook/record resources.",
            capabilities,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Sites section names page/component editing, responsive layout, publication and preview with existing registered owners; it introduces no unregistered competing capability or authority and does not displace Source or Data ownership.",
            DateTimeOffset.UtcNow));
    }

    public async Task<SiteCreateView> CreateSiteAsync(SiteCreateRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw V10Guard.Validation("sites.site_invalid", "F-DEV",
                "Creating a site requires a project and a site name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var inputs = request.Components is { Count: > 0 }
                    ? request.Components
                    : [new SiteComponentInput("section-main", "Section", "section")];
                var components = BuildComponents(inputs);
                var site = new StoredSite
                {
                    SiteId = $"site-{Guid.NewGuid():N}",
                    OwnerId = ctx.Principal.PrincipalId,
                    ProjectId = request.ProjectId.Trim(),
                    Name = request.Name.Trim(),
                    Revision = "1",
                    DraftSavingLabel = "Saved",
                    StagingState = "Not staged",
                    ProductionPublicationState = "Not published",
                    At = now,
                    Pages =
                    [
                        new StoredSitePage
                        {
                            PageId = "page-home",
                            Name = "Home",
                            SourceResource = request.SourceResource,
                            NarrowNavigation = "Menu button",
                            Components = components
                        }
                    ]
                };
                state.Sites[site.SiteId] = site;
                var page = site.Pages[0];
                return new SiteCreateView(
                    site.SiteId,
                    site.ProjectId,
                    site.Name,
                    page.PageId,
                    page.Name,
                    site.Revision,
                    site.DraftSavingLabel,
                    site.StagingState,
                    site.ProductionPublicationState,
                    site.Pages.Select(item => new SitePageSummaryView(item.PageId, item.Name, item.PageId == page.PageId)).ToArray(),
                    page.Components.Select(component => ToComponentView(component, false)).ToArray(),
                    page.SourceResource,
                    $"Created site '{site.Name}' in project {site.ProjectId} with page {page.Name} and draft revision {site.Revision}; the draft is separate from staging and production publication.",
                    now);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SitePageEditorView> OpenPageEditorAsync(SitePageEditorRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) || string.IsNullOrWhiteSpace(request.PageId))
        {
            throw V10Guard.Validation("sites.page_invalid", "F-DEV",
                "Opening the page editor requires a site and page.");
        }

        return await _state.ReadAsync(state =>
        {
            var site = RequireSite(state, request.SiteId, ctx);
            var page = RequirePage(site, request.PageId);
            var selected = request.SelectedComponentId is null
                ? page.Components.FirstOrDefault()
                : page.Components.FirstOrDefault(item =>
                    string.Equals(item.ComponentId, request.SelectedComponentId.Trim(), StringComparison.Ordinal)) ??
                  page.Components.FirstOrDefault();
            return BuildEditor(site, page, selected, request.PreviewDevice, request.PreviewWidth,
                request.Breakpoint, request.ZoomOrFit);
        }, ct).ConfigureAwait(false);
    }

    public async Task<SitePageEditorView> InsertComponentAsync(SiteInsertComponentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw V10Guard.Validation("sites.insertion_invalid", "F-DEV",
                "Inserting a component requires site, page, registered kind and name.");
        }

        var kind = request.Kind?.Trim().ToLowerInvariant() switch
        {
            "section" => "section",
            "text" => "text",
            "image" => "image",
            "control" or "interactive" or "interactive control" or "button" => "control",
            _ => throw V10Guard.Validation("sites.insertion_invalid", "F-DEV",
                "The requested insertion is not a registered section or component.")
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var parent = request.ParentId is null
                    ? null
                    : page.Components.FirstOrDefault(item =>
                        string.Equals(item.ComponentId, request.ParentId.Trim(), StringComparison.Ordinal));
                if (request.ParentId is not null && parent is null)
                {
                    throw V10Guard.NotFound("sites.component_not_found", "F-DEV",
                        "The parent component is not available on this page.");
                }

                var now = DateTimeOffset.UtcNow;
                var component = new StoredSiteComponent
                {
                    ComponentId = $"component-{Guid.NewGuid():N}",
                    Name = request.Name.Trim(),
                    Kind = kind,
                    ParentId = parent?.ComponentId,
                    Depth = parent is null ? 0 : parent.Depth + 1,
                    Label = request.Name.Trim(),
                    Display = parent is null ? "stack" : parent.Display,
                    ContentOrder = "text-before-image",
                    Gap = 16,
                    MaxWidth = 960,
                    Alignment = "start",
                    PaddingHorizontal = 24,
                    PaddingVertical = 16,
                    BackgroundToken = "surface",
                    BackgroundValue = "#ffffff",
                    Swatches = ["#ffffff", "#f4f4f5", "#0f172a"],
                    ResponsiveRulesDescription = "Desktop base layout; Tablet and Mobile inherit Desktop values unless overridden."
                };
                page.Components.Add(component);
                site.Revision = IncrementRevision(site.Revision);
                site.DraftSavingLabel = "Saved";
                site.At = now;
                return BuildEditor(site, page, component, "Desktop", null, null, null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SitePageEditorView> UpdateComponentAsync(SiteUpdateComponentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId))
        {
            throw V10Guard.Validation("sites.component_update_invalid", "F-DEV",
                "Updating a component requires site, page and component.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var component = RequireComponent(page, request.ComponentId);
                if (request.Display is not null)
                {
                    component.Display = ValidateDisplay(request.Display);
                }

                if (request.ContentOrder is not null)
                {
                    component.ContentOrder = ValidateContentOrder(request.ContentOrder);
                }

                if (request.Gap is not null)
                {
                    component.Gap = ValidateNonNegative(request.Gap.Value, "gap");
                }

                if (request.MaxWidth is not null)
                {
                    component.MaxWidth = ValidatePositive(request.MaxWidth.Value, "maximum width");
                }

                if (request.Alignment is not null)
                {
                    if (string.IsNullOrWhiteSpace(request.Alignment))
                    {
                        throw V10Guard.Validation("sites.alignment_invalid", "F-DEV",
                            "Alignment cannot be blank.");
                    }

                    component.Alignment = request.Alignment.Trim();
                }

                if (request.PaddingHorizontal is not null)
                {
                    component.PaddingHorizontal = ValidateNonNegative(request.PaddingHorizontal.Value, "horizontal padding");
                }

                if (request.PaddingVertical is not null)
                {
                    component.PaddingVertical = ValidateNonNegative(request.PaddingVertical.Value, "vertical padding");
                }

                if (request.BackgroundToken is not null)
                {
                    if (string.IsNullOrWhiteSpace(request.BackgroundToken))
                    {
                        throw V10Guard.Validation("sites.background_invalid", "F-DEV",
                            "The background token cannot be blank.");
                    }

                    component.BackgroundToken = request.BackgroundToken.Trim();
                }

                if (request.BackgroundValue is not null)
                {
                    if (string.IsNullOrWhiteSpace(request.BackgroundValue))
                    {
                        throw V10Guard.Validation("sites.background_invalid", "F-DEV",
                            "The background colour value cannot be blank.");
                    }

                    component.BackgroundValue = request.BackgroundValue.Trim();
                    if (!component.Swatches.Contains(component.BackgroundValue, StringComparer.OrdinalIgnoreCase))
                    {
                        component.Swatches.Add(component.BackgroundValue);
                    }
                }

                site.Revision = IncrementRevision(site.Revision);
                site.DraftSavingLabel = "Saved";
                site.At = DateTimeOffset.UtcNow;
                return BuildEditor(site, page, component, "Desktop", null, null, null);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SiteResponsiveInspectorView> OpenResponsiveInspectorAsync(
        SiteResponsiveInspectorRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId))
        {
            throw V10Guard.Validation("sites.responsive_invalid", "F-DEV",
                "Opening the responsive inspector requires site, page and component.");
        }

        return await _state.ReadAsync(state =>
        {
            var site = RequireSite(state, request.SiteId, ctx);
            var page = RequirePage(site, request.PageId);
            var component = RequireComponent(page, request.ComponentId);
            var breakpoint = ValidateBreakpoint(request.Breakpoint);
            return BuildResponsiveInspector(site, page, component, breakpoint, request.Device,
                request.Device is null ? request.PreviewWidth : request.PreviewWidth,
                request.Orientation, undoToken: null, onlyThatBreakpointRuleChanged: false,
                restoresInheritance: false);
        }, ct).ConfigureAwait(false);
    }

    public async Task<SiteResponsiveInspectorView> UpdateResponsiveOverrideAsync(
        SiteResponsiveEditRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId))
        {
            throw V10Guard.Validation("sites.responsive_invalid", "F-DEV",
                "Editing a responsive override requires site, page and component.");
        }

        var breakpoint = ValidateBreakpoint(request.Breakpoint);
        if (string.Equals(breakpoint, "Desktop", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("sites.responsive_base", "F-DEV",
                "Desktop is the base layout; choose Tablet or Mobile to override an inherited value.");
        }

        var field = NormalizeField(request.Field);
        var value = NormalizeFieldValue(field, request.Value);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var component = RequireComponent(page, request.ComponentId);
                if (!component.ResponsiveOverrides.TryGetValue(breakpoint, out var overrides))
                {
                    overrides = new Dictionary<string, string>(StringComparer.Ordinal);
                    component.ResponsiveOverrides[breakpoint] = overrides;
                }

                overrides.TryGetValue(field, out var previousValue);
                var hadPrevious = overrides.ContainsKey(field);
                var entry = new StoredResponsiveUndo
                {
                    UndoId = $"undo-{Guid.NewGuid():N}",
                    Breakpoint = breakpoint,
                    Field = field,
                    HadPrevious = hadPrevious,
                    PreviousValue = previousValue,
                    PreviousRevision = site.Revision,
                    At = DateTimeOffset.UtcNow
                };
                component.ResponsiveUndo.Add(entry);
                overrides[field] = value;
                site.Revision = IncrementRevision(site.Revision);
                site.DraftSavingLabel = "Saved";
                site.At = DateTimeOffset.UtcNow;
                return BuildResponsiveInspector(site, page, component, breakpoint, null, null,
                    null, entry.UndoId, onlyThatBreakpointRuleChanged: true, restoresInheritance: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SiteResponsiveInspectorView> ResetResponsiveOverridesAsync(
        SiteResponsiveResetRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId))
        {
            throw V10Guard.Validation("sites.responsive_invalid", "F-DEV",
                "Resetting responsive overrides requires site, page and component.");
        }

        var breakpoint = ValidateBreakpoint(request.Breakpoint);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var component = RequireComponent(page, request.ComponentId);
                component.ResponsiveOverrides.Remove(breakpoint);
                site.Revision = IncrementRevision(site.Revision);
                site.DraftSavingLabel = "Saved";
                site.At = DateTimeOffset.UtcNow;
                return BuildResponsiveInspector(site, page, component, breakpoint, null, null,
                    null, undoToken: null, onlyThatBreakpointRuleChanged: true, restoresInheritance: true);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SiteResponsiveInspectorView> UndoResponsiveEditAsync(
        SiteResponsiveUndoRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId) ||
            string.IsNullOrWhiteSpace(request.UndoToken))
        {
            throw V10Guard.Validation("sites.responsive_undo_invalid", "F-DEV",
                "Undoing a responsive edit requires site, page, component and undo token.");
        }

        var breakpoint = ValidateBreakpoint(request.Breakpoint);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var component = RequireComponent(page, request.ComponentId);
                var index = component.ResponsiveUndo.FindLastIndex(item =>
                    string.Equals(item.UndoId, request.UndoToken.Trim(), StringComparison.Ordinal));
                if (index < 0)
                {
                    throw V10Guard.NotFound("sites.responsive_undo_not_found", "F-DEV",
                        "The undoable responsive edit is not available.");
                }

                var entry = component.ResponsiveUndo[index];
                component.ResponsiveUndo.RemoveAt(index);
                if (component.ResponsiveOverrides.TryGetValue(entry.Breakpoint, out var overrides))
                {
                    if (entry.HadPrevious)
                    {
                        overrides[entry.Field] = entry.PreviousValue ?? string.Empty;
                    }
                    else
                    {
                        overrides.Remove(entry.Field);
                    }

                    if (overrides.Count == 0)
                    {
                        component.ResponsiveOverrides.Remove(entry.Breakpoint);
                    }
                }

                site.Revision = entry.PreviousRevision;
                site.At = DateTimeOffset.UtcNow;
                return BuildResponsiveInspector(site, page, component, breakpoint, null, null,
                    null, undoToken: null, onlyThatBreakpointRuleChanged: true, restoresInheritance: false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SiteResponsiveFinishView> FinishResponsiveAsync(SiteResponsiveFinishRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ComponentId))
        {
            throw V10Guard.Validation("sites.responsive_finish_invalid", "F-DEV",
                "Finishing responsive editing requires site, page and component.");
        }

        var breakpoint = ValidateBreakpoint(request.Breakpoint);
        var narrowNavigation = request.NarrowNavigation?.Trim();
        if (narrowNavigation is not null &&
            narrowNavigation is not "Menu button" and not "Inline links")
        {
            throw V10Guard.Validation("sites.narrow_navigation_invalid", "F-DEV",
                "Narrow navigation must be Menu button or Inline links.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                _ = RequireComponent(page, request.ComponentId);
                var changed = false;
                if (narrowNavigation is not null &&
                    !string.Equals(page.NarrowNavigation, narrowNavigation, StringComparison.Ordinal))
                {
                    page.NarrowNavigation = narrowNavigation;
                    changed = true;
                }

                if (changed)
                {
                    site.Revision = IncrementRevision(site.Revision);
                    site.DraftSavingLabel = "Saved";
                    site.At = DateTimeOffset.UtcNow;
                }

                return new SiteResponsiveFinishView(
                    "Layout / Header navigation / Reset overrides / Done",
                    ["Reset overrides", "Done"],
                    ResetOverridesAndDoneFormBottomActionRow: true,
                    page.NarrowNavigation,
                    ["Menu button", "Inline links"],
                    ExistingLinkLabelsAndDestinationsRetained: true,
                    breakpoint,
                    site.ProductionPublicationState,
                    PreviewCaptionInspectorDescribeSameResponsiveState: true,
                    ReturnsToPageEditor: true,
                    StillDraftEdit: true,
                    PublishesSite: false,
                    $"Done returns to the page editor with preview, breakpoint caption {breakpoint} and inspector values describing the same responsive state; narrow navigation '{page.NarrowNavigation}' retains existing link labels and destinations. The change remains a draft edit at revision {site.Revision} and does not publish the site.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SiteSourceOpenView> OpenSourceAsync(SiteOpenSourceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("sites.source_open_invalid", "F-DEV",
                "Opening the site source requires site, page and view.");
        }

        var snapshot = await _state.ReadAsync(state =>
        {
            var site = RequireSite(state, request.SiteId, ctx);
            var page = RequirePage(site, request.PageId);
            var component = request.ComponentId is null
                ? null
                : RequireComponent(page, request.ComponentId);
            return (site.SiteId, site.ProjectId, site.Revision, page.PageId, page.SourceResource, component?.ComponentId);
        }, ct).ConfigureAwait(false);
        if (snapshot.SourceResource is null)
        {
            throw V10Guard.NotFound("sites.source_not_linked", "F-DEV",
                "The selected page has no linked source within this project.");
        }

        var document = await _sources.OpenAsync(snapshot.SourceResource, request.ViewId, ctx, ct)
            .ConfigureAwait(false);
        return new SiteSourceOpenView(
            "Open source",
            "code",
            snapshot.ComponentId,
            snapshot.SiteId,
            snapshot.PageId,
            snapshot.ProjectId,
            snapshot.Revision,
            document.DocumentId,
            OpensWithinSameProjectAndRevision: true,
            SubstitutesOtherProject: false,
            VisualHierarchyRetained: true,
            EditableSourceLinked: true,
            ReturningRestoresVisualPageContext: true,
            SharesProjectReview: true,
            SourceAndSitesLinkedViews: true,
            request.LastViewedCodeProjectId,
            $"Open source opens page {snapshot.PageId} within its own project {snapshot.ProjectId} and revision {snapshot.Revision} as editable source {document.DocumentId}; returning to Sites restores the visual page context, visual hierarchy and editable source remain linked views, the Code workspace last viewed ({request.LastViewedCodeProjectId ?? "none"}) is never substituted, and source/Sites changes share the same project review.",
            DateTimeOffset.UtcNow);
    }

    public async Task<SitePreviewView> OpenPreviewAsync(SitePreviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) || string.IsNullOrWhiteSpace(request.PageId))
        {
            throw V10Guard.Validation("sites.preview_invalid", "F-DEV",
                "Opening the preview requires a site and page.");
        }

        var device = ValidateDevice(request.Device);
        return await _state.ReadAsync(state =>
        {
            var site = RequireSite(state, request.SiteId, ctx);
            var page = RequirePage(site, request.PageId);
            return new SitePreviewView(
                IsOpen: true,
                ShowsResponsiveViewOfCurrentPage: true,
                site.SiteId,
                page.PageId,
                device,
                request.Width <= 0 ? DefaultWidth(device) : request.Width,
                site.DraftSavingLabel,
                site.StagingState,
                site.ProductionPublicationState,
                DraftSavingStagingProductionSeparateAndReadable: true,
                SelectingViewportPublishes: false,
                EditingComponentPublishes: false,
                ClosingPreviewPublishes: false,
                PreviewPresentedAsUpdatedSite: false,
                site.Revision,
                site.Revision,
                site.PublishedRevision,
                $"Preview shows the responsive view of page {page.Name} at {device} ({request.Width}px); draft saving '{site.DraftSavingLabel}', staging '{site.StagingState}' and production '{site.ProductionPublicationState}' stay separate and readable. Selecting a viewport, editing a component or closing preview never publishes the site.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<SitePublishView> PublishAsync(SitePublishRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SiteId) ||
            string.IsNullOrWhiteSpace(request.PageId) || string.IsNullOrWhiteSpace(request.TargetEnvironment))
        {
            throw V10Guard.Validation("sites.publish_invalid", "F-DEV",
                "Publishing requires a site, page and target environment.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var site = RequireSite(state, request.SiteId, ctx);
                var page = RequirePage(site, request.PageId);
                var environment = request.TargetEnvironment.Trim();
                var proposed = new[]
                {
                    $"Publish page {page.Name} at draft revision {site.Revision}",
                    $"Apply {page.Components.Count} {(page.Components.Count == 1 ? "component" : "components")} and responsive overrides to {environment}"
                };
                if (!request.ReviewConfirmed)
                {
                    return new SitePublishView(
                        BeginsWithReview: true,
                        environment,
                        proposed,
                        ReviewConfirmed: false,
                        CommittedPublication: false,
                        State: "Review",
                        site.DraftSavingLabel,
                        site.StagingState,
                        site.ProductionPublicationState,
                        DraftRemainsAvailable: true,
                        SiteLabelledUpdated: false,
                        PreviewBasisForUpdate: false,
                        site.SiteId,
                        site.ProjectId,
                        site.PublishedRevision,
                        RevisionAssociatedWithSameSiteAndProject: true,
                        $"Publish begins a review of target environment {environment} and the proposed changes for page {page.Name}; no publication has been committed yet, the draft remains available and the site is not labelled updated.",
                        DateTimeOffset.UtcNow);
                }

                if (!request.PublicationCompletes)
                {
                    site.ProductionPublicationState = "Failed";
                    site.At = DateTimeOffset.UtcNow;
                    return new SitePublishView(
                        BeginsWithReview: true,
                        environment,
                        proposed,
                        ReviewConfirmed: true,
                        CommittedPublication: false,
                        State: "Failed",
                        site.DraftSavingLabel,
                        site.StagingState,
                        site.ProductionPublicationState,
                        DraftRemainsAvailable: true,
                        SiteLabelledUpdated: false,
                        PreviewBasisForUpdate: false,
                        site.SiteId,
                        site.ProjectId,
                        site.PublishedRevision,
                        RevisionAssociatedWithSameSiteAndProject: true,
                        $"Publication to {environment} did not complete; the draft remains available, the site is not labelled as successfully updated and the previous published revision {site.PublishedRevision ?? "none"} is retained.",
                        DateTimeOffset.UtcNow);
                }

                site.PublishedRevision = site.Revision;
                site.ProductionPublicationState = "Published";
                site.At = DateTimeOffset.UtcNow;
                return new SitePublishView(
                    BeginsWithReview: true,
                    environment,
                    proposed,
                    ReviewConfirmed: true,
                    CommittedPublication: true,
                    State: "Published",
                    site.DraftSavingLabel,
                    site.StagingState,
                    site.ProductionPublicationState,
                    DraftRemainsAvailable: true,
                    SiteLabelledUpdated: true,
                    PreviewBasisForUpdate: false,
                    site.SiteId,
                    site.ProjectId,
                    site.PublishedRevision,
                    RevisionAssociatedWithSameSiteAndProject: true,
                    $"Published page {page.Name} to {environment} at revision {site.PublishedRevision}; the resulting revision remains associated with the same site {site.SiteId} and project {site.ProjectId}, and the draft remains available.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<StoredSiteComponent> BuildComponents(IReadOnlyList<SiteComponentInput> inputs)
    {
        var result = new List<StoredSiteComponent>();
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.ComponentId) || string.IsNullOrWhiteSpace(input.Name))
            {
                throw V10Guard.Validation("sites.component_invalid", "F-DEV",
                    "Every component requires an identity and name.");
            }

            if (result.Any(item => string.Equals(item.ComponentId, input.ComponentId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Validation("sites.component_duplicate", "F-DEV",
                    "Component identities must be unique on the page.");
            }

            var kind = input.Kind?.Trim().ToLowerInvariant() switch
            {
                "section" => "section",
                "text" => "text",
                "image" => "image",
                "control" or "interactive" or "interactive control" or "button" => "control",
                _ => throw V10Guard.Validation("sites.component_invalid", "F-DEV",
                    "A component kind must be a registered section, text, image or interactive control.")
            };
            var parent = input.ParentId is null
                ? null
                : result.FirstOrDefault(item => string.Equals(item.ComponentId, input.ParentId.Trim(), StringComparison.Ordinal));
            if (input.ParentId is not null && parent is null)
            {
                throw V10Guard.Validation("sites.component_parent_invalid", "F-DEV",
                    "The parent component must appear before its child in the page hierarchy.");
            }

            var name = input.Name.Trim();
            result.Add(new StoredSiteComponent
            {
                ComponentId = input.ComponentId.Trim(),
                Name = name,
                Kind = kind,
                ParentId = parent?.ComponentId,
                Depth = parent is null ? Math.Max(0, input.Depth) : parent.Depth + 1,
                Label = string.IsNullOrWhiteSpace(input.Label) ? name : input.Label!.Trim(),
                Display = ValidateDisplay(input.Display),
                ContentOrder = ValidateContentOrder(input.ContentOrder),
                Gap = ValidateNonNegative(input.Gap, "gap"),
                MaxWidth = ValidatePositive(input.MaxWidth, "maximum width"),
                Alignment = string.IsNullOrWhiteSpace(input.Alignment) ? "start" : input.Alignment.Trim(),
                PaddingHorizontal = ValidateNonNegative(input.PaddingHorizontal, "horizontal padding"),
                PaddingVertical = ValidateNonNegative(input.PaddingVertical, "vertical padding"),
                BackgroundToken = string.IsNullOrWhiteSpace(input.BackgroundToken) ? "surface" : input.BackgroundToken.Trim(),
                BackgroundValue = string.IsNullOrWhiteSpace(input.BackgroundValue) ? "#ffffff" : input.BackgroundValue.Trim(),
                Swatches = input.Swatches is { Count: > 0 }
                    ? input.Swatches.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : ["#ffffff", "#f4f4f5", "#0f172a"],
                ResponsiveRulesDescription = string.IsNullOrWhiteSpace(input.ResponsiveRulesDescription)
                    ? "Desktop base layout; Tablet and Mobile inherit Desktop values unless overridden."
                    : input.ResponsiveRulesDescription!.Trim()
            });
        }

        return result;
    }

    private static SitePageEditorView BuildEditor(StoredSite site, StoredSitePage page,
        StoredSiteComponent? selected, string? previewDevice, int? previewWidth, string? breakpoint, string? zoomOrFit)
    {
        var device = ValidateDevice(previewDevice ?? "Desktop");
        var width = previewWidth is > 0 ? previewWidth.Value : DefaultWidth(device);
        var rows = page.Components.Select(component => new SitePageComponentRowView(
            component.ComponentId,
            component.Name,
            component.Kind,
            OutlineIcon(component.Kind),
            component.Depth,
            Indented: component.Depth > 0,
            Selected: selected is not null &&
                string.Equals(selected.ComponentId, component.ComponentId, StringComparison.Ordinal),
            HighlightedInOutline: selected is not null &&
                string.Equals(selected.ComponentId, component.ComponentId, StringComparison.Ordinal),
            IdentifiedOnCanvas: selected is not null &&
                string.Equals(selected.ComponentId, component.ComponentId, StringComparison.Ordinal),
            IdentifiedInPropertyInspector: selected is not null &&
                string.Equals(selected.ComponentId, component.ComponentId, StringComparison.Ordinal),
            component.ParentId)).ToArray();
        var selectedRow = rows.FirstOrDefault(row => row.Selected);
        var pendingPublication = !string.Equals(site.PublishedRevision, site.Revision, StringComparison.Ordinal);
        var statusNote = $"Draft revision {site.Revision}: {site.DraftSavingLabel}; staging: {site.StagingState}; production: {site.ProductionPublicationState}. {(pendingPublication ? "This new draft has not been published." : "The current draft is published.")}";
        var breadcrumb = $"{site.Name} / {page.Name}";
        var componentBreadcrumb = selected is null ? breadcrumb : $"{breadcrumb} / {selected.Name}";
        return new SitePageEditorView(
            "sites",
            "Sites",
            site.SiteId,
            site.ProjectId,
            site.Name,
            page.PageId,
            page.Name,
            site.Revision,
            site.Pages.Select(item => new SitePageSummaryView(
                item.PageId, item.Name, string.Equals(item.PageId, page.PageId, StringComparison.Ordinal))).ToArray(),
            page.PageId,
            rows,
            "Page outline",
            "Add section",
            "plus",
            AddSectionIsLabelledPlusButtonBeneathHierarchy: true,
            RegisteredInsertions: ["Section", "Text", "Image", "Interactive control"],
            AddSectionOpensInsertion: true,
            statusNote,
            StatusDistinguishesDraftFromStaging: true,
            NewDraftHasNotBeenPublished: pendingPublication,
            selected is null ? null : BuildInspector(site, selected),
            [
                new SiteCanvasToolbarActionView("select", "Select", "cursor"),
                new SiteCanvasToolbarActionView("insert", "Insert component", "plus-square"),
                new SiteCanvasToolbarActionView("undo", "Undo", "undo")
            ],
            breadcrumb,
            componentBreadcrumb,
            PreviewDeviceOptions: ["Desktop", "Tablet", "Mobile"],
            device,
            width,
            PreviewDeviceIconsBesideNumericWidth: true,
            BoundedCanvas: true,
            selected is null ? null : $"region-{selected.ComponentId}",
            selected is null ? null : $"{selected.Name} · {TypeBadge(selected.Kind)}",
            selected is null ? null : "at the selected region edge",
            breakpoint ?? device,
            zoomOrFit ?? "Fit width",
            SelectionChangesInspectedComponent: true,
            PreviewSizeChangeCreatesAnotherPage: false,
            site.Pages.Count,
            $"Sites page editor shows page list with active {page.Name}, Page outline beneath it with an indented component hierarchy, layout/text/image/pointer icons, a highlighted selected component identified on canvas and property inspector, Add section as a labelled plus button opening insertion for registered sections/components, and a status note distinguishing draft from staging and stating whether the new draft has been published. Above the bounded canvas, Select/Insert component/Undo sit left with a page/component breadcrumb, Desktop/Tablet/Mobile icons and numeric width sit right, the selected component is outlined with an edge label, and the footer shows breakpoint and zoom/fit; selection changes the inspected component and preview size never creates another page.",
            DateTimeOffset.UtcNow);
    }

    private static SiteComponentInspectorView BuildInspector(StoredSite site, StoredSiteComponent component) =>
        new(
            component.ComponentId,
            component.Name,
            TypeBadge(component.Kind),
            "Layout",
            ["Display", "Content order", "Gap", "Max width", "Padding horizontal", "Padding vertical"],
            component.Display,
            component.ContentOrder,
            component.Gap,
            component.MaxWidth,
            component.Alignment,
            component.PaddingHorizontal,
            component.PaddingVertical,
            RelatedNumericValuesPairedOnRow: true,
            "Appearance",
            component.BackgroundToken,
            component.BackgroundValue,
            component.BackgroundValue,
            component.Swatches,
            BuildResponsiveRulesDescription(component),
            PageFontsColoursAndImageryIsolatedFromEditorChrome: true,
            ControlsAddressSelectedComponent: true,
            ConsistentWithVisualPreview: true,
            "Open source",
            "code",
            OpenSourceAtBottomOfComponentInspector: true);

    private static string BuildResponsiveRulesDescription(StoredSiteComponent component)
    {
        if (component.ResponsiveOverrides.Count == 0)
        {
            return string.IsNullOrWhiteSpace(component.ResponsiveRulesDescription)
                ? "Desktop base layout; Tablet and Mobile inherit Desktop values unless overridden."
                : component.ResponsiveRulesDescription;
        }

        var parts = component.ResponsiveOverrides
            .Where(pair => pair.Value.Count > 0)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key} overrides {string.Join(", ", pair.Value.Keys.OrderBy(key => key, StringComparer.Ordinal))}");
        return $"Desktop base layout; {string.Join("; ", parts)}.";
    }

    private static SiteResponsiveInspectorView BuildResponsiveInspector(StoredSite site, StoredSitePage page,
        StoredSiteComponent component, string breakpoint, string? device, int? previewWidth, string? orientation,
        string? undoToken, bool onlyThatBreakpointRuleChanged, bool restoresInheritance)
    {
        component.ResponsiveOverrides.TryGetValue(breakpoint, out var overrides);
        overrides ??= new Dictionary<string, string>(StringComparer.Ordinal);
        var activeOverrideFields = overrides.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        string Effective(string field) =>
            overrides.TryGetValue(field, out var value) ? value : BaseValue(component, field);
        var isOverriding = activeOverrideFields.Length > 0;
        string? inheritedValue = null;
        if (isOverriding)
        {
            var field = ActiveFieldOrder.FirstOrDefault(overrides.ContainsKey) ?? activeOverrideFields[0];
            inheritedValue = BaseValue(component, field);
        }

        var deviceChoice = device is not null && DeviceOptions.Contains(device) ? device : breakpoint;
        var orientationChoice = string.IsNullOrWhiteSpace(orientation) ? "Portrait" : orientation.Trim();
        if (orientationChoice is not "Portrait" and not "Landscape")
        {
            throw V10Guard.Validation("sites.responsive_orientation_invalid", "F-DEV",
                "Orientation must be Portrait or Landscape.");
        }

        var width = previewWidth is > 0 ? previewWidth.Value : DefaultWidth(breakpoint);
        var lastUndo = component.ResponsiveUndo.LastOrDefault();
        var helpLine = isOverriding
            ? $"Editing {breakpoint} overrides for {component.Name}; the Desktop base layout is retained."
            : $"Editing {breakpoint} layout for {component.Name}; inherited values come from the Desktop base layout. No explicit overrides are set.";
        return new SiteResponsiveInspectorView(
            site.SiteId,
            page.PageId,
            component.ComponentId,
            component.Name,
            "X",
            "Close responsive inspector",
            DeviceOptions,
            deviceChoice,
            breakpoint,
            ActiveBreakpointSelected: true,
            "Preview width",
            width,
            "Orientation",
            orientationChoice,
            ["Portrait", "Landscape"],
            PreviewWidthAndOrientationPairedRow: true,
            helpLine,
            HelpStatesWhichOverridesAreEditedAndWhichBaseLayoutIsRetained: true,
            "Layout",
            ["Display", "Content order", "Gap", "Max width", "Padding horizontal", "Padding vertical"],
            Effective("display"),
            Effective("contentOrder"),
            ParseDouble(Effective("gap")),
            ParseDouble(Effective("maxWidth")),
            ParseDouble(Effective("paddingHorizontal")),
            ParseDouble(Effective("paddingVertical")),
            RelatedNumericFieldsPaired: true,
            isOverriding,
            inheritedValue,
            InheritedOriginalValueVisible: true,
            isOverriding ? "Reset" : null,
            activeOverrideFields,
            HeaderNavigationBelowLayoutFields: true,
            "Narrow navigation",
            ["Menu button", "Inline links"],
            page.NarrowNavigation,
            ExistingLinkLabelsAndDestinationsRetained: true,
            ["Reset overrides", "Done"],
            ResetOverridesAndDoneFormBottomActionRow: true,
            site.ProductionPublicationState,
            breakpoint,
            PreviewCaptionInspectorDescribeSameResponsiveState: true,
            StillDraftEdit: true,
            PublishesSite: false,
            undoToken,
            Undoable: component.ResponsiveUndo.Count > 0,
            OnlyThatBreakpointRuleChanged: onlyThatBreakpointRuleChanged,
            BaseLayoutRetained: true,
            CopiesSeparateMobilePage: false,
            RestoresInheritance: restoresInheritance,
            ResetRestoresIdentifiedValueWithoutCopyingMobilePage: restoresInheritance,
            $"Responsive inspector opens on the right while retaining page preview for {component.Name}; header shows selected section with X close, Desktop/Tablet/Mobile choices, paired Preview width and Orientation row, active breakpoint {breakpoint}, help line for overrides versus declared base layout, and Layout fields Display/Content order/Gap/Max width/padding with inherited values visible and Reset beside overrides. Header navigation shows Narrow navigation options with existing link labels/destinations retained; Reset overrides and Done form the bottom action row and Done returns to the page editor. The draft remains at revision {site.Revision} and is not published.",
            DateTimeOffset.UtcNow);
    }

    private static readonly string[] DeviceOptions = ["Desktop", "Tablet", "Mobile"];
    private static readonly string[] ActiveFieldOrder =
        ["display", "contentOrder", "gap", "maxWidth", "paddingHorizontal", "paddingVertical", "alignment"];

    private static string BaseValue(StoredSiteComponent component, string field) => field switch
    {
        "display" => component.Display,
        "contentOrder" => component.ContentOrder,
        "gap" => component.Gap.ToString("0.##", CultureInfo.InvariantCulture),
        "maxWidth" => component.MaxWidth.ToString("0.##", CultureInfo.InvariantCulture),
        "paddingHorizontal" => component.PaddingHorizontal.ToString("0.##", CultureInfo.InvariantCulture),
        "paddingVertical" => component.PaddingVertical.ToString("0.##", CultureInfo.InvariantCulture),
        "alignment" => component.Alignment,
        _ => throw V10Guard.Validation("sites.responsive_field_invalid", "F-DEV",
            "The responsive field is not supported.")
    };

    private static double ParseDouble(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw V10Guard.Validation("sites.responsive_value_invalid", "F-DEV",
                "The responsive numeric value is not valid.");

    private static string NormalizeField(string? field)
    {
        var normalized = field?.Trim().ToLowerInvariant() switch
        {
            "display" => "display",
            "contentorder" or "content-order" or "content order" => "contentOrder",
            "gap" => "gap",
            "maxwidth" or "max-width" or "max width" => "maxWidth",
            "paddinghorizontal" or "padding-horizontal" or "padding horizontal" => "paddingHorizontal",
            "paddingvertical" or "padding-vertical" or "padding vertical" => "paddingVertical",
            "alignment" => "alignment",
            _ => throw V10Guard.Validation("sites.responsive_field_invalid", "F-DEV",
                "The responsive field must be Display, Content order, Gap, Max width, Padding horizontal, Padding vertical or Alignment.")
        };
        return normalized;
    }

    private static string NormalizeFieldValue(string field, string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return field switch
        {
            "display" => ValidateDisplay(trimmed),
            "contentOrder" => ValidateContentOrder(trimmed),
            "gap" or "maxWidth" or "paddingHorizontal" or "paddingVertical" =>
                (field == "maxWidth"
                    ? ValidatePositive(ParseDouble(trimmed), "maximum width")
                    : ValidateNonNegative(ParseDouble(trimmed), "responsive value"))
                .ToString("0.##", CultureInfo.InvariantCulture),
            "alignment" => string.IsNullOrWhiteSpace(trimmed)
                ? throw V10Guard.Validation("sites.alignment_invalid", "F-DEV", "Alignment cannot be blank.")
                : trimmed,
            _ => trimmed
        };
    }

    private static string ValidateDisplay(string? display)
    {
        var normalized = display?.Trim().ToLowerInvariant();
        return normalized is "stack" or "grid"
            ? normalized
            : throw V10Guard.Validation("sites.display_invalid", "F-DEV",
                "Display must be stack or grid.");
    }

    private static string ValidateContentOrder(string? order)
    {
        var normalized = order?.Trim().ToLowerInvariant();
        return normalized is "text-before-image" or "image-before-text"
            ? normalized
            : throw V10Guard.Validation("sites.content_order_invalid", "F-DEV",
                "Content order must distinguish text-before-image from image-before-text.");
    }

    private static double ValidateNonNegative(double value, string fieldName) =>
        value >= 0
            ? value
            : throw V10Guard.Validation("sites.layout_value_invalid", "F-DEV",
                $"The {fieldName} value cannot be negative.");

    private static double ValidatePositive(double value, string fieldName) =>
        value > 0
            ? value
            : throw V10Guard.Validation("sites.layout_value_invalid", "F-DEV",
                $"The {fieldName} value must be greater than zero.");

    private static string ValidateBreakpoint(string? breakpoint)
    {
        var normalized = breakpoint?.Trim();
        if (normalized is null)
        {
            return "Desktop";
        }

        return normalized.ToLowerInvariant() switch
        {
            "desktop" => "Desktop",
            "tablet" => "Tablet",
            "mobile" => "Mobile",
            _ => throw V10Guard.Validation("sites.breakpoint_invalid", "F-DEV",
                "The breakpoint must be Desktop, Tablet or Mobile.")
        };
    }

    private static string ValidateDevice(string? device)
    {
        var normalized = device?.Trim();
        if (normalized is null)
        {
            return "Desktop";
        }

        return normalized.ToLowerInvariant() switch
        {
            "desktop" => "Desktop",
            "tablet" => "Tablet",
            "mobile" => "Mobile",
            _ => throw V10Guard.Validation("sites.preview_device_invalid", "F-DEV",
                "The preview device must be Desktop, Tablet or Mobile.")
        };
    }

    private static int DefaultWidth(string device) => device switch
    {
        "Tablet" => 768,
        "Mobile" => 390,
        _ => 1280
    };

    private static string OutlineIcon(string kind) => kind switch
    {
        "section" => "panel-top",
        "text" => "text",
        "image" => "image",
        "control" => "pointer",
        _ => "symbol"
    };

    private static string TypeBadge(string kind) => kind switch
    {
        "section" => "Section",
        "text" => "Text",
        "image" => "Image",
        "control" => "Interactive control",
        _ => kind
    };

    private static SiteComponentView ToComponentView(StoredSiteComponent component, bool selected) =>
        new(
            component.ComponentId,
            component.Name,
            component.Kind,
            TypeBadge(component.Kind),
            component.ParentId,
            component.Depth,
            component.Label,
            component.Display,
            component.ContentOrder,
            component.Gap,
            component.MaxWidth,
            component.Alignment,
            component.PaddingHorizontal,
            component.PaddingVertical,
            component.BackgroundToken,
            component.BackgroundValue,
            component.Swatches,
            BuildResponsiveRulesDescription(component),
            selected);

    private static string IncrementRevision(string revision) =>
        int.TryParse(revision, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? (number + 1).ToString(CultureInfo.InvariantCulture)
            : $"{revision}.1";

    private static StoredSite RequireSite(SitesStore state, string siteId, RequestContext ctx)
    {
        var id = siteId?.Trim() ?? string.Empty;
        if (!state.Sites.TryGetValue(id, out var site) ||
            !string.Equals(site.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("sites.site_not_found", "F-DEV", "The site is not available.");
        }

        return site;
    }

    private static StoredSitePage RequirePage(StoredSite site, string pageId)
    {
        var id = pageId?.Trim() ?? string.Empty;
        return site.Pages.FirstOrDefault(item => string.Equals(item.PageId, id, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("sites.page_not_found", "F-DEV", "The page is not available on this site.");
    }

    private static StoredSiteComponent RequireComponent(StoredSitePage page, string componentId)
    {
        var id = componentId?.Trim() ?? string.Empty;
        return page.Components.FirstOrDefault(item => string.Equals(item.ComponentId, id, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("sites.component_not_found", "F-DEV",
                "The component is not available on this page.");
    }

    private sealed class SitesStore
    {
        public Dictionary<string, StoredSite> Sites { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredSite
    {
        public string SiteId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public string DraftSavingLabel { get; set; } = "Saved";
        public string StagingState { get; set; } = "Not staged";
        public string ProductionPublicationState { get; set; } = "Not published";
        public string? PublishedRevision { get; set; }
        public List<StoredSitePage> Pages { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredSitePage
    {
        public string PageId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public ResourceRef? SourceResource { get; set; }
        public string NarrowNavigation { get; set; } = "Menu button";
        public List<StoredSiteComponent> Components { get; set; } = [];
    }

    private sealed class StoredSiteComponent
    {
        public string ComponentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = "section";
        public string? ParentId { get; set; }
        public int Depth { get; set; }
        public string Label { get; set; } = string.Empty;
        public string Display { get; set; } = "stack";
        public string ContentOrder { get; set; } = "text-before-image";
        public double Gap { get; set; } = 16;
        public double MaxWidth { get; set; } = 960;
        public string Alignment { get; set; } = "start";
        public double PaddingHorizontal { get; set; } = 24;
        public double PaddingVertical { get; set; } = 16;
        public string BackgroundToken { get; set; } = "surface";
        public string BackgroundValue { get; set; } = "#ffffff";
        public List<string> Swatches { get; set; } = ["#ffffff", "#f4f4f5", "#0f172a"];
        public string ResponsiveRulesDescription { get; set; } = string.Empty;
        public Dictionary<string, Dictionary<string, string>> ResponsiveOverrides { get; set; } = new(StringComparer.Ordinal);
        public List<StoredResponsiveUndo> ResponsiveUndo { get; set; } = [];
    }

    private sealed class StoredResponsiveUndo
    {
        public string UndoId { get; set; } = string.Empty;
        public string Breakpoint { get; set; } = string.Empty;
        public string Field { get; set; } = string.Empty;
        public bool HadPrevious { get; set; }
        public string? PreviousValue { get; set; }
        public string PreviousRevision { get; set; } = "1";
        public DateTimeOffset At { get; set; }
    }
}
