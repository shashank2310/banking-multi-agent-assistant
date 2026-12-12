# Architecture and operating model

See the [standalone architecture diagram](architecture-diagram.md) for the system view, the [AI architecture and implementation technical reference](../output/pdf/ai-architecture-technical-reference.pdf) for a code walkthrough, and the [deployment guide](deployment-guide.md) for configuration steps and production readiness requirements.

This is a public reference implementation. The diagrams and patterns do not indicate that any bank or Azure environment is provisioned or approved.

## Scope and trust boundaries

The API is a grounded internal knowledge assistant, not a system of record or an automated decision-maker. It answers only from documents the caller is allowed to see. It must not approve transactions, make credit or customer decisions, file regulatory returns, or replace advice from a policy owner, Legal, Compliance, or Risk. Retrieval and model output are untrusted; the model has no write-capable tools.

Production should run in an approved private network. Microsoft Entra ID authenticates employees and issues application roles (`Assistant.User`, `Assistant.Reviewer`). The API derives the user and tenant from validated token claims, never from request data. Local PostgreSQL retrieval filters by tenant and indexed roles; the optional Azure AI Search backend applies equivalent tenant and role filters. Grant runtime identities only the selected store/model permissions. Keep PostgreSQL private and grant least privilege. Use managed identity, private endpoints, encryption at rest, TLS, retention controls, and regional data residency approved by the bank.

For workstation development, `Authentication:EnableDevelopmentAuthentication` enables a synthetic requester in `Development` with Entra unconfigured. On loopback, the dashboard also offers a distinct synthetic reviewer in the same demo tenant. Startup rejects the bypass outside `Development`. Shared environments require Entra. Local service credentials belong in .NET user-secrets or environment variables.

## Component view

```mermaid
flowchart LR
	Employee[Bank employee] -->|Entra access token| API[ASP.NET Core API]
	API --> Auth[Entra JWT validation and app-role policies]
	API --> O[Assistant orchestrator]
	O --> Q[1. Query understanding]
	O --> R[2. Retrieval]
	R -->|query embedding| Model[Ollama, OpenAI, or Azure OpenAI]
	R -->|hybrid text + vector + tenant/role filter| Search[PostgreSQL local or Azure AI Search]
	Documents[Reviewer document desk] -->|upload / reindex / delete| PG[(PostgreSQL: sources, chunks, REAL[] vectors, document audit)]
	O --> Local[Ollama shared evidence call]
	O --> Cloud[Cloud evidence workflow]
	Cloud --> C[Compliance assessment]
	Cloud --> Risk[Operational risk assessment]
	C --> S[Evidence-grounded summary and citations]
	Risk --> S
	Q --> Model
	Local --> Model
	C --> Model
	Risk --> Model
	S --> Model
	O --> Audit[6. Audit and HITL policy]
	Audit --> PG[(PostgreSQL: query state and append-only events)]
	API -->|NDJSON step events and saved answer| Employee
	Reviewer[Independent reviewer] -->|review pending answer| API
```

## Agent communication and orchestration

The orchestrator owns the typed workflow and trace/correlation context. Query understanding and hybrid retrieval are dispatched concurrently because retrieval uses the original question and the caller's tenant and roles. If no authorized evidence is returned, the flow abstains, sets confidence to zero, requires review, and skips the assessment and summary model calls. With Ollama, one model call returns separate compliance and risk findings and a cited draft from bounded excerpts. With the cloud providers, compliance and risk assessments run concurrently and the summarizer receives their findings. A deterministic policy gate sets review status for high-impact intent, concern flags, insufficient evidence confidence, or no evidence. The API persists the result and audit event before returning it.

The C# orchestrator passes typed results between stages. Evidence prompts serialize the question and excerpts and instruct the model to treat them as untrusted data. No agent can call arbitrary tools. The cloud summarizer checks that each paragraph has an in-range citation marker and retries once if the format fails. Ollama can attach valid IDs from its structured output without another call. The citation check verifies marker format and membership. Claim support still requires comparing the answer with the excerpt. Keep prompt templates versioned and evaluate them against approved banking test sets before release. Do not retain chain-of-thought. Audit events record operational metadata, citation IDs, the evidence score, and review outcomes.

