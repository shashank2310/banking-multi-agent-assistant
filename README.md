# Banking Multi-Agent Knowledge Assistant

**Public reference implementation — not production-ready or approved for use with real banking/customer data.** This .NET 10 Web API demonstrates Semantic Kernel with Azure OpenAI, Azure AI Search hybrid retrieval, PostgreSQL audit/review state, and Microsoft Entra ID application roles. It is advisory only and must not make or execute banking decisions.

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

- .NET 10 SDK
- Docker Desktop / Docker Engine for local PostgreSQL
- Azure OpenAI chat and embedding deployments, Azure AI Search service/index, and an Entra app registration with `Assistant.User` and `Assistant.Reviewer` app roles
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
   dotnet user-secrets set "AzureAd:TenantId" "<tenant-id>"
   dotnet user-secrets set "AzureAd:ClientId" "<api-application-client-id>"
   dotnet user-secrets set "Assistant:AzureOpenAIEndpoint" "https://<resource>.openai.azure.com/"
   dotnet user-secrets set "Assistant:ChatDeployment" "<approved-chat-deployment>"
   dotnet user-secrets set "Assistant:EmbeddingDeployment" "<approved-embedding-deployment>"
   dotnet user-secrets set "Assistant:SearchEndpoint" "https://<search-service>.search.windows.net"
   dotnet user-secrets set "Assistant:SearchIndex" "<index-name>"
   dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "Host=localhost;Port=5432;Database=banking_assistant;Username=<user>;Password=<secret>"
   dotnet run
   ```
4. Call the routes in `Banking-Multi-Agent-Assistant.http` with a token containing the required app role. The API fails closed when Entra is not configured. Missing AI/Search/PostgreSQL configuration returns an explicit 503 rather than simulated success.

To start the sample API and database with Docker Compose, copy `.env.example` to `.env`, supply the database password and Azure settings, then run `docker compose up --build`. The API container must be given a secure workload identity in its actual runtime; do not inject long-lived production credentials into Compose or GitHub Actions.

## Configuration

| Setting | Purpose |
|---|---|
| `AzureAd:TenantId`, `AzureAd:ClientId` | Entra JWT validation; protected endpoints are fail-closed without them |
| `Assistant:AzureOpenAIEndpoint` | Azure OpenAI resource endpoint |
| `Assistant:ChatDeployment` | Configured chat deployment name |
| `Assistant:EmbeddingDeployment` | Configured embedding deployment used to query vectors |
| `Assistant:SearchEndpoint`, `Assistant:SearchIndex` | Azure AI Search endpoint and index |
| `Assistant:SearchContentVectorField` | Search vector field (must match the embedding dimensions) |
| `Assistant:PostgreSqlConnectionString` | PostgreSQL connection; successful responses require durable audit writes |
| `Assistant:RetrievalTopK` | Maximum retrieved chunks (default 8) |
| `Assistant:HumanReviewConfidenceThreshold` | Heuristic score below which human review is required (default 0.72) |

Use managed identity and private networking in Azure. `DefaultAzureCredential` is used for Azure OpenAI and Search; the API does not use or log API keys.

## Database and API

Apply [database/schema.pgsql](database/schema.pgsql) using a migration identity. Keep the runtime DB identity least-privileged (including insert-only access to `audit_events`) and configure retention, backups, encryption, and immutable/WORM audit retention according to bank policy. See the architecture guide for the API request/response contract and role checks.

## Build and run

```powershell
dotnet restore
dotnet build --configuration Release
dotnet test --configuration Release
```

Container build:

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
