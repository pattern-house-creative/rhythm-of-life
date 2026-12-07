SELECT s.id,CASE WHEN moved.id IS NULL THEN s.relationship_snapshot END,s.version,CASE WHEN starts_with(s.external_id,'relationship-engine:["memory","') THEN (SELECT memory_replaced_by(m.id) FROM memories m
    WHERE m.id=CASE WHEN starts_with(s.external_id,'relationship-engine:["memory","') AND substr(s.external_id,32) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(s.external_id,32,36)::uuid END AND m.valid_until<=now() AND m.status<>'deprecated') END,CASE WHEN starts_with(s.external_id,'relationship-engine:["memory","') THEN (SELECT memory_work_json(w.work_type,w.state,w.priority)::text
    FROM memory_work w WHERE w.memory_id=CASE WHEN starts_with(s.external_id,'relationship-engine:["memory","') AND substr(s.external_id,32) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(s.external_id,32,36)::uuid END) END
  ,moved.id AS moved_id,moved.subject_id,left(moved.content,2048),CASE WHEN moved.id IS NOT NULL THEN (s.relationship_snapshot->>'RetrievedAt')::timestamptz END FROM (
  SELECT r.id,v.snap AS relationship_snapshot,r.xmin::text AS version,r.external_id,r.provider,r.subject_id FROM resources r CROSS JOIN LATERAL (SELECT r.relationship_snapshot - '{Embedding,MapEmbedding,MapEmbeddingModel}'::text[] AS snap OFFSET 0) v CROSS JOIN LATERAL (SELECT CASE WHEN (SELECT value FROM install_settings WHERE key='memory.scopes')='off' THEN NULL ELSE v.snap->'Key' END AS key,
  CASE WHEN (SELECT value FROM install_settings WHERE key='memory.scopes')='off' THEN NULL ELSE (v.snap->>'RetrievedAt')::timestamptz END AS seen OFFSET 0) kj
CROSS JOIN LATERAL (SELECT kj.key->>'Account' AS account,kj.key->>'ExternalId' AS source,kj.seen) k
  WHERE r.relationship_snapshot IS NOT NULL AND CASE WHEN (SELECT value FROM install_settings WHERE key='memory.scopes')='off' THEN r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=r.subject_id)
  AND (x.provider IS NULL OR x.provider=r.provider) AND (x.scope IS NULL OR x.scope=r.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(r.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,r.id,r.external_id,r.metadata->>'sourceFileId')) AND (r.provider<>'memory' OR CASE WHEN starts_with(r.external_id,'relationship-engine:["memory","') THEN EXISTS(SELECT 1 FROM resources d JOIN memories m ON m.id=d.id AND m.subject_id=d.subject_id
    WHERE d.id=CASE WHEN starts_with(r.external_id,'relationship-engine:["memory","') AND substr(r.external_id,32) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(r.external_id,32,36)::uuid END AND d.provider='memory' AND d.relationship_snapshot IS NULL AND d.external_id=d.id::text
      AND (d.subject_id<>r.subject_id OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(nullif(v.snap->'Groups','null'::jsonb),'[]')) g
        WHERE starts_with(g->>'Id','memory:project:') AND NOT EXISTS(SELECT 1 FROM memory_projects p
          WHERE p.id::text=substr(g->>'Id',16) AND p.subject_id=d.subject_id AND NOT p.held)))
      AND d.status='current' AND (d.authorized_until IS NULL OR d.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=d.subject_id)
  AND (x.provider IS NULL OR x.provider=d.provider) AND (x.scope IS NULL OR x.scope=d.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(d.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,d.id,d.external_id,d.metadata->>'sourceFileId')) AND m.hold IS NULL AND m.status<>'deprecated'
      AND (m.valid_until IS NULL OR m.valid_until>now() OR memory_replaced_by(m.id) IS NOT NULL))
  WHEN starts_with(r.external_id,'relationship-engine:["project","') THEN EXISTS(SELECT 1 FROM memory_projects p
    WHERE p.id=CASE WHEN starts_with(r.external_id,'relationship-engine:["project","') AND substr(r.external_id,33) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(r.external_id,33,36)::uuid END AND p.subject_id=r.subject_id AND (EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=p.subject_id)
  AND (x.provider IS NULL OR x.provider='memory') AND (x.scope IS NULL OR x.scope=CASE WHEN p.subject_id='household' THEN 'shared' ELSE 'private' END)) AND NOT p.held))
  ELSE false END)
