using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerCuiView
{
    private static readonly ConditionalWeakTable<Control, AttachIconInk> AttachIconInks = new();

    private static IImage? ResolveComposerImage(string source, Control target)
    {
        // Keep the maintained strict packaged decoder and the exact rounded SVG.
        // The filled attachment/action triggers and authored approval icons opt into
        // their owning button's ink. Other packaged assets retain their contract.
        var image = HavenPackagedSvgResolver.Resolve(source, target);
        if ((source is "avares://Haven/Assets/plus.svg" or "avares://Haven/Assets/approval-ask.svg" or
            "avares://Haven/Assets/approval-review.svg" or "avares://Haven/Assets/approval-auto.svg" or
            "avares://Haven/Assets/send.svg" or "avares://Haven/Assets/composer-voice.svg" or
            "avares://Haven/Assets/composer-steer.svg" or "avares://Haven/Assets/composer-queue.svg" or
            "avares://Haven/Assets/composer-stop.svg" or "avares://Haven/Assets/composer-resume.svg") &&
            image is DrawingImage { Drawing: DrawingGroup group })
            AttachIconInks.GetValue(target, static control => new AttachIconInk(control)).Set(group);
        return image;
    }

    /// <summary>A per-image observer; it retains neither a parent button nor a window.
    /// Palette/foreground changes repaint the current drawing, without decoding the
    /// asset or rebuilding the composer. The weak table does not extend the image's lifetime.</summary>
    private sealed class AttachIconInk
    {
        private readonly Control _target;
        private GeometryDrawing[] _drawings = [];
        private IBrush? _fallback;

        internal AttachIconInk(Control target)
        {
            _target = target;
            target.PropertyChanged += OnPropertyChanged;
            target.AttachedToVisualTree += (_, _) => Apply();
            target.DetachedFromVisualTree += (_, _) => Apply();
        }

        internal void Set(DrawingGroup group)
        {
            _drawings = group.Children.OfType<GeometryDrawing>().ToArray();
            _fallback = _drawings.FirstOrDefault()?.Brush;
            Apply();
        }

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TextElement.ForegroundProperty) Apply();
        }

        private void Apply()
        {
            var button = _target.GetVisualAncestors().OfType<Button>().FirstOrDefault();
            var ink = button?.Foreground ?? _fallback;
            foreach (var drawing in _drawings) drawing.Brush = ink;
        }
    }
}
