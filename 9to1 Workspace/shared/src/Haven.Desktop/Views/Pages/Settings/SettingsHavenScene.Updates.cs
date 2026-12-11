/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Desktop/Views/Pages/Settings/SettingsHavenScene.Updates.cs, a partial of the Haven.UI Settings scene.
 * What: This file owns the Updates section: installation source, current version, platform/build, latest known state, channel select, background-checks toggle, check/download/apply/cancel controls with live progress.
 * How: Builds through the shared scene helpers (Section/Card/Heading/Muted/SettingRow) so tokens, typography and interaction stay canonical; rendering is driven by SettingsHavenPage via SetUpdateStatus.
 * Why: Users need one honest place describing how their copy of Haven receives updates without pretending Store-managed installs are Haven-controlled.
 * Maintenance: Keep every state string honest; never imply an update installed or that staged packages replaced running binaries.
 */

using Haven.Core;
using Haven.Infrastructure;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Settings;

internal sealed partial class SettingsHavenScene
{
    public HavenText UpdatesInstallSourceText { get; private set; } = null!;
    public HavenText UpdatesCurrentVersionText { get; private set; } = null!;
    public HavenText UpdatesLatestStateText { get; private set; } = null!;
    public Select UpdatesChannelSelect { get; private set; } = null!;
    public Toggle UpdatesBackgroundChecksToggle { get; private set; } = null!;
    public HavenButton UpdatesCheckNowButton { get; private set; } = null!;
    public HavenButton UpdatesDownloadButton { get; private set; } = null!;
    public HavenButton UpdatesApplyRestartButton { get; private set; } = null!;
    public HavenButton UpdatesCancelButton { get; private set; } = null!;
    public HavenText UpdatesPlatformText { get; private set; } = null!;
    public HavenText UpdatesStatusText { get; private set; } = null!;

    private Container BuildUpdates()
    {
        var section = Section("Settings.Updates");
        var card = Card("Settings.Updates.Card");
        card.Add(Heading("Settings.Updates.Heading", "Updates", 18));
        card.Add(Muted("Settings.Updates.Description",
            "Shows how this copy of 9to1 receives updates. Microsoft Store installs are updated by the Store itself; direct installs download hash-verified, signed packages for this exact platform and apply them through the separate updater on restart."));

        UpdatesInstallSourceText = Muted("Settings.Updates.InstallSource", "Installation source: detecting…");
        UpdatesCurrentVersionText = Muted("Settings.Updates.CurrentVersion", "Current version: unknown");
        UpdatesPlatformText = Muted("Settings.Updates.Platform", "Platform: detecting…");
        UpdatesLatestStateText = Muted("Settings.Updates.LatestState", "No update check has run in this session.");

        UpdatesChannelSelect = NewSelect("Settings.Updates.Channel", ["Stable", "Preview", "Development", "Rolling preview"]);
        UpdatesChannelSelect.Accessibility.AccessibleName = "Update channel";
        UpdatesBackgroundChecksToggle = NewToggle("Settings.Updates.BackgroundChecks");
        UpdatesBackgroundChecksToggle.Accessibility.AccessibleName = "Background update checks";
        UpdatesCheckNowButton = new HavenButton
        {
            Name = "Settings.Updates.CheckNow",
            Content = "Check now",
            Variant = ButtonVariant.Secondary
        };
        UpdatesCheckNowButton.Accessibility.AccessibleName = "Check for updates now";
        UpdatesDownloadButton = new HavenButton
        {
            Name = "Settings.Updates.Download",
            Content = "Download update",
            Variant = ButtonVariant.Primary
        };
        UpdatesDownloadButton.Accessibility.AccessibleName = "Download the available update";
        UpdatesApplyRestartButton = new HavenButton
        {
            Name = "Settings.Updates.ApplyRestart",
            Content = "Restart to apply update",
            Variant = ButtonVariant.Primary
        };
        UpdatesApplyRestartButton.Accessibility.AccessibleName = "Restart 9to1 to apply the downloaded update";
        UpdatesCancelButton = new HavenButton
        {
            Name = "Settings.Updates.Cancel",
            Content = "Cancel download",
            Variant = ButtonVariant.Secondary
        };
        UpdatesCancelButton.Accessibility.AccessibleName = "Cancel the current update download";

        card.Add(UpdatesInstallSourceText);
        card.Add(UpdatesCurrentVersionText);
        card.Add(UpdatesPlatformText);
        card.Add(UpdatesLatestStateText);
        card.Add(SettingRow("Update channel", "Release lane used when checking for updates. Rolling preview is the explicit opt-in to frequent signed rolling builds for this exact platform.", UpdatesChannelSelect));
        card.Add(SettingRow("Background update checks", "Let 9to1 check for updates while it runs in the background.", UpdatesBackgroundChecksToggle));
        card.Add(UpdatesCheckNowButton);
        card.Add(UpdatesDownloadButton);
        card.Add(UpdatesApplyRestartButton);
        card.Add(UpdatesCancelButton);
        card.Add(Muted("Settings.Updates.ApplyNote",
            "Applying an update restarts 9to1. The separate updater waits for a clean exit, verifies the signed package for this platform, swaps versions atomically, probes the new build, and rolls back if it fails. Open work is never overwritten — save before restarting."));
        UpdatesStatusText = Muted("Settings.Updates.Status", string.Empty);
        UpdatesStatusText.SetValue(HavenProperties.MinHeight, HavenLength.Px(24));
        card.Add(UpdatesStatusText);
        section.Add(card);
        return section;
    }

