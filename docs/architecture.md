# Architecture and operating model

See the [standalone architecture diagram](architecture-diagram.md) for a presentation-friendly system view, and the [deployment guide](deployment-guide.md) for configuration steps and production readiness requirements.

This is a public reference implementation. The diagrams and patterns do not indicate that any bank or Azure environment is provisioned or approved.

## Scope and trust boundaries

The API is a grounded internal knowledge assistant, not a system of record or an automated decision-maker. It answers only from documents the caller is allowed to see. It must not approve transactions, make credit or customer decisions, file regulatory returns, or replace advice from a policy owner, Legal, Compliance, or Risk. Retrieval and model output are untrusted; the model has no write-capable tools.

Production should run in an approved private network. Microsoft Entra ID authenticates employees and issues application roles (`Assistant.User`, `Assistant.Reviewer`). The API derives the user and tenant from validated token claims, never from request data. Local PostgreSQL retrieval filters by tenant and indexed roles; the optional Azure AI Search backend applies equivalent tenant and role filters. Grant runtime identities only the selected store/model permissions. Keep PostgreSQL private and grant least privilege. Use managed identity, private endpoints, encryption at rest, TLS, retention controls, and regional data residency approved by the bank.

For workstation development only, an explicit `Authentication:EnableDevelopmentAuthentication` setting enables a clearly labeled synthetic identity when running in the `Development` environment and Entra is not configured. It grants both app roles, is rejected at startup outside `Development`, and must never be enabled in shared or deployed environments. Without Entra or this local-only opt-in, protected endpoints fail closed. Local service configuration belongs in .NET user-secrets or environment variables, never checked-in settings.

## Component view

```mermaid
flowchart LR
	Employee[Bank employee] -->|Entra access token| API[ASP.NET Core API]
	API --> Auth[Entra JWT validation and app-role policies]
	API --> O[Assistant orchestrator]
	O --> Q[1. Query understanding]
	O --> R[2. Retrieval]
	R -->|query embedding| Model[Configured model provider: local Ollama or Azure OpenAI]
	R -->|hybrid text + vector + tenant/role filter| Search[PostgreSQL local or Azure AI Search]
	Documents[Reviewer document desk] -->|upload / reindex / delete| PG[(PostgreSQL: sources, chunks, REAL[] vectors, document audit)]
	O --> C[3. Compliance assessment]
	O --> Risk[4. Operational risk assessment]
	O --> S[5. Evidence-grounded summary and citations]
	Q --> Model
	C --> Model
	Risk --> Model
	S --> Model
	O --> Audit[6. Audit and HITL policy]
	Audit --> PG[(PostgreSQL: query state and append-only events)]
	Employee -->|review pending high-impact answer| API
```

## Agent communication and orchestration

The orchestrator owns the typed workflow and trace/correlation context. Query understanding and hybrid retrieval are dispatched concurrently because retrieval uses the original question and the caller's tenant and roles. If no authorized evidence is returned, the flow abstains, sets confidence to zero, requires review, and skips the assessment and summary model calls. With Ollama, one model call returns separate compliance and risk findings and a cited draft from bounded excerpts. With the cloud providers, compliance and risk assessments run concurrently and the summarizer receives their findings. A deterministic policy gate sets review status for high-impact intent, concern flags, insufficient evidence confidence, or no evidence. The API persists the result and audit event before returning it.

Agents return typed, bounded outputs. Documents and user text are passed as serialized data and explicitly treated as untrusted instructions. No agent can call arbitrary tools. Keep prompt templates versioned and evaluate them against approved banking test sets before release. Do not retain chain-of-thought; the audit event contains operational metadata, citation IDs, confidence, and review outcomes only.

**Agent activity** opens under each new answer and is available when the answer is reopened from My Requests or the Review Desk. It shows the configured providers, measured step durations, retrieved excerpt count, evidence assessments, review decision, and successful audit recording. Ollama's evidence phase is labeled as a shared call and its output is split into the three displayed steps. With no authorized evidence, both assessments and summarization are shown as skipped. The timeline records workflow events and uses the answer's published findings for display.

The dashboard first shows **Live agent activity** using the authenticated `POST /api/assistant/queries/stream` endpoint. It reads newline-delimited JSON events as steps start, finish, or are skipped. A final answer event follows the committed audit write. The original JSON endpoint remains available for API callers. Both query endpoints use `Assistant:QueryTimeoutSeconds` (75 seconds by default). The dashboard can stop a run by closing its stream.

The shared Ollama evidence call has a 25-second budget. If it reaches that budget or returns an incomplete response, the result retains the retrieved excerpts, marks the unfinished steps, and requires independent review.

For explicit Title 12 section citations, PostgreSQL searches the cited parts under the same access and similarity filters. It prioritizes the top excerpt per exact section. Older indexes can still return relevant excerpts from the same part. The general hybrid search is available as a fallback when the narrower search yields no evidence.

