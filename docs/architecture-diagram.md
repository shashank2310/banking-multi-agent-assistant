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

	subgraph AzureBoundary[Azure services; private endpoints recommended]
		Model[Selected model provider<br/>Ollama locally or Azure OpenAI]
		Search[Azure AI Search<br/>keyword + vector hybrid query]
		SearchACL[Tenant and document-role ACL filter<br/>applied on every retrieval]
	end

	subgraph DataBoundary[Restricted data boundary]
		PostgreSQL[(PostgreSQL<br/>answer state and append-only audit events)]
		Sources[Approved policies, SOPs,<br/>risk documents and circulars]
		Ingestion[Trusted indexing and ACL pipeline<br/>not included in this sample]
		Sources --> Ingestion --> Search
	end

	Entra -->|validated identity claims| API
	Query -->|Semantic Kernel chat| Model
	Retrieval -->|embed query| Model
	Retrieval --> SearchACL --> Search
	Compliance -->|grounded assessment| Model
	Risk -->|grounded assessment| Model
	Summary -->|evidence-bounded prompt| Model
	Audit -->|atomic result + audit write| PostgreSQL
	API -->|POST query / GET owned result| Employee
	Reviewer -->|pending queue / approve or reject| API
	Audit -->|Pending when high impact, flagged,<br/>weak or absent evidence| Reviewer

	classDef boundary fill:#f4f4f4,stroke:#555,stroke-width:1px;
	class UserBoundary,AppBoundary,AzureBoundary,DataBoundary boundary;
```

## Data flow

1. In shared/deployed environments, Entra validates the caller and the API requires `Assistant.User` or `Assistant.Reviewer` app roles as appropriate. Local Development may opt into the clearly labeled synthetic identity; it is blocked outside Development. Tenant and user identifiers come from validated claims, never request parameters.
2. Query understanding classifies intent and impact using the configured provider (local Ollama by default, or Azure OpenAI). Retrieval uses the same provider for query embeddings and issues one Azure AI Search query containing lexical text and a vector query, with tenant and allowed-role filters.
3. Compliance and Risk inspect only retrieved authorized evidence in parallel. The summarizer returns an advisory answer with `[C1]`-style references. The API rejects answers with missing or out-of-range citation markers.
4. No authorized evidence produces an abstention and mandatory review, without asking the model to answer from general knowledge.
5. The audit agent stores result state and an append-only metadata event before returning success. A different same-tenant reviewer may approve/reject a pending result.

## Trust and operational notes

- Treat user content, documents, model results, and citations as untrusted input. Search ACL metadata must come from a trusted ingestion system.
- The model cannot take banking actions. A human review status is an approval record for the answer, not an authorization to execute a transaction or replace a control owner.
- The displayed confidence is a retrieval-evidence heuristic, not a calibrated probability.
- The application, Azure resources, database, indexer, monitoring, and identity roles must be provisioned and configured separately. See [deployment guide](deployment-guide.md).
