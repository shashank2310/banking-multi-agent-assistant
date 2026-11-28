# Deployment and configuration guide

This guide configures the sample; it does not provision Azure resources. Choose resource regions, models, retention, private-network topology, and identity permissions according to your organization's requirements. Do not connect real bank documents or production data to an unreviewed deployment.

## 1. Prerequisites

- .NET 10 SDK for local development; Docker and Docker Compose for the local PostgreSQL/container example.
- An Entra tenant and API application registration configured to validate access tokens for this API.
- Ollama for local chat and embedding development by default, or Azure OpenAI chat/embedding deployments accessible to the application identity.
- PostgreSQL database for local hybrid retrieval and audit state.
- Azure AI Search service/index only if selecting the optional `AzureAISearch` retrieval provider.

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

## 3. Configure retrieval and document ingestion

Local retrieval defaults to `Assistant:RetrievalProvider=PostgreSql`. PostgreSQL stores `knowledge_documents`, `knowledge_chunks`, and vectors in `REAL[]`; the application combines cosine similarity with PostgreSQL full-text rank. The local top-K default is five to fit the default Ollama model context; adjust only after validating latency and grounded-answer quality. The Documents menu and `/api/documents` endpoints support reviewer-authorized batch ingestion, reindex, listing, and deletion. The API accepts XML, TXT, and Markdown files up to 15 MB each (100 files per batch). Reuploading a source with the same tenant-scoped source URI replaces its content and chunks; SHA-256 checksums identify content changes. Reindex replaces all chunks/vectors transactionally.

To use Azure AI Search, set `Assistant:RetrievalProvider=AzureAISearch` and configure an index matching `id`, `title`, `content`, `sourceUri` (or `source`), `section`, `tenantId`, `allowedRoles`, and the configured vector field (default `contentVector`). Ensure filterability, vector profile, dimensions, and embedding model agree. The implementation sends full-text and vector queries with mandatory tenant/role filters.

A production trusted ingestion and governance pipeline is still required to:

- Ingest approved, versioned policies, procedures, circulars, risk documents, and internal knowledge records.
- Normalize documents into bounded, citable chunks and retain source identifiers, effective dates, versions, and section metadata.
- Generate vectors using the same embedding deployment and dimensions used at query time.
- Populate `tenantId` and `allowedRoles` from authoritative access governance metadata, not from document text or user input.
- Remove or invalidate obsolete/revoked material according to the source system's lifecycle and records-retention rules.

The local prototype implements ingestion and tenant/role filtering, but does not synchronize fine-grained ACLs from a trusted source system or manage regulatory approval/version lifecycle. Before production, test cross-tenant and unauthorized-role retrieval for both lexical and vector paths.

## 4. Configure the AI provider

`Assistant:QueryTimeoutSeconds` controls the maximum time for a query to complete across retrieval, model calls, and audit. The default is 75 seconds. Requests that hit the limit stop and return a timeout message. Configure the gateway to permit NDJSON responses to flush immediately for `/api/assistant/queries/stream`.

The default provider is local Ollama. Install Ollama, then pull the configured models:

```powershell
ollama pull qwen3:1.7b
ollama pull nomic-embed-text
```

When running the API directly on the host, `Assistant:OllamaEndpoint` defaults to `http://localhost:11434`. Compose runs an Ollama service at `http://ollama:11434`; after starting Compose, pull models with `docker compose exec ollama ollama pull qwen3:1.7b` and `docker compose exec ollama ollama pull nomic-embed-text`. These models are downloaded separately from the container image and retained in the `ollama-data` volume. Local inference needs adequate memory/compute; model performance and quality vary.

Ollama is used for chat and document/query embeddings. `nomic-embed-text` produces 768-dimensional vectors in the default configuration. PostgreSQL stores vectors in `REAL[]`; changing the embedding model requires reindexing all sources. When using Azure AI Search, configure its vector field to the model's dimensions and use the same model for ingestion and queries.

To switch to Azure OpenAI, set `Assistant:AiProvider` to `AzureOpenAI` and configure the endpoint and deployments. To switch retrieval independently, set `Assistant:RetrievalProvider` to `AzureAISearch` and configure the Search endpoint, index, vector field, and ACL fields. `DefaultAzureCredential` authenticates Azure calls; no Azure API key is required or checked in.

