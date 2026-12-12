# Deployment and configuration guide

This guide configures the sample; it does not provision Azure resources. Choose resource regions, models, retention, private-network topology, and identity permissions according to your organization's requirements. Do not connect real bank documents or production data to an unreviewed deployment.

## 1. Prerequisites

- .NET 10 SDK and Node.js 22+ for the host app and dashboard build. Docker and Docker Compose provide the local PostgreSQL/container example.
- An Entra tenant and API registration for shared or deployed access. The workstation demo can use synthetic identities.
- Ollama for local chat and embeddings, or the OpenAI or Azure OpenAI settings for the selected provider.
- PostgreSQL database for local hybrid retrieval and audit state.
- Azure AI Search service/index only if selecting the optional `AzureAISearch` retrieval provider.

The host and Compose examples ship with configurable Ollama defaults. Cloud model and deployment names must be supplied when those providers are selected. Select deployments that are approved, available, fit your data residency rules, and match the embedding-vector dimensions configured in the Search index.

## 2. Configure Microsoft Entra ID

For the local workstation demo, `dotnet user-secrets set "Authentication:EnableDevelopmentAuthentication" "true"` enables the synthetic requester in `Development` when Entra credentials are absent. On loopback, the dashboard can switch to a distinct demo reviewer. Both personas share the demo tenant. The reviewer can access **Review desk** and **Documents**. The API still rejects self-review. Use Entra for shared access.

1. Register the API application and configure its accepted token audience and tenant using `AzureAd:TenantId` and `AzureAd:ClientId`.
2. Expose a delegated API scope (for example, `api://<api-client-id>/access_as_user`) and define app roles with exact values `Assistant.User` and `Assistant.Reviewer`. Assign roles to intended user/group principals.
3. Register a separate single-page application (SPA), add the API's delegated scope under API permissions, and add the dashboard origin (for example, `https://localhost:5001/`) as an SPA redirect URI using authorization code with PKCE. Grant consent according to organizational policy.
4. Configure `AzureAd:UiClientId` as the SPA's application (client) ID and `AzureAd:UiApiScope` as the full delegated scope (for example, `api://<api-client-id>/access_as_user`). `/ui-config.json` exposes public sign-in and dashboard settings. Store Azure service credentials server-side.
5. Confirm the access token contains validated `tid`, `oid` (or name identifier), and `roles` claims. Reviewers need `Assistant.Reviewer`; query submitters/readers need `Assistant.User`.
6. Test no-token, wrong-tenant, missing-role, and same-user review rejection. Missing Entra configuration deliberately fails closed.

Do not use a client secret for API callers. Use managed identity/workload identity for the API's Azure service-to-service access.

## 3. Configure retrieval and document ingestion

Local retrieval defaults to `Assistant:RetrievalProvider=PostgreSql`. PostgreSQL stores document embeddings in `REAL[]` and ranks matches using cosine similarity and full-text rank. Top-K defaults to five and the similarity floor defaults to 0.50. Explicit Title 12 references narrow retrieval to the named sections. Keep original XML for section and paragraph indexing. Validate latency and grounding before tuning retrieval.

The reviewer can list, upload, reindex, and remove documents. Upload accepts XML, TXT, and Markdown, with limits of 100 files, 15 MiB per file, and 100 MiB per request. Reupload matches sources by tenant and source URI. SHA-256 identifies changes to the indexed file. The application saves each completed document independently, so the earlier documents in a batch can remain indexed if an operation ends partway through.

To use Azure AI Search, set `Assistant:RetrievalProvider=AzureAISearch` and configure an index matching `id`, `title`, `content`, `sourceUri` (or `source`), `section`, `tenantId`, `allowedRoles`, and the configured vector field (default `contentVector`). Ensure filterability, vector profile, dimensions, and embedding model agree. The implementation sends full-text and vector queries with mandatory tenant/role filters.

A production trusted ingestion and governance pipeline is still required to:

- Ingest approved, versioned policies, procedures, circulars, risk documents, and internal knowledge records.
- Normalize documents into bounded, citable chunks and retain source identifiers, effective dates, versions, and section metadata.
- Generate vectors using the same embedding deployment and dimensions used at query time.
- Populate `tenantId` and `allowedRoles` from authoritative access governance metadata, not from document text or user input.
- Remove or invalidate obsolete/revoked material according to the source system's lifecycle and records-retention rules.

The local prototype implements ingestion and tenant/role filtering, but does not synchronize fine-grained ACLs from a trusted source system or manage regulatory approval/version lifecycle. Before production, test cross-tenant and unauthorized-role retrieval for both lexical and vector paths.

## 4. Configure the AI provider

`Assistant:QueryTimeoutSeconds` controls the overall query deadline, including retrieval, model calls, and audit. The default is 75 seconds. `Assistant:OllamaEvidenceTimeoutSeconds` sets a 50-second default budget for the shared evidence call, subject to the overall deadline. On an incomplete or timed-out evidence call, the app can save the retrieved excerpts for review. An overall timeout ends the request with a timeout message. Configure gateways to flush NDJSON events as they arrive on `/api/assistant/queries/stream`.

