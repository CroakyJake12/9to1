using Haven.Core;

namespace Haven.Desktop.Views.Pages.Home;

internal enum HomeSettingsOwner { ModelPicker, Profile, Notifications }

internal static class HomeSettingsCatalog
{
    internal sealed record Group(string Key, string Label, string Subtitle, string Scope, bool InitiallyExpanded);
    internal sealed record Destination(string Key, string Parent, string Label, string Icon, string Description,
        string Keywords = "", string? Availability = null, string? App = null, Link[]? Actions = null);
    internal sealed record Link(string Label, string Description, string Action, string? Category = null,
        AppContentAddress? Address = null, HomeSettingsOwner? Owner = null, string? App = null);

    internal static readonly Group[] Groups =
    [
        new("global", "Global", "Follows across all 9to1", "Global", true),
        new("local", "Local", "This device only", "This device", true),
        new("haven", "9to1 Haven", "Tabs and browsing", "Haven", false),
        new("apps", "Apps", "Shared and individual app settings", "App", false)
    ];

    // Links delegate to existing owners and
    // deliberately distinguish account storage, device storage, model discovery and market routes.
    internal static readonly Destination[] Destinations =
    [
        new("global-general", "global", "General", "settings", "Your preferences across 9to1.",
            "language formatting", "Language and regional formatting controls are unavailable in this workspace.",
            Actions: [Related("appearance", "Theme, layout and accessibility."), Related("ai", "Model routes and shared AI preferences."),
                Related("security", "Account access and data boundaries."), Related("account", "Profile, resources and Mesh.")]),
        new("appearance", "global", "Appearance", "palette", "Theme, layout and accessibility across your workspace."),
        new("theme", "appearance", "Theme", "palette", "Theme and accent preferences.", "brightness colour contrast override app accents high contrast"),
        new("fonts", "appearance", "Fonts", "format-text", "Choose heading, body and code fonts, or add a font to 9to1.",
            "personalisation typography family text style typeface mono install upload ttf otf local"),
        new("theme-options", "appearance", "Theme options", "sliders", "Adjust display mode, background tint and accent colours.", "light dark follow system custom theme professional tint intensity"),
        new("layout", "appearance", "Layout", "layout", "Arrange the toolbar, Home sidebar and workspace.", "toolbar navigation buttons controls customise overflow dashboard recover saved appearance sidebar shortcuts links"),
        new("accessibility", "appearance", "Accessibility", "settings", "Accessibility across your workspace.", "interface scale display size reading high contrast reduced motion keyboard shortcuts"),
        new("ai", "global", "AI", "sparkles", "Model routes and shared AI preferences.",
            Actions: [Panel("Model settings", "Review model roles and routes in the existing model picker.", HomeSettingsOwner.ModelPicker),
                Open("Discover models", "Browse the model catalogue.", "browse://home/models"), Related("local-models")]),
        new("ai-personalisation", "ai", "Personalisation", "agents", "Control what local Chat remembers across conversations.",
            "personality memory frequency background learning", "Account-wide memory and learning controls are unavailable in this workspace.",
            Actions: [Related("security-privacy")]),
        new("context-compaction", "ai", "Context compaction", "layers", "Strategy and retained records for the current conversation.",
            "compaction cumulative summary disabled retained context policy", "Open a conversation to configure context compaction for it.",
            Actions: [Panel("Model settings", "Review model roles and routes in the existing model picker.", HomeSettingsOwner.ModelPicker)]),
        new("ai-plugins", "ai", "Actions & Connectors", "plugin", "MIP connections and access for installed capabilities.",
            "actions connectors mip plugins mcp connections", "External connector and MIP management is unavailable in this workspace.",
            Actions: [Related("security-permissions"), Related("ai-providers")]),
        new("ai-skills", "ai", "Skills", "skills", "Task instructions and configured expertise.",
            Availability: "Installed skill management is unavailable in this workspace.",
            Actions: [Launch("Spaces", "Open the app that owns conversation context.", "spaces")]),
        new("ai-providers", "ai", "Connections", "browse", "Incoming model connections and outgoing Dulche clients.",
            "personal endpoint providers connection local gpu device swarm model", "Model connection editing is unavailable in this workspace.",
            Actions: [Open("Models and connection setup", "Open Models. Choose Add model → Cloud provider for the existing connection form, or Dulche catalogue for device profiles, GPU connections and Swarm configuration.", "browse://home/models"),
                Panel("Model routes", "Review available choices and provider routing in Model settings.", HomeSettingsOwner.ModelPicker),
                Related("local-models", "Review the installed-model and device-residency settings.")]),
        new("ai-voice", "ai", "Voice", "wave", "Voice routes and session controls.",
            Availability: "Voice route and source preferences are unavailable in this workspace.",
            Actions: [Launch("Vision & Voice", "Open the voice and capture workspace when available.", "voice-vision")]),
        new("security", "global", "Security & Privacy", "shield", "Account access, permissions and privacy."),
        new("security-general", "security", "Sign-in & devices", "shield", "Account access and signed-in devices.",
            "sessions sign in", "Review devices in your account profile.",
            Actions: [Related("account-profile"), Related("security-permissions")]),
        new("security-permissions", "security", "Permissions", "shield", "Review app access, approval defaults and model rules.",
            "trust grants grant revoke model restrictions model permissions blocked tools actions", "Editing account-wide grants is unavailable here.",
            Actions: [Open("Permission activity", "Review recorded permission requests and decisions in Events.", "browse://home/events")]),
        new("security-sandbox", "security", "Sandbox", "test", "Execution, file and network boundaries.",
            Availability: "Host sandbox policy controls are unavailable in this workspace.",
            Actions: [Related("security-permissions", "Review shared permissions and active app grants."),
                Open("Command & permission activity", "Review recorded permission requests and command decisions in Events.", "browse://home/events"),
                Launch("Spaces", "Review agent task permissions inside Spaces.", "spaces")]),
        new("security-privacy", "security", "Privacy", "shield", "Review how information is stored and processed.",
            "processing memory storage", "Account-wide processing and memory controls are unavailable here.",
            Actions: [Related("haven-history", "Manage this profile’s browsing history.")]),
        new("account", "global", "Account", "user", "Profile, plan, storage and connected devices."),
        new("account-profile", "account", "Profile", "user", "Sign in, review your devices and manage two-step verification.", "name email sign in authenticator cloud password",
            Actions: [Panel("CAKE ID", "Open the existing account provider.", HomeSettingsOwner.Profile)]),
        new("account-subscriptions", "account", "Subscriptions", "file", "Your plan and available resources.",
            "billing entitlement payment", "Plan selection and billing management are unavailable here.",
            Actions: [Related("account-storage")]),
        new("account-storage", "account", "Storage", "data", "Keep files in your personal 9to1 cloud.",
            "cloud files upload download devices",
            "Connect your personal cloud to see your files here.", Actions: [Related("account-profile")]),
        new("account-mesh", "account", "Mesh", "agents", "Review connected devices and shared resources.",
            Actions: [Launch("Mesh", "Open the Mesh workspace for its current devices and connection status.", "mesh")]),
        new("local-general", "local", "Device services", "window", "Services, storage and preferences for this device.",
            "settings storage disk recovery device services updates diagnostics runtime",
            "Device storage, background service and recovery controls are unavailable here.",
            Actions: [Related("haven-storage-cache", "Review device storage use and rebuildable caches."),
                Related("haven-services", "Review background services, recovery and diagnostics."),
                Related("haven-model-memory", "Review local model runtime residency and memory."),
                Related("local-apps"), Related("local-models"), Related("local-notifications")]),
        new("advanced", "local", "Advanced", "sliders", "Diagnostics for troubleshooting and development on this device.",
            "debug mode diagnostics chat composer attachments troubleshooting fork audit models bug reports developer"),
        new("contextual-agents", "local", "Contextual agents", "sparkles", "Agents running alongside your projects on this device.",
            "contextual agents lifecycle activate stop workspace lease capabilities",
            "No contextual agents are installed yet. Agents registered by Haven or an app appear here.",
            Actions: [Launch("Spaces", "Open the app that owns task workspaces.", "spaces")]),
        new("active-work", "local", "Active work", "layers", "Tasks and conversations that can continue on this device.",
            "active work continue interrupted return close workspace draft pending decisions",
            "No active work is recorded yet. Start a task from Spaces and it will appear here.",
            Actions: [Launch("Spaces", "Open the app that owns task workspaces.", "spaces")]),
        new("scheduled-work", "local", "Scheduled work", "calendar", "Schedules and Repeat rules that run checks and retain their results.",
            "scheduled work repeat schedule pause resume stop checks next check last outcome",
            "Configured schedules stay visibly inactive until the scheduler acknowledges them.",
            Actions: [Launch("Automations", "Open the app that owns reusable workflows and schedules.", "automations")]),
        new("local-apps", "local", "Installed Apps", "apps", "Apps and packages available on this device.",
            "installed apps updates packages", "Package installation, updates and rollback are unavailable here.",
            Actions: [
                Open("Home app library", "Browse apps available to the current profile.", "browse://home/apps"),
                Related("local-models", "Manage local model files and residency."),
                Related("local-notifications", "Review device notifications."),
                Launch("Files", "Browse local workspaces and files.", "files"),
                Launch("Automations", "Review local reusable workflows.", "automations")]),
        new("local-models", "local", "Installed Models", "cpu", "Models and runtime resources on this device.",
            "model files memory residency ollama", "Local model files, residency and memory limits cannot be managed here.",
            Actions: [Open("Discover models", "Browse the model catalogue.", "browse://home/models"),
                Panel("Model settings", "Review currently configured model choices.", HomeSettingsOwner.ModelPicker)]),
        new("local-notifications", "local", "Notifications", "bell", "Notifications on this device.",
            "quiet hours delivery sound", "Notification delivery, sound and quiet-hours preferences are unavailable here.",
            Actions: [Panel("Notifications", "Open your current notifications.", HomeSettingsOwner.Notifications)]),
        new("haven-general", "haven", "Browser preferences", "layout", "New Tab and the shared tab workspace.", "browse engine history startup restore tabs",
            Actions: [Related("haven-bookmarks"), Related("haven-history"), Related("haven-shortcuts"), Related("haven-performance")]),
        new("haven-newtab", "haven-general", "New Tab", "window", "Explore and your Home destinations.",
            "new tab background sidebar shortcuts layout",
            Actions: [Open("Customise Explore", "Change the clock, background and shortcuts.", "browse://newtab/customise", "Customise"),
                Open("Home sidebar", "Arrange destinations, apps and links.", "browse://home/settings/settings-sidebar", "Customise"),
                Open("Explore", "Open your start page in a new tab.", "browse://newtab"),
                Open("Dashboard", "View your work and arrange widgets.", "browse://home/dashboard")]),
        new("haven-tabs-address", "haven-general", "Tabs & address", "layout", "Controls for the active tab and address bar.",
            "tab search address mode switcher toolbar restore startup", Actions: [
                Related("layout", "Arrange the controls on your toolbar."),
                Related("haven-newtab", "Shortcuts, background and sidebar."),
                Related("haven-key-navigation", "View keyboard shortcuts for navigation.")]),
        new("haven-bookmarks", "haven", "Bookmarks", "bookmark", "Saved pages, app locations and shortcuts.",
            "bookmarks saved destinations"),
        new("haven-pinned", "haven-bookmarks", "Pinned destinations", "bookmark", "Shortcuts available on the New Tab page.",
            Actions: [Open("New Tab shortcuts", "Add a destination, edit its name or remove its shortcut.", "browse://newtab/customise", "Edit shortcuts")]),
        new("haven-shortcut-order", "haven-bookmarks", "Shortcut order", "bookmark", "The order of shortcuts on New Tab.",
            Actions: [Open("Shortcut order", "Choose Edit on a shortcut to move it earlier or later.", "browse://newtab/customise", "Arrange shortcuts"),
                Related("haven-pinned")]),
        new("haven-history", "haven", "History", "history", "Browsing history and navigation in the active tab.",
            "previous web visits"),
        new("haven-tab-history", "haven-history", "Back & forward", "history", "Move through the active tab’s history.",
            "back forward previous next", "Use the Back and Forward buttons in the tab bar when the current tab has history.",
            Actions: [Open("Browse history", "Review past web visits in this profile.", "browse://history")]),
        new("haven-recent-files", "haven-history", "Recent files", "folder", "Return to recent work through the Home Library.",
            Actions: [Open("Home Library", "Open the current profile’s file and activity list.", "browse://home/library")]),
        new("haven-shortcuts", "haven", "Keyboard Shortcuts", "settings", "Choose keys for Haven actions and saved automations.",
            "keyboard shortcut keybind automation focus key remap",
            Actions: [Related("accessibility", "Review focus and navigation preferences.")]),
        new("haven-key-navigation", "haven-shortcuts", "Navigation", "layout", "Keys for moving between controls.",
            "keyboard next previous control tab shift+tab",
            Actions: [Related("haven-key-menus", "See keys for activating controls and dismissing menus."), Related("accessibility")]),
        new("haven-key-menus", "haven-shortcuts", "Menus & focus", "settings", "Keys for activating controls and closing popovers.",
            "keyboard menu escape enter space activate focus", Actions: [Related("accessibility")]),
        new("haven-performance", "haven", "Performance", "chart", "Device services and resources used by Haven."),
        new("haven-services", "haven-performance", "Services", "settings", "Background services, recovery and diagnostics for this device.",
            Actions: [Related("local-general")]),
        new("haven-model-memory", "haven-performance", "Models & memory", "cpu", "Local model files and runtime memory.",
            Actions: [Related("local-models")]),
        new("haven-storage-cache", "haven-performance", "Storage & cache", "data", "Disk usage and rebuildable caches on this device.",
            Actions: [Related("local-general"), Related("local-apps")]),
        new("apps-shared", "apps", "Shared settings", "apps", "Common preferences used by your apps.",
            "editor ai access contextual chat", Actions: [Related("appearance"), Related("layout"), Related("security-permissions")]),
        .. AppDestinations()
    ];

