using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Haven.Android;

public sealed partial class HavenLauncherActivity
{
    private void ShowLauncherSettings()
    {
        var container = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        container.SetPadding(Dp(18), Dp(8), Dp(18), 0);

        var rows = new NumberPicker(this)
        {
            MinValue = 3,
            MaxValue = 8,
            Value = Math.Clamp(Preferences.GetInt(RowsKey, DefaultRows()), 3, 8)
        };
        var columns = new NumberPicker(this)
        {
            MinValue = 3,
            MaxValue = 7,
            Value = Math.Clamp(Preferences.GetInt(ColumnsKey, DefaultColumns()), 3, 7)
        };
        var labels = new HavenNativeCheckBox(this)
        {
            Text = "Show app labels",
            Checked = Preferences.GetBoolean(LabelsKey, true)
        };
        var packages = new HavenNativeCheckBox(this)
        {
            Text = "Show package names",
            Checked = Preferences.GetBoolean(PackagesKey, false)
        };
        container.AddView(LabeledControl("Rows", rows));
        container.AddView(LabeledControl("Columns", columns));
        container.AddView(labels);
        container.AddView(packages);
        AddHomeRoleSection(container);

        var scroller = new ScrollView(this);
        scroller.AddView(container);

        var dialog = new AlertDialog.Builder(this);
        dialog.SetTitle("9to1 Launcher");
        dialog.SetView(scroller);
        dialog.SetPositiveButton("Save", (_, _) =>
        {
            var editor = Preferences.Edit();
            if (editor is not null)
            {
                editor.PutInt(RowsKey, rows.Value);
                editor.PutInt(ColumnsKey, columns.Value);
                editor.PutBoolean(LabelsKey, labels.Checked);
                editor.PutBoolean(PackagesKey, packages.Checked);
                editor.Apply();
            }

            _page = 0;
            RenderPage();
        });
        dialog.SetNeutralButton("Wallpaper", (_, _) => ChooseWallpaper());
        dialog.SetNegativeButton("Widgets", (_, _) => ShowWidgetMenu());
        dialog.Show();
    }

    private View LabeledControl(string label, View control)
    {
        var row = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        row.SetGravity(GravityFlags.CenterVertical);
        var text = new TextView(this)
        {
            Text = label,
            LayoutParameters = new LinearLayout.LayoutParams(0, Dp(56), 1f),
            Gravity = GravityFlags.CenterVertical
        };
        row.AddView(text);
        row.AddView(control);
        return row;
    }