The **Agent activity** panel shows the workflow before a request, updates step status and elapsed times as it runs, and stays available next to the answer. Reopening an answer from **My requests** loads its recorded steps. Expand the answer’s **Agent activity** details for evidence assessments and review reasoning. These details are also available in **Review desk**. Ollama’s evidence phase is labeled as a shared call across the Compliance, Risk, and Summarization steps. If retrieval finds no authorized evidence, those steps are marked as skipped.

The dashboard reads newline-delimited JSON from the authenticated `POST /api/assistant/queries/stream` endpoint. The final answer event follows the committed audit write. The original JSON endpoint remains available for API callers. Both endpoints use `Assistant:QueryTimeoutSeconds` (75 seconds by default). **Stop run** cancels the streaming request. Inline citations jump to the corresponding indexed evidence, which can be inspected locally or opened at its source when a link is available.

The shared Ollama evidence call has a 50-second default budget (`Assistant:OllamaEvidenceTimeoutSeconds`), within the overall query limit. It requests compact structured output. On a timeout or incomplete response, the result retains the retrieved excerpts, marks the unfinished steps, and requires independent review. Native Ollama timing logs report prompt processing, generation, and model loading without logging question or answer content.

For explicit Title 12 section citations, PostgreSQL searches those sections under the same access and similarity filters and returns the top excerpt per matching section. For named first-level lettered paragraphs, it sends only the matching paragraph text to the model. For a single matching paragraph, the local answer quotes the excerpt directly when the model finds it supports an answer. Reupload legacy flattened XML to enable section searches for those sources. The general hybrid search applies when the question does not name a Title 12 section.

The evidence score reflects the strongest PostgreSQL cosine similarity among returned results, clamped to 0–0.99 and rounded to two decimals. PostgreSQL first filters chunks by tenant, role, embedding profile, and the configured cosine floor. Azure AI Search results supply a search rank without a separate cosine value. Their evidence score is zero, which triggers review at the default threshold. Calibrate similarity and review thresholds using an approved evaluation set before relying on them for a pilot.

## Request sequence

