CREATE TABLE IF NOT EXISTS assistant_queries (
	query_id UUID PRIMARY KEY,
	tenant_id TEXT NOT NULL,
	owner_id TEXT NOT NULL,
	result_json JSONB NOT NULL,
	review_status TEXT NOT NULL CHECK (review_status IN ('Pending', 'Approved', 'Rejected', 'NotRequired')),
	created_at TIMESTAMPTZ NOT NULL,
	reviewed_by TEXT,
	reviewed_at TIMESTAMPTZ,
	CHECK (
		(review_status IN ('Approved', 'Rejected') AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL)
		OR
		(review_status NOT IN ('Approved', 'Rejected') AND reviewed_by IS NULL AND reviewed_at IS NULL)
	)
);

CREATE INDEX IF NOT EXISTS ix_assistant_queries_owner
	ON assistant_queries (tenant_id, owner_id, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_assistant_queries_pending
	ON assistant_queries (tenant_id, created_at DESC)
	WHERE review_status = 'Pending';

CREATE TABLE IF NOT EXISTS audit_events (
	event_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	query_id UUID NOT NULL REFERENCES assistant_queries(query_id),
	tenant_id TEXT NOT NULL,
	actor_id TEXT NOT NULL,
	event_type TEXT NOT NULL,
	payload JSONB NOT NULL,
	occurred_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_audit_events_query
	ON audit_events (tenant_id, query_id, occurred_at);

CREATE TABLE IF NOT EXISTS knowledge_documents (
	document_id UUID PRIMARY KEY,
	tenant_id TEXT NOT NULL,
	title TEXT NOT NULL,
	source_uri TEXT NOT NULL,
	checksum TEXT NOT NULL,
	source_content TEXT NOT NULL,
	chunk_count INTEGER NOT NULL DEFAULT 0,
	uploaded_by TEXT NOT NULL,
	updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ix_knowledge_documents_tenant_source
	ON knowledge_documents (tenant_id, source_uri);
ALTER TABLE knowledge_documents ADD COLUMN IF NOT EXISTS source_xml TEXT;
ALTER TABLE knowledge_documents ADD COLUMN IF NOT EXISTS embedding_profile TEXT;

CREATE TABLE IF NOT EXISTS knowledge_chunks (
	chunk_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	document_id UUID NOT NULL REFERENCES knowledge_documents(document_id) ON DELETE CASCADE,
	tenant_id TEXT NOT NULL,
	allowed_roles TEXT[] NOT NULL,
	title TEXT NOT NULL,
	source_uri TEXT NOT NULL,
	section TEXT NOT NULL,
	content TEXT NOT NULL,
	embedding REAL[] NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_tenant ON knowledge_chunks (tenant_id);
CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_roles ON knowledge_chunks USING GIN (allowed_roles);
CREATE INDEX IF NOT EXISTS ix_knowledge_chunks_content ON knowledge_chunks USING GIN (to_tsvector('english', content));

CREATE TABLE IF NOT EXISTS document_audit_events (
	event_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	tenant_id TEXT NOT NULL,
	actor_id TEXT NOT NULL,
	event_type TEXT NOT NULL,
	payload JSONB NOT NULL,
	occurred_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_document_audit_events_tenant ON document_audit_events (tenant_id, occurred_at DESC);

CREATE OR REPLACE FUNCTION prevent_audit_event_mutation()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
	RAISE EXCEPTION 'audit_events is append-only';
END;
$$;

DROP TRIGGER IF EXISTS audit_events_immutable ON audit_events;
CREATE TRIGGER audit_events_immutable
	BEFORE UPDATE OR DELETE ON audit_events
	FOR EACH ROW EXECUTE FUNCTION prevent_audit_event_mutation();

-- Run migrations with a deployment identity. Give the API identity only the required
-- SELECT/INSERT/UPDATE grants on assistant_queries and INSERT on audit_events.