    private static IEnumerable<Destination> AppDestinations()
    {
        (string Key, string Label, string App)[] apps =
        [
            ("spaces", "Spaces", "spaces"), ("boards", "Boards", "boards"), ("write", "Write", "write"),
            ("present", "Present", "present"), ("canvas", "Canvas", "canvas"), ("build", "Build", "dev"),
            ("data", "Data", "data"), ("files", "Files", "files"), ("forms", "Forms", "forms"),
            ("planner", "Planner", "plan"), ("automations", "Automations", "automations"),
            ("picture", "Picture", "picture"), ("wave", "Wave", "wave"), ("motion", "Motion", "motion"),
            ("connect", "Connect", "connect"), ("maps", "Maps", "maps"), ("shelf", "Shelf", "shelf"),
            ("ai-studio", "AI Studio", "ai-studio"), ("terminal", "Terminal", "terminal"),
            ("vision-and-voice", "Vision & Voice", "voice-vision"), ("cards", "Cards", "cards"),
            ("play", "Play", "play"), ("games", "Games", "games"), ("link", "Link", "link"),
            ("prototype", "Prototype", "prototype"), ("paths", "Paths", "paths"),
            ("replay", "Replay", "replay"), ("mini-computer", "Mini Computer", "mini-computer"),
            ("admin", "Admin", "admin"), ("launcher", "Launcher", "launcher")
        ];

        return apps.Select(app => new Destination("app-" + app.Key, "apps", app.Label, "apps",
            "App-specific and shared preferences for " + app.Label + ".", App: app.App,
            Actions: [Launch(app.Label, "Open the app to use its contextual controls.", app.App),
                Related("apps-shared"), Related("security-permissions")]));
    }