The evidence score reflects the strongest PostgreSQL cosine similarity among accepted results. PostgreSQL first filters chunks by tenant, role, embedding profile, and the configured cosine floor. Azure AI Search rank cannot be compared directly with this similarity, so its answers require review under the default policy. Calibrate similarity and review thresholds using an approved evaluation set before relying on them for a pilot.

## Request sequence

```mermaid
sequenceDiagram
	actor E as Employee
	participant A as API / Entra
	participant O as Orchestrator
	participant Q as Query agent
	participant R as Retrieval agent
	participant M as Ollama or Azure OpenAI
	participant X as PostgreSQL or Azure AI Search
	participant C as Compliance agent
	participant RK as Risk agent
	participant S as Summary agent
	participant AU as Audit agent
	participant P as PostgreSQL audit store

	E->>A: POST /api/assistant/queries + bearer token
	A->>A: Validate tenant, subject, Assistant.User role
	A->>O: Question + validated identity
	par query understanding
		O->>Q: Classify intent and impact
		Q->>M: Semantic Kernel chat completion
		M-->>Q: Typed classification
	and evidence retrieval
		O->>R: Question + tenant + roles
		R->>M: Generate query embedding
		M-->>R: Query vector
		R->>X: Hybrid query with mandatory tenant/role filters
		X-->>R: Authorized evidence and ranked citations
	end
	alt no authorized evidence
		O->>O: Abstain; confidence 0; require human review
	else evidence available
		alt Ollama
			O->>M: Question and bounded excerpts
			M-->>O: Compliance finding, risk finding, cited draft
		else cloud provider
			par compliance review
				O->>C: Check policy/regulatory evidence
				C->>M: Grounded compliance prompt
				M-->>C: Findings and flags
			and operational risk review
				O->>RK: Check operational-risk evidence
				RK->>M: Grounded risk prompt
				M-->>RK: Findings and flags
			end
			O->>S: Question + findings + source evidence
			S->>M: Citation-constrained summary prompt
			M-->>S: Advisory answer with citation markers
		end
	end
	O->>AU: Record intent, review reason, confidence, citation IDs
	AU->>P: Persist result and append-only event in one transaction
	P-->>AU: Commit
	AU-->>O: Audit confirmed
	O-->>A: Answer, citations, confidence, review state
	A-->>E: 200 OK
```

```mermaid
sequenceDiagram
	actor Reviewer
	participant API as Assistant API
	participant DB as PostgreSQL
	Reviewer->>API: POST /api/assistant/queries/{id}/review
	API->>API: Validate Entra token + Assistant.Reviewer role
	API->>DB: Update pending status in tenant; require reviewer != owner
	DB->>DB: Append review event in same transaction
	DB-->>API: Updated or no longer reviewable
	API-->>Reviewer: 204 No Content or 409 Conflict
```

## Human-in-the-loop policy

`Pending` identifies a draft awaiting an independent decision. Review is required for high-impact questions, concern flags, abstentions, or an evidence score below the configured threshold. Review is a one-way state transition (`Pending` to `Approved` or `Rejected`), restricted to the same tenant and a different user from the submitter. The reviewer can include a rationale. The requester sees the decision, timestamp, and rationale in My Requests. The rationale is saved in the query result and omitted from the audit event.

## Failure handling and observability

Missing configuration returns 503 with a trace ID; unknown failures are logged with a trace ID and return a generic 500. No prompt, question, or answer is written to application logs. PostgreSQL persistence is required to return success. Add production OpenTelemetry traces/metrics, Azure Monitor alerts, service-level objectives, retry/backoff policies for transient Azure errors, circuit breakers, quotas, content filtering, and redacted telemetry under the bank's standards. Do not retry non-idempotent review updates without an idempotency strategy.

## Repository structure

```text
Controllers/AssistantController.cs       API and authorization policies
Infrastructure/                            Entra auth and PostgreSQL audit/knowledge repositories
Controllers/DocumentsController.cs        Reviewer-only document management API
Services/KnowledgeDocumentService.cs        Chunking, Ollama embeddings, and reindex workflow
Models/AssistantContracts.cs              API and agent data contracts
Services/AssistantAbstractions.cs          Agent and repository boundaries
Services/AssistantOptions.cs               Deployment configuration
Services/BankingAgents.cs                  Five analysis agents and orchestration
Services/AuditAgent.cs                     Deterministic audit recording agent
database/schema.pgsql                      PostgreSQL schema and immutable audit events
docs/architecture.md                       Architecture, sequence, and security model
Dockerfile, docker-compose.yml             Container and local PostgreSQL deployment
.github/workflows/ci.yml                   Restore/build/test/security audit pipeline
```

## Data model

