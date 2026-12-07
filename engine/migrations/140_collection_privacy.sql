-- A collection keeps its ID across a move. The member constraint is deferred only
-- inside confirmation, so the ordinary per-memory move can find its original
-- project in the destination without creating a second registry entry.
ALTER TABLE memories ALTER CONSTRAINT memories_project_id_subject_id_fkey DEFERRABLE INITIALLY IMMEDIATE;
ALTER TABLE memory_projects ADD COLUMN private_description text, ADD COLUMN private_aliases text[];

-- Sharing an individual private item must not publish its collection slug by
-- creating (or revealing) a namesake in Household. An already listed Household
-- collection may still receive it. All other per-item move rules follow 048.
CREATE OR REPLACE FUNCTION share_memory(p_principal uuid,p_memory uuid,p_to text,p_expected integer,p_channel text,p_client text DEFAULT NULL)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; channel text; target text; landing text; own boolean; stranger boolean:=false; m memories; n memories;
 was memory_projects;
 known memory_projects; project jsonb; v_project uuid; v_left boolean:=false; changed text[]; dropped integer; detail jsonb; result jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Writing memories is not available to this login' USING ERRCODE='42501';
 END IF;
 scoped:=lock_memory_scopes();
 channel:=memory_channel(p_principal,p_channel,p_client);
 target:=coalesce(memory_scope_named(p_to),'shared');
 IF NOT scoped THEN
   RAISE EXCEPTION 'Sharing waits until per-person scopes are on: with them off every memory is the household''s already, visible to everyone in it'
     USING ERRCODE='22023',HINT='scopes_off';
 END IF;
 -- The author lock first, as for every change; the expected revision only after the answer for a memory already where
 -- it is asked to go, so a retry of a share that landed answers unchanged, not a conflict.
 m:=memory_for_change(p_principal,p_memory,NULL,scoped);
 IF m.scope=target THEN
   RETURN memory_reply(m,scoped)||jsonb_build_object('unchanged',true);
 END IF;
 IF p_expected IS NOT NULL AND p_expected<>m.revision THEN
   RAISE EXCEPTION 'The memory changed since revision %: it is at revision % now; read it again and retry',p_expected,m.revision
     USING ERRCODE='40001';
 END IF;
 -- A capsule slot is a person's step (039, D-172): through an AI client's channel a memory in a slot is not moved, since
 -- the move would take it out of its slot.
 IF channel='mcp' AND m.capsule IS NOT NULL THEN
   RAISE EXCEPTION 'This memory fills a capsule slot, which a person changes from the app or the terminal, never an AI client: a person takes it out of its slot first'
     USING ERRCODE='42501';
 END IF;
 IF target='shared' THEN
   IF m.hold IS NOT NULL THEN
     RAISE EXCEPTION 'This memory is held for review: it is shared into Family only once a person has released it'
       USING ERRCODE='22023',HINT='held';
   END IF;
   IF NOT reads_subject(p_principal,'household') THEN
     RAISE EXCEPTION 'Only a member of Family shares a memory into it' USING ERRCODE='42501';
   END IF;
   landing:='household';
 ELSE
   IF m.author_id IS NULL THEN
     RAISE EXCEPTION 'No person wrote this memory, so there is no private scope to take it back to: it stays in Family'
       USING ERRCODE='22023',HINT='no_author';
   END IF;
   IF NOT EXISTS(SELECT 1 FROM subjects s WHERE s.id=m.author_id AND s.kind='person' AND s.status='current') THEN
     RAISE EXCEPTION 'Its author is no longer a current person here, so no one would read it in a private scope: it stays in Family'
       USING ERRCODE='22023',HINT='no_author';
   END IF;
   -- Two people's private records never link (memory.md section 5): the link stays, and so does the memory.
   IF EXISTS(SELECT 1 FROM made_links l JOIN resources r ON r.id=CASE WHEN l.source_id=m.id THEN l.target_id ELSE l.source_id END
       JOIN subjects s ON s.id=r.subject_id AND s.kind='person'
       WHERE (l.source_id=m.id OR l.target_id=m.id) AND r.subject_id<>m.author_id) THEN
     RAISE EXCEPTION 'This memory is linked to a record in another person''s private scope, and two people''s private records never link: it stays in Family'
       USING ERRCODE='22023';
   END IF;
   landing:=m.author_id;
   stranger:=(SELECT q.person_id FROM principals q WHERE q.id=p_principal) IS DISTINCT FROM landing;
 END IF;
 -- A person's own channel for the scope it lands in, which someone else taking a memory back into its author's is not.
 own:=memory_own_channel(p_principal,channel) AND NOT stranger;
 -- Its project by slug in the landing scope, under that registry's lock, decided before anything is written.
 IF m.project_id IS NOT NULL THEN
   SELECT p.* INTO was FROM memory_projects p WHERE p.id=m.project_id;
   PERFORM memory_project_lock(landing);
   SELECT p.* INTO known FROM memory_projects p WHERE p.subject_id=landing
     AND (p.slug=was.slug OR EXISTS(SELECT 1 FROM memory_project_aliases a WHERE a.project_id=p.id AND a.alias=was.slug))
     ORDER BY p.slug=was.slug DESC LIMIT 1;
   v_left:=CASE WHEN target='shared' AND was.subject_id<>'household' AND (known.id IS NULL OR known.held) THEN true
     WHEN stranger THEN known.id IS NULL OR known.held
     WHEN known.id IS NOT NULL THEN known.held AND m.hold IS NULL AND NOT own
     ELSE m.hold IS NULL AND NOT own AND memory_screen(replace(was.slug,'-',' '))->>'reason' IS NOT NULL END;
 END IF;
 PERFORM memory_retire_moved(m);
 -- Out of its project and its capsule slot first (025's key keeps a memory in a project of its own scope), then moved:
 -- its resources row's subject and scope, which the memory follows (025's cascade).
 UPDATE memories SET project_id=NULL,capsule=NULL,capsule_slot=NULL WHERE id=m.id
   AND (project_id IS NOT NULL OR capsule IS NOT NULL);
 UPDATE resources SET subject_id=landing,scope=target WHERE id=m.id AND provider='memory' AND relationship_snapshot IS NULL;
 IF m.project_id IS NOT NULL AND NOT v_left THEN
   project:=memory_project(p_principal,CASE WHEN landing='household' THEN m.author_id ELSE landing END,landing,was.slug,channel,p_client);
   v_project:=(project->>'id')::uuid;
 END IF;
 UPDATE memories SET project_id=v_project,revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=m.id RETURNING * INTO n;
 DELETE FROM resources WHERE provider='memory' AND relationship_snapshot IS NOT NULL AND id<>m.id
   AND external_id=memory_star_external(m.id);
 GET DIAGNOSTICS dropped=ROW_COUNT;
 changed:=ARRAY['scope']||CASE WHEN m.project_id IS NOT NULL THEN ARRAY['project'] ELSE '{}'::text[] END
   ||CASE WHEN m.capsule IS NOT NULL THEN ARRAY['capsule'] ELSE '{}'::text[] END;
 detail:=jsonb_build_object('from',m.subject_id,'to',n.subject_id,'fields',to_jsonb(changed),'project_left',v_left,'stars',dropped);
 IF target='shared' THEN
   INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
   VALUES(n.id,n.subject_id,n.revision,'shared',p_principal,channel,p_client,detail);
 ELSE
   INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
   VALUES(n.id,n.subject_id,n.revision,'unshared',p_principal,channel,p_client,detail);
 END IF;
 result:=memory_reply(n,scoped)||jsonb_build_object('changed',to_jsonb(changed),'projectLeft',v_left);
 IF NOT reads_subject(p_principal,n.subject_id) THEN
   result:=result||jsonb_build_object('project',NULL,'projectLeft',false);
 ELSIF coalesce((project->>'created')::boolean,false) THEN
   result:=result||jsonb_build_object('project',jsonb_build_object('id',project->'id','slug',project->'slug','created',true));
 END IF;
 RETURN result;
