using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;
using HavenOS.Home.Discover;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DiscoverView = Haven.Desktop.Views.Pages.Home.HomeDiscoverPage;

namespace Haven.Desktop.Tests;

public sealed partial class HomeDulcheIntegrationTests
{
    [AvaloniaFact]
    public async Task Gpu_settings_save_multiple_physical_devices_and_show_pending_runtime_qualification()
    {
        var root = Directory.CreateTempSubdirectory("dulche-gpus-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var handler = new GpuSettingsHandler();
        using var theme = new CuiThemePreferenceContext(new ModelsThemeSource("Glow"));
        var page = GpuSettingsPage(root.FullName, handler, theme);
        var window = new Window { Width = 720, Height = 850, Content = page };
        try
        {
            window.Show(); await page.ActivateAsync(timeout.Token); await OpenFirstModelAsync(page, timeout.Token);
            await SelectModelSectionAsync(page, "dulche-view-performance", timeout.Token);
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.Contains("Native Thunder inference: Not qualified", ModelUiNamed<TextBlock>(page, "GPU runtime qualification").Text);
            Assert.Contains("Cross-VM native qualification pending", ModelUiNamed<TextBlock>(page, "GPU runtime qualification").Text);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text == "Isolated in a VM; uses Volta Forever for maximum compatibility.");
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text?.Contains("Unavailable · VM runtime is not qualified") == true);

            await ClickGpuAsync(page, "Select Tesla V100 for inference", timeout.Token);
            // Both authored mode choices are real actions. Restore the supported
            // V100 connection before saving the selected mixed physical pool.
            await ClickGpuAsync(page, "Modern Generation connection for Tesla V100", timeout.Token);
            await ClickGpuAsync(page, "Tesla V100 connection for Tesla V100", timeout.Token);
            Assert.True(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            ModelUiLayout(window);
            AssertModelsFit(page, "dulche-inference-gpus", "dulche-gpu-save", "dulche-gpu-refresh");
            ModelUiControl<Control>(page, "dulche-inference-gpus").BringIntoView(); ModelUiLayout(window);
            CaptureModelsFrame(window, "Glow", "gpu-settings-unsaved", new Size(720, 850));
            await SelectModelSectionAsync(page, "dulche-gpu-save", timeout.Token);

            var saved = Assert.Single(handler.Saves);
            Assert.Equal(4L, saved["revision"]!.GetValue<long>());
            var devices = saved["devices"]!.AsArray();
            Assert.Equal(2, devices.Count);
            Assert.Equal("GPU-modern-fixture", devices[0]!["id"]!.ToString());
            Assert.Equal("modern", devices[0]!["connection_kind"]!.ToString());
            Assert.True(devices[0]!["enabled"]!.GetValue<bool>());
            Assert.Equal("GPU-volta-fixture", devices[1]!["id"]!.ToString());
            Assert.Equal("tesla-v100-vm", devices[1]!["connection_kind"]!.ToString());
            Assert.True(devices[1]!["enabled"]!.GetValue<bool>());
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.Contains("saved for the next model start", ModelUiNamed<TextBlock>(page, "GPU connection settings status").Text);
            Assert.Contains("Not qualified", ModelUiNamed<TextBlock>(page, "GPU runtime qualification").Text);
            ModelUiLayout(window);
            CaptureModelsFrame(window, "Glow", "gpu-settings-saved", new Size(720, 850));
            Assert.Empty(handler.RuntimeWrites);
        }
        finally { await page.CloseAndDrainAsync(); window.Content = null; window.Close(); root.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gpu_settings_retain_rejected_drafts_during_poll_and_only_reload_discards_them(bool revisionConflict)
    {
        var root = Directory.CreateTempSubdirectory("dulche-gpu-conflict-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var handler = new GpuSettingsHandler { RejectSave = true, ChangeRevisionOnReject = revisionConflict };
        var page = GpuSettingsPage(root.FullName, handler);
        var window = new Window { Width = 1000, Height = 800, Content = page };
        try
        {
            window.Show(); await page.ActivateAsync(timeout.Token); await OpenFirstModelAsync(page, timeout.Token);
            await SelectModelSectionAsync(page, "dulche-view-performance", timeout.Token);
            await ClickGpuAsync(page, "Select Tesla V100 for inference", timeout.Token);
            var reads = handler.GpuReads;
            await SelectModelSectionAsync(page, "dulche-gpu-save", timeout.Token);
            await ModelUiWaitAsync(() => handler.GpuReads > reads, timeout.Token);
            Assert.True(await page.TryPrepareToCloseAsync(timeout.Token));
            Assert.NotNull(await WaitForNamedAsync<Button>(page, "Remove Tesla V100 for inference", timeout.Token));
            Assert.Equal(!revisionConflict, ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.Contains(revisionConflict ? "changed elsewhere" : "not saved",
                ModelUiNamed<TextBlock>(page, "GPU connection settings status").Text);

            await SelectModelSectionAsync(page, "dulche-gpu-refresh", timeout.Token);
            Assert.NotNull(await WaitForNamedAsync<Button>(page, "Select Tesla V100 for inference", timeout.Token));
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.Single(handler.Saves);
            Assert.Empty(handler.RuntimeWrites);
        }
        finally { await page.CloseAndDrainAsync(); window.Content = null; window.Close(); root.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Gpu_settings_capture_click_intent_and_reject_stale_events_while_home_admission_is_held()
    {
        var root = Directory.CreateTempSubdirectory("dulche-gpu-admission-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var handler = new GpuSettingsHandler();
        var admission = new HeldModelsAdmission();
        var page = GpuSettingsPage(root.FullName, handler);
        page.BindOriginalAdmission(admission.AdmitAsync);
        var window = new Window { Width = 1000, Height = 800, Content = page };
        try
        {
            window.Show(); await page.ActivateAsync(timeout.Token); await OpenFirstModelAsync(page, timeout.Token);
            await SelectModelSectionAsync(page, "dulche-view-performance", timeout.Token);
            await ClickGpuAsync(page, "Select Tesla V100 for inference", timeout.Token);
            var toggle = await WaitForNamedAsync<Button>(page, "Remove Tesla V100 for inference", timeout.Token);
            var modern = await WaitForNamedAsync<Button>(page, "Modern Generation connection for Tesla V100", timeout.Token);
            admission.Hold = true;
            ModelUiControl<Button>(page, "dulche-gpu-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await admission.Entered.Task.WaitAsync(timeout.Token);
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.False(toggle.IsEnabled);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            modern.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(handler.Saves);
            admission.Release.TrySetResult();
            Assert.True(await page.TryPrepareToCloseAsync(timeout.Token));
            var saved = Assert.Single(handler.Saves);
            Assert.True(saved["devices"]![1]!["enabled"]!.GetValue<bool>());
            Assert.Equal("tesla-v100-vm", saved["devices"]![1]!["connection_kind"]!.ToString());
            Assert.Empty(handler.RuntimeWrites);
        }
        finally
        {
            admission.Release.TrySetResult();
            await page.CloseAndDrainAsync(); window.Content = null; window.Close(); root.Delete(true);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gpu_settings_explain_empty_inventory_or_authoritative_busy_state(bool empty)
    {
        var root = Directory.CreateTempSubdirectory("dulche-gpu-unavailable-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var handler = new GpuSettingsHandler();
        if (empty) handler.Snapshot["devices"] = new JsonArray();
        else
        {
            handler.Snapshot["can_apply"] = false;
            handler.Snapshot["apply_reason"] = "A model transition is active.";
        }
        var page = GpuSettingsPage(root.FullName, handler);
        var window = new Window { Width = 1000, Height = 800, Content = page };
        try
        {
            window.Show(); await page.ActivateAsync(timeout.Token); await OpenFirstModelAsync(page, timeout.Token);
            await SelectModelSectionAsync(page, "dulche-view-performance", timeout.Token);
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.Contains(empty ? "No GPUs have been reported" : "A model transition is active",
                ModelUiNamed<TextBlock>(page, "GPU connection settings status").Text);
            if (empty)
                Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "dulche-gpu-toggle");
            else
                Assert.False((await WaitForNamedAsync<Button>(page, "Select Tesla V100 for inference", timeout.Token)).IsEnabled);
            await SelectModelSectionAsync(page, "dulche-gpu-refresh", timeout.Token);
            Assert.Empty(handler.Saves);
            Assert.Empty(handler.RuntimeWrites);
        }
        finally { await page.CloseAndDrainAsync(); window.Content = null; window.Close(); root.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData("{}")]
    [InlineData("not-json")]
    public async Task Gpu_settings_unavailable_response_does_not_disconnect_model_controls(string response)
    {
        var root = Directory.CreateTempSubdirectory("dulche-gpu-legacy-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var handler = new GpuSettingsHandler { GpuReadOverride = response };
        var page = GpuSettingsPage(root.FullName, handler);
        var window = new Window { Width = 1000, Height = 800, Content = page };
        try
        {
            window.Show(); await page.ActivateAsync(timeout.Token); await OpenFirstModelAsync(page, timeout.Token);
            Assert.True(ModelUiControl<Button>(page, "dulche-toggle").IsEffectivelyEnabled);
            await SelectModelSectionAsync(page, "dulche-view-performance", timeout.Token);
            Assert.Contains("GPU settings unavailable", ModelUiNamed<TextBlock>(page, "GPU connection settings status").Text);
            Assert.False(ModelUiControl<Button>(page, "dulche-gpu-save").IsEnabled);
            Assert.True(ModelUiControl<Button>(page, "dulche-gpu-refresh").IsEnabled);
            Assert.Empty(handler.RuntimeWrites);
            Assert.Empty(handler.Saves);
        }
        finally { await page.CloseAndDrainAsync(); window.Content = null; window.Close(); root.Delete(true); }
    }

    private static DiscoverView GpuSettingsPage(string root, GpuSettingsHandler handler, CuiThemePreferenceContext? theme = null) =>
        new(new HomeDiscoverCatalog([]), null, null, new DulcheLocalClient(new UserPreferencesService(new Paths(root)), handler), theme: theme);

    private static async Task ClickGpuAsync(DiscoverView page, string name, CancellationToken token)
    {
        var button = await WaitForNamedAsync<Button>(page, name, token);
        Assert.True(button.IsEffectivelyEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (TopLevel.GetTopLevel(page) is Window window) ModelUiLayout(window);
    }

    private sealed class GpuSettingsHandler : HttpMessageHandler
    {
        public string? GpuReadOverride { get; init; }
        public bool RejectSave { get; init; }
        public bool ChangeRevisionOnReject { get; init; }
        public int GpuReads { get; private set; }
        public List<JsonNode> Saves { get; } = [];
        public List<string> RuntimeWrites { get; } = [];
        public JsonObject Snapshot { get; } = JsonNode.Parse("""
            {
              "schema":1,"revision":4,"selection_state":"automatic","apply":"next-start","can_apply":true,
              "options":[{"id":"modern","label":"Modern Generation"},{"id":"tesla-v100-vm","label":"Tesla V100"}],
              "devices":[
                {"id":"GPU-modern-fixture","name":"RTX 5080","connection_kind":"modern","enabled":true,"available":true,"reason":""},
                {"id":"GPU-volta-fixture","name":"Tesla V100","connection_kind":"tesla-v100-vm","enabled":false,"available":false,"reason":"VM runtime is not qualified"}
              ],
              "qualification":{
                "native_thunder":{"ready":false,"reason":"Native runtime is not qualified."},
                "mixed_gpu":{"ready":false,"reason":"Cross-VM native qualification pending."}
              }
            }
            """)!.AsObject();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/inference/gpus")
            {
                if (request.Method == HttpMethod.Get)
                {
                    GpuReads++;
                    if (GpuReadOverride is { } response) return Reply(response);
                }
                else
                {
                    var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                    Saves.Add(body.DeepClone());
                    if (RejectSave)
                    {
                        if (ChangeRevisionOnReject) Snapshot["revision"] = Snapshot["revision"]!.GetValue<long>() + 1;
                        return Reply("""{"error":"GPU settings changed or inference is busy"}""", HttpStatusCode.Conflict);
                    }
                    foreach (var row in body["devices"]!.AsArray())
                    {
                        var target = Snapshot["devices"]!.AsArray().Single(device => device!["id"]!.ToString() == row!["id"]!.ToString())!;
                        target["enabled"] = row!["enabled"]!.DeepClone();
                        target["connection_kind"] = row["connection_kind"]!.DeepClone();
                    }
                    Snapshot["revision"] = Snapshot["revision"]!.GetValue<long>() + 1;
                    Snapshot["selection_state"] = "configured";
                }
                return Reply(Snapshot.ToJsonString());
            }
            if (request.Method == HttpMethod.Post && (path.StartsWith("/v1/models/", StringComparison.Ordinal) || path == "/v1/chat/completions"))
                RuntimeWrites.Add(path);
            return Reply(path switch
            {
                "/v1/status" => """{"phase":"ready","stop_all":false,"models":[{"id":"one","name":"Model One","state":"unloaded","can_start":true,"context":524288}],"agents":[],"resources":{}}""",
                "/v1/inference/capabilities" => """{"optimise":{"supported":false},"adapters":{"supported":false}}""",
                "/v1/models/one/profiles" => """{"items":[{"id":"current","name":"Current","settings":{"context":524288}}]}""",
                _ => "{}"
            });
        }

        private static HttpResponseMessage Reply(string data, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(data, Encoding.UTF8, "application/json") };
    }
}
