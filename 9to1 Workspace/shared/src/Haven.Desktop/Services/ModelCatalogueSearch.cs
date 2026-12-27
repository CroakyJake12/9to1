using System.Globalization;
using System.Text.RegularExpressions;
using Haven.Application;

namespace Haven.Desktop.Services;

/// <summary>Interpret common model requests locally. Resource limits apply to
/// estimated resident bytes unless the request specifically says download.
/// Purpose hints narrow the shortlist. They never grant a runtime capability.</summary>
internal sealed partial class ModelCatalogueSearch
{
    private readonly string _text;
    private readonly string[] _words;
    private readonly HashSet<string> _terms;
    private readonly bool _small, _large, _gpu, _code, _language, _fileSize;
    private readonly long? _max;
    private readonly string[] _names;
    internal bool IsDescription { get; }

    internal ModelCatalogueSearch(string query)
    {
        _text = query.Trim().ToLowerInvariant();
        _words = Words().Matches(_text).Select(x => x.Value).ToArray();
        _terms = new(_words, StringComparer.Ordinal);
        _small = Has("fast", "faster", "fastest", "quick", "quickest", "small", "smaller", "smallest",
            "lightweight", "tiny", "efficient", "budget", "compact", "light", "weak", "laptop");
        _large = Has("large", "largest", "big", "biggest", "strong", "strongest", "powerful", "quality", "complex");
        _gpu = Has("gpu", "vram", "graphics", "cuda") && !Has("without", "no", "cpu");
        _code = Has("code", "coding", "coder", "programming", "developer", "debugging", "python", "javascript", "typescript");
        _language = Has("chat", "writing", "summarise", "summarize", "assistant", "conversation", "reasoning", "text", "general", "math", "maths");
        _fileSize = Has("download", "downloads", "disk", "file", "storage");
        var cap = Capacity().Match(_text);
        if (cap.Success && double.TryParse(cap.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size))
        {
            var unit = cap.Groups[2].Value == "m" ? 1024L * 1024 : LocalModelMemoryEstimator.GiB;
            _max = (long)(Math.Min(100000, size) * unit);
        }
        _names = _words.Where(word => word is "gemma" or "qwen" or "gpt" or "minicpm" or "nanbeige" or "muse" or
            "inkling" or "glimmer" or "google" or "openbmb" or "unsloth" or "ggml" or "openai").Distinct().ToArray();
        IsDescription = !_text.Contains('/') && (_max.HasValue || _small || _large || _gpu || _code || _language ||
            Has("model", "models", "cpu", "popular", "recommended", "multilingual", "recommend", "local", "suggest"));
    }

    internal HomeModelSuggestions.Row[] Filter(HomeModelSuggestions.Row[] rows)
    {
        if (_text.Length == 0) return rows;
        if (!ApprovedLocalModels.IsEligibleName(_text)) return [];
        if (Has("audio", "speech", "video", "vision", "diffusion", "tts", "image", "images"))
            return []; // Only reviewed for text in this catalogue.
        var query = rows.Where(row =>
        {
            var model = row.Model;
            var identity = (model.Name + " " + model.Repository.RepositoryId + " " + model.Format).ToLowerInvariant();
            if (!IsDescription) return _words.Length != 0 && _words.All(term => identity.Contains(term, StringComparison.Ordinal));
            if (_names.Any(term => !identity.Contains(term == "openai" ? "gpt" : term, StringComparison.Ordinal))) return false;
            if (_max is { } maximum && (_fileSize ? model.File.Size : model.Fit.EstimatedBytes) > maximum) return false;
            if (_gpu && model.Fit.Kind != LocalModelMemoryFit.Gpu) return false;
            if (_code && model.Repository.RepositoryId is not ("unsloth/Qwen3.8-27B-GGUF" or "ggml-org/gpt-oss-20b-GGUF" or
                "ggml-org/gpt-oss-120b-GGUF" or "google/gemma-4-E4B-it-qat-q4_0-gguf" or "Nanbeige/Nanbeige4.3-3B-GGUF")) return false;
            return true;
        });
        return (_small ? query.OrderBy(row => row.Model.File.Size) :
            _large ? query.OrderByDescending(row => row.Model.File.Size) :
            Has("popular", "downloads") ? query.OrderByDescending(row => row.Model.Downloads) : query).ToArray();
    }

    private bool Has(params string[] words) => words.Any(_terms.Contains);

    [GeneratedRegex(@"[a-z0-9]+(?:\.[0-9]+)?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Words();
    [GeneratedRegex(@"(\d{1,5}(?:\.\d{1,3})?)\s*([gm])(?:i?b|igabytes?|egabytes?)\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Capacity();
}