ELSE NOT EXISTS(SELECT 1 FROM resources n WHERE n.relationship_snapshot IS NOT NULL AND n.id<>r.id
    AND n.provider=r.provider AND n.relationship_snapshot->'Key'->>'ExternalId'=k.source
    AND n.relationship_snapshot->'Key'->>'Account' IS NOT DISTINCT FROM k.account
    AND ((n.relationship_snapshot->>'RetrievedAt')::timestamptz>k.seen OR (n.relationship_snapshot->>'RetrievedAt')::timestamptz=k.seen AND n.id<r.id))
  AND CASE WHEN r.provider=@catalog AND starts_with(k.account,'data:')
    THEN r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now()) AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=r.subject_id)
  AND (x.provider IS NULL OR x.provider=substr(k.account,6)) AND (x.scope IS NULL OR x.scope=r.scope))
  WHEN r.provider=@catalog THEN r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now()) AND starts_with(k.source,r.subject_id||':')
    AND EXISTS(SELECT 1 FROM (SELECT * FROM resources d WHERE d.subject_id=r.subject_id AND d.provider=k.account
      AND d.external_id=substr(k.source,length(r.subject_id)+2) AND d.relationship_snapshot IS NULL OFFSET 0) d WHERE d.status='current' AND (d.authorized_until IS NULL OR d.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=d.subject_id)
  AND (x.provider IS NULL OR x.provider=d.provider) AND (x.scope IS NULL OR x.scope=d.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(d.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,d.id,d.external_id,d.metadata->>'sourceFileId')))
  WHEN r.provider='memory' THEN r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now()) AND CASE WHEN starts_with(r.external_id,'relationship-engine:["memory","') THEN EXISTS(SELECT 1 FROM resources d JOIN memories m ON m.id=d.id AND m.subject_id=d.subject_id
    WHERE d.id=CASE WHEN starts_with(r.external_id,'relationship-engine:["memory","') AND substr(r.external_id,32) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(r.external_id,32,36)::uuid END AND d.provider='memory' AND d.relationship_snapshot IS NULL AND d.external_id=d.id::text
      AND (d.subject_id<>r.subject_id OR NOT EXISTS(SELECT 1 FROM jsonb_array_elements(coalesce(nullif(v.snap->'Groups','null'::jsonb),'[]')) g
        WHERE starts_with(g->>'Id','memory:project:') AND NOT EXISTS(SELECT 1 FROM memory_projects p
          WHERE p.id::text=substr(g->>'Id',16) AND p.subject_id=d.subject_id AND NOT p.held)))
      AND d.status='current' AND (d.authorized_until IS NULL OR d.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=d.subject_id)
  AND (x.provider IS NULL OR x.provider=d.provider) AND (x.scope IS NULL OR x.scope=d.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(d.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,d.id,d.external_id,d.metadata->>'sourceFileId')) AND m.hold IS NULL AND m.status<>'deprecated'
      AND (m.valid_until IS NULL OR m.valid_until>now() OR memory_replaced_by(m.id) IS NOT NULL))
  WHEN starts_with(r.external_id,'relationship-engine:["project","') THEN EXISTS(SELECT 1 FROM memory_projects p
    WHERE p.id=CASE WHEN starts_with(r.external_id,'relationship-engine:["project","') AND substr(r.external_id,33) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(r.external_id,33,36)::uuid END AND p.subject_id=r.subject_id AND (EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=p.subject_id)
  AND (x.provider IS NULL OR x.provider='memory') AND (x.scope IS NULL OR x.scope=CASE WHEN p.subject_id='household' THEN 'shared' ELSE 'private' END)) AND NOT p.held))
  ELSE false END
  ELSE r.status='current' AND (r.authorized_until IS NULL OR r.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=r.subject_id)
  AND (x.provider IS NULL OR x.provider=r.provider) AND (x.scope IS NULL OR x.scope=r.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(r.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,r.id,r.external_id,r.metadata->>'sourceFileId')) END
END AND (NOT (SELECT value FROM install_settings WHERE key='memory.scopes')='off' OR r.provider<>@catalog OR r.kind<>'document' OR EXISTS(
  SELECT 1 FROM resources d WHERE d.relationship_snapshot IS NULL AND d.subject_id=r.subject_id
    AND d.provider=v.snap->'Key'->>'Account'
    AND d.external_id=substr(v.snap->'Key'->>'ExternalId',length(r.subject_id)+2)
    AND d.status='current' AND (d.authorized_until IS NULL OR d.authorized_until>now())
AND EXISTS(SELECT 1 FROM readable_subjects(@principal) x WHERE (x.subject_id IS NULL OR x.subject_id=d.subject_id)
  AND (x.provider IS NULL OR x.provider=d.provider) AND (x.scope IS NULL OR x.scope=d.scope))
AND ((SELECT value FROM install_settings WHERE key='memory.scopes')='off'
  OR coalesce(d.metadata->>'retrievalMode','') NOT IN ('dated-snapshot','dated-reference-snapshot')
  OR copy_readable(@principal,d.id,d.external_id,d.metadata->>'sourceFileId'))))
    AND r.revision IS NOT DISTINCT FROM v.snap->>'Revision'
    AND r.title=v.snap->>'Title'
    AND r.scope=v.snap->>'Scope'
    AND r.source_url IS NOT DISTINCT FROM v.snap->>'Url'
    AND r.source_updated_at IS NOT DISTINCT FROM (v.snap->>'ModifiedAt')::timestamptz
  ORDER BY (v.snap->>'RetrievedAt')::timestamptz DESC,r.id LIMIT 5000) s
LEFT JOIN memories moved ON s.provider='memory' AND moved.id=CASE WHEN starts_with(s.external_id,'relationship-engine:["memory","') AND substr(s.external_id,32) ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"\]$'
  THEN substr(s.external_id,32,36)::uuid END AND moved.subject_id<>s.subject_id
ORDER BY s.id
