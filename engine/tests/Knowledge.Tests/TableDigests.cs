using Npgsql;

namespace Knowledge.Tests;

// Every table's row count and a digest of its rows, read in one statement: what a read-only command must leave as it found
// it (a write that adds, removes or changes a row anywhere changes one of them).
internal static class TableDigests
{
    public static async Task<Dictionary<string, string>> Read(NpgsqlDataSource s)
    {
        var counts = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var cmd = s.CreateCommand("""
            SELECT t.table_name,(xpath('/row/c/text()',query_to_xml(format(
              'SELECT count(*)||'':''||coalesce(md5(string_agg(x::text,''|'' ORDER BY x::text)),'''') AS c FROM %I.%I x',
              t.table_schema,t.table_name),false,true,'')))[1]::text
            FROM information_schema.tables t WHERE t.table_schema=current_schema() AND t.table_type='BASE TABLE'
            """);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) counts[r.GetString(0)] = r.GetString(1);
        Assert.True(counts.Count > 50, "every table of the install is counted");
        Assert.False(counts["memories"].StartsWith("0:", StringComparison.Ordinal));
        return counts;
    }
}
