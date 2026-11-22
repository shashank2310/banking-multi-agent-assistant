# Banking Multi-Agent Knowledge Assistant

**Public reference implementation — not production-ready or approved for use with real banking/customer data.** This .NET 10 application demonstrates a same-origin dashboard and API using Semantic Kernel with local Ollama by default (or Azure OpenAI by configuration), Azure AI Search hybrid retrieval, PostgreSQL audit/review state, and Microsoft Entra ID app roles. It is advisory only and must not make or execute banking decisions.

Do not commit credentials, internal documents, customer/employee data, private endpoints, or production configuration. Read [SECURITY.md](SECURITY.md), [CONTRIBUTING.md](CONTRIBUTING.md), and the [deployment guide](docs/deployment-guide.md) before using or contributing. This repository currently has no `LICENSE`; public visibility does not grant permission to reuse or redistribute it. The maintainer must choose and add a license before open-source reuse is intended.

## Architecture

- [Standalone architecture diagram](docs/architecture-diagram.md)
- [Architecture and sequence diagrams, agent flow, API contracts, database design, and scenarios](docs/architecture.md)
- [Deployment and configuration guide](docs/deployment-guide.md)

The diagrams describe a reference design. Azure resources, the trusted document-ingestion/ACL pipeline, Entra assignments, and production controls must be provisioned and reviewed separately.

Agent responsibilities:

1. **Query Understanding** — classifies intent/topics and marks high-impact requests.
2. **Retrieval** — creates a query embedding and combines lexical and vector search, with mandatory tenant and role ACL filters.
3. **Compliance** — identifies evidenced policy/regulatory concerns.
4. **Risk** — identifies evidenced operational-risk concerns.
5. **Summarization** — produces an advisory summary grounded in evidence with citation markers.
6. **Audit** — persists decision metadata, citation IDs, state transitions, and review outcomes; does not store chain-of-thought or raw questions in audit events.

Compliance and Risk assessments run concurrently. No authorized evidence means abstention and mandatory review. High-impact requests, any concern flags, and confidence below threshold require a separate human reviewer. Confidence is a heuristic evidence-sufficiency score, not a probability.

## Requirements

- .NET 10 SDK and Node.js 22+ (to build the pinned MSAL browser bundle)
- Docker Desktop / Docker Engine for local PostgreSQL
- Ollama for local chat and embeddings (default), or Azure OpenAI when selected; Azure AI Search service/index; Entra app registration and roles for shared/deployed use (local Development can use the explicit synthetic identity)
- Azure PostgreSQL or local PostgreSQL
- A developer identity (`az login`) or managed identity granted least-privilege model inference and Search query roles

Model deployment names are configuration values: select deployments approved by your bank, available in the target Azure region, and compatible with the configured Search vector dimensions. No model or cloud resource is provisioned by this repository.

## Local setup

1. Configure Azure resources, the Search index fields/ACL metadata, and Entra roles as described in [docs/architecture.md](docs/architecture.md).
2. Create local PostgreSQL and apply the schema:

   ```powershell
   docker compose up -d postgres
   # Connect using a local PostgreSQL client and apply database/schema.pgsql.
   ```

   The compose database runs the initialization schema on first creation. If using the API container, configure its Azure workload identity; for local development, running the API on the host after `az login` allows `DefaultAzureCredential` to use your developer identity.
3. Set local configuration using user-secrets or environment variables; never place credentials in `appsettings*.json`:

   ```powershell
   # Local-only bypass. Do not use this setting outside Development.
   dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"
   dotnet user-secrets set "Assistant:AiProvider" "Ollama"
   dotnet user-secrets set "Assistant:OllamaEndpoint" "http://localhost:11434"
   dotnet user-secrets set "Assistant:OllamaChatModel" "qwen3:1.7b"
   dotnet user-secrets set "Assistant:OllamaEmbeddingModel" "nomic-embed-text"
   dotnet user-secrets set "Assistant:SearchEndpoint" "https://<search-service>.search.windows.net"
   dotnet user-secrets set "Assistant:SearchIndex" "<index-name>"
   dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "Host=127.0.0.1;Port=55432;Database=banking_assistant;Username=<user>;Password=<secret>"
   dotnet run
   ```
   Before the first `dotnet run`, build the dashboard assets with `npm ci` and `npm run build` (Node.js 22+ is required).
4. For local-only testing without Entra, use the opt-in Development authentication setting below. It grants a synthetic local identity both app roles and is rejected outside the Development environment. Configure Entra before any shared or deployed use. Missing AI/Search/PostgreSQL configuration returns an explicit 503 rather than simulated success.

To start the sample API and database with Docker Compose, copy `.env.example` to `.env`, supply the database password and Azure settings, then run `docker compose up --build`. The API container must be given a secure workload identity in its actual runtime; do not inject long-lived production credentials into Compose or GitHub Actions.

