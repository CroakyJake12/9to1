#if !ANDROID
// Derived from src/freefall/commands.py. Copyright (c) 2026 Freefall contributors.
// MIT licence and pinned source details accompany this file.
using System.Globalization;
using Avalonia;
using Haven.Application;
using Haven.Core;
using static Haven.Application.PlatformToolRuntime;

namespace Haven.Desktop.Services.Freefall;

// One complete, schema-admitted command. Never parse streamed prose, reasoning
// fragments, or a sequence of actions as an executable command.
internal abstract record Command
{
    internal sealed record Observe : Command;
    internal sealed record PointAt(Point? At, string Label, string? Hint = null, string? Answer = null) : Command;
    internal sealed record Clear : Command;
    internal sealed record Draw(Point[] Points) : Command;
    internal sealed record Scroll(Vector Delta) : Command;
    internal sealed record Zoom(Point Anchor, double Factor) : Command;
    internal sealed record Reset : Command;
    internal sealed record TypeText(string Text) : Command;

    private const int Grid = 1000;

    private static int Pixel(int? value, double size)
    {
        if (value is not (>= 0 and <= Grid) || !double.IsFinite(size) || size < 1 || size > int.MaxValue)
            throw new ArgumentException("Use coordinates from 0 to 1000 on the displayed surface.");
        return Math.Min((int)size - 1, (int)(Math.Min(value.Value, Grid - 1) / (double)Grid * (int)size));
    }

    internal static Command Parse(OllamaToolCall call, Size frame)
    {
        Point Position(string x, string y) => new(Pixel(IntArg(call, x), frame.Width), Pixel(IntArg(call, y), frame.Height));
        string Text(string key, int limit)
        {
            var value = RequiredTextArg(call, key);
            if (value.Length > limit || value.Any(c => char.IsControl(c) && c is not ('\n' or '\t')))
                throw new ArgumentException($"Use up to {limit} printable characters.");
            return value;
        }
        void Only(params string[] allowed)
        {
            if (call.Arguments.Keys.Any(key => key is not ("action" or "target") && !allowed.Contains(key)))
                throw new ArgumentException("Remove extra arguments and request one action at a time.");
        }
        switch (call.Name == "blitz_action" ? RequiredTextArg(call, "action") : call.Name)
        {
            case "observe":
            case "blitz_status" when call.Name == "blitz_status":
                Only();
                return new Observe();
            case "annotate_surface":
            case "point":
                var key = call.Name == "annotate_surface" ? "text" : "value";
                Only("x", "y", key);
                var positioned = call.Arguments.ContainsKey("x") || call.Arguments.ContainsKey("y");
                return new PointAt(positioned ? Position("x", "y") : null, Text(key, positioned ? 120 : 320));
            case "step":
                Only("x", "y", "step", "value");
                if (IntArg(call, "step") is not int number || number is < 1 or > 99)
                    throw new ArgumentException("Use a step number from 1 to 99.");
                return new PointAt(Position("x", "y"), $"{number}. {Text("value", 120)}");
            case "answer":
                Only("value", "hint", "answer");
                return new PointAt(null, Text("value", 600), call.Arguments.ContainsKey("hint") ? Text("hint", 600) : null,
                    Text("answer", 4000));
            case "clear":
                Only();
                return new Clear();
            case "drag":
                Only("x", "y", "x2", "y2");
                var start = Position("x", "y");
                var end = Position("x2", "y2");
                if (start == end) throw new ArgumentException("Choose two distinct points.");
                return new Draw([start, end]);
            case "stroke":
                Only("points");
                var fields = Text("points", 512).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length is < 4 or > 96 || fields.Length % 2 != 0)
                    throw new ArgumentException("Supply 2 to 48 coordinate pairs.");
                static int GridValue(string raw) => int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    ? value : throw new ArgumentException("Use whole-number coordinates separated by spaces.");
                var points = new Point[fields.Length / 2];
                for (var i = 0; i < points.Length; ++i)
                    points[i] = new(Pixel(GridValue(fields[i * 2]), frame.Width), Pixel(GridValue(fields[i * 2 + 1]), frame.Height));
                if (points.All(point => point == points[0])) throw new ArgumentException("Choose distinct stroke points.");
                return new Draw(points);
            case "scroll":
                Only("dx", "dy");
                if (IntArg(call, "dx") is not int dx || IntArg(call, "dy") is not int dy ||
                    dx is < -1000 or > 1000 || dy is < -1000 or > 1000 || (dx == 0 && dy == 0))
                    throw new ArgumentException("Choose a nonzero pan of up to 1000 pixels per axis.");
                return new Scroll(new Vector(dx, dy));
            case "zoom":
                Only("x", "y", "factor");
                if (DoubleArg(call, "factor") is not double factor || !double.IsFinite(factor) || factor is < 0.25 or > 4)
                    throw new ArgumentException("Choose a zoom factor between 0.25 and 4.");
                return new Zoom(Position("x", "y"), factor);
            case "reset_view":
                Only();
                return new Reset();
            case "type":
                Only("value");
                return new TypeText(Text("value", 2000));
            default:
                throw new ArgumentException("Choose a supported surface action.");
        }
    }
}
#endif
