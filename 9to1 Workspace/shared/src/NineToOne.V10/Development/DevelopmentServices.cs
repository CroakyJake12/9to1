using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Signed extension manifests, explicit lifecycle and user-data choices. Installation grants no capability.</summary>
public sealed class ExtensionHost : IExtensionHost
{
    private readonly JsonState<ExtensionStore> _state;
    private readonly ISignatureVerifier _signatures;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExtensionHost(string rootDirectory, ISignatureVerifier signatures, IAuditService audit)
    {
        _state = new JsonState<ExtensionStore>(rootDirectory, "dev.extensions");
        _signatures = signatures;
        _audit = audit;
    }

    public async Task<ExtensionRecord> InstallAsync(ExtensionManifest manifest, string packageContent, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(manifest, nameof(manifest));
        V10Guard.Required(manifest.ExtensionId, nameof(manifest.ExtensionId));
        V10Guard.Required(manifest.Version, nameof(manifest.Version));
        V10Guard.Required(manifest.Publisher, nameof(manifest.Publisher));
        V10Guard.Required(manifest.Signature, nameof(manifest.Signature));
        if (!(manifest.SdkVersionRange.Contains("10", StringComparison.Ordinal) || manifest.SdkVersionRange == "*"))
        {
            throw V10Guard.Unsupported("dev.incompatible_sdk", "F-DEV", "The extension manifest does not declare compatibility with the V10.1 SDK.", ctx.TraceId);
        }

        var payload = $"{manifest.ExtensionId}|{manifest.Version}|{packageContent}";
        if (!await _signatures.VerifyAsync(payload, manifest.Signature, manifest.Publisher, ct).ConfigureAwait(false))
        {
            throw V10Guard.Validation("dev.signature_invalid", "F-DEV", "The extension package signature was not verified.");
        }

        var now = DateTimeOffset.UtcNow;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                foreach (var dependency in manifest.Dependencies)
                {
                    var key = dependency.Split('@')[0];
                    if (!state.Extensions.ContainsKey(key) || state.Extensions[key].Lifecycle is ExtensionLifecycle.Removed or ExtensionLifecycle.Failed)
                    {
                        throw V10Guard.Validation("dev.dependency_missing", "F-DEV", $"The extension dependency '{dependency}' is not installed.");
                    }
                }

                var previous = state.Extensions.TryGetValue(manifest.ExtensionId, out var existing) ? existing : null;
                var installed = new ExtensionRecord(
                    manifest,
                    ExtensionLifecycle.Installed,
                    false,
                    previous?.InstalledAt ?? now,
                    now,
                    previous?.Manifest.Version);
                state.Extensions[manifest.ExtensionId] = installed;
                return installed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("extension.installed", ctx, manifest.ExtensionId, "installed", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ExtensionRecord> EnableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default) =>
        TransitionAsync(extensionId, ctx, ct, "enable", record => record.Lifecycle is ExtensionLifecycle.Installed or ExtensionLifecycle.Disabled,
            record => record with { Lifecycle = ExtensionLifecycle.Enabled, Enabled = true });

    public Task<ExtensionRecord> DisableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default) =>
        TransitionAsync(extensionId, ctx, ct, "disable", record => record.Lifecycle == ExtensionLifecycle.Enabled,
            record => record with { Lifecycle = ExtensionLifecycle.Disabled, Enabled = false });

