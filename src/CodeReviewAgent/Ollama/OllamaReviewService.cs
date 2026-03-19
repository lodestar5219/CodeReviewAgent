using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodeReviewAgent.Configuration;
using CodeReviewAgent.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OllamaSharp;
using OllamaSharp.Models.Chat;

namespace CodeReviewAgent.Ollama;

public interface IOllamaReviewService
{
    Task<OllamaReviewResponse> ReviewFileAsync(ReviewContext ctx, CancellationToken ct = default);
    Task<(string Summary, ReviewVerdict Verdict, int Score)> GenerateSummaryAsync(
        PullRequestInfo prInfo, IEnumerable<FileReviewResult> fileResults, CancellationToken ct = default);
    Task<bool> IsAvailableAsync(CancellationToken ct = default);
    Task<string?> EnsureModelAsync(CancellationToken ct = default);
}

public sealed class OllamaReviewService : IOllamaReviewService
{
    private readonly OllamaApiClient _ollama;
    private readonly OllamaOptions  _options;
    private readonly ILogger<OllamaReviewService> _logger;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,          // tolerate sloppy model output
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public OllamaReviewService(IOptions<OllamaOptions> options, ILogger<OllamaReviewService> logger)
    {
        _options = options.Value;
        _logger  = logger;
        _ollama  = new OllamaApiClient(new Uri(_options.BaseUrl));
    }