The default provider is local Ollama. On Windows, open the Ollama app from Start. It serves its API in the background once running. Pull the configured models once, then use the dashboard for questions. [Ollama for Windows](https://docs.ollama.com/windows)

```powershell
ollama pull qwen3:1.7b
ollama pull nomic-embed-text
```

For the host app, `Assistant:OllamaEndpoint` defaults to `http://localhost:11434`. Use one Ollama server on that port. When running the API and Ollama in Compose, the API connects to `http://ollama:11434`. Start the service and pull models with `docker compose exec ollama ollama pull qwen3:1.7b` and `docker compose exec ollama ollama pull nomic-embed-text`. Compose retains the downloaded models in the `ollama-data` volume.

Ollama is used for chat and document/query embeddings. `nomic-embed-text` produces 768-dimensional vectors in the default configuration. PostgreSQL stores vectors in `REAL[]`; changing the embedding model requires reindexing all sources. When using Azure AI Search, configure its vector field to the model's dimensions and use the same model for ingestion and queries.

For slow runs, check **Agent activity** to identify the waiting step. Native Ollama completion logs show load time, prompt processing and generation times, token counts, and finish reason. The evidence roles share one call on Ollama. Use `ollama ps` to inspect model placement and `/health/ready` to check PostgreSQL and the installed Ollama models. Verify inference latency and cloud dependencies with a separate smoke test.

To switch to Azure OpenAI, set `Assistant:AiProvider` to `AzureOpenAI` and configure the endpoint and deployments. To switch retrieval independently, set `Assistant:RetrievalProvider` to `AzureAISearch` and configure the Search endpoint, index, vector field, and ACL fields. `DefaultAzureCredential` authenticates Azure calls; no Azure API key is required or checked in.

For the OpenAI API, configure `Assistant:OpenAIChatModel`, `Assistant:OpenAIEmbeddingModel`, and the server-side secret `Assistant:OpenAIApiKey`, then set `Assistant:AiProvider=OpenAI`. Leave `Assistant:AiProvider=Ollama` to keep OpenAI inactive. OpenAI receives the inputs required for chat and embeddings when selected. Reindex the corpus after a provider or embedding model change, including switches between models with the same vector dimension.

## 5. Configure PostgreSQL

Apply `database/schema.pgsql` as a controlled migration using a migration identity, including on existing volumes upgrading to this version. Automatic knowledge schema updates run only in Development. For section-level citations on previously indexed eCFR documents, reupload the original XML because older installations stored only flattened text. Grant only required query-state and document CRUD permissions, and audit-event inserts. Validate PostgreSQL version, TLS, backup/restore, retention, and audit immutability controls. Do not run the local Compose database or its example user/password pattern in production.

Set `Assistant:PostgreSqlConnectionString` through a secure secret provider or workload identity where supported. Do not include production credentials in `.env`, source, logs, images, CI variables, or screenshots. Raw questions and reviewer comments are not stored in audit events; query result state contains the user-visible answer and citations, so apply approved data retention and access controls to it.

## 6. Local developer configuration

For the Windows host demo, follow [Local setup](../README.md#local-setup) to start PostgreSQL and Ollama, build the browser bundle, and configure the connection string. Run the `http` launch profile from your IDE or launch the project from its directory:

```powershell
dotnet run --project Banking-Multi-Agent-Assistant.csproj --launch-profile http
```

Open [the dashboard](http://localhost:5069/) and use the [demo questions](architecture.md#demo-questions) to check evidence and review. When developing against Azure services, provision access for your identity and sign in with `az login`. Configure the Entra settings from section 2 before sharing the app.

For local PostgreSQL only, copy `.env.example` to `.env`, replace the placeholder password with a strong throwaway local password, and run `docker compose up -d postgres`. The schema is applied only on the first initialization of the local data volume. Use a migration tool/client for changes to an existing volume; never delete data as a shortcut. Keep `.env` untracked.

## 7. Deploying a container

Build with `docker build -t banking-assistant:local .`. The image runs as a non-root user and listens on port 8080. For a real deployment, use an orchestrator that provides workload identity, private DNS/networking, secret references, health probes, resource limits, image scanning/signing, and approved policy enforcement. The Compose file is for local development, not a production topology; it includes a local database and `SSL Mode=Disable` for the private Compose network.

The API requires valid Entra settings (or the explicit local Development identity), the selected AI provider, PostgreSQL, and an indexed corpus before grounded answers can be returned. Azure AI Search is required only when selected. `/health/live` confirms process liveness. `/health/ready` checks the database schema and installed Ollama models when selected. Verify cloud dependencies and an indexed sample with a pilot smoke test.

For a two-account pilot, assign `Assistant.User` to the requester and `Assistant.Reviewer` to a distinct account in the same tenant. Ask a high-impact question, open the Review Desk from the reviewer account, decide with a rationale, then reopen the answer from **My requests** as the requester. For the local Development demo on loopback, use **Open as demo reviewer** in My requests and switch back to **Demo requester** after deciding. Set `ASSISTANT_TEST_OLLAMA_ENDPOINT` and `ASSISTANT_TEST_POSTGRES` before running `dotnet test` to enable the optional local service tests. The PostgreSQL test uses a temporary isolated schema.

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
