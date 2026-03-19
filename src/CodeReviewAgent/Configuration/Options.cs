namespace CodeReviewAgent.Configuration;

public sealed class OllamaOptions
{
    public const string Section = "Ollama";

    public string BaseUrl        { get; init; } = "http://localhost:11434";
    public string Model          { get; init; } = "codellama:13b";
    public string FallbackModel  { get; init; } = "llama3.2:3b";
    public int    TimeoutSeconds { get; init; } = 240;
    public int    MaxRetries     { get; init; } = 3;

    /// <summary>
    /// Context window size passed to Ollama.
    /// Set to 0 to use the model's built-in default (safest option).
    /// Only increase if you know your model supports a larger context.
    /// Setting this too high causes Ollama HTTP 500 errors.
    /// </summary>
    public int NumCtx     { get; init; } = 0;

    /// <summary>
    /// Max tokens to generate in the response.
    /// Set to 0 to use Ollama's default (-1 = unlimited).
    /// </summary>
    public int NumPredict { get; init; } = 0;
}

public sealed class GitHubOptions
{
    public const string Section = "GitHub";

    public string   BaseUrl              { get; init; } = "https://api.github.com";
    public string   Token                { get; init; } = string.Empty;
    public int      MaxFilesPerReview    { get; init; } = 20;
    public int      MaxDiffLinesPerFile  { get; init; } = 500;
    public string[] ExcludedExtensions  { get; init; } = [];
    public string[] ExcludedPaths       { get; init; } = [];
}

public sealed class ReviewOptions
{
    public const string Section = "Review";

    public bool     EnableSecurityCheck      { get; init; } = true;
    public bool     EnablePerformanceCheck   { get; init; } = true;
    public bool     EnableStyleCheck         { get; init; } = true;
    public bool     EnableTestCoverageCheck  { get; init; } = true;
    public bool     EnableDocumentationCheck { get; init; } = true;
    public string   SeverityThreshold        { get; init; } = "Info";
    public string[] OutputFormats            { get; init; } = ["Console", "Markdown"];
    public string   ReportsDirectory         { get; init; } = "./reports";
    public bool     PostCommentsToPR         { get; init; } = false;
}
