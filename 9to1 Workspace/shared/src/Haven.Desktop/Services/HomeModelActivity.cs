using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Services;

/// <summary>Only this mounted panel can issue a control for one of its live rows.
/// Reading a snapshot never starts or restarts a model or a conversation.</summary>
internal sealed class HomeModelActivity(Func<IReadOnlyList<ModelWorkSource>> observe, Func<bool> current)
    : ICuiBindingContext, INotifyPropertyChanged
{
    internal sealed class Row(ModelWorkSource source) : ICuiBindingContext
    {
        internal ModelWorkSource Source { get; } = source;
        public bool TryGetValue(string path, out object? value)
        {
            var work = Source.Work;
            value = path switch
            {
                "Key" => work.Id.ToString("N"),
                "Title" => work.Title,
                "Detail" => work.Model + "  ·  " + work.Status,
                "CanPause" => work.CanPause,
                "CanResume" => work.CanResume,
                "CanStop" => work.CanStop,
                "OpenName" => "Open " + work.Title,
                "PauseName" => "Pause " + work.Title,
                "ResumeName" => "Resume " + work.Title,
                "StopName" => "Stop " + work.Title,
                "Ticket" => this,
                _ => null
            };
            return value is not null;
        }
    }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private Row[] _rows = [];
    private string _notice = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "SupportsActivity" => true,
            "WorkItems" => _rows,
            "HasWork" => _rows.Length > 0,
            "WorkCount" => _rows.Length switch { 0 => "No active tasks", 1 => "1 active", _ => $"{_rows.Length} active" },
            "HasWorkNotice" => _notice.Length > 0,
            "WorkNotice" => _notice,
            _ => null
        };
        return value is not null;
    }

    internal void Attach(Control root)
    {
        _timer.Tick += (_, _) => Refresh();
        root.DetachedFromVisualTree += (_, _) => { _timer.Stop(); _rows = []; };
        root.AttachedToVisualTree += (_, _) => { Refresh(); if (current()) _timer.Start(); };
    }

    internal void Refresh()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!current()) { _timer.Stop(); _rows = []; return; }
        var active = observe();
        if (_rows.Length == active.Count && _rows.Select(row => row.Source).SequenceEqual(active)) return;
        _rows = active.Select(source => _rows.FirstOrDefault(row => row.Source == source) ?? new Row(source)).ToArray();
        Notify("WorkItems");
        Notify("HasWork");
        Notify("WorkCount");
    }

    internal bool Issued(Row row) => current() && _rows.Contains(row);
    internal void Report(string message)
    {
        if (!current() || _notice == message) return;
        _notice = message;
        Notify("WorkNotice");
        Notify("HasWorkNotice");
    }
    private void Notify(string key) => PropertyChanged?.Invoke(this, new(key));
}