    /// <summary>
    /// Renders one update status report honestly. <paramref name="feedsConfigured"/> is false while the release-feed URLs
    /// remain on the placeholder template, which must read as "not yet configured" rather than as a silent failure.
    /// </summary>
    public void SetUpdateStatus(UpdateStatusReport report, bool feedsConfigured)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sourceLabel = report.Source switch
        {
            InstallationSource.MicrosoftStore => "Microsoft Store",
            InstallationSource.DirectInstall => "Direct install",
            _ => "Unconfirmed"
        };
        var storeControlled = report.StoreManaged || report.Source == InstallationSource.MicrosoftStore;

        UpdatesInstallSourceText.Content = storeControlled
            ? $"Installation source: {sourceLabel} (Store-managed)"
            : report.Source == InstallationSource.Unknown
                ? $"{sourceLabel} — signals were inconclusive, treated as a direct install"
                : $"Installation source: {sourceLabel}";
        UpdatesCurrentVersionText.Content = $"Current version: {(string.IsNullOrWhiteSpace(report.CurrentVersion) ? "unknown" : report.CurrentVersion)}";
        UpdatesPlatformText.Content = DescribePlatform();
        UpdatesLatestStateText.Content = DescribeUpdateState(report);

        UpdatesChannelSelect.SetValue(HavenProperties.Enabled, !storeControlled);
        var busy = report.State is UpdateState.Checking or UpdateState.Downloading or UpdateState.PreparingInstall or UpdateState.RestartingForUpdate;
        UpdatesCheckNowButton.SetValue(HavenProperties.Enabled, !busy);
        UpdatesDownloadButton.SetValue(HavenProperties.Enabled,
            !storeControlled && feedsConfigured && report.State is UpdateState.Available or UpdateState.Failed);
        UpdatesDownloadButton.Content = report.State == UpdateState.Failed ? "Retry download" : "Download update";
        UpdatesApplyRestartButton.SetValue(HavenProperties.Enabled,
            !storeControlled && feedsConfigured && report.State == UpdateState.StagedPendingRestart);
        UpdatesCancelButton.SetValue(HavenProperties.Enabled, report.State == UpdateState.Downloading);
        UpdatesStatusText.Content = ComposeUpdateStatusLine(report, storeControlled, feedsConfigured);
    }

    private static string DescribeUpdateState(UpdateStatusReport report) => report.State switch
    {
        UpdateState.Checking => "Checking for updates…",
        UpdateState.Available when report.AvailableVersion is { } available
            => $"Version {available} is available to download and stage.",
        UpdateState.Downloading => report.DownloadPercent is { } percent
            ? $"Downloading update… {percent}%"
            : "Downloading update…",
        UpdateState.StagedPendingRestart when report.AvailableVersion is { } staged
            => $"Version {staged} is verified and staged. Use “Restart to apply update” — the separate updater swaps, probes and rolls back on failure.",
        UpdateState.StagedPendingRestart
            => "A verified package is staged. Use “Restart to apply update” to apply it.",
        UpdateState.PreparingInstall => "Preparing the update for the separate updater…",
        UpdateState.RestartingForUpdate => "Restarting to apply the update…",
        UpdateState.RolledBack => "The new build failed its probe and the previous version was restored.",
        UpdateState.AppliedAndVerified => "The update was applied and the new build verified.",
        UpdateState.UpToDate => report.StoreManaged
            ? "Nothing for 9to1 to act on — the Microsoft Store owns availability."
            : "You are up to date.",
        UpdateState.Failed => "The last update check did not complete.",
        _ => "No update check has run in this session."
    };

    private static string DescribePlatform()
    {
        string platform;
        try { platform = RollingPlatform.GetCurrentPlatformId(); }
        catch (PlatformNotSupportedException) { platform = "unsupported by the rolling lane"; }
        var (_, build, revision) = RollingUpdateProbe.CurrentBuildInfo();
        var buildText = build > 0 ? $"build {build}" : "build unknown";
        var revisionText = string.IsNullOrWhiteSpace(revision) ? string.Empty : $"revision {revision}";
        return $"Platform: {platform} · {buildText}{(revisionText.Length > 0 ? $" · {revisionText}" : string.Empty)}";
    }

    private static string ComposeUpdateStatusLine(UpdateStatusReport report, bool storeControlled, bool feedsConfigured)
    {
        var lines = new List<string>(2);
        if (storeControlled)
        {
            lines.Add("Updates are managed by the Microsoft Store.");
        }
        else if (!feedsConfigured)
        {
            lines.Add("Update feeds are not yet configured in this build, so update checks cannot reach a release feed.");
        }
        if (!string.IsNullOrWhiteSpace(report.Message))
        {
            lines.Add(report.Message);
        }
        return lines.Count == 0 ? string.Empty : string.Join(" ", lines);
    }
}
