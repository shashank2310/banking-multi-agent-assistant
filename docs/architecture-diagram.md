# System architecture diagram

This diagram describes the reference implementation and its trust boundaries. It does not imply that Azure resources are provisioned or production controls have been independently certified.

```mermaid
flowchart TB
	subgraph UserBoundary[Employee and reviewer boundary]
		Employee[Employee client]
		Reviewer[Independent reviewer]
		Entra[Microsoft Entra ID<br/>JWT and app roles]
		Employee -->|Bearer token| Entra
		Reviewer -->|Bearer token| Entra
	end

	subgraph AppBoundary[Private application boundary]
		API[ASP.NET Core .NET 10 API<br/>authentication, authorization, rate limits]
		Orchestrator[Typed assistant orchestrator]
		Query[1. Query understanding]
		Retrieval[2. Retrieval]
		Compliance[3. Compliance assessment]
		Risk[4. Operational risk assessment]
		Summary[5. Grounded summary<br/>citation checks]
		Audit[6. Audit and HITL gate]

		API --> Orchestrator
		Orchestrator --> Query
		Orchestrator --> Retrieval
		Orchestrator --> Compliance
		Orchestrator --> Risk
		Orchestrator --> Summary
		Orchestrator --> Audit
	end

	subgraph ServiceBoundary[Model and retrieval backends]
		Model[Selected model provider<br/>Ollama locally or Azure OpenAI]
		Search[Optional Azure AI Search<br/>keyword + vector hybrid query]
	end

	subgraph DataBoundary[Restricted data boundary]
		PostgreSQL[(PostgreSQL<br/>sources, chunks, REAL[] vectors,<br/>query state and audit events)]
		Sources[Public regulations or<br/>approved tenant documents]
		Ingestion[Reviewer-gated Documents UI/API<br/>upload, reindex, delete]
		Sources --> Ingestion --> PostgreSQL
	end

	Entra -->|validated identity claims| API
	Query -->|Semantic Kernel chat| Model
	Retrieval -->|embed query| Model
	Retrieval -->|default: hybrid tenant/role-filtered search| PostgreSQL
	Retrieval -.->|optional provider| Search
	Compliance -->|grounded assessment| Model
	Risk -->|grounded assessment| Model
	Summary -->|evidence-bounded prompt| Model
	Audit -->|atomic result + audit write| PostgreSQL
	API -->|POST query / GET owned result| Employee
	Reviewer -->|pending queue / approve or reject| API
	Audit -->|Pending when high impact, flagged,<br/>weak or absent evidence| Reviewer

	classDef boundary fill:#f4f4f4,stroke:#555,stroke-width:1px;
	class UserBoundary,AppBoundary,ServiceBoundary,DataBoundary boundary;
```

## Data flow

1. In shared/deployed environments, Entra validates the caller and the API requires `Assistant.User` or `Assistant.Reviewer` app roles as appropriate. Local Development may opt into the clearly labeled synthetic identity; it is blocked outside Development. Tenant and user identifiers come from validated claims, never request parameters.
2. Query understanding classifies intent and impact using the configured provider (local Ollama by default, or Azure OpenAI). Retrieval embeds the query and uses PostgreSQL full-text plus cosine ranking by default, filtered by validated tenant and indexed roles; Azure AI Search is an optional configured backend.
3. Compliance and Risk inspect only retrieved authorized evidence in parallel. The summarizer returns an advisory answer with `[C1]`-style references. The API rejects answers with missing or out-of-range citation markers.
4. No authorized evidence produces an abstention and mandatory review, without asking the model to answer from general knowledge.
5. The audit agent stores result state and an append-only metadata event before returning success. A different same-tenant reviewer may approve/reject a pending result.

## Trust and operational notes

- Treat user content, documents, model results, and citations as untrusted input. The local demo uses a fixed role set and tenant partition; production fine-grained ACL metadata must come from trusted governance.
- The model cannot take banking actions. A human review status is an approval record for the answer, not an authorization to execute a transaction or replace a control owner.
- The displayed confidence is a retrieval-evidence heuristic, not a calibrated probability.
- The local ingestion and PostgreSQL index are implemented. Azure resources, optional Azure AI Search index, production ACL synchronization, monitoring, and identity roles still require provisioning and review. See [deployment guide](deployment-guide.md).
