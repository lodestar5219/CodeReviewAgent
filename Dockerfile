# ── Build stage ────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY CodeReviewAgent.sln .
COPY src/CodeReviewAgent/CodeReviewAgent.csproj src/CodeReviewAgent/

RUN dotnet restore src/CodeReviewAgent/CodeReviewAgent.csproj

COPY src/ src/
RUN dotnet publish src/CodeReviewAgent/CodeReviewAgent.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

# ── Runtime stage ──────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app

# Non-root user for security
RUN addgroup --system --gid 1001 appgroup && \
    adduser  --system --uid 1001 --ingroup appgroup appuser

COPY --from=build /app/publish .
RUN mkdir -p /app/reports && chown -R appuser:appgroup /app

USER appuser

# Reports volume
VOLUME ["/app/reports"]

ENTRYPOINT ["dotnet", "CodeReviewAgent.dll"]
CMD ["--help"]
