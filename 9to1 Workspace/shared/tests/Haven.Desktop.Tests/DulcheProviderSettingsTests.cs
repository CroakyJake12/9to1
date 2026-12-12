using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;

namespace Haven.Desktop.Tests;

public sealed class DulcheProviderSettingsTests
{
    private sealed record TempPaths(string DataDirectory) : IAppPaths
    {
        public string DatabasePath => Path.Combine(DataDirectory, "data.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }

    [AvaloniaFact]
    public async Task Failed_refresh_replaces_the_checking_state_with_unavailable()
    {
        var temp = Directory.CreateTempSubdirectory("dulche-provider-settings-");
        try
        {
            var preferences = new UserPreferencesService(new TempPaths(temp.FullName));
            var missingSocket = Path.Combine(temp.FullName, "missing.sock");
            var client = new DulcheLocalClient(preferences, missingSocket);
            using var settings = new HomeDulcheExternalSettings(client,
                (body, token) => body(token));
            var window = new Window { Width = 900, Height = 700, Content = settings };
            window.Show();
            try
            {
                settings.Activate();
                var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
                string? StateText() => settings.GetVisualDescendants().OfType<TextBlock>()
                    .Select(block => block.Text)
                    .FirstOrDefault(text => text?.Contains("Local service unavailable", StringComparison.Ordinal) == true);
                while (DateTimeOffset.UtcNow < deadline && StateText() is null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    await Task.Delay(50);
                }
                Assert.NotNull(StateText());
            }
            finally { window.Close(); }
        }
        finally { temp.Delete(recursive: true); }
    }
}
