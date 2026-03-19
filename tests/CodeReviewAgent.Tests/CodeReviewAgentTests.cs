using CodeReviewAgent.Models;
using CodeReviewAgent.Ollama;
using CodeReviewAgent.Reports;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace CodeReviewAgent.Tests;

// ── PromptBuilder Tests ────────────────────────────────────────────────
public class PromptBuilderTests
{
    private static PullRequestInfo MakePr() => new(
        Number: 42, Title: "Add user auth", Description: "Implements JWT auth",
        Author: "dev1", BaseBranch: "main", HeadBranch: "feature/auth",
        Repository: "my-app", Owner: "acme",
        CreatedAt: DateTimeOffset.UtcNow,
        Additions: 100, Deletions: 20, ChangedFiles: 3,
        Url: "https://github.com/acme/my-app/pull/42"
    );

    private static PullRequestFile MakeFile(string name = "UserService.cs") =>
        new(FileName: name, Status: "modified",
            Additions: 30, Deletions: 5,
            Patch: "@@ -1,5 +1,10 @@\n public class UserService {\n+    public string GetUser() => null;\n }",
            PreviousName: null);

    [Fact]
    public void SystemPrompt_ShouldContainJsonSchema()
    {
        var prompt = PromptBuilder.BuildSystemPrompt();
        prompt.Should().Contain("\"findings\"");
        prompt.Should().Contain("\"severity\"");
        prompt.Should().Contain("\"score\"");
    }

    [Fact]
    public void FileReviewPrompt_ShouldIncludePrContext()
    {
        var ctx = new ReviewContext(MakePr(), MakeFile(), MakeOptions());
        var prompt = PromptBuilder.BuildFileReviewPrompt(ctx);

        prompt.Should().Contain("PR #42");
        prompt.Should().Contain("UserService.cs");
        prompt.Should().Contain("C#");
        prompt.Should().Contain("feature/auth");
    }

    [Fact]
    public void FileReviewPrompt_ShouldIncludeDiff()
    {
        var ctx = new ReviewContext(MakePr(), MakeFile(), MakeOptions());
        var prompt = PromptBuilder.BuildFileReviewPrompt(ctx);
        prompt.Should().Contain("@@ -1,5");
    }

    [Fact]
    public void SummaryPrompt_ShouldContainFindingCounts()
    {
        var pr = MakePr();
        var fileResults = new[]
        {
            new FileReviewResult("Foo.cs", "C#",
                new List<ReviewFinding>
                {
                    new(Severity.Critical, FindingCategory.Security, "Foo.cs", 10,
                        "SQL Injection", "Unsanitized input", null, null),
                    new(Severity.High, FindingCategory.ErrorHandling, "Foo.cs", 20,
                        "Null ref", "Possible NRE", null, null)
                },
                "Bad file", 30, TimeSpan.FromSeconds(5))
        };

        var prompt = PromptBuilder.BuildSummaryPrompt(pr, fileResults);
        prompt.Should().Contain("Critical issues**: 1");
        prompt.Should().Contain("High issues**: 1");
    }

    private static FileReviewOptions MakeOptions() => new(
        EnableSecurityCheck: true, EnablePerformanceCheck: true,
        EnableStyleCheck: true, EnableTestCoverageCheck: true,
        EnableDocumentationCheck: true, SeverityThreshold: Severity.Info);
}

// ── Model Tests ────────────────────────────────────────────────────────
public class PullRequestFileTests
{
    [Theory]
    [InlineData("UserService.cs",   "C#")]
    [InlineData("index.ts",         "TypeScript")]
    [InlineData("main.py",          "Python")]
    [InlineData("App.java",         "Java")]
    [InlineData("unknown.xyz",      "Unknown")]
    public void Language_ShouldMapCorrectly(string fileName, string expected)
    {
        var file = new PullRequestFile(fileName, "modified", 0, 0, "", null);
        file.Language.Should().Be(expected);
    }

    [Theory]
    [InlineData("UserServiceTest.cs",  true)]
    [InlineData("UserSpec.cs",         true)]
    [InlineData("UserService.cs",      false)]
    [InlineData("TestHelper.cs",       true)]
    public void IsTestFile_ShouldDetectTestFiles(string fileName, bool expected)
    {
        var file = new PullRequestFile(fileName, "modified", 0, 0, "", null);
        file.IsTestFile.Should().Be(expected);
    }
}

