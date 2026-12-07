SELECT s.id,s.relationship_snapshot,s.version
   FROM (
  SELECT r.id,v.snap AS relationship_snapshot,r.xmin::text AS version FROM resources r CROSS JOIN LATERAL (SELECT r.relationship_snapshot - '{Embedding,MapEmbedding,MapEmbeddingModel}'::text[] AS snap OFFSET 0) v 
  WHERE r.relationship_snapshot IS NOT NULL AND r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=r.subject_id)
  AND (x.provider IS NULL OR x.provider=r.provider) AND (x.scope IS NULL OR x.scope=r.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(r.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,r.id,r.external_id,r.metadata->>'sourceFileId')) 
    AND r.revision IS NOT DISTINCT FROM v.snap->>'Revision'
    AND r.title=v.snap->>'Title'
    AND r.scope=v.snap->>'Scope'
    AND r.source_url IS NOT DISTINCT FROM v.snap->>'Url'
    AND r.source_updated_at IS NOT DISTINCT FROM (v.snap->>'ModifiedAt')::timestamptz
  ORDER BY (v.snap->>'RetrievedAt')::timestamptz DESC,r.id LIMIT 5000) s

ORDER BY s.id
