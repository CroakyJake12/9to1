using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Canonical shared integration package registry and discovery for
/// Actions, Skills and External App Connectors. Package manifests remain
/// read-only until explicitly reviewed; install, authentication, scopes,
/// assignment, enablement, updates/rollback and quarantine remain distinct
/// operations with truthful readiness indicators.</summary>
public sealed class IntegrationPackageService : IIntegrationPackageService
{
    private static readonly string[] PackageTypes = ["action", "skill", "external-app-connector"];
    private static readonly string[] PackageTypeLabels = ["Action package", "Skill", "External App Connector"];
    private static readonly string[] ItemKinds =
        ["action", "instruction", "app-surface", "connector-config", "resource", "script"];
    private static readonly string[] DiscoveryStates = ["available", "installed", "configured", "quarantined"];
    private static readonly string[] AssignmentScopes = ["Agent", "Assistant", "Research", "This conversation"];
    private static readonly string[] FailureKinds = ["integrity", "schema"];
    private static readonly string[] AttachCategories = ["actions", "skills"];
    private static readonly string[] CloseMethods = ["escape", "x"];
    private static readonly string[] SetupSteps =
        ["install", "authenticate", "configure", "enable", "authorise-scopes"];

    private readonly JsonState<IntegrationPackageStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IntegrationPackageService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<IntegrationPackageStore>(rootDirectory, "info.integration-packages");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<IntegrationPackageView> RegisterPackageAsync(IntegrationPackageRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.PackageId) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Description) ||
            string.IsNullOrWhiteSpace(request.PackageType) || string.IsNullOrWhiteSpace(request.Version) ||
            string.IsNullOrWhiteSpace(request.Author) || string.IsNullOrWhiteSpace(request.Origin) ||
            request.RequestedScopes is null || request.Items is null)
        {
            throw V10Guard.Validation("integration-package.invalid", "F-INFO",
                "A package manifest requires identity, name, description, type, version, author, origin, requested scopes and bundled items.");
        }

        var packageType = NormalizePackageType(request.PackageType);
        var requestedScopes = NormalizeScopes(request.RequestedScopes, "integration-package.invalid",
            "Package requested scopes must be non-empty and distinct.");
        var items = NormalizeItems(request.Items);
        ValidateTypeItems(packageType, items);
        var dependencies = NormalizeOptionalStrings(request.Dependencies, "integration-package.invalid",
            "Package dependencies must be non-empty when provided.");
        var validationResult = NormalizeValidationResult(request.ValidationResult);
        var packageId = request.PackageId.Trim();
        var quarantined = validationResult != "valid";
        StoredPackage? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Packages.ContainsKey(packageId))
                {
                    throw V10Guard.Conflict("integration-package.exists", "F-INFO",
                        "An integration package with this identity already exists.", ctx.TraceId);
                }

                var package = new StoredPackage
                {
                    PackageId = packageId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Name = request.Name.Trim(),
                    Description = request.Description.Trim(),
                    PackageType = packageType,
                    Version = request.Version.Trim(),
                    Author = request.Author.Trim(),
                    Origin = request.Origin.Trim(),
                    RequestedScopes = requestedScopes,
                    Items = items,
                    Dependencies = dependencies,
                    ValidationResult = validationResult,
                    Quarantined = quarantined,
                    QuarantineKind = quarantined ? "schema" : null,
                    QuarantineReason = quarantined ? "Manifest validation failed before installation." : null,
                    Message = quarantined
                        ? $"Registered package {packageId} as Quarantined because manifest validation failed; execution is disabled and active authorisation removed."
                        : $"Registered available package {packageId} ({LabelForType(packageType)}) version {request.Version.Trim()} with {items.Count} bundled item(s), provenance {request.Origin.Trim()} and requested scope(s) {string.Join(", ", requestedScopes)}; installation, authentication, assignment and authorisation remain separate operations.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                persisted.Packages[packageId] = package;
                return package;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("integration_package.registered", ctx, created!, created!.PackageId, ct).ConfigureAwait(false);
        return ToView(created!);
    }

    public async Task<IntegrationPackageView> OpenPackageAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        return ToView(await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<IntegrationPackageListView> ListPackagesAsync(IntegrationPackageFilter? filter,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var search = string.IsNullOrWhiteSpace(filter?.Search) ? null : filter!.Search!.Trim();
        var typeFilter = string.IsNullOrWhiteSpace(filter?.PackageType)
            ? null
            : NormalizePackageType(filter!.PackageType!);
        var stateFilter = NormalizeStateFilter(filter?.State);
        var owned = await ReadOwnedListAsync(ctx, ct).ConfigureAwait(false);
        var filtered = owned
            .Where(package => typeFilter is null || package.PackageType == typeFilter)
            .Where(package => stateFilter is null || DiscoveryStateOf(package) == stateFilter)
            .Where(package => search is null || Matches(package, search))
            .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(package => package.PackageId, StringComparer.Ordinal)
            .Select(package => ToView(package))
            .ToArray();
        var message = search is null && typeFilter is null && stateFilter is null
            ? $"Package registry shows all {filtered.Length} package(s) with name, description, type, version, installed/enabled/authentication/authorisation state, assignment, origin and any update."
            : $"Package registry filtered to {filtered.Length} of {owned.Length} package(s) using search '{search ?? "(none)"}', package type '{LabelForType(typeFilter) ?? "(all)"}' and state '{stateFilter ?? "(all)"}' without changing any package.";
        return new(
            ctx.Principal.PrincipalId,
            filtered,
            owned.Length,
            filtered.Length,
            search,
            typeFilter is null ? null : LabelForType(typeFilter),
            stateFilter,
            Layout,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationDiscoveryView> OpenDiscoveryAsync(IntegrationDiscoveryFilter? filter,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var categoryType = string.IsNullOrWhiteSpace(filter?.Category)
            ? null
            : NormalizeDiscoveryCategory(filter!.Category!);
        var search = string.IsNullOrWhiteSpace(filter?.Search) ? null : filter!.Search!.Trim();
        var stateFilter = NormalizeStateFilter(filter?.State);
        var owned = await ReadOwnedListAsync(ctx, ct).ConfigureAwait(false);
        var filtered = owned
            .Where(package => categoryType is null || package.PackageType == categoryType)
            .Where(package => stateFilter is null || DiscoveryStateOf(package) == stateFilter)
            .Where(package => search is null || Matches(package, search))
            .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(package => package.PackageId, StringComparer.Ordinal)
            .Select(package => ToView(package))
            .ToArray();
        var category = categoryType is null ? null : LabelForType(categoryType);
        var routes = new[]
        {
            new IntegrationEntryRouteView("Attach", "Actions", "Attach filtered to available Actions", "integration package detail"),
            new IntegrationEntryRouteView("Settings", "Actions package registry", "Package registry filtered to Actions", "package registry detail"),
            new IntegrationEntryRouteView("Task management", "External App Connectors", "External App Connector filtered view", "External App Connector detail")
        };
        var message =
            $"Shared integration discovery presents current Actions, Skills and External App Connectors with shared package provenance and guided setup steps ({string.Join(", ", SetupSteps)}); each step is separate and none implies another. Showing {filtered.Length} of {owned.Length} package(s). MCP transport remains configuration within its connector detail, never a second discovery surface or action registry; model providers are not merged into External App Connectors.";
        return new(
            ctx.Principal.PrincipalId,
            ["Action", "Skill", "External App Connector"],
            filtered,
            owned.Length,
            filtered.Length,
            category,
            search,
            stateFilter,
            SetupSteps,
            EachSetupStepSeparate: true,
            InstallImpliesEnable: false,
            InstallImpliesAuthentication: false,
            InstallImpliesAssignment: false,
            InstallImpliesAuthorisation: false,
            SecureCredentialField: true,
            CredentialPlaintextShown: false,
            McpTransportIsOnlyConnectorDetail: true,
            McpIsSecondDiscoverySurface: false,
            McpIsSecondActionRegistry: false,
            ModelProvidersMergedIntoConnectors: false,
            SharedPackageProvenance: true,
            routes,
            "shared-discovery: categories, search and state filters with shared provenance and guided setup",
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationPackageView> InstallPackageAsync(string packageId, string expectedVersion,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (string.IsNullOrWhiteSpace(expectedVersion))
        {
            throw V10Guard.Validation("integration-package.version_required", "F-INFO",
                "Installing a reviewed package requires the displayed version.");
        }

        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (package.Installed)
            {
                throw V10Guard.Conflict("integration-package.already_installed", "F-INFO",
                    "The package is already installed.", ctx.TraceId);
            }

            if (package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                    "A quarantined package cannot be installed; replace and validate the manifest first.", ctx.TraceId);
            }

            if (!string.Equals(package.Version, expectedVersion.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("integration-package.version_mismatch", "F-INFO",
                    $"The reviewed package is version {package.Version}, not {expectedVersion.Trim()}; refresh the manifest before installing.", ctx.TraceId);
            }

            package.Installed = true;
            package.InstalledVersion = package.Version;
            package.ActiveVersion = package.Version;
            package.Enabled = false;
            package.Authenticated = false;
            package.AuthorisedScopes = [];
            package.AssignedScopes = [];
            package.CredentialRef = null;
            package.Message =
                $"Installed reviewed package {package.PackageId} version {package.Version} without silently enabling it, connecting credentials, assigning it or authorising its requested scopes; the manifest remains inspectable.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.installed", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> SetEnabledAsync(string packageId, bool enabled,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (!package.Installed)
            {
                throw V10Guard.Conflict("integration-package.not_installed", "F-INFO",
                    "Only an installed package can be enabled or disabled.", ctx.TraceId);
            }

            if (enabled && package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                    "A quarantined package must pass replacement validation before it can be enabled again.", ctx.TraceId);
            }

            package.Enabled = enabled;
            package.Message = enabled
                ? $"Enabled package {package.PackageId} independently; authentication, assignment and scope authorisation remain separate, and the package is callable only when all required states, the current context and the action's existing permission allow it."
                : $"Disabled package {package.PackageId}; execution is unavailable without changing its installation, authentication, assignment or scopes.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync(enabled ? "integration_package.enabled" : "integration_package.disabled", ctx,
            updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> ConnectCredentialAsync(string packageId,
        string credentialReference, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (string.IsNullOrWhiteSpace(credentialReference) ||
            !credentialReference.Trim().StartsWith("credential:", StringComparison.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("integration-package.credential_reference_invalid", "F-INFO",
                "Credentials are referenced from credential storage; the form does not accept or display a plaintext secret.");
        }

        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (!package.Installed)
            {
                throw V10Guard.Conflict("integration-package.not_installed", "F-INFO",
                    "A package must be installed before its authentication connection is saved.", ctx.TraceId);
            }

            package.Authenticated = true;
            package.CredentialRef = credentialReference.Trim();
            package.Message =
                $"Authentication connection saved for package {package.PackageId} using credential storage reference {package.CredentialRef}; the plaintext secret is not displayed and enablement, assignment and scope authorisation remain separate.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.authenticated", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> AuthoriseScopesAsync(string packageId,
        IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (scopes is null || scopes.Count == 0 || scopes.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("integration-package.scope_invalid", "F-INFO",
                "Authorising reviewed scopes requires at least one explicit scope.");
        }

        var reviewedScopes = Distinct(scopes.Select(scope => scope.Trim()));
        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (!package.Installed)
            {
                throw V10Guard.Conflict("integration-package.not_installed", "F-INFO",
                    "A package must be installed before reviewed scopes can be authorised.", ctx.TraceId);
            }

            if (reviewedScopes.Any(scope => !package.RequestedScopes.Contains(scope, StringComparer.Ordinal)))
            {
                throw V10Guard.Validation("integration-package.scope_not_requested", "F-INFO",
                    "Every authorised scope must be one of the package's reviewed requested scopes.");
            }

            package.AuthorisedScopes = reviewedScopes;
            package.Message =
                $"Authorised reviewed scope(s) {string.Join(", ", reviewedScopes)} for package {package.PackageId}; enablement, authentication, assignment and installation remain independent states.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.scopes_authorised", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> SaveAssignmentAsync(string packageId,
        IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (scopes is null)
        {
            throw V10Guard.Validation("integration-package.assignment_scope_invalid", "F-INFO",
                "Assignment selections must be an explicit list of Agent, Assistant, Research and This conversation.");
        }

        var selected = new List<string>();
        foreach (var scope in scopes)
        {
            if (string.IsNullOrWhiteSpace(scope))
            {
                throw V10Guard.Validation("integration-package.assignment_scope_invalid", "F-INFO",
                    "Assignment scopes must name Agent, Assistant, Research or This conversation.");
            }

            var match = AssignmentScopes.FirstOrDefault(value =>
                string.Equals(value, scope.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                throw V10Guard.Validation("integration-package.assignment_scope_invalid", "F-INFO",
                    "Assignment selections are limited to Agent, Assistant, Research and This conversation.");
            }

            if (!selected.Contains(match, StringComparer.Ordinal))
            {
                selected.Add(match);
            }
        }

        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            package.AssignedScopes = selected;
            package.Message = selected.Count == 0
                ? $"Cleared saved assignment for package {package.PackageId}; no access was widened."
                : $"Saved independent assignment of package {package.PackageId} to {string.Join(", ", selected)}; assignment itself does not widen access and the package still requires its other states and the action's existing permission.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.assignment_saved", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> StageUpdateAsync(string packageId,
        IntegrationPackageUpdateStageRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (request is null || string.IsNullOrWhiteSpace(request.Version) ||
            request.AdditionalScopes is null || request.AdditionalScopes.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("integration-package.update_invalid", "F-INFO",
                "Staging an update requires the proposed version and any additional requested scopes.");
        }

        var version = request.Version.Trim();
        var additionalScopes = Distinct(request.AdditionalScopes.Select(scope => scope.Trim()));
        var validation = NormalizeValidationResult(request.ValidationResult);
        if (validation != "valid")
        {
            throw V10Guard.Validation("integration-package.update_invalid", "F-INFO",
                "A staged update must pass validation before it can be applied.");
        }

        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (!package.Installed)
            {
                throw V10Guard.Conflict("integration-package.not_installed", "F-INFO",
                    "Only an installed package can stage an update.", ctx.TraceId);
            }

            if (package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                    "A quarantined package cannot stage an update until its replacement is validated.", ctx.TraceId);
            }

            if (package.StagedVersion is not null)
            {
                throw V10Guard.Conflict("integration-package.update_already_staged", "F-INFO",
                    "A staged update is already awaiting review.", ctx.TraceId);
            }

            if (string.Equals(version, package.InstalledVersion, StringComparison.Ordinal))
            {
                throw V10Guard.Validation("integration-package.update_version_invalid", "F-INFO",
                    "A staged update version must differ from the installed version.");
            }

            if (additionalScopes.Any(scope => package.RequestedScopes.Contains(scope, StringComparer.Ordinal)))
            {
                throw V10Guard.Validation("integration-package.update_scope_invalid", "F-INFO",
                    "Additional requested scopes must be new scopes that were not previously requested.");
            }

            package.StagedVersion = version;
            package.StagedValidationResult = validation;
            package.StagedAdditionalScopes = additionalScopes;
            package.StagedUpdateState = "staged";
            package.UpdateAvailable = true;
            package.UpdateVersion = version;
            package.Message =
                $"Staged version {version} for package {package.PackageId} while installed version {package.InstalledVersion} remains active; staged update review shows {package.InstalledVersion} to {version} and {additionalScopes.Count} additional requested scope(s); the installed version remains available for rollback after apply.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.update_staged", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> OpenUpdateReviewAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        var package = await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false);
        if (package.StagedVersion is null)
        {
            throw V10Guard.Conflict("integration-package.update_not_staged", "F-INFO",
                "No staged update is available for review.", ctx.TraceId);
        }

        return ToView(package, includeUpdateReview: true);
    }

    public async Task<IntegrationPackageView> ApplyUpdateAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                    "A quarantined package cannot apply an update.", ctx.TraceId);
            }

            if (package.StagedVersion is null || package.StagedUpdateState != "staged")
            {
                throw V10Guard.Conflict("integration-package.update_not_staged", "F-INFO",
                    "Applying an update requires a reviewed staged version.", ctx.TraceId);
            }

            var previousVersion = package.InstalledVersion ?? package.Version;
            var previousRequested = package.RequestedScopes.ToList();
            var previousAuthorised = package.AuthorisedScopes.ToList();
            var additional = package.StagedAdditionalScopes.ToList();
            var newVersion = package.StagedVersion;
            package.RetainedRollbackVersion = previousVersion;
            package.RollbackRequestedScopes = previousRequested;
            package.RollbackAuthorisedScopes = previousAuthorised;
            package.Version = newVersion;
            package.InstalledVersion = newVersion;
            package.ActiveVersion = newVersion;
            package.RequestedScopes = Distinct(previousRequested.Concat(additional));
            package.AuthorisedScopes = previousAuthorised
                .Where(scope => !additional.Contains(scope, StringComparer.Ordinal)).ToList();
            package.StagedVersion = null;
            package.StagedValidationResult = null;
            package.StagedAdditionalScopes = [];
            package.StagedUpdateState = null;
            package.UpdateAvailable = false;
            package.UpdateVersion = null;
            package.Message = additional.Count == 0
                ? $"Applied reviewed update {previousVersion} to {newVersion}; the previous version {previousVersion} remains available for rollback and existing authorised scopes remain visible."
                : $"Applied reviewed update {previousVersion} to {newVersion}; newly requested scope(s) {string.Join(", ", additional)} are not inherited from prior authorisation and require authorisation; the previous version {previousVersion} remains available for rollback.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.update_applied", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> RollbackUpdateAsync(string packageId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                    "A quarantined package cannot roll back an update.", ctx.TraceId);
            }

            if (package.RetainedRollbackVersion is null)
            {
                throw V10Guard.Conflict("integration-package.rollback_unavailable", "F-INFO",
                    "No retained previous version is available to roll back to.", ctx.TraceId);
            }

            var rolledBackFrom = package.InstalledVersion ?? package.Version;
            var retained = package.RetainedRollbackVersion;
            var newerScopes = package.RequestedScopes
                .Where(scope => !package.RollbackRequestedScopes.Contains(scope, StringComparer.Ordinal)).ToArray();
            package.Version = retained;
            package.InstalledVersion = retained;
            package.ActiveVersion = retained;
            package.RequestedScopes = package.RollbackRequestedScopes.ToList();
            package.AuthorisedScopes = package.RollbackAuthorisedScopes.ToList();
            package.RetainedRollbackVersion = null;
            package.RollbackRequestedScopes = [];
            package.RollbackAuthorisedScopes = [];
            package.UpdateAvailable = false;
            package.UpdateVersion = null;
            package.StagedVersion = null;
            package.StagedUpdateState = null;
            package.StagedValidationResult = null;
            package.StagedAdditionalScopes = [];
            package.Message =
                $"Rolled back package {package.PackageId} from {rolledBackFrom} to retained version {retained}; resulting version {retained} and scopes {string.Join(", ", package.RequestedScopes)} remain visible" +
                (newerScopes.Length == 0 ? "." : $"; newer requested scope(s) {string.Join(", ", newerScopes)} are no longer present.");
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.update_rolled_back", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> FailPackageAsync(string packageId, string kind, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        var failureKind = FailureKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (failureKind is null)
        {
            throw V10Guard.Validation("integration-package.quarantine_kind_invalid", "F-INFO",
                "A package quarantine failure must be an integrity or schema failure.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw V10Guard.Validation("integration-package.quarantine_reason_required", "F-INFO",
                "A quarantined package must retain its failure reason.");
        }

        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            package.Quarantined = true;
            package.QuarantineKind = failureKind;
            package.QuarantineReason = $"{TitleCase(failureKind)} failure: {reason.Trim()}";
            package.Enabled = false;
            package.AuthorisedScopes = [];
            package.Message =
                $"Package {package.PackageId} is Quarantined after a {failureKind} failure: {reason.Trim()}; execution is disabled and active authorisation was removed, while the manifest and failure remain inspectable. A valid replacement must pass validation before it can be enabled again.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.quarantined", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageView> ReplaceQuarantinedPackageAsync(string packageId,
        IntegrationPackageReplacementRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        if (request is null || string.IsNullOrWhiteSpace(request.Version) ||
            string.IsNullOrWhiteSpace(request.ValidationResult) || request.Items is null)
        {
            throw V10Guard.Validation("integration-package.replacement_invalid", "F-INFO",
                "A replacement quarantined package requires version, validation result and bundled items.");
        }

        var current = await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false);
        if (!current.Quarantined)
        {
            throw V10Guard.Conflict("integration-package.not_quarantined", "F-INFO",
                "Only a quarantined package can be replaced through quarantine validation.", ctx.TraceId);
        }

        var validation = NormalizeValidationResult(request.ValidationResult);
        if (validation != "valid")
        {
            throw V10Guard.Validation("integration-package.replacement_invalid", "F-INFO",
                "A replacement must pass manifest validation before it can be enabled again; the package remains Quarantined.");
        }

        var items = NormalizeItems(request.Items);
        ValidateTypeItems(current.PackageType, items);
        var dependencies = request.Dependencies is null
            ? current.Dependencies.ToList()
            : NormalizeOptionalStrings(request.Dependencies, "integration-package.replacement_invalid",
                "Replacement dependencies must be non-empty when provided.");
        var requestedScopes = request.RequestedScopes is null
            ? current.RequestedScopes.ToList()
            : NormalizeScopes(request.RequestedScopes, "integration-package.replacement_invalid",
                "Replacement requested scopes must be non-empty and distinct.");
        var updated = await MutateOwnedAsync(packageId.Trim(), ctx, package =>
        {
            if (!package.Quarantined)
            {
                throw V10Guard.Conflict("integration-package.not_quarantined", "F-INFO",
                    "Only a quarantined package can be replaced through quarantine validation.", ctx.TraceId);
            }

            var version = request.Version.Trim();
            package.Version = version;
            package.InstalledVersion = version;
            package.ActiveVersion = version;
            package.Items = items;
            package.Dependencies = dependencies;
            package.RequestedScopes = requestedScopes;
            package.ValidationResult = "valid";
            package.Quarantined = false;
            package.QuarantineKind = null;
            package.QuarantineReason = null;
            package.Enabled = false;
            package.AuthorisedScopes = [];
            package.RetainedRollbackVersion = null;
            package.RollbackRequestedScopes = [];
            package.RollbackAuthorisedScopes = [];
            package.StagedVersion = null;
            package.StagedUpdateState = null;
            package.StagedValidationResult = null;
            package.StagedAdditionalScopes = [];
            package.UpdateAvailable = false;
            package.UpdateVersion = null;
            package.Message =
                $"Replacement version {version} passed manifest validation and cleared quarantine; the package remains disabled until explicitly enabled again, authorisation was removed, and the validated manifest/items remain inspectable.";
            package.UpdatedAt = DateTimeOffset.UtcNow;
            return package;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_package.replaced_and_validated", ctx, updated, updated.PackageId, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<IntegrationPackageCallableView> CheckCallableAsync(string packageId,
        string contextLabel, string capabilityId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        V10Guard.Required(contextLabel, nameof(contextLabel));
        V10Guard.Required(capabilityId, nameof(capabilityId));
        var package = await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false);
        var context = contextLabel.Trim();
        var reasons = new List<string>();
        if (!package.Installed)
        {
            reasons.Add("not-installed");
        }

        if (!package.Enabled)
        {
            reasons.Add("not-enabled");
        }

        if (!package.Authenticated)
        {
            reasons.Add("not-authenticated");
        }

        if (package.Quarantined)
        {
            reasons.Add("quarantined");
        }

        if (!IsAuthorised(package))
        {
            reasons.Add("scopes-not-authorised");
        }

        var assigned = package.AssignedScopes.Contains(context, StringComparer.OrdinalIgnoreCase);
        if (!assigned)
        {
            reasons.Add("current-context-not-assigned");
        }

        var target = new ResourceRef(package.PackageId, "F-INTEGRATION", "integration-package");
        var decision = await _permissions.EvaluateAsync(new AuthorizationRequest(
            ctx.Principal,
            ctx.SessionId,
            capabilityId.Trim(),
            V10Contract.Version,
            target,
            ctx.Scope,
            ["use"],
            EffectClass.LocalWrite,
            Purpose: "integration-package-callable",
            Risk: RiskClass.Low), ctx, ct).ConfigureAwait(false);
        var permissionAllowed = decision.Kind == PolicyDecisionKind.Allow;
        if (!permissionAllowed)
        {
            reasons.Add($"permission-denied:{decision.ReasonCode}");
        }

        var callable = reasons.Count == 0;
        var message = callable
            ? $"Package {package.PackageId} is callable in context '{context}' for capability '{capabilityId.Trim()}'; required states, current-context assignment and the action's existing permission allow it. The check executed nothing and granted no permission."
            : $"Package {package.PackageId} is not callable in context '{context}' for capability '{capabilityId.Trim()}': blocked by {string.Join(", ", reasons)}; existing action permission {(permissionAllowed ? "allows" : "does not allow")} the action. No tool was executed and no permission was granted.";
        await AuditAsync("integration_package.callable_checked", ctx, package,
            callable ? "callable" : "blocked", ct).ConfigureAwait(false);
        return new(
            package.PackageId,
            context,
            capabilityId.Trim(),
            callable,
            reasons,
            package.Installed,
            package.Enabled,
            package.Authenticated,
            IsAuthorised(package),
            assigned,
            package.Quarantined,
            decision.DecisionId,
            decision.ReasonCode,
            permissionAllowed,
            Executed: false,
            GrantsPermission: false,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationActionAttachmentView> AttachActionAsync(string packageId, string itemId,
        string contextId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        V10Guard.Required(itemId, nameof(itemId));
        V10Guard.Required(contextId, nameof(contextId));
        var package = await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false);
        if (package.Quarantined)
        {
            throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                "A quarantined package cannot make its actions available until a validated replacement is installed.", ctx.TraceId);
        }

        if (package.PackageType != "action")
        {
            throw V10Guard.Validation("integration-package.not_action_package", "F-INFO",
                "Attaching an Action requires an Action package.");
        }

        var item = package.Items.FirstOrDefault(candidate =>
            string.Equals(candidate.Kind, "action", StringComparison.Ordinal) &&
            string.Equals(candidate.ItemId, itemId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("integration-package.action_not_found", "F-INFO",
                "The requested Action is not bundled in this package manifest.");
        await AuditAsync("integration_package.action_attached", ctx, package, item.ItemId, ct).ConfigureAwait(false);
        var inline = InlineActionReference(package.PackageId, item.ItemId);
        return new(
            package.PackageId,
            package.PrincipalId,
            item.ItemId,
            contextId.Trim(),
            inline,
            AvailableInContext: true,
            Executed: false,
            GrantsPermission: false,
            item.Authority,
            $"Action {item.ItemId} from package {package.PackageId} is available in context {contextId.Trim()} through Attach; attaching does not execute the tool or grant additional permission, and the action's existing permission policy remains '{item.Authority}'.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationNavigationView> OpenNavigationAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await Task.CompletedTask;
        var attachRows = new[]
        {
            new IntegrationAttachRowView("files", "Files", "folder", 1, false, "folder", "chevron-right", true, false, false, "Attach Files sits above Skills and Controls."),
            new IntegrationAttachRowView("skills", "Skills", "open-book", 2, false, "open-book", "chevron-right", true, false, false, "Attach Skills sits directly below Files and above Controls."),
            new IntegrationAttachRowView("controls", "Controls", "sliders", 3, false, "sliders", "chevron-right", true, false, false, "Controls sits below Skills and above Actions, with three horizontal slider tracks on the left and a disclosure chevron on the right."),
            new IntegrationAttachRowView("actions", "Actions", "plug", 4, true, "plug", "chevron-right", true, false, false, "Actions is the full-width row between Controls and Specialists, with an outlined two-prong plug on the left and a downward chevron at the far right."),
            new IntegrationAttachRowView("specialists", "Specialists", "star", 5, false, "star", "chevron-right", true, false, false, "Attach Specialists sits below Actions.")
        };
        var managementRows = new[]
        {
            new IntegrationAttachRowView("delegated-work", "Delegated work", "users", 1, false, "users", null, true, false, false, "Delegated work sits above Actions & Skills."),
            new IntegrationAttachRowView("actions-skills", "Actions & Skills", "parcel-box", 2, false, "parcel-box", null, true, false, false, "Actions & Skills uses an outlined parcel-box icon and sits below Delegated work and above External App Connectors."),
            new IntegrationAttachRowView("external-app-connectors", "External App Connectors", "plug", 3, false, "plug", null, true, false, false, "External App Connectors uses an outlined plug and sits below Actions & Skills.")
        };
        return new(
            attachRows,
            managementRows,
            AttachMenuOpen: true,
            SidebarOpen: true,
            EntryRowsVisible: true,
            CloseControlLabel: "Close Attach",
            CloseControlIcon: "x",
            "Attach Actions and Skills rows and management sidebar rows remain visible while their containing menu or sidebar is open; Actions sits between Controls and Specialists, Skills sits below Files and above Controls, and Actions & Skills sits below Delegated work and above External App Connectors.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationAttachSearchView> SearchAttachAsync(IntegrationAttachSearchRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Category))
        {
            throw V10Guard.Validation("integration-attach.category_invalid", "F-INFO",
                "Attach search requires an Actions or Skills category.");
        }

        var category = AttachCategories.FirstOrDefault(value =>
            string.Equals(value, request.Category.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("integration-attach.category_invalid", "F-INFO",
                "Attach search category must be Actions or Skills.");
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw V10Guard.Validation("integration-attach.query_invalid", "F-INFO",
                "Attach search requires the newly entered query.");
        }

        var query = request.Query.Trim();
        var owned = await ReadOwnedListAsync(ctx, ct).ConfigureAwait(false);
        var results = new List<IntegrationAttachSearchItemView>();
        foreach (var package in owned.Where(package => !package.Quarantined))
        {
            if (category == "actions" && package.PackageType == "action")
            {
                foreach (var item in package.Items.Where(item => item.Kind == "action"))
                {
                    if (!Matches(item.Label, query) && !Matches(item.ItemId, query) &&
                        !Matches(package.Name, query) && !Matches(package.PackageId, query) &&
                        !Matches(item.Schema, query))
                    {
                        continue;
                    }

                    results.Add(new IntegrationAttachSearchItemView(
                        package.PackageId, item.ItemId, package.PackageType, "action", category,
                        item.Label, "plug", IconBeforeLabel: true,
                        InlineActionReference(package.PackageId, item.ItemId), item.Schema, item.Authority));
                }
            }
            else if (category == "skills" && package.PackageType == "skill")
            {
                var matches = Matches(package.Name, query) || Matches(package.Description, query) ||
                    Matches(package.PackageId, query) ||
                    package.Items.Any(item => Matches(item.Label, query) || Matches(item.ItemId, query));
                if (matches)
                {
                    results.Add(new IntegrationAttachSearchItemView(
                        package.PackageId, package.PackageId, package.PackageType, "skill", category,
                        package.Name, "open-book", IconBeforeLabel: true,
                        $"@skill:{package.PackageId}", null, "instruction-only-no-permission"));
                }
            }
        }

        var ordered = results.OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.PackageId, StringComparer.Ordinal).ToArray();
        var section = category == "actions" ? "Actions" : "Skills";
        return new(
            category,
            query,
            ordered,
            section,
            SearchFieldPresent: false,
            RetainedCursor: true,
            ExistingDraftAndReferencesIntact: true,
            AddPlusOnRight: true,
            IconBeforeLabel: true,
            $"Search text is typed in the composer at the retained cursor; matching {section} results appear in the expanded section above Attach. The menu has no separate search field, and existing draft text and references remain intact.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationAttachSelectionView> SelectAttachResultAsync(string packageId, string itemId,
        IntegrationAttachSelectionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(packageId, nameof(packageId));
        V10Guard.Required(itemId, nameof(itemId));
        if (request is null || request.ExistingDraft is null || string.IsNullOrWhiteSpace(request.Query) ||
            request.QueryStart < 0 || request.QueryStart > request.ExistingDraft.Length ||
            request.QueryStart + request.Query.Length > request.ExistingDraft.Length ||
            !string.Equals(request.ExistingDraft.Substring(request.QueryStart, request.Query.Length),
                request.Query, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("integration-attach.selection_invalid", "F-INFO",
                "Selecting an Attach result requires the existing draft, the newly typed query at its exact position and the retained rest of the draft.");
        }

        var package = await ReadOwnedAsync(packageId.Trim(), ctx, ct).ConfigureAwait(false);
        if (package.Quarantined)
        {
            throw V10Guard.Conflict("integration-package.quarantined", "F-INFO",
                "A quarantined package cannot be attached until a validated replacement is installed.", ctx.TraceId);
        }

        string category;
        string kind;
        string inlineReference;
        string? existingPermission;
        if (package.PackageType == "action")
        {
            var item = package.Items.FirstOrDefault(candidate =>
                string.Equals(candidate.Kind, "action", StringComparison.Ordinal) &&
                string.Equals(candidate.ItemId, itemId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("integration-package.action_not_found", "F-INFO",
                    "The requested Action is not bundled in this package manifest.");
            category = "actions";
            kind = "action";
            inlineReference = InlineActionReference(package.PackageId, item.ItemId);
            existingPermission = item.Authority;
        }
        else if (package.PackageType == "skill")
        {
            if (!string.Equals(package.PackageId, itemId.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.NotFound("integration-package.skill_not_found", "F-INFO",
                    "The requested Skill is not this package's manifest.");
            }

            category = "skills";
            kind = "skill";
            inlineReference = $"@skill:{package.PackageId}";
            existingPermission = "instruction-only-no-permission";
        }
        else
        {
            throw V10Guard.Validation("integration-attach.result_kind_invalid", "F-INFO",
                "Attach results replace the query only with an Action inline reference or a Skill pill.");
        }

        var prefix = request.ExistingDraft[..request.QueryStart];
        var suffix = request.ExistingDraft[(request.QueryStart + request.Query.Length)..];
        var replaced = prefix + inlineReference + suffix;
        await AuditAsync("integration_package.attach_result_selected", ctx, package, itemId.Trim(), ct).ConfigureAwait(false);
        return new(
            package.PackageId,
            itemId.Trim(),
            category,
            kind,
            inlineReference,
            replaced,
            OnlyQueryReplaced: true,
            RetainedRestOfDraft: true,
            RetainedExistingReferences: true,
            AvailableInContext: true,
            Executed: false,
            GrantsPermission: false,
            existingPermission,
            $"Selected {(category == "actions" ? "Action" : "Skill")} result from package {package.PackageId} replaced only the newly typed query '{request.Query}' with its inline reference {inlineReference}; the rest of the draft and existing references remain intact, the item is available in context, and nothing was executed or granted permission.",
            DateTimeOffset.UtcNow);
    }

    public Task<IntegrationAttachCloseView> CloseAttachAsync(string closeMethod,
        IntegrationAttachCloseRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var method = CloseMethods.FirstOrDefault(value =>
            string.Equals(value, closeMethod?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (method is null)
        {
            throw V10Guard.Validation("integration-attach.close_method_invalid", "F-INFO",
                "Attach can be closed with Escape or the menu's X.");
        }

        if (request is null || request.TypedSearchText is null || request.ExistingDraft is null ||
            request.ExistingReferences is null)
        {
            throw V10Guard.Validation("integration-attach.close_invalid", "F-INFO",
                "Closing Attach requires the typed search text, existing draft and existing references to retain.");
        }

        var references = NormalizeOptionalStrings(request.ExistingReferences, "integration-attach.close_invalid",
            "Existing references must be non-empty when provided.");
        return Task.FromResult(new IntegrationAttachCloseView(
            method,
            Closed: true,
            request.TypedSearchText,
            request.ExistingDraft,
            references,
            $"Closed Attach via {method}; the typed search text, existing draft and existing references remain intact.",
            DateTimeOffset.UtcNow));
    }

    private static string NormalizePackageType(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-");
        var type = normalized switch
        {
            "action" or "action-package" => "action",
            "skill" or "skills" => "skill",
            "external-app-connector" or "external-app-connectors" => "external-app-connector",
            _ => null
        };
        return type ?? throw V10Guard.Validation("integration-package.type_invalid", "F-INFO",
            "Package type must be Action package, Skill or External App Connector; model providers are not External App Connectors and MCP compatibility transport is not a second package type.");
    }

    private static string NormalizeDiscoveryCategory(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-");
        var type = normalized switch
        {
            "action" or "actions" or "action-package" => "action",
            "skill" or "skills" => "skill",
            "external-app-connector" or "external-app-connectors" or "connector" or "connectors" => "external-app-connector",
            _ => null
        };
        return type ?? throw V10Guard.Validation("integration-discovery.category_invalid", "F-INFO",
            "Discovery categories are Action, Skill and External App Connector; model providers are not External App Connectors and MCP transport is not a second discovery surface.");
    }

    private static string? NormalizeStateFilter(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        var match = DiscoveryStates.FirstOrDefault(value =>
            string.Equals(value, state.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("integration-package.state_invalid", "F-INFO",
            "Package state filter must be available, installed, configured or quarantined.");
    }

    private static string LabelForType(string? type)
    {
        var index = Array.IndexOf(PackageTypes, type);
        return index >= 0 ? PackageTypeLabels[index] : type ?? string.Empty;
    }

    private static bool Matches(StoredPackage package, string search) =>
        Matches(package.Name, search) || Matches(package.Description, search) ||
        Matches(package.Origin, search) || Matches(package.Author, search) ||
        Matches(package.Version, search) || Matches(package.PackageId, search) ||
        package.RequestedScopes.Any(scope => Matches(scope, search)) ||
        package.Items.Any(item => Matches(item.Label, search) || Matches(item.ItemId, search) || Matches(item.Schema, search));

    private static bool Matches(string? value, string search) =>
        value is not null && value.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeValidationResult(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        if (normalized is not ("valid" or "invalid"))
        {
            throw V10Guard.Validation("integration-package.validation_invalid", "F-INFO",
                "Manifest validation result must be valid or invalid.");
        }

        return normalized;
    }

    private static List<string> NormalizeScopes(IReadOnlyList<string> scopes, string code, string message)
    {
        if (scopes is null || scopes.Count == 0 || scopes.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation(code, "F-INFO", message);
        }

        return Distinct(scopes.Select(scope => scope.Trim()));
    }

    private static List<string> NormalizeOptionalStrings(IReadOnlyList<string>? values, string code, string message)
    {
        if (values is null)
        {
            return [];
        }

        if (values.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation(code, "F-INFO", message);
        }

        return Distinct(values.Select(value => value.Trim()));
    }

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(seen.Add).ToList();
    }

    private static List<IntegrationPackageItem> NormalizeItems(IReadOnlyList<IntegrationPackageItem> items)
    {
        if (items is null || items.Count == 0)
        {
            throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                "A package manifest requires at least one bundled item, instruction, resource or connector configuration.");
        }

        var identities = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<IntegrationPackageItem>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Kind) || string.IsNullOrWhiteSpace(item.ItemId) ||
                string.IsNullOrWhiteSpace(item.Label) || string.IsNullOrWhiteSpace(item.Authority))
            {
                throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                    "Each bundled package item requires kind, identity, label and preserved authority.");
            }

            var kind = ItemKinds.FirstOrDefault(value =>
                string.Equals(value, item.Kind.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                    "Package items may be actions, instructions, app surfaces, connector configuration, resources or scripts without collapsing their authorities.");
            var itemId = item.ItemId.Trim();
            if (!identities.Add($"{kind}:{itemId}"))
            {
                throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                    "Bundled package items must have distinct kind and identity pairs.");
            }

            normalized.Add(new IntegrationPackageItem(kind, itemId, item.Label.Trim(),
                string.IsNullOrWhiteSpace(item.Schema) ? null : item.Schema.Trim(), item.Authority.Trim()));
        }

        return normalized;
    }

    private static void ValidateTypeItems(string packageType, IReadOnlyList<IntegrationPackageItem> items)
    {
        if (packageType == "action" && !items.Any(item => item.Kind == "action"))
        {
            throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                "An Action package must bundle at least one callable Action item.");
        }

        if (packageType == "skill" && !items.Any(item => item.Kind == "instruction"))
        {
            throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                "A Skill must bundle at least one instruction item.");
        }

        if (packageType == "external-app-connector" && !items.Any(item => item.Kind == "connector-config"))
        {
            throw V10Guard.Validation("integration-package.item_invalid", "F-INFO",
                "An External App Connector package must bundle its connector configuration item.");
        }
    }

    private static bool IsAuthorised(StoredPackage package) =>
        package.RequestedScopes.Count > 0 &&
        package.RequestedScopes.All(scope => package.AuthorisedScopes.Contains(scope, StringComparer.Ordinal));

    private static string DiscoveryStateOf(StoredPackage package)
    {
        if (package.Quarantined)
        {
            return "quarantined";
        }

        if (!package.Installed)
        {
            return "available";
        }

        return package.Enabled && package.Authenticated && IsAuthorised(package) &&
               package.AssignedScopes.Count > 0
            ? "configured"
            : "installed";
    }

    private static string LifecycleStateOf(StoredPackage package)
    {
        if (package.Quarantined)
        {
            return "Quarantined";
        }

        if (!package.Installed)
        {
            return "Available";
        }

        return package.Enabled && package.Authenticated && IsAuthorised(package) &&
               package.AssignedScopes.Count > 0
            ? "Configured"
            : "Installed";
    }

    private static string InlineActionReference(string packageId, string actionId) =>
        $"@action:{packageId}:{actionId}";

    private static string TitleCase(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static readonly IntegrationPackageLayoutView Layout = new(
        RegistryLayout: "rounded-thin-border-cards",
        RegistryTwoColumnsDesktop: true,
        RegistryOneColumnMobile: true,
        RegistryHeaderTitle: "External App Connectors",
        RegistryHeaderIcon: "plug",
        RegistryHeaderIconPosition: "upper-right",
        RegistryControlOrder: "search-packages,package-type,filter",
        CardLayout: "rounded-thin-bordered-card: name-top-left, description, type/version/installed-badges, lifecycle-badges, assignment, origin, inspect-package-lower-left",
        CardNameTopLeft: true,
        CardUpdateBadgeTopRight: true,
        CardRoundedThinBorder: true,
        CardDescriptionBadgeOrder: "description, type, version, installed-state, lifecycle-badges, assignment, origin",
        CardInspectLabel: "Inspect package",
        CardInspectIcon: "parcel-box",
        CardInspectPersistent: true,
        CardInspectPosition: "lower-left",
        PageHeaderBackLabel: "All packages",
        PageHeaderBackIcon: "arrow-left",
        PageHeaderBackPosition: "upper-right",
        ManifestColumnLayout: "wider-left: Manifest & provenance, Requested scopes, staged-update; narrower-right: Lifecycle, Assignment, Validation",
        ManifestSectionOrder: "Manifest & provenance, Requested scopes, Lifecycle, Assignment, Validation",
        ManifestLabelStyle: "small-muted-labels-above-values",
        ManifestHorizontalSeparators: true,
        InstallButtonPosition: "below-scope-list",
        InstallButtonEmphasis: "emphasised",
        InstallButtonIcon: "tray-down-arrow",
        InstallVisibleBelowScopeList: true,
        InstallEnables: false,
        InstallConnectsCredentials: false,
        InstallAssignsPackage: false,
        InstallAuthorisesScopes: false,
        LifecycleBadgeLayout: "small-rounded-status-badges-together-above-vertical-control-stack",
        LifecycleControlOrder: "enable-or-disable, authentication, stage-version, rollback",
        LifecycleControlsVisibleWithoutHover: true,
        EnableControlFirst: true,
        AuthenticationControlFollowsEnable: true,
        AuthoriseScopedPosition: "separately-below-requested-scopes-in-left-column",
        SaveAssignmentPosition: "immediately-below-assignment-checkboxes-in-right-column",
        AssignmentCardColumn: "right",
        AssignmentScopesLabel: "Available to these scopes",
        AssignmentCheckboxesVertical: true,
        AssignmentCheckboxSquareOnLeft: true,
        AssignmentControlsVisibleWhileCardOpen: true,
        SaveAssignmentVisibleBelowCheckboxes: true,
        QuarantinedBadgeInCardAndDetail: true,
        QuarantinedBadgeStyle: "rounded-state-badge",
        UpdateStageControlPosition: "below-enable-and-authentication-controls-in-lifecycle",
        UpdateRollbackControlPosition: "beneath-stage-version",
        StagedUpdateReviewCardPosition: "below-requested-scopes-in-left-column",
        StagedUpdateReviewCardOrder: "installed-to-staged-version-line, additional-requested-scopes-list",
        ApplyReviewedUpdateButtonPosition: "bottom-of-staged-update-review-card",
        ApplyReviewedUpdateButtonEmphasis: "emphasised",
        UpdateControlAvailabilityDependsOnUpdateOrRetained: true,
        UpdateControlsVisibleWithoutHover: true);

    private static IntegrationPackageView ToView(StoredPackage package, bool includeUpdateReview = false)
    {
        var authorised = IsAuthorised(package);
        var stateLabel = LifecycleStateOf(package);
        var discoveryState = DiscoveryStateOf(package);
        var assignedSummary = package.AssignedScopes.Count == 0
            ? "Unassigned"
            : "Assigned to " + string.Join(", ", package.AssignedScopes);
        var staged = package.StagedVersion is not null;
        var updateBadge = staged
            ? "Update available"
            : package.RetainedRollbackVersion is not null
                ? "Rollback available"
                : null;
        var skillType = package.PackageType == "skill";
        var availableSkill = skillType && package.Installed && package.Enabled && !package.Quarantined &&
            authorised && package.AssignedScopes.Count > 0 &&
            package.Items.Any(item => item.Kind == "instruction");
        return new(
            package.PackageId,
            package.PrincipalId,
            package.Name,
            package.Description,
            package.PackageType,
            LabelForType(package.PackageType),
            package.Version,
            package.InstalledVersion,
            package.ActiveVersion,
            package.StagedVersion,
            package.RetainedRollbackVersion,
            package.Installed,
            package.Enabled,
            package.Authenticated,
            authorised,
            package.Quarantined,
            package.QuarantineReason,
            package.QuarantineKind,
            package.Quarantined || !package.Installed || !package.Enabled,
            package.Origin,
            package.Author,
            package.ValidationResult,
            package.RequestedScopes.ToArray(),
            package.AuthorisedScopes.ToArray(),
            package.AssignedScopes.ToArray(),
            package.CredentialRef,
            CredentialFieldShowsPlaintext: false,
            SecureCredentialField: true,
            package.Items.ToArray(),
            package.Dependencies.ToArray(),
            UpdateAvailable: staged || package.UpdateAvailable,
            package.UpdateVersion,
            package.StagedUpdateState,
            package.StagedValidationResult,
            package.StagedAdditionalScopes.ToArray(),
            includeUpdateReview && staged
                ? package.InstalledVersion ?? package.Version
                : includeUpdateReview ? null : null,
            includeUpdateReview && staged
                ? package.StagedVersion
                : null,
            UpdateRollbackAvailable: package.RetainedRollbackVersion is not null,
            PreviousVersionRetainedForRollback: package.RetainedRollbackVersion is not null,
            stateLabel,
            stateLabel,
            discoveryState,
            package.Installed ? "Installed" : "Not installed",
            package.Enabled ? "Enabled" : "Disabled",
            package.Authenticated ? "Connected" : "Not connected",
            authorised ? "Authorised" : "Not authorised",
            assignedSummary,
            updateBadge,
            "description, type, version, installed-state, lifecycle-badges, assignment, origin",
            ViewingManifestExecutesContent: false,
            ManifestInspectionReadOnly: true,
            SkillInstructionsAreInstructionsOnly: skillType,
            SkillInstructionsGrantPermission: false,
            EnabledAndAssignedSkillAvailableWithinScope: availableSkill,
            Layout,
            SetupSteps,
            package.Message,
            package.UpdatedAt);
    }

    private async Task<StoredPackage> ReadOwnedAsync(string packageId, RequestContext ctx, CancellationToken ct)
    {
        var package = await _state.ReadAsync(persisted =>
            persisted.Packages.TryGetValue(packageId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (package is null || !string.Equals(package.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("integration-package.not_found", "F-INFO",
                "The integration package does not exist for this principal.");
        }

        return package;
    }

    private async Task<StoredPackage[]> ReadOwnedListAsync(RequestContext ctx, CancellationToken ct) =>
        await _state.ReadAsync(persisted => persisted.Packages.Values
            .Where(package => string.Equals(package.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .ToArray(), ct).ConfigureAwait(false);

    private async Task<StoredPackage> MutateOwnedAsync(string packageId, RequestContext ctx,
        Func<StoredPackage, StoredPackage> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Packages.TryGetValue(packageId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("integration-package.not_found", "F-INFO",
                        "The integration package does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Packages[packageId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredPackage package, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(package.PackageId, package.PrincipalId, "integration.package"),
                package.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class IntegrationPackageStore
    {
        public Dictionary<string, StoredPackage> Packages { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredPackage
    {
        public string PackageId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string PackageType { get; set; } = "action";
        public string Version { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Origin { get; set; } = string.Empty;
        public List<string> RequestedScopes { get; set; } = [];
        public List<IntegrationPackageItem> Items { get; set; } = [];
        public List<string> Dependencies { get; set; } = [];
        public string ValidationResult { get; set; } = "valid";
        public string? InstalledVersion { get; set; }
        public string? ActiveVersion { get; set; }
        public bool Installed { get; set; }
        public bool Enabled { get; set; }
        public bool Authenticated { get; set; }
        public List<string> AuthorisedScopes { get; set; } = [];
        public List<string> AssignedScopes { get; set; } = [];
        public string? CredentialRef { get; set; }
        public bool Quarantined { get; set; }
        public string? QuarantineKind { get; set; }
        public string? QuarantineReason { get; set; }
        public string? StagedVersion { get; set; }
        public string? StagedValidationResult { get; set; }
        public string? StagedUpdateState { get; set; }
        public List<string> StagedAdditionalScopes { get; set; } = [];
        public bool UpdateAvailable { get; set; }
        public string? UpdateVersion { get; set; }
        public string? RetainedRollbackVersion { get; set; }
        public List<string> RollbackRequestedScopes { get; set; } = [];
        public List<string> RollbackAuthorisedScopes { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
