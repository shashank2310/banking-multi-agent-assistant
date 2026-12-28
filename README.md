# Banking Multi-Agent Knowledge Assistant

**Public reference implementation — not production-ready or approved for use with real banking/customer data.** This .NET 10 application demonstrates a same-origin dashboard and API using Semantic Kernel, local Ollama, tenant-scoped PostgreSQL hybrid retrieval and vector storage, PostgreSQL audit/review state, and Microsoft Entra ID app roles. OpenAI and Azure OpenAI are opt-in model providers. Azure AI Search is an optional retrieval provider. It is advisory only and must not make or execute banking decisions.

Do not commit credentials, internal documents, customer/employee data, private endpoints, or production configuration. Read [SECURITY.md](SECURITY.md), [CONTRIBUTING.md](CONTRIBUTING.md), and the [deployment guide](docs/deployment-guide.md) before using or contributing. This repository currently has no `LICENSE`; public visibility does not grant permission to reuse or redistribute it. The maintainer must choose and add a license before open-source reuse is intended.

## Architecture

- [Standalone architecture diagram](docs/architecture-diagram.md)
- [Architecture and sequence diagrams, agent flow, API contracts, database design, and scenarios](docs/architecture.md)
- [AI architecture and implementation technical reference (PDF)](output/pdf/ai-architecture-technical-reference.pdf)
- [YouTube demo](https://youtu.be/CX0KXL-HmrU)
- [Deployment and configuration guide](docs/deployment-guide.md)
- [Starter corpus sources and attribution](docs/data-sources.md)
- [Demo questions and expected workflow checks](docs/architecture.md#demo-questions)

The diagrams describe a reference design. A local reviewer-gated ingestion flow is implemented; production document approval, source governance, fine-grained ACL synchronization, Azure resources, Entra assignments, and production controls must be configured and reviewed separately.

Agent responsibilities:

1. **Query Understanding** — classifies intent/topics and marks high-impact requests.
2. **Retrieval** — creates a query embedding and combines lexical and vector search, with mandatory tenant and role ACL filters.
3. **Compliance** — identifies evidenced policy/regulatory concerns.
4. **Risk** — identifies evidenced operational-risk concerns.
5. **Summarization** — produces an advisory summary grounded in evidence with citation markers.
6. **Audit** — persists decision metadata, citation IDs, state transitions, and review outcomes; does not store chain-of-thought or raw questions in audit events.

Query understanding and retrieval start concurrently. With Ollama, one evidence call produces the Compliance, Risk, and Summarization outputs. With a cloud provider, Compliance and Risk run concurrently before Summarization. The dashboard streams step status and timing during the run and saves the workflow with the answer. High-impact requests, concern flags, weak evidence, abstentions, and incomplete local assessments require independent review. **My requests** shows the requester's saved answers and review decisions.

## Requirements

- .NET 10 SDK and Node.js 22+ (to build the pinned MSAL browser bundle)
- Docker Desktop / Docker Engine for local PostgreSQL
- Ollama for local chat and embeddings by default, or OpenAI or Azure OpenAI when selected
- PostgreSQL for the default retrieval index and audit state
- Azure AI Search only when `Assistant:RetrievalProvider=AzureAISearch`; Entra app registration and roles for shared/deployed use (local Development can use the explicit synthetic identity)
- A developer identity (`az login`) or managed identity for Azure services when selected

Model deployment names are configuration values: select deployments approved by your bank, available in the target Azure region, and compatible with the selected retrieval store's vector dimensions. No model or cloud resource is provisioned by this repository.

## Local setup

1. Copy `.env.example` to `.env` if you do not already have one, set a local PostgreSQL password, and start PostgreSQL:

   ```powershell
   docker compose up -d --wait postgres
   ```

   The host app connects to PostgreSQL at `127.0.0.1:55432`. Compose applies `database/schema.pgsql` on a fresh database volume.
2. On Windows, open Ollama from Start to run its API in the background. Pull the two models on first setup. Once installed, the Windows app can serve them without an open PowerShell window. [Ollama for Windows](https://docs.ollama.com/windows)

   ```powershell
   ollama pull qwen3:1.7b
   ollama pull nomic-embed-text
   ```

   For containerized Ollama, follow the [deployment guide](docs/deployment-guide.md#4-configure-the-ai-provider) instead of starting a second service on port 11434.
3. Build the dashboard, configure the host app with .NET user-secrets, and launch the loopback HTTP profile. Use the same database name, username, and password as in `.env`.

   ```powershell
   npm ci
   npm run build
   dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"
   dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "Host=127.0.0.1;Port=55432;Database=banking_assistant;Username=assistant_app;Password=<local-password>"
   dotnet run --project Banking-Multi-Agent-Assistant.csproj --launch-profile http
   ```

4. Open the [dashboard](http://localhost:5069/). In **Documents**, upload `data/public-corpus/title-12-part-1.xml` and choose **Index selected**. Part 1 is enough for the basic demo. Use the [corpus guide](docs/data-sources.md) to add Parts 3 and 9 or the full starter set. Reupload original XML for any sources indexed by older versions without section metadata.

The Development identities are for loopback demos with Entra unconfigured. The Compose API runs in Production mode and requires Entra for protected endpoints. Supply workload identity for any Azure services in its deployment environment.

## Try the demo

Watch the [YouTube demo](https://youtu.be/CX0KXL-HmrU) for a guided walkthrough of the dashboard, grounded retrieval, agent activity, citations, abstention, and independent review.

In Northstar’s **Knowledge desk**, ask “Under 12 CFR § 1.5(c), what records must a national bank keep available for examination? Cite the supporting excerpt.”

- **Agent activity** shows each step’s status and timing while the answer is being prepared. It also identifies the shared Ollama evidence call and offers **Stop run**.
- Click an inline citation to jump to **Source evidence**. Open the indexed excerpt to verify the wording, or follow the source link to eCFR.
- **My requests** reopens saved answers with their recorded agent activity. The requester can read an advisory draft immediately. If it is awaiting review, use **Open as demo reviewer** to record an independent decision in **Review desk**, then switch back to **Demo requester** to see the decision.

[More demo questions and checks](docs/architecture.md#demo-questions)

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
| `Assistant:QueryTimeoutSeconds` | Overall query deadline (default 75 seconds) |
| `Assistant:OllamaEvidenceTimeoutSeconds` | Shared Ollama evidence-call budget (default 50 seconds, bounded by the overall query deadline) |
| `Assistant:HumanReviewConfidenceThreshold` | Heuristic score below which human review is required (default 0.72) |

Use managed identity and private networking in Azure. Azure OpenAI and Azure AI Search use `DefaultAzureCredential`. The optional OpenAI API key stays server-side. Ollama remains active unless the provider selection is changed.

## Database and API

Use [database/schema.pgsql](database/schema.pgsql) as the controlled schema reference. Local knowledge tables are created lazily; production deployments must apply reviewed migrations and grant least-privilege document, query, and audit permissions. Configure retention, backups, encryption, and immutable/WORM audit retention according to bank policy. See the architecture guide for API contracts and roles.

## Dashboard, sign-in, and model connection

The dashboard is served by the .NET application at `/`. MSAL is pinned in `package-lock.json` and bundled locally; the browser calls same-origin API endpoints and receives no AI/Search secrets. Its Content Security Policy permits only same-origin scripts/styles plus the Entra endpoints needed for sign-in. The Documents menu requires the `Assistant.Reviewer` role. For local-only work without Entra, the Development identity is clearly labeled; never use that bypass outside local Development.

The server asks browsers to revalidate dashboard files before reusing a cached copy. After pulling UI changes, run `npm run build` from the repo root and refresh the dashboard. Restart the .NET host after changes to server configuration or code.

Ollama provides agent chat through `/api/chat` and document/query embeddings through `/api/embed`. PostgreSQL stores tenant-scoped source text, chunks, and `REAL[]` vectors. Hybrid retrieval ranks candidates that pass the cosine floor using vector similarity and full-text search. After upgrading, reupload original eCFR XML to add section metadata to previously indexed documents. Reindex sources when switching embedding models. `/health/ready` checks the PostgreSQL schema and, in Ollama mode, that the configured models are installed.

## Build and run

```powershell
npm ci
npm run build
dotnet restore Banking-Multi-Agent-Assistant.slnx
dotnet build Banking-Multi-Agent-Assistant.slnx --configuration Release --no-restore
dotnet test Banking-Multi-Agent-Assistant.slnx --configuration Release --no-build
```

Container build (the Dockerfile builds the pinned browser bundle):

```powershell
docker build -t banking-assistant:local .
```

CI is defined in `.github/workflows/ci.yml`; it restores, builds, tests, reports vulnerable dependencies, and builds the container. Push runs target `main`. The workflow also declares pull request and manual triggers. Pin GitHub Actions to organization-approved commit SHAs before production use.

## What is still pending

The application implementation and reference documentation are present, but deployment is **not configured or production-ready**. In particular:

- For Azure deployments, provision and authorize Azure OpenAI, Azure AI Search, PostgreSQL, and Microsoft Entra roles; configure endpoints and deployment names in the target runtime.
- Approve source governance and implement fine-grained trusted ACL synchronization before ingesting internal documents. The local demo uses tenant-scoped storage with a fixed Assistant.User/Assistant.Reviewer role set. The downloader refreshes the full U.S. starter corpus. Git also tracks a subset of the XML files.
- Apply `database/schema.pgsql` through a controlled migration process and configure production database identities, TLS, backups, retention, and audit controls.
- Complete security/privacy/threat-model review; test tenant and document ACL isolation, four-eyes review, prompt injection, citations, and failure cases with synthetic or approved sanitized data.
- Add production reviewer notifications/SLA, observability and alerting, quotas/resiliency, disaster recovery, and approved data-retention controls.
- Before publishing as open source, select a license if reuse is intended, enable private vulnerability reporting, protect the default branch, and pin GitHub Actions to organization-approved commit SHAs.

The local prototype assigns indexed sources to `Assistant.User` and `Assistant.Reviewer` within the uploader's tenant. Before internal-document production use, derive fine-grained ACLs from trusted governance metadata, never caller input. See [the deployment guide](docs/deployment-guide.md) for the full checklist. The repository has no production certification or compliance approval.