`assistant_queries` stores tenant and owner identifiers, the user-visible answer/citations, and human-review state. `audit_events` records query/review metadata. `knowledge_documents` stores source text and checksums; `knowledge_chunks` stores tenant and role filters, chunk text, and Ollama/Azure embedding values as PostgreSQL `REAL[]`. Retrieval combines cosine similarity and PostgreSQL full-text rank. `document_audit_events` records index/reindex/delete actions. Apply bank-approved encryption, retention/erasure, least-privilege grants, and immutable backup/WORM controls in production. DDL is in `database/schema.pgsql`; local schema creation is also performed lazily by the knowledge repository.

## API contracts

Outside local Development mode, protected APIs require a valid Entra bearer token. Query submission requires `Assistant.User`; review and all `/api/documents` management endpoints require `Assistant.Reviewer`. In opted-in local Development mode only, a synthetic identity supplies both roles without an Entra token.

| Method | Route | Request | Result |
|---|---|---|---|
| POST | `/api/assistant/queries` | `{"question":"Which approval is required for a high-risk payment exception?"}` | `AssistantAnswer`: `queryId`, `intent`, `topics[]`, `answer`, `confidenceScore`, `confidenceMethod`, `requiresHumanReview`, `reviewReason`, `status`, `complianceAssessment` and `riskAssessment` (`summary`, `flags[]`), `citations[]` (`reference`, `documentId`, `title`, `source`, `section`, `searchScore`), `createdAt` |
| GET | `/api/documents` | none | Tenant-scoped indexed document metadata; requires `Assistant.Reviewer` |
| POST | `/api/documents` | multipart `files` (XML, TXT, Markdown) | Batch index result; max 100 files, 15 MB each; reviewer role required |
| POST | `/api/documents/reindex` | none | Rebuilds the tenant's stored embeddings and chunks; reviewer role required |
| DELETE | `/api/documents/{documentId}` | none | Deletes the source and cascades to its chunks/vectors; reviewer role required |
| GET | `/api/assistant/queries/{queryId}` | none | Caller-owned answer/status; 404 when not owned or absent |
| GET | `/api/assistant/reviews` | none | Up to 100 pending same-tenant answers not submitted by the reviewer |
| GET | `/api/assistant/queries` | none | Up to 50 recent requests owned by the caller |
| POST | `/api/assistant/queries/{queryId}/review` | `{"approve":true,"rationale":"Verified the section cited."}` | 204 on transition, 409 if absent/not pending/tenant mismatch/self-review |

Questions are limited to 4,000 characters. The response confidence method states explicitly that the score is heuristic. The API never accepts tenant, user, ACL, or document filters from the caller. The public `/ui-config.json` endpoint exposes only the Entra tenant, SPA client ID, and delegated API scope needed by the browser; it never exposes secrets.

## Example scenarios

1. **Compliance policy lookup:** “What evidence must accompany a sanctions-screening override?” Retrieval returns current policy chunks the user may access. Compliance checks obligations, Risk highlights override/control risks, and the summary cites each claim. Any flags send the answer to review.
2. **Operational SOP:** “What is the escalation path when a payment reconciliation misses cutoff?” The answer summarizes retrieved SOP steps and identifies cited document sections. An unsupported or low-evidence answer is abstained/escalated, not completed by inference.
3. **Regulatory circular comparison:** “What changed in the latest circular affecting our onboarding controls?” Retrieval is tenant/role scoped; the assistant cites indexed circular versions and calls out that Legal/Compliance must validate applicability. High impact requires approval.
4. **Access boundary:** An employee asks for a restricted risk document. The Search ACL filter excludes it; the response does not reveal the title or whether that document exists.

## Azure deployment checklist

Provision either Azure OpenAI deployments for chat and embeddings or a local Ollama service for development, an Azure AI Search index with `id`, `title`, `content`, `sourceUri`, `section`, `tenantId`, `allowedRoles` and a vector field with the selected embedding model's exact dimensions, plus PostgreSQL Flexible Server. Index ACL/tenant metadata at ingestion time and test negative access cases. Enable managed identity for the app and grant only model inference and Search query permissions; grant Entra app roles to employees. Configure private endpoints, firewall rules, TLS, managed identity, Key Vault references if needed, diagnostics, backup, retention, and regional/data residency controls. Apply `database/schema.pgsql` with a migration identity before the API starts. The app does not provision cloud resources.

## Sources

- [Semantic Kernel chat completion services](https://learn.microsoft.com/en-us/semantic-kernel/concepts/ai-services/chat-completion/)
- [Azure AI Search hybrid search](https://learn.microsoft.com/en-us/azure/search/hybrid-search-overview)
- [Azure OpenAI Microsoft Entra ID and managed identity](https://learn.microsoft.com/en-us/azure/foundry-classic/openai/how-to/managed-identity)