// ── Review Result Tests ────────────────────────────────────────────────
public class PullRequestReviewResultTests
{
    [Fact]
    public void FindingCounts_ShouldAggregateAcrossFiles()
    {
        var prInfo = new PullRequestInfo(1, "T", "", "u", "m", "f", "r", "o",
            DateTimeOffset.UtcNow, 10, 5, 2, "url");

        var findings1 = new List<ReviewFinding>
        {
            new(Severity.Critical, FindingCategory.Security, "A.cs", null, "T", "D", null, null),
            new(Severity.High,     FindingCategory.Performance, "A.cs", null, "T", "D", null, null),
        };
        var findings2 = new List<ReviewFinding>
        {
            new(Severity.Medium, FindingCategory.CodeQuality, "B.cs", null, "T", "D", null, null),
            new(Severity.Low,    FindingCategory.Documentation, "B.cs", null, "T", "D", null, null),
            new(Severity.Info,   FindingCategory.NamingConvention, "B.cs", null, "T", "D", null, null),
        };

        var result = new PullRequestReviewResult(
            prInfo,
            new[]
            {
                new FileReviewResult("A.cs", "C#", findings1, "Sum1", 40, TimeSpan.Zero),
                new FileReviewResult("B.cs", "C#", findings2, "Sum2", 70, TimeSpan.Zero),
            },
            ReviewVerdict.RequestChanges, "Summary", 55,
            TimeSpan.FromSeconds(10), DateTimeOffset.UtcNow, "codellama:13b"
        );

        result.CriticalCount.Should().Be(1);
        result.HighCount.Should().Be(1);
        result.MediumCount.Should().Be(1);
        result.LowCount.Should().Be(1);
        result.InfoCount.Should().Be(1);
        result.TotalFindings.Should().Be(5);
    }
}

// ── Markdown Report Tests ──────────────────────────────────────────────
public class MarkdownReportWriterTests
{
    [Fact]
    public void BuildMarkdownReport_ShouldContainAllSections()
    {
        var prInfo = new PullRequestInfo(7, "Fix auth bug", "Desc",
            "alice", "main", "fix/auth", "api", "myorg",
            DateTimeOffset.UtcNow, 50, 10, 2,
            "https://github.com/myorg/api/pull/7");

        var findings = new List<ReviewFinding>
        {
            new(Severity.High, FindingCategory.Security, "Auth.cs", 42,
                "Weak password check", "MD5 is insecure", "Use BCrypt instead",
                "PasswordHasher.Hash(password, BCryptWorkFactor.Default)"),
        };

        var result = new PullRequestReviewResult(
            prInfo,
            new[] { new FileReviewResult("Auth.cs", "C#", findings, "Needs work", 45, TimeSpan.FromSeconds(8)) },
            ReviewVerdict.RequestChanges, "This PR has a critical security issue.", 45,
            TimeSpan.FromSeconds(8), DateTimeOffset.UtcNow, "codellama:13b"
        );

        var md = MarkdownReportWriter.BuildMarkdownReport(result);

        md.Should().Contain("# 🤖 AI Code Review Report");
        md.Should().Contain("PR #7");
        md.Should().Contain("Fix auth bug");
        md.Should().Contain("REQUEST CHANGES");
        md.Should().Contain("Weak password check");
        md.Should().Contain("BCrypt");
        md.Should().Contain("Auth.cs");
        md.Should().Contain("45/100");
    }

    [Fact]
    public void BuildMarkdownReport_NoFindings_ShouldShowApproved()
    {
        var prInfo = new PullRequestInfo(8, "Minor refactor", "",
            "bob", "main", "refactor/cleanup", "api", "myorg",
            DateTimeOffset.UtcNow, 10, 5, 1, "https://github.com/...");

        var result = new PullRequestReviewResult(
            prInfo,
            new[] { new FileReviewResult("Utils.cs", "C#", [], "Clean code.", 95, TimeSpan.FromSeconds(3)) },
            ReviewVerdict.Approved, "Looks good to merge.", 95,
            TimeSpan.FromSeconds(3), DateTimeOffset.UtcNow, "codellama:13b"
        );

        var md = MarkdownReportWriter.BuildMarkdownReport(result);
        md.Should().Contain("APPROVED");
        md.Should().Contain("95/100");
        md.Should().Contain("No issues found");
    }
}