    private static readonly Dictionary<string, Destination> ByRoute =
        Destinations.ToDictionary(CanonicalRoute, StringComparer.Ordinal);

    internal static bool IsSettingsAddress(AppContentAddress address) =>
        address.Namespace == AppContentNamespace.Browse && address.Authority == "home" &&
        (address.ResourceSegments is ["settings"] ||
            address.ResourceSegments is ["settings", var route] && ResolveRoute(route) is not null ||
            CompactionTarget(address) is not null);

    internal static Guid? CompactionTarget(AppContentAddress address) =>
        address.Namespace == AppContentNamespace.Browse && address.Authority == "home" &&
        address.ResourceSegments is ["settings", "settings-compaction", var raw] &&
        Guid.TryParseExact(raw, "D", out var id) && id != Guid.Empty ? id : null;

    internal static AppContentAddress CompactionAddress(Guid conversation) =>
        AppContentAddress.Parse($"browse://home/settings/settings-compaction/{conversation:D}");

    internal static bool IsNewTabCustomisationAddress(AppContentAddress address) =>
        address.Namespace == AppContentNamespace.Browse && address.Authority == "newtab" &&
        address.ResourceSegments is ["customise"];

    internal static string? ResolveRoute(string route) => route switch
    {
        "home-appearance" or "appearance-palette" => "theme",
        "custom-theme" => "theme-options",
        "settings-sidebar" => "layout",
        "account" or "home-account" => "account",
        "settings-models" => "ai",
        "settings-provider" => "ai-providers",
        "settings-storage" => "local-general",
        _ => ByRoute.TryGetValue(route, out var destination) ? destination.Key : null
    };

