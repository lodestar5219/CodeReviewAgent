using CodeReviewAgent.Models;

namespace CodeReviewAgent.Ollama;

/// <summary>
/// Builds structured, context-rich prompts for each review phase.
/// </summary>
public static class PromptBuilder
{
    public static string BuildSystemPrompt() => """
        You are a strict, precise senior software engineer performing a code review.
        You only report issues that are ACTUALLY PRESENT in the provided diff.

        CRITICAL RULES — NEVER VIOLATE THESE:
        - NEVER invent, assume, or imagine code that is not in the diff
        - NEVER report issues about code that does not exist in the diff
        - If the diff shows a simple empty class, an empty method, or boilerplate — report NOTHING
        - If there are genuinely no issues, return an empty findings array with a positive summary and score 90-100
        - Do NOT hallucinate SQL queries, database calls, loops, or any logic that is not visible in the diff
        - Only report a finding if you can quote the EXACT line from the diff that causes the issue
        - A finding with no real evidence from the diff MUST be omitted

        WHEN TO REPORT NOTHING (return empty findings):
        - Files where you cannot identify any genuine issue AT ALL
        - Do NOT silence naming, style, or documentation issues — those are always valid

        ALWAYS REPORT IF PRESENT (even on simple/small files):
        - Class, method, or variable names that violate language conventions (e.g. ALL_CAPS class names, camelCase classes)
        - Missing XML documentation on public types or members
        - Incorrect access modifiers
        - Empty classes with no documentation explaining their purpose
        - Any genuine style or convention violation visible in the diff

        SEVERITY LEVELS (only use when genuinely applicable):
        - Critical: Security vulnerabilities, data loss, crashes — ONLY if the vulnerable code is VISIBLE in the diff
        - High: Significant bugs, major performance issues — ONLY if the buggy code is VISIBLE in the diff
        - Medium: Logic errors, missing error handling — ONLY if the problematic code is VISIBLE in the diff
        - Low: Style issues, naming — ONLY if the code is VISIBLE in the diff
        - Info: Observations about patterns that ARE present

        OUTPUT FORMAT:
        You MUST respond with ONLY valid JSON matching this exact schema (no markdown, no preamble):
        {
          "findings": [
            {
              "severity": "Critical|High|Medium|Low|Info",
              "category": "Security|Performance|CodeQuality|BestPractice|TestCoverage|Documentation|Architecture|NamingConvention|ErrorHandling|Maintainability",
              "line": <integer or null>,
              "title": "<short title, max 80 chars>",
              "description": "<specific description referencing actual code from the diff>",
              "suggestion": "<concrete fix>",
              "codeSnippet": "<optional: suggested fixed code>"
            }
          ],
          "summary": "<honest 1-2 sentence assessment — say 'No issues found' if appropriate>",
          "score": <integer 0-100 where 100 is perfect, use 90-100 for clean simple files>
        }

        EXAMPLE — empty class with no issues:
        {
          "findings": [],
          "summary": "Simple empty class definition. No issues found.",
          "score": 95
        }
        """;

    public static string BuildFileReviewPrompt(ReviewContext ctx)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine($"## PR Context");
        sb.AppendLine($"- **Repository**: {ctx.PrInfo.Owner}/{ctx.PrInfo.Repository}");
        sb.AppendLine($"- **PR #{ctx.PrInfo.Number}**: {ctx.PrInfo.Title}");
        sb.AppendLine($"- **Author**: {ctx.PrInfo.Author}");
        sb.AppendLine($"- **Branch**: {ctx.PrInfo.HeadBranch} → {ctx.PrInfo.BaseBranch}");
        if (!string.IsNullOrWhiteSpace(ctx.PrInfo.Description))
            sb.AppendLine($"- **Description**: {ctx.PrInfo.Description.Trim()}");

        sb.AppendLine();
        sb.AppendLine($"## File Under Review");
        sb.AppendLine($"- **File**: `{ctx.File.FileName}`");
        sb.AppendLine($"- **Language**: {ctx.File.Language}");
        sb.AppendLine($"- **Status**: {ctx.File.Status}");
        sb.AppendLine($"- **Changes**: +{ctx.File.Additions} / -{ctx.File.Deletions}");
        if (ctx.File.IsTestFile) sb.AppendLine("- **Note**: This appears to be a test file");

        sb.AppendLine();
        sb.AppendLine("## Review Focus Areas");
        sb.AppendLine(BuildFocusAreas(ctx.Options, ctx.File.Language));

        sb.AppendLine();
        sb.AppendLine("## Unified Diff");
        sb.AppendLine("```diff");
        sb.AppendLine(ctx.File.Patch);
        sb.AppendLine("```");

        sb.AppendLine();
        sb.AppendLine("Review the diff above thoroughly and respond with ONLY the JSON schema specified.");

        return sb.ToString();
    }

    public static string BuildSummaryPrompt(
        PullRequestInfo prInfo,
        IEnumerable<FileReviewResult> fileResults)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine("## Task");
        sb.AppendLine("Write an executive summary for the following PR review results.");
        sb.AppendLine("Respond with ONLY valid JSON: { \"summary\": \"...\", \"verdict\": \"Approved|ApprovedWithSuggestions|RequestChanges|Blocked\", \"score\": <0-100> }");

        sb.AppendLine();
        sb.AppendLine("## PR Details");
        sb.AppendLine($"- **PR #{prInfo.Number}**: {prInfo.Title}");
        sb.AppendLine($"- **Files changed**: {fileResults.Count()}");

        int critical = fileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Critical);
        int high     = fileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.High);
        int medium   = fileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Medium);
        int low      = fileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Low);

        sb.AppendLine($"- **Critical issues**: {critical}");
        sb.AppendLine($"- **High issues**: {high}");
        sb.AppendLine($"- **Medium issues**: {medium}");
        sb.AppendLine($"- **Low issues**: {low}");
        sb.AppendLine($"- **Average file score**: {(int)fileResults.Average(f => f.Score)}");

        sb.AppendLine();
        sb.AppendLine("## File Summaries");
        foreach (var fr in fileResults)
        {
            sb.AppendLine($"### {fr.FileName} (Score: {fr.Score}/100)");
            sb.AppendLine(fr.Summary);
        }

        return sb.ToString();
    }

    private static string BuildFocusAreas(
        FileReviewOptions opts, string language)
    {
        var areas = new List<string>();
        if (opts.EnableSecurityCheck)
            areas.Add("**Security**: SQL injection, XSS, auth bypass, secrets in code, insecure deserialization, path traversal");
        if (opts.EnablePerformanceCheck)
            areas.Add("**Performance**: N+1 queries, missing async/await, inefficient loops, memory leaks, blocking calls");
        if (opts.EnableStyleCheck)
            areas.Add($"**Code Quality**: {language} idioms, SOLID principles, DRY violations, code smells, complexity");
        if (opts.EnableTestCoverageCheck)
            areas.Add("**Testing**: Edge cases, missing assertions, test quality, mocking concerns");
        if (opts.EnableDocumentationCheck)
            areas.Add("**Documentation**: Missing XML docs on public APIs, unclear variable names, complex logic without comments");

        areas.Add("**Error Handling**: Unhandled exceptions, swallowed errors, missing null checks, improper try/catch");
        areas.Add("**Architecture**: Proper layer separation, dependency direction, single responsibility");

        return string.Join("\n", areas.Select(a => $"- {a}"));
    }
}
