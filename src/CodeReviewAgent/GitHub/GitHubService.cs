using CodeReviewAgent.Configuration;
using CodeReviewAgent.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Octokit;

namespace CodeReviewAgent.GitHub;

public interface IGitHubService
{
    Task<PullRequestInfo>          GetPullRequestAsync(string owner, string repo, int prNumber, CancellationToken ct = default);
    Task<IReadOnlyList<Models.PullRequestFile>> GetPullRequestFilesAsync(string owner, string repo, int prNumber, CancellationToken ct = default);
    Task                           PostReviewCommentAsync(string owner, string repo, int prNumber, string body, CancellationToken ct = default);
    Task                           PostInlineCommentAsync(string owner, string repo, int prNumber, string commitSha, string path, int line, string body, CancellationToken ct = default);
}

public sealed class GitHubService : IGitHubService
{
    private readonly GitHubClient  _client;
    private readonly GitHubOptions _options;
    private readonly ILogger<GitHubService> _logger;

    public GitHubService(IOptions<GitHubOptions> options, ILogger<GitHubService> logger)
    {
        _options = options.Value;
        _logger  = logger;

        _client = new GitHubClient(new ProductHeaderValue("CodeReviewAgent", "1.0"))
        {
            Credentials = string.IsNullOrWhiteSpace(_options.Token)
                ? Credentials.Anonymous
                : new Credentials(_options.Token)
        };
    }

    public async Task<PullRequestInfo> GetPullRequestAsync(
        string owner, string repo, int prNumber, CancellationToken ct = default)
    {
        _logger.LogInformation("Fetching PR #{PrNumber} from {Owner}/{Repo}", prNumber, owner, repo);

        var pr = await _client.PullRequest.Get(owner, repo, prNumber);

        return new PullRequestInfo(
            Number:       pr.Number,
            Title:        pr.Title,
            Description:  pr.Body ?? string.Empty,
            Author:       pr.User.Login,
            BaseBranch:   pr.Base.Ref,
            HeadBranch:   pr.Head.Ref,
            Repository:   repo,
            Owner:        owner,
            CreatedAt:    pr.CreatedAt,
            Additions:    pr.Additions,
            Deletions:    pr.Deletions,
            ChangedFiles: pr.ChangedFiles,
            Url:          pr.HtmlUrl
        );
    }

    public async Task<IReadOnlyList<Models.PullRequestFile>> GetPullRequestFilesAsync(
        string owner, string repo, int prNumber, CancellationToken ct = default)
    {
        _logger.LogInformation("Fetching files for PR #{PrNumber}", prNumber);

        var files = await _client.PullRequest.Files(owner, repo, prNumber);

        return files
            .Where(f => !IsExcluded(f.FileName))
            .Take(_options.MaxFilesPerReview)
            .Select(f => new Models.PullRequestFile(
                FileName:     f.FileName,
                Status:       f.Status,
                Additions:    f.Additions,
                Deletions:    f.Deletions,
                Patch:        TruncatePatch(f.Patch ?? string.Empty),
                PreviousName: f.PreviousFileName
            ))
            .ToList()
            .AsReadOnly();
    }

    public async Task PostReviewCommentAsync(
        string owner, string repo, int prNumber, string body, CancellationToken ct = default)
    {
        _logger.LogInformation("Posting review comment to PR #{PrNumber}", prNumber);
        var review = new PullRequestReviewCreate { Body = body, Event = PullRequestReviewEvent.Comment };
        await _client.PullRequest.Review.Create(owner, repo, prNumber, review);
    }

    public async Task PostInlineCommentAsync(
        string owner, string repo, int prNumber, string commitSha,
        string path, int line, string body, CancellationToken ct = default)
    {
        _logger.LogInformation("Posting inline comment on {Path}:{Line}", path, line);
        var comment = new PullRequestReviewCommentCreate(body, commitSha, path, line);
        await _client.PullRequest.ReviewComment.Create(owner, repo, prNumber, comment);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private bool IsExcluded(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (_options.ExcludedExtensions.Contains(ext)) return true;
        return _options.ExcludedPaths.Any(p => fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    private string TruncatePatch(string patch)
    {
        var lines = patch.Split('\n');
        if (lines.Length <= _options.MaxDiffLinesPerFile) return patch;

        var truncated = lines.Take(_options.MaxDiffLinesPerFile);
        return string.Join('\n', truncated) +
               $"\n\n[... diff truncated at {_options.MaxDiffLinesPerFile} lines for review ...]";
    }
}
