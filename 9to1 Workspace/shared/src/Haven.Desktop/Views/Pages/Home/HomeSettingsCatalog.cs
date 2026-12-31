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
        new("global", "Global Settings", "Shared preferences", "Global", true),
        new("apps", "9to1 Apps Settings", "Shared and individual app settings", "App", false),
        new("local", "Local Settings", "This device only", "This device", true)
    ];

    // Links delegate to existing owners and
    // deliberately distinguish account storage, device storage, model discovery and market routes.
    internal static readonly Destination[] Destinations =
    [
        new("global-general", "global", "Settings", "settings", "Choose a category or search for a setting.",
            Actions: [Related("appearance"), Related("ai"), Related("haven-general"), Related("navigation"),
                Related("notifications"), Related("sync"), Related("account"), Related("advanced")]),
        new("appearance", "global", "Appearance & Layout", "palette", "Theme, layout and accessibility across your workspace."),
        new("theme", "appearance", "Theme & Theme Settings", "palette", "Theme and accent preferences.", "brightness colour contrast override app accents high contrast"),
        new("fonts", "appearance", "Fonts", "format-text", "Choose heading, body and code fonts, or add a font to 9to1.",
            "personalisation typography family text style typeface mono install upload ttf otf local"),
        new("theme-options", "appearance", "Theme options", "sliders", "Adjust display mode, background tint and accent colours.", "light dark follow system custom theme professional tint intensity"),
        new("layout", "appearance", "Layout", "layout", "Arrange the toolbar, Home sidebar and workspace.", "toolbar navigation buttons controls customise dropdown groups bookmark split divider snap dashboard recover saved appearance sidebar shortcuts links"),
        new("accessibility", "appearance", "Accessibility", "settings", "Accessibility across your workspace.", "interface scale display size reading high contrast reduced motion keyboard shortcuts"),
        new("ai", "global", "AI & Inference", "sparkles", "Model routes and shared AI preferences.",
            Actions: [Panel("Model settings", "Review model roles and routes in the existing model picker.", HomeSettingsOwner.ModelPicker),
                Open("Discover models", "Browse the model catalogue.", "browse://home/models"), Related("local-models")]),
        new("ai-personalisation", "ai", "Memory & Personalisation", "agents", "Control what local Chat remembers across conversations.",
            "personality memory frequency background learning", "Account-wide memory and learning controls are unavailable in this workspace.",
            Actions: [Related("security-privacy")]),
        new("context-compaction", "ai", "Context compaction", "layers", "Strategy and retained records for the current conversation.",
            "compaction cumulative summary disabled retained context policy", "Open a conversation to configure context compaction for it.",
            Actions: [Panel("Model settings", "Review model roles and routes in the existing model picker.", HomeSettingsOwner.ModelPicker)]),
        new("ai-plugins", "ai", "Connectors, Skills, and Controls", "plugin", "MIP connections and access for installed capabilities.",
            "actions connectors mip plugins mcp connections blitz annotations keyboard", "External connector and MIP management is unavailable in this workspace.",
            Actions: [Related("security-permissions"), Related("ai-providers")]),
        new("ai-skills", "ai", "Skills", "skills", "Task instructions and configured expertise.",
            Availability: "Installed skill management is unavailable in this workspace.",
            Actions: [Launch("Spaces", "Open the app that owns conversation context.", "spaces")]),
        new("ai-providers", "ai", "Model Providers", "browse", "Incoming model connections and outgoing Dulche clients.",
            "personal endpoint providers connection local gpu device swarm model", "Model connection editing is unavailable in this workspace.",
            Actions: [Open("Models and connection setup", "Open Models. Choose Add model → Cloud provider for the existing connection form, or Dulche catalogue for device profiles, GPU connections and Swarm configuration.", "browse://home/models"),
                Panel("Model routes", "Review available choices and provider routing in Model settings.", HomeSettingsOwner.ModelPicker),
                Related("local-models", "Review the installed-model and device-residency settings.")]),
        new("ai-voice", "ai", "Voice Settings", "wave", "Voice routes and session controls.",
            Availability: "Voice route and source preferences are unavailable in this workspace.",
            Actions: [Launch("Vision & Voice", "Open the voice and capture workspace when available.", "voice-vision")]),
        new("security", "ai", "Security and Privacy", "shield", "Review permissions, privacy and execution boundaries.",
            Actions: [Related("security-permissions"), Related("security-privacy"), Related("security-sandbox")]),
        new("security-general", "ai", "Resource Permissions", "shield", "Set resource limits for individual tools.",
            "sessions sign in", "Review devices in your account profile.",
            Actions: [Related("account-profile"), Related("security-permissions")]),
        new("security-permissions", "ai", "Permissions", "shield", "Review app access, approval defaults and model rules.",
            "trust grants grant revoke model restrictions model permissions blocked tools actions", "Editing account-wide grants is unavailable here.",
            Actions: [Open("Permission activity", "Review recorded permission requests and decisions in Events.", "browse://home/events")]),
        new("security-sandbox", "ai", "Sandbox", "test", "Execution, file and network boundaries.",
            Availability: "Host sandbox policy controls are unavailable in this workspace.",
            Actions: [Related("security-permissions", "Review shared permissions and active app grants."),
                Open("Command & permission activity", "Review recorded permission requests and command decisions in Events.", "browse://home/events"),
                Launch("Spaces", "Review agent task permissions inside Spaces.", "spaces")]),
        new("security-privacy", "account", "Privacy & Diagnostics", "shield", "Review how information is stored and processed.",
            "processing memory storage", "Account-wide processing and memory controls are unavailable here.",
            Actions: [Related("haven-history", "Manage this profile’s browsing history.")]),
        new("account", "global", "Account & Privacy", "user", "Profile, plan, storage and connected devices."),
        new("account-security", "account", "Account Security", "shield", "Review your account and signed-in sessions.",
            "devices sessions revoke verification", Actions: [Related("account-profile"),
                Panel("Account and sessions", "Review signed-in devices and sign out other sessions.", HomeSettingsOwner.Profile)]),
        new("account-profile", "account", "Account Details", "user", "Sign in, review your devices and manage two-step verification.", "name email sign in authenticator cloud password",
            Actions: [Panel("CAKE ID", "Open the existing account provider.", HomeSettingsOwner.Profile)]),
        new("account-subscriptions", "account", "Subscriptions", "file", "Your plan and available resources.",
            "billing entitlement payment", "Plan selection and billing management are unavailable here.",
            Actions: [Related("account-storage")]),
        new("account-storage", "account", "Storage", "data", "Keep files in your personal 9to1 cloud.",
            "cloud files upload download devices",
            "Connect your personal cloud to see your files here.", Actions: [Related("account-profile")]),
        new("sync", "global", "Sync, Mesh & Devices", "agents", "Manage connections to other devices."),
        new("account-mesh", "sync", "Mesh & Paired Devices", "agents", "Review connected devices and shared resources.",
            Actions: [Launch("Mesh", "Open the Mesh workspace for its current devices and connection status.", "mesh")]),
        new("local-general", "local", "Device services", "window", "Services, storage and preferences for this device.",
            "settings storage disk recovery device services updates diagnostics runtime",
            "Device storage, background service and recovery controls are unavailable here.",
            Actions: [Related("haven-storage-cache", "Review device storage use and rebuildable caches."),
                Related("haven-services", "Review background services, recovery and diagnostics."),
                Related("haven-model-memory", "Review local model runtime residency and memory."),
                Related("local-apps"), Related("local-models"), Related("local-notifications")]),
        new("window-startup", "local", "Window, Display & Startup", "window", "Choose how Haven starts on this device.",
            "open home restore previous tabs startup display scale", Actions: [Related("layout"), Related("accessibility")]),
        new("advanced", "local", "Updates, Diagnostics & Debug", "sliders", "Diagnostics for troubleshooting and development on this device.",
            "debug mode diagnostics chat composer attachments troubleshooting fork audit models bug reports developer"),
        new("contextual-agents", "coordinate", "Contextual agents", "sparkles", "Agents running alongside your projects on this device.",
            "contextual agents lifecycle activate stop workspace lease capabilities",
            "No contextual agents are installed yet. Agents registered by Haven or an app appear here.",
            Actions: [Launch("Spaces", "Open the app that owns task workspaces.", "spaces")]),
        new("active-work", "coordinate", "Active work", "layers", "Tasks and conversations that can continue on this device.",
            "active work continue interrupted return close workspace draft pending decisions",
            "No active work is recorded yet. Start a task from Spaces and it will appear here.",
            Actions: [Launch("Spaces", "Open the app that owns task workspaces.", "spaces")]),
        new("scheduled-work", "organise", "Scheduled work", "calendar", "Schedules and Repeat rules that run checks and retain their results.",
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
        new("local-models", "ai", "Installed Models", "cpu", "Models and runtime resources on this device.",
            "model files memory residency ollama", "Local model files, residency and memory limits cannot be managed here.",
            Actions: [Open("Discover models", "Browse the model catalogue.", "browse://home/models"),
                Panel("Model settings", "Review currently configured model choices.", HomeSettingsOwner.ModelPicker)]),
        new("notifications", "global", "Notifications & Focus", "bell", "Manage your notification inbox."),
        new("local-notifications", "notifications", "Notification Behaviour", "bell", "Notifications on this device.",
            "quiet hours delivery sound", "Notification delivery, sound and quiet-hours preferences are unavailable here.",
            Actions: [Panel("Notifications", "Open your current notifications.", HomeSettingsOwner.Notifications)]),
        new("haven-general", "global", "Browser & Web", "browse", "Manage browsing, engines and saved pages.", "browse engine history startup restore tabs"),
        new("browser-engines", "haven-general", "Browser Engines", "browse", "Choose the engine used for new pages."),
        new("extensions", "haven-general", "Extensions", "plugin", "Manage installed browser extensions."),
        new("developer-tools", "haven-general", "Developer Tools", "layout", "Set the defaults for the next time you open Developer Tools.",
            "devtools inspector network log console elements cache dock detached"),
        new("site-permissions", "haven-general", "Site Permissions & Privacy", "shield", "Review site permissions and exceptions."),
        new("navigation", "global", "Navigation, Shortcuts & Input", "layout", "Configure keyboard and pointer behaviour."),
        new("haven-newtab", "appearance", "New Tab", "window", "Explore and your Home destinations.",
            "new tab background sidebar shortcuts layout",
            Actions: [Open("Customise Explore", "Change the clock, background and shortcuts.", "browse://newtab/customise", "Customise"),
                Open("Home sidebar", "Arrange destinations, apps and links.", "browse://home/settings/settings-sidebar", "Customise"),
                Open("Explore", "Open your start page in a new tab.", "browse://newtab"),
                Open("Dashboard", "View your work and arrange widgets.", "browse://home/dashboard")]),
        new("haven-tabs-address", "appearance", "Tabs & address", "layout", "Controls for the active tab and address bar.",
            "tab search address mode switcher toolbar restore startup", Actions: [
                Related("layout", "Arrange the controls on your toolbar."),
                Related("haven-newtab", "Shortcuts, background and sidebar."),
                Related("haven-key-navigation", "View keyboard shortcuts for navigation.")]),
        new("haven-bookmarks", "haven-general", "Bookmarks, History & Search", "bookmark", "Saved pages, app locations and shortcuts.",
            "bookmarks saved destinations"),
        new("haven-pinned", "haven-general", "Pinned destinations", "bookmark", "Shortcuts available on the New Tab page.",
            Actions: [Open("New Tab shortcuts", "Add a destination, edit its name or remove its shortcut.", "browse://newtab/customise", "Edit shortcuts")]),
        new("haven-shortcut-order", "haven-general", "Shortcut order", "bookmark", "The order of shortcuts on New Tab.",
            Actions: [Open("Shortcut order", "Choose Edit on a shortcut to move it earlier or later.", "browse://newtab/customise", "Arrange shortcuts"),
                Related("haven-pinned")]),
        new("haven-history", "haven-general", "History", "history", "Browsing history and navigation in the active tab.",
            "previous web visits"),
        new("haven-tab-history", "haven-general", "Back & forward", "history", "Move through the active tab’s history.",
            "back forward previous next", "Use the Back and Forward buttons in the tab bar when the current tab has history.",
            Actions: [Open("Browse history", "Review past web visits in this profile.", "browse://history")]),
        new("haven-recent-files", "haven-general", "Recent files", "folder", "Return to recent work through the Home Library.",
            Actions: [Open("Home Library", "Open the current profile’s file and activity list.", "browse://home/library")]),
        new("haven-shortcuts", "navigation", "Keybind Mappings", "settings", "Choose keys for Haven actions and saved automations.",
            "keyboard shortcut keybind automation focus key remap reload find replace",
            Actions: [Related("accessibility", "Review focus and navigation preferences.")]),
        new("haven-key-navigation", "navigation", "Navigation", "layout", "Keys for moving between controls.",
            "keyboard next previous control tab shift+tab",
            Actions: [Related("haven-key-menus", "See keys for activating controls and dismissing menus."), Related("accessibility")]),
        new("haven-key-menus", "navigation", "Menus & focus", "settings", "Keys for activating controls and closing popovers.",
            "keyboard menu escape enter space activate focus", Actions: [Related("accessibility")]),
        new("haven-performance", "local", "Hardware, GPU & Compute", "cpu", "Manage local model and compute resources.",
            Actions: [Related("local-models"), Related("ai-providers"), Related("haven-model-memory")]),
        new("haven-services", "local", "Services", "settings", "Background services, recovery and diagnostics for this device.",
            Actions: [Related("local-general")]),
        new("haven-model-memory", "local", "Models & memory", "cpu", "Local model files and runtime memory.",
            Actions: [Related("local-models")]),
        new("haven-storage-cache", "local", "Storage, Cache & Downloads", "data", "Disk usage and rebuildable caches on this device.",
            Actions: [Related("local-general"), Related("local-apps")]),
        new("work", "apps", "Work Apps", "file", "Documents, presentations and boards."),
        new("coordinate", "apps", "Coordinate Apps", "agents", "Spaces, Voice & Vision and active tasks."),
        new("develop", "apps", "Develop Apps", "layout", "Build, Games and development tools."),
        new("create", "apps", "Create Apps", "palette", "Image, audio and video tools."),
        new("organise", "apps", "Organise & Experiment Apps", "apps", "Files, communications, planning and experiments."),
        new("apps-shared", "ai", "Inference Settings", "sliders", "Choose model switching, conversation and context defaults.",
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
            ("picture", "Frame", "picture"), ("wave", "Wave", "wave"), ("motion", "Motion", "motion"),
            ("connect", "Connect", "connect"), ("maps", "Maps", "maps"), ("shelf", "Shelf", "shelf"),
            ("ai-studio", "AI Studio", "ai-studio"), ("terminal", "Terminal", "terminal"),
            ("vision-and-voice", "Voice & Vision", "voice-vision"), ("cards", "Decks", "cards"),
            ("play", "Play", "play"), ("games", "Games", "games"), ("link", "Link", "link"),
            ("prototype", "Prototype", "prototype"), ("paths", "Paths", "paths"),
            ("mini-computer", "Virtual Computer", "mini-computer"),
            ("admin", "Admin", "admin"), ("launcher", "Launcher", "launcher")
        ];

        static string Section(string app) => app switch
        {
            "write" or "present" or "boards" or "canvas" or "forms" or "cards" => "work",
            "spaces" or "vision-and-voice" => "coordinate",
            "build" or "games" or "data" or "terminal" or "mini-computer" => "develop",
            "picture" or "wave" or "motion" => "create",
            _ => "organise"
        };
        return apps.Select(app => new Destination("app-" + app.Key, Section(app.Key), app.Label, "apps",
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
        "settings-app-replay" => "app-play",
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
        "notifications" => "settings-notifications-focus",
        "local-notifications" => "settings-notifications",
        _ => "settings-" + destination.Key
    };

    private static readonly Dictionary<string, Destination> ByKey = Destinations.ToDictionary(item => item.Key);
    internal static Destination Get(string key) => ByKey[key];
    internal static bool TryGet(string key, out Destination destination) => ByKey.TryGetValue(key, out destination!);
    private static readonly Dictionary<string, string[]> SectionOrder = new()
    {
        ["global"] = ["appearance", "ai", "haven-general", "navigation", "notifications", "sync", "account"],
        ["appearance"] = ["theme", "theme-options", "fonts", "layout", "accessibility"],
        ["ai"] = ["local-models", "ai-providers", "ai-personalisation", "ai-plugins", "ai-skills",
            "security", "security-permissions", "security-general", "security-sandbox", "apps-shared",
            "context-compaction", "ai-voice"],
        ["haven-general"] = ["browser-engines", "extensions", "site-permissions", "haven-bookmarks", "developer-tools"],
        ["account"] = ["account-profile", "account-security", "account-subscriptions", "security-privacy"],
        ["local"] = ["haven-performance", "haven-storage-cache", "window-startup", "local-general", "local-apps",
            "haven-services", "haven-model-memory", "advanced"]
    };

    internal static IEnumerable<Destination> Children(string key)
    {
        var children = Destinations.Where(item => item.Parent == key);
        if (!SectionOrder.TryGetValue(key, out var order)) return children;
        return children.OrderBy(item =>
        {
            var index = Array.IndexOf(order, item.Key);
            return index < 0 ? int.MaxValue : index;
        });
    }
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
