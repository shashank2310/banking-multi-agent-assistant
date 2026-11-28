# Banking Multi-Agent Knowledge Assistant

**Public reference implementation — not production-ready or approved for use with real banking/customer data.** This .NET 10 application demonstrates a same-origin dashboard and API using Semantic Kernel, local Ollama, tenant-scoped PostgreSQL hybrid retrieval and vector storage, PostgreSQL audit/review state, and Microsoft Entra ID app roles. OpenAI and Azure OpenAI are opt-in model providers. Azure AI Search is an optional retrieval provider. It is advisory only and must not make or execute banking decisions.

Do not commit credentials, internal documents, customer/employee data, private endpoints, or production configuration. Read [SECURITY.md](SECURITY.md), [CONTRIBUTING.md](CONTRIBUTING.md), and the [deployment guide](docs/deployment-guide.md) before using or contributing. This repository currently has no `LICENSE`; public visibility does not grant permission to reuse or redistribute it. The maintainer must choose and add a license before open-source reuse is intended.

## Architecture

- [Standalone architecture diagram](docs/architecture-diagram.md)
- [Architecture and sequence diagrams, agent flow, API contracts, database design, and scenarios](docs/architecture.md)
- [Deployment and configuration guide](docs/deployment-guide.md)
- [Starter corpus sources and attribution](docs/data-sources.md)

The diagrams describe a reference design. A local reviewer-gated ingestion flow is implemented; production document approval, source governance, fine-grained ACL synchronization, Azure resources, Entra assignments, and production controls must be configured and reviewed separately.

Agent responsibilities:

1. **Query Understanding** — classifies intent/topics and marks high-impact requests.
2. **Retrieval** — creates a query embedding and combines lexical and vector search, with mandatory tenant and role ACL filters.
3. **Compliance** — identifies evidenced policy/regulatory concerns.
4. **Risk** — identifies evidenced operational-risk concerns.
5. **Summarization** — produces an advisory summary grounded in evidence with citation markers.
6. **Audit** — persists decision metadata, citation IDs, state transitions, and review outcomes; does not store chain-of-thought or raw questions in audit events.

Compliance and Risk assessments run concurrently. Weak PostgreSQL matches are excluded, and the assistant abstains when the remaining evidence cannot support an answer. High-impact requests, concern flags, and evidence scores below threshold require independent review. **My requests** shows recent answers and their review decisions. Evidence cards show indexed excerpts, source sections when available, and document checksums for local sources.

## Requirements

- .NET 10 SDK and Node.js 22+ (to build the pinned MSAL browser bundle)
- Docker Desktop / Docker Engine for local PostgreSQL
- Ollama for local chat and embeddings (default), or Azure OpenAI when selected; local PostgreSQL for hybrid lexical/vector retrieval and audit state
- Azure AI Search only when `Assistant:RetrievalProvider=AzureAISearch`; Entra app registration and roles for shared/deployed use (local Development can use the explicit synthetic identity)
- A developer identity (`az login`) or managed identity for Azure services when selected

Model deployment names are configuration values: select deployments approved by your bank, available in the target Azure region, and compatible with the selected retrieval store's vector dimensions. No model or cloud resource is provisioned by this repository.

## Local setup

1. Start local PostgreSQL and Ollama, then download the configured models:

   ```powershell
   docker compose up -d postgres ollama
   docker compose exec ollama ollama pull qwen3:1.7b
   docker compose exec ollama ollama pull nomic-embed-text
   ```

   For an API running on the host, PostgreSQL is at `127.0.0.1:55432` and Ollama is at `http://localhost:11434`. The app creates its local knowledge tables on first use; `database/schema.pgsql` is the controlled-deployment schema reference.
2. Download the starter source corpus and bundle the UI:

   ```powershell
   .\scripts\download-ecfr-corpus.ps1
   npm ci
   npm run build
   ```

   The downloader saves 51 official U.S. Title 12 CFR parts to ignored `data/public-corpus`. In Documents, select all downloaded XML files and choose **Index selected**. Indexing can take a long time on CPU; completed documents are saved individually, so repeat the upload after an interruption to resume.
3. Set local configuration using user-secrets or environment variables; never place credentials in `appsettings*.json`:

   ```powershell
   # Local-only bypass. Do not use this setting outside Development.
   dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"
   dotnet user-secrets set "Assistant:AiProvider" "Ollama"
   dotnet user-secrets set "Assistant:OllamaEndpoint" "http://localhost:11434"
   dotnet user-secrets set "Assistant:OllamaChatModel" "qwen3:1.7b"
   dotnet user-secrets set "Assistant:OllamaEmbeddingModel" "nomic-embed-text"
   dotnet user-secrets set "Assistant:RetrievalProvider" "PostgreSql"
   dotnet user-secrets set "Assistant:SearchIndex" "<index-name>"
   dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "Host=127.0.0.1;Port=55432;Database=banking_assistant;Username=<user>;Password=<secret>"
       dotnet run
       ```
   4. For local-only testing without Entra, use the opt-in Development identity. It grants both app roles and is rejected outside Development. Configure Entra before shared/deployed use. A missing selected AI provider or PostgreSQL service returns an explicit error rather than simulated success.

