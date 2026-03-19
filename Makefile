.PHONY: build test run review clean docker docker-compose pull-model help

# ── Configuration ─────────────────────────────────────────────────────
OWNER       ?= myorg
REPO        ?= my-app
PR          ?= 1
MODEL       ?= codellama:13b
OLLAMA_URL  ?= http://localhost:11434
CONFIG      ?= appsettings.json
POST        ?= false

# ── Local Development ─────────────────────────────────────────────────
build:                          ## Build the solution
	dotnet build --configuration Release

test:                           ## Run all unit tests
	dotnet test --configuration Release --verbosity normal

test-coverage:                  ## Run tests with coverage report
	dotnet test --configuration Release \
		--collect:"XPlat Code Coverage" \
		--results-directory ./coverage
	dotnet tool run reportgenerator \
		-reports:./coverage/**/coverage.cobertura.xml \
		-targetdir:./coverage/report

restore:                        ## Restore NuGet packages
	dotnet restore

clean:                          ## Clean build outputs
	dotnet clean
	rm -rf src/CodeReviewAgent/bin src/CodeReviewAgent/obj
	rm -rf tests/CodeReviewAgent.Tests/bin tests/CodeReviewAgent.Tests/obj

# ── Ollama ────────────────────────────────────────────────────────────
pull-model:                     ## Pull the default model into Ollama
	ollama pull $(MODEL)

pull-model-small:               ## Pull a smaller/faster model
	ollama pull codellama:7b

list-models:                    ## List available Ollama models
	ollama list

# ── Run Agent ─────────────────────────────────────────────────────────
run:                            ## Run a PR review (set OWNER, REPO, PR env vars)
	dotnet run --project src/CodeReviewAgent --configuration Release -- \
		--owner  "$(OWNER)"      \
		--repo   "$(REPO)"       \
		--pr     $(PR)           \
		--model  "$(MODEL)"      \
		--ollama-url "$(OLLAMA_URL)" \
		--config "$(CONFIG)"     \
		$(if $(filter true,$(POST)),--post-comments,)

run-dev:                        ## Run with verbose logging (Debug config)
	dotnet run --project src/CodeReviewAgent -- \
		--owner  "$(OWNER)"      \
		--repo   "$(REPO)"       \
		--pr     $(PR)

# ── Docker ────────────────────────────────────────────────────────────
docker:                         ## Build Docker image
	docker build -t code-review-agent:latest .

docker-run: docker              ## Build and run via Docker
	docker run --rm \
		-e CRA_GitHub__Token=$(GITHUB_TOKEN) \
		-e CRA_Ollama__BaseUrl=$(OLLAMA_URL) \
		-v $(PWD)/reports:/app/reports \
		code-review-agent:latest \
		--owner "$(OWNER)" --repo "$(REPO)" --pr $(PR)

compose-up:                     ## Start Ollama via Docker Compose
	docker compose up ollama -d
	docker compose run ollama-pull

compose-review:                 ## Run review via Docker Compose
	GITHUB_TOKEN=$(GITHUB_TOKEN) docker compose \
		--profile review run --rm agent \
		--owner "$(OWNER)" --repo "$(REPO)" --pr $(PR)

compose-down:                   ## Stop all Docker Compose services
	docker compose down

# ── Reports ───────────────────────────────────────────────────────────
open-report:                    ## Open the latest markdown report
	@latest=$$(ls -t reports/*.md 2>/dev/null | head -1); \
	if [ -n "$$latest" ]; then \
		echo "Opening $$latest"; \
		xdg-open "$$latest" 2>/dev/null || open "$$latest" 2>/dev/null || cat "$$latest"; \
	else \
		echo "No reports found in ./reports/"; \
	fi

# ── Help ──────────────────────────────────────────────────────────────
help:                           ## Show this help
	@grep -E '^[a-zA-Z_-]+:.*?## .*$$' $(MAKEFILE_LIST) \
		| awk 'BEGIN {FS = ":.*?## "}; {printf "\033[36m%-22s\033[0m %s\n", $$1, $$2}'