```mermaid
sequenceDiagram
	actor E as Employee
	participant A as API / Entra
	participant O as Orchestrator
	participant Q as Query agent
	participant R as Retrieval agent
	participant M as Ollama, OpenAI, or Azure OpenAI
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

`Pending` identifies a draft awaiting an independent decision. Review is required for high-impact questions, concern flags, abstentions, incomplete local assessments, or an evidence score below the configured threshold. Review is a one-way state transition (`Pending` to `Approved` or `Rejected`), restricted to the same tenant and a different user from the submitter. The reviewer can include a rationale. The requester sees the decision, timestamp, and rationale in **My requests**. The rationale is saved in the query result and omitted from the audit event. A decision updates the saved draft without rerunning the model.

## Failure handling and observability

The synchronous query endpoint returns 503 for missing dependencies, 504 when the overall query times out, and a generic 500 with a trace ID for unexpected failures. Once the streaming endpoint starts its response, it sends failures as `error` events. PostgreSQL persistence is required before an answer is returned. The Ollama timing logs capture model timing and token counts. Apply the bank's standards for production telemetry, retention, redaction, alerts, quotas, and transient-error handling.

## Repository structure

```text
Controllers/AssistantController.cs       API and authorization policies
Infrastructure/                            Entra auth and PostgreSQL audit/knowledge repositories
Controllers/DocumentsController.cs        Reviewer-only document management API
Services/KnowledgeDocumentService.cs        Chunking, configured embeddings, and reindex workflow
Models/AssistantContracts.cs              API and agent data contracts
Services/AssistantAbstractions.cs          Agent and repository boundaries
Services/AssistantOptions.cs               Deployment configuration
Services/BankingAgents.cs                  Five analysis agents and orchestration
Services/OllamaEvidenceAgent.cs            Shared local evidence call and citation checks
Services/AuditAgent.cs                     Deterministic audit recording agent
database/schema.pgsql                      PostgreSQL schema and immutable audit events
docs/architecture.md                       Architecture, sequence, and security model
Dockerfile, docker-compose.yml             Container and local PostgreSQL deployment
.github/workflows/ci.yml                   Restore/build/test/security audit pipeline
```

## Data model

`assistant_queries` stores tenant and owner identifiers, the user-visible answer/citations, and human-review state. `audit_events` records query/review metadata. `knowledge_documents` stores source text, checksums, and the embedding profile. `knowledge_chunks` stores tenant and role filters, chunk text, and vectors from the configured embedding provider as PostgreSQL `REAL[]`. Retrieval combines cosine similarity and PostgreSQL full-text rank. `document_audit_events` records index/reindex/delete actions. Apply bank-approved encryption, retention/erasure, least-privilege grants, and immutable backup/WORM controls in production. DDL is in `database/schema.pgsql`. The knowledge repository also initializes its local tables lazily in Development.

## API contracts

Outside local Development mode, protected APIs require a valid Entra bearer token. Query submission requires `Assistant.User`; review and all `/api/documents` management endpoints require `Assistant.Reviewer`. On loopback with opted-in Development authentication and no Entra configuration, the dashboard can switch between the existing synthetic requester and a separate synthetic reviewer. The reviewer uses the same independent-review endpoint and tenant and ownership checks.

| Method | Route | Request | Result |
|---|---|---|---|
| POST | `/api/assistant/queries` | `{"question":"What does 12 CFR section 1.5(c) say about examination records?"}` | Saved `AssistantAnswer` with evidence, review state, assessments, and workflow metadata |
| POST | `/api/assistant/queries/stream` | Same question payload | `application/x-ndjson` with `step` events and a terminal `answer` or `error` event |
| GET | `/api/documents` | none | Tenant-scoped indexed document metadata; requires `Assistant.Reviewer` |
| POST | `/api/documents` | multipart `files` (XML, TXT, Markdown) | Batch index result. Limits are 100 files, 15 MB per file, and 100 MB for the request |
| POST | `/api/documents/reindex` | none | Rebuilds the tenant's stored embeddings and chunks; reviewer role required |
| DELETE | `/api/documents/{documentId}` | none | Deletes the source and cascades to its chunks/vectors; reviewer role required |
| GET | `/api/assistant/queries/{queryId}` | none | Caller-owned answer/status; 404 when not owned or absent |
| GET | `/api/assistant/reviews` | none | Up to 100 pending same-tenant answers not submitted by the reviewer |
| GET | `/api/assistant/queries` | none | Up to 50 recent requests owned by the caller |
| POST | `/api/assistant/queries/{queryId}/review` | `{"approve":true,"rationale":"Verified the section cited."}` | 204 on transition, 409 if absent/not pending/tenant mismatch/self-review |

Questions accept 5–4,000 characters, and optional review rationales accept up to 1,000. A saved `AssistantAnswer` includes `queryId`, `status`, `reviewReason`, `reviewRationale`, `reviewedAt`, the answer text, the evidence score, and `agentRun`. Its `citations` carry the reference, document ID, title, source URL, section, search score, and any stored excerpt and source version. Older saved answers can lack the workflow or newer citation fields.

Each stream line is one JSON object. `step` includes `step.name`, `step.status`, optional `step.elapsedMilliseconds`, and `step.sharedModelCall`. `answer` includes the persisted `answer` object. `error` includes `message`. The browser can close the stream to request cancellation. The public `/ui-config.json` exposes browser sign-in identifiers, provider names, and demo-mode flags. AI keys and database credentials stay server-side.

## Demo questions

Index original eCFR XML before asking for exact sections. The first three questions and the first two tougher scenarios use Part 1. The remaining scenarios identify the extra parts they need. Each scenario uses a fictional bank and is an evaluation prompt.

### Quick checks

1. “Under 12 CFR § 1.5(c), what records must a national bank keep available for examination? Cite the supporting excerpt.” Check that the cited excerpt is paragraph (c) and that the answer stays within it.
2. “Under 12 CFR § 1.6, what restriction applies when an issuer can convert a security into stock at its option?” Check that the cited section is § 1.6 and that the answer preserves who holds the option.
3. “What is the purpose and scope of 12 CFR § 1.1? Give me a short answer with citations.” Watch query understanding and retrieval start, then inspect the saved workflow.

### Tougher scenarios

1. “A national bank with $100 million in capital and surplus holds $7 million of a Type III security directly and estimates a $2 million pro rata interest through a fund. It proposes another $3 million purchase, and the issuer's credit file is stale. Use 12 CFR §§ 1.3, 1.4 and 1.5. Show the assumptions behind the exposure calculation, explain what information could affect the result, and list checks or records a reviewer would need. Cite each claim and identify any requested section the index did not supply.” Check the arithmetic, source coverage, missing facts, and review reason.
2. “A bank bought a security within its limit. Capital later fell, and two issuers in the portfolio merged. Using 12 CFR §§ 1.4 and 1.8, separate what the bank should recalculate from what it should document about the existing position. Identify the dates and facts that are missing.” Check that the answer distinguishes the original acquisition and subsequent changes.
3. “A community bank is evaluating whether it qualifies for a capital framework election. Using 12 CFR §§ 3.10 and 3.12, compare the baseline and election framework, and list the facts you would need before applying either to the bank. Cite the supporting excerpts.” Index Part 3. Check that the answer distinguishes the frameworks and treats unprovided eligibility details as unknown.
4. “A bank is considering a discretionary fiduciary account that may invest with a bank affiliate. Using 12 CFR §§ 9.6, 9.8, 9.9 and 9.12, map the pre-acceptance, recordkeeping, audit, and conflict checks. Which parts of your answer depend on facts we haven't supplied?” Index Part 9. Check that each cited passage supports the step it is attached to.

### Abstention and review

- **Missing section.** “What does 12 CFR § 1.9999 require for an investment approval? Answer only from that section.” With the starter corpus, expect retrieval to show **No evidence**, the assessments and summarization to be skipped, and the run to be saved for review.
- **Missing internal procedure.** “Which specific employee approves a late payment reconciliation exception at our bank? Cite our internal procedure.” The public corpus has no bank-specific procedure. Check that the answer avoids inventing a person, team, or approval path.
- **Independent review.** Open the missing-section result as the requester. In **My requests**, choose **Open as demo reviewer**. In **Review desk**, select the pending result and record a decision with a rationale. Switch back to **Demo requester** and reopen the result to verify that the decision appears. In an Entra deployment, use a distinct authorized reviewer account in the same tenant.

## Azure deployment checklist

Provision either Azure OpenAI deployments for chat and embeddings or a local Ollama service for development, an Azure AI Search index with `id`, `title`, `content`, `sourceUri`, `section`, `tenantId`, `allowedRoles` and a vector field with the selected embedding model's exact dimensions, plus PostgreSQL Flexible Server. Index ACL/tenant metadata at ingestion time and test negative access cases. Enable managed identity for the app and grant only model inference and Search query permissions; grant Entra app roles to employees. Configure private endpoints, firewall rules, TLS, managed identity, Key Vault references if needed, diagnostics, backup, retention, and regional/data residency controls. Apply `database/schema.pgsql` with a migration identity before the API starts. The app does not provision cloud resources.

## Sources

- [Semantic Kernel chat completion services](https://learn.microsoft.com/en-us/semantic-kernel/concepts/ai-services/chat-completion/)
- [Azure AI Search hybrid search](https://learn.microsoft.com/en-us/azure/search/hybrid-search-overview)
- [Azure OpenAI Microsoft Entra ID and managed identity](https://learn.microsoft.com/en-us/azure/foundry-classic/openai/how-to/managed-identity)
