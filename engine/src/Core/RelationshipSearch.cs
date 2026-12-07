namespace Knowledge.Relationships;

public static partial class CatalogReader
{
    // Page the readable snapshot and the install's own records together. The snapshot contributes
    // adapter stars and graph ranking. Authoritative rows contribute even before their first refresh.
    // Only a bounded page of catalog rows crosses the database connection. Nothing is written to the map.
    internal static async Task<List<DiscoveryRecord>> SearchPage(Database db, Guid principal, RelationshipCatalog catalog,
        DiscoveryRecord[] ranked, GraphQuery query, int limit, CancellationToken ct)
    {
        var search = query.Operation == "search";
        var identity = search ? [] : query.Value!.Split(':').Select(Uri.UnescapeDataString).ToArray();
        if (!search && identity.Length != 3) return [];
        var words = search ? query.Value!.Trim() : "";
        var mapped = search ? ranked.Where(r => r.Title.Contains(words, StringComparison.OrdinalIgnoreCase)
            || r.Overview?.Contains(words, StringComparison.OrdinalIgnoreCase) == true).ToArray() : [];
        var originals = ranked.Where(r => r.Key.Provider != CatalogStars.Provider).Select(r => r.Key.ExternalId).ToArray();
        var archives = db.Policies.Providers.Where(p => db.Policies.For(p).Authority == SourceAuthority.AuthorizedArchive).ToArray();
        // The read predicates mirror NativeMemories, NativeProjects and DocumentRows. A source's live
        // index or reference never substitutes for a current adapter star. Measurement providers are
        // represented by their grouped data stars, pages by their parent, and native copies by the memory.
        // A person's dashboard the Household reads only through its Household share (migration 127) is not a star
        // here: the Household finds it among the dashboards, and the map never leads from it to its owner's sources.
        var current = catalog.Replaced ? " OR memory_replaced_by(m.id) IS NOT NULL" : "";
        var by = catalog.Replaced ? "CASE WHEN m.valid_until<=now() THEN memory_replaced_by(m.id) END" : "NULL::uuid";
        var predicate = search
            ? "strpos(lower(title),lower(@words))>0 OR strpos(lower(overview),lower(@words))>0"
            : "provider=@provider AND account=@account AND external=@external";
        await using var c = await db.Source.OpenConnectionAsync(ct);
        await using var cmd = Database.Command(c, null, $"""
            WITH catalog_rows(subject,provider,account,external,kind,scope,title,overview,modified,replaced,wt,ws,wp) AS (
              SELECT m.subject_id,'memory','memory',m.id::text,'memory',m.scope,
                coalesce(nullif(left(btrim(split_part(ltrim(left(m.content,2048),E' \n\t\r'),chr(10),1),E'#>*- \r\t'),80),''),'Untitled memory'),
                ''::text,m.updated_at,{by},w.work_type,w.state,w.priority
              FROM memories m JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.external_id=m.id::text
              LEFT JOIN memory_work w ON @work AND w.memory_id=m.id
              WHERE {Own} AND m.subject_id=ANY(@subjects) AND m.hold IS NULL AND m.status IN ('canonical','draft')
                AND (m.valid_until IS NULL OR m.valid_until>now(){current})
                AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
              UNION ALL
              SELECT p.subject_id,'memory','project',p.id::text,'project',
                CASE WHEN p.subject_id='household' THEN 'shared' ELSE 'private' END,
                left(p.name,1000),left(p.description,1000),NULL,NULL,NULL,NULL,NULL
              FROM memory_projects p WHERE p.subject_id=ANY(@subjects) AND {MemoryStore.ProjectListed()}
              UNION ALL
              SELECT d.subject_id,@catalog,'dashboard',d.id::text,'record',d.scope,v.title,
                coalesce(nullif(v.description,''),v.note),d.updated_at,NULL,NULL,NULL,NULL
              FROM dashboards d CROSS JOIN LATERAL (
                SELECT version,title,description,note FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1
              ) v WHERE dashboard_version_readable(@principal,d.id,v.version,@shown)
                AND NOT dashboard_household_reads(@principal,d.id,v.version)
              UNION ALL
              SELECT r.subject_id,@catalog,r.provider,r.subject_id||':'||r.external_id,'document',r.scope,
                left(r.title,1000),'Saved document',r.source_updated_at,NULL,NULL,NULL,NULL
              FROM resources r WHERE {Own} AND r.subject_id=ANY(@subjects) AND r.provider=ANY(@archives) AND length(r.content)>0
                AND NOT {NativeCopy} AND NOT r.external_id=ANY(@originals) AND NOT coalesce(r.metadata->>'sourceFileId','')=ANY(@originals)
                AND NOT EXISTS(SELECT 1 FROM relationships l JOIN resources p ON p.id=l.source_id
                  WHERE l.target_id=r.id AND l.type='contains' AND p.status='current')
                AND NOT EXISTS(SELECT 1 FROM measurements m JOIN resources d ON d.id=m.resource_id
                  WHERE d.subject_id=r.subject_id AND d.provider=r.provider AND d.relationship_snapshot IS NULL AND {Database.Visible("d")})
            ), candidates AS (
              SELECT *,NULL::bigint AS ord,replaced IS NOT NULL AS historical FROM catalog_rows
              UNION ALL
              SELECT '',provider,account,external,'','',title,overview,NULL,NULL,NULL,NULL,NULL,ord,historical
              FROM unnest(@providers,@accounts,@externals,@titles,@overviews,@historical) WITH ORDINALITY
                AS g(provider,account,external,title,overview,historical,ord)
            ), matches AS (
              SELECT *,CASE WHEN lower(btrim(title))=lower(@words) THEN 0 WHEN starts_with(lower(ltrim(title)),lower(@words)) THEN 1
                WHEN strpos(lower(title),lower(@words))>0 THEN 2 ELSE 3 END AS relevance
              FROM candidates WHERE {predicate}
            ), unique_matches AS (
              SELECT DISTINCT ON (provider,account,external) * FROM matches
              ORDER BY provider,account,external,relevance,ord NULLS LAST
            )
            SELECT subject,provider,account,external,kind,scope,title,overview,modified,replaced,wt,ws,wp,ord
            FROM unique_matches ORDER BY historical,relevance,ord NULLS LAST,provider COLLATE "C",account COLLATE "C",external COLLATE "C"
            OFFSET @offset LIMIT @limit
            """, ("principal", principal), ("subjects", catalog.Subjects), ("catalog", CatalogStars.Provider),
            ("work", catalog.Work), ("originals", originals), ("archives", archives), ("words", words), ("offset", query.Offset), ("limit", limit),
            ("shown", ranked.Select(r => r.Key.GraphId).ToArray()),
            ("providers", mapped.Select(r => r.Key.Provider).ToArray()), ("accounts", mapped.Select(r => r.Key.Account).ToArray()),
            ("externals", mapped.Select(r => r.Key.ExternalId).ToArray()), ("titles", mapped.Select(r => r.Title).ToArray()),
            ("overviews", mapped.Select(r => r.Overview ?? "").ToArray()), ("historical", mapped.Select(r => r.ReplacedBy != null).ToArray()));
        if (!search)
        {
            cmd.Parameters.AddWithValue("provider", identity[0]);
            cmd.Parameters.AddWithValue("account", identity[1]);
            cmd.Parameters.AddWithValue("external", identity[2]);
        }
        var indexed = ranked.ToDictionary(r => r.Key);
        var result = new List<DiscoveryRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(13)) { result.Add(mapped[checked((int)reader.GetInt64(13)) - 1]); continue; }
            var key = new ResourceKey(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
            if (indexed.TryGetValue(key, out var star)) { result.Add(star); continue; }
            result.Add(new(key, reader.GetString(5), reader.GetString(4), reader.GetString(6), null, null,
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8), DateTimeOffset.UtcNow, [], Overview: reader.GetString(7)) {
                CatalogOnly = true,
                ReplacedBy = reader.IsDBNull(9) ? null : MemoryStars.Key(key.Subject, reader.GetGuid(9)).GraphId,
                Work = reader.IsDBNull(10) ? null : new(reader.GetString(10), reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetInt32(12))
            });
        }
        return result;
    }
}