    // ── Availability ───────────────────────────────────────────────────
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            var models = await _ollama.ListLocalModelsAsync(ct);
            return models is not null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ollama is not reachable at {BaseUrl}", _options.BaseUrl);
            return false;
        }
    }

    public async Task<string?> EnsureModelAsync(CancellationToken ct = default)
    {
        var models = await _ollama.ListLocalModelsAsync(ct);
        var available = models?.Select(m => m.Name).ToList() ?? [];

        if (available.Any(m => m.StartsWith(_options.Model, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogInformation("Model {Model} is available", _options.Model);
            return _options.Model;
        }

        if (available.Any(m => m.StartsWith(_options.FallbackModel, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning("Primary model {Model} not found. Using fallback {Fallback}",
                _options.Model, _options.FallbackModel);
            return _options.FallbackModel;
        }

        _logger.LogError("Neither {Model} nor {Fallback} is available. Available: {Available}",
            _options.Model, _options.FallbackModel, string.Join(", ", available));
        return null;
    }

    // ── File Review ────────────────────────────────────────────────────
    public async Task<OllamaReviewResponse> ReviewFileAsync(ReviewContext ctx, CancellationToken ct = default)
    {
        var model = await EnsureModelAsync(ct)
            ?? throw new InvalidOperationException("No suitable Ollama model available.");

        var prompt = PromptBuilder.BuildFileReviewPrompt(ctx);
        var system = PromptBuilder.BuildSystemPrompt();

        _logger.LogDebug("Reviewing {File} with model {Model}", ctx.File.FileName, model);

        for (int attempt = 1; attempt <= _options.MaxRetries; attempt++)
        {
            try
            {
                var rawJson  = await ChatAsync(model, system, prompt, ct);
                var parsed   = ParseReviewResponse(rawJson, ctx.File.FileName);

                // Strip hallucinated findings that reference code not in the diff
                var validated = FilterHallucinations(parsed.Findings, ctx.File.Patch);
                if (validated.Count < parsed.Findings.Count)
                {
                    _logger.LogInformation(
                        "Filtered {Removed} hallucinated finding(s) from {File}",
                        parsed.Findings.Count - validated.Count, ctx.File.FileName);
                }

                // Recalculate score upward if all issues were hallucinations
                var newScore = validated.Count == 0 && parsed.Findings.Count > 0
                    ? Math.Max(parsed.Score, 85)
                    : parsed.Score;

                return parsed with { Findings = validated, Score = newScore };
            }
            catch (Exception ex) when (attempt < _options.MaxRetries)
            {
                _logger.LogWarning(ex, "Attempt {Attempt}/{Max} failed for {File}. Retrying…",
                    attempt, _options.MaxRetries, ctx.File.FileName);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
            }
        }

        var json     = await ChatAsync(model, system, prompt, ct);
        var result   = ParseReviewResponse(json, ctx.File.FileName);
        var filtered = FilterHallucinations(result.Findings, ctx.File.Patch);
        var score    = filtered.Count == 0 && result.Findings.Count > 0
            ? Math.Max(result.Score, 85) : result.Score;
        return result with { Findings = filtered, Score = score };
    }

    // ── Summary ────────────────────────────────────────────────────────
    public async Task<(string Summary, ReviewVerdict Verdict, int Score)> GenerateSummaryAsync(
        PullRequestInfo prInfo, IEnumerable<FileReviewResult> fileResults, CancellationToken ct = default)
    {
        var model  = await EnsureModelAsync(ct)
            ?? throw new InvalidOperationException("No suitable Ollama model available.");
        var prompt = PromptBuilder.BuildSummaryPrompt(prInfo, fileResults);
        var system = PromptBuilder.BuildSystemPrompt();

        var rawJson = await ChatAsync(model, system, prompt, ct);
        return ParseSummaryResponse(rawJson, fileResults);
    }

    // ── Core Chat ──────────────────────────────────────────────────────
    private async Task<string> ChatAsync(
        string model, string system, string userPrompt, CancellationToken ct)
    {
        _ollama.SelectedModel = model;

        var messages = new List<Message>
        {
            new() { Role = ChatRole.System, Content = system },
            new() { Role = ChatRole.User,   Content = userPrompt }
        };

        var responseBuilder = new StringBuilder();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        // NumCtx: do NOT set higher than what the model supports.
        // codellama default is 4096. Setting too high causes Ollama 500 errors.
        // Leave null to use Ollama's default, or set explicitly in appsettings.json.
        var requestOptions = new OllamaSharp.Models.RequestOptions
        {
            Temperature = 0.1f,
            TopP        = 0.9f,
        };

        if (_options.NumCtx > 0)
            requestOptions.NumCtx = _options.NumCtx;

        if (_options.NumPredict > 0)
            requestOptions.NumPredict = _options.NumPredict;

        try
        {
            await foreach (var chunk in _ollama.ChatAsync(
                new OllamaSharp.Models.Chat.ChatRequest
                {
                    Model    = model,
                    Messages = messages,
                    Stream   = true,
                    Options  = requestOptions
                }, cts.Token))
            {
                if (chunk?.Message?.Content is { } content)
                    responseBuilder.Append(content);
            }
        }
        catch (HttpRequestException ex) when (ex.Message.Contains("500"))
        {
            _logger.LogError(
                "Ollama returned HTTP 500. This usually means NumCtx ({NumCtx}) exceeds " +
                "what the model supports, or the model is not fully loaded. " +
                "Try setting NumCtx=0 in appsettings.json to use Ollama's default. " +
                "Raw error: {Error}", _options.NumCtx, ex.Message);
            throw new InvalidOperationException(
                $"Ollama returned HTTP 500. Check that the model '{model}' is fully loaded " +
                $"and that NumCtx ({_options.NumCtx}) does not exceed the model's limit. " +
                $"Set NumCtx to 0 in appsettings.json to use the model default.", ex);
        }

        return responseBuilder.ToString();
    }

    // ── Response Parsers ───────────────────────────────────────────────
    private OllamaReviewResponse ParseReviewResponse(string raw, string fileName)
    {
        var json = ExtractAndRepairJson(raw);

        try
        {
            var resp = JsonSerializer.Deserialize<OllamaReviewResponse>(json, JsonOpts);
            if (resp is null) throw new JsonException("Null deserialization result");

            return resp with
            {
                Score    = Math.Clamp(resp.Score, 0, 100),
                Summary  = resp.Summary?.Trim() ?? "No summary provided.",
                Findings = resp.Findings ?? []
            };
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex,
                "Failed to parse Ollama JSON for {File}. Attempting partial salvage. Raw (first 300 chars): {Raw}",
                fileName, raw[..Math.Min(300, raw.Length)]);

            var salvaged = SalvagePartialFindings(raw);
            if (salvaged.Count > 0)
            {
                _logger.LogInformation("Salvaged {Count} partial findings for {File}", salvaged.Count, fileName);
                return new OllamaReviewResponse(
                    Findings: salvaged,
                    Summary:  "Review was partially parsed — the model response was truncated.",
                    Score:    50
                );
            }

            return new OllamaReviewResponse(
                Findings: [],
                Summary:  "Review output could not be parsed. Try a model with a larger context window (e.g. codellama:13b).",
                Score:    50
            );
        }
    }

    /// <summary>
    /// Removes hallucinated findings — those that reference specific code constructs
    /// (SQL, loops, etc.) that do not actually appear in the diff.
    /// Style, naming, and convention findings are always kept since they
    /// don't require specific constructs to be present.
    /// </summary>
    private List<OllamaFinding> FilterHallucinations(
        List<OllamaFinding> findings, string patch)
    {
        if (string.IsNullOrWhiteSpace(patch)) return findings;

        // Extract added/context lines from the diff
        var diffLines = patch
            .Split('\n')
            .Where(l => !l.StartsWith("---") && !l.StartsWith("+++"))
            .Select(l => l.StartsWith("+") || l.StartsWith(" ") ? l[1..] : l)
            .ToList();

        var diffText   = string.Join('\n', diffLines).ToLowerInvariant();
        var totalLines = diffLines.Count;

        // Categories that are always valid regardless of constructs present —
        // naming, style, docs, conventions apply to ANY code including empty classes
        var alwaysAllowCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NamingConvention", "Documentation", "BestPractice", "Maintainability",
            "CodeQuality", "Architecture"
        };

        // Keywords that imply specific runtime constructs MUST be in the diff
        var constructKeywords = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["sql injection"]          = ["sql", "query", "select", "insert", "update", "delete", "execute"],
            ["n+1"]                    = ["foreach", "for(", "for (", "while(", "while (", ".tolist()", ".select("],
            ["magic number"]           = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"],
            ["null reference"]         = ["null", "?."],
            ["async"]                  = ["async", "await", "task"],
            ["dispose"]                = ["idisposable", "dispose", "using(", "using ("],
            ["exception"]              = ["catch", "throw", "exception", "try {", "try{"],
            ["password"]               = ["password", "secret", "token", "apikey", "credential"],
            ["http"]                   = ["http", "httpclient", "request", "response", "url"],
            ["injection"]              = ["sql", "query", "command", "execute"],
        };

        var filtered = new List<OllamaFinding>();
        foreach (var f in findings)
        {
            // Rule 1: Line number must be within actual diff range
            if (f.Line.HasValue && f.Line.Value > totalLines)
            {
                _logger.LogDebug(
                    "Dropping hallucinated finding '{Title}' — line {Line} exceeds diff length {Max}",
                    f.Title, f.Line, totalLines);
                continue;
            }

            // Rule 2: Style/naming/convention findings always pass through —
            // they are valid even on empty classes (e.g. "class name should be PascalCase")
            var category = f.Category ?? "";
            if (alwaysAllowCategories.Contains(category))
            {
                filtered.Add(f);
                continue;
            }

            // Rule 3: For Security/Performance/ErrorHandling findings, check that
            // the specific construct they complain about is actually in the diff
            var titleLower = (f.Title ?? "").ToLowerInvariant();
            var descLower  = (f.Description ?? "").ToLowerInvariant();
            var combined   = $"{titleLower} {descLower}";

            bool isConstructFinding = false;
            bool constructFound     = true;

            foreach (var (pattern, keywords) in constructKeywords)
            {
                if (combined.Contains(pattern.ToLowerInvariant()))
                {
                    isConstructFinding = true;
                    // At least one keyword from the construct must appear in diff
                    if (!keywords.Any(k => diffText.Contains(k)))
                    {
                        constructFound = false;
                        _logger.LogDebug(
                            "Dropping hallucinated finding '{Title}' — construct '{Pattern}' keywords not found in diff",
                            f.Title, pattern);
                    }
                    break;
                }
            }

            if (!isConstructFinding || constructFound)
                filtered.Add(f);
        }

        return filtered;
    }

    private (string Summary, ReviewVerdict Verdict, int Score) ParseSummaryResponse(
        string raw, IEnumerable<FileReviewResult> fileResults)
    {
        var json = ExtractAndRepairJson(raw);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var summary    = root.TryGetProperty("summary", out var s)  ? s.GetString()  ?? "" : "";
            var score      = root.TryGetProperty("score",   out var sc) ? sc.GetInt32()       : 50;
            var verdictStr = root.TryGetProperty("verdict", out var v)  ? v.GetString()  ?? "" : "";

            return (summary.Trim(), DetermineVerdict(verdictStr, fileResults), Math.Clamp(score, 0, 100));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not parse summary JSON, using heuristic verdict");
            return ("Review complete. See individual file findings.", DetermineVerdict("", fileResults), 50);
        }
    }

    // ── JSON Repair ────────────────────────────────────────────────────

    /// <summary>
    /// Extracts JSON from raw model output, repairs truncation,
    /// and sanitizes invalid control characters inside string values.
    /// </summary>
    private static string ExtractAndRepairJson(string raw)
    {
        var trimmed = raw.Trim();

        // 1. Strip markdown fences: ```json ... ``` or ``` ... ```
        var fenced = Regex.Match(trimmed, @"```(?:json)?\s*([\s\S]*?)\s*```");
        if (fenced.Success) trimmed = fenced.Groups[1].Value.Trim();

        // 2. Find the outermost { ... }
        var start = trimmed.IndexOf('{');
        if (start < 0) return trimmed;

        var end       = trimmed.LastIndexOf('}');
        var candidate = end > start
            ? trimmed[start..(end + 1)]
            : trimmed[start..];   // truncated — no closing brace

        // 3. Sanitize control characters INSIDE string values before any parsing.
        //    Models often emit raw \n, \t, \r inside "codeSnippet" or "description"
        //    which makes System.Text.Json throw '0x0A is invalid within a JSON string'.
        candidate = SanitizeControlChars(candidate);

        // 4. Try as-is
        if (IsValidJson(candidate)) return candidate;

        // 5. Attempt structural repair (close unclosed brackets)
        return RepairJson(candidate);
    }

    /// <summary>
    /// Walks the raw JSON character by character and replaces any unescaped
    /// control characters inside string literals with their escape sequences.
    /// This handles the '0x0A' / '0x09' / '0x0D' errors from model output.
    /// </summary>
    private static string SanitizeControlChars(string json)
    {
        var sb     = new StringBuilder(json.Length + 64);
        bool inStr = false;
        bool esc   = false;

        foreach (char c in json)
        {
            if (esc)
            {
                sb.Append(c);
                esc = false;
                continue;
            }

            if (c == '\\')
            {
                sb.Append(c);
                if (inStr) esc = true;
                continue;
            }

            if (c == '"')
            {
                inStr = !inStr;
                sb.Append(c);
                continue;
            }

            // Inside a string: escape raw control characters
            if (inStr && char.IsControl(c))
            {
                switch (c)
                {
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:   sb.Append($"\\u{(int)c:x4}"); break;
                }
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Closes unclosed JSON arrays and objects so the deserializer
    /// can extract whatever fields were fully written by the model.
    /// </summary>
    private static string RepairJson(string partial)
    {
        var sb     = new StringBuilder(partial.TrimEnd().TrimEnd(','));
        var stack  = new Stack<char>();
        bool inStr = false;
        bool esc   = false;

        foreach (char c in partial)
        {
            if (esc)          { esc = false; continue; }
            if (c == '\\')    { esc = true;  continue; }
            if (c == '"')     { inStr = !inStr; continue; }
            if (inStr)        continue;

            if (c == '{' || c == '[') stack.Push(c);
            else if (c == '}') { if (stack.Count > 0 && stack.Peek() == '{') stack.Pop(); }
            else if (c == ']') { if (stack.Count > 0 && stack.Peek() == '[') stack.Pop(); }
        }

        // Close open string if we ended mid-string
        if (inStr) sb.Append('"');

        // Close all unclosed structures
        while (stack.Count > 0)
        {
            sb.Append(stack.Pop() == '{' ? '}' : ']');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Salvages individually completed finding objects from a truncated
    /// JSON array — even if the outer structure was never closed.
    /// </summary>
    private List<OllamaFinding> SalvagePartialFindings(string raw)
    {
        var findings = new List<OllamaFinding>();

        // Match each {...} block inside the findings array
        var findingPattern = new Regex(
            @"\{[^{}]*""severity""\s*:[^{}]*\}",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        foreach (Match m in findingPattern.Matches(raw))
        {
            try
            {
                var repaired = RepairJson(m.Value);
                var finding  = JsonSerializer.Deserialize<OllamaFinding>(repaired, JsonOpts);
                if (finding?.Title is not null)
                    findings.Add(finding);
            }
            catch
            {
                // Skip unparseable fragments
            }
        }

        return findings;
    }

    private static bool IsValidJson(string json)
    {
        try   { using var _ = JsonDocument.Parse(json); return true; }
        catch { return false; }
    }

    // ── Verdict ────────────────────────────────────────────────────────
    private static ReviewVerdict DetermineVerdict(string verdictStr, IEnumerable<FileReviewResult> fileResults)
    {
        if (Enum.TryParse<ReviewVerdict>(verdictStr, true, out var v)) return v;

        var all = fileResults.SelectMany(f => f.Findings).ToList();
        if (all.Any(f => f.Severity == Severity.Critical))                    return ReviewVerdict.Blocked;
        if (all.Any(f => f.Severity == Severity.High))                        return ReviewVerdict.RequestChanges;
        if (all.Any(f => f.Severity is Severity.Medium or Severity.Low))      return ReviewVerdict.ApprovedWithSuggestions;
        return ReviewVerdict.Approved;
    }
}