    internal static string CanonicalRoute(Destination destination) => destination.Key switch
    {
        "global-general" => "settings-general",
        "theme" => "appearance",
        "ai-personalisation" => "settings-personalisation",
        "ai-plugins" => "settings-plugins",
        "ai-skills" => "settings-skills",
        "ai-providers" => "settings-providers",
        "ai-voice" => "settings-voice",
        "context-compaction" => "settings-compaction",
        "security-permissions" => "settings-permissions",
        "security-sandbox" => "settings-sandbox",
        "security-privacy" => "settings-privacy",
        "account-profile" => "settings-profile",
        "account-subscriptions" => "settings-subscriptions",
        "account-mesh" => "settings-mesh",
        "local-apps" => "settings-apps",
        "local-models" => "settings-installed-models",
        "local-notifications" => "settings-notifications",
        _ => "settings-" + destination.Key
    };

    private static readonly Dictionary<string, Destination> ByKey = Destinations.ToDictionary(item => item.Key);
    internal static Destination Get(string key) => ByKey[key];
    internal static bool TryGet(string key, out Destination destination) => ByKey.TryGetValue(key, out destination!);
    internal static IEnumerable<Destination> Children(string key) => Destinations.Where(item => item.Parent == key);
    internal static Group GroupFor(Destination item) =>
        Groups.Single(group => group.Key == (TryGet(item.Parent, out var parent) ? parent.Parent : item.Parent));

    internal static Link Related(string category, string description = "") =>
        new(string.Empty, description, "Open", Category: category);

    private static Link Open(string label, string description, string address, string action = "Open") =>
        new(label, description, action, Address: AppContentAddress.Parse(address));

    private static Link Panel(string label, string description, HomeSettingsOwner owner) =>
        new(label, description, "Open", Owner: owner);

    private static Link Launch(string label, string description, string app) =>
        new(label, description, "Open app", App: app);
}
