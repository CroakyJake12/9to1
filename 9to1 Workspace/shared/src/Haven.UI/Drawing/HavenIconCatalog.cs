using System.Collections.Frozen;
using System.Globalization;

namespace Haven.UI;

/// <summary>Canonical, platform-independent interface paths. The packaged SVGs
/// are authored from the same 24-unit strokes. No caller supplies path data.</summary>
public static class HavenIconCatalog
{
    public const double StrokeWidth = 1.75;
    private static readonly FrozenDictionary<string, Lazy<HavenGeometry>> Shapes = Load();

    public static HavenGeometry Resolve(string? key) =>
        Shapes.TryGetValue(key?.Trim() ?? string.Empty, out var shape) ? shape.Value : Shapes["help-circle"].Value;

    private static FrozenDictionary<string, Lazy<HavenGeometry>> Load()
    {
        using var source = typeof(HavenIconCatalog).Assembly.GetManifestResourceStream("Haven.UI.Resources.interface-icons.tsv")
            ?? throw new InvalidOperationException("The interface icon catalogue is missing.");
        using var reader = new StreamReader(source);
        var shapes = new Dictionary<string, Lazy<HavenGeometry>>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } entry)
        {
            var fields = entry.Split('\t');
            if (fields.Length < 4) throw new InvalidDataException("An interface icon has no geometry.");
            if (fields[1].Length == 0) continue;
            var shape = new Lazy<HavenGeometry>(() => ReadShape(fields));
            foreach (var key in fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                shapes.Add(key, shape);
        }
        return shapes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    // Only the normalised commands in the embedded table are supported. This
    // is not an SVG import path. Keep the immutable geometry shared by aliases.
    private static HavenGeometry ReadShape(string[] fields)
    {
        var figures = new List<HavenPathFigure>();
        foreach (var path in fields.Skip(3))
        {
            var words = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var i = 0;
            double Number() => double.Parse(words[i++], NumberStyles.Float, CultureInfo.InvariantCulture);
            HavenPoint Point() => new(Number(), Number());
            while (i < words.Length)
            {
                if (words[i++] != "M") throw new InvalidDataException($"Missing start point in {fields[0]}.");
                var start = Point();
                var segments = new List<HavenPathSegment>();
                var closed = false;
                while (i < words.Length && words[i] != "M")
                {
                    var command = words[i++];
                    if (command == "Z") { closed = true; break; }
                    segments.Add(command switch
                    {
                        "L" => new HavenLineSegment(Point()),
                        "Q" => new HavenQuadraticBezierSegment(Point(), Point()),
                        "C" => new HavenCubicBezierSegment(Point(), Point(), Point()),
                        _ => throw new InvalidDataException($"Unsupported geometry in {fields[0]}.")
                    });
                }
                figures.Add(new HavenPathFigure(start, segments.AsReadOnly(), closed));
            }
        }
        return new HavenGeometry(new HavenPath(figures.AsReadOnly()), new HavenRect(0, 0, 24, 24));
    }
}
