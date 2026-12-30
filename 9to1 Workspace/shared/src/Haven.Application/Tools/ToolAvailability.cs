/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/ToolAvailability.cs, in the Application layer, which coordinates use cases through abstractions without owning platform details.
 * What: This file owns ToolRuntimeKind, ToolAvailabilityContext, ToolDefinitionSources, ToolAvailabilityPlan, ToolAvailabilityPlanner. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The implementation depends on interfaces so policy remains testable and platform-specific details can be replaced.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Lists the supported tool runtime kind values used to make state explicit and type-safe.
/// </summary>
public enum ToolRuntimeKind { Workspace, Computer, Browser, Automation, Mcp, Calendar, Plugin, NativeClock, Boards, Assignment, Platform }

/// <summary>
/// Represents tool availability context and keeps its related state and behavior together.
/// </summary>
public sealed record ToolAvailabilityContext(
    HavenMode Mode,
    string? WorkspaceRoot,
    IReadOnlyCollection<ActiveCapability> Capabilities,
    PermissionMode FilePermission,
    PermissionMode CommandPermission,
    PermissionMode BrowserPermission,
    bool IsWindowsHost,
    bool BrowserHostAvailable,
    bool BrowserInteractiveHostAvailable,
    bool AutomationHostAvailable)
{
    /// <summary>Discovery only. Set by the actual canonical Task composition when
    /// its registered workspace owner can issue an individual native write review.
    /// Ordinary callers retain the default false; this supplies no effect permission.</summary>
    public bool OriginalWorkspaceWriteReviewAvailable { get; init; }

    // The actual host must opt in only when it has the native clock execution owner.
    public bool NativeClockAvailable { get; init; }

    // The actual host opts in when native Boards tools are registered.
    public bool BoardsAvailable { get; init; }

    /// <summary>
    /// Reports whether existing workspace applies to the current state.
    /// </summary>
    public bool HasExistingWorkspace => !string.IsNullOrWhiteSpace(WorkspaceRoot) && Directory.Exists(WorkspaceRoot);
    /// <summary>
    /// Reports whether a capability is registered for this turn.
    /// </summary>
    public bool IsCapabilityActive(string key) =>
        Capabilities.Any(capability => capability.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Represents tool definition sources and keeps its related state and behavior together.
/// </summary>
public sealed record ToolDefinitionSources(
    IReadOnlyList<OllamaToolDefinition> Workspace,
    IReadOnlyList<OllamaToolDefinition> Computer,
    IReadOnlyList<OllamaToolDefinition> BrowserBackground,
    IReadOnlyList<OllamaToolDefinition> BrowserInteractive,
    IReadOnlyList<OllamaToolDefinition> Automation,
    IReadOnlyList<OllamaToolDefinition> ReusableTasks,
    IReadOnlyList<OllamaToolDefinition>? Mcp = null,
    IReadOnlyList<OllamaToolDefinition>? Calendar = null,
    IReadOnlyList<PluginToolBinding>? Plugins = null,
    IReadOnlyList<OllamaToolDefinition>? Boards = null,
    IReadOnlyList<OllamaToolDefinition>? Platform = null);

/// <summary>
/// Represents tool availability plan and keeps its related state and behavior together.
/// </summary>
public sealed class ToolAvailabilityPlan
{
    /// <summary>
    /// Stores capability keys whose availability depends on a concrete runtime.
    /// </summary>
    private static readonly HashSet<string> ContextualCapabilityKeys = new(StringComparer.OrdinalIgnoreCase)
    { "create-automation", "run-task", "edit-task", "browser-use", "computer-device-use", "run-tests", "web-search" };
    /// <summary>
    /// Stores routes locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly IReadOnlyDictionary<string, ToolRuntimeKind> _routes;
    /// <summary>
    /// Stores unavailable reasons locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly IReadOnlyDictionary<string, string> _unavailableReasons;
    /// <summary>
    /// Stores available contextual capability keys locally.
    /// </summary>
    private readonly IReadOnlySet<string> _availableContextualCapabilities;

    internal ToolAvailabilityPlan(IReadOnlyList<OllamaToolDefinition> definitions,
        IReadOnlyDictionary<string, ToolRuntimeKind> routes,
        IReadOnlyDictionary<string, string> unavailableReasons,
        IReadOnlySet<string> availableContextualCapabilities)
    {
        Definitions = definitions;
        _routes = routes;
        _unavailableReasons = unavailableReasons;
        _availableContextualCapabilities = availableContextualCapabilities;
    }

    /// <summary>
    /// Gets or updates definitions, the bindable or domain state represented by this property.
    /// </summary>
    public IReadOnlyList<OllamaToolDefinition> Definitions { get; }
    /// <summary>
    /// Reports whether runtime applies to the current state.
    /// </summary>
    public bool HasRuntime(ToolRuntimeKind runtime) => _routes.Values.Contains(runtime);
    /// <summary>
    /// Attempts to get runtime and reports the result without using failure for normal control flow.
    /// </summary>
    public bool TryGetRuntime(string toolName, out ToolRuntimeKind runtime) => _routes.TryGetValue(toolName, out runtime);
    /// <summary>
    /// Reports whether a registered capability has a concrete usable runtime.
    /// </summary>
    public bool IsCapabilityAvailable(string capabilityKey) =>
        !ContextualCapabilityKeys.Contains(capabilityKey) || _availableContextualCapabilities.Contains(capabilityKey);
    /// <summary>Observes keys registered by this SAME concrete runtime plan. This
    /// does not grant execution, model support or resource authority. Consumers must
    /// also intersect the current model-restricted definitions and actual source context.</summary>
    public bool HasOriginalAvailableRuntimeCapability(string capabilityKey)
    {
        ArgumentNullException.ThrowIfNull(capabilityKey);
        return _availableContextualCapabilities.Contains(capabilityKey);
    }
    /// <summary>
    /// Removes registered capabilities whose concrete runtimes are unavailable.
    /// </summary>
    public IReadOnlyCollection<ActiveCapability> FilterCapabilities(IReadOnlyCollection<ActiveCapability> capabilities) =>
        capabilities.Where(capability => IsCapabilityAvailable(capability.Key)).ToArray();
    /// <summary>
    /// Retrieves unavailable reason for the current operation.
    /// </summary>
    public string GetUnavailableReason(string toolName) => _unavailableReasons.TryGetValue(toolName, out var reason) ? reason : $"Tool '{toolName}' is not registered for this 9to1 pass.";

    /// <summary>
    /// Performs the restrict to model step owned by this component.
    /// </summary>
    public ToolAvailabilityPlan RestrictToModel(ModelDescriptor model)
    {
        if (model.Supports(ToolCapability.Tools)) return this;
        var routes = new Dictionary<string, ToolRuntimeKind>(StringComparer.Ordinal);
        var definitions = new List<OllamaToolDefinition>();
        var reasons = new Dictionary<string, string>(_unavailableReasons, StringComparer.Ordinal);
        foreach (var definition in Definitions)
        {
            var runtime = _routes[definition.Name];
            var supported = definition.Name is "web_search" or "web_fetch"
                ? model.Supports(ToolCapability.Tools)
                : runtime switch
                {
                    ToolRuntimeKind.Computer => model.Supports(ToolCapability.ComputerUse),
                    ToolRuntimeKind.Browser => model.Supports(ToolCapability.Browser),
                    _ => false
                };
            if (supported)
            {
                definitions.Add(definition);
                routes.Add(definition.Name, runtime);
            }
            else reasons[definition.Name] = $"Tool '{definition.Name}' is unavailable because model '{model.Name}' lacks the required tool capability.";
        }
        var capabilities = new HashSet<string>(_availableContextualCapabilities, StringComparer.OrdinalIgnoreCase);
        if (!routes.Values.Contains(ToolRuntimeKind.Computer)) capabilities.Remove("computer-device-use");
        if (!routes.Values.Contains(ToolRuntimeKind.Browser)) { capabilities.Remove("browser-use"); capabilities.Remove("web-search"); }
        if (!routes.ContainsKey(NativeClock.ToolName)) capabilities.Remove("current-time");
        if (!routes.ContainsKey("run_tests")) capabilities.Remove("run-tests");
        if (!routes.Values.Contains(ToolRuntimeKind.Automation))
        {
            capabilities.Remove("create-automation");
            capabilities.Remove("run-task");
            capabilities.Remove("edit-task");
        }
        return new ToolAvailabilityPlan(definitions, routes, reasons, capabilities);
    }
}

/// <summary>
/// Represents tool availability planner and keeps its related state and behavior together.
/// </summary>
public sealed class ToolAvailabilityPlanner
{
    /// <summary>
    /// Stores workspace read tools locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly HashSet<string> WorkspaceReadTools = new(StringComparer.Ordinal)
    { "list_files", "read_file", "search_files", "preview_change_set" };
    /// <summary>
    /// Stores workspace mutation tools locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly HashSet<string> WorkspaceMutationTools = new(StringComparer.Ordinal)
    { "write_file", "replace_in_file", "apply_change_set" };
    /// <summary>
    /// Gets or updates default, the bindable or domain state represented by this property.
    /// </summary>
    public static ToolAvailabilityPlanner Default { get; } = new();

    /// <summary>Observes the configured subset of this SAME current model-restricted
    /// plan using the maintained workspace groups. Unknown extension/catalogue keys
    /// yield no tool names. The result narrows dispatch; it grants no resource access.</summary>
    public IReadOnlyList<OllamaToolDefinition> GetOriginalConfiguredDefinitions(
        ToolAvailabilityPlan sameModelRestrictedPlan, IReadOnlyCollection<ActiveCapability> actualConfigured,
        bool includeChatReads = false)
    {
        ArgumentNullException.ThrowIfNull(sameModelRestrictedPlan);
        ArgumentNullException.ThrowIfNull(actualConfigured);
        var keys = new HashSet<string>(actualConfigured.Select(value => value.Key), StringComparer.OrdinalIgnoreCase);
        var selected = sameModelRestrictedPlan.Definitions.Where(definition =>
        {
            if (!sameModelRestrictedPlan.TryGetRuntime(definition.Name, out var runtime)) return false;
            if (includeChatReads && runtime == ToolRuntimeKind.NativeClock)
                return definition.Name == NativeClock.ToolName && keys.Contains("current-time");
            if (includeChatReads && runtime == ToolRuntimeKind.Browser)
                return definition.Name is "web_search" or "web_fetch" && keys.Contains("web-search");
            if (runtime != ToolRuntimeKind.Workspace) return false;
            return WorkspaceReadTools.Contains(definition.Name) && keys.Contains("read-file") ||
                WorkspaceMutationTools.Contains(definition.Name) && keys.Contains("write-file") ||
                definition.Name == "run_tests" && keys.Contains("run-tests") ||
                definition.Name == "run_command" &&
                    (keys.Contains("run-command") || keys.Contains("run-script") || keys.Contains("powershell"));
        }).ToArray();
        return Array.AsReadOnly(selected);
    }

    /// <summary>
    /// Creates this member with the invariants required by its callers.
    /// </summary>
    public ToolAvailabilityPlan Create(ToolAvailabilityContext context, ToolDefinitionSources sources)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sources);
        var definitions = new List<OllamaToolDefinition>();
        var routes = new Dictionary<string, ToolRuntimeKind>(StringComparer.Ordinal);
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PlanWorkspace(context, sources.Workspace, definitions, routes, reasons, capabilities);
        PlanComputer(context, sources.Computer, definitions, routes, reasons, capabilities);
        PlanBrowser(context, sources.BrowserBackground, sources.BrowserInteractive, definitions, routes, reasons, capabilities);
        PlanAutomations(context, sources.Automation, sources.ReusableTasks, definitions, routes, reasons, capabilities);
        if (context.NativeClockAvailable && !RuntimeSafetyState.IsSafeMode)
        {
            Add(NativeClock.Definition(), ToolRuntimeKind.NativeClock, definitions, routes);
            capabilities.Add("current-time");
        }
        if (context.BoardsAvailable && !RuntimeSafetyState.IsSafeMode)
            foreach (var definition in sources.Boards ?? BoardsToolRuntime.Definitions)
                Add(definition, ToolRuntimeKind.Boards, definitions, routes);
        if (context.Mode == HavenMode.Chat && !RuntimeSafetyState.IsSafeMode)
            foreach (var definition in sources.Platform ?? [])
            {
                var key = PlatformToolRuntime.CapabilityFor(definition.Name);
                if (key is null || !context.IsCapabilityActive(key) ||
                    definition.Name == "blitz_invoke_ritz" && !context.IsCapabilityActive("dulche-ritz")) continue;
                Add(definition, ToolRuntimeKind.Platform, definitions, routes);
                capabilities.Add(key);
            }
        PlanMcp(sources.Mcp ?? [], definitions, routes);
        PlanCalendar(sources.Calendar ?? [], definitions, routes);
        PlanPlugins(sources.Plugins ?? [], definitions, routes);
        return new ToolAvailabilityPlan(definitions, routes, reasons, capabilities);
    }

    /// <summary>
    /// Performs the plan workspace step owned by this component.
    /// </summary>
    private static void PlanWorkspace(ToolAvailabilityContext context, IReadOnlyList<OllamaToolDefinition> source,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes,
        Dictionary<string, string> reasons, HashSet<string> capabilities)
    {
        var modeAllowed = context.Mode is HavenMode.Tasks or HavenMode.Studio;
        foreach (var definition in source)
        {
            if (!modeAllowed) { reasons[definition.Name] = $"Tool '{definition.Name}' is available only in 9to1 Tasks or 9to1 Studio."; continue; }
            if (!context.HasExistingWorkspace) { reasons[definition.Name] = $"Tool '{definition.Name}' requires a selected workspace folder that exists locally."; continue; }
            if (RuntimeSafetyState.IsSafeMode && !WorkspaceReadTools.Contains(definition.Name))
            {
                reasons[definition.Name] = SafeModeReason(definition.Name);
                continue;
            }
            // Ask-gated mutations and commands remain advertised so the model can request them and
            // the execution-time approval owner can admit or refuse the exact call. They are never
            // silently executed without that owner.
            var allowed = WorkspaceReadTools.Contains(definition.Name)
                || WorkspaceMutationTools.Contains(definition.Name) &&
                    (context.FilePermission is PermissionMode.Ask or PermissionMode.AutoSafe or PermissionMode.FullAccess ||
                        context.OriginalWorkspaceWriteReviewAvailable)
                || definition.Name == "run_tests" && context.CommandPermission is PermissionMode.Ask or PermissionMode.AutoSafe or PermissionMode.FullAccess
                || definition.Name == "run_command" && context.CommandPermission is PermissionMode.Ask or PermissionMode.AutoSafe or PermissionMode.FullAccess;
            if (allowed)
            {
                Add(definition, ToolRuntimeKind.Workspace, definitions, routes);
                if (definition.Name == "run_tests") capabilities.Add("run-tests");
                if (WorkspaceReadTools.Contains(definition.Name))
                    capabilities.Add("read-file");
                if (WorkspaceMutationTools.Contains(definition.Name))
                    capabilities.Add("write-file");
                if (definition.Name == "run_command")
                {
                    capabilities.Add("run-command");
                    capabilities.Add("run-script");
                    capabilities.Add("powershell");
                }
            }
            else reasons[definition.Name] = definition.Name switch
            {
                "write_file" or "replace_in_file" or "apply_change_set" => $"Tool '{definition.Name}' requires an original Task file-review owner for Ask, or Auto Safe or Full Access file permission.",
                "run_tests" => "Tool 'run_tests' requires Auto Safe or Full Access command permission.",
                "run_command" => "Tool 'run_command' requires Full Access command permission.",
                _ => $"Tool '{definition.Name}' has no explicit availability policy and was disabled."
            };
        }
    }

    /// <summary>
    /// Performs the plan computer step owned by this component.
    /// </summary>
    private static void PlanComputer(ToolAvailabilityContext context, IReadOnlyList<OllamaToolDefinition> source,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes,
        Dictionary<string, string> reasons, HashSet<string> capabilities)
    {
        var enabled = context.IsCapabilityActive("computer-device-use");
        foreach (var definition in source)
        {
            if (RuntimeSafetyState.IsSafeMode) reasons[definition.Name] = SafeModeReason(definition.Name);
            else if (!enabled) reasons[definition.Name] = $"Tool '{definition.Name}' requires the Computer / Device Use capability for this pass.";
            else if (!context.IsWindowsHost) reasons[definition.Name] = $"Tool '{definition.Name}' is unavailable because Computer Use currently requires Windows.";
            else Add(definition, ToolRuntimeKind.Computer, definitions, routes);
        }
        if (!RuntimeSafetyState.IsSafeMode && enabled && context.IsWindowsHost && source.Count > 0) capabilities.Add("computer-device-use");
    }

    /// <summary>
    /// Performs the plan browser step owned by this component.
    /// </summary>
    private static void PlanBrowser(ToolAvailabilityContext context,
        IReadOnlyList<OllamaToolDefinition> background, IReadOnlyList<OllamaToolDefinition> interactive,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes,
        Dictionary<string, string> reasons, HashSet<string> capabilities)
    {
        if (RuntimeSafetyState.IsSafeMode)
        {
            foreach (var definition in background.Concat(interactive)) reasons[definition.Name] = SafeModeReason(definition.Name);
            return;
        }
        var browserUse = context.IsCapabilityActive("browser-use");
        var webSearch = context.IsCapabilityActive("web-search");
        var any = browserUse || webSearch;
        // Browser commands stay advertised under Ask; the execution-time approval owner decides the
        // exact call. Host and interactive-availability requirements remain independent boundaries.
        var backgroundAllowed = (webSearch || browserUse && context.BrowserInteractiveHostAvailable) && context.BrowserHostAvailable;
        var interactiveAllowed = browserUse && context.BrowserHostAvailable && context.BrowserInteractiveHostAvailable &&
            context.BrowserPermission is PermissionMode.Ask or PermissionMode.FullAccess;
        // Public web search/fetch are read-only and do not require an attached interactive browser.
        // They remain advertised under Ask so the conversation approval gate can decide each call;
        // authenticated/interactive browser commands retain their existing host and permission boundaries.
        var publicWebAllowed = webSearch;
        foreach (var definition in background)
        {
            var isPublicWeb = definition.Name is "web_search" or "web_fetch";
            var allowed = isPublicWeb ? publicWebAllowed : backgroundAllowed;
            if (allowed) Add(definition, ToolRuntimeKind.Browser, definitions, routes);
            else reasons[definition.Name] = isPublicWeb
                ? $"Tool '{definition.Name}' requires the Web Search capability for this message."
                : BrowserReason(definition.Name, any, context);
        }
        foreach (var definition in interactive)
        {
            if (interactiveAllowed) Add(definition, ToolRuntimeKind.Browser, definitions, routes);
            else if (!browserUse) reasons[definition.Name] = $"Tool '{definition.Name}' requires Browser Use; Web Search is read-only.";
            else if (!context.BrowserHostAvailable) reasons[definition.Name] = $"Tool '{definition.Name}' is unavailable because no browser host is connected.";
            else if (!context.BrowserInteractiveHostAvailable) reasons[definition.Name] = $"Tool '{definition.Name}' requires the native Browse view to be open and attached.";
            else reasons[definition.Name] = $"Tool '{definition.Name}' requires Full Access browser permission or approval for this message.";
        }
        if (backgroundAllowed && browserUse && context.BrowserInteractiveHostAvailable) capabilities.Add("browser-use");
        if ((backgroundAllowed && webSearch) || (publicWebAllowed && background.Any(definition => definition.Name is "web_search" or "web_fetch")))
            capabilities.Add("web-search");
    }

    /// <summary>
    /// Performs the plan automations step owned by this component.
    /// </summary>
    private static void PlanAutomations(ToolAvailabilityContext context,
        IReadOnlyList<OllamaToolDefinition> automation, IReadOnlyList<OllamaToolDefinition> reusableTasks,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes,
        Dictionary<string, string> reasons, HashSet<string> capabilities)
    {
        if (RuntimeSafetyState.IsSafeMode)
        {
            foreach (var definition in automation.Concat(reusableTasks)) reasons[definition.Name] = SafeModeReason(definition.Name);
            return;
        }
        var modeAllowed = context.Mode is HavenMode.Tasks or HavenMode.Studio;
        var taskCapabilityActive = context.IsCapabilityActive("create-automation")
                                   || context.IsCapabilityActive("run-task")
                                   || context.IsCapabilityActive("edit-task");
        PlanAutomationGroup(taskCapabilityActive, modeAllowed, context.AutomationHostAvailable,
            automation.Concat(reusableTasks).ToArray(), definitions, routes, reasons, capabilities);
        if (taskCapabilityActive && modeAllowed && context.AutomationHostAvailable
            && automation.Count + reusableTasks.Count > 0)
        {
            foreach (var key in new[] { "create-automation", "run-task", "edit-task" })
                if (context.IsCapabilityActive(key)) capabilities.Add(key);
        }
    }

    /// <summary>
    /// Performs the plan automation group step owned by this component.
    /// </summary>
    private static void PlanAutomationGroup(bool active, bool modeAllowed, bool host,
        IReadOnlyList<OllamaToolDefinition> source, List<OllamaToolDefinition> definitions,
        Dictionary<string, ToolRuntimeKind> routes, Dictionary<string, string> reasons, HashSet<string> capabilities)
    {
        foreach (var definition in source)
        {
            if (!active) reasons[definition.Name] = $"Tool '{definition.Name}' requires a registered Tasks capability.";
            else if (!modeAllowed) reasons[definition.Name] = $"Tool '{definition.Name}' is available only in 9to1 Tasks or 9to1 Studio.";
            else if (!host) reasons[definition.Name] = $"Tool '{definition.Name}' is unavailable because the local automation store is not connected.";
            else Add(definition, ToolRuntimeKind.Automation, definitions, routes);
        }
    }

    private static void PlanMcp(IReadOnlyList<OllamaToolDefinition> source,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes)
    {
        if (RuntimeSafetyState.IsSafeMode) return;
        foreach (var definition in source) Add(definition, ToolRuntimeKind.Mcp, definitions, routes);
    }

    private static void PlanCalendar(IReadOnlyList<OllamaToolDefinition> source,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes)
    {
        if (RuntimeSafetyState.IsSafeMode) return;
        foreach (var definition in source) Add(definition, ToolRuntimeKind.Calendar, definitions, routes);
    }

    private static void PlanPlugins(IReadOnlyList<PluginToolBinding> source,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes)
    {
        if (RuntimeSafetyState.IsSafeMode) return;
        foreach (var binding in source) Add(binding.Definition, ToolRuntimeKind.Plugin, definitions, routes);
    }

    /// <summary>
    /// Performs the browser reason step owned by this component.
    /// </summary>
    private static string BrowserReason(string tool, bool any, ToolAvailabilityContext context)
    {
        if (!any) return $"Tool '{tool}' requires Web Search or Browser Use.";
        if (!context.BrowserHostAvailable) return $"Tool '{tool}' is unavailable because no browser host is connected.";
        if (context.IsCapabilityActive("browser-use") && !context.IsCapabilityActive("web-search") && !context.BrowserInteractiveHostAvailable)
            return $"Tool '{tool}' requires the native Browse view to be open when using Browser Use.";
        return $"Tool '{tool}' requires Auto Safe or Full Access browser permission, or approval for this message.";
    }

    /// <summary>
    /// Performs the safe mode reason step owned by this component.
    /// </summary>
    private static string SafeModeReason(string tool) =>
        $"Tool '{tool}' is disabled because 9to1 is in crash-loop recovery safe mode. {RuntimeSafetyState.Reason}";

    /// <summary>
    /// Performs the add step owned by this component.
    /// </summary>
    private static void Add(OllamaToolDefinition definition, ToolRuntimeKind runtime,
        List<OllamaToolDefinition> definitions, Dictionary<string, ToolRuntimeKind> routes)
    {
        if (!routes.TryAdd(definition.Name, runtime)) throw new InvalidOperationException($"Tool definition '{definition.Name}' is registered by more than one runtime.");
        definitions.Add(definition);
    }
}
