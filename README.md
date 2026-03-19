# 🤖 CodeReviewAgent

An AI-powered GitHub Pull Request review agent built with **.NET 8** and **Ollama**, running entirely locally — no cloud API keys required.

```
 ╔══════════════════════════════════════════════════════╗
 ║  GitHub PR  →  CodeReviewAgent  →  Ollama (local)   ║
 ║                      ↓                              ║
 ║         Console Report + Markdown Report            ║
 ║         (optional: post comments to PR)             ║
 ╚══════════════════════════════════════════════════════╝
```

## ✨ Features

| Feature | Detail |
|---------|--------|
| 🔒 **100% Local** | Runs on Ollama — your code never leaves your machine |
| 🧠 **Multi-model** | Works with `codellama`, `llama3`, `deepseek-coder`, `qwen2.5-coder` |
| 📁 **Multi-file** | Reviews every changed file in the PR in parallel |
| 🎯 **Structured output** | JSON-parsed findings with severity, category, line numbers |
| 💬 **PR Comments** | Optionally posts review back to GitHub as a PR comment |
| 📄 **Markdown reports** | Saves timestamped `.md` reports to `./reports/` |
| 🐳 **Docker ready** | Full Docker + Docker Compose setup included |
| 🔁 **CI/CD** | GitHub Actions workflow for automatic PR reviews |
| ✅ **Tested** | Unit tests with xUnit + FluentAssertions + Moq |

## 🚀 Quick Start

### Prerequisites

| Requirement | Install |
|-------------|---------|
| .NET 8 SDK  | https://dotnet.microsoft.com/download/dotnet/8.0 |
| Ollama      | https://ollama.ai |
| A code model| `ollama pull codellama:13b` |

### 1. Clone & Build

```bash
git clone https://github.com/your-org/code-review-agent
cd code-review-agent
dotnet restore
dotnet build
```

### 2. Configure

Edit `src/CodeReviewAgent/appsettings.json` or use environment variables / CLI flags:

```json
{
  "Ollama": {
    "BaseUrl": "http://localhost:11434",
    "Model": "codellama:13b"
  },
  "GitHub": {
    "Token": "ghp_yourTokenHere"
  },
  "Review": {
    "PostCommentsToPR": false,
    "ReportsDirectory": "./reports"
  }
}
```

> **Tip**: You can also use the `--token` CLI flag or set `CRA_GitHub__Token` env var.

### 3. Start Ollama & Pull a Model

```bash
# Start Ollama (if not already running)
ollama serve

# Pull a code-optimised model (pick one)
ollama pull codellama:13b      # Best quality, ~8GB
ollama pull codellama:7b       # Faster, ~4GB
ollama pull deepseek-coder:6.7b  # Great for code review
ollama pull qwen2.5-coder:7b   # Excellent alternative
```

### 4. Review a PR

```bash
# Using Make
make run OWNER=microsoft REPO=vscode PR=12345

# Using dotnet run directly
dotnet run --project src/CodeReviewAgent -- \
  --owner microsoft \
  --repo  vscode \
  --pr    12345 \
  --token ghp_yourTokenHere

# With all options
dotnet run --project src/CodeReviewAgent -- \
  --owner       myorg \
  --repo        my-app \
  --pr          42 \
  --token       ghp_xxx \
  --model       codellama:13b \
  --ollama-url  http://localhost:11434 \
  --post-comments
```

## 📋 CLI Reference

```
Usage: CodeReviewAgent [options]

Options:
  -o, --owner <owner>          GitHub repository owner (required)
  -r, --repo  <repo>           GitHub repository name  (required)
  -p, --pr    <number>         Pull request number     (required)
  -t, --token <token>          GitHub personal access token
  -m, --model <model>          Ollama model name       (default: codellama:13b)
      --ollama-url <url>       Ollama base URL         (default: http://localhost:11434)
      --post-comments          Post review as PR comment
      --config  <path>         Path to appsettings.json
      --help                   Show help
      --version                Show version
```

## 🔧 Configuration Reference

### `appsettings.json` — full options

```json
{
  "Ollama": {
    "BaseUrl":       "http://localhost:11434",
    "Model":         "codellama:13b",
    "FallbackModel": "llama3.2:3b",
    "TimeoutSeconds": 120,
    "MaxRetries":    3
  },
  "GitHub": {
    "Token":               "ghp_...",
    "MaxFilesPerReview":   20,
    "MaxDiffLinesPerFile": 500,
    "ExcludedExtensions":  [".lock", ".png", ".jpg", ".ico"],
    "ExcludedPaths":       ["node_modules/", "dist/", "bin/", "obj/"]
  },
  "Review": {
    "EnableSecurityCheck":      true,
    "EnablePerformanceCheck":   true,
    "EnableStyleCheck":         true,
    "EnableTestCoverageCheck":  true,
    "EnableDocumentationCheck": true,
    "SeverityThreshold":        "Info",
    "OutputFormats":            ["Console", "Markdown"],
    "ReportsDirectory":         "./reports",
    "PostCommentsToPR":         false
  }
}
```

### Environment Variables

All config keys can be set via environment variables prefixed with `CRA_` and using `__` as separator:

```bash
export CRA_GitHub__Token="ghp_..."
export CRA_Ollama__Model="codellama:13b"
export CRA_Ollama__BaseUrl="http://localhost:11434"
export CRA_Review__PostCommentsToPR="true"
```

## 🐳 Docker

### Option A: Build & run image directly

```bash
# Build
make docker

# Run (Ollama must be accessible from container)
docker run --rm \
  -e CRA_GitHub__Token=ghp_xxx \
  -e CRA_Ollama__BaseUrl=http://host.docker.internal:11434 \
  -v $(pwd)/reports:/app/reports \
  code-review-agent:latest \
  --owner myorg --repo my-app --pr 42
```

### Option B: Docker Compose (agent + Ollama together)

```bash
# Start Ollama and pull models (first time)
docker compose up ollama -d
docker compose run ollama-pull

# Review a PR
GITHUB_TOKEN=ghp_xxx docker compose \
  --profile review run --rm agent \
  --owner myorg --repo my-app --pr 42

# Tear down
docker compose down
```

## ⚙️ GitHub Actions

### Auto-review every new PR

Add to your repo's `.github/workflows/review.yml`:

```yaml
on:
  pull_request:
    types: [opened, synchronize]

jobs:
  ai-review:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          repository: your-org/code-review-agent

      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.0.x'

      - name: Install Ollama + model
        run: |
          curl -fsSL https://ollama.ai/install.sh | sh
          ollama serve &
          sleep 10
          ollama pull codellama:7b

      - name: Review PR
        env:
          CRA_GitHub__Token: ${{ secrets.GITHUB_TOKEN }}
        run: |
          dotnet run --project src/CodeReviewAgent -- \
            --owner "${{ github.repository_owner }}" \
            --repo  "${{ github.event.repository.name }}" \
            --pr    "${{ github.event.pull_request.number }}" \
            --model codellama:7b \
            --post-comments
```

## 🧪 Testing

```bash
# Run all tests
dotnet test

# With coverage
make test-coverage

# Specific test
dotnet test --filter "PromptBuilderTests"
```

## 📊 Sample Output

```
 ██████╗ ██████╗ ██████╗ ███████╗
██╔════╝██╔═══██╗██╔══██╗██╔════╝
██║     ██║   ██║██║  ██║█████╗
██║     ██║   ██║██║  ██║██╔══╝
╚██████╗╚██████╔╝██████╔╝███████╗
 ╚═════╝ ╚═════╝ ╚═════╝ ╚══════╝
AI Code Review Agent v1.0

PR #42: Add JWT authentication
feature/auth → main · +340/-12

Reviewing 5 files…
  ● src/Auth/JwtService.cs    Score: 62/100 · 4 findings · 8.3s
  ● src/Auth/AuthController.cs Score: 78/100 · 2 findings · 7.1s
  ● src/Models/User.cs        Score: 91/100 · 1 finding  · 5.4s
  ● tests/JwtServiceTests.cs  Score: 85/100 · 1 finding  · 6.2s
  ● appsettings.json          Score: 55/100 · 2 findings · 4.8s

Executive Summary
─────────────────────────────────────────────────────
This PR introduces JWT authentication with several concerns.
A hardcoded secret key in appsettings.json poses a critical
security risk. The token validation lacks audience/issuer
checks. Otherwise the structure is clean.

┌─────────────────────────────────────────────────┐
│  🚫 BLOCKED — CRITICAL ISSUES                   │
│  Overall Score: 70/100                          │
└─────────────────────────────────────────────────┘
📄 Report: /app/reports/pr-42-review-20241215-143022.md
```

## 🏗️ Architecture

```
CodeReviewAgent/
├── src/CodeReviewAgent/
│   ├── Agent/
│   │   └── CodeReviewAgent.cs      # Orchestration — coordinates all steps
│   ├── GitHub/
│   │   └── GitHubService.cs        # Octokit wrapper — fetch PR + files
│   ├── Ollama/
│   │   ├── OllamaReviewService.cs  # OllamaSharp wrapper — chat + retry
│   │   └── PromptBuilder.cs        # Prompt engineering — system + user
│   ├── Reports/
│   │   └── ReportWriters.cs        # Console (Spectre) + Markdown writers
│   ├── Models/
│   │   └── Models.cs               # All domain records
│   ├── Configuration/
│   │   └── Options.cs              # Strongly-typed config classes
│   ├── Extensions/
│   │   └── ServiceCollectionExtensions.cs  # DI wiring
│   ├── Program.cs                  # CLI entry point (System.CommandLine)
│   └── appsettings.json
├── tests/CodeReviewAgent.Tests/
│   └── CodeReviewAgentTests.cs     # xUnit + Moq + FluentAssertions
├── .github/workflows/ci.yml        # CI/CD pipeline
├── Dockerfile
├── docker-compose.yml
├── Makefile
└── README.md
```

## 🤝 Recommended Models (via Ollama)

| Model | Size | Best For |
|-------|------|----------|
| `codellama:13b` | 8 GB | Best overall code quality |
| `codellama:7b`  | 4 GB | Good quality, faster |
| `deepseek-coder:6.7b` | 4 GB | Excellent code reasoning |
| `qwen2.5-coder:7b` | 4 GB | Strong multi-language support |
| `llama3.2:3b`   | 2 GB | Lightweight fallback |

## 📄 License

MIT © your-org
