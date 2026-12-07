-- Backfill kb_number from canonical KB-<N> document_id values.
-- Idempotent: only updates rows where kb_number IS NULL and document_id matches ^KB-[0-9]+$.
BEGIN;

UPDATE rag_documents
SET kb_number = substring(document_id FROM '^KB-([0-9]+)$')::integer
WHERE kb_number IS NULL
  AND document_id ~* '^KB-[0-9]+$';

COMMIT;

ANALYZE rag_documents;
