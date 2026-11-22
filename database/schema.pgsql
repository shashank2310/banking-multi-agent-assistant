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