To start the sample API and database with Docker Compose, copy `.env.example` to `.env`, supply the database password and Azure settings, then run `docker compose up --build`. The API container must be given a secure workload identity in its actual runtime; do not inject long-lived production credentials into Compose or GitHub Actions.

## Configuration

| Setting | Purpose |
|---|---|
| `AzureAd:TenantId`, `AzureAd:ClientId` | Entra API JWT validation; protected endpoints are fail-closed without them |
| `Authentication:EnableDevelopmentAuthentication` | Opt-in local-only synthetic user when Development mode and Entra is not configured; never enable outside local development |
| `AzureAd:UiClientId`, `AzureAd:UiApiScope` | Public SPA client ID and delegated API scope; no client secret is used in the browser |
| `Assistant:AiProvider` | `Ollama` (default), `OpenAI` (opt-in), or `AzureOpenAI` |
| `Assistant:RetrievalProvider` | `PostgreSql` (default local hybrid index) or `AzureAISearch` |
| `Assistant:OllamaEndpoint` | Ollama server URL, default `http://localhost:11434` for host-run app |
| `Assistant:OllamaChatModel`, `Assistant:OllamaEmbeddingModel` | Installed local Ollama model names |
| `Assistant:OpenAIChatModel`, `Assistant:OpenAIEmbeddingModel`, `Assistant:OpenAIApiKey` | Required only for `OpenAI`. Set the key through user-secrets or an environment secret |
| `Assistant:MinimumCosineSimilarity` | PostgreSQL relevance floor (default 0.50). Tune with examples for the selected embedding model |
| `Assistant:AzureOpenAIEndpoint`, `ChatDeployment`, `EmbeddingDeployment` | Retained settings used when `AiProvider` is `AzureOpenAI` |
| `Assistant:SearchEndpoint`, `Assistant:SearchIndex` | Required only when retrieval uses Azure AI Search |
| `Assistant:SearchContentVectorField` | Search vector field (must match the embedding dimensions) |
| `Assistant:PostgreSqlConnectionString` | PostgreSQL connection; successful responses require durable audit writes |
| `Assistant:RetrievalTopK` | Maximum retrieved chunks (default 5) |
| `Assistant:HumanReviewConfidenceThreshold` | Heuristic score below which human review is required (default 0.72) |

Use managed identity and private networking in Azure. Azure OpenAI and Azure AI Search use `DefaultAzureCredential`. The optional OpenAI API key stays server-side. Ollama remains active unless the provider selection is changed.

## Database and API

Use [database/schema.pgsql](database/schema.pgsql) as the controlled schema reference. Local knowledge tables are created lazily; production deployments must apply reviewed migrations and grant least-privilege document, query, and audit permissions. Configure retention, backups, encryption, and immutable/WORM audit retention according to bank policy. See the architecture guide for API contracts and roles.

## Dashboard, sign-in, and model connection

The dashboard is served by the .NET application at `/`. MSAL is pinned in `package-lock.json` and bundled locally; the browser calls same-origin API endpoints and receives no AI/Search secrets. Its Content Security Policy permits only same-origin scripts/styles plus the Entra endpoints needed for sign-in. The Documents menu requires the `Assistant.Reviewer` role. For local-only work without Entra, the Development identity is clearly labeled; never use that bypass outside local Development.

Ollama provides agent chat through `/api/chat` and document/query embeddings through `/api/embed`. PostgreSQL stores tenant-scoped source text, chunks, and `REAL[]` vectors. Hybrid retrieval ranks candidates that pass the cosine floor using vector similarity and full-text search. After upgrading, reupload original eCFR XML to add section metadata to previously indexed documents. Reindex sources when switching embedding models. `/health/ready` checks the PostgreSQL schema and, in Ollama mode, that the configured models are installed.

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

- For Azure deployments, provision and authorize Azure OpenAI, Azure AI Search, PostgreSQL, and Microsoft Entra roles; configure endpoints and deployment names in the target runtime.
- Approve source governance and implement fine-grained trusted ACL synchronization before ingesting internal documents. The local demo uses tenant-scoped storage with a fixed Assistant.User/Assistant.Reviewer role set. The downloader refreshes the full U.S. starter corpus. Git also tracks a subset of the XML files.
- Apply `database/schema.pgsql` through a controlled migration process and configure production database identities, TLS, backups, retention, and audit controls.
- Complete security/privacy/threat-model review; test tenant and document ACL isolation, four-eyes review, prompt injection, citations, and failure cases with synthetic or approved sanitized data.
- Add production reviewer notifications/SLA, observability and alerting, quotas/resiliency, disaster recovery, and approved data-retention controls.
- Before publishing as open source, select a license if reuse is intended, enable private vulnerability reporting, protect the default branch, and pin GitHub Actions to organization-approved commit SHAs.

The local prototype assigns indexed sources to `Assistant.User` and `Assistant.Reviewer` within the uploader's tenant. Before internal-document production use, derive fine-grained ACLs from trusted governance metadata, never caller input. See [the deployment guide](docs/deployment-guide.md) for the full checklist. The repository has no production certification or compliance approval.