    private void AddHomeRoleSection(LinearLayout container)
    {
        var heading = new TextView(this)
        {
            Text = "Home screen",
            TextSize = 16,
            Typeface = Typeface.DefaultBold
        };
        heading.SetPadding(0, Dp(12), 0, Dp(2));
        container.AddView(heading);

        var held = IsHavenLauncherHeldAsHome();
        var summary = new TextView(this)
        {
            Text = held
                ? "9to1 Launcher is your current home screen."
                : "Offer 9to1 Launcher as this device's home screen through Android's role chooser. Your current home app and saved launcher layout are preserved.",
            TextSize = 12
        };
        summary.SetPadding(0, 0, 0, Dp(8));
        container.AddView(summary);

        var button = new HavenNativeButton(this)
        {
            Text = held ? "Home screen settings" : "Use 9to1 as home screen",
            ContentDescription = held
                ? "Open Android home screen settings"
                : "Offer 9to1 Launcher as the Android home screen",
            TextSize = 13,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                Dp(46))
            {
                BottomMargin = Dp(8)
            }
        };
        button.SetMinWidth(0);
        button.SetMinHeight(0);
        button.SetPadding(Dp(14), 0, Dp(14), 0);
        button.Click += (_, _) => OfferHomeRole();
        container.AddView(button);
    }

    private bool IsHavenLauncherHeldAsHome()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
            return false;

        try
        {
            var manager = GetSystemService("role") as global::Android.App.Roles.RoleManager;
            return manager is not null
                && manager.IsRoleAvailable("android.app.role.HOME")
                && manager.IsRoleHeld("android.app.role.HOME");
        }
        catch
        {
            return false;
        }
    }

    private void OfferHomeRole()
    {
        var held = IsHavenLauncherHeldAsHome();
        if (held)
        {
            OpenHomeSettings();
            return;
        }

        var dialog = new AlertDialog.Builder(this);
        dialog.SetTitle("Use 9to1 Launcher as your home screen?");
        dialog.SetMessage(
            "9to1 Launcher will become the home screen for this device. Your current home app stays installed, "
            + "and you can switch back in Android Settings. Your saved launcher layout, apps and widgets stay intact.");
        dialog.SetPositiveButton("Continue", (_, _) => RequestHomeRole());
        dialog.SetNegativeButton("Cancel", (_, _) => { });
        dialog.Show();
    }

    private void RequestHomeRole()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                var manager = GetSystemService("role") as global::Android.App.Roles.RoleManager;
                if (manager is not null && manager.IsRoleAvailable("android.app.role.HOME"))
                {
                    if (manager.IsRoleHeld("android.app.role.HOME"))
                    {
                        OpenHomeSettings();
                        return;
                    }
                    StartActivity(manager.CreateRequestRoleIntent("android.app.role.HOME"));
                    return;
                }
            }
            OpenHomeSettings();
        }
        catch (Exception exception)
        {
            Toast.MakeText(
                this,
                "Android could not open the home-screen chooser: " + exception.Message,
                ToastLength.Long)?.Show();
        }
    }

    private void OpenHomeSettings()
    {
        try
        {
            StartActivity(new Intent("android.settings.HOME_SETTINGS"));
        }
        catch (Exception first)
        {
            try
            {
                StartActivity(new Intent(global::Android.Provider.Settings.ActionSettings));
            }
            catch (Exception second)
            {
                global::Android.Util.Log.Warn(
                    "HavenLauncher",
                    "Could not open Android home settings: " + first.Message + " / " + second.Message);
                Toast.MakeText(this, "Android home-screen settings are unavailable.", ToastLength.Long)?.Show();
            }
        }
    }

    private void ChooseWallpaper()
    {
        var intent = new Intent(Intent.ActionSetWallpaper);
        StartActivity(Intent.CreateChooser(intent, "Choose launcher wallpaper"));
    }

    private void ShowWidgetMenu()
    {
        var dialog = new AlertDialog.Builder(this);
        dialog.SetTitle("Add widget");
        dialog.SetItems(
            new[] { "Android widget", "9to1 clock widget" },
            (_, args) =>
            {
                if (args.Which == 0)
                    PickAndroidWidget();
                else
                    AddHavenWidget();
            });
        dialog.Show();
    }

    private void PickAndroidWidget()
    {
        var widgetHost = _widgetHost;
        if (widgetHost is null)
        {
            Toast.MakeText(this, "Android widgets are unavailable right now.", ToastLength.Long)?.Show();
            return;
        }

        try
        {
            _pendingWidgetId = widgetHost.AllocateAppWidgetId();
            var intent = new Intent(AppWidgetManager.ActionAppwidgetPick);
            intent.PutExtra(AppWidgetManager.ExtraAppwidgetId, _pendingWidgetId);
            StartActivityForResult(intent, PickWidgetRequest);
        }
        catch (Exception exception)
        {
            var failedWidgetId = _pendingWidgetId;
            _pendingWidgetId = AppWidgetManager.InvalidAppwidgetId;
            DeleteWidgetId(failedWidgetId);
            global::Android.Util.Log.Warn(
                "HavenLauncher",
                "Could not open the Android widget picker: " + exception.Message);
            Toast.MakeText(this, "Could not open the Android widget picker.", ToastLength.Long)?.Show();
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode is not PickWidgetRequest and not ConfigureWidgetRequest)
            return;

        var widgetId = data?.GetIntExtra(
            AppWidgetManager.ExtraAppwidgetId,
            _pendingWidgetId) ?? _pendingWidgetId;

        if (widgetId == AppWidgetManager.InvalidAppwidgetId)
        {
            _pendingWidgetId = AppWidgetManager.InvalidAppwidgetId;
            return;
        }

        if (requestCode == PickWidgetRequest)
        {
            if (resultCode != Result.Ok)
            {
                CompletePendingWidget(widgetId, keep: false);
                return;
            }

            try
            {
                var info = _widgetManager?.GetAppWidgetInfo(widgetId)
                    ?? throw new InvalidOperationException("The selected widget provider is unavailable.");
                if (info.Configure is not null)
                {
                    _pendingWidgetId = widgetId;
                    var configure = new Intent(AppWidgetManager.ActionAppwidgetConfigure);
                    configure.SetComponent(info.Configure);
                    configure.PutExtra(AppWidgetManager.ExtraAppwidgetId, widgetId);
                    StartActivityForResult(configure, ConfigureWidgetRequest);
                    return;
                }

                CompletePendingWidget(widgetId, keep: true);
            }
            catch (Exception exception)
            {
                FailPendingWidget(widgetId, "Could not configure the selected Android widget.", exception);
            }
            return;
        }

        CompletePendingWidget(widgetId, keep: resultCode == Result.Ok);
    }

    private void CompletePendingWidget(int widgetId, bool keep)
    {
        _pendingWidgetId = AppWidgetManager.InvalidAppwidgetId;
        if (keep)
        {
            SaveWidgetId(widgetId);
            RenderWidgets();
            return;
        }

        DeleteWidgetId(widgetId);
    }

    private void FailPendingWidget(int widgetId, string message, Exception exception)
    {
        _pendingWidgetId = AppWidgetManager.InvalidAppwidgetId;
        DeleteWidgetId(widgetId);
        global::Android.Util.Log.Warn(
            "HavenLauncher",
            message + " " + exception.Message);
        Toast.MakeText(this, message, ToastLength.Long)?.Show();
    }

    private void AddHavenWidget()
    {
        Preferences.Edit()?.PutBoolean(HavenWidgetKey, true)?.Apply();
        RenderWidgets();
    }

    private void RenderBaseWidgets()
    {
        var widgetStrip = _widgetStrip;
        if (widgetStrip is null)
            return;

        widgetStrip.RemoveAllViews();

        if (Preferences.GetBoolean(HavenWidgetKey, false))
        {
            var clock = new TextClock(this)
            {
                Format12Hour = "EEE, MMM d  •  h:mm a",
                Format24Hour = "EEE, MMM d  •  HH:mm",
                TextSize = 18,
                Gravity = GravityFlags.Center,
                LayoutParameters = new LinearLayout.LayoutParams(Dp(260), Dp(70))
                {
                    RightMargin = Dp(8)
                }
            };
            clock.SetTextColor(Color.White);
            clock.Background = MagicalBackground(Dp(20));
            clock.LongClick += (_, args) =>
            {
                Preferences.Edit()?.PutBoolean(HavenWidgetKey, false)?.Apply();
                RenderWidgets();
                if (args is not null)
                    args.Handled = true;
            };
            widgetStrip.AddView(clock);
        }

        var widgetHost = _widgetHost;
        var widgetManager = _widgetManager;
        if (widgetHost is null || widgetManager is null)
            return;

        foreach (var widgetId in ReadWidgetIds().ToArray())
        {
            try
            {
                var info = widgetManager.GetAppWidgetInfo(widgetId);
                if (info is null)
                {
                    DeleteWidgetId(widgetId);
                    continue;
                }

                var hostView = widgetHost.CreateView(this, widgetId, info);
                if (hostView is null)
                {
                    DeleteWidgetId(widgetId);
                    continue;
                }
                hostView.SetAppWidget(widgetId, info);
                hostView.LayoutParameters = new LinearLayout.LayoutParams(Dp(300), Dp(160))
                {
                    RightMargin = Dp(8)
                };
                hostView.LongClick += (_, args) =>
                {
                    var dialog = new AlertDialog.Builder(this);
                    dialog.SetMessage("Remove this widget?");
                    dialog.SetPositiveButton("Remove", (_, _) =>
                    {
                        DeleteWidgetId(widgetId);
                        RenderWidgets();
                    });
                    dialog.SetNegativeButton("Cancel", (_, _) => { });
                    dialog.Show();
                    if (args is not null)
                        args.Handled = true;
                };
                widgetStrip.AddView(hostView);
            }
            catch (Exception exception)
            {
                global::Android.Util.Log.Warn(
                    "HavenLauncher",
                    $"Widget {widgetId} could not be hosted: {exception.Message}");
                DeleteWidgetId(widgetId);
            }
        }
    }

    private HashSet<int> ReadWidgetIds()
        => (Preferences!.GetString(WidgetIdsKey, string.Empty) ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => int.TryParse(value, out var id)
                ? id
                : AppWidgetManager.InvalidAppwidgetId)
            .Where(id => id != AppWidgetManager.InvalidAppwidgetId)
            .ToHashSet();

    private void SaveWidgetId(int widgetId)
    {
        var ids = ReadWidgetIds();
        ids.Add(widgetId);
        Preferences.Edit()?
            .PutString(WidgetIdsKey, string.Join(',', ids.OrderBy(id => id)))?
            .Apply();
    }

    private void DeleteWidgetId(int widgetId)
    {
        if (widgetId == AppWidgetManager.InvalidAppwidgetId)
            return;

        var ids = ReadWidgetIds();
        ids.Remove(widgetId);
        Preferences.Edit()?
            .PutString(WidgetIdsKey, string.Join(',', ids.OrderBy(id => id)))?
            .Apply();

        try
        {
            _widgetHost?.DeleteAppWidgetId(widgetId);
        }
        catch
        {
        }
    }

    private void OpenHavenDashboard()
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
        intent.PutExtra("haven_surface", "dashboard");
        StartActivity(intent);
    }

    private void OpenHavenMesh()
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
        intent.PutExtra("haven_surface", "mesh");
        StartActivity(intent);
    }

    private void OpenHavenChat(string prompt)
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
        intent.PutExtra("haven_prompt", prompt);
        StartActivity(intent);
    }

    private void ApplyWallpaper()
    {
        if (_root is null)
            return;

        try
        {
            var drawable = WallpaperManager.GetInstance(this)?.Drawable;
            _root.Background = drawable ?? RoundedBackground(Color.Rgb(31, 24, 45), 0);
        }
        catch
        {
            _root.Background = HavenNativeSurface.Page();
        }
    }
}
