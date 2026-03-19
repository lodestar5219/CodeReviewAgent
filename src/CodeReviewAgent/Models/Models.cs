namespace CodeReviewAgent.Models;

// ── PR Info ────────────────────────────────────────────────────────────
public record PullRequestInfo(
    int Number,
    string Title,
    string Description,
    string Author,
    string BaseBranch,
    string HeadBranch,
    string Repository,
    string Owner,
    DateTimeOffset CreatedAt,
    int Additions,
    int Deletions,
    int ChangedFiles,
    string Url
);

// ── File Change ────────────────────────────────────────────────────────
public record PullRequestFile(
    string FileName,
    string Status,       // added | modified | removed | renamed
    int Additions,
    int Deletions,
    string Patch,        // unified diff
    string? PreviousName
)
{
    public string Extension => Path.GetExtension(FileName).ToLowerInvariant();
    public string Language  => ExtensionToLanguage(Extension);
    public bool   IsTestFile => FileName.Contains("Test", StringComparison.OrdinalIgnoreCase)
                             || FileName.Contains("Spec", StringComparison.OrdinalIgnoreCase);

    private static string ExtensionToLanguage(string ext) => ext switch
    {
        ".cs"    => "C#",
        ".ts"    => "TypeScript",
        ".tsx"   => "TypeScript/React",
        ".js"    => "JavaScript",
        ".jsx"   => "JavaScript/React",
        ".py"    => "Python",
        ".java"  => "Java",
        ".go"    => "Go",
        ".rs"    => "Rust",
        ".cpp"   => "C++",
        ".c"     => "C",
        ".rb"    => "Ruby",
        ".php"   => "PHP",
        ".swift" => "Swift",
        ".kt"    => "Kotlin",
        ".sql"   => "SQL",
        ".yaml" or ".yml" => "YAML",
        ".json"  => "JSON",
        ".xml"   => "XML",
        ".md"    => "Markdown",
        ".sh"    => "Shell",
        _        => "Unknown"
    };
}

// ── Review Finding ─────────────────────────────────────────────────────
public enum Severity { Critical, High, Medium, Low, Info }

public enum FindingCategory
{
    Security,
    Performance,
    CodeQuality,
    BestPractice,
    TestCoverage,
    Documentation,
    Architecture,
    NamingConvention,
    ErrorHandling,
    Maintainability
}

public record ReviewFinding(
    Severity Severity,
    FindingCategory Category,
    string FileName,
    int?   LineNumber,
    string Title,
    string Description,
    string? Suggestion,
    string? CodeSnippet
);

// ── File Review Result ─────────────────────────────────────────────────
public record FileReviewResult(
    string FileName,
    string Language,
    IReadOnlyList<ReviewFinding> Findings,
    string Summary,
    int Score,           // 0–100
    TimeSpan AnalysisDuration
);

// ── PR Review Result ───────────────────────────────────────────────────
public enum ReviewVerdict { Approved, ApprovedWithSuggestions, RequestChanges, Blocked }

public record PullRequestReviewResult(
    PullRequestInfo PrInfo,
    IReadOnlyList<FileReviewResult> FileResults,
    ReviewVerdict Verdict,
    string ExecutiveSummary,
    int OverallScore,
    TimeSpan TotalDuration,
    DateTimeOffset ReviewedAt,
    string ModelUsed
)
{
    public int TotalFindings      => FileResults.Sum(f => f.Findings.Count);
    public int CriticalCount      => FileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Critical);
    public int HighCount          => FileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.High);
    public int MediumCount        => FileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Medium);
    public int LowCount           => FileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Low);
    public int InfoCount          => FileResults.SelectMany(f => f.Findings).Count(f => f.Severity == Severity.Info);
    public IEnumerable<ReviewFinding> AllFindings => FileResults.SelectMany(f => f.Findings);
}

// ── Review Context ─────────────────────────────────────────────────────
public record ReviewContext(
    PullRequestInfo   PrInfo,
    PullRequestFile   File,
    FileReviewOptions Options
);

public record FileReviewOptions(
    bool EnableSecurityCheck,
    bool EnablePerformanceCheck,
    bool EnableStyleCheck,
    bool EnableTestCoverageCheck,
    bool EnableDocumentationCheck,
    Severity SeverityThreshold
);

// ── Ollama Parsed Response ─────────────────────────────────────────────
public record OllamaReviewResponse(
    List<OllamaFinding> Findings,
    string Summary,
    int Score
);

public record OllamaFinding(
    string Severity,
    string Category,
    int?   Line,
    string Title,
    string Description,
    string? Suggestion,
    string? CodeSnippet
);
