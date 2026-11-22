# Deployment and configuration guide

This guide configures the sample; it does not provision Azure resources. Choose resource regions, models, retention, private-network topology, and identity permissions according to your organization's requirements. Do not connect real bank documents or production data to an unreviewed deployment.

## 1. Prerequisites

- .NET 10 SDK for local development; Docker and Docker Compose for the local PostgreSQL/container example.
- An Entra tenant and API application registration configured to validate access tokens for this API.
- Ollama for local chat and embedding development by default, or Azure OpenAI chat/embedding deployments accessible to the application identity.
- Azure AI Search service and index, accessible to the application identity.
- PostgreSQL database accessible to the application identity.

Model/deployment names are intentionally not hardcoded. Select models and regional deployments that are approved, available, fit your data residency rules, and match the embedding-vector dimensions configured in the Search index.

## 2. Configure Microsoft Entra ID

For local-only development before Entra setup, an explicit synthetic identity can be enabled with `dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"`. It works only when `ASPNETCORE_ENVIRONMENT=Development` and Entra API credentials are absent; startup fails if the flag is true in another environment. It grants both app roles and bypasses authentication, so never enable it in a shared, test, staging, or production deployment. The dashboard displays a warning while this mode is active.

1. Register the API application and configure its accepted token audience and tenant using `AzureAd:TenantId` and `AzureAd:ClientId`.
2. Expose a delegated API scope (for example, `api://<api-client-id>/access_as_user`) and define app roles with exact values `Assistant.User` and `Assistant.Reviewer`. Assign roles to intended user/group principals.
3. Register a separate single-page application (SPA), add the API's delegated scope under API permissions, and add the dashboard origin (for example, `https://localhost:5001/`) as an SPA redirect URI using authorization code with PKCE. Grant consent according to organizational policy.
4. Configure `AzureAd:UiClientId` as the SPA's application (client) ID and `AzureAd:UiApiScope` as the full delegated scope (for example, `api://<api-client-id>/access_as_user`). These are public identifiers, not secrets. `/ui-config.json` exposes only these values and the tenant ID; never put a client secret or Azure service credential in browser code.
5. Confirm the access token contains validated `tid`, `oid` (or name identifier), and `roles` claims. Reviewers need `Assistant.Reviewer`; query submitters/readers need `Assistant.User`.
6. Test no-token, wrong-tenant, missing-role, and same-user review rejection. Missing Entra configuration deliberately fails closed.

Do not use a client secret for API callers. Use managed identity/workload identity for the API's Azure service-to-service access.

## 3. Configure and populate Azure AI Search

Create an index matching the fields in `docs/architecture.md` and the implementation: `id`, `title`, `content`, `sourceUri` (or `source`), `section`, `tenantId`, `allowedRoles`, and the configured vector field (default `contentVector`). Ensure field names, filterability, vector profile, vector dimensions, and embedding model agree. The implementation uses one full-text query and one vector query; Azure AI Search fuses hybrid results.

A trusted ingestion pipeline is required to:

- Ingest approved, versioned policies, procedures, circulars, risk documents, and internal knowledge records.
- Normalize documents into bounded, citable chunks and retain source identifiers, effective dates, versions, and section metadata.
- Generate vectors using the same embedding deployment and dimensions used at query time.
- Populate `tenantId` and `allowedRoles` from authoritative access governance metadata, not from document text or user input.
- Remove or invalidate obsolete/revoked material according to the source system's lifecycle and records-retention rules.

This ingestion pipeline, index provisioning, ACL synchronization, and index maintenance are not included in this repository. Before enabling retrieval, test that callers cannot retrieve another tenant's or unauthorized role's documents—including through vector search.

## 4. Configure the AI provider

The default provider is local Ollama. Install Ollama, then pull the configured models:

```powershell
ollama pull qwen3:1.7b
ollama pull nomic-embed-text
```

When running the API directly on the host, `Assistant:OllamaEndpoint` defaults to `http://localhost:11434`. Compose runs an Ollama service at `http://ollama:11434`; after starting Compose, pull models with `docker compose exec ollama ollama pull qwen3:1.7b` and `docker compose exec ollama ollama pull nomic-embed-text`. These models are downloaded separately from the container image and retained in the `ollama-data` volume. Local inference needs adequate memory/compute; model performance and quality vary.

