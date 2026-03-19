using System.CommandLine;
using CodeReviewAgent.Agent;
using CodeReviewAgent.Extensions;
using CodeReviewAgent.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

// ── Banner ─────────────────────────────────────────────────────────────
AnsiConsole.Write(
    new FigletText("CodeReview")
        .LeftJustified()
        .Color(Color.Blue));

AnsiConsole.MarkupLine("[bold blue]AI Code Review Agent[/] [dim]v1.0 · Powered by Ollama + .NET 8[/]\n");

// ── CLI Definition ─────────────────────────────────────────────────────
var ownerOpt = new Option<string>(
    aliases: ["--owner", "-o"],
    description: "GitHub repository owner (user or org)")
{ IsRequired = true };

var repoOpt = new Option<string>(
    aliases: ["--repo", "-r"],
    description: "GitHub repository name")
{ IsRequired = true };

var prOpt = new Option<int>(
    aliases: ["--pr", "-p"],
    description: "Pull request number to review")
{ IsRequired = true };

var tokenOpt = new Option<string?>(
    aliases: ["--token", "-t"],
    description: "GitHub personal access token (overrides appsettings.json)");

var modelOpt = new Option<string?>(
    aliases: ["--model", "-m"],
    description: "Ollama model to use (overrides appsettings.json, e.g. codellama:13b)");

var ollamaUrlOpt = new Option<string?>(
    aliases: ["--ollama-url"],
    description: "Ollama base URL (default: http://localhost:11434)");

var postCommentsOpt = new Option<bool>(
    aliases: ["--post-comments"],
    description: "Post review comments back to the GitHub PR",
    getDefaultValue: () => false);

var configOpt = new Option<string>(
    aliases: ["--config"],
    description: "Path to appsettings.json",
    getDefaultValue: () => "appsettings.json");

var rootCommand = new RootCommand("AI-powered GitHub PR code review agent using Ollama");
rootCommand.AddOption(ownerOpt);
rootCommand.AddOption(repoOpt);
rootCommand.AddOption(prOpt);
rootCommand.AddOption(tokenOpt);
rootCommand.AddOption(modelOpt);
rootCommand.AddOption(ollamaUrlOpt);
rootCommand.AddOption(postCommentsOpt);
rootCommand.AddOption(configOpt);

rootCommand.SetHandler(async (context) =>
{
    var owner        = context.ParseResult.GetValueForOption(ownerOpt)!;
    var repo         = context.ParseResult.GetValueForOption(repoOpt)!;
    var prNumber     = context.ParseResult.GetValueForOption(prOpt);
    var token        = context.ParseResult.GetValueForOption(tokenOpt);
    var model        = context.ParseResult.GetValueForOption(modelOpt);
    var ollamaUrl    = context.ParseResult.GetValueForOption(ollamaUrlOpt);
    var postComments = context.ParseResult.GetValueForOption(postCommentsOpt);
    var configPath   = context.ParseResult.GetValueForOption(configOpt)!;
    var ct           = context.GetCancellationToken();

    // ── Build configuration ───────────────────────────────────────────
    // Priority (highest → lowest):
    //   1. CLI flags        (--token, --model, etc.)
    //   2. Environment vars (CRA_GitHub__Token, etc.)
    //   3. User Secrets     (right-click project → Manage User Secrets)
    //   4. appsettings.json (committed defaults — no secrets here)
    var configuration = new ConfigurationBuilder()
        .SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile(configPath, optional: true, reloadOnChange: false)
        .AddUserSecrets<Program>(optional: true)           // VS2022: right-click → Manage User Secrets
        .AddEnvironmentVariables("CRA_")                   // CRA_GitHub__Token, CRA_Ollama__Model, etc.
        .AddInMemoryCollection(BuildOverrides(token, model, ollamaUrl, postComments))
        .Build();

    // ── Build DI container ────────────────────────────────────────────
    var services = new ServiceCollection()
        .AddCodeReviewAgent(configuration)
        .BuildServiceProvider();

    var agent = services.GetRequiredService<ICodeReviewAgent>();

    try
    {
        var result = await agent.ReviewPullRequestAsync(owner, repo, prNumber, ct);

        // Exit code reflects verdict
        context.ExitCode = result.Verdict switch
        {
            ReviewVerdict.Approved                => 0,
            ReviewVerdict.ApprovedWithSuggestions => 0,
            ReviewVerdict.RequestChanges          => 1,
            ReviewVerdict.Blocked                 => 2,
            _                                     => 0
        };
    }
    catch (OperationCanceledException)
    {
        AnsiConsole.MarkupLine("[yellow]Review cancelled.[/]");
        context.ExitCode = 130;
    }
    catch (Exception ex)
    {
        AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
        context.ExitCode = 1;
    }
});

return await rootCommand.InvokeAsync(args);

// ── Helpers ────────────────────────────────────────────────────────────
static Dictionary<string, string?> BuildOverrides(
    string? token, string? model, string? ollamaUrl, bool postComments)
{
    var overrides = new Dictionary<string, string?>();
    if (!string.IsNullOrWhiteSpace(token))     overrides["GitHub:Token"]           = token;
    if (!string.IsNullOrWhiteSpace(model))     overrides["Ollama:Model"]           = model;
    if (!string.IsNullOrWhiteSpace(ollamaUrl)) overrides["Ollama:BaseUrl"]         = ollamaUrl;
    if (postComments)                          overrides["Review:PostCommentsToPR"] = "true";
    return overrides;
}


