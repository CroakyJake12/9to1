using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Mesh;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private string? _meshReturnTabKey;

    public void OpenMeshDashboard()
    {
        const string key = "haven-mesh";
        var existing = OpenTabs.FirstOrDefault(item => item.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var previous = SelectedTab;
        if (previous is not null && !previous.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            _meshReturnTabKey = previous.Key;
        var services = global::Haven.Desktop.App.Services
            ?? throw new InvalidOperationException("9to1 services are unavailable while opening Mesh.");
        var page = new MeshPage(new MeshPageViewModel(services.GetRequiredService<MeshCoordinator>()));
        AddOrSelectTab(key, "Mesh", page, closeable: true, surface: HavenSurface.Mesh);
    }

    private void BackFromMesh()
    {
        if (SelectedTab is null) return;
        var previous = _meshReturnTabKey is { Length: > 0 } key
            ? OpenTabs.FirstOrDefault(tab => tab.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            : null;
        if (previous is not null && !ReferenceEquals(previous, SelectedTab) && previous.Page is not MeshPage)
        {
            SelectedTab = previous;
            return;
        }
        var fallback = OpenTabs.FirstOrDefault(tab => !ReferenceEquals(tab, SelectedTab) && tab.Page is not MeshPage);
        if (fallback is not null)
        {
            SelectedTab = fallback;
            return;
        }
        _ = OpenHomeAsync();
    }
}