Ollama is used for both chat and query embeddings. The default `nomic-embed-text` embedding has 768 dimensions; configure the Azure AI Search vector field for that dimension and use the same embedding model when indexing documents. Changing the embedding model requires re-embedding indexed content.

To switch to Azure OpenAI, set `Assistant:AiProvider` to `AzureOpenAI` and configure `Assistant:AzureOpenAIEndpoint`, `Assistant:ChatDeployment`, and `Assistant:EmbeddingDeployment`. Semantic Kernel handles chat completion and the Azure OpenAI SDK handles embeddings. `DefaultAzureCredential` authenticates Azure calls; no Azure API key is required or checked in. Search remains an Azure dependency whichever model provider is selected.

## 5. Configure PostgreSQL

Apply `database/schema.pgsql` as a controlled migration using a migration identity. The runtime account needs only the required query-state `SELECT`/`INSERT`/`UPDATE` permissions and audit-event `INSERT` permission. Validate the deployment's PostgreSQL version, TLS configuration, backup/restore, retention, and audit immutability controls. Do not run the local Compose database or its example user/password pattern in production.

Set `Assistant:PostgreSqlConnectionString` through a secure secret provider or workload identity where supported. Do not include production credentials in `.env`, source, logs, images, CI variables, or screenshots. Raw questions and reviewer comments are not stored in audit events; query result state contains the user-visible answer and citations, so apply approved data retention and access controls to it.

## 6. Local developer configuration

After creating resources and granting your developer identity the required roles, run `az login`, then use user-secrets from the application project directory:

```powershell
dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"
dotnet user-secrets set "Assistant:AiProvider" "Ollama"
dotnet user-secrets set "Assistant:OllamaEndpoint" "http://localhost:11434"
dotnet user-secrets set "Assistant:OllamaChatModel" "qwen3:1.7b"
dotnet user-secrets set "Assistant:OllamaEmbeddingModel" "nomic-embed-text"
dotnet user-secrets set "Assistant:SearchEndpoint" "https://<search-service>.search.windows.net"
dotnet user-secrets set "Assistant:SearchIndex" "<index-name>"
dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "<local-or-development-connection-string>"
npm ci
npm run build
dotnet run
```

The local Development authentication setting above is only a workstation convenience. Remove it and configure the Entra settings from section 2 before deploying or sharing the app. Set `Assistant:SearchContentVectorField` only if the index vector field has a different approved name. Tune `Assistant:RetrievalTopK` and `Assistant:HumanReviewConfidenceThreshold` only after evaluation on a representative, approved corpus; the confidence score is a heuristic and not a probability.

For local PostgreSQL only, copy `.env.example` to `.env`, replace the placeholder password with a strong throwaway local password, and run `docker compose up -d postgres`. The schema is applied only on the first initialization of the local data volume. Use a migration tool/client for changes to an existing volume; never delete data as a shortcut. Keep `.env` untracked.

## 7. Deploying a container

Build with `docker build -t banking-assistant:local .`. The image runs as a non-root user and listens on port 8080. For a real deployment, use an orchestrator that provides workload identity, private DNS/networking, secret references, health probes, resource limits, image scanning/signing, and approved policy enforcement. The Compose file is for local development, not a production topology; it includes a local database and `SSL Mode=Disable` for the private Compose network.

The API requires valid Entra settings, Azure AI Search, the selected AI provider, and PostgreSQL before query requests can succeed. `/health/live` only confirms that the process is alive; it does not check downstream dependencies or indicate production readiness.

## 8. Production readiness still required

Before a production/bank-data rollout, complete at least:

- Security architecture/threat-model and privacy/data-protection review.
- Trusted ingestion/indexing and end-to-end negative tests for tenant and document ACL isolation.
- Entra app registration, role assignment, keyless workload identity, network isolation, and least-privilege resource grants.
- Human reviewer queue ownership, notification/escalation SLA, and approved operating procedures.
- Grounded-answer, citation, prompt-injection, retrieval-quality, bias, and model-safety evaluations on approved synthetic or sanitized test data.
- Automated API, authorization, database, migration, resiliency, and retrieval isolation tests; release gates and rollback.
- Production observability, redaction, alerting, quotas, service-level objectives, DR/restore tests, and approved retention/deletion controls.
- Dependency/image scanning, pinned GitHub Actions, protected branches, signed releases, and review of the public-repository disclosure.

The project is a public reference implementation, not a production certification, compliance opinion, banking policy source, or substitute for organizational review.