## Configuration

| Setting | Purpose |
|---|---|
| `AzureAd:TenantId`, `AzureAd:ClientId` | Entra API JWT validation; protected endpoints are fail-closed without them |
| `Authentication:EnableDevelopmentAuthentication` | Opt-in local-only synthetic user when Development mode and Entra is not configured; never enable outside local development |
| `AzureAd:UiClientId`, `AzureAd:UiApiScope` | Public SPA client ID and delegated API scope; no client secret is used in the browser |
| `Assistant:AiProvider` | `Ollama` (default) or `AzureOpenAI` |
| `Assistant:OllamaEndpoint` | Ollama server URL, default `http://localhost:11434` for host-run app |
| `Assistant:OllamaChatModel`, `Assistant:OllamaEmbeddingModel` | Installed local Ollama model names |
| `Assistant:AzureOpenAIEndpoint`, `ChatDeployment`, `EmbeddingDeployment` | Retained settings used when `AiProvider` is `AzureOpenAI` |
| `Assistant:SearchEndpoint`, `Assistant:SearchIndex` | Azure AI Search endpoint and index |
| `Assistant:SearchContentVectorField` | Search vector field (must match the embedding dimensions) |
| `Assistant:PostgreSqlConnectionString` | PostgreSQL connection; successful responses require durable audit writes |
| `Assistant:RetrievalTopK` | Maximum retrieved chunks (default 8) |
| `Assistant:HumanReviewConfidenceThreshold` | Heuristic score below which human review is required (default 0.72) |

Use managed identity and private networking in Azure. `DefaultAzureCredential` is used for Azure OpenAI and Search; the API does not use or log API keys.

## Database and API

Apply [database/schema.pgsql](database/schema.pgsql) using a migration identity. Keep the runtime DB identity least-privileged (including insert-only access to `audit_events`) and configure retention, backups, encryption, and immutable/WORM audit retention according to bank policy. See the architecture guide for the API request/response contract and role checks.

## Dashboard, sign-in, and model connection

The dashboard is served by the .NET application at `/`. MSAL is pinned in `package-lock.json` and bundled locally; the browser calls same-origin API endpoints and receives no AI/Search secrets. Its Content Security Policy permits only same-origin scripts/styles plus the Entra endpoints needed for sign-in. In normal use the API validates Entra access tokens and app roles. For local-only work without Entra, enable the explicit Development-only synthetic identity setting in the setup above; the UI labels this mode clearly. Never use that bypass outside the local Development environment.

Ollama is the default local model provider for both agent chat and query embeddings. Install Ollama and pull the configured models (`qwen3:1.7b` and `nomic-embed-text`), then run the app with `Assistant:AiProvider=Ollama`. Azure OpenAI remains available by setting `Assistant:AiProvider=AzureOpenAI` and configuring its endpoint and deployments; `DefaultAzureCredential` is used with no browser/API key. Azure AI Search is still required for document retrieval, and its vector index dimension must match the selected embedding model (the default Ollama model produces 768 dimensions). Local Development can bypass Entra only with the explicit synthetic identity setting above; shared/deployed use must configure Entra.

## Build and run

```powershell
npm ci
npm run build
dotnet restore
dotnet build --configuration Release
dotnet test --configuration Release
```

Container build (the Dockerfile builds the pinned browser bundle):

```powershell
docker build -t banking-assistant:local .
```

CI is defined in `.github/workflows/ci.yml`; it restores, builds, tests, reports vulnerable dependencies, and builds the container. Pin GitHub Actions to organization-approved commit SHAs before production use.

## What is still pending

The application implementation and reference documentation are present, but deployment is **not configured or production-ready**. In particular:

- Provision and authorize Azure OpenAI chat/embedding deployments, Azure AI Search, PostgreSQL, and Microsoft Entra app roles; configure endpoints and deployment names in local secrets or the target runtime.
- Build the trusted document ingestion/indexing and ACL synchronization pipeline. No bank corpus or index is included.
- Apply `database/schema.pgsql` through a controlled migration process and configure production database identities, TLS, backups, retention, and audit controls.
- Complete security/privacy/threat-model review; test tenant and document ACL isolation, four-eyes review, prompt injection, citations, and failure cases with synthetic or approved sanitized data.
- Add production reviewer notifications/SLA, observability and alerting, quotas/resiliency, disaster recovery, and approved data-retention controls.
- Before publishing as open source, select a license if reuse is intended, enable private vulnerability reporting, protect the default branch, and pin GitHub Actions to organization-approved commit SHAs.

The Search ACL fields must come from trusted governance metadata, never caller input. See [the deployment guide](docs/deployment-guide.md) for the full checklist. The repository has no production certification or compliance approval.
