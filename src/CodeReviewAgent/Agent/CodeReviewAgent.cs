using CodeReviewAgent.Configuration;
using CodeReviewAgent.GitHub;
using CodeReviewAgent.Models;
using CodeReviewAgent.Ollama;
using CodeReviewAgent.Reports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spectre.Console;

namespace CodeReviewAgent.Agent;

public interface ICodeReviewAgent
{
    Task<PullRequestReviewResult> ReviewPullRequestAsync(
        string owner, string repo, int prNumber,
        CancellationToken ct = default);
}

public sealed class CodeReviewAgent : ICodeReviewAgent
{
    private readonly IGitHubService        _github;
    private readonly IOllamaReviewService  _ollama;
    private readonly IReportWriter         _reportWriter;
    private readonly Configuration.ReviewOptions _reviewConfig;
    private readonly ILogger<CodeReviewAgent> _logger;

    public CodeReviewAgent(
        IGitHubService github,
        IOllamaReviewService ollama,
        IReportWriter reportWriter,
        IOptions<Configuration.ReviewOptions> reviewConfig,
        ILogger<CodeReviewAgent> logger)
    {
        _github       = github;
        _ollama       = ollama;
        _reportWriter = reportWriter;
        _reviewConfig = reviewConfig.Value;
        _logger       = logger;
    }

