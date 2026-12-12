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
		Local[Ollama shared evidence call<br/>compliance, risk, cited draft]
		Cloud[Cloud evidence workflow]
		Compliance[Compliance assessment]
		Risk[Operational risk assessment]
		Summary[Grounded summary]
		Review[Human review rules]
		Audit[Audit recording]

		API --> Orchestrator
		Orchestrator --> Query
		Orchestrator --> Retrieval
		Query --> Evidence{Authorized evidence available?}
		Retrieval --> Evidence
		Evidence -->|Ollama| Local
		Evidence -->|Cloud| Cloud
		Cloud --> Compliance --> Summary
		Cloud --> Risk --> Summary
		Local --> Review
		Summary --> Review --> Audit
		Evidence -.->|No evidence: abstain| Review
	end

	subgraph ServiceBoundary[Model and retrieval backends]
		Model[Selected model provider<br/>Ollama, OpenAI, or Azure OpenAI]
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
	Local -->|one evidence call| Model
	Retrieval -->|embed query| Model
	Retrieval -->|default: hybrid tenant/role-filtered search| PostgreSQL
	Retrieval -.->|optional provider| Search
	Compliance -->|grounded assessment| Model
	Risk -->|grounded assessment| Model
	Summary -->|evidence-bounded prompt| Model
	Audit -->|atomic result + audit write| PostgreSQL
	Employee -->|submit or reopen an owned request| API
	API -->|NDJSON step events and saved answer| Employee
	Reviewer -->|pending queue / approve or reject| API
	Audit -->|Pending review| Reviewer

	classDef boundary fill:#f4f4f4,stroke:#555,stroke-width:1px;
	class UserBoundary,AppBoundary,ServiceBoundary,DataBoundary boundary;
```

## Data flow

1. Entra validates callers in shared deployments. On loopback, opted-in Development authentication offers a synthetic requester and a separate demo reviewer. The API checks the app role. Request history requires ownership and review requires a different requester in the same tenant.
2. Query understanding and retrieval start concurrently. PostgreSQL is the default retrieval backend and narrows explicit Title 12 references to the named indexed sections and supported paragraphs. Azure AI Search is optional.
3. With Ollama, one authorized-evidence call produces the compliance and risk findings and the cited draft. Cloud providers run the assessments concurrently and summarize afterward. A single supported paragraph in the local path is quoted from the indexed excerpt.
4. Missing or insufficient evidence leads to abstention and review. High-impact intent, concern flags, weak evidence, and incomplete local analysis also trigger review. The dashboard shows live progress from the NDJSON stream.
5. The audit agent persists the result and its event before returning the answer. A different reviewer in the same tenant can approve or reject a pending result. The requester can see the saved decision in **My requests**.

## Trust and operational notes

- Treat user content, documents, model results, and citations as untrusted input. The local demo uses a fixed role set and tenant partition; production fine-grained ACL metadata must come from trusted governance.
- The model cannot take banking actions. A human review status is an approval record for the answer, not an authorization to execute a transaction or replace a control owner.
- The displayed confidence is a retrieval-evidence heuristic, not a calibrated probability.
- The local ingestion and PostgreSQL index are implemented. Azure resources, optional Azure AI Search index, production ACL synchronization, monitoring, and identity roles still require provisioning and review. See [deployment guide](deployment-guide.md).
