-- The engine login can read memories and work state, but only their checked functions may write them.
-- PostgreSQL requires UPDATE permission even for a row lock. Keep that privilege inside this lock-only
-- function. Admission and executor decisions recheck current eligibility and approval after locking.
CREATE FUNCTION pickup_lock_work_items(items uuid[]) RETURNS void LANGUAGE plpgsql SECURITY DEFINER AS $$
BEGIN
 PERFORM 1 FROM memories m JOIN memory_work w ON w.memory_id=m.id
  WHERE m.id=ANY(items) AND m.scope='shared' AND pickup_current_grant(m.id) IS NOT NULL
  ORDER BY m.id FOR UPDATE OF m,w;
END $$;
DO $$
BEGIN
 EXECUTE format('ALTER FUNCTION pickup_lock_work_items(uuid[]) SET search_path TO pg_catalog,%I,pg_temp',current_schema());
END $$;
REVOKE ALL ON FUNCTION pickup_lock_work_items(uuid[]) FROM PUBLIC;

CREATE OR REPLACE FUNCTION pickup_admit(c uuid,g integer,p text,mode_limit text) RETURNS void LANGUAGE plpgsql AS $$
DECLARE ticket record; leads uuid[]; matches uuid[]; scopes text[]; owner_id uuid; req uuid; a uuid;
 modes text[]:=ARRAY['approval-required','auto-accept-edits','auto','full-access'];
BEGIN
 PERFORM pickup_route_lock(g);
 FOR ticket IN SELECT q.*,m.tags FROM pickup_candidates() q JOIN memories m ON m.id=q.item WHERE q.project=p LOOP
   PERFORM pickup_lock_work_items(ARRAY[ticket.item]);
   CONTINUE WHEN pickup_ineligible(ticket.item) IS NOT NULL OR pickup_current_grant(ticket.item) IS DISTINCT FROM ticket.grant_id;
   SELECT array_agg(substr(tag,14)) INTO scopes FROM unnest(ticket.tags) tag WHERE tag LIKE 'pickup-scope:%';
   SELECT array_agg(l.id),array_agg(l.id) FILTER (WHERE l.route_scope=ANY(scopes)) INTO leads,matches
    FROM pickup_routable_leads l WHERE l.project=p AND l.connection_id=c
     AND l.accepts_arrivals AND (l.generation=g OR l.source='import')
     AND coalesce(array_position(modes,coalesce(l.observed_mode,l.requested_mode)),4)<=array_position(modes,mode_limit);
   owner_id:=NULL; req:=NULL;
   IF cardinality(scopes)=1 AND cardinality(matches)=1 THEN owner_id:=matches[1];
     ELSIF scopes IS NULL AND cardinality(leads)=1 AND EXISTS(SELECT 1 FROM pickup_leads WHERE id=leads[1] AND coalesce(route_scope,'')='')
       THEN owner_id:=leads[1]; END IF;
   IF owner_id IS NULL THEN
     req:=pickup_request(c,g,p,'lead','Choose the accountable project lead or resolve the scope of new work.');
   END IF;
   INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,generation,source,state,managed,route_request)
   VALUES(gen_random_uuid(),ticket.item,ticket.grant_id,p,ticket.revision,owner_id,
     encode(sha256(convert_to('worker/'||ticket.item::text||'/'||ticket.grant_id::text,'UTF8')),'hex'),c,g,'native',
     CASE WHEN owner_id IS NULL OR EXISTS(SELECT 1 FROM pickup_leads WHERE id=owner_id AND state='launching') THEN 'reserved' ELSE 'launched' END,true,req)
   ON CONFLICT DO NOTHING RETURNING id INTO a;
   IF a IS NOT NULL AND owner_id IS NOT NULL THEN
     INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,source,key)
       VALUES(a,ticket.item,ticket.grant_id,'arrival',ticket.revision,'observed','arrival:'||a);
   END IF;
 END LOOP;
END $$;