    public async Task<PullRequestReviewResult> ReviewPullRequestAsync(
        string owner, string repo, int prNumber, CancellationToken ct = default)
    {
        var startTime = DateTimeOffset.UtcNow;
        var sw        = System.Diagnostics.Stopwatch.StartNew();

        // ── Step 1: Health check ──────────────────────────────────────
        AnsiConsole.MarkupLine("[grey]Checking Ollama availability…[/]");
        if (!await _ollama.IsAvailableAsync(ct))
            throw new InvalidOperationException(
                $"Ollama is not reachable. Ensure it is running at the configured URL.");

        var model = await _ollama.EnsureModelAsync(ct)
            ?? throw new InvalidOperationException("No suitable model found in Ollama.");

        // ── Step 2: Fetch PR metadata ─────────────────────────────────
        AnsiConsole.MarkupLine($"[grey]Fetching PR #{prNumber} from {owner}/{repo}…[/]");
        var prInfo = await _github.GetPullRequestAsync(owner, repo, prNumber, ct);

        AnsiConsole.MarkupLine($"\n[bold blue]PR #{prInfo.Number}[/]: {prInfo.Title}");
        AnsiConsole.MarkupLine($"[dim]{prInfo.HeadBranch} → {prInfo.BaseBranch} · +{prInfo.Additions}/-{prInfo.Deletions}[/]\n");

        // ── Step 3: Fetch changed files ───────────────────────────────
        var files = await _github.GetPullRequestFilesAsync(owner, repo, prNumber, ct);
        AnsiConsole.MarkupLine($"[grey]Reviewing [bold]{files.Count}[/] files…[/]\n");

        // ── Step 4: Review each file ──────────────────────────────────
        var reviewOpts = BuildReviewOptions();
        var fileResults = new List<FileReviewResult>();

        await AnsiConsole.Progress()
            .AutoRefresh(true)
            .AutoClear(false)
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new SpinnerColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask("Reviewing files", maxValue: files.Count);

                foreach (var file in files)
                {
                    task.Description = $"[blue]{Path.GetFileName(file.FileName)}[/]";

                    if (string.IsNullOrWhiteSpace(file.Patch))
                    {
                        _logger.LogDebug("Skipping {File} — no diff", file.FileName);
                        task.Increment(1);
                        continue;
                    }

                    var fileSw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        var context  = new ReviewContext(prInfo, file, reviewOpts);
                        var response = await _ollama.ReviewFileAsync(context, ct);

                        var findings = MapFindings(response.Findings, file.FileName);
                        var result   = new FileReviewResult(
                            FileName:          file.FileName,
                            Language:          file.Language,
                            Findings:          findings,
                            Summary:           response.Summary,
                            Score:             response.Score,
                            AnalysisDuration:  fileSw.Elapsed
                        );

                        fileResults.Add(result);
                        PrintFileSummary(result);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to review {File}", file.FileName);
                        fileResults.Add(new FileReviewResult(
                            FileName:         file.FileName,
                            Language:         file.Language,
                            Findings:         [],
                            Summary:          $"Review failed: {ex.Message}",
                            Score:            0,
                            AnalysisDuration: fileSw.Elapsed
                        ));
                    }

                    task.Increment(1);
                }
            });

        // ── Step 5: Generate executive summary ─────────────────────────
        AnsiConsole.MarkupLine("\n[grey]Generating executive summary…[/]");
        var (summary, verdict, overallScore) =
            await _ollama.GenerateSummaryAsync(prInfo, fileResults, ct);

        sw.Stop();

        var reviewResult = new PullRequestReviewResult(
            PrInfo:           prInfo,
            FileResults:      fileResults.AsReadOnly(),
            Verdict:          verdict,
            ExecutiveSummary: summary,
            OverallScore:     overallScore,
            TotalDuration:    sw.Elapsed,
            ReviewedAt:       startTime,
            ModelUsed:        model
        );

        // ── Step 6: Post comments to PR (optional) ─────────────────────
        if (_reviewConfig.PostCommentsToPR)
        {
            await PostReviewCommentAsync(owner, repo, prNumber, reviewResult, ct);
        }

        // ── Step 7: Write reports ──────────────────────────────────────
        await _reportWriter.WriteAsync(reviewResult, ct);

        return reviewResult;
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private FileReviewOptions BuildReviewOptions() => new(
        EnableSecurityCheck:      _reviewConfig.EnableSecurityCheck,
        EnablePerformanceCheck:   _reviewConfig.EnablePerformanceCheck,
        EnableStyleCheck:         _reviewConfig.EnableStyleCheck,
        EnableTestCoverageCheck:  _reviewConfig.EnableTestCoverageCheck,
        EnableDocumentationCheck: _reviewConfig.EnableDocumentationCheck,
        SeverityThreshold:        Enum.TryParse<Severity>(_reviewConfig.SeverityThreshold, out var s)
                                      ? s : Severity.Info
    );

    private static IReadOnlyList<ReviewFinding> MapFindings(
        List<OllamaFinding> raw, string fileName)
    {
        return raw.Select(f => new ReviewFinding(
            Severity:    ParseEnum<Severity>(f.Severity, Severity.Info),
            Category:    ParseEnum<FindingCategory>(f.Category, FindingCategory.CodeQuality),
            FileName:    fileName,
            LineNumber:  f.Line,
            Title:       f.Title?.Trim() ?? "Finding",
            Description: f.Description?.Trim() ?? "",
            Suggestion:  f.Suggestion?.Trim(),
            CodeSnippet: f.CodeSnippet?.Trim()
        )).ToList().AsReadOnly();
    }

    private static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(value, true, out var result) ? result : fallback;

    private static void PrintFileSummary(FileReviewResult result)
    {
        var severityColor = result.Findings.Any(f => f.Severity == Severity.Critical) ? "red"
            : result.Findings.Any(f => f.Severity == Severity.High)    ? "orange1"
            : result.Findings.Any(f => f.Severity == Severity.Medium)  ? "yellow"
            : "green";

        AnsiConsole.MarkupLine(
            $"  [{severityColor}]●[/] [grey]{result.FileName}[/] " +
            $"[dim]Score: {result.Score}/100 · {result.Findings.Count} findings · " +
            $"{result.AnalysisDuration.TotalSeconds:F1}s[/]");
    }

    private async Task PostReviewCommentAsync(
        string owner, string repo, int prNumber,
        PullRequestReviewResult result, CancellationToken ct)
    {
        _logger.LogInformation("Posting review comments to PR #{PrNumber}", prNumber);

        var body = MarkdownReportWriter.BuildMarkdownReport(result);
        await _github.PostReviewCommentAsync(owner, repo, prNumber, body, ct);
    }
}
