using CodeReviewAgent.Agent;
using CodeReviewAgent.Configuration;
using CodeReviewAgent.GitHub;
using CodeReviewAgent.Ollama;
using CodeReviewAgent.Reports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeReviewAgent.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCodeReviewAgent(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Configuration
        services.Configure<OllamaOptions>(configuration.GetSection(OllamaOptions.Section));
        services.Configure<GitHubOptions>(configuration.GetSection(GitHubOptions.Section));
        services.Configure<ReviewOptions>(configuration.GetSection(ReviewOptions.Section));

        // Core services
        services.AddSingleton<IGitHubService,       GitHubService>();
        services.AddSingleton<IOllamaReviewService, OllamaReviewService>();
        services.AddSingleton<ICodeReviewAgent,     Agent.CodeReviewAgent>();

        // Report writers — determined by config
        services.AddSingleton<ConsoleReportWriter>();
        services.AddSingleton<MarkdownReportWriter>();

        services.AddSingleton<IReportWriter>(sp =>
        {
            var config  = configuration.GetSection(ReviewOptions.Section)
                                       .Get<ReviewOptions>() ?? new ReviewOptions();
            var formats = config.OutputFormats;
            var writers = new List<IReportWriter>();

            if (formats.Contains("Console",  StringComparer.OrdinalIgnoreCase))
                writers.Add(sp.GetRequiredService<ConsoleReportWriter>());
            if (formats.Contains("Markdown", StringComparer.OrdinalIgnoreCase))
                writers.Add(sp.GetRequiredService<MarkdownReportWriter>());

            return writers.Count == 1
                ? writers[0]
                : new CompositeReportWriter(writers);
        });

        // HTTP + logging
        services.AddHttpClient();
        services.AddLogging(b => b
            .AddConsole()
            .SetMinimumLevel(LogLevel.Warning));

        return services;
    }
}
