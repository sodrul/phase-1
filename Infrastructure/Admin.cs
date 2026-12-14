using Credit;
using Microsoft.Data.SqlClient;
namespace Persistence;

public sealed record Summary(int Version, string State, string Maker, DateTime CreatedUtc);
public sealed partial class Store
{
    public async Task<List<Summary>> Versions(Scope s, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString); await db.OpenAsync(ct);
        using var cmd = Command(db, s, $"""
 SELECT Ver,State,Maker,CreatedUtc FROM dbo.cs_version v WHERE {Filter}
 AND NOT EXISTS(SELECT 1 FROM dbo.cs_config_audit a WHERE a.Org=v.Org AND a.Product=v.Product AND a.Ver=v.Ver AND a.EventKind='Discard')
 ORDER BY Ver DESC
 """);
        await using var rows = await cmd.ExecuteReaderAsync(ct); List<Summary> results = [];
        while (await rows.ReadAsync(ct)) results.Add(new(rows.GetInt32(0), rows.GetString(1), rows.GetString(2), DateTime.SpecifyKind(rows.GetDateTime(3), DateTimeKind.Utc)));
        return results;
    }
    public async Task Discard(Scope s, int v, string actor, byte[] stamp, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString); await db.OpenAsync(ct);
        using var cmd = Command(db, s, $"""
 SET XACT_ABORT ON;
 BEGIN TRAN;
 UPDATE dbo.cs_version SET Maker=@actor WHERE {Filter} AND Ver=@v AND State='Draft' AND Stamp=@stamp;
 IF @@ROWCOUNT<>1 THROW 51004,'Stale draft',1;
 INSERT dbo.cs_config_audit(Org,Product,Ver,Actor,EventKind,Document)
 SELECT Org,Product,Ver,@actor,'Discard',Document FROM dbo.cs_version WHERE {Filter} AND Ver=@v;
 COMMIT;
 """, ("@v", v), ("@actor", actor), ("@stamp", stamp));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task AddSource(Scope s, Connector c, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString); await db.OpenAsync(ct);
        using var cmd = Command(db, s, "INSERT dbo.cs_source_api VALUES(@o,@code,@rev,@url,@verb,@auth,@secret,@token,@timeout,@retry)", ("@code", c.Api), ("@rev", c.Revision), ("@url", c.Endpoint), ("@verb", c.Verb), ("@auth", c.Auth), ("@secret", c.SecretRef), ("@token", c.TokenEndpoint), ("@timeout", c.TimeoutMs), ("@retry", c.Retries));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task<List<Connector>> Sources(Scope s, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString); await db.OpenAsync(ct);
        using var cmd = Command(db, s, "SELECT Api,Revision,Endpoint,Verb,Auth,SecretRef,TokenEndpoint,TimeoutMs,Retries FROM dbo.cs_source_api WHERE Org=@o ORDER BY Api,Revision DESC");
        await using var rows = await cmd.ExecuteReaderAsync(ct); List<Connector> results = [];
        while (await rows.ReadAsync(ct)) results.Add(new(rows.GetString(0), rows.GetInt32(1), rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetString(5), rows.IsDBNull(6) ? null : rows.GetString(6), rows.GetInt32(7), rows.GetInt32(8)));
        return results;
    }
}