For the OpenAI API, configure `Assistant:OpenAIChatModel`, `Assistant:OpenAIEmbeddingModel`, and the server-side secret `Assistant:OpenAIApiKey`, then set `Assistant:AiProvider=OpenAI`. Leave `Assistant:AiProvider=Ollama` to keep OpenAI inactive. OpenAI receives the inputs required for chat and embeddings when selected. Reindex the corpus after a provider or embedding model change, including switches between models with the same vector dimension.

## 5. Configure PostgreSQL

Apply `database/schema.pgsql` as a controlled migration using a migration identity, including on existing volumes upgrading to this version. Automatic knowledge schema updates run only in Development. For section-level citations on previously indexed eCFR documents, reupload the original XML because older installations stored only flattened text. Grant only required query-state and document CRUD permissions, and audit-event inserts. Validate PostgreSQL version, TLS, backup/restore, retention, and audit immutability controls. Do not run the local Compose database or its example user/password pattern in production.

Set `Assistant:PostgreSqlConnectionString` through a secure secret provider or workload identity where supported. Do not include production credentials in `.env`, source, logs, images, CI variables, or screenshots. Raw questions and reviewer comments are not stored in audit events; query result state contains the user-visible answer and citations, so apply approved data retention and access controls to it.

## 6. Local developer configuration

After creating resources and granting your developer identity the required roles, run `az login`, then use user-secrets from the application project directory:

```powershell
dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"
dotnet user-secrets set "Assistant:AiProvider" "Ollama"
dotnet user-secrets set "Assistant:OllamaEndpoint" "http://localhost:11434"
dotnet user-secrets set "Assistant:OllamaChatModel" "qwen3:1.7b"
dotnet user-secrets set "Assistant:OllamaEmbeddingModel" "nomic-embed-text"
dotnet user-secrets set "Assistant:RetrievalProvider" "PostgreSql"
dotnet user-secrets set "Assistant:PostgreSqlConnectionString" "<local-or-development-connection-string>"
.\scripts\download-ecfr-corpus.ps1
npm ci
npm run build
dotnet run
```

The local Development authentication setting above is only a workstation convenience. Remove it and configure the Entra settings from section 2 before deploying or sharing the app. Set `Assistant:SearchContentVectorField` only if the index vector field has a different approved name. Tune `Assistant:RetrievalTopK` and `Assistant:HumanReviewConfidenceThreshold` only after evaluation on a representative, approved corpus; the confidence score is a heuristic and not a probability.

For local PostgreSQL only, copy `.env.example` to `.env`, replace the placeholder password with a strong throwaway local password, and run `docker compose up -d postgres`. The schema is applied only on the first initialization of the local data volume. Use a migration tool/client for changes to an existing volume; never delete data as a shortcut. Keep `.env` untracked.

## 7. Deploying a container

Build with `docker build -t banking-assistant:local .`. The image runs as a non-root user and listens on port 8080. For a real deployment, use an orchestrator that provides workload identity, private DNS/networking, secret references, health probes, resource limits, image scanning/signing, and approved policy enforcement. The Compose file is for local development, not a production topology; it includes a local database and `SSL Mode=Disable` for the private Compose network.

The API requires valid Entra settings (or the explicit local Development identity), the selected AI provider, PostgreSQL, and an indexed corpus before grounded answers can be returned. Azure AI Search is required only when selected. `/health/live` confirms process liveness. `/health/ready` checks the database schema and installed Ollama models when selected. Verify cloud dependencies and an indexed sample with a pilot smoke test.

For a two-account pilot, assign `Assistant.User` to the requester and `Assistant.Reviewer` to a distinct account in the same tenant. Ask a high-impact question, open the Review Desk from the reviewer account, decide with a rationale, then reopen the answer from **My requests** as the requester. The fixed local Development identity can exercise Q&A and document management. Set `ASSISTANT_TEST_OLLAMA_ENDPOINT` and `ASSISTANT_TEST_POSTGRES` before running `dotnet test` to enable the optional local service tests. The PostgreSQL test uses a temporary isolated schema.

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