END $$;

-- The archive imports the owner's retained settings only when importing both their
-- Private and Household scopes and only for a newly inserted project.
CREATE OR REPLACE FUNCTION import_memory_project(p_person text,p_private boolean,p_family boolean,p_origin jsonb,p_project jsonb)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE scoped boolean; v_id uuid; v_subject text; v_author text; v_slug text; why text; known memory_projects;
 aliases text[]; kept text[]; saved_description text; saved_aliases text[];
BEGIN
 scoped:=lock_memory_scopes();
 BEGIN
   IF jsonb_typeof(p_project) IS DISTINCT FROM 'object' OR jsonb_typeof(p_project->'subject') IS DISTINCT FROM 'string'
     OR (p_project ? 'showInProjects' AND jsonb_typeof(p_project->'showInProjects')<>'boolean')
     OR jsonb_typeof(p_project->'slug') IS DISTINCT FROM 'string'
     OR jsonb_typeof(coalesce(p_project->'author','null'::jsonb)) NOT IN ('string','null') THEN
     RETURN jsonb_build_object('outcome','refused','reason','invalid');
   END IF;
   v_id:=(p_project->>'id')::uuid; v_subject:=p_project->>'subject'; v_author:=p_project->>'author'; v_slug:=p_project->>'slug';
   IF v_id IS NULL OR p_project->>'scope' IS DISTINCT FROM (CASE WHEN v_subject='household' THEN 'shared' ELSE 'private' END) THEN
     RETURN jsonb_build_object('outcome','refused','reason','invalid');
   END IF;
   why:=memory_import_refusal(p_person,p_private,p_family,v_subject,v_author,scoped);
   IF why='not_named' THEN RETURN jsonb_build_object('outcome','not_named'); END IF;
   -- Forbidden by the author lock alone (the reader reads this scope): only adding the project is refused, below.
   IF why IS NOT NULL AND NOT (why='forbidden' AND memory_import_reads(p_person,v_subject,scoped)) THEN
     RETURN jsonb_build_object('outcome','refused','reason',why);
   END IF;
   SELECT * INTO known FROM memory_projects p WHERE p.id=v_id;
   IF FOUND THEN
     RETURN CASE WHEN known.subject_id=v_subject THEN jsonb_build_object('outcome','present','id',known.id)
       ELSE jsonb_build_object('outcome','refused','reason','id_taken') END;
   END IF;
   IF EXISTS(SELECT 1 FROM memory_events e WHERE e.project_id=v_id AND e.memory_id IS NULL AND e.event='deleted') THEN
     RETURN jsonb_build_object('outcome','deleted_here');
   END IF;
   IF memory_imported(p_origin,'project',v_id) THEN RETURN jsonb_build_object('outcome','imported_before'); END IF;
   PERFORM memory_project_lock(v_subject);
   SELECT p.* INTO known FROM memory_projects p WHERE p.subject_id=v_subject
     AND (p.slug=v_slug OR EXISTS(SELECT 1 FROM memory_project_aliases a WHERE a.project_id=p.id AND a.alias=v_slug))
     ORDER BY p.slug=v_slug DESC LIMIT 1;
   IF FOUND THEN RETURN jsonb_build_object('outcome','joined','id',known.id); END IF;
   IF why IS NOT NULL THEN RETURN jsonb_build_object('outcome','refused','reason',why); END IF;
   aliases:=memory_project_aliases_checked(memory_strings(coalesce(p_project->'aliases','[]'::jsonb)),v_slug);
   kept:=ARRAY(SELECT a FROM unnest(aliases) a WHERE memory_project_free(v_subject,a,v_id) ORDER BY a);
   IF p_private AND p_family AND scoped AND v_subject='household' AND p_person=v_author AND p_project ? 'privateSettings' THEN
     saved_description:=memory_project_description(p_project#>>'{privateSettings,description}');
     saved_aliases:=memory_project_aliases_checked(memory_strings(p_project#>'{privateSettings,aliases}'),v_slug);
   END IF;
   INSERT INTO memory_projects(id,subject_id,slug,name,description,status,author_id,created_by,revision,created_at,updated_at,held,held_for,show_in_projects,
     private_description,private_aliases)
   VALUES(v_id,v_subject,v_slug,memory_project_name(p_project->>'name'),memory_project_description(p_project->>'description'),
     p_project->>'status',v_author,NULL,(p_project->>'revision')::integer,(p_project->>'createdAt')::timestamptz,
     (p_project->>'updatedAt')::timestamptz,coalesce((p_project->>'held')::boolean,false),
     CASE WHEN coalesce((p_project->>'held')::boolean,false) THEN (p_project->>'heldFor')::uuid END,coalesce((p_project->>'showInProjects')::boolean,false),
     saved_description,saved_aliases);
   INSERT INTO memory_project_aliases(project_id,subject_id,alias) SELECT v_id,v_subject,a FROM unnest(kept) a;
   INSERT INTO memory_events(project_id,subject_id,revision,event,principal_id,channel,client,detail)
   VALUES(v_id,v_subject,(p_project->>'revision')::integer,'imported',NULL,'cli','rhythm import',
     jsonb_build_object('origin',p_origin->>'origin','export',p_origin->>'export','slug',v_slug,
       'aliases_left_out',cardinality(aliases)-cardinality(kept)));
   PERFORM memory_import_origin(p_origin,'project',v_id,v_subject);
   RETURN jsonb_build_object('outcome','added','id',v_id,'aliasesLeftOut',cardinality(aliases)-cardinality(kept));
 EXCEPTION WHEN data_exception OR integrity_constraint_violation OR program_limit_exceeded THEN
   RETURN jsonb_build_object('outcome','refused','reason','invalid');
 END;
END $$;

-- Recheck cached write replies against the current scopes before returning them.
CREATE OR REPLACE FUNCTION memory_replay(p_principal uuid,p_key text,p_operation text,p_hash text) RETURNS jsonb LANGUAGE plpgsql AS $$
DECLARE seen memory_requests;
BEGIN
 IF p_key IS NULL THEN RETURN NULL; END IF;
 IF p_key !~ '^[A-Za-z0-9._:-]{8,200}$' THEN
   RAISE EXCEPTION 'An idempotency key is 8 to 200 letters, digits or ._:-' USING ERRCODE='22023';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended('memory-request:'||p_principal::text||':'||p_key,0));
 SELECT * INTO seen FROM memory_requests WHERE principal_id=p_principal AND idempotency_key=p_key;
 IF NOT FOUND THEN RETURN NULL; END IF;
 IF seen.operation<>p_operation OR seen.payload_hash<>p_hash THEN
   RAISE EXCEPTION 'This idempotency key was used with a different request' USING ERRCODE='23505';
 END IF;
 -- Capture logins read no subjects. They may replay their own capture receipt
 -- only while the item is still in their current write destination (067).
 IF principal_has_role(p_principal,ARRAY['capture']) THEN
   IF NOT EXISTS(SELECT 1 FROM memories m JOIN principals p ON p.id=p_principal
     WHERE m.id=seen.memory_id AND m.subject_id=CASE WHEN scopes_on() AND p.person_id IS NOT NULL THEN p.person_id ELSE 'household' END) THEN
     RAISE EXCEPTION 'This capture is outside the connection''s current scope' USING ERRCODE='42501';
   END IF;
 ELSIF EXISTS(SELECT 1 FROM memories m WHERE m.id=seen.memory_id AND NOT reads_subject(p_principal,m.subject_id))
   OR EXISTS(SELECT 1 FROM memory_projects p WHERE p.id::text=seen.result#>>'{project,id}'
     AND (p.held OR NOT reads_subject(p_principal,p.subject_id))) THEN
   RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002';
 END IF;
 RETURN seen.result||jsonb_build_object('replayed',true);
END $$;

-- Captures and assignments from a selected collection carry its ID. The scope
-- lock lasts through the enclosing writer, including work creation and retries.
CREATE FUNCTION collection_destination_input(p_principal uuid,p_memory jsonb,p_id uuid,p_item uuid DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE known memory_projects; wanted_scope text:=p_memory->>'scope';
BEGIN
 IF p_id IS NULL THEN RETURN p_memory; END IF;
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Choosing a collection requires a signed-in writer' USING ERRCODE='42501';
 END IF;
 PERFORM lock_memory_scopes();
 IF p_item IS NOT NULL THEN
   SELECT m.scope INTO wanted_scope FROM memories m WHERE m.id=p_item AND reads_subject(p_principal,m.subject_id);
   IF NOT FOUND THEN RAISE EXCEPTION 'Unknown memory' USING ERRCODE='P0002'; END IF;
 END IF;
 SELECT * INTO known FROM memory_projects WHERE id=p_id AND NOT held AND status='active' FOR KEY SHARE;
 IF NOT FOUND OR NOT reads_subject(p_principal,known.subject_id) OR known.slug IS DISTINCT FROM p_memory->>'project'
   OR (CASE WHEN known.subject_id='household' THEN 'shared' ELSE 'private' END) IS DISTINCT FROM wanted_scope THEN
   RAISE EXCEPTION 'The collection changed. Choose a current collection again.' USING ERRCODE='40001';
 END IF;
 RETURN p_memory;
END $$;

CREATE FUNCTION collection_privacy(p_principal uuid,p_project uuid,p_to text,p_basis text,p_selected uuid[],
 p_channel text,p_client text DEFAULT NULL) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE p memory_projects; person text; dest text; channel text; a text[]; landing_aliases text[];
 members jsonb; has_unavailable boolean; needs_resolution boolean; row_item jsonb; blockers text[]:='{}'; selected uuid[]; required_claims uuid[];
 digest text; item_memory memories; result jsonb;
BEGIN
 IF NOT principal_has_role(p_principal,ARRAY['harness','app']) THEN
   RAISE EXCEPTION 'Collection privacy requires a signed-in adult' USING ERRCODE='42501';
 END IF;
 channel:=memory_channel(p_principal,p_channel,p_client);
 IF p_to IS NULL OR p_to NOT IN ('private','shared') OR (p_basis IS NULL)<>(p_selected IS NULL) THEN
   RAISE EXCEPTION 'Preview a destination, then confirm its selection' USING ERRCODE='22023';
 END IF;
 IF p_basis IS NOT NULL THEN
   -- Ordinary memory, alias, link and ownership writers take this row FOR SHARE.
   -- Excluding them at confirmation also covers a new alias match (a phantom).
   PERFORM 1 FROM install_settings WHERE key='memory.scopes' FOR UPDATE;
 END IF;
 IF NOT lock_memory_scopes() THEN
   RAISE EXCEPTION 'Personal workspaces are off' USING ERRCODE='22023',HINT='scopes_off';
 END IF;
 SELECT q.person_id INTO person FROM principals q JOIN subjects s ON s.id=q.person_id AND s.status='current'
   JOIN memberships h ON h.person_id=q.person_id WHERE q.id=p_principal FOR SHARE OF q,s,h;
 IF person IS NULL OR NOT reads_subject(p_principal,'household') OR NOT reads_subject(p_principal,person) THEN
   RAISE EXCEPTION 'Collection privacy requires a signed-in adult' USING ERRCODE='42501';
 END IF;
 p:=memory_project_for_change(p_principal,p_project,NULL,true);
 IF p.held THEN RAISE EXCEPTION 'Unknown project' USING ERRCODE='P0002'; END IF;
 IF p.author_id IS DISTINCT FROM person AND (p.author_id IS NOT NULL OR NOT EXISTS(
   SELECT 1 FROM memberships WHERE person_id=person AND role='admin')) THEN
   RAISE EXCEPTION 'Only the collection owner can change its visibility; a household admin can move an ownerless collection'
     USING ERRCODE='42501';
 END IF;
 dest:=CASE WHEN p_to='private' THEN person ELSE 'household' END;
 IF p.subject_id=dest THEN RAISE EXCEPTION 'Visibility changed; open the collection again' USING ERRCODE='40001'; END IF;
 a:=ARRAY(SELECT alias FROM memory_project_aliases WHERE project_id=p.id ORDER BY alias);
 -- Household gets the name and slug. Private descriptions and aliases stay with
 -- the owner until the collection comes back. New household settings are retained.
 landing_aliases:=CASE WHEN p_to='shared' THEN '{}'::text[] ELSE
   ARRAY(SELECT DISTINCT n FROM unnest(a||coalesce(p.private_aliases,'{}')) n ORDER BY n) END;
 IF p_to='private' AND nullif(p.private_description,'') IS NOT NULL AND nullif(p.description,'') IS NOT NULL
    AND p.description<>p.private_description THEN
   blockers:=array_append(blockers,'The Household description and the saved Private description differ. Clear the Household description before restoring the Private one.');
 END IF;
 IF cardinality(landing_aliases)>16 OR EXISTS(SELECT 1 FROM unnest(ARRAY[p.slug]||landing_aliases) n
     WHERE NOT memory_project_free(dest,n,p.id)) THEN
   blockers:=array_append(blockers,'Resolve the collection name or alias conflict in the destination.');
 END IF;
 IF p_to='private' AND EXISTS(SELECT 1 FROM memories x WHERE x.subject_id=dest AND x.tags && landing_aliases) THEN
   blockers:=array_append(blockers,'A destination item already uses a collection alias. Resolve its tags or the alias first.');
 END IF;
 IF dispatch_connection_of(p.id) IS NOT NULL OR EXISTS(SELECT 1 FROM dispatch_settings WHERE project_rules ? p.id::text)
   OR EXISTS(SELECT 1 FROM work_lanes WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM work_approvals WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM dispatch_leads WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM work_agent_filings WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM work_goal_looks WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM goal_learnings WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM charter_suggestions WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM charter_notices WHERE project_id=p.id)
   OR EXISTS(SELECT 1 FROM grill_verdicts WHERE project_id=p.id) THEN
   blockers:=array_append(blockers,'This collection has shared project administration or dispatch records. Move eligible items into a separate collection.');
 END IF;
 WITH candidates AS (
   SELECT m.*,r.status AS resource_status,r.authorized_until,w.work_type,
     (m.project_id IS NOT DISTINCT FROM p.id) AS direct,
     (m.hold IS NOT NULL OR r.status<>'current' OR r.authorized_until<=now() OR t.memory_id IS NOT NULL) IS TRUE AS unavailable,
     ARRAY(SELECT CASE WHEN q.held THEN 'another collection' ELSE q.name END
       FROM memory_projects q WHERE q.id<>p.id AND q.subject_id=m.subject_id
         AND (q.id=m.project_id OR EXISTS(SELECT 1 FROM memory_project_aliases b
           WHERE b.project_id=q.id AND b.alias=ANY(m.tags))) ORDER BY q.id) AS others
   FROM memories m JOIN resources r ON r.id=m.id LEFT JOIN memory_work w ON w.memory_id=m.id
     LEFT JOIN memory_trash t ON t.memory_id=m.id
   WHERE m.subject_id=p.subject_id AND (m.project_id=p.id OR m.tags && a)
 ), listed AS (
   SELECT c.*,CASE
     WHEN NOT direct THEN 'This item matches an alias. Assign it directly or remove the matching tag.'
       ||CASE WHEN p_to='private' AND cardinality(others)>0 THEN ' Also in '||array_to_string(others,', ')||'.' ELSE '' END
       ||CASE WHEN p_to='private' AND c.author_id IS NOT NULL AND c.author_id<>person THEN ' Another adult wrote this item.' ELSE '' END
     WHEN p_to='private' AND c.author_id IS NOT NULL AND c.author_id<>person THEN 'Another adult wrote this item.'
     WHEN p_to='private' AND cardinality(others)>0 THEN 'Also in '||array_to_string(others,', ')||'. Resolve its other membership.'
     WHEN channel='mcp' AND EXISTS(SELECT 1 FROM memory_contradictions k
       JOIN memories o ON o.id=CASE WHEN k.memory_id=c.id THEN k.conflict_id ELSE k.memory_id END
       WHERE c.id IN (k.memory_id,k.conflict_id) AND k.settled_at IS NULL
         AND (k.proposed_at IS NOT NULL OR memory_duplicate_live(o.id))) THEN 'Review this possible contradiction in the app first.'
     WHEN EXISTS(SELECT 1 FROM work_grills g WHERE g.ticket=c.id)
       THEN 'This work item has a shared grill record. Leave it in its current collection.'
     WHEN c.capsule IS NOT NULL THEN 'Remove this item from its capsule slot first.'
     WHEN EXISTS(SELECT 1 FROM memory_mirrors z WHERE z.memory_id=c.id) THEN 'This item is managed by its source connection.'
     WHEN EXISTS(SELECT 1 FROM memory_work_claims z WHERE z.memory_id=c.id AND z.expires_at>now())
       THEN 'This work item has an active claim.'
     WHEN p_to='private' AND EXISTS(SELECT 1 FROM made_links l JOIN resources other
       ON other.id=CASE WHEN l.source_id=c.id THEN l.target_id ELSE l.source_id END
       JOIN subjects s ON s.id=other.subject_id AND s.kind='person'
       WHERE (l.source_id=c.id OR l.target_id=c.id) AND other.subject_id<>person)
       THEN 'A linked record has incompatible permissions. Resolve the link before moving.'
   END AS issue FROM candidates c
 ), destinations AS (
   SELECT l.*,CASE WHEN p_to='shared' AND direct AND NOT unavailable AND issue IS NULL THEN
     (SELECT 'Sharing would also list this item in '||string_agg(CASE WHEN q.held THEN 'another collection' ELSE q.name END,', ' ORDER BY q.id)
       ||'. Remove its matching tag to include it.' FROM memory_projects q
       WHERE q.subject_id=dest AND q.id<>p.id AND EXISTS(SELECT 1 FROM memory_project_aliases a
         WHERE a.project_id=q.id AND a.alias=ANY(l.tags)))
   END AS destination_issue FROM listed l
 )
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'id',id,'title',coalesce(private_move_title(content),'Untitled memory'),
   'revision',revision,'kind',coalesce(work_type,'memory'),'direct',direct,
   'claim',p_to='private' AND author_id IS NULL,'reason',coalesce(issue,destination_issue)) ORDER BY id) FILTER(WHERE NOT unavailable),'[]'),
   coalesce(bool_or(unavailable AND (direct OR p_to='private')),false),
   coalesce(bool_or(issue IS NOT NULL AND NOT unavailable AND (direct OR p_to='private')),false)
 INTO members,has_unavailable,needs_resolution FROM destinations;
 IF has_unavailable THEN
   blockers:=array_append(blockers,'A member is unavailable. Resolve its hold, trash or source access and preview again.');
 END IF;
 IF needs_resolution THEN
   blockers:=array_append(blockers,'Resolve the listed items and preview again.');
 END IF;
 digest:=encode(sha256(convert_to(jsonb_build_array(p_principal,p.id,p.revision,p.subject_id,dest,a,landing_aliases,
   members,blockers)::text,'UTF8')),'hex');
 result:=jsonb_build_object('id',p.id,'name',p.name,'scope',p_to,'basis',digest,'items',members,'blockers',blockers);
 IF p_basis IS NULL THEN RETURN result; END IF;
 IF p_basis<>digest THEN RAISE EXCEPTION 'The preview changed. Review the collection again.' USING ERRCODE='40001'; END IF;
 IF cardinality(blockers)>0 THEN RAISE EXCEPTION 'Resolve the blockers and preview again' USING ERRCODE='22023'; END IF;
 selected:=ARRAY(SELECT DISTINCT i FROM unnest(p_selected) i ORDER BY i);
 IF cardinality(selected)<>cardinality(p_selected) OR array_position(selected,NULL) IS NOT NULL
   OR EXISTS(SELECT 1 FROM unnest(selected) i WHERE NOT EXISTS(SELECT 1 FROM jsonb_array_elements(members) e
     WHERE e->>'id'=i::text AND e->>'reason' IS NULL)) THEN
   RAISE EXCEPTION 'Select only eligible items from this preview' USING ERRCODE='22023';
 END IF;
 IF p_to='private' THEN
   required_claims:=ARRAY(SELECT (e->>'id')::uuid FROM jsonb_array_elements(members) e WHERE (e->>'claim')::boolean ORDER BY 1);
   IF selected<>required_claims THEN RAISE EXCEPTION 'Explicitly claim each listed ownerless item' USING ERRCODE='22023'; END IF;
 END IF;
 SET CONSTRAINTS memories_project_id_subject_id_fkey DEFERRED;
 DELETE FROM memory_project_aliases WHERE project_id=p.id;
 UPDATE memory_projects SET subject_id=dest,author_id=person,revision=revision+1,updated_at=greatest(now(),updated_at),
   private_description=CASE WHEN p_to='shared' THEN p.description END,
   private_aliases=CASE WHEN p_to='shared' THEN a END,
   description=CASE WHEN p_to='shared' THEN '' WHEN p.description='' THEN coalesce(p.private_description,'') ELSE p.description END
 WHERE id=p.id;
 INSERT INTO memory_project_aliases(project_id,subject_id,alias) SELECT p.id,dest,n FROM unnest(landing_aliases) n;
 FOR row_item IN SELECT e FROM jsonb_array_elements(members) e WHERE (e->>'direct')::boolean LOOP
   SELECT * INTO STRICT item_memory FROM memories WHERE id=(row_item->>'id')::uuid;
   IF p_to='private' THEN
     PERFORM make_memory_private(p_principal,item_memory.id,item_memory.revision,p_channel,p_client);
   ELSIF item_memory.id=ANY(selected) THEN
     PERFORM share_memory(p_principal,item_memory.id,'shared',item_memory.revision,p_channel,p_client);
   ELSE
     PERFORM memory_retire(item_memory);
     UPDATE memories SET project_id=NULL,revision=revision+1,updated_at=greatest(now(),updated_at) WHERE id=item_memory.id;
     INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
     VALUES(item_memory.id,item_memory.subject_id,item_memory.revision+1,'updated',p_principal,channel,p_client,'{"fields":["project"]}');
   END IF;
 END LOOP;
 SET CONSTRAINTS memories_project_id_subject_id_fkey IMMEDIATE;
 -- Project events contain no item IDs or counts. Individual moves have already
 -- recorded history, claim notices and any required audit under each item's scope.
 INSERT INTO memory_events(project_id,subject_id,revision,event,principal_id,channel,client,detail)
 VALUES(p.id,dest,p.revision+1,'updated',p_principal,channel,p_client,'{"fields":["scope"]}');
 DELETE FROM resources WHERE provider='memory' AND relationship_snapshot IS NOT NULL
   AND external_id='relationship-engine:["project","'||p.id::text||'"]';
 RETURN jsonb_build_object('id',p.id,'scope',p_to,'revision',p.revision+1);
END $$;
DO $$ BEGIN
 EXECUTE format('ALTER FUNCTION import_memory_project(text,boolean,boolean,jsonb,jsonb) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION memory_replay(uuid,text,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION share_memory(uuid,uuid,text,integer,text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION collection_destination_input(uuid,jsonb,uuid,uuid) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
 EXECUTE format('ALTER FUNCTION collection_privacy(uuid,uuid,text,text,uuid[],text,text) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION import_memory_project(text,boolean,boolean,jsonb,jsonb),collection_destination_input(uuid,jsonb,uuid,uuid),collection_privacy(uuid,uuid,text,text,uuid[],text,text) FROM PUBLIC;