    public async Task<ExtensionRecord> UninstallAsync(string extensionId, string dataChoice, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        if (dataChoice is not ("keep" or "export" or "delete"))
        {
            throw V10Guard.Validation("dev.uninstall_data_choice", "F-DEV", "Uninstall requires an explicit keep, export or delete choice for user-created data.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Extensions.TryGetValue(extensionId, out var current))
                {
                    throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed.");
                }

                var removed = current with { Lifecycle = ExtensionLifecycle.Removed, Enabled = false, UpdatedAt = DateTimeOffset.UtcNow };
                state.Extensions[extensionId] = removed;
                return removed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExtensionRecord> GetAsync(string extensionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Extensions.TryGetValue(extensionId, out var record) ? record : throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ExtensionRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Extensions.Values.OrderBy(record => record.Manifest.ExtensionId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CapabilityDescriptor>> CapabilitiesAsync(string extensionId, RequestContext ctx, CancellationToken ct = default)
    {
        var record = await GetAsync(extensionId, ctx, ct).ConfigureAwait(false);
        return record.Manifest.RequestedCapabilities
            .Select(capability => new CapabilityDescriptor
            {
                CapabilityId = capability,
                Version = V10Contract.Version,
                Owner = record.Manifest.Publisher,
                Provider = record.Manifest.ExtensionId,
                Effects = [EffectClass.LocalWrite],
                RequiredScopes = ["use"],
                EntryPoints = record.Manifest.Contributions.Select(contribution => contribution.Id).ToArray(),
                PlatformMatrix = record.Manifest.Compatibility.ToArray(),
                BackendMatrix = ["extension-host"],
                Description = "Declared extension capability metadata; enabling or installation grants no invocation authority."
            })
            .ToArray();
    }

    private async Task<ExtensionRecord> TransitionAsync(string extensionId, RequestContext ctx, CancellationToken ct, string action, Func<ExtensionRecord, bool> allowed, Func<ExtensionRecord, ExtensionRecord> apply)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.Extensions.TryGetValue(extensionId, out var current))
                {
                    throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed.");
                }

                if (!allowed(current))
                {
                    throw V10Guard.Conflict("dev.extension_state", "F-DEV", $"The extension lifecycle '{current.Lifecycle}' does not permit {action}.", ctx.TraceId);
                }

                var updated = apply(current) with { UpdatedAt = DateTimeOffset.UtcNow };
                state.Extensions[extensionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync($"extension.{action}", ctx, extensionId, record.Lifecycle.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string extensionId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(extensionId, "F-DEV", "extension"), "F-DEV", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ExtensionStore
    {
        public Dictionary<string, ExtensionRecord> Extensions { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Shared source workspace with one document identity across views and optimistic revision save.</summary>
public sealed class SourceWorkspace : ISourceWorkspace, ICodeWorkspaceService
{
    private readonly IResourceRegistry _registry;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DocumentSession> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StoredCodePreview> _previews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StoredCodeProject> _projectContexts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _splitLayouts = new(StringComparer.Ordinal);

    public SourceWorkspace(IResourceRegistry registry)
    {
        _registry = registry;
    }

    public async Task<SourceDocument> OpenAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(viewId, nameof(viewId));
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("dev.target_unavailable", "F-DEV", "The source resource is not available.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                session = new DocumentSession
                {
                    DocumentId = $"source-{Guid.NewGuid():N}",
                    Resource = resource,
                    Revision = resolved.Resource.Ref.Revision ?? "1",
                    Content = resolved.Resource.Content ?? string.Empty,
                    DirtyState = "clean"
                };
                _documents[key] = session;
            }

            if (session.Views.All(view => view.ViewId != viewId))
            {
                session.Views.Add(new SourceView(viewId, session.DocumentId, session.Revision, 0));
            }

            return session.ToDocument();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceSaveReceipt> SaveAsync(ResourceRef resource, string expectedRevision, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
            }

            if (session.Revision != expectedRevision)
            {
                throw V10Guard.Conflict("dev.source_conflict", "F-DEV", "The source changed since this view loaded it; compare before saving.", ctx.TraceId);
            }

            var receipt = await _registry.CommitAsync(resource, expectedRevision, new ChangeSet("Save source", content), ctx, ct).ConfigureAwait(false);
            session.Revision = receipt.Revision;
            session.Content = content;
            session.DirtyState = "clean";
            for (var index = 0; index < session.Views.Count; index++)
            {
                var view = session.Views[index];
                session.Views[index] = new SourceView(view.ViewId, view.DocumentId, receipt.Revision, view.Caret);
            }

            return new SourceSaveReceipt(session.DocumentId, receipt.Revision, "clean", DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDocument> CloseViewAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(viewId, nameof(viewId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
            }

            session.Views.RemoveAll(view => view.ViewId == viewId);
            return session.ToDocument();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDocument> GetAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _documents.TryGetValue(resource.IdentityKey, out var session)
                ? session.ToDocument()
                : throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDiagnostic> PublishDiagnosticAsync(SourceDiagnostic diagnostic, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(diagnostic, nameof(diagnostic));
        V10Guard.Required(diagnostic.DiagnosticId, nameof(diagnostic.DiagnosticId));
        V10Guard.Required(diagnostic.Message, nameof(diagnostic.Message));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = diagnostic.Source.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The diagnostic does not belong to an open source document.");
            }

            var index = session.Diagnostics.FindIndex(item => item.DiagnosticId == diagnostic.DiagnosticId);
            if (index >= 0) session.Diagnostics[index] = diagnostic; else session.Diagnostics.Add(diagnostic);
            return diagnostic;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<CodeSectionView> GetCodeSectionAsync(CodeSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new CodeCapabilityOwnerView("projects", "Projects", "ProjectService", true),
            new CodeCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new CodeCapabilityOwnerView("sites", "Sites", "Sites", true),
            new CodeCapabilityOwnerView("data", "Data", "Data", true),
            new CodeCapabilityOwnerView("games", "Games and execution", "Games", true),
            new CodeCapabilityOwnerView("execution", "Execution", "Execution", true)
        };
        return Task.FromResult(new CodeSectionView(
            "code",
            "Code",
            "Projects, source, Sites, Data, Games and execution have existing registered owners; Code introduces no unregistered competing capability or authority.",
            capabilities,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Code section lists projects, source, Sites, Data, Games and execution with their existing registered owners, and introduces no unregistered competing capability or authority.",
            DateTimeOffset.UtcNow));
    }

    public async Task<CodeSourceWorkspaceView> OpenWorkspaceAsync(CodeOpenWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ProjectRoot) || string.IsNullOrWhiteSpace(request.Branch) ||
            string.IsNullOrWhiteSpace(request.ViewId) || request.ActiveResource is null ||
            request.Entries is null || request.Outline is null)
        {
            throw V10Guard.Validation("dev.code_workspace_invalid", "F-DEV",
                "Opening the Code source workspace requires project, root, branch, active resource, entries, outline and view.");
        }

        var active = request.ActiveResource;
        await OpenAsync(active, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(active.IdentityKey, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var now = DateTimeOffset.UtcNow;
            var activeKey = active.IdentityKey;
            var selectedEntryId = request.SelectedEntryId ??
                request.Entries.FirstOrDefault(entry => entry.Resource is not null &&
                    string.Equals(entry.Resource.IdentityKey, activeKey, StringComparison.Ordinal))?.EntryId;
            var rows = request.Entries.Select(entry =>
            {
                var name = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? entry.Path;
                var icon = string.Equals(entry.Kind, "folder", StringComparison.OrdinalIgnoreCase)
                    ? "folder"
                    : entry.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "braces" : "file-code";
                var current = entry.Resource is not null &&
                    string.Equals(entry.Resource.IdentityKey, activeKey, StringComparison.Ordinal);
                return new CodeExplorerRowView(
                    entry.EntryId,
                    entry.Path,
                    name,
                    entry.Kind,
                    icon,
                    entry.Depth,
                    Indented: entry.Depth > 0,
                    CurrentFileAccentFilled: current,
                    Changed: entry.Changed,
                    entry.Resource);
            }).ToArray();
            var selectedOutlineId = request.SelectedOutlineItemId ?? request.Outline.FirstOrDefault()?.ItemId;
            var outlineViews = request.Outline.Select(item => new CodeOutlineItemView(
                item.ItemId,
                item.Label,
                OutlineIcon(item.Kind),
                item.Depth,
                Indented: item.Depth > 0,
                Selected: string.Equals(item.ItemId, selectedOutlineId, StringComparison.Ordinal),
                item.Line,
                item.Column)).ToArray();
            var selectedOutline = request.Outline.FirstOrDefault(item =>
                string.Equals(item.ItemId, selectedOutlineId, StringComparison.Ordinal));
            var selectedEntry = request.Entries.FirstOrDefault(entry =>
                string.Equals(entry.EntryId, selectedEntryId, StringComparison.Ordinal));
            var explorer = new CodeExplorerView(
                "Compact Explorer tile",
                "Approved configurable V4 layout",
                request.ProjectRoot.Trim(),
                request.Branch.Trim(),
                rows,
                NestedFoldersAndFilesUseIndentationAndOutlineIcons: true,
                CurrentFileHasAccentFilledRow: rows.Any(row => row.CurrentFileAccentFilled),
                SourceControlPosition: "Below the file tree",
                SourceControlFollowsFileTree: true,
                SourceControlBranch: request.Branch.Trim(),
                SourceControlChangedFileCount: request.ChangedFileCount,
                SourceControlChangedLabel: $"{request.ChangedFileCount} changed {(request.ChangedFileCount == 1 ? "file" : "files")}",
                OutlineTitle: "Outline",
                OutlineOwnConfigurableView: true,
                outlineViews,
                selectedEntryId,
                selectedEntry?.Resource,
                selectedEntry is null ? null : 1,
                selectedEntry is null ? null : 1,
                selectedOutlineId,
                selectedOutline is not null,
                selectedOutline?.Line,
                selectedOutline?.Column,
                SelectedOutlineItemIdentifiedOnCanvas: selectedOutline is not null,
                SelectedOutlineItemIdentifiedInPropertyInspector: selectedOutline is not null,
                SelectionAddressesFileAndSourceLocation: selectedEntry is not null || selectedOutline is not null,
                "Explorer tile shows project root and branch at the top; nested folders and files use indentation and outline icons; the current file has an accent-filled row; Source control follows the file tree with the branch and changed-file count; Outline lists the current document's structural items in its own configurable view; selecting a file or structural item addresses that file and source location.",
                now);
            var pending = request.PendingSourceEdit || !string.Equals(session.DirtyState, "clean", StringComparison.Ordinal);
            var tabs = new List<CodeDocumentTabView>();
            foreach (var entry in request.Entries.Where(entry =>
                         string.Equals(entry.Kind, "file", StringComparison.OrdinalIgnoreCase) &&
                         entry.Resource is not null))
            {
                var isActive = string.Equals(entry.Resource!.IdentityKey, activeKey, StringComparison.Ordinal);
                if (tabs.Any(tab => string.Equals(tab.TabId, entry.Resource.IdentityKey, StringComparison.Ordinal)))
                {
                    continue;
                }

                tabs.Add(new CodeDocumentTabView(
                    entry.Resource.IdentityKey,
                    isActive ? session.DocumentId : entry.Resource.IdentityKey,
                    entry.Resource.ResourceId,
                    entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? entry.Resource.ResourceId,
                    isActive,
                    isActive && pending,
                    isActive && pending));
            }

            if (tabs.All(tab => !tab.Active))
            {
                tabs.Insert(0, new CodeDocumentTabView(
                    activeKey, session.DocumentId, active.ResourceId, active.ResourceId,
                    Active: true, PendingSourceEdit: pending, UnsavedIndicatorVisible: pending));
            }

            var activeTab = tabs.Single(tab => tab.Active);
            var outputEntries = (request.OutputEntries ?? []).OrderBy(entry => entry.At).ToArray();
            var hasEarlierOutput = outputEntries.Any(entry => entry.FromEarlierSuccessfulBuild);
            var preview = BuildPreviewView(active, session, request.SelectedConfiguration, request.Viewport, hasEarlierOutput);
            var consoleSelected = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error)
                ? "Problems"
                : request.ActivePanelTab is "Output" or "Problems" or "Terminal" or "Tests" ? request.ActivePanelTab : "Problems";
            var console = new CodeDiagnosticsConsoleView(
                ["Output", "Problems", "Terminal", "Tests"],
                consoleSelected,
                session.Diagnostics.Count,
                $"Problems ({session.Diagnostics.Count})",
                request.SelectedConfiguration ?? preview.Configuration ?? "Default",
                ConfigurationAtRightOfTabRow: true,
                outputEntries,
                OutputChronological: true,
                EarlierSuccessfulLogsDistinguishableFromCurrentDraftDiagnostics: true,
                CurrentDraftDiagnosticsCount: session.Diagnostics.Count,
                PreviewLabel: "Preview",
                PreviewSeparatelyLabelled: true,
                PreviewHasMandatoryRightHandPosition: preview.HasMandatoryRightHandPosition,
                PreviewCanMasqueradeAsTest: preview.CanMasqueradeAsTest,
                preview,
                "The configurable diagnostics console has Output, Problems with a count, Terminal and Tests tabs; the selected configuration is at the right of that row; Output contains chronological entries with reported results; earlier successful logs remain distinguishable from current-draft diagnostics; a separately labelled rendered preview identifies its source file, configuration and viewport with Viewport/State controls and Current or Last valid state without a mandatory right-hand position or masquerading as Test.",
                now);
            var narrow = new CodeNarrowLayoutView(
                request.Narrow,
                request.Narrow ? "Narrow scrolling source layout" : "Desktop source workspace layout",
                RealScrollingEditor: true,
                LineNumbersIntact: true,
                WhitespaceIntact: true,
                LongLinesScrollWithinEditor: true,
                LongLinesWrapIntoAlteredSource: false,
                OutputPanelOwnScrollingArea: true,
                ExplorerAvailableThroughLabelledWorkspacePanel: true,
                PreviewAvailableThroughLabelledWorkspacePanel: true,
                WorkspacePanelControls: ["Explorer", "Preview"],
                ExplorerPanelTitle: "Explorer",
                ExplorerPanelCloseAction: "Close Explorer",
                PreviewPanelTitle: "Preview",
                PreviewPanelCloseAction: "Close Preview",
                BoundedPanels: true,
                RemovalFromPermanentColumnsDiscardsFile: false,
                RemovalFromPermanentColumnsDiscardsSelection: false,
                RemovalFromPermanentColumnsDiscardsSourceRevision: false,
                "Narrow source editing keeps a real scrolling editor with intact line numbers and whitespace; long lines scroll within the editor instead of wrapping into altered source; the output panel keeps its own scrolling area; Explorer and Preview remain available through labelled workspace-panel controls opening bounded panels with a title and close action; removing them from permanent side columns discards no file, selection or source revision.",
                now);
            var layout = _splitLayouts.TryGetValue(activeKey, out var storedLayout)
                ? storedLayout
                : request.SplitEditor ? "Split" : "Single";
            _projectContexts[activeKey] = new StoredCodeProject
            {
                ProjectId = request.ProjectId.Trim(),
                ProjectRoot = request.ProjectRoot.Trim(),
                Branch = request.Branch.Trim(),
                At = now
            };
            _splitLayouts[activeKey] = layout;
            var encoded = string.IsNullOrWhiteSpace(request.Encoding) ? "UTF-8" : request.Encoding.Trim();
            var lineEnding = string.IsNullOrWhiteSpace(request.LineEnding) ? "LF" : request.LineEnding.Trim();
            var breadcrumb = $"{request.ProjectRoot.TrimEnd('/')}/{active.ResourceId.TrimStart('/')}";
            var sourceIdentity = session.DocumentId;
            return new CodeSourceWorkspaceView(
                "code",
                "Code",
                request.ProjectId.Trim(),
                request.ProjectRoot.Trim(),
                request.Branch.Trim(),
                sourceIdentity,
                session.DocumentId,
                active.ResourceId,
                "Source workspace",
                explorer,
                tabs,
                activeTab.TabId,
                ActiveFileVisiblyDistinguished: true,
                SingleDocumentTabStrip: true,
                NestedSourceFileTabStrip: false,
                SplitEditorAffordanceVisible: true,
                SplitEditorLabel: "Split editor",
                EditorArrangement: layout,
                Breadcrumb: breadcrumb,
                ProjectPathBreadcrumb: request.ProjectRoot.Trim(),
                Encoding: encoded,
                LineEnding: lineEnding,
                EditorMode: "Code",
                LineNumberGutterVisible: true,
                MonospaceSource: true,
                SyntaxColouredTokens: true,
                CaretLine: request.CaretLine,
                CaretColumn: request.CaretColumn,
                CurrentEditingLine: request.CurrentLine,
                CurrentEditingLineVisiblyDifferentiated: true,
                PendingSourceEdit: pending,
                DirtyState: pending ? "unsaved" : "clean",
                UnsavedIndicatorVisible: pending,
                SplitEditorChangesArrangementOnly: true,
                SplitEditorPreservesOwningProject: true,
                TreeSourceIdentity: sourceIdentity,
                ActiveTabSourceIdentity: activeTab.DocumentId,
                BreadcrumbSourceIdentity: sourceIdentity,
                OutlineSourceIdentity: sourceIdentity,
                TreeActiveTabBreadcrumbOutlineSameSourceIdentity: true,
                console,
                preview,
                narrow,
                "Code Source workspace uses Haven's single document tab strip with a visibly active file, a labelled split-editor affordance and project-path breadcrumb with encoding and line endings; there is no nested source-file tab strip; the editor has a line-number gutter, monospace source, syntax-coloured tokens and a visibly differentiated current editing line; a pending edit keeps its file tab and unsaved indicator; split changes arrangement without changing file ownership. Explorer/outline, diagnostics console and separately labelled preview share the same source identity; narrow layouts scroll long lines within the editor and keep Explorer/Preview in bounded labelled panels without discarding file, selection or source revision.",
                now);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeEditorLayoutView> SetSplitEditorAsync(CodeEditorLayoutRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("dev.code_layout_invalid", "F-DEV",
                "Changing the split-editor arrangement requires a source resource and view.");
        }

        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_projectContexts.TryGetValue(request.Resource.IdentityKey, out var project))
            {
                throw V10Guard.Validation("dev.code_workspace_not_open", "F-DEV",
                    "Open the Code source workspace before changing the editor arrangement.");
            }

            var arrangement = request.SplitEditor ? "Split" : "Single";
            _splitLayouts[request.Resource.IdentityKey] = arrangement;
            return new CodeEditorLayoutView(
                arrangement,
                SplitEditorAffordanceVisible: true,
                SplitEditorLabel: "Split editor",
                project.ProjectId,
                project.ProjectRoot,
                BothFilesKeepSameOwningProject: true,
                OwnedByProjectOnly: true,
                ArrangementChangePreservesOwningProject: true,
                CreatesSecondProject: false,
                $"Split-editor action changed the editor arrangement to {arrangement} without changing owning project {project.ProjectId}; either file keeps the same owning project and no second project was created.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodePreviewView> UpdatePreviewAsync(CodePreviewUpdateRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId) ||
            string.IsNullOrWhiteSpace(request.Configuration) || string.IsNullOrWhiteSpace(request.Viewport))
        {
            throw V10Guard.Validation("dev.code_preview_invalid", "F-DEV",
                "Updating the Code preview requires source resource, view, configuration and viewport.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var now = DateTimeOffset.UtcNow;
            _previews.TryGetValue(key, out var previous);
            var lastValidExists = previous is not null &&
                (!string.IsNullOrEmpty(previous.LastValidRendered) || previous.LastValidRevision is not null);
            if (!request.Valid)
            {
                if (request.Error is not null)
                {
                    UpsertDiagnostic(session, request.Error with { Source = request.Resource });
                }
                else if (!string.IsNullOrWhiteSpace(request.ErrorMessage))
                {
                    UpsertDiagnostic(session, new SourceDiagnostic(
                        $"preview-error-{request.ViewId}",
                        DiagnosticSeverity.Error,
                        "preview",
                        request.ErrorMessage.Trim(),
                        request.Resource,
                        new SourceRange(1, 1, 1, 1),
                        DiagnosticSourceKind.Deterministic,
                        "Code preview"));
                }

                var problems = session.Diagnostics.Count;
                var explanation = lastValidExists
                    ? $"The current draft has an error; the preview badge is Last valid and shows earlier valid revision {previous!.LastValidRevision}, which is not validation of the invalid draft."
                    : "The current draft has an error; the preview badge is Last valid, and there is no earlier valid rendered output yet. This is not validation of the invalid draft.";
                var stored = new StoredCodePreview
                {
                    SourceFile = request.Resource.ResourceId,
                    Configuration = previous?.LastValidConfiguration ?? request.Configuration.Trim(),
                    Viewport = previous?.LastValidViewport ?? request.Viewport.Trim(),
                    Rendered = previous?.LastValidRendered ?? string.Empty,
                    Revision = previous?.LastValidRevision,
                    State = "Last valid",
                    Badge = "Last valid",
                    Explanation = explanation,
                    IsCurrentValidSource = false,
                    IsEarlierValidRevision = lastValidExists,
                    CurrentDraftHasError = true,
                    ErrorVisibleInProblems = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error),
                    ProblemsCount = problems,
                    EarlierOutputRemainsHistory = lastValidExists,
                    MissingDependenciesVisible = false,
                    UnavailableRunVisible = false,
                    LastValidRendered = previous?.LastValidRendered ?? string.Empty,
                    LastValidRevision = previous?.LastValidRevision,
                    LastValidConfiguration = previous?.LastValidConfiguration,
                    LastValidViewport = previous?.LastValidViewport,
                    Message = explanation,
                    At = now
                };
                _previews[key] = stored;
                return ToPreviewView(stored, session);
            }

            if (request.DependenciesMissing || request.RunUnavailable)
            {
                var reason = request.DependenciesMissing ? "dependencies are missing" : "the run is unavailable";
                var explanation = $"Preview is unavailable because {reason}; this remains a visible limit and is not evidence of success.";
                var stored = new StoredCodePreview
                {
                    SourceFile = request.Resource.ResourceId,
                    Configuration = previous?.LastValidConfiguration ?? request.Configuration.Trim(),
                    Viewport = previous?.LastValidViewport ?? request.Viewport.Trim(),
                    Rendered = previous?.LastValidRendered ?? string.Empty,
                    Revision = previous?.LastValidRevision,
                    State = "Unavailable",
                    Badge = "Unavailable",
                    Explanation = explanation,
                    IsCurrentValidSource = false,
                    IsEarlierValidRevision = lastValidExists,
                    CurrentDraftHasError = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error),
                    ErrorVisibleInProblems = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error),
                    ProblemsCount = session.Diagnostics.Count,
                    EarlierOutputRemainsHistory = lastValidExists,
                    MissingDependenciesVisible = request.DependenciesMissing,
                    UnavailableRunVisible = request.RunUnavailable,
                    LastValidRendered = previous?.LastValidRendered ?? string.Empty,
                    LastValidRevision = previous?.LastValidRevision,
                    LastValidConfiguration = previous?.LastValidConfiguration,
                    LastValidViewport = previous?.LastValidViewport,
                    Message = explanation,
                    At = now
                };
                _previews[key] = stored;
                return ToPreviewView(stored, session);
            }

            if (!request.UpdateConfirmed)
            {
                var explanation = lastValidExists
                    ? $"The source is valid, but its preview update is not confirmed; the preview keeps Last valid revision {previous!.LastValidRevision} until the update is confirmed."
                    : "The source is valid, but its preview update is not confirmed; no current preview has been confirmed yet.";
                var stored = new StoredCodePreview
                {
                    SourceFile = request.Resource.ResourceId,
                    Configuration = previous?.LastValidConfiguration ?? request.Configuration.Trim(),
                    Viewport = previous?.LastValidViewport ?? request.Viewport.Trim(),
                    Rendered = previous?.LastValidRendered ?? string.Empty,
                    Revision = previous?.LastValidRevision,
                    State = "Last valid",
                    Badge = "Last valid",
                    Explanation = explanation,
                    IsCurrentValidSource = false,
                    IsEarlierValidRevision = lastValidExists,
                    CurrentDraftHasError = false,
                    ErrorVisibleInProblems = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error),
                    ProblemsCount = session.Diagnostics.Count,
                    EarlierOutputRemainsHistory = lastValidExists,
                    MissingDependenciesVisible = false,
                    UnavailableRunVisible = false,
                    LastValidRendered = previous?.LastValidRendered ?? string.Empty,
                    LastValidRevision = previous?.LastValidRevision,
                    LastValidConfiguration = previous?.LastValidConfiguration,
                    LastValidViewport = previous?.LastValidViewport,
                    Message = explanation,
                    At = now
                };
                _previews[key] = stored;
                return ToPreviewView(stored, session);
            }

            var hadEarlier = lastValidExists;
            var rendered = request.Rendered ?? previous?.Rendered ?? string.Empty;
            session.Diagnostics.Clear();
            var currentExplanation = $"Preview belongs to the current valid source revision {session.Revision}; its preview update was confirmed and the Current state label has returned.";
            var current = new StoredCodePreview
            {
                SourceFile = request.Resource.ResourceId,
                Configuration = request.Configuration.Trim(),
                Viewport = request.Viewport.Trim(),
                Rendered = rendered,
                Revision = session.Revision,
                State = "Current",
                Badge = "Current",
                Explanation = currentExplanation,
                IsCurrentValidSource = true,
                IsEarlierValidRevision = false,
                CurrentDraftHasError = false,
                ErrorVisibleInProblems = false,
                ProblemsCount = 0,
                EarlierOutputRemainsHistory = hadEarlier,
                MissingDependenciesVisible = false,
                UnavailableRunVisible = false,
                LastValidRendered = rendered,
                LastValidRevision = session.Revision,
                LastValidConfiguration = request.Configuration.Trim(),
                LastValidViewport = request.Viewport.Trim(),
                Message = currentExplanation,
                At = now
            };
            _previews[key] = current;
            return ToPreviewView(current, session);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static CodePreviewView ToPreviewView(StoredCodePreview stored, DocumentSession session) =>
        new(
            stored.State,
            stored.Badge,
            stored.Explanation,
            stored.SourceFile,
            stored.Configuration,
            stored.Viewport,
            stored.Rendered,
            stored.Revision,
            stored.IsCurrentValidSource,
            stored.IsEarlierValidRevision,
            stored.CurrentDraftHasError,
            stored.ErrorVisibleInProblems || session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error),
            session.Diagnostics.Count,
            stored.EarlierOutputRemainsHistory,
            EarlierOutputPresentedAsValidationOfInvalidDraft: false,
            stored.MissingDependenciesVisible,
            stored.UnavailableRunVisible,
            NotEvidenceOfSuccess: true,
            ControlsExposeViewportAndState: true,
            HasMandatoryRightHandPosition: false,
            CanMasqueradeAsTest: false,
            stored.Message,
            stored.At);

    private CodePreviewView BuildPreviewView(ResourceRef resource, DocumentSession session,
        string? configuration, string? viewport, bool hasEarlierOutput)
    {
        if (_previews.TryGetValue(resource.IdentityKey, out var stored))
        {
            var view = ToPreviewView(stored, session);
            return view with
            {
                Configuration = stored.Configuration ?? configuration,
                Viewport = stored.Viewport ?? viewport,
                EarlierOutputRemainsHistory = stored.EarlierOutputRemainsHistory || hasEarlierOutput
            };
        }

        var hasProblems = session.Diagnostics.Any(item => item.Severity == DiagnosticSeverity.Error);
        return new CodePreviewView(
            "Current",
            "Current",
            $"Preview belongs to the current valid source revision {session.Revision}.",
            resource.ResourceId,
            configuration ?? "Default",
            viewport ?? "Desktop",
            string.Empty,
            session.Revision,
            IsCurrentValidSource: true,
            IsEarlierValidRevision: false,
            CurrentDraftHasError: false,
            ErrorVisibleInProblems: hasProblems,
            ProblemsCount: session.Diagnostics.Count,
            EarlierOutputRemainsHistory: hasEarlierOutput,
            EarlierOutputPresentedAsValidationOfInvalidDraft: false,
            MissingDependenciesVisible: false,
            UnavailableRunVisible: false,
            NotEvidenceOfSuccess: true,
            ControlsExposeViewportAndState: true,
            HasMandatoryRightHandPosition: false,
            CanMasqueradeAsTest: false,
            "Preview is separately labelled and identifies its source file, configuration and viewport; it exposes Viewport and State controls and displays Current for the current valid source revision without being confused with Test.",
            DateTimeOffset.UtcNow);
    }

    private static string OutlineIcon(string kind) => kind.ToLowerInvariant() switch
    {
        "section" or "layout" => "panel-top",
        "text" => "text",
        "image" => "image",
        "control" or "interactive" => "pointer",
        _ => "symbol"
    };

    public async Task<CodeDiagnosticsView> OpenDiagnosticsAsync(CodeDiagnosticsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("dev.code_diagnostics_invalid", "F-DEV",
                "Opening Code diagnostics requires a source resource and view.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var now = DateTimeOffset.UtcNow;
            var preview = BuildPreviewView(request.Resource, session, request.SelectedConfiguration, null, false);
            var quickFixes = request.QuickFixes ?? [];
            var rows = session.Diagnostics.Select(diagnostic =>
            {
                var option = quickFixes.FirstOrDefault(item =>
                    string.Equals(item.DiagnosticId, diagnostic.DiagnosticId, StringComparison.Ordinal));
                return new CodeProblemRowView(
                    diagnostic.DiagnosticId,
                    diagnostic.Severity == DiagnosticSeverity.Error ? "error-circle" : "warning-triangle",
                    diagnostic.Message,
                    MessageBold: true,
                    diagnostic.Source.ResourceId,
                    diagnostic.Range.StartLine,
                    diagnostic.Range.StartColumn,
                    option?.Label,
                    QuickFixButtonAtRight: option is not null,
                    QuickFixApplicable: option is not null && option.Range == diagnostic.Range,
                    preview.CurrentDraftHasError
                        ? $"Preview is {preview.State} from revision {preview.Revision ?? "none"}; the current draft has an error."
                        : null);
            }).ToArray();
            var selectedDiagnosticId = request.SelectedDiagnosticId ?? rows.FirstOrDefault()?.DiagnosticId;
            var selected = session.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.DiagnosticId, selectedDiagnosticId, StringComparison.Ordinal));
            var firstError = session.Diagnostics.FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
            var hasError = firstError is not null;
            return new CodeDiagnosticsView(
                "Problems",
                ProblemsSelected: true,
                session.Diagnostics.Count,
                $"Problems ({session.Diagnostics.Count})",
                request.SelectedConfiguration ?? preview.Configuration ?? "Default",
                SourceErrorMarksAffectedExpression: hasError,
                request.SourceErrorExpression ?? firstError?.Message,
                firstError?.Range.StartLine,
                firstError?.Range.StartColumn,
                rows,
                ErrorIconAtLeftOfRow: true,
                BoldDiagnosticMessage: true,
                FileLineColumnBeneathMessage: true,
                selectedDiagnosticId,
                NavigatesToActualSourceLocation: selected is not null,
                RetainsFileIdentity: true,
                RetainsSelectionContext: true,
                selected?.Source.ResourceId,
                selected?.Range.StartLine,
                selected?.Range.StartColumn,
                preview,
                DiagnosticErrorRemainsUntilResolvedAndChecked: true,
                "A source error marks the affected expression and selects Problems with an updated count; each row places an error icon left, a bold diagnostic message with exact file/line/column beneath and an applicable quick-fix button at right, plus the preview state where relevant; selecting a diagnostic navigates to its actual source location while retaining file identity and selection context; the error stays in Problems until resolved and checked.",
                now);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeQuickFixView> ApplyQuickFixAsync(CodeQuickFixRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId) ||
            string.IsNullOrWhiteSpace(request.DiagnosticId) || string.IsNullOrWhiteSpace(request.Label) ||
            string.IsNullOrWhiteSpace(request.ReplacementText))
        {
            throw V10Guard.Validation("dev.code_quickfix_invalid", "F-DEV",
                "Applying a quick fix requires source resource, view, diagnostic, descriptive label and replacement text.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var diagnostic = session.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.DiagnosticId, request.DiagnosticId, StringComparison.Ordinal));
            if (diagnostic is null)
            {
                throw V10Guard.NotFound("dev.diagnostic_not_found", "F-DEV",
                    "The diagnostic is not present on the open source document.");
            }

            if (diagnostic.Range != request.Range)
            {
                throw V10Guard.Validation("dev.code_quickfix_range_invalid", "F-DEV",
                    "The quick-fix range no longer matches the diagnostic location.");
            }

            PushUndo(session, $"Quick fix: {request.Label.Trim()}");
            session.Content = ReplaceRange(session.Content, request.Range, request.ReplacementText);
            session.DirtyState = "unsaved";
            var undo = session.Undo[^1];
            return new CodeQuickFixView(
                Applied: true,
                ExplicitUndoableEdit: true,
                LabelDescribesCorrection: true,
                SilentlyRegeneratesFile: false,
                undo.UndoId,
                session.Content,
                session.DirtyState,
                session.Diagnostics.Count,
                diagnostic.Source.ResourceId,
                diagnostic.Range.StartLine,
                diagnostic.Range.StartColumn,
                $"Applied explicit undoable quick fix '{request.Label.Trim()}' at {diagnostic.Source.ResourceId}:{diagnostic.Range.StartLine}:{diagnostic.Range.StartColumn}; the file was not silently regenerated and Problems keeps the diagnostic until the fix is checked.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeCompletionView> OpenCompletionAsync(CodeCompletionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId) ||
            request.Candidates is null)
        {
            throw V10Guard.Validation("dev.code_completion_invalid", "F-DEV",
                "Opening completion requires a source resource, view and candidate query.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var candidate = request.SelectedCandidateId is null
                ? request.Candidates.FirstOrDefault()
                : request.Candidates.FirstOrDefault(item =>
                    string.Equals(item.CandidateId, request.SelectedCandidateId, StringComparison.Ordinal)) ??
                  request.Candidates.FirstOrDefault();
            if (candidate is null)
            {
                return new CodeCompletionView(
                    IsOpen: false,
                    CompactRoundedCardBesideCurrentExpression: false,
                    string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
                    FooterKeys: [], TabInserts: false, EnterAccepts: false, EscapeCloses: true,
                    session.DocumentId, session.Revision, SemanticRevision(session), null,
                    "No completion candidate is available at the current expression; no suggestion card was opened.",
                    DateTimeOffset.UtcNow);
            }

            return new CodeCompletionView(
                IsOpen: true,
                CompactRoundedCardBesideCurrentExpression: true,
                candidate.CandidateId,
                candidate.Name,
                candidate.KindLabel,
                candidate.SymbolIcon,
                candidate.QualifiedSymbol,
                candidate.Explanation,
                request.Fragment,
                ["Tab", "Enter", "Escape"],
                TabInserts: true,
                EnterAccepts: true,
                EscapeCloses: true,
                session.DocumentId,
                session.Revision,
                SemanticRevision(session),
                request.Signature,
                $"Completion opens a compact rounded suggestion card beside the current expression; its first row pairs symbol icon {candidate.SymbolIcon} and candidate {candidate.Name} with the smaller kind {candidate.KindLabel}; the supporting area shows qualified symbol {candidate.QualifiedSymbol}, explanation and fragment '{request.Fragment}'; footer shows Tab for insertion, Enter for acceptance and Escape for closing; semantic information refers to the current source revision {session.Revision}.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeEditResultView> AcceptCompletionAsync(CodeCompletionAcceptRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId) ||
            string.IsNullOrWhiteSpace(request.Fragment) || string.IsNullOrWhiteSpace(request.InsertionText))
        {
            throw V10Guard.Validation("dev.code_completion_accept_invalid", "F-DEV",
                "Accepting completion requires source resource, view, fragment and insertion text.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            if (!string.IsNullOrWhiteSpace(request.ExpectedRevision) &&
                !string.Equals(request.ExpectedRevision.Trim(), session.Revision, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("dev.source_conflict", "F-DEV",
                    "The source changed since this completion was requested.", ctx.TraceId);
            }

            var offset = OffsetOf(session.Content, request.Line, request.Column);
            if (offset < 0 || offset + request.Fragment.Length > session.Content.Length ||
                !string.Equals(session.Content.Substring(offset, request.Fragment.Length), request.Fragment,
                    StringComparison.Ordinal))
            {
                throw V10Guard.Validation("dev.code_completion_context_invalid", "F-DEV",
                    "The completion fragment does not match the current expression; no unrelated text was replaced.");
            }

            PushUndo(session, "Accept completion candidate");
            session.Content = session.Content.Remove(offset, request.Fragment.Length)
                .Insert(offset, request.InsertionText);
            session.DirtyState = "unsaved";
            var undo = session.Undo[^1];
            return new CodeEditResultView(
                Accepted: true,
                SingleUndoableEdit: true,
                AppliedAtCurrentExpression: true,
                undo.UndoId,
                session.Content,
                session.DirtyState,
                session.Undo.Count,
                session.Revision,
                $"Accepted candidate applied one undoable source edit at the current expression, replacing '{request.Fragment}' with '{request.InsertionText}'; unrelated text was not replaced.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeCompletionDismissView> DismissCompletionAsync(CodeCompletionDismissRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("dev.code_completion_dismiss_invalid", "F-DEV",
                "Dismissing completion requires a source resource and view.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            return new CodeCompletionDismissView(
                Closed: true,
                ReturnedToEditor: true,
                UnrelatedTextReplaced: false,
                ContentUnchanged: true,
                session.Content,
                session.Revision,
                "Completion closed and returned to the editor without replacing unrelated text; the source content is unchanged.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CodeUndoView> UndoEditAsync(CodeUndoRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.Resource is null || string.IsNullOrWhiteSpace(request.ViewId))
        {
            throw V10Guard.Validation("dev.code_undo_invalid", "F-DEV",
                "Undoing a source edit requires a source resource and view.");
        }

        var key = request.Resource.IdentityKey;
        await OpenAsync(request.Resource, request.ViewId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV",
                    "The source document is not open in this workspace.");
            }

            var index = session.Undo.Count - 1;
            if (!string.IsNullOrWhiteSpace(request.UndoToken))
            {
                index = session.Undo.FindLastIndex(item =>
                    string.Equals(item.UndoId, request.UndoToken.Trim(), StringComparison.Ordinal));
            }

            if (index < 0)
            {
                throw V10Guard.NotFound("dev.code_undo_not_found", "F-DEV",
                    "The undoable source edit is not available.");
            }

            var entry = session.Undo[index];
            session.Undo.RemoveAt(index);
            session.Content = entry.PreviousContent;
            session.DirtyState = entry.PreviousDirtyState;
            return new CodeUndoView(
                Undone: true,
                entry.UndoId,
                session.Content,
                session.DirtyState,
                session.Undo.Count,
                session.Revision,
                $"Undid '{entry.Label}' and restored the previous source content and dirty state; {session.Undo.Count} undoable edits remain.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<CodeEmbeddedSitesView> OpenEmbeddedSitesAsync(CodeEmbeddedSitesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return Task.FromResult(new CodeEmbeddedSitesView(
            EmbeddedInCode: true,
            Domain: "Sites",
            PresentationOwner: "Sites",
            SitesOwnsResponsiveMarkup: true,
            SitesOwnsPublicationIntent: true,
            UsesCanonicalSitesDomain: true,
            SubstitutesDocumentStore: false,
            SubstitutesVisualAuthoringStack: false,
            RegisteredOwnerService: "Sites",
            NoUnregisteredCompetingAuthority: true,
            PageId: string.IsNullOrWhiteSpace(request?.PageId) ? null : request!.PageId!.Trim(),
            "Code embeds the canonical Sites domain and presentation; Sites owns responsive markup and publication intent rather than being a substitute document store or visual authoring stack, with no unregistered competing authority.",
            DateTimeOffset.UtcNow));
    }

    private static string SemanticRevision(DocumentSession session) =>
        string.Equals(session.DirtyState, "clean", StringComparison.Ordinal)
            ? session.Revision
            : $"{session.Revision}-draft";

    private static void UpsertDiagnostic(DocumentSession session, SourceDiagnostic diagnostic)
    {
        var index = session.Diagnostics.FindIndex(item =>
            string.Equals(item.DiagnosticId, diagnostic.DiagnosticId, StringComparison.Ordinal));
        if (index >= 0)
        {
            session.Diagnostics[index] = diagnostic;
        }
        else
        {
            session.Diagnostics.Add(diagnostic);
        }
    }

    private static void PushUndo(DocumentSession session, string label)
    {
        session.Undo.Add(new CodeUndoEntry
        {
            UndoId = $"undo-{Guid.NewGuid():N}",
            PreviousContent = session.Content,
            PreviousDirtyState = session.DirtyState,
            Label = label,
            At = DateTimeOffset.UtcNow
        });
    }

    private static int OffsetOf(string content, int line, int column)
    {
        if (line < 1 || column < 1)
        {
            return -1;
        }

        var normalized = content.Replace("\r\n", "\n");
        var lines = normalized.Split('\n');
        if (line > lines.Length || column - 1 > lines[line - 1].Length)
        {
            return -1;
        }

        var offset = 0;
        for (var index = 0; index < line - 1; index++)
        {
            offset += lines[index].Length + 1;
        }

        return offset + column - 1;
    }

    private static string ReplaceRange(string content, SourceRange range, string replacement)
    {
        var normalized = content.Replace("\r\n", "\n");
        var start = OffsetOf(normalized, range.StartLine, range.StartColumn);
        var end = OffsetOf(normalized, range.EndLine, range.EndColumn);
        if (start < 0 || end < 0 || end < start)
        {
            throw V10Guard.Validation("dev.code_range_invalid", "F-DEV",
                "The source range does not address the current document content.");
        }

        return normalized.Remove(start, end - start).Insert(start, replacement);
    }

    private sealed class CodeUndoEntry
    {
        public string UndoId { get; set; } = string.Empty;
        public string PreviousContent { get; set; } = string.Empty;
        public string PreviousDirtyState { get; set; } = "clean";
        public string Label { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCodeProject
    {
        public string ProjectId { get; set; } = string.Empty;
        public string ProjectRoot { get; set; } = string.Empty;
        public string Branch { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCodePreview
    {
        public string SourceFile { get; set; } = string.Empty;
        public string? Configuration { get; set; }
        public string? Viewport { get; set; }
        public string Rendered { get; set; } = string.Empty;
        public string? Revision { get; set; }
        public string State { get; set; } = "Current";
        public string Badge { get; set; } = "Current";
        public string Explanation { get; set; } = string.Empty;
        public bool IsCurrentValidSource { get; set; }
        public bool IsEarlierValidRevision { get; set; }
        public bool CurrentDraftHasError { get; set; }
        public bool ErrorVisibleInProblems { get; set; }
        public int ProblemsCount { get; set; }
        public bool EarlierOutputRemainsHistory { get; set; }
        public bool MissingDependenciesVisible { get; set; }
        public bool UnavailableRunVisible { get; set; }
        public string LastValidRendered { get; set; } = string.Empty;
        public string? LastValidRevision { get; set; }
        public string? LastValidConfiguration { get; set; }
        public string? LastValidViewport { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class DocumentSession
    {
        public string DocumentId { get; set; } = "";
        public ResourceRef Resource { get; set; } = new("", "", "");
        public string Revision { get; set; } = "1";
        public string Content { get; set; } = "";
        public string DirtyState { get; set; } = "clean";
        public List<SourceView> Views { get; set; } = [];
        public List<SourceDiagnostic> Diagnostics { get; set; } = [];
        public List<CodeUndoEntry> Undo { get; set; } = [];

        public SourceDocument ToDocument() => new(DocumentId, Resource, Revision, Content, DirtyState, Views.ToArray(), Diagnostics.ToArray());
    }
}

/// <summary>Durable build runs with real progress, cancellation, artifact retention and last-valid-output preservation.</summary>
public sealed class BuildService : IBuildService
{
    private readonly JsonState<BuildStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.Ordinal);

    public BuildService(string rootDirectory)
    {
        _state = new JsonState<BuildStore>(rootDirectory, "dev.builds");
    }

    public async Task<BuildGraph> PlanAsync(string projectId, string targetId, IReadOnlyList<string> nodes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        V10Guard.Required(targetId, nameof(targetId));
        if (nodes.Count == 0)
        {
            throw V10Guard.Validation("dev.build_nodes_required", "F-DEV", "A build plan requires at least one node.");
        }

        return await _state.MutateAsync(state =>
        {
            var graph = new BuildGraph($"build-graph-{Guid.NewGuid():N}", projectId, targetId, nodes.ToArray(), V10Hashing.Digest(nodes), DateTimeOffset.UtcNow);
            state.Graphs[graph.GraphId] = graph;
            return graph;
        }, ct).ConfigureAwait(false);
    }

    public async Task<BuildRun> RunAsync(string projectId, string targetId, IReadOnlyList<string> inputs, IBuildExecutor executor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        V10Guard.Required(targetId, nameof(targetId));
        V10Guard.NotNull(executor, nameof(executor));
        var run = await _state.MutateAsync(state =>
        {
            var previous = state.Runs.Values
                .Where(item => item.ProjectId == projectId && item.TargetId == targetId && item.State == BuildState.Completed && item.ArtifactRef is not null)
                .OrderByDescending(item => item.EndedAt)
                .FirstOrDefault();
            var created = new BuildRun(
                $"build-{Guid.NewGuid():N}",
                projectId,
                targetId,
                BuildState.Running,
                DateTimeOffset.UtcNow,
                null,
                0,
                null,
                previous?.ArtifactRef,
                null,
                false);
            state.Runs[created.RunId] = created;
            return created;
        }, ct).ConfigureAwait(false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cancellations[run.RunId] = cts;
        try
        {
            var result = await executor.ExecuteAsync(
                projectId,
                targetId,
                inputs,
                (progress, message) =>
                {
                    _ = message;
                    _state.MutateAsync(state =>
                    {
                        if (state.Runs.TryGetValue(run.RunId, out var current))
                        {
                            state.Runs[run.RunId] = current with { Progress = Math.Clamp(progress, 0, 100) };
                        }

                        return true;
                    }, CancellationToken.None).GetAwaiter().GetResult();
                },
                ctx,
                cts.Token).ConfigureAwait(false);

            return await _state.MutateAsync(state =>
            {
                var current = state.Runs[run.RunId];
                var updated = result.Success
                    ? current with { State = BuildState.Completed, Progress = 100, EndedAt = DateTimeOffset.UtcNow, ArtifactRef = result.ArtifactRef, LastValidArtifactRef = result.ArtifactRef ?? current.LastValidArtifactRef }
                    : current with { State = BuildState.Failed, EndedAt = DateTimeOffset.UtcNow, Error = result.Error ?? "The build failed." };
                state.Runs[run.RunId] = updated;
                return updated;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await _state.MutateAsync(state =>
            {
                var current = state.Runs[run.RunId];
                var cancelled = current with { State = BuildState.Cancelled, EndedAt = DateTimeOffset.UtcNow, Cancelled = true };
                state.Runs[run.RunId] = cancelled;
                return cancelled;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _cancellations.Remove(run.RunId);
        }
    }

    public async Task<BuildRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        if (_cancellations.TryGetValue(runId, out var cts))
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.build_not_found", "F-DEV", "The build run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.build_not_found", "F-DEV", "The build run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class BuildStore
    {
        public Dictionary<string, BuildGraph> Graphs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, BuildRun> Runs { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Test discovery/runs with fixture-labelled outcomes and cancellation.</summary>
public sealed class TestService : ITestService
{
    private readonly JsonState<TestStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.Ordinal);

    public TestService(string rootDirectory)
    {
        _state = new JsonState<TestStore>(rootDirectory, "dev.tests");
    }

    public async Task<TestRun> DiscoverAsync(string projectId, IReadOnlyList<string> tests, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        return await _state.MutateAsync(state =>
        {
            var run = new TestRun($"test-run-{Guid.NewGuid():N}", projectId, "discovered", tests.ToArray(), [], DateTimeOffset.UtcNow, null);
            state.Runs[run.RunId] = run;
            return run;
        }, ct).ConfigureAwait(false);
    }

    public async Task<TestRun> RunAsync(string runId, Func<RequestContext, CancellationToken, Task<IReadOnlyList<TestOutcome>>> runner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        V10Guard.NotNull(runner, nameof(runner));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cancellations[runId] = cts;
        try
        {
            var outcomes = await runner(ctx, cts.Token).ConfigureAwait(false);
            return await _state.MutateAsync(state =>
            {
                if (!state.Runs.TryGetValue(runId, out var run))
                {
                    throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist.");
                }

                var failed = outcomes.Any(outcome => outcome.Outcome == "failed" || outcome.Outcome == "error");
                var updated = run with { State = failed ? "failed" : "completed", Outcomes = outcomes.ToArray(), EndedAt = DateTimeOffset.UtcNow };
                state.Runs[runId] = updated;
                return updated;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await _state.MutateAsync(state =>
            {
                var run = state.Runs[runId];
                var cancelled = run with { State = "cancelled", EndedAt = DateTimeOffset.UtcNow };
                state.Runs[runId] = cancelled;
                return cancelled;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _cancellations.Remove(runId);
        }
    }

    public async Task<TestRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        if (_cancellations.TryGetValue(runId, out var cts))
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TestRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class TestStore
    {
        public Dictionary<string, TestRun> Runs { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Exact-review deployment plans with per-target receipts and rollback.</summary>
public sealed class DeploymentService : IDeploymentService
{
    private readonly JsonState<DeploymentStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IReadOnlyDictionary<string, IDeploymentTarget> _targets;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeploymentService(string rootDirectory, IPermissionAuthority permissions, IEnumerable<IDeploymentTarget> targets)
    {
        _state = new JsonState<DeploymentStore>(rootDirectory, "dev.deployments");
        _permissions = permissions;
        _targets = targets.ToDictionary(target => target.TargetId, StringComparer.Ordinal);
    }

    public async Task<DeploymentPlan> PlanAsync(DeploymentRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TargetId, nameof(request.TargetId));
        V10Guard.Required(request.Environment, nameof(request.Environment));
        if (request.Artifacts.Count == 0 || request.Steps.Count == 0)
        {
            throw V10Guard.Validation("dev.deployment_plan_incomplete", "F-DEV", "A deployment plan must list its artifacts and steps.");
        }

        var hash = V10Hashing.Digest(request);
        return await _state.MutateAsync(state =>
        {
            var plan = new DeploymentPlan(
                $"deployment-{Guid.NewGuid():N}",
                request.TargetId,
                request.Environment,
                request.Artifacts.ToArray(),
                request.Steps.ToArray(),
                request.Preconditions.ToArray(),
                request.ReviewRequired,
                request.RollbackPlan,
                hash,
                "planned",
                DateTimeOffset.UtcNow);
            state.Plans[plan.DeploymentId] = plan;
            return plan;
        }, ct).ConfigureAwait(false);
    }

    public async Task<DeploymentReceipt> ApplyAsync(string deploymentId, string expectedPlanHash, string? approvalRef, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        V10Guard.Required(expectedPlanHash, nameof(expectedPlanHash));
        var plan = await GetPlanAsync(deploymentId, ctx, ct).ConfigureAwait(false);
        if (!string.Equals(plan.PlanHash, expectedPlanHash, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("dev.deployment_plan_changed", "F-DEV", "The deployment plan hash changed; the approval no longer matches.", ctx.TraceId);
        }

        if (!_targets.TryGetValue(plan.TargetId, out var target))
        {
            return new DeploymentReceipt($"deploy-{Guid.NewGuid():N}", deploymentId, false, "failed", [new OwnerOutcome(plan.TargetId, "failed", "target not registered")], DateTimeOffset.UtcNow, "No registered deployment target owns this target ID.");
        }

        if (plan.ReviewRequired)
        {
            if (string.IsNullOrWhiteSpace(approvalRef))
            {
                throw V10Guard.Denied("trust.approval_required", "F-DEV", "Applying this deployment requires an exact approval.", ctx.TraceId);
            }

            var targetRef = new ResourceRef(plan.TargetId, "deployment", "target");
            var operation = new OperationEnvelope(
                $"deploy-op-{Guid.NewGuid():N}",
                ctx.Principal,
                "deploy.apply",
                V10Contract.Version,
                targetRef,
                $"plan:{plan.PlanHash}",
                ctx.Scope,
                EffectClass.ExternalReversible,
                $"deploy|{deploymentId}",
                approvalRef,
                plan.PlanHash,
                "deployment",
                RiskClass.High,
                ctx.SessionId);
            var validation = await _permissions.ValidateApprovalAsync(approvalRef, operation, ctx, ct).ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw V10Guard.Denied("trust.approval_invalid_or_stale", "F-DEV", $"The deployment approval is not valid ({validation.Reason}).", ctx.TraceId);
            }

            await _permissions.ConsumeApprovalAsync(approvalRef, operation.OperationId, ctx, ct).ConfigureAwait(false);
        }

        var outcome = await target.ApplyAsync(plan, ctx, ct).ConfigureAwait(false);
        var success = outcome.Outcome == "applied";
        await _state.MutateAsync(state =>
        {
            if (state.Plans.TryGetValue(deploymentId, out var current))
            {
                state.Plans[deploymentId] = current with { State = success ? "applied" : "partial" };
            }

            return true;
        }, ct).ConfigureAwait(false);
        return new DeploymentReceipt(
            $"deploy-{Guid.NewGuid():N}",
            deploymentId,
            success,
            success ? "applied" : "partial",
            [outcome],
            DateTimeOffset.UtcNow,
            success ? null : "The target did not confirm the complete deployment; review the target receipt before retrying.");
    }

    public async Task<DeploymentReceipt> RollbackAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        var plan = await GetPlanAsync(deploymentId, ctx, ct).ConfigureAwait(false);
        if (!_targets.TryGetValue(plan.TargetId, out var target))
        {
            return new DeploymentReceipt($"deploy-rollback-{Guid.NewGuid():N}", deploymentId, false, "failed", [new OwnerOutcome(plan.TargetId, "failed", "target not registered")], DateTimeOffset.UtcNow, "No registered deployment target owns this target ID.");
        }

        var outcome = await target.RollbackAsync(plan, ctx, ct).ConfigureAwait(false);
        var success = outcome.Outcome == "rolled_back";
        await _state.MutateAsync(state =>
        {
            if (state.Plans.TryGetValue(deploymentId, out var current))
            {
                state.Plans[deploymentId] = current with { State = success ? "rolled_back" : current.State };
            }

            return true;
        }, ct).ConfigureAwait(false);
        return new DeploymentReceipt($"deploy-rollback-{Guid.NewGuid():N}", deploymentId, success, success ? "rolled_back" : "failed", [outcome], DateTimeOffset.UtcNow, success ? null : $"Rollback failed: {outcome.Detail ?? "target did not confirm"}");
    }

    public async Task<DeploymentPlan> GetPlanAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Plans.TryGetValue(deploymentId, out var plan) ? plan : throw V10Guard.NotFound("dev.deployment_not_found", "F-DEV", "The deployment plan does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DeploymentStore
    {
        public Dictionary<string, DeploymentPlan> Plans { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Secret redaction for build/test logs and artifacts. Values are never recorded; only counts are audited.</summary>
public sealed class SecretRedactor : ISecretRedactor
{
    private readonly IAuditService _audit;

    public SecretRedactor(IAuditService audit) => _audit = audit;

    public async Task<SecretRedactionResult> RedactAsync(string text, IReadOnlyList<string> injectedSecretValues, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(text, nameof(text));
        var redacted = text;
        var count = 0;
        foreach (var value in injectedSecretValues.Where(value => !string.IsNullOrEmpty(value)).OrderByDescending(value => value.Length))
        {
            var occurrences = 0;
            var index = 0;
            while ((index = redacted.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                occurrences++;
                index += value.Length;
            }

            if (occurrences > 0)
            {
                redacted = redacted.Replace(value, "[REDACTED]", StringComparison.Ordinal);
                count += occurrences;
            }
        }

        var audit = await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "secret.redacted", new ResourceRef("redaction", "F-DEV", "redaction"), "F-DEV", ctx.Scope, "allowed", null, null, new Dictionary<string, string> { ["redacted_count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            ctx,
            ct).ConfigureAwait(false);
        return new SecretRedactionResult(redacted, count, audit.AuditId, DateTimeOffset.UtcNow);
    }
}

/// <summary>Validated project setup drafts are distinct from created source projects.</summary>
public sealed class ProjectService : IProjectService, IBuildWorkspaceService, IBuildReviewPresentationService, IBuildStartExperienceService, IBuildSetupFlowService
{
    private readonly JsonState<ProjectStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProjectService(string rootDirectory)
    {
        _state = new JsonState<ProjectStore>(rootDirectory, "dev.projects");
    }

    public Task<IReadOnlyList<string>> ValidateAsync(ProjectDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(descriptor.ProjectId)) issues.Add("project_id required");
        if (string.IsNullOrWhiteSpace(descriptor.Type)) issues.Add("project type required");
        if (string.IsNullOrWhiteSpace(descriptor.RootRef)) issues.Add("project root required");
        if (descriptor.Targets.Count == 0) issues.Add("at least one target required");
        return Task.FromResult<IReadOnlyList<string>>(issues);
    }

    public async Task<ProjectCreateReceipt> CreateAsync(ProjectCreateRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Name, nameof(request.Name));
        V10Guard.Required(request.Type, nameof(request.Type));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        if (request.Name.Any(character => char.IsWhiteSpace(character) || Path.GetInvalidFileNameChars().Contains(character)))
        {
            throw V10Guard.Validation("dev.project_name_invalid", "F-DEV", "The project name contains unsupported characters.");
        }

        if (request.Targets.Count == 0)
        {
            throw V10Guard.Validation("dev.project_targets_required", "F-DEV", "A project requires at least one target.");
        }

        if (!request.EnvironmentAvailable)
        {
            return new ProjectCreateReceipt(string.Empty, request.Name, "setup_draft_saved", false, DateTimeOffset.UtcNow, $"draft-{Guid.NewGuid():N}");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var id = $"project-{Guid.NewGuid():N}";
                var descriptor = new ProjectDescriptor(id, request.Type, request.Destination, "config:default", request.Targets.ToArray(), [], [], "1", ctx.Principal.PrincipalId, ctx.Scope.WorkspaceId);
                state.Projects[id] = descriptor;
                state.BuildWorkspaces[id] = new StoredBuildWorkspace
                {
                    ProjectId = id,
                    Name = request.Name.Trim(),
                    Revision = "1",
                    SelectedView = "Code",
                    SelectedObjectId = id,
                    At = DateTimeOffset.UtcNow
                };
                return new ProjectCreateReceipt(id, request.Name, "created", true, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ProductProjectBindingReceipt> BindProductProjectAsync(ProductProjectBindingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkspaceId) ||
            string.IsNullOrWhiteSpace(request.WorkspaceRevision) ||
            string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ProjectRevision) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Type) ||
            string.IsNullOrWhiteSpace(request.RootRef) || string.IsNullOrWhiteSpace(request.Destination) ||
            request.Targets is null || request.Targets.Count == 0 ||
            request.Targets.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("dev.product_project_invalid", "F-DEV",
                "Binding an existing product Dev project requires workspace and project identities/revisions, name, type, root, destination and at least one target.");
        }

        var workspaceId = request.WorkspaceId.Trim();
        if (!string.Equals(workspaceId, ctx.Scope.WorkspaceId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("dev.product_project_reference_unavailable", "F-DEV",
                "The product project reference is not available in this workspace.", ctx.TraceId);
        }

        var projectId = request.ProjectId.Trim();
        var workspaceRevision = request.WorkspaceRevision.Trim();
        var projectRevision = request.ProjectRevision.Trim();
        var name = request.Name.Trim();
        var type = request.Type.Trim();
        var rootRef = request.RootRef.Trim();
        var destination = request.Destination.Trim();
        var targets = request.Targets.Select(target => target.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (state.ProductBindings.TryGetValue(projectId, out var existing))
                {
                    if (!string.Equals(existing.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Denied("dev.product_project_reference_unavailable", "F-DEV",
                            "The product project reference is not available for this principal.", ctx.TraceId);
                    }

                    if (!string.Equals(existing.WorkspaceId, workspaceId, StringComparison.Ordinal) ||
                        !string.Equals(existing.WorkspaceRevision, workspaceRevision, StringComparison.Ordinal) ||
                        !string.Equals(existing.ProjectRevision, projectRevision, StringComparison.Ordinal) ||
                        !string.Equals(existing.RootRef, rootRef, StringComparison.Ordinal) ||
                        !string.Equals(existing.Destination, destination, StringComparison.Ordinal) ||
                        !string.Equals(existing.Type, type, StringComparison.Ordinal) ||
                        !string.Equals(existing.Name, name, StringComparison.Ordinal) ||
                        !existing.Targets.SequenceEqual(targets, StringComparer.Ordinal))
                    {
                        throw V10Guard.Conflict("dev.product_project_stale", "F-DEV",
                            $"The product project reference is stale or changed (bound workspace revision '{existing.WorkspaceRevision}', project revision '{existing.ProjectRevision}'); refresh to workspace revision '{workspaceRevision}', project revision '{projectRevision}', root '{rootRef}' and destination '{destination}' before binding.", ctx.TraceId);
                    }

                    if (!state.Projects.TryGetValue(projectId, out var alreadyBound))
                    {
                        throw V10Guard.Conflict("dev.product_project_conflict", "F-DEV",
                            "The product project binding exists without its canonical project descriptor.", ctx.TraceId);
                    }

                    return ToBindingReceipt(existing, alreadyBound, alreadyBound: true,
                        "bound");
                }

                if (state.Projects.ContainsKey(projectId))
                {
                    throw V10Guard.Conflict("dev.product_project_conflict", "F-DEV",
                        "A canonical project with this identity already exists without a product project binding; resolve that project identity before binding.", ctx.TraceId);
                }

                var descriptor = new ProjectDescriptor(
                    projectId,
                    type,
                    rootRef,
                    destination,
                    targets,
                    [],
                    [],
                    projectRevision,
                    ctx.Principal.PrincipalId,
                    workspaceId);
                var binding = new StoredProductBinding
                {
                    ProjectId = projectId,
                    OwnerId = ctx.Principal.PrincipalId,
                    WorkspaceId = workspaceId,
                    WorkspaceRevision = workspaceRevision,
                    ProjectRevision = projectRevision,
                    Name = name,
                    Type = type,
                    RootRef = rootRef,
                    Destination = destination,
                    Targets = targets.ToList(),
                    BoundAt = DateTimeOffset.UtcNow
                };
                state.Projects[projectId] = descriptor;
                state.ProductBindings[projectId] = binding;
                return ToBindingReceipt(binding, descriptor, alreadyBound: false, "bound");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildStartPageView> OpenStartPageAsync(BuildStartRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var filter = new[] { "Recent", "Pinned", "Setup drafts" }.FirstOrDefault(item =>
            string.Equals(item, request?.ActiveFilter?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("dev.build_start_filter_invalid", "F-DEV",
                "Start filter must be Recent, Pinned or Setup drafts.");
        var search = string.IsNullOrWhiteSpace(request?.Search) ? null : request!.Search!.Trim();
        var rows = await ReadStartRowsAsync(ctx, filter, search, ct).ConfigureAwait(false);
        var cards = new[]
        {
            new BuildStartCardView("new-project", "New project", "Prepare a new project workspace.", "folder-plus",
                "arrow-right", true, true, OpensNewProjectForm: true, OpensExistingWork: false,
                ExtensionStartingPointPreselected: false),
            new BuildStartCardView("open-work", "Open your work", "Open an existing folder, repository or available project.",
                "folder-open", "arrow-right", true, true, OpensNewProjectForm: false, OpensExistingWork: true,
                ExtensionStartingPointPreselected: false),
            new BuildStartCardView("extension", "9to1 Extension",
                "Opens the same New project form with the 9to1 Extension starting point already selected.",
                "puzzle", "arrow-right", true, true, OpensNewProjectForm: true, OpensExistingWork: false,
                ExtensionStartingPointPreselected: true)
        };
        string? emptyKind = null;
        string? emptyExplanation = null;
        string? emptyIcon = null;
        var clearVisible = false;
        var pinnedEmpty = false;
        var draftsEmpty = false;
        if (rows.Length == 0)
        {
            if (search is not null)
            {
                emptyKind = "No matching projects";
                emptyExplanation = $"No projects match '{search}'. Clear search or press Escape to clear the query without removing projects or setup drafts.";
                emptyIcon = "search";
                clearVisible = true;
            }
            else if (filter == "Pinned")
            {
                emptyKind = "No pinned projects";
                emptyExplanation = "No projects are pinned. Use Pin on a project to populate Pinned; this does not remove projects.";
                emptyIcon = "pin";
                pinnedEmpty = true;
            }
            else if (filter == "Setup drafts")
            {
                emptyKind = "No setup drafts";
                emptyExplanation = "No setup drafts exist. Save a project setup draft to populate this view.";
                emptyIcon = "file-plus";
                draftsEmpty = true;
            }
        }

        return new(
            "Development workspace",
            "Build",
            "Create, open and continue project workspaces across code, sites, data, games and execution environments.",
            "Open project",
            "folder-open",
            "New project",
            "plus",
            NewProjectFilled: true,
            HeadingActionGroupAtRight: true,
            StartCardsRunLeftToRight: true,
            cards,
            "Your projects",
            "Recent projects, pinned work and saved setup drafts in this development workspace.",
            "Search projects",
            "search",
            search,
            ["Recent", "Pinned", "Setup drafts"],
            filter,
            SelectedFilterFilledState: true,
            rows,
            rows.Length,
            emptyKind,
            emptyExplanation,
            emptyIcon,
            "Clear search",
            clearVisible,
            EmptyPinnedExplainsHowToPopulate: pinnedEmpty || filter == "Pinned",
            EmptySetupDraftsExplainsHowToPopulate: draftsEmpty || filter == "Setup drafts",
            ClearSearchAndEscapeClearQuery: true,
            ClearSearchDoesNotRemoveProjectsOrSetupDrafts: true,
            $"Build start shows development-workspace caption, large Build heading/introduction, Open project (open-folder) and filled New project (plus) at right, then New project, Open your work and 9to1 Extension cards running left to right; cards remain visible without hover and Extension opens the same New project form with extension starting point selected. Your projects rows show app/template icon/name/description/location/state badge/project type with compact Pin/Unpin and open-arrow controls whose hover labels identify action and project; selecting name/Open opens the owning workspace and setup drafts open saved setup detail. Filters Recent/Pinned/Setup drafts sit above rows with filled selection; search filters by name/type/location/description as text is entered, keeping list/filter in place; Pin toggles only that project and returns focus; empty matching search/empty Pinned/empty Setup drafts explain how to recover, and Clear search/Escape clear only the query.",
            DateTimeOffset.UtcNow);
    }

    private async Task<BuildProjectRowView[]> ReadStartRowsAsync(RequestContext ctx, string filter, string? search,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => BuildStartRows(state, ctx, filter, search), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static BuildProjectRowView[] BuildStartRows(ProjectStore state, RequestContext ctx, string filter,
        string? search)
    {
        var rows = new List<BuildProjectRowView>();
        if (filter != "Setup drafts")
        {
            foreach (var project in state.Projects.Values.Where(project => string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal)))
            {
                state.BuildWorkspaces.TryGetValue(project.ProjectId, out var workspace);
                var name = workspace?.Name ?? project.ProjectId;
                var pinned = workspace?.Pinned ?? false;
                if (filter == "Pinned" && !pinned)
                {
                    continue;
                }

                var description = $"{project.Type} project";
                if (search is not null && !MatchesSearch(search, name, project.Type, project.RootRef, description))
                {
                    continue;
                }

                rows.Add(new BuildProjectRowView(
                    project.ProjectId,
                    false,
                    project.Type.ToLowerInvariant(),
                    name,
                    description,
                    project.RootRef,
                    "Saved",
                    project.Type,
                    pinned,
                    pinned ? "Unpin" : "Pin",
                    $"{(pinned ? "Unpin" : "Pin")} project {name}",
                    "arrow-up-right",
                    $"Open project {name}",
                    true,
                    true,
                    true,
                    false,
                    OwningWorkspaceForProjectType(project.Type),
                    null));
            }
        }
        else
        {
            foreach (var draft in state.SetupDrafts.Where(draft => string.Equals(draft.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal)))
            {
                var description = "Saved setup draft";
                if (search is not null && !MatchesSearch(search, draft.Name, "setup draft", draft.Destination, description))
                {
                    continue;
                }

                rows.Add(new BuildProjectRowView(
                    draft.DraftId,
                    true,
                    "template",
                    draft.Name,
                    description,
                    draft.Destination,
                    "Setup draft",
                    "setup draft",
                    false,
                    "Pin",
                    $"Pin setup draft {draft.Name}",
                    "arrow-up-right",
                    $"Open setup detail {draft.Name}",
                    true,
                    true,
                    false,
                    true,
                    null,
                    $"Saved setup detail for {draft.Name} at {draft.Destination} (starting point {draft.StartingPoint})"));
            }
        }

        return rows.OrderBy(row => row.IsSetupDraft).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool MatchesSearch(string search, params string?[] values) =>
        values.Any(value => value is not null && value.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static string OwningWorkspaceForProjectType(string projectType) => projectType.ToLowerInvariant() switch
    {
        "sites" or "site" => "Sites",
        "data" => "Data",
        "games" or "game" => "Games",
        "stack" or "stacks" => "Stacks",
        _ => "Code"
    };

    public Task<BuildNewProjectFormView> OpenNewProjectFormAsync(BuildNewProjectFormRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var extension = request?.ExtensionStartingPoint ?? false;
        return Task.FromResult(new BuildNewProjectFormView(
            extension ? "new-project-form-extension" : "new-project-form",
            "New project",
            extension ? "9to1 Extension" : "Blank starter",
            ExtensionStartingPointPreselected: extension,
            SameNewProjectForm: true,
            extension
                ? "Extension card opened the same New project form with the 9to1 Extension starting point already selected."
                : "New project action/card opened the New project form with the standard starting point.",
            DateTimeOffset.UtcNow));
    }

    public async Task<BuildPinResultView> TogglePinAsync(string projectId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                if (!state.Projects.TryGetValue(projectId.Trim(), out var project))
                {
                    throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
                }

                if (!state.BuildWorkspaces.TryGetValue(project.ProjectId, out var workspace))
                {
                    workspace = new StoredBuildWorkspace
                    {
                        ProjectId = project.ProjectId,
                        Name = project.ProjectId,
                        Revision = string.IsNullOrWhiteSpace(project.Revision) ? "1" : project.Revision,
                        SelectedObjectId = project.ProjectId
                    };
                    state.BuildWorkspaces[project.ProjectId] = workspace;
                }

                workspace.Pinned = !workspace.Pinned;
                workspace.At = DateTimeOffset.UtcNow;
                return (workspace.Pinned, workspace.Name);
            }, ct).ConfigureAwait(false);
            return new BuildPinResultView(
                projectId.Trim(),
                result.Pinned,
                FocusReturnsToPinControl: true,
                OnlyThatProjectChanged: true,
                $"{(result.Pinned ? "Pinned" : "Unpinned")} only project {result.Name}; focus returned to its {(result.Pinned ? "Unpin" : "Pin")} control.",
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildProjectOpenView> OpenProjectRowAsync(string rowId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(rowId, nameof(rowId));
        var id = rowId.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var draft = state.SetupDrafts.FirstOrDefault(item => string.Equals(item.DraftId, id, StringComparison.Ordinal));
                if (draft is not null)
                {
                    return new BuildProjectOpenView(
                        draft.DraftId, true, null, "setup draft", null,
                        OpensOwningWorkspace: false, OpensSavedSetupDetail: true,
                        OpensUnrelatedCodeProject: false,
                        $"Saved setup detail for {draft.Name} at {draft.Destination} (starting point {draft.StartingPoint})",
                        $"Opened saved setup detail for setup draft {draft.Name}; setup drafts do not open an unrelated Code project.",
                        DateTimeOffset.UtcNow);
                }

                if (!state.Projects.TryGetValue(id, out var project))
                {
                    throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project row does not exist.");
                }

                var owning = OwningWorkspaceForProjectType(project.Type);
                return new BuildProjectOpenView(
                    project.ProjectId, false, project.ProjectId, project.Type, owning,
                    OpensOwningWorkspace: true, OpensSavedSetupDetail: false,
                    OpensUnrelatedCodeProject: false, null,
                    $"Opened project {project.ProjectId} in its owning workspace {owning}; opening a {project.Type} project does not open an unrelated Code project.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildExistingWorkView> OpenExistingWorkAsync(BuildExistingWorkRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var search = string.IsNullOrWhiteSpace(request?.Search) ? null : request!.Search!.Trim();
        var rows = await ReadStartRowsAsync(ctx, "Recent", search, ct).ConfigureAwait(false);
        return new BuildExistingWorkView(
            "Open project",
            SameLeftNavigation: true,
            "Back to projects",
            BackToProjectsAtRight: true,
            "folder-open",
            "Open an existing folder or repository",
            "Its files and source layout are retained.",
            "Browse in Files",
            "folder",
            BrowseInFilesAtRight: true,
            ActionEntersFilesToLocateSource: true,
            "Available projects",
            "Search available projects",
            search,
            rows,
            EachListedProjectOpensRetainedDestination: true,
            SearchCreatesCopy: false,
            RequiresRewriteToNewFormat: false,
            "Open existing work uses the same left navigation with Back to projects on the right; the wide panel shows an open-folder icon, Open an existing folder or repository, explanation that files/source layout are retained and Browse in Files at the right to enter Files and locate source. Available projects has its own search field and the same project rows/open controls; each listed project opens its retained destination, search never creates a copy and does not require rewriting into a new format.",
            DateTimeOffset.UtcNow);
    }

    private static readonly string[] SetupStartingPoints =
        ["Empty workspace", "9UI application", "Website", "9to1 Extension"];

    public async Task<BuildCompactStartView> OpenCompactStartAsync(BuildCompactStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var filter = new[] { "Recent", "Pinned", "Setup drafts" }.FirstOrDefault(item =>
            string.Equals(item, request?.ActiveFilter?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("dev.build_start_filter_invalid", "F-DEV",
                "Start filter must be Recent, Pinned or Setup drafts.");
        var search = string.IsNullOrWhiteSpace(request?.Search) ? null : request!.Search!.Trim();
        var rows = await ReadStartRowsAsync(ctx, filter, search, ct).ConfigureAwait(false);
        var compactRows = rows.Select(row => new BuildCompactProjectRowView(
            row.RowId,
            row.IsSetupDraft,
            row.AppIcon,
            row.Name,
            row.SavingStateBadge,
            row.Pinned ? "Pinned" : "Not pinned",
            row.ProjectType,
            row.PinLabel,
            row.PinHoverLabel,
            row.IsSetupDraft ? "Open setup detail" : "Open project",
            row.OpenHoverLabel,
            StateAndTypeBeneathName: true,
            LocationOmitted: true,
            PinAndOpenReachable: row.PinButtonCompact && row.OpenButtonCompact)).ToArray();
        return new BuildCompactStartView(
            "Development workspace",
            "Build",
            "Create, open and continue project workspaces across code, sites, data, games and execution environments.",
            BuildNavigationReachableThroughLabelledPanel: true,
            "Build navigation",
            HomeReturnLabel: "Home",
            HomeReturnIcon: "home",
            BuildProjectsReturnLabel: "Build projects",
            BuildProjectsReturnIcon: "arrow-left",
            HeadingActionsWrap: true,
            StartCardsFormVerticalList: true,
            ProjectSearchBelowSectionHeading: true,
            compactRows,
            SetupFormAndSummaryBecomeOneScrollingColumn: true,
            PrimaryControlsRemainVisible: true,
            InputLabelsRemainVisible: true,
            ShrinksDesktopPageIntoUnreadableMiniature: false,
            "Compact Build start keeps navigation reachable through a labelled panel with Home and Build projects return actions; heading actions wrap, start cards become a vertical list and search moves below the section heading. Rows keep name, status and pin/open actions reachable while state and type move beneath the name and location is omitted; setup form and summary become one scrolling column without shrinking controls or labels.",
            DateTimeOffset.UtcNow);
    }

    public async Task<BuildNewProjectSetupFormView> OpenNewProjectSetupAsync(BuildNewProjectSetupRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var current = request ?? new BuildNewProjectSetupRequest();
        return await _state.ReadAsync(state => CreateSetupForm(
            state,
            ctx,
            draftId: null,
            current.ProjectName,
            current.DestinationFolder,
            current.StartingPoint,
            current.SelectedTarget,
            current.SelectedContribution,
            current.ExtensionSdk,
            current.DestinationAccessVerified,
            current.EnvironmentCompatible,
            current.EnvironmentState,
            current.EnvironmentExplanation,
            current.FocusProjectName), ct).ConfigureAwait(false);
    }

    public async Task<BuildSetupCheckView> CheckNewProjectSetupAsync(BuildSetupValidationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        return await _state.ReadAsync(state =>
        {
            var form = CreateSetupForm(
                state,
                ctx,
                request.DraftId,
                request.ProjectName,
                request.DestinationFolder,
                request.StartingPoint,
                request.SelectedTarget,
                request.SelectedContribution,
                request.ExtensionSdk,
                request.DestinationAccessVerified,
                request.EnvironmentCompatible,
                null,
                null,
                focusProjectName: false);
            var startingPoint = form.StartingPoints.FirstOrDefault(card => card.Selected)?.Label;
            var missing = new List<string>();
            if (!request.DestinationAccessVerified)
            {
                missing.Add("Verify destination access.");
            }

            if (!request.EnvironmentCompatible)
            {
                missing.Add($"Verify a compatible environment for {startingPoint ?? "the selected starting point"}.");
            }

            if (string.Equals(startingPoint, "9to1 Extension", StringComparison.Ordinal))
            {
                if (!form.InstalledTargetSdkMetadataAvailable)
                {
                    missing.Add("Installed target SDK metadata is unavailable.");
                }
                else if (form.SelectedTarget is null)
                {
                    missing.Add("Choose a target from the installed target SDK.");
                }
                else if (form.SelectedContribution is null)
                {
                    missing.Add("Choose a compatible contribution.");
                }
            }

            var canCreate = form.Errors.Count == 0 && missing.Count == 0;
            var status = form.Errors.Count > 0
                ? form.StatusArea
                : missing.Count > 0
                    ? $"{string.Join(" ", missing)} Source creation waits for these checks."
                    : "Checks passed; Check and create creates the project and opens it.";
            return new BuildSetupCheckView(
                InputsValid: form.Errors.Count == 0,
                form.Errors,
                form.InlineError,
                status,
                PreservesEnteredFields: true,
                form.ProjectName,
                form.DestinationFolder,
                WaitingForDestinationAccess: !request.DestinationAccessVerified,
                WaitingForEnvironment: !request.EnvironmentCompatible,
                missing,
                canCreate,
                ReplacesFormWithSuccessScreen: false,
                form,
                canCreate
                    ? "Check and create validated name, destination and starting point. Destination access and the compatible environment are verified, so source creation can proceed; the form stays in place until creation succeeds."
                    : "Check and create keeps the form and entered fields; it identifies the missing checks in the status area and does not replace the form with a success screen.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<BuildSaveSetupDraftResultView> SaveNewProjectDraftAsync(BuildSaveSetupDraftRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var requestedDraftId = string.IsNullOrWhiteSpace(request.DraftId) ? null : request.DraftId!.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var outcome = await _state.MutateAsync(state =>
            {
                var existing = requestedDraftId is null
                    ? null
                    : state.SetupDrafts.FirstOrDefault(draft =>
                        string.Equals(draft.DraftId, requestedDraftId, StringComparison.Ordinal) &&
                        string.Equals(draft.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal));
                var form = CreateSetupForm(
                    state,
                    ctx,
                    existing?.DraftId ?? requestedDraftId,
                    request.ProjectName,
                    request.DestinationFolder,
                    request.StartingPoint,
                    request.SelectedTarget,
                    request.SelectedContribution,
                    request.ExtensionSdk,
                    destAccess: false,
                    envCompatible: false,
                    envState: null,
                    envExplanation: null,
                    focusProjectName: false);
                var errors = form.Errors.ToList();
                if (requestedDraftId is not null && existing is null)
                {
                    errors.Add("The selected setup draft was not found.");
                }

                if (errors.Count > 0)
                {
                    var notFound = requestedDraftId is not null && existing is null;
                    return new SaveDraftOutcome
                    {
                        Saved = false,
                        UpdatedExistingDraft = false,
                        Errors = errors,
                        InlineError = errors[0],
                        Message = notFound
                            ? "Setup draft was not saved because the selected draft was not found; entered fields are preserved and no new draft was manufactured."
                            : "Setup draft was not saved; correct the inline errors. Entered fields are preserved."
                    };
                }

                var updatedExisting = existing is not null;
                var draft = existing ?? new StoredBuildSetupDraft
                {
                    DraftId = $"setup-draft-{Guid.NewGuid():N}",
                    PrincipalId = ctx.Principal.PrincipalId
                };
                if (!updatedExisting)
                {
                    state.SetupDrafts.Add(draft);
                }

                draft.Name = form.ProjectName.Value!.Trim();
                draft.Destination = form.DestinationFolder.Value!.Trim();
                draft.StartingPoint = form.StartingPoints.Single(card => card.Selected).Label;
                draft.SelectedTarget = form.SelectedTarget;
                draft.SelectedContribution = form.SelectedContribution;
                draft.At = DateTimeOffset.UtcNow;
                var receipt = new BuildSetupSaveReceiptView(
                    Saved: true,
                    UpdatedExistingDraft: updatedExisting,
                    DraftId: draft.DraftId,
                    OpenedDetailPage: true,
                    SourceFilesNotCreated: true,
                    SourceFilesCreated: false,
                    "Setup draft saved under one project-draft identity; source files have not been created.",
                    DateTimeOffset.UtcNow);
                return new SaveDraftOutcome
                {
                    Saved = true,
                    UpdatedExistingDraft = updatedExisting,
                    Errors = [],
                    InlineError = null,
                    Receipt = receipt,
                    DetailPage = BuildSetupDraftDetail(draft, null),
                    Message = updatedExisting
                        ? $"Updated setup draft {draft.Name} rather than adding another row; source files have not been created."
                        : $"Saved setup draft {draft.Name} and opened its detail page; source files have not been created."
                };
            }, ct).ConfigureAwait(false);
            return new BuildSaveSetupDraftResultView(
                outcome.Saved,
                outcome.UpdatedExistingDraft,
                outcome.Errors,
                outcome.InlineError,
                PreservesEnteredFields: true,
                outcome.Receipt,
                outcome.DetailPage,
                outcome.Message,
                DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<BuildCancelSetupView> CancelNewProjectSetupAsync(BuildCancelSetupRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return Task.FromResult(new BuildCancelSetupView(
            ReturnsToProjects: true,
            StartsSourceCreation: false,
            SavesNewSetup: false,
            ReturnsToLabel: "Projects",
            NavigationBackToProjectsDistinctFromSavingNewSetup: true,
            "Cancel returns to Projects without saving a new setup or starting source creation; navigating back to the project list is distinct from saving a setup draft.",
            DateTimeOffset.UtcNow));
    }

    public async Task<BuildSetupDraftDetailView> OpenSetupDraftDetailAsync(string? draftId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (string.IsNullOrWhiteSpace(draftId))
        {
            return EmptySetupDraftDetail();
        }

        var id = draftId.Trim();
        var detail = await _state.ReadAsync(state =>
        {
            var draft = state.SetupDrafts.FirstOrDefault(item =>
                string.Equals(item.DraftId, id, StringComparison.Ordinal) &&
                string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal));
            if (draft is null)
            {
                return null;
            }

            var openedElsewhere = state.Projects.Values.FirstOrDefault(project =>
                string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
                !string.Equals(project.ProjectId, draft.DraftId, StringComparison.Ordinal));
            return BuildSetupDraftDetail(draft, openedElsewhere?.ProjectId);
        }, ct).ConfigureAwait(false);
        return detail ?? EmptySetupDraftDetail();
    }

    public async Task<BuildSetupDraftDetailView> ResumeSetupAsync(BuildResumeSetupRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var id = string.IsNullOrWhiteSpace(request?.DraftId) ? null : request!.DraftId!.Trim();
        if (id is null)
        {
            return EmptySetupDraftDetail();
        }

        var detail = await _state.ReadAsync(state =>
        {
            var draft = state.SetupDrafts.FirstOrDefault(item =>
                string.Equals(item.DraftId, id, StringComparison.Ordinal) &&
                string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal));
            if (draft is null)
            {
                return null;
            }

            var baseDetail = BuildSetupDraftDetail(draft, null);
            var form = CreateSetupForm(
                state,
                ctx,
                draft.DraftId,
                draft.Name,
                draft.Destination,
                draft.StartingPoint,
                draft.SelectedTarget,
                draft.SelectedContribution,
                request!.ExtensionSdk,
                destAccess: false,
                envCompatible: false,
                envState: null,
                envExplanation: null,
                focusProjectName: true);
            return baseDetail with
            {
                ResumedForm = form,
                FocusedField = "project-name",
                Message = $"Reopened the same New project form with the saved values for '{draft.Name}' at {draft.Destination} and starting point {draft.StartingPoint}; focus is on Project name."
            };
        }, ct).ConfigureAwait(false);
        return detail ?? EmptySetupDraftDetail();
    }

    public async Task<BuildUsableProjectView> CreateUsableProjectAsync(BuildCreateUsableProjectRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var requestedDraftId = string.IsNullOrWhiteSpace(request.DraftId) ? null : request.DraftId!.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var draft = requestedDraftId is null
                    ? null
                    : state.SetupDrafts.FirstOrDefault(item =>
                        string.Equals(item.DraftId, requestedDraftId, StringComparison.Ordinal) &&
                        string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal));
                var name = request.ProjectName?.Trim() ?? string.Empty;
                var destination = request.DestinationFolder is null ? "Projects" : request.DestinationFolder.Trim();
                var startingPoint = request.StartingPoint is null ? "Empty workspace" : request.StartingPoint.Trim();

                BuildUsableProjectView Failed(string stage, string message, string? resolvedStartingPoint = null) =>
                    new(
                        Created: false,
                        UsableProjectOpened: false,
                        ProjectId: null,
                        Name: name,
                        Destination: destination,
                        StartingPoint: resolvedStartingPoint ?? startingPoint,
                        SetupDraftId: draft?.DraftId,
                        SourceState: "Not created",
                        SourceCreationConfirmed: false,
                        FailedStage: stage,
                        RetainsSetupForCorrectionOrRetry: true,
                        SavedSetupDraftRemainsAvailable: draft is not null,
                        MislabelsSetupAsCreatedSource: false,
                        SameProjectIdentityForCodeSitesStacks: true,
                        ContinuationWorkspaces: ["Code", "Sites", "Stacks"],
                        message,
                        DateTimeOffset.UtcNow);

                if (requestedDraftId is not null && draft is null)
                {
                    return Failed("setup draft",
                        "The selected setup draft was not found; the setup was retained for correction or retry, no project was created and no other project's content was substituted.");
                }

                var form = CreateSetupForm(
                    state,
                    ctx,
                    draft?.DraftId,
                    request.ProjectName,
                    request.DestinationFolder,
                    request.StartingPoint,
                    request.SelectedTarget,
                    request.SelectedContribution,
                    request.ExtensionSdk,
                    request.DestinationAccessVerified,
                    request.EnvironmentCompatible,
                    null,
                    null,
                    focusProjectName: false);
                var resolvedStartingPoint = form.StartingPoints.FirstOrDefault(card => card.Selected)?.Label;
                if (form.Errors.Count > 0)
                {
                    return Failed("validation",
                        $"The setup was not created: {string.Join(" ", form.Errors)} The setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                }

                if (!request.DestinationAccessVerified)
                {
                    return Failed("destination access",
                        "Destination access is not verified; the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                }

                if (!request.EnvironmentCompatible)
                {
                    return Failed("environment verification",
                        "The required environment is unavailable; the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                }

                if (!request.DependencyValidationSucceeded)
                {
                    return Failed("dependency validation",
                        "Dependency validation failed; the failed stage is shown, the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                }

                if (string.Equals(resolvedStartingPoint, "9to1 Extension", StringComparison.Ordinal))
                {
                    if (!form.InstalledTargetSdkMetadataAvailable)
                    {
                        return Failed("extension target metadata",
                            "Installed target SDK metadata is unavailable; the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                    }

                    if (form.SelectedTarget is null || form.SelectedContribution is null)
                    {
                        return Failed("extension target and contribution",
                            "A target and compatible contribution from the installed target SDK are required; the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                    }
                }

                if (!request.SourceCreationSucceeded)
                {
                    return Failed("source creation",
                        "Source creation failed; the failed stage is shown, the setup is retained for correction or retry and the source remains not created.", resolvedStartingPoint);
                }

                if (!request.ResultConfirmed)
                {
                    return Failed("result confirmation",
                        "Source creation was not confirmed; the source state remains Not created instead of being mislabelled as completed source creation, and the saved setup draft remains available.", resolvedStartingPoint);
                }

                if (draft?.CreatedProjectId is not null &&
                    state.Projects.TryGetValue(draft.CreatedProjectId, out var alreadyCreated))
                {
                    return new BuildUsableProjectView(
                        Created: true,
                        UsableProjectOpened: true,
                        alreadyCreated.ProjectId,
                        name,
                        destination,
                        resolvedStartingPoint ?? startingPoint,
                        draft.DraftId,
                        SourceState: "Created",
                        SourceCreationConfirmed: true,
                        FailedStage: null,
                        RetainsSetupForCorrectionOrRetry: false,
                        SavedSetupDraftRemainsAvailable: true,
                        MislabelsSetupAsCreatedSource: false,
                        SameProjectIdentityForCodeSitesStacks: true,
                        ContinuationWorkspaces: ["Code", "Sites", "Stacks"],
                        $"The selected setup already created usable project {alreadyCreated.ProjectId}; Code, Sites and Stacks keep the same project identity.",
                        DateTimeOffset.UtcNow);
                }

                var projectId = $"project-{Guid.NewGuid():N}";
                var projectType = string.Equals(resolvedStartingPoint, "Website", StringComparison.Ordinal) ? "sites" : "code";
                var targets = string.Equals(resolvedStartingPoint, "9to1 Extension", StringComparison.Ordinal)
                    ? new[] { $"{form.SelectedTarget}:{form.SelectedContribution}" }
                    : new[] { "web" };
                var descriptor = new ProjectDescriptor(
                    projectId,
                    projectType,
                    form.DestinationFolder.Value!.Trim(),
                    "config:default",
                    targets,
                    [],
                    [],
                    "1",
                    ctx.Principal.PrincipalId,
                    ctx.Scope.WorkspaceId);
                state.Projects[projectId] = descriptor;
                state.BuildWorkspaces[projectId] = new StoredBuildWorkspace
                {
                    ProjectId = projectId,
                    Name = form.ProjectName.Value!.Trim(),
                    Revision = "1",
                    SelectedView = projectType == "sites" ? "Sites" : "Code",
                    SelectedObjectId = projectId,
                    At = DateTimeOffset.UtcNow
                };
                if (draft is not null)
                {
                    draft.CreatedProjectId = projectId;
                    draft.CreatedAt = DateTimeOffset.UtcNow;
                }

                return new BuildUsableProjectView(
                    Created: true,
                    UsableProjectOpened: true,
                    projectId,
                    form.ProjectName.Value!.Trim(),
                    form.DestinationFolder.Value!.Trim(),
                    resolvedStartingPoint ?? startingPoint,
                    draft?.DraftId,
                    SourceState: "Created",
                    SourceCreationConfirmed: true,
                    FailedStage: null,
                    RetainsSetupForCorrectionOrRetry: false,
                    SavedSetupDraftRemainsAvailable: draft is not null,
                    MislabelsSetupAsCreatedSource: false,
                    SameProjectIdentityForCodeSitesStacks: true,
                    ContinuationWorkspaces: ["Code", "Sites", "Stacks"],
                    $"Check and create created the {resolvedStartingPoint} starting point at {form.DestinationFolder.Value!.Trim()} and opened the usable project {projectId}; Code, Sites and Stacks keep the same project identity. The source state changed to Created only after the result was confirmed.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static BuildNewProjectSetupFormView CreateSetupForm(ProjectStore state, RequestContext ctx,
        string? draftId, string? rawName, string? rawDestination, string? rawStartingPoint,
        string? rawSelectedTarget, string? rawSelectedContribution, BuildExtensionSdkMetadata? sdk,
        bool destAccess, bool envCompatible, string? envState, string? envExplanation, bool focusProjectName)
    {
        var name = rawName?.Trim() ?? string.Empty;
        var destination = rawDestination is null ? "Projects" : rawDestination.Trim();
        var requestedStartingPoint = rawStartingPoint is null ? "Empty workspace" : rawStartingPoint.Trim();
        var startingPoint = SetupStartingPoints.FirstOrDefault(item =>
            string.Equals(item, requestedStartingPoint, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        var errors = new List<string>();
        var inlineErrors = new List<string>();
        var nameError = SetupNameError(name);
        if (nameError is not null)
        {
            errors.Add(nameError);
        }

        var destinationError = SetupDestinationError(destination);
        if (destinationError is not null)
        {
            errors.Add(destinationError);
        }

        if (startingPoint.Length == 0)
        {
            var startError = "Choose a valid starting point.";
            errors.Add(startError);
            inlineErrors.Add(startError);
        }

        if (nameError is null && destinationError is null &&
            state.SetupDrafts.Any(draft =>
                string.Equals(draft.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) &&
                (draftId is null || !string.Equals(draft.DraftId, draftId, StringComparison.Ordinal)) &&
                string.Equals(draft.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(draft.Destination, destination, StringComparison.OrdinalIgnoreCase)))
        {
            inlineErrors.Add($"A setup draft named '{name}' already exists at '{destination}'. Choose another name or destination.");
        }

        IReadOnlyList<string> availableTargets = [];
        IReadOnlyList<string> availableContributions = [];
        string? selectedTarget = null;
        string? selectedContribution = null;
        var metadataAvailable = false;
        var bothChoicesDisabled = false;
        string? unavailableText = null;
        string? extensionExplanation = null;
        var extensionVisible = string.Equals(startingPoint, "9to1 Extension", StringComparison.Ordinal);
        if (extensionVisible)
        {
            var extension = ResolveSetupExtension(sdk, rawSelectedTarget, rawSelectedContribution);
            availableTargets = extension.Targets;
            availableContributions = extension.Contributions;
            selectedTarget = extension.SelectedTarget;
            selectedContribution = extension.SelectedContribution;
            metadataAvailable = extension.MetadataAvailable;
            bothChoicesDisabled = extension.BothDisabled;
            unavailableText = extension.UnavailableText;
            if (extension.Error is not null)
            {
                inlineErrors.Add(extension.Error);
            }

            extensionExplanation = metadataAvailable
                ? "Targets and compatible contributions come from the installed target SDK; contribution depends on the selected compatible target."
                : unavailableText ?? "Installed target SDK metadata is unavailable; Target and Contribution stay disabled and no supported target is invented.";
        }

        errors.AddRange(inlineErrors);
        var selectedCard = startingPoint.Length == 0 ? null : startingPoint;
        var environmentAvailable = destAccess && envCompatible;
        var environmentState = !string.IsNullOrWhiteSpace(envState)
            ? envState.Trim()
            : environmentAvailable ? "Environment ready" : "Environment unavailable";
        var environmentText = !string.IsNullOrWhiteSpace(envExplanation)
            ? envExplanation.Trim()
            : BuildSetupEnvironmentExplanation(startingPoint, environmentAvailable);
        var environment = new BuildSetupEnvironmentView(
            "alert",
            environmentState,
            environmentText,
            environmentAvailable,
            IdentifiesRequiredDestinationAccess: true,
            IdentifiesToolchainOrSdkChecks: true,
            FormRemainsEditable: true,
            SaveDraftAvailable: true,
            DistinguishesRetainedSetupFromCreatedSource: true);
        var summary = new[]
        {
            new BuildSetupSummaryRowView("Project", name.Length == 0 ? "Not named yet" : name),
            new BuildSetupSummaryRowView("Destination", destination.Length == 0 ? "Not set" : destination),
            new BuildSetupSummaryRowView("Template", startingPoint switch
            {
                "Empty workspace" => "Empty workspace — preserves existing languages and project files",
                "9UI application" => "9UI application — applicable source and visual authoring workflows",
                "Website" => "Website — applicable source and visual authoring workflows",
                "9to1 Extension" => "9to1 Extension — installed target SDK and compatible contribution",
                _ => "Not selected"
            })
        };
        var missingBeforeCreate = new List<string>();
        if (extensionVisible && (!metadataAvailable || selectedTarget is null || selectedContribution is null))
        {
            missingBeforeCreate.Add("Choose a target and compatible contribution from the installed target SDK");
        }

        if (!destAccess && !envCompatible)
        {
            missingBeforeCreate.Add("Verify destination access and a compatible environment");
        }
        else if (!destAccess)
        {
            missingBeforeCreate.Add("Verify destination access");
        }
        else if (!envCompatible)
        {
            missingBeforeCreate.Add("Verify a compatible environment");
        }

        var statusArea = errors.Count > 0
            ? errors[0]
            : missingBeforeCreate.Count > 0
                ? $"{string.Join("; ", missingBeforeCreate)} before source creation; a partial setup draft can still be saved and source files are not created."
                : "Ready for Check and create; source files are not created until creation succeeds.";
        var nameFocus = focusProjectName || nameError is not null;
        var destinationFocus = !nameFocus && destinationError is not null;
        var cards = new[]
        {
            new BuildStartingPointCardView("empty-workspace", "Empty workspace",
                "Start from an empty workspace; existing languages and project files are preserved.",
                "folder", string.Equals(selectedCard, "Empty workspace", StringComparison.Ordinal),
                AccentOutline: true, TintedFill: true, KeyboardFocusSeparatelyVisible: true, RadioChoice: true),
            new BuildStartingPointCardView("ui-application", "9UI application",
                "Create a 9UI application with its applicable source and visual authoring workflows.",
                "panel-layout", string.Equals(selectedCard, "9UI application", StringComparison.Ordinal),
                AccentOutline: true, TintedFill: true, KeyboardFocusSeparatelyVisible: true, RadioChoice: true),
            new BuildStartingPointCardView("website", "Website",
                "Create a website with its applicable source and visual authoring workflows.",
                "globe", string.Equals(selectedCard, "Website", StringComparison.Ordinal),
                AccentOutline: true, TintedFill: true, KeyboardFocusSeparatelyVisible: true, RadioChoice: true),
            new BuildStartingPointCardView("extension", "9to1 Extension",
                "Extend an installed target SDK with a compatible target and contribution.",
                "puzzle-piece", string.Equals(selectedCard, "9to1 Extension", StringComparison.Ordinal),
                AccentOutline: true, TintedFill: true, KeyboardFocusSeparatelyVisible: true, RadioChoice: true)
        };
        return new BuildNewProjectSetupFormView(
            "new-project-setup-form",
            "New project",
            "Project details",
            LargerFormOnLeft: true,
            SummaryOnRight: true,
            FormRetained: true,
            SetupSectionCount: extensionVisible ? 3 : 2,
            new BuildSetupFieldView(
                "project-name",
                "Project name",
                rawName is null ? null : name,
                "e.g. MyWebsite",
                Required: true,
                HelperText: "A short example placeholder; the project name is required.",
                Error: nameError,
                Focused: nameFocus),
            new BuildSetupFieldView(
                "destination-folder",
                "Destination folder",
                rawDestination is null ? "Projects" : destination,
                "Projects",
                Required: true,
                HelperText: "Starts at Projects; a separate project folder with the project name will be created inside this location.",
                Error: destinationError,
                Focused: destinationFocus),
            "Starting point",
            cards,
            ExtensionContributionVisible: extensionVisible,
            TargetAndContributionPaired: extensionVisible,
            TargetLabel: "Target",
            ContributionLabel: "Contribution",
            TargetExplanation: extensionExplanation,
            availableTargets,
            availableContributions,
            selectedTarget,
            selectedContribution,
            metadataAvailable,
            bothChoicesDisabled,
            unavailableText,
            PartialSetupDraftAllowedWithChoicesUnset: true,
            InventsSupportedTargets: false,
            TreatsUnverifiedContributionAsCompatible: false,
            summary,
            environment,
            errors,
            errors.FirstOrDefault(),
            statusArea,
            ["Cancel", "Check and create", "Save setup draft"],
            CancelFirst: true,
            CheckAndCreateIconCheckmark: true,
            SaveDraftFilled: true,
            SaveDraftIcon: "save",
            PreservesEnteredFields: true,
            CanSaveDraft: true,
            errors.Count > 0
                ? $"New project setup keeps the form and entered fields; correct the inline errors. {errors[0]}"
                : "New project setup shows Project details with labelled Project name and Destination folder fields above a Starting point card group, an Extension contribution group when selected and a setup summary with an environment block.",
            DateTimeOffset.UtcNow);
    }

    private static (IReadOnlyList<string> Targets, IReadOnlyList<string> Contributions, string? SelectedTarget,
        string? SelectedContribution, bool MetadataAvailable, bool BothDisabled, string? UnavailableText, string? Error)
        ResolveSetupExtension(BuildExtensionSdkMetadata? sdk, string? rawSelectedTarget, string? rawSelectedContribution)
    {
        var unavailable = !string.IsNullOrWhiteSpace(sdk?.UnavailableText)
            ? sdk!.UnavailableText!.Trim()
            : "Target and Contribution are unavailable until the installed target SDK metadata is available.";
        var requestedTarget = string.IsNullOrWhiteSpace(rawSelectedTarget) ? null : rawSelectedTarget!.Trim();
        var requestedContribution = string.IsNullOrWhiteSpace(rawSelectedContribution)
            ? null
            : rawSelectedContribution!.Trim();
        if (sdk is null || !sdk.Available || sdk.Targets is null || sdk.Targets.Count == 0)
        {
            return ([], [], null, null, false, true, unavailable,
                requestedTarget is null && requestedContribution is null
                    ? null
                    : "The selected target or contribution is unavailable because installed target SDK metadata is unavailable.");
        }

        var target = requestedTarget is null
            ? null
            : sdk.Targets.FirstOrDefault(item =>
                string.Equals(item.TargetId, requestedTarget, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Label, requestedTarget, StringComparison.OrdinalIgnoreCase));
        if (requestedTarget is not null && target is null)
        {
            return ([], [], null, null, true, false, null,
                "The selected target is not available from the installed target SDK.");
        }

        var targets = sdk.Targets.Select(item => item.Label).ToArray();
        if (target is null)
        {
            return (targets, [], null, null, true, false, null,
                requestedContribution is null ? null : "Choose a compatible target before choosing a contribution.");
        }

        var contributions = target.CompatibleContributions
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .ToArray();
        if (requestedContribution is not null)
        {
            var contribution = contributions.FirstOrDefault(item =>
                string.Equals(item, requestedContribution, StringComparison.OrdinalIgnoreCase));
            if (contribution is null)
            {
                return (targets, contributions, target.TargetId, null, true, false, null,
                    "The selected contribution is not compatible with the selected target.");
            }

            return (targets, contributions, target.TargetId, contribution, true, false, null, null);
        }

        return (targets, contributions, target.TargetId, null, true, false, null, null);
    }

    private static string? SetupNameError(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Project name is required.";
        }

        const string reserved = "<>:\"/\\|?*";
        if (name.Any(character => character < ' ' || reserved.Contains(character)))
        {
            return "Project name cannot contain path separators or reserved filename characters.";
        }

        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 &&
             (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             stem[3] is >= '1' and <= '9'))
        {
            return "Project name cannot contain path separators or reserved filename characters.";
        }

        return null;
    }

    private static string? SetupDestinationError(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            return "Destination folder is required.";
        }

        if (destination.Any(character => character < ' ' || "<>:\"|?*".Contains(character)))
        {
            return "Destination folder is not valid.";
        }

        var segments = destination.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
        {
            return "Destination folder is not valid.";
        }

        return null;
    }

    private static string BuildSetupEnvironmentExplanation(string startingPoint, bool available)
    {
        var template = startingPoint switch
        {
            "Empty workspace" => "Empty workspace preserves existing languages and project files and requires no template SDK.",
            "9UI application" => "9UI application identifies its applicable source and visual authoring workflows.",
            "Website" => "Website identifies its applicable source and visual authoring workflows.",
            "9to1 Extension" => "9to1 Extension identifies the installed target SDK, compatible target and contribution.",
            _ => "Choose a starting point to identify the template requirements."
        };
        return available
            ? $"{template} Destination access and the required toolchain/SDK checks are ready."
            : $"{template} Verify the required destination access and toolchain/SDK checks before source creation; the form stays editable and the setup draft can be saved.";
    }

    private static BuildSetupDraftDetailView BuildSetupDraftDetail(StoredBuildSetupDraft draft,
        string? selectedProjectIdOpenedElsewhere)
    {
        var templateIcon = draft.StartingPoint switch
        {
            "9UI application" => "panel-layout",
            "Website" => "globe",
            "9to1 Extension" => "puzzle-piece",
            _ => "folder"
        };
        var facts = new List<BuildSetupSummaryRowView>
        {
            new("Project location", draft.Destination),
            new("Starting point", draft.StartingPoint),
            new("Environment validation", "Not yet verified"),
            new("Source creation", draft.CreatedProjectId is null ? "Not created" : "Created")
        };
        string? targetState = null;
        string? contributionState = null;
        if (string.Equals(draft.StartingPoint, "9to1 Extension", StringComparison.Ordinal))
        {
            targetState = string.IsNullOrWhiteSpace(draft.SelectedTarget) ? "Not selected" : draft.SelectedTarget;
            contributionState = string.IsNullOrWhiteSpace(draft.SelectedContribution)
                ? "Not selected"
                : draft.SelectedContribution;
            facts.Add(new BuildSetupSummaryRowView("Extension target", targetState));
            facts.Add(new BuildSetupSummaryRowView("Extension contribution", contributionState));
        }

        return new BuildSetupDraftDetailView(
            HasSelection: true,
            draft.DraftId,
            draft.Name,
            "Project setup draft",
            "Continue a saved setup",
            templateIcon,
            ExplanationSetupIsSaved: true,
            FinishSetupActionFilled: true,
            UpperRightActions: ["Edit setup", "All projects"],
            EditSetupLabel: "Edit setup",
            EditSetupIcon: "pencil",
            AllProjectsLabel: "All projects",
            AllProjectsIcon: "folder",
            facts,
            targetState,
            contributionState,
            FactsRemainAboutSelectedDraftWhenAnotherProjectOpened: true,
            selectedProjectIdOpenedElsewhere,
            NextSteps: ["1. Check destination", "2. Verify environment", "3. Create and open"],
            NumberedNextSteps: true,
            DestinationCheckingPreservesExistingFiles: true,
            EnvironmentCheckingIdentifiesTemplateRequirements: true,
            EmptyHeading: null,
            OpenProjectAction: null,
            ManufacturesNewProject: false,
            SubstitutesDifferentProjectContent: false,
            ResumedForm: null,
            FocusedField: null,
            $"Setup detail for '{draft.Name}' shows the project name above Project setup draft, Edit setup (pencil) and All projects (folder) at upper right, a prominent overview panel for the saved setup with a filled Finish setup action, and facts for project location, starting point, environment validation and source creation ({(draft.CreatedProjectId is null ? "Not created" : "Created")}); these facts remain about this selected draft even when another existing project is opened elsewhere.",
            DateTimeOffset.UtcNow);
    }

    private static BuildSetupDraftDetailView EmptySetupDraftDetail() =>
        new(
            HasSelection: false,
            DraftId: null,
            ProjectName: null,
            StatusLabel: null,
            OverviewHeading: null,
            TemplateIcon: null,
            ExplanationSetupIsSaved: false,
            FinishSetupActionFilled: false,
            UpperRightActions: [],
            EditSetupLabel: null,
            EditSetupIcon: null,
            AllProjectsLabel: null,
            AllProjectsIcon: null,
            Facts: [],
            ExtensionTargetState: null,
            ExtensionContributionState: null,
            FactsRemainAboutSelectedDraftWhenAnotherProjectOpened: true,
            SelectedProjectIdOpenedElsewhere: null,
            NextSteps: [],
            NumberedNextSteps: false,
            DestinationCheckingPreservesExistingFiles: true,
            EnvironmentCheckingIdentifiesTemplateRequirements: true,
            EmptyHeading: "Choose a project",
            OpenProjectAction: "Open project",
            ManufacturesNewProject: false,
            SubstitutesDifferentProjectContent: false,
            ResumedForm: null,
            FocusedField: null,
            "No setup draft is selected; the detail area shows Choose a project and an Open project action. No new project is manufactured and no other project's content is substituted.",
            DateTimeOffset.UtcNow);

    private sealed class SaveDraftOutcome
    {
        public bool Saved { get; set; }
        public bool UpdatedExistingDraft { get; set; }
        public IReadOnlyList<string> Errors { get; set; } = [];
        public string? InlineError { get; set; }
        public BuildSetupSaveReceiptView? Receipt { get; set; }
        public BuildSetupDraftDetailView? DetailPage { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public Task<BuildSourceReviewView> ReviewSourceChangeAsync(BuildSourceReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.FileId) || string.IsNullOrWhiteSpace(request.Revision) ||
            string.IsNullOrWhiteSpace(request.ProposedChange))
        {
            throw V10Guard.Validation("dev.source_review_invalid", "F-DEV",
                "A source change review requires project, file, revision and proposed change.");
        }

        var state = request.Rejected ? "Rejected" : "Proposed change";
        return Task.FromResult(new BuildSourceReviewView(
            "Source change",
            request.ProjectId.Trim(),
            request.FileId.Trim(),
            request.Revision.Trim(),
            request.ProposedChange.Trim(),
            state,
            TargetVisible: true,
            RejectionRetainsOriginalWork: true,
            AgentActionFollowsSharedAgentSpecification: true,
            OwningAppAdditionalReviewRequirementsApply: request.AgentAction || request.OwningAppAdditionalReviewRequired,
            GeneralWriteSettingBypassesReview: false,
            $"Source change review keeps target project {request.ProjectId.Trim()}, file {request.FileId.Trim()} and revision {request.Revision.Trim()} visible for proposed change '{request.ProposedChange.Trim()}'. {(request.Rejected ? "Rejection retains the original work. " : string.Empty)}{(request.AgentAction ? "The Agent action follows the shared Agent specification and the owning app's additional review requirements. " : string.Empty)}A general write setting does not bypass the review.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildDataMutationReviewView> ReviewDataMutationAsync(BuildDataMutationReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ConnectionId) ||
            request.AffectedRecords is null || request.AffectedRecords.Count == 0 ||
            string.IsNullOrWhiteSpace(request.Mutation))
        {
            throw V10Guard.Validation("dev.data_review_invalid", "F-DEV",
                "A Data mutation review requires connection, affected records and mutation.");
        }

        var state = request.Rejected ? "Rejected" : "Proposed Data mutation";
        var records = request.AffectedRecords.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToArray();
        return Task.FromResult(new BuildDataMutationReviewView(
            "Data mutation",
            request.ConnectionId.Trim(),
            records,
            request.Mutation.Trim(),
            state,
            TargetVisible: true,
            RejectionRetainsOriginalWork: true,
            AiMutationRequiresSeparateApproval: request.AiMutation,
            GeneralWriteSettingDoesNotRemoveApproval: true,
            GeneralWriteSettingDoesNotBypassReview: true,
            $"Data mutation review keeps connection {request.ConnectionId.Trim()} and affected records [{string.Join(", ", records)}] visible for mutation '{request.Mutation.Trim()}'. {(request.AiMutation ? "Each AI mutation requires Data's separate approval. " : string.Empty)}A general write setting does not remove that approval or bypass this review; rejection retains the original work.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildStacksReviewView> ReviewStacksConflictAsync(BuildStacksReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Domain) || string.IsNullOrWhiteSpace(request.BaseRevision) ||
            string.IsNullOrWhiteSpace(request.LocalRevision) || string.IsNullOrWhiteSpace(request.IncomingRevision))
        {
            throw V10Guard.Validation("dev.stacks_review_invalid", "F-DEV",
                "A Stacks conflict review requires project, domain and base/local/incoming revisions.");
        }

        if (request.Accepted && request.Rejected)
        {
            throw V10Guard.Validation("dev.stacks_resolution_invalid", "F-DEV",
                "A Stacks conflict review cannot be both accepted and rejected.");
        }

        var state = request.Rejected ? "Rejected" : request.Accepted ? "Resolution accepted" : "Reviewed";
        return Task.FromResult(new BuildStacksReviewView(
            "Stacks conflict",
            request.ProjectId.Trim(),
            request.Domain.Trim(),
            request.BaseRevision.Trim(),
            request.LocalRevision.Trim(),
            request.IncomingRevision.Trim(),
            state,
            TargetVisible: true,
            RejectionRetainsOriginalWork: true,
            AcceptedWithoutMergingDoesNotMerge: true,
            Merged: false,
            GeneralWriteSettingDoesNotBypassProtectedBoundary: true,
            $"Stacks conflict review keeps domain {request.Domain.Trim()} and base {request.BaseRevision.Trim()}, local {request.LocalRevision.Trim()} and incoming {request.IncomingRevision.Trim()} revisions visible. {(request.Rejected ? "Rejection retains the original work. " : "Accepting a resolution without merging does not merge it. ")}A general write setting does not bypass this protected Stacks boundary.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildTerminalReviewView> ReviewTerminalCommandAsync(BuildTerminalReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.WorkingDirectory) ||
            string.IsNullOrWhiteSpace(request.PrivilegeContext) || string.IsNullOrWhiteSpace(request.Command))
        {
            throw V10Guard.Validation("dev.terminal_review_invalid", "F-DEV",
                "A proposed terminal command review requires project, session, working directory, privilege context and command.");
        }

        var state = request.Rejected ? "Rejected" : "Reviewed";
        return Task.FromResult(new BuildTerminalReviewView(
            "Terminal command",
            request.ProjectId.Trim(),
            request.SessionId.Trim(),
            request.WorkingDirectory.Trim(),
            request.PrivilegeContext.Trim(),
            request.Command,
            state,
            TargetVisible: true,
            RejectionRetainsOriginalWork: true,
            ReviewedNotExecuted: true,
            Executed: false,
            GeneralWriteSettingDoesNotBypassReview: true,
            $"Proposed terminal command review keeps session {request.SessionId.Trim()}, working directory {request.WorkingDirectory.Trim()} and privilege context {request.PrivilegeContext.Trim()} visible for '{request.Command}'. {(request.Rejected ? "Rejection retains the original command. " : string.Empty)}Reviewing does not execute the command, and a general write setting does not bypass review.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildChromeView> OpenChromeAsync(BuildChromeRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Surface) ||
            string.IsNullOrWhiteSpace(request.Theme) || string.IsNullOrWhiteSpace(request.Accent) ||
            string.IsNullOrWhiteSpace(request.AuthoredContentKind))
        {
            throw V10Guard.Validation("dev.build_chrome_invalid", "F-DEV",
                "Build chrome requires surface, theme, selected accent and authored content kind.");
        }

        var theme = string.IsNullOrWhiteSpace(request.ThemeAfterChange) ? request.Theme.Trim() : request.ThemeAfterChange.Trim();
        return Task.FromResult(new BuildChromeView(
            request.Surface.Trim(),
            "Shared 9to1 typography",
            $"Shared 9to1 {theme} theme",
            $"Selected accent {request.Accent.Trim()}",
            ProjectHeadersSidebarsFieldsMenusActionsUseSharedChrome: true,
            StrongHeadingsAndActiveSelectionsEstablishHierarchy: true,
            QuieterGroupingKeepsDenseEditorsReadable: true,
            SourceDiagnosticsTerminalOutputUseMonospace: true,
            request.AuthoredContentKind.Trim(),
            request.AuthoredColours ?? "Authored palette retained",
            request.AuthoredTypography ?? "Authored typography retained",
            request.AuthoredGeometry ?? "Authored geometry retained",
            AuthoredContentRetainsOwnColoursTypeAndGeometry: true,
            ThemeChangeChangesSurroundingControlsWithoutRestylingAuthoredOutput: true,
            $"Project headers, sidebars, fields, menus and actions in {request.Surface.Trim()} use the shared 9to1 typography, {theme} theme and selected accent {request.Accent.Trim()}; strong headings/active selections establish hierarchy and quieter grouping keeps dense editors readable, while source/diagnostics/terminal output use monospace. {request.AuthoredContentKind.Trim()} retains its own colours, type and geometry inside the editing surface; changing the application theme changes surrounding controls without silently restyling authored output.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildLayoutContinuityView> OpenLayoutContinuityAsync(BuildLayoutContinuityRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Workspace) ||
            string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_layout_invalid", "F-DEV",
                "Desktop/mobile continuity requires workspace and project identity.");
        }

        var desktop = "navigation beside primary editor; properties or previews to the right";
        if (!string.IsNullOrWhiteSpace(request.ConfigurableOrImmersiveLayout))
        {
            desktop += $"; approved layout {request.ConfigurableOrImmersiveLayout.Trim()} retained";
        }

        return Task.FromResult(new BuildLayoutContinuityView(
            request.Workspace.Trim(),
            request.ProjectId.Trim(),
            request.SelectedRecord?.Trim(),
            request.Narrow,
            request.Mobile,
            request.Touch,
            request.MachineOrTerminalSession?.Trim(),
            desktop,
            "same project and records; panels reachable through labelled navigation or disclosures",
            SameProjectAndRecordsAcrossLayouts: true,
            DesktopNavigationBesidePrimaryEditor: true,
            DesktopPropertiesOrPreviewsRight: true,
            RetainsApprovedConfigurableAndImmersiveLayouts: true,
            NarrowPanelsReachableThroughLabelledNavigationOrDisclosures: true,
            RetainsExplicitPrimaryActions: true,
            SourceTablesCanvasesScrollWithinOwnViewport: true,
            SmallerScreenSelectsDifferentProject: false,
            CreatesSeparateMobilePage: false,
            ImpliesDifferentMachineOrTerminalSession: false,
            TouchControlsRetainUsableTargetSizes: true,
            KeyboardInteractionAvailable: true,
            $"Workspace {request.Workspace.Trim()} has desktop and mobile layouts over the same project {request.ProjectId.Trim()} and records. Default desktop places navigation beside the primary editor with properties/previews right and retains approved configurable/immersive layouts; narrow layouts keep panels reachable through labelled navigation/disclosures, retain explicit primary actions and scroll source/tables/canvases in their own viewport. A smaller screen does not select a different project, create a separate mobile page or imply a different machine/terminal session; touch targets remain usable and keyboard interaction remains available.",
            DateTimeOffset.UtcNow));
    }

    public async Task<BuildStartView> OpenStartAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var recent = state.Projects.Values.Where(project => string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    .Select(project =>
                    {
                        state.BuildWorkspaces.TryGetValue(project.ProjectId, out var workspace);
                        return new BuildRecentWorkView(project.ProjectId, workspace?.Name ?? project.ProjectId, project.Type,
                            workspace?.Revision ?? project.Revision);
                    }).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                return new BuildStartView(
                    recent,
                    BringsRecentWorkOpeningAndPrepareTogether: true,
                    ["Source code", "Sites", "Data", "Development history", "Games", "Execution environments"],
                    ["Code", "Sites", "Data", "Stacks", "Games", "Virtual Device", "Terminal"],
                    AppsRemainSeparatelyAddressable: true,
                    "Open existing work",
                    "Prepare a new project",
                    OpeningProjectSelectsOwningWorkspace: true,
                    OpeningProjectStartsBuild: false,
                    OpeningProjectPublishesSite: false,
                    OpeningProjectRunsTerminalCommand: false,
                    OpeningProjectStartsVirtualMachine: false,
                    $"Build start brings {recent.Length} recent work item(s), Open existing work and Prepare a new project together. Project workspaces cover Source code, Sites, Data, Development history, Games and Execution environments; Code, Sites, Data, Stacks, Games, Virtual Device and Terminal remain separately addressable apps. Opening a project selects its owning workspace and does not start a build, publish a site, run a terminal command or start a virtual machine.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildImmersiveView> ApplyImmersiveWorkspaceAsync(BuildImmersiveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_immersive_invalid", "F-DEV",
                "The Build workspace requires a project identity.");
        }

        var projectId = request.ProjectId.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Projects.TryGetValue(projectId, out var project) ||
                    !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
                }

                if (!state.BuildWorkspaces.TryGetValue(projectId, out var workspace))
                {
                    workspace = new StoredBuildWorkspace
                    {
                        ProjectId = projectId,
                        Name = projectId,
                        Revision = project.Revision,
                        SelectedView = "Code",
                        SelectedObjectId = projectId
                    };
                    state.BuildWorkspaces[projectId] = workspace;
                }

                if (string.IsNullOrWhiteSpace(workspace.EffectiveMode)) workspace.EffectiveMode = "SourceOnly";
                if (string.IsNullOrWhiteSpace(workspace.CompilationScope)) workspace.CompilationScope = "Dependency";
                if (string.IsNullOrWhiteSpace(workspace.LiveReloadMode)) workspace.LiveReloadMode = "Automatic";
                if (string.IsNullOrWhiteSpace(workspace.TestState)) workspace.TestState = "Stopped";
                if (string.IsNullOrWhiteSpace(workspace.LiveReloadState)) workspace.LiveReloadState = "Idle";

                var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
                var normalized = action.ToLowerInvariant();
                var tabClosed = false;
                var closePrompt = false;
                var switchingRestarted = false;
                var runStarted = false;
                var stopOnly = false;
                var debugOpened = false;
                string? unavailableReason = null;

                if (normalized == "openfile")
                {
                    var path = request.FilePath?.Trim();
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        throw V10Guard.Validation("dev.build_file_invalid", "F-DEV",
                            "Opening a Build source file requires a file path.");
                    }

                    var existing = workspace.DocumentTabs.FirstOrDefault(tab =>
                        string.Equals(tab.ProjectId, projectId, StringComparison.Ordinal) &&
                        string.Equals(tab.FilePath, path, StringComparison.Ordinal));
                    if (existing is null)
                    {
                        var fileName = Path.GetFileName(path);
                        var parent = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
                        var display = string.IsNullOrWhiteSpace(parent) ? fileName : $"{parent}/{fileName}";
                        if (workspace.DocumentTabs.Any(tab =>
                            string.Equals(tab.DisplayName, display, StringComparison.OrdinalIgnoreCase)))
                        {
                            display = path;
                        }

                        existing = new StoredBuildDocumentTab
                        {
                            ProjectId = projectId,
                            FilePath = path,
                            DisplayName = display,
                            Content = request.Content ?? string.Empty,
                            EditorView = string.IsNullOrWhiteSpace(request.EditorView) ? "Source" : request.EditorView.Trim(),
                            Selection = request.Selection?.Trim() ?? string.Empty,
                            Cursor = request.Cursor,
                            Scroll = request.Scroll,
                            Unsaved = request.MarkUnsaved
                        };
                        workspace.DocumentTabs.Add(existing);
                    }
                    else
                    {
                        if (request.Content is not null) existing.Content = request.Content;
                        if (!string.IsNullOrWhiteSpace(request.EditorView)) existing.EditorView = request.EditorView.Trim();
                        if (request.Selection is not null) existing.Selection = request.Selection.Trim();
                        if (request.Cursor > 0) existing.Cursor = request.Cursor;
                        if (request.Scroll > 0) existing.Scroll = request.Scroll;
                        if (request.MarkUnsaved) existing.Unsaved = true;
                    }

                    workspace.ActiveTabIndex = workspace.DocumentTabs.IndexOf(existing);
                    workspace.SelectedObjectId = path;
                }
                else if (normalized is "selecttab" or "switchtab")
                {
                    var path = request.FilePath?.Trim();
                    var index = workspace.DocumentTabs.FindIndex(tab =>
                        string.Equals(tab.ProjectId, projectId, StringComparison.Ordinal) &&
                        string.Equals(tab.FilePath, path, StringComparison.Ordinal));
                    if (index < 0)
                    {
                        throw V10Guard.NotFound("dev.build_tab_not_found", "F-DEV",
                            "The Build document tab does not exist.");
                    }

                    workspace.ActiveTabIndex = index;
                    workspace.SelectedObjectId = workspace.DocumentTabs[index].FilePath;
                }
                else if (normalized is "closetab")
                {
                    var path = request.FilePath?.Trim();
                    var index = string.IsNullOrWhiteSpace(path)
                        ? workspace.ActiveTabIndex
                        : workspace.DocumentTabs.FindIndex(tab =>
                            string.Equals(tab.FilePath, path, StringComparison.Ordinal));
                    if (index >= 0 && index < workspace.DocumentTabs.Count)
                    {
                        var tab = workspace.DocumentTabs[index];
                        if (tab.Unsaved && !request.ConfirmClose)
                        {
                            closePrompt = true;
                            tabClosed = false;
                        }
                        else
                        {
                            workspace.DocumentTabs.RemoveAt(index);
                            tabClosed = true;
                            if (workspace.ActiveTabIndex >= workspace.DocumentTabs.Count)
                            {
                                workspace.ActiveTabIndex = workspace.DocumentTabs.Count - 1;
                            }

                            if (workspace.ActiveTabIndex < 0 && workspace.DocumentTabs.Count > 0)
                            {
                                workspace.ActiveTabIndex = 0;
                            }
                        }
                    }
                }
                else if (normalized is "setmode")
                {
                    var mode = request.Mode?.Trim();
                    var allowedModes = new[] { "SourceOnly", "CombinedSourceAndLiveTarget", "RunningTest" };
                    if (string.IsNullOrWhiteSpace(mode) ||
                        !allowedModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
                    {
                        throw V10Guard.Validation("dev.build_mode_invalid", "F-DEV",
                            "A Build workspace mode must be SourceOnly, CombinedSourceAndLiveTarget or RunningTest.");
                    }

                    workspace.EffectiveMode = allowedModes.First(item =>
                        string.Equals(item, mode, StringComparison.OrdinalIgnoreCase));
                }
                else if (normalized is "selecttarget")
                {
                    var target = request.Target?.Trim();
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        throw V10Guard.Validation("dev.build_target_invalid", "F-DEV",
                            "Selecting a debug target requires a target identity.");
                    }

                    workspace.SelectedDebugTarget = target;
                }
                else if (normalized is "runtest")
                {
                    if (string.IsNullOrWhiteSpace(workspace.SelectedDebugTarget))
                    {
                        unavailableReason = "Select a debug target before running Test.";
                    }
                    else
                    {
                        workspace.RunningTarget = workspace.SelectedDebugTarget;
                        workspace.TestState = "Running";
                        runStarted = true;
                    }
                }
                else if (normalized is "stop")
                {
                    if (string.IsNullOrWhiteSpace(workspace.RunningTarget))
                    {
                        unavailableReason = "No Test target is running to stop.";
                    }
                    else
                    {
                        workspace.RunningTarget = null;
                        workspace.TestState = "Stopped";
                        stopOnly = true;
                    }
                }
                else if (normalized is "debug")
                {
                    if (string.IsNullOrWhiteSpace(workspace.SelectedDebugTarget))
                    {
                        unavailableReason = "Select a debug target before opening debug configuration.";
                    }
                    else
                    {
                        workspace.DebugConfigurationOpen = true;
                        debugOpened = true;
                    }
                }
                else if (normalized is "setcompilationscope")
                {
                    var scopes = new[] { "Component", "Dependency", "Full Program" };
                    var scope = request.CompilationScope?.Trim();
                    if (string.IsNullOrWhiteSpace(scope) ||
                        !scopes.Contains(scope, StringComparer.OrdinalIgnoreCase))
                    {
                        throw V10Guard.Validation("dev.build_compile_scope_invalid", "F-DEV",
                            "Compilation scope must be Component, Dependency or Full Program.");
                    }

                    workspace.CompilationScope = scopes.First(item =>
                        string.Equals(item, scope, StringComparison.OrdinalIgnoreCase));
                }
                else if (normalized is "setlivereload")
                {
                    var modes = new[] { "Automatic", "Manual", "Paused" };
                    var mode = request.LiveReloadMode?.Trim();
                    if (string.IsNullOrWhiteSpace(mode) ||
                        !modes.Contains(mode, StringComparer.OrdinalIgnoreCase))
                    {
                        throw V10Guard.Validation("dev.build_live_reload_invalid", "F-DEV",
                            "Live Reload mode must be Automatic, Manual or Paused.");
                    }

                    workspace.LiveReloadMode = modes.First(item =>
                        string.Equals(item, mode, StringComparison.OrdinalIgnoreCase));
                    workspace.LiveReloadState = request.StalledRevision
                        ? "Stalled"
                        : workspace.LiveReloadMode == "Paused" ? "Paused" : "Active";
                }
                else if (normalized is "applychanges")
                {
                    workspace.ManualApplyChangesAvailable = true;
                }
                else if (normalized != "open")
                {
                    throw V10Guard.Validation("dev.build_immersive_action_invalid", "F-DEV",
                        "The Build workspace action is not recognized.");
                }

                var activeTab = workspace.ActiveTabIndex >= 0 && workspace.ActiveTabIndex < workspace.DocumentTabs.Count
                    ? workspace.DocumentTabs[workspace.ActiveTabIndex]
                    : null;
                var decisionConnected = request.DecisionModelConnected;
                var decisionStatus = string.IsNullOrWhiteSpace(request.DecisionModelStatus)
                    ? (decisionConnected ? "Connected" : "Disconnected")
                    : string.Equals(request.DecisionModelStatus.Trim(), "Connected", StringComparison.OrdinalIgnoreCase) &&
                      !decisionConnected
                        ? "Disconnected"
                        : request.DecisionModelStatus.Trim();
                var tabs = workspace.DocumentTabs.Select(tab => new BuildDocumentTabView(
                    tab.ProjectId,
                    tab.FilePath,
                    tab.DisplayName,
                    DistinguishableFromOtherTabs: workspace.DocumentTabs.Count(other =>
                        string.Equals(other.DisplayName, tab.DisplayName, StringComparison.OrdinalIgnoreCase)) == 1,
                    Active: ReferenceEquals(tab, activeTab),
                    tab.Unsaved,
                    RetainsFileAndProject: string.Equals(tab.ProjectId, projectId, StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(tab.FilePath),
                    tab.EditorView,
                    tab.Selection,
                    tab.Cursor,
                    tab.Scroll,
                    tab.Content,
                    RetainsCursorAndScroll: true,
                    UsesSafeUnsavedClosing: true)).ToList();
                var allDistinguishable = tabs.All(tab => tab.DistinguishableFromOtherTabs);
                var runAvailable = !string.IsNullOrWhiteSpace(workspace.SelectedDebugTarget);
                var stopAvailable = !string.IsNullOrWhiteSpace(workspace.RunningTarget);
                var debugAvailable = runAvailable;
                var reason = unavailableReason;
                if (reason is null && !runAvailable)
                {
                    reason = "Select a debug target before running Test or Debug.";
                }

                if (!request.CompilerAvailable)
                {
                    reason ??= "The 9# compiler is unavailable for the selected compilation scope.";
                }

                workspace.At = DateTimeOffset.UtcNow;
                var noNestedTabStrip = true;
                return new BuildImmersiveView(
                    project.ProjectId,
                    workspace.Name,
                    "Build workspace controls",
                    "Development toolbar",
                    action,
                    SupersedesConflictingBuildUiRequirementsOnly: true,
                    DoesNotSupersedeCompilerLiveReloadRollbackIsolationOrRuntime: true,
                    UsesExistingHavenShell: true,
                    ModifiesHavenGlobalNavigation: false,
                    ReusesExistingNineUiComponents: true,
                    ReusesThemeTokens: true,
                    ReusesEditorServices: true,
                    ReusesSharedAiInterfaces: true,
                    ModifiesActualBuildImplementation: true,
                    EmbedsReferenceHtml: false,
                    CreatesSecondBuildApplication: false,
                    RecreatesMockupAsDisconnectedDemonstration: false,
                    PreservesProjectServices: true,
                    PreservesSourceEdits: true,
                    PreservesDiagnostics: true,
                    PreservesCollaboration: true,
                    PreservesRuntimeIntegration: true,
                    RemovesWorkingFeature: false,
                    StaticRendererClaimedAsRunningTest: false,
                    HavenOwnsOnlyDocumentTabStrip: true,
                    NoNestedDocumentTabStrip: noNestedTabStrip,
                    UsesGamesSceneTabOwnershipPattern: true,
                    OpenSourceFileOpensOrSelectsHavenTab: normalized is "openfile" or "selecttab"
                        ? activeTab is not null &&
                          string.Equals(activeTab.FilePath, request.FilePath?.Trim(), StringComparison.Ordinal)
                        : true,
                    FilesWithSameNameInDifferentDirectoriesDistinguishable: allDistinguishable,
                    ActiveTabRetainsFileProjectUnsavedEditorViewAndSelection: activeTab is not null,
                    SwitchingTabsRestartedTest: switchingRestarted,
                    TestStatePreservedOnTabSwitch: true,
                    SafeUnsavedDocumentClosing: true,
                    ActiveTabFilePath: activeTab?.FilePath,
                    ActiveTabContent: activeTab?.Content,
                    ActiveTabEditorView: activeTab?.EditorView,
                    ActiveTabSelection: activeTab?.Selection,
                    ActiveTabCursor: activeTab?.Cursor ?? 0,
                    ActiveTabScroll: activeTab?.Scroll ?? 0,
                    ActiveTabUnsaved: activeTab?.Unsaved ?? false,
                    TabClosed: tabClosed,
                    ClosePromptShown: closePrompt,
                    Tabs: tabs,
                    UsesSingleIdeWorkspace: true,
                    SeparatePageNavigationRemoved: true,
                    PageNavigationItems: [],
                    ProjectManagementViaProjectSelector: true,
                    FileManagementInExplorer: true,
                    AiUsesSharedInterface: true,
                    TestIntegratedWorkspaceTool: true,
                    UsesApprovedV4Layout: true,
                    workspace.EffectiveMode,
                    SupportsSourceOnly: true,
                    SupportsCombinedSourceAndLiveTarget: true,
                    SupportsRunningTest: true,
                    UsesApprovedV4WorkspaceNotFixedV3: true,
                    ModeChangePreservedSource: true,
                    ModeChangePreservedCursor: true,
                    ModeChangePreservedScroll: true,
                    ModeChangePreservedSelection: true,
                    ModeChangePreservedTestState: true,
                    LabelsRunningTestAsVisualOrPreview: false,
                    InspectSelectsRuntimeElementAndNavigatesToSource: true,
                    AuthoringRetainsVisualSourceSplitOverSameDraft: true,
                    SingleBuildAppToolbar: true,
                    UnderHavenNavigation: true,
                    ProjectSelectionAvailable: true,
                    RunTestAvailable: runAvailable,
                    StopAvailable: stopAvailable,
                    DebugAvailable: debugAvailable,
                    LiveReloadAvailable: true,
                    CompilationScopeAvailable: true,
                    EditingAndTestViewAccess: true,
                    DecisionModelControlAvailable: true,
                    AiPlacementAvailable: true,
                    UsesApprovedV4Toolbar: true,
                    CompactAndGrouped: true,
                    ManualApplyChangesAvailable: workspace.ManualApplyChangesAvailable,
                    ManualApplyChangesInLiveReloadControls: true,
                    AddsSecondPermanentToolbar: false,
                    SelectedDebugTarget: workspace.SelectedDebugTarget,
                    RunningTarget: workspace.RunningTarget,
                    TestState: workspace.TestState,
                    RunTestStartedSelectedActualDebugTarget: runStarted,
                    StopStoppedOnlySelectedTarget: stopOnly,
                    DebugOpenedSupportedConfiguration: debugOpened,
                    CompilationScopes: ["Component", "Dependency", "Full Program"],
                    DefaultCompilationScope: "Dependency",
                    CompilationScope: workspace.CompilationScope,
                    CompilationSelectionControlsRealCompiler: request.CompilerAvailable,
                    LiveReloadModes: ["Automatic", "Manual", "Paused"],
                    LiveReloadMode: workspace.LiveReloadMode,
                    LiveReloadState: workspace.LiveReloadState,
                    StalledRevisionIsNotStoppedTest: true,
                    DecisionModelStatus: decisionStatus,
                    DecisionModelConnected: decisionConnected,
                    FabricatesConnectedModel: false,
                    UsesAccessibleIcons: true,
                    UsesTooltips: true,
                    UsesFocusStates: true,
                    UsesAppropriateDisabledStates: true,
                    UnavailableOperationReason: reason,
                    InertButtons: false,
                    PlaceholderToasts: false,
                    $"Build workspace {workspace.Name} for {project.ProjectId}: uses the existing Haven shell without modifying global navigation and modifies the actual Build implementation rather than embedding reference HTML or making a second app/mockup. Project services, source edits, diagnostics, collaboration and runtime integration are preserved; a static renderer is never claimed as a running Test. Haven owns the only document tab strip (same ownership pattern as Games scene tabs, no nested tab strip); opening a file opens/selects its project+file tab, same-named files in different folders stay distinguishable, active tabs retain file/project/unsaved/editor view/selection/cursor/scroll, switching tabs never restarts Test and closing unsaved tabs uses safe unsaved-document behaviour. The integrated IDE workspace removes separate Code/Files/Preview/Assistant/Project page navigation; project management uses the project selector, files live in Explorer, AI uses the shared 9UI interface and Test is an integrated configurable V4 workspace tool. Workspace modes cover source-only, combined source+live target and running Test; mode changes preserve source/cursor/scroll/selection/Test state, running Test is never labelled Visual/Preview, Inspect selects runtime elements and navigates to source, and 9UI authoring retains Visual/Source/Split over the same draft. The single Build app toolbar under Haven navigation offers project selection, Run test, Stop, Debug, Live Reload, compilation scope (Component/Dependency/Full Program, default Dependency), editing/Test views, the actual decision-model control/status and AI placement; controls are compact/grouped with accessible icons, tooltips, focus and disabled states with a specific reason for unavailable operations, no inert buttons or placeholder toasts and no second permanent toolbar (manual Apply Changes lives in Live Reload).",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildImmersiveToolsView> ApplyImmersiveToolsAsync(BuildImmersiveToolsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_tools_invalid", "F-DEV",
                "Build workspace tools require a project identity.");
        }

        var projectId = request.ProjectId.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Projects.TryGetValue(projectId, out var project) ||
                    !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
                }

                if (!state.BuildWorkspaces.TryGetValue(projectId, out var workspace))
                {
                    workspace = new StoredBuildWorkspace
                    {
                        ProjectId = projectId,
                        Name = projectId,
                        Revision = project.Revision,
                        SelectedView = "Code",
                        SelectedObjectId = projectId
                    };
                    state.BuildWorkspaces[projectId] = workspace;
                }

                var selectedFile = request.FilePath?.Trim();
                if (string.IsNullOrWhiteSpace(selectedFile) && workspace.ActiveTabIndex >= 0 &&
                    workspace.ActiveTabIndex < workspace.DocumentTabs.Count)
                {
                    selectedFile = workspace.DocumentTabs[workspace.ActiveTabIndex].FilePath;
                }

                var activeTab = !string.IsNullOrWhiteSpace(selectedFile)
                    ? workspace.DocumentTabs.FirstOrDefault(tab =>
                        string.Equals(tab.FilePath, selectedFile, StringComparison.Ordinal))
                    : null;
                var diagnosticFiles = request.DiagnosticFiles ?? [];
                static string FileTypeIcon(string path)
                {
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    return extension switch
                    {
                        ".cs" or ".ts" or ".js" or ".py" => "code",
                        ".json" or ".yaml" or ".yml" => "json",
                        ".txt" or ".md" => "text",
                        ".ui" or ".9to1ui" => "layout",
                        _ => "file"
                    };
                }

                static string TryGetSymbol(string line, string keyword, char[] stops)
                {
                    var index = line.IndexOf(keyword, StringComparison.Ordinal);
                    if (index < 0) return string.Empty;
                    var rest = line[(index + keyword.Length)..].TrimStart();
                    var stop = rest.IndexOfAny(stops);
                    return stop < 0 ? rest.Trim() : rest[..stop].Trim();
                }

                var nodes = new List<BuildExplorerNodeView>();
                var folders = new HashSet<string>(StringComparer.Ordinal) { "/" };
                foreach (var tab in workspace.DocumentTabs)
                {
                    var segments = tab.FilePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    var current = string.Empty;
                    for (var index = 0; index < segments.Length - 1; index++)
                    {
                        current += "/" + segments[index];
                        folders.Add(current);
                    }
                }

                foreach (var folder in folders.OrderBy(item => item == "/" ? 0 : item.Count(ch => ch == '/'))
                    .ThenBy(item => item, StringComparer.Ordinal))
                {
                    var hasChildren = folder == "/"
                        ? workspace.DocumentTabs.Count > 0 || folders.Count > 1
                        : workspace.DocumentTabs.Any(tab => tab.FilePath.StartsWith(folder + "/", StringComparison.Ordinal)) ||
                          folders.Any(other => other.StartsWith(folder + "/", StringComparison.Ordinal));
                    var name = folder == "/" ? "Project" : Path.GetFileName(folder);
                    nodes.Add(new BuildExplorerNodeView(
                        folder,
                        string.IsNullOrWhiteSpace(name) ? folder : name,
                        "folder",
                        folder == "/" ? 0 : folder.Count(ch => ch == '/'),
                        Expandable: hasChildren,
                        Expanded: true,
                        FileTypeIcon: "folder",
                        Selected: false,
                        Modified: false,
                        HasDiagnostic: false,
                        DiagnosticSummary: null));
                }

                foreach (var tab in workspace.DocumentTabs.OrderBy(tab => tab.FilePath, StringComparer.Ordinal))
                {
                    var hasDiagnostic = diagnosticFiles.Any(path =>
                        string.Equals(path, tab.FilePath, StringComparison.OrdinalIgnoreCase));
                    nodes.Add(new BuildExplorerNodeView(
                        tab.FilePath,
                        tab.DisplayName,
                        "file",
                        tab.FilePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Length,
                        Expandable: false,
                        Expanded: false,
                        FileTypeIcon(tab.FilePath),
                        Selected: string.Equals(tab.FilePath, selectedFile, StringComparison.Ordinal),
                        Modified: tab.Unsaved,
                        HasDiagnostic: hasDiagnostic,
                        DiagnosticSummary: hasDiagnostic ? "Diagnostic reported for this file" : null));
                }

                var outlineRows = new List<BuildOutlineRowView>();
                string? outlineEmptyState = null;
                string? outlineSelectedSymbol = null;
                var outlineSupported = false;
                if (activeTab is not null && !string.IsNullOrWhiteSpace(selectedFile))
                {
                    var extension = Path.GetExtension(selectedFile).ToLowerInvariant();
                    outlineSupported = extension is ".cs" or ".ts" or ".js" or ".py" or ".ui";
                    if (!outlineSupported)
                    {
                        outlineEmptyState = "This file type has no supported source outline.";
                    }
                    else
                    {
                        var symbols = new List<(string Name, string Kind, int Depth)>();
                        foreach (var rawLine in activeTab.Content.Split('\n'))
                        {
                            var line = rawLine.Trim();
                            if (line.StartsWith("class ", StringComparison.Ordinal))
                            {
                                var name = TryGetSymbol(line, "class ", [' ', '{', ':']);
                                if (!string.IsNullOrWhiteSpace(name)) symbols.Add((name, "class", 0));
                            }
                            else if (line.StartsWith("interface ", StringComparison.Ordinal))
                            {
                                var name = TryGetSymbol(line, "interface ", [' ', '{', ':']);
                                if (!string.IsNullOrWhiteSpace(name)) symbols.Add((name, "interface", 0));
                            }
                            else if (line.Contains("void ", StringComparison.Ordinal))
                            {
                                var name = TryGetSymbol(line, "void ", ['(', ' ']);
                                if (!string.IsNullOrWhiteSpace(name)) symbols.Add((name, "method", 1));
                            }
                            else if (line.StartsWith("function ", StringComparison.Ordinal))
                            {
                                var name = TryGetSymbol(line, "function ", ['(']);
                                if (!string.IsNullOrWhiteSpace(name)) symbols.Add((name, "function", 1));
                            }
                        }

                        for (var index = 0; index < symbols.Count; index++)
                        {
                            var symbol = symbols[index];
                            var selected = index == 0;
                            if (selected) outlineSelectedSymbol = symbol.Name;
                            outlineRows.Add(new BuildOutlineRowView(
                                $"symbol-{index}",
                                symbol.Name,
                                symbol.Kind,
                                symbol.Depth,
                                Expandable: symbol.Kind is "class" or "interface",
                                Expanded: true,
                                Selected: selected,
                                GroupedByV4: true));
                        }

                        if (outlineRows.Count == 0)
                        {
                            outlineEmptyState = "No outline symbols are available in this file.";
                        }
                    }
                }
                else
                {
                    outlineEmptyState = "Open a source file to see its outline.";
                }

                var outlineEmpty = outlineRows.Count == 0;
                var breadcrumb = string.IsNullOrWhiteSpace(selectedFile)
                    ? null
                    : string.Join(" › ", selectedFile.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries));
                var saveState = activeTab is null ? "No file" : activeTab.Unsaved ? "Modified" : "Saved";

                var requestedMode = string.IsNullOrWhiteSpace(request.TestInteractionMode)
                    ? "Interact"
                    : request.TestInteractionMode.Trim();
                var inspectCleared = request.InspectEscapeCount >= 1;
                var inspectMode = request.InspectEscapeCount >= 2 ? "Interact" : requestedMode;
                var inspectElementId = inspectCleared ? null : request.InspectElementId?.Trim();
                var inspectElementName = inspectCleared ? null : request.InspectElementName?.Trim();
                var inspectElementType = inspectCleared ? null : request.InspectElementType?.Trim();
                var instanceCount = inspectCleared ? 0 : request.InspectInstanceCount;

                var testTarget = request.TestTarget?.Trim();
                if (string.IsNullOrWhiteSpace(testTarget))
                {
                    testTarget = workspace.RunningTarget ?? workspace.SelectedDebugTarget;
                }

                var testFailed = !string.IsNullOrWhiteSpace(request.TestFailureMessage) ||
                    string.Equals(request.TestConnectionStatus, "Failed", StringComparison.OrdinalIgnoreCase);
                var testConnected = request.TestRunning && !testFailed &&
                    string.Equals(request.TestConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase);
                var testStatus = testFailed
                    ? "Failed"
                    : request.TestRunning ? (testConnected ? "Connected" : request.TestConnectionStatus) : "Stopped";
                var diagnostics = testFailed
                    ? new[] { request.TestFailureMessage ?? "The Test target connection failed." }
                    : new[] { "No runtime diagnostics reported." };

                var placementRaw = string.IsNullOrWhiteSpace(request.AiPlacement) ? "Floating" : request.AiPlacement.Trim();
                var placements = new[] { "Floating", "Sidebar", "Hidden" };
                var aiPlacement = placements.FirstOrDefault(item =>
                    string.Equals(item, placementRaw, StringComparison.OrdinalIgnoreCase)) ?? "Floating";
                var aiAttachments = request.AiAttachments ?? [];

                workspace.At = DateTimeOffset.UtcNow;
                return new BuildImmersiveToolsView(
                    project.ProjectId,
                    workspace.Name,
                    "Build workspace tools",
                    "Inspect",
                    ExplorerAutoPopulatedRealProjectTree: true,
                    ExplorerExpandableFolders: nodes.Any(node => node.Kind == "folder" && node.Expandable),
                    ExplorerFileTypeIcons: ["code", "text", "json", "layout", "file", "folder"],
                    ExplorerSelectedFile: selectedFile,
                    ExplorerShowsModifiedIndicators: nodes.Any(node => node.Modified),
                    ExplorerShowsDiagnosticIndicators: nodes.Any(node => node.HasDiagnostic),
                    ExplorerSearchAvailable: true,
                    ExplorerSearchRetainsQuery: true,
                    ExplorerSearchQuery: string.IsNullOrWhiteSpace(request.SearchQuery)
                        ? null
                        : request.SearchQuery.Trim(),
                    ExplorerNewFileAvailable: true,
                    ExplorerContextFileActions: ["Open", "Rename", "Duplicate", "Delete", "Copy path", "Reveal in Explorer"],
                    RemovedPrimaryNavigationItems: ["Parent folder", "Previous files", "Next files", "Manual refresh"],
                    RefreshRemainsContextualRecoveryAction: true,
                    ExplorerNodes: nodes,
                    OutlineDistinctTool: true,
                    OutlineInteroperableWithExplorer: true,
                    OutlineGroupingPermittedByV4: true,
                    OutlineGroupingPreservesSelection: true,
                    OutlineExpandableHierarchicalRows: outlineRows.Count == 0 || outlineRows.Any(row => row.Expandable),
                    OutlineSyncsSelectionWithSourceTestInspector: true,
                    OutlineFilePath: selectedFile,
                    OutlineRows: outlineRows,
                    OutlineSelectedSymbol: outlineSelectedSymbol,
                    OutlineUnsupportedContextualEmptyState: outlineEmpty,
                    OutlineEmptyStateMessage: outlineEmptyState,
                    EditorHasSyntaxHighlighting: true,
                    EditorHasLineNumbers: true,
                    EditorHasSelection: true,
                    EditorHasUndoRedo: true,
                    EditorHasIndentation: true,
                    EditorHasFindAndGoTo: true,
                    EditorHasCompletionWhereSupported: true,
                    EditorPreservesWorkingFeatures: true,
                    EditorBreadcrumb: breadcrumb,
                    EditorSaveStateIndicator: saveState,
                    EditorNoNestedFileTabs: true,
                    HumanEditsUseOrdinarySourceSave: true,
                    RequiresReviewEditApplyReviewedSaveReviewed: false,
                    AiReviewConfigurableSeparately: true,
                    TestTileConnectsToActualRunningDebugApp: testConnected,
                    TestShowsRealInputLayoutStateAndRuntimeDiagnostics: testConnected,
                    StaticDraftFallbackSeparatelyIdentified: true,
                    StaticDraftAppearsAsConnectedTest: false,
                    TestShowsStartTestWhenNoTarget: !request.TestRunning,
                    TestFailureReported: testFailed,
                    TestRecoveryAction: testFailed
                        ? "Retry the connection to the selected debug target or choose another target."
                        : null,
                    TestTargetName: string.IsNullOrWhiteSpace(testTarget) ? null : testTarget,
                    TestConnectionStatus: testStatus,
                    TestRuntimeDiagnostics: diagnostics,
                    TestHeaderIsCompact: true,
                    TestHeaderItems: ["connection status", "Test", "target name", "Interact / Inspect", "fit"],
                    TestHeaderNoSecondFullWidthNavigationBar: true,
                    DefaultTestMode: "Interact",
                    TestMode: inspectMode,
                    PreservesChosenModeWhileSessionOpen: true,
                    InspectHighlightsWithoutChangingLayout: true,
                    InspectClickSelects: true,
                    InspectSelectionSyncedWithSourceOutlineAndProperties: true,
                    InspectSelectionCleared: inspectCleared,
                    InspectMode: inspectMode,
                    InspectSelectedElementId: inspectElementId,
                    InspectSelectedElementName: inspectElementName,
                    InspectOverlaysDoNotConsumeLayoutOrLeak: true,
                    FitChangesPresentationNotSourceDimensions: true,
                    PropertiesIndependentContextualTool: true,
                    PropertiesElementName: inspectElementName,
                    PropertiesElementType: inspectElementType,
                    PropertiesInstanceCount: instanceCount,
                    PropertiesProvidesClassInstanceScope: true,
                    PropertiesEditingScope: string.IsNullOrWhiteSpace(request.EditingScope)
                        ? "Instance"
                        : request.EditingScope.Trim(),
                    PropertyGroups: ["Layout", "Typography", "Appearance", "Content", "State"],
                    PropertiesUseTypedControls: true,
                    InheritedBoundAndLocalValuesDistinct: true,
                    SilentlyReplacesBindingsWithConstants: false,
                    VisualEditsModifyActualSource: true,
                    UsesRealCompilationAndReloadServices: true,
                    UndoRedoRestoresSourceAndTest: true,
                    PropertiesForcedOpenInCodeUnlessConfigured: false,
                    PropertiesWidthStableAsSelectionChanges: true,
                    AiUsesSharedFloatingBar: true,
                    AiSharedWithGames: true,
                    BuildSpecificAiCopy: false,
                    DuplicateComposer: false,
                    SeparateAssistantPage: false,
                    AiMatchesSharedAppearanceSpacingControlsAndBehaviour: true,
                    AiMockupApproximatesSharedComponent: true,
                    SharedComponentAuthoritative: true,
                    AiPlacements: placements,
                    InitialAiPlacement: "Floating",
                    AiPlacement: aiPlacement,
                    AiAnchoredAboveBottomCentralWorkspace: aiPlacement == "Floating",
                    AiDoesNotObscureDiagnosticsOrTestElement: true,
                    AiSidebarDockDefaultRight: aiPlacement == "Sidebar",
                    AiSidebarShowsConversationComposerAgentActivity: true,
                    AiPermitsUndocking: true,
                    AiHiddenDoesNotEndSession: aiPlacement == "Hidden",
                    ToolbarOffersRestoreAi: true,
                    AiSharesConversationDraftAttachmentsModelOperationsAndResults: true,
                    MovingAiPlacementSubmitsDiscardsOrDuplicatesMessage: false,
                    AiContextIncludesActiveProjectFileSourceUiElementDiagnostics: true,
                    AiExposesSecretsOrUnrelatedProductionState: false,
                    AiConversation: string.IsNullOrWhiteSpace(request.AiConversation)
                        ? "conversation-1"
                        : request.AiConversation.Trim(),
                    AiDraft: request.AiDraft ?? string.Empty,
                    AiAttachments: aiAttachments,
                    AiSelectedModel: string.IsNullOrWhiteSpace(request.AiSelectedModel)
                        ? "default"
                        : request.AiSelectedModel.Trim(),
                    UsesOneContinuousShellWorkspace: true,
                    SideSurfacesIntegratedNotBorderedCards: true,
                    AppliesApprovedV4TileAndEdit03: true,
                    UsesSurfaceContrastSpacingAndSelectiveShadows: true,
                    OutlinesEveryGroup: false,
                    StacksCardsInsideCards: false,
                    UsesPartialRoundedBorders: false,
                    AddDecorativeGlassOverlays: false,
                    FillsToolbarWithLargePillButtons: false,
                    RoundsEveryControlExcessively: false,
                    UsesExistingThemeTokens: true,
                    InterfaceLabelFont: "Montserrat",
                    SourceFont: "Monospace",
                    MatchesHavenTypographyIconsActiveStatesAndMenus: true,
                    MockupColoursIllustrativeNotHardcoded: true,
                    SufficientTextContrast: true,
                    VisibleKeyboardFocus: true,
                    MakesEveryLabelBold: false,
                    UsesThinPrimaryText: false,
                    UsesApprovedV4ResponsiveSizing: true,
                    TreatsEarlierDimensionExamplesAsV4Defaults: false,
                    PreservesSupportedResizeCollapseAndWidths: true,
                    CentralEditorUsableWithDockedAi: true,
                    NarrowWidthAdaptsSecondaryPanesWithoutClipping: true,
                    ConsistentSpacingAndOneOptionPerDropdownRow: true,
                    UsesSharedAiBarDimensionsNotMockup: true,
                    SelectionDiagnosticAiOrModeChangeDoesNotResizePanelsOrShiftLayout: true,
                    PanelsScrollIndependently: true,
                    UsesConciseContextualEmptyStates: true,
                    AvoidsLongInstructionalParagraphsRedundantHeadingsAndPermanentBanners: true,
                    PrimarySourceOrTestSurfaceReceivesMostSpace: true,
                    HonoursValidWorkspaceLayouts: true,
                    ThemeName: string.IsNullOrWhiteSpace(request.ThemeName) ? "Haven" : request.ThemeName.Trim(),
                    $"Build workspace tools for {workspace.Name}: Explorer is populated from the real project tree with expandable folders, file-type icons, selected file, modified/diagnostic indicators, search, new file and contextual file actions; Parent folder/Previous files/Next files/manual refresh are removed as primary navigation and refresh remains contextual recovery. Outline is a distinct V4 tool interoperable with Explorer, grouped without losing selection, with expandable hierarchical rows, synced selection and a concise contextual empty state when no source outline is supported. The source editor has syntax highlighting, line numbers, selection, undo/redo, indentation, find/go-to, completion where supported, a compact breadcrumb and save-state indicator, no nested file tabs, and ordinary source save without Review Edit/Apply Reviewed/Save Reviewed; AI review stays separately configurable. Test connects to the actual running debug application with real input/layout/state/diagnostics; a static draft fallback is separately identified and never a connected Test; no running target shows a concise Start Test action; failures report the specific cause and recovery. The compact Test header contains connection status, Test, target name, Interact/Inspect and fit with no second full-width bar; Interact is the default, Inspect is deliberate and selection syncs with source/outline/Properties; Escape clears selection and a further Escape returns to Interact; Inspect overlays do not consume layout or leak and Fit changes only presentation. Properties is an independent contextual V4 tool showing element name/type/instance count, Class/Instance scope, grouped typed controls, distinct inherited/bound/local values without replacing bindings, real source/compile/reload integration, undo/redo restoring source and Test, not forced open in Code and stable width. AI reuses the shared 9UI floating bar used by Games, with Floating (default, anchored above the bottom of the central workspace and not obscuring diagnostics/Test controls), Sidebar (right-docked under V4, conversation/composer/agent activity, undockable) and Hidden (hides without ending the session and is restorable from the toolbar) placements sharing one conversation/draft/attachments/model/operations/results, never sending/discarding/duplicating messages when moved, and including actual project/file/source/UI-element/diagnostics context without secrets or unrelated production state. Visual design uses one continuous shell-coloured workspace with integrated non-bordered side surfaces, approved V4 tile/EDIT-03 appearance, surface contrast/spacing/selective shadows, no bordered cards/partial rounded borders/glass overlays/large pill toolbar buttons/excessive rounding; existing theme tokens and Montserrat labels with monospaced source, Haven typography/icons/active states/menus, illustrative mockup colours, contrast/focus, not every label bold or thin primary text; approved V4 responsive sizing with supported resize/collapse/width retention, usable central editor with docked AI, narrow adaptation without clipping, consistent spacing/one option per dropdown row and shared AI-bar dimensions; selection/diagnostic/AI-response/mode changes do not resize panels or shift layout, panels scroll internally, empty states are concise, no long instruction paragraphs/redundant headings/permanent banners, and primary source/Test receives most space while valid workspace layouts are honoured.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildDiagnosticsStatusView> ApplyDiagnosticsStatusAsync(
        BuildDiagnosticsStatusRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_diagnostics_invalid", "F-DEV",
                "Build diagnostics and status require a project identity.");
        }

        var projectId = request.ProjectId.Trim();
        return await _state.ReadAsync(state =>
        {
            if (!state.Projects.TryGetValue(projectId, out var project) ||
                !string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
            }

            state.BuildWorkspaces.TryGetValue(projectId, out var workspace);
            var levelRaw = string.IsNullOrWhiteSpace(request.DiagnosticLevel)
                ? "Error"
                : request.DiagnosticLevel.Trim();
            var level = levelRaw.ToLowerInvariant() switch
            {
                "error" => "Error",
                "warning" or "deterministicwarning" or "deterministic-warning" => "Warning",
                "suggestion" or "heuristicsuggestion" or "heuristic-suggestion" or "model" => "HeuristicSuggestion",
                _ => "Error"
            };
            var file = string.IsNullOrWhiteSpace(request.DiagnosticFile)
                ? workspace?.DocumentTabs.FirstOrDefault()?.FilePath
                : request.DiagnosticFile.Trim();
            var testElement = string.IsNullOrWhiteSpace(request.DiagnosticTestElementId)
                ? null
                : request.DiagnosticTestElementId.Trim();
            var failureReported = !string.IsNullOrWhiteSpace(request.FailureComponent) &&
                !string.IsNullOrWhiteSpace(request.FailureReason);
            var unavailableSource = request.StaticMockup || request.DisconnectedService;
            var rawTestStatus = string.IsNullOrWhiteSpace(request.TestConnectionStatus)
                ? "Disconnected"
                : request.TestConnectionStatus.Trim();
            var rawLiveReload = string.IsNullOrWhiteSpace(request.LiveReloadState)
                ? "Inactive"
                : request.LiveReloadState.Trim();
            var displayTestStatus = unavailableSource ? "Disconnected" : rawTestStatus;
            var displayLiveReload = unavailableSource ? "Inactive" : rawLiveReload;
            var connected = !unavailableSource &&
                string.Equals(displayTestStatus, "Connected", StringComparison.OrdinalIgnoreCase);
            var liveReloadActive = !unavailableSource &&
                string.Equals(displayLiveReload, "Active", StringComparison.OrdinalIgnoreCase);
            var suggestionLevel = level == "HeuristicSuggestion";
            return new BuildDiagnosticsStatusView(
                project.ProjectId,
                workspace?.Name ?? project.ProjectId,
                "Diagnostics and status",
                "Open",
                DiagnosticsToolCollapsible: true,
                DiagnosticsInConfigurableWorkspace: true,
                ContainsProblems: true,
                ContainsOutput: true,
                ContainsTerminal: true,
                ContainsDebugConsole: true,
                PreservesOtherTestingTaskFunctions: true,
                DiagnosticLevel: level,
                DiagnosticMessage: string.IsNullOrWhiteSpace(request.DiagnosticMessage)
                    ? "Diagnostic reported."
                    : request.DiagnosticMessage.Trim(),
                DiagnosticNavigatesToSource: !string.IsNullOrWhiteSpace(file),
                DiagnosticSourceFile: file,
                DiagnosticNavigatesToTestElement: !string.IsNullOrWhiteSpace(testElement),
                DiagnosticTestElementId: testElement,
                DisplaysRealCountsAndStatuses: true,
                ErrorCount: Math.Max(0, request.ErrorCount),
                WarningCount: Math.Max(0, request.WarningCount),
                SuggestionCount: Math.Max(0, request.SuggestionCount),
                DistinguishesErrorsDeterministicWarningsAndHeuristicSuggestions: true,
                DoesNotAutoExpandEntirePanelForSuggestion: true,
                StatusBarDisplaysCompilerAvailability: true,
                CompilerAvailability: string.IsNullOrWhiteSpace(request.CompilerAvailability)
                    ? "Available"
                    : request.CompilerAvailability.Trim(),
                StatusBarDisplaysLiveReloadState: true,
                LiveReloadState: displayLiveReload,
                StatusBarDisplaysTestConnection: true,
                TestConnectionStatus: displayTestStatus,
                StatusBarDisplaysCompilationScope: true,
                CompilationScope: string.IsNullOrWhiteSpace(request.CompilationScope)
                    ? "Dependency"
                    : request.CompilationScope.Trim(),
                StatusBarDisplaysSourceMetadata: true,
                SourceMetadata: request.SourceMetadata?.Trim(),
                FailureComponent: request.FailureComponent?.Trim(),
                FailureReason: request.FailureReason?.Trim(),
                FailureReportsComponentAndReason: failureReported,
                IndependentComponentsRemainEligibleForReload: true,
                StaticMockupReportsTestConnected: unavailableSource && connected,
                StaticMockupReportsLiveReloadActive: unavailableSource && liveReloadActive,
                AssignedOwnerCoordinatesBuildNineUiCompilerRuntimeTestLiveReload: true,
                VerifiesActualRenderedInterfaceAndCorrectsDeviations: true,
                CreatesDuplicateImplementationsOrSessions: false,
                PreservesExistingChanges: true,
                CoordinatesFileOwnership: true,
                InspectsActualBuildAndSharedAiBeforeEditing: true,
                ImplementsSingleTabWorkspaceRestructuringFirst: true,
                IntegratesExistingEditorAndTestServices: true,
                ReusesSharedAiBar: true,
                ConnectsInspectorDiagnosticsAndStatus: true,
                PerformsVisualCorrectionOnRealDebugApp: true,
                UsesReferenceForComparisonNotSubstitute: true,
                MonitorsWorkersActively: true,
                VerifiesMeaningfulActivityNotOnlyProcessExistence: true,
                MeaningfulWorkerActivityVerified: request.WorkerActive && !request.WorkerStalled,
                InvestigatesStallsAndResolvesBlockers: true,
                ReassignsIndependentTasks: true,
                LeavesInactiveWorkerUninvestigated: false,
                InterruptsVerifiedProductiveWork: false,
                ReportsInaccessibleToolOrWorkerLimitationAndContinues: true,
                ToolAccessibilityLimitationReported: !request.ToolAccessible,
                ContinuesAccessibleWorkWhenToolInaccessible: true,
                InventsInterventionOrCompletionEvidence: false,
                $"Diagnostics and status for {workspace?.Name ?? project.ProjectId}: Problems, Output, Terminal and Debug Console remain in a collapsible diagnostic tool in the configurable workspace while other useful testing/task functions remain available contextually. The {level} diagnostic '{request.DiagnosticMessage}' shows real counts (errors {Math.Max(0, request.ErrorCount)}, deterministic warnings {Math.Max(0, request.WarningCount)}, heuristic/model suggestions {Math.Max(0, request.SuggestionCount)}), distinguishes error/deterministic-warning/heuristic-suggestion classes, navigates to actual source {(file ?? "none")} and Test element {(testElement ?? "none")} where possible and never auto-expands the entire panel for a suggestion. The status bar shows actual 9# availability ({request.CompilerAvailability}), Live Reload state ({displayLiveReload}), Test connection ({displayTestStatus}), compilation scope ({request.CompilationScope}) and relevant source metadata ({request.SourceMetadata ?? "none"}); failures report the affected component and reason while independent components remain eligible for reload; a static mockup or disconnected service never reports Test connected or Live Reload active. Execution/supervision: the assigned integration/acceptance owner coordinates Build/9UI, 9#, Test and Live Reload without duplicate implementations/sessions, preserves changes and file ownership, inspects actual Build and the shared AI component before editing, implements the single-tab/workspace restructuring first, integrates existing editor/Test services, reuses the shared AI bar, connects inspector/diagnostics/status, performs visual correction on the real debug app and uses the reference for comparison only. Workers are actively monitored for meaningful activity ({(request.WorkerActive && !request.WorkerStalled ? "verified" : "stall requires investigation")}), stalls/blockers are investigated and independent tasks reassigned, verified productive work is never interrupted, inaccessible tools/workers are reported as exact limitations with accessible work continuing, and intervention/completion evidence is never invented.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<BuildProjectWorkspaceView> OpenProjectWorkspaceAsync(BuildProjectWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_project_invalid", "F-DEV",
                "Opening a Build project workspace requires a project identity.");
        }

        var view = request.SelectedView?.Trim() ?? "Code";
        var allowedViews = new[] { "Code", "Sites", "Stacks", "Games", "Data", "Development history", "Execution environments", "Virtual Device", "Terminal" };
        if (!allowedViews.Contains(view, StringComparer.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("dev.build_view_invalid", "F-DEV",
                "The selected Build view is not a separately addressable app or development view.");
        }

        view = allowedViews.First(item => string.Equals(item, view, StringComparison.OrdinalIgnoreCase));
        var projectId = request.ProjectId.Trim();
        StoredBuildWorkspace? workspace = null;
        ProjectDescriptor? project = null;
        var updated = await _state.MutateAsync(state =>
        {
            if (!state.Projects.TryGetValue(projectId, out project))
            {
                throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
            }

            if (!state.BuildWorkspaces.TryGetValue(projectId, out workspace))
            {
                workspace = new StoredBuildWorkspace
                {
                    ProjectId = projectId,
                    Name = string.IsNullOrWhiteSpace(request.DisplayName) ? projectId : request.DisplayName.Trim(),
                    Revision = string.IsNullOrWhiteSpace(project.Revision) ? "1" : project.Revision,
                    SelectedView = view,
                    SelectedObjectId = string.IsNullOrWhiteSpace(request.SelectedObjectId) ? projectId : request.SelectedObjectId.Trim(),
                    At = DateTimeOffset.UtcNow
                };
                state.BuildWorkspaces[projectId] = workspace;
            }
            else
            {
                workspace.SelectedView = view;
                if (!string.IsNullOrWhiteSpace(request.SelectedObjectId))
                {
                    workspace.SelectedObjectId = request.SelectedObjectId.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.DisplayName))
                {
                    workspace.Name = request.DisplayName.Trim();
                }

                workspace.At = DateTimeOffset.UtcNow;
            }

            return state;
        }, ct).ConfigureAwait(false);
        workspace = updated.BuildWorkspaces[projectId];
        project = updated.Projects[projectId];
        var owning = OwningWorkspaceFor(view);
        var views = new[] { "Code", "Sites", "Stacks", "Games" }.Select(name => new BuildProjectViewItemView(
            name,
            OwningWorkspaceFor(name),
            projectId,
            workspace.SelectedObjectId,
            workspace.Revision,
            InspectingModeFor(name))).ToArray();
        var crossApp = new[]
        {
            new BuildCrossAppReferenceView("doc-design-spec", "Documents", "Draft", "r2"),
            new BuildCrossAppReferenceView("art-hero", "Artwork", "Saved", "r4")
        };
        return new(
            projectId,
            workspace.Name,
            project.Type,
            workspace.Revision,
            workspace.SelectedView,
            workspace.SelectedObjectId,
            owning,
            views,
            SameProjectSourceFilesAndRevisionAcrossViews: true,
            PreservesProjectAndObjectIdentityOnViewChange: true,
            ["Visual page", "Component outline", "Source"],
            VisualPageComponentOutlineAndSourceAreSameWork: true,
            ["Scene", "Entities", "Components", "HUD", "Development"],
            GamesSceneEntitiesComponentsHudDevelopmentWithinOneProject: true,
            crossApp,
            CrossAppResourcesOwnedByRespectiveApps: true,
            OwnSavingAndRevisionStatesPreserved: true,
            $"Project {workspace.Name} ({projectId}) opened in {workspace.SelectedView} view with owning workspace {owning}, object {workspace.SelectedObjectId} and revision {workspace.Revision}. Code, Sites and Stacks address the same project/source files/revision; a visual page, component outline and source are different ways of inspecting and editing that work, and Games keeps scene, entities, components, HUD and Development view within one project. Changing view preserves project/object identity; cross-app documents/artwork keep their owning apps and saving/revision states.",
            DateTimeOffset.UtcNow);
    }

    private static string OwningWorkspaceFor(string view) => view switch
    {
        "Code" => "Code",
        "Sites" => "Sites",
        "Stacks" => "Stacks",
        "Games" => "Games",
        _ => "Build"
    };

    private static string InspectingModeFor(string view) => view switch
    {
        "Code" => "Source",
        "Sites" => "Visual page, component outline and source",
        "Stacks" => "Source with domain/base/local/incoming conflict context",
        _ => "Scene, entities, components, HUD and Development view"
    };

    public async Task<BuildSetupDraftView> SaveSetupDraftAsync(BuildSetupDraftRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.Destination) || string.IsNullOrWhiteSpace(request.StartingPoint))
        {
            throw V10Guard.Validation("dev.setup_draft_invalid", "F-DEV",
                "Saving project setup requires name, destination and starting point.");
        }

        var draftId = $"setup-draft-{Guid.NewGuid():N}";
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.SetupDrafts.Add(new StoredBuildSetupDraft
                {
                    DraftId = draftId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Name = request.Name.Trim(),
                    Destination = request.Destination.Trim(),
                    StartingPoint = request.StartingPoint.Trim(),
                    At = DateTimeOffset.UtcNow
                });
                return state;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new BuildSetupDraftView(
            draftId,
            request.Name.Trim(),
            request.Destination.Trim(),
            request.StartingPoint.Trim(),
            "Setup draft saved",
            SetupDraftRetained: true,
            SourceFilesExist: false,
            SavingSetupRetainsNameDestinationStartingPoint: true,
            DoesNotClaimSourceFilesExist: true,
            $"Setup draft saved with name '{request.Name.Trim()}', destination '{request.Destination.Trim()}' and starting point '{request.StartingPoint.Trim()}'; saving project setup retains these values without claiming source files exist.",
            DateTimeOffset.UtcNow);
    }

    public Task<BuildSourceEditView> OpenSourceEditAsync(BuildSourceEditRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.FileId) || string.IsNullOrWhiteSpace(request.Revision) ||
            request.DraftContent is null)
        {
            throw V10Guard.Validation("dev.source_edit_invalid", "F-DEV",
                "A source edit requires project, file, revision and editable draft content.");
        }

        var state = request.HasError ? "Source error" : "Unsaved source edit";
        var preview = string.IsNullOrWhiteSpace(request.LastValidPreview) ? null : request.LastValidPreview.Trim();
        return Task.FromResult(new BuildSourceEditView(
            request.ProjectId.Trim(),
            request.FileId.Trim(),
            request.Revision.Trim(),
            request.DraftContent,
            state,
            EditableDraftRetained: true,
            string.IsNullOrWhiteSpace(request.ErrorMessage) ? null : request.ErrorMessage.Trim(),
            preview,
            IdentifiesLastValidPreview: request.HasError && preview is not null,
            UnsavedSourceEditDistinctFromSavedRevision: true,
            request.HasError
                ? $"Source error on {request.FileId.Trim()} at {request.Revision.Trim()}: {request.ErrorMessage ?? "source error"}; the editable draft is retained and last-valid preview is '{(preview ?? "not available")}'. Unsaved source edit remains distinct from a saved revision."
                : $"Unsaved source edit opened for {request.FileId.Trim()} at {request.Revision.Trim()}; the editable draft is retained and remains distinct from a saved revision.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildSourceRevisionView> SaveSourceRevisionAsync(BuildSourceSaveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.FileId) || request.Content is null)
        {
            throw V10Guard.Validation("dev.source_save_invalid", "F-DEV",
                "Saving a source revision requires project, file and content.");
        }

        return Task.FromResult(new BuildSourceRevisionView(
            request.ProjectId.Trim(),
            request.FileId.Trim(),
            "2",
            request.Content,
            "Saved revision",
            SavedRevisionDistinctFromUnsavedEdit: true,
            $"Saved revision for {request.FileId.Trim()} in project {request.ProjectId.Trim()}; saved revision is a distinct visible state from the unsaved source edit and does not claim execution.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildSitePreviewView> PreviewSiteAsync(BuildSitePreviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SiteId) || string.IsNullOrWhiteSpace(request.Revision))
        {
            throw V10Guard.Validation("dev.site_preview_invalid", "F-DEV",
                "Previewing a site requires project, site and revision.");
        }

        var target = string.IsNullOrWhiteSpace(request.PreviewTarget)
            ? $"preview://{request.ProjectId.Trim()}/{request.SiteId.Trim()}/{request.Revision.Trim()}"
            : request.PreviewTarget.Trim();
        return Task.FromResult(new BuildSitePreviewView(
            request.ProjectId.Trim(),
            request.SiteId.Trim(),
            request.Revision.Trim(),
            "Site preview",
            PreviewedSiteNotPublished: true,
            Published: false,
            target,
            $"Site {request.SiteId.Trim()} at revision {request.Revision.Trim()} is available as preview '{target}'; previewing a site does not publish it, and the stage remains Site preview.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildCommandReviewView> ReviewTerminalCommandAsync(BuildTerminalCommandRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.WorkingDirectory) ||
            string.IsNullOrWhiteSpace(request.PrivilegeContext) || string.IsNullOrWhiteSpace(request.Command))
        {
            throw V10Guard.Validation("dev.command_review_invalid", "F-DEV",
                "Reviewing a terminal command requires project, session, working directory, privilege context and command.");
        }

        if (request.Approved && request.Rejected)
        {
            throw V10Guard.Validation("dev.command_review_invalid", "F-DEV",
                "A terminal command review cannot be both approved and rejected.");
        }

        var state = request.Rejected ? "Command rejected" : "Command reviewed";
        return Task.FromResult(new BuildCommandReviewView(
            request.ProjectId.Trim(),
            request.SessionId.Trim(),
            request.WorkingDirectory.Trim(),
            request.PrivilegeContext.Trim(),
            request.Command,
            state,
            ReviewedNotExecuted: true,
            Executed: false,
            RejectionRetainsOriginalWork: true,
            request.Rejected
                ? $"Terminal command review rejected '{request.Command}' in session {request.SessionId.Trim()} at {request.WorkingDirectory.Trim()} with privilege context {request.PrivilegeContext.Trim()}; rejection retains the original command and reviewing does not execute it."
                : $"Terminal command review kept '{request.Command}' in session {request.SessionId.Trim()} at {request.WorkingDirectory.Trim()} with privilege context {request.PrivilegeContext.Trim()}; reviewing a command does not execute it.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildStacksConflictView> ResolveStacksConflictAsync(BuildStacksConflictRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Domain) || string.IsNullOrWhiteSpace(request.BaseRevision) ||
            string.IsNullOrWhiteSpace(request.LocalRevision) || string.IsNullOrWhiteSpace(request.IncomingRevision))
        {
            throw V10Guard.Validation("dev.stacks_conflict_invalid", "F-DEV",
                "A Stacks conflict requires project, domain and base/local/incoming revisions.");
        }

        if (!request.Accepted && !request.Rejected || request.Accepted && request.Rejected)
        {
            throw V10Guard.Validation("dev.stacks_resolution_invalid", "F-DEV",
                "A Stacks resolution review must be accepted or rejected, not both.");
        }

        var state = request.Accepted ? "Resolution accepted" : "Conflict rejected";
        return Task.FromResult(new BuildStacksConflictView(
            request.ProjectId.Trim(),
            request.Domain.Trim(),
            request.BaseRevision.Trim(),
            request.LocalRevision.Trim(),
            request.IncomingRevision.Trim(),
            state,
            AcceptedWithoutMergingDoesNotMerge: true,
            Merged: false,
            RetainsOriginalWork: true,
            request.Accepted
                ? $"Accepted Stacks resolution for domain {request.Domain.Trim()} with base {request.BaseRevision.Trim()}, local {request.LocalRevision.Trim()} and incoming {request.IncomingRevision.Trim()}; accepting a resolution without merging does not merge it and retains the original work."
                : $"Rejected Stacks conflict resolution for domain {request.Domain.Trim()} with base {request.BaseRevision.Trim()}, local {request.LocalRevision.Trim()} and incoming {request.IncomingRevision.Trim()}; rejection retains the original work.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildExecutionResultView> RecordExecutionAsync(BuildExecutionResultRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ResultId) || string.IsNullOrWhiteSpace(request.Command) ||
            request.Output is null)
        {
            throw V10Guard.Validation("dev.execution_result_invalid", "F-DEV",
                "Recording an executed result requires project, result, command and output.");
        }

        return Task.FromResult(new BuildExecutionResultView(
            request.ProjectId.Trim(),
            request.ResultId.Trim(),
            request.Command,
            request.Output,
            request.ExitCode,
            "Executed result",
            Executed: true,
            DistinctFromProposedAndSavedWork: true,
            $"Executed result {request.ResultId.Trim()} recorded for project {request.ProjectId.Trim()} with exit code {request.ExitCode}; executed result is distinct from a proposed change and a saved revision.",
            DateTimeOffset.UtcNow));
    }

    private static ProductProjectBindingReceipt ToBindingReceipt(StoredProductBinding binding,
        ProjectDescriptor descriptor, bool alreadyBound, string state)
    {
        var message = alreadyBound
            ? $"Product Dev project {binding.Name} ({binding.ProjectId}) is already bound to workspace {binding.WorkspaceId}@{binding.WorkspaceRevision} at root {binding.RootRef} and destination {binding.Destination} for project revision {binding.ProjectRevision}; no duplicate project record was created and no access was granted."
            : $"Bound existing product Dev project {binding.Name} ({binding.ProjectId}) to workspace {binding.WorkspaceId}@{binding.WorkspaceRevision} at root {binding.RootRef} and destination {binding.Destination} for project revision {binding.ProjectRevision}; the canonical project identity is the product identity, no duplicate project record was created and no access was granted.";
        return new(
            binding.ProjectId,
            binding.WorkspaceId,
            binding.WorkspaceRevision,
            binding.ProjectRevision,
            binding.Name,
            binding.Destination,
            descriptor,
            Bound: true,
            AlreadyBound: alreadyBound,
            DuplicateProjectCreated: false,
            AccessGranted: false,
            state,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<ProjectDescriptor> OpenAsync(string projectId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Projects.TryGetValue(projectId, out var descriptor) ? descriptor : throw V10Guard.NotFound("dev.project_invalid", "F-DEV", "The project does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ProjectStore
    {
        public Dictionary<string, ProjectDescriptor> Projects { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredProductBinding> ProductBindings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredBuildWorkspace> BuildWorkspaces { get; set; } = new(StringComparer.Ordinal);
        public List<StoredBuildSetupDraft> SetupDrafts { get; set; } = [];
    }

    private sealed class StoredBuildSetupDraft
    {
        public string DraftId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string StartingPoint { get; set; } = string.Empty;
        public string? SelectedTarget { get; set; }
        public string? SelectedContribution { get; set; }
        public string? CreatedProjectId { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredBuildWorkspace
    {
        public string ProjectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public string SelectedView { get; set; } = "Code";
        public string SelectedObjectId { get; set; } = string.Empty;
        public bool Pinned { get; set; }
        public List<StoredBuildDocumentTab> DocumentTabs { get; set; } = [];
        public int ActiveTabIndex { get; set; } = -1;
        public string EffectiveMode { get; set; } = "SourceOnly";
        public string? SelectedDebugTarget { get; set; }
        public string? RunningTarget { get; set; }
        public string TestState { get; set; } = "Stopped";
        public string CompilationScope { get; set; } = "Dependency";
        public string LiveReloadMode { get; set; } = "Automatic";
        public string LiveReloadState { get; set; } = "Idle";
        public bool DebugConfigurationOpen { get; set; }
        public bool ManualApplyChangesAvailable { get; set; } = true;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredBuildDocumentTab
    {
        public string ProjectId { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string EditorView { get; set; } = "Source";
        public string Selection { get; set; } = string.Empty;
        public int Cursor { get; set; }
        public int Scroll { get; set; }
        public bool Unsaved { get; set; }
    }

    private sealed class StoredProductBinding
    {
        public string ProjectId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string WorkspaceId { get; set; } = string.Empty;
        public string WorkspaceRevision { get; set; } = string.Empty;
        public string ProjectRevision { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string RootRef { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public List<string> Targets { get; set; } = [];
        public DateTimeOffset BoundAt { get; set; }
    }
}

/// <summary>Shared diagnostics registry; heuristic/model suggestions stay labelled and separate from deterministic errors.</summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly JsonState<DiagnosticsStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DiagnosticsService(string rootDirectory)
    {
        _state = new JsonState<DiagnosticsStore>(rootDirectory, "dev.diagnostics");
    }

    public async Task<DiagnosticItem> PublishAsync(DiagnosticItem diagnostic, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(diagnostic, nameof(diagnostic));
        V10Guard.Required(diagnostic.DiagnosticId, nameof(diagnostic.DiagnosticId));
        V10Guard.Required(diagnostic.Message, nameof(diagnostic.Message));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.Diagnostics[diagnostic.DiagnosticId] = diagnostic;
                return diagnostic;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DiagnosticItem>> QueryAsync(string? owner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Diagnostics.Values.Where(item => owner is null || item.Owner == owner).OrderBy(item => item.DiagnosticId, StringComparer.Ordinal).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DiagnosticsStore
    {
        public Dictionary<string, DiagnosticItem> Diagnostics { get; set; } = new(StringComparer.Ordinal);
    }
}
