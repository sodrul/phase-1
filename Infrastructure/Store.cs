using Credit;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Persistence;

public interface IKeys
{
    string Current(Scope scope);
    byte[] Resolve(Scope scope, string keyRef);
}

public sealed partial class Store(string connectionString, IKeys keys) : IScorecards, IEvaluations
{
    static readonly string Details = new StreamReader(typeof(Store).Assembly.GetManifestResourceStream("Infrastructure.Audit.sql")!).ReadToEnd();
    const string Filter = "Org=@o AND Product=@p";
    static SqlCommand Command(SqlConnection db, Scope scope, string sql, params (string, object?)[] args)
    {
        var cmd = new SqlCommand(sql, db);
        foreach (var (key, value) in new[] { ("@o", scope.OrganizationCode), ("@p", scope.ProductCode) })
        {
            if (!Regex.IsMatch(value, @"\A[A-Z0-9_]{1,32}\z")) throw new ArgumentException("Invalid route");
            cmd.Parameters.Add(key, SqlDbType.VarChar, 32).Value = value;
        }
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }

    public async Task<Versioned?> LoadAsync(Scope scope, int? version, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = Command(db, scope, $"""
   SELECT Ver,State,Stamp,Document FROM dbo.cs_version v WHERE {Filter} AND NOT EXISTS (SELECT 1 FROM dbo.cs_config_audit a WHERE a.Org=v.Org AND a.Product=v.Product AND a.Ver=v.Ver AND a.EventKind='Discard') AND
    ((@v IS NULL AND State='Published') OR Ver=@v);
   """, ("@v", version));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var ver = reader.GetInt32(0);
        var state = Enum.Parse<Lifecycle>(reader.GetString(1));
        var stamp = (byte[])reader[2];
        var rules = JsonSerializer.Deserialize<Rules>(reader.GetString(3))!;
        await reader.CloseAsync();
        using var sources = Command(db, scope, """
   SELECT DISTINCT a.Api,a.Revision,a.Endpoint,a.Verb,a.Auth,a.SecretRef,a.TokenEndpoint,a.TimeoutMs,a.Retries
   FROM dbo.cs_source_api a JOIN OPENJSON(@ops) WITH(Api varchar(64), Revision int) b
   ON a.Api=b.Api AND a.Revision=b.Revision WHERE a.Org=@o
   """, ("@ops", JsonSerializer.Serialize(rules.Operations)));
        await using var rows = await sources.ExecuteReaderAsync(ct);
        List<Connector> connectors = [];
        while (await rows.ReadAsync(ct))
            connectors.Add(new(rows.GetString(0), rows.GetInt32(1), rows.GetString(2), rows.GetString(3), rows.GetString(4),
             rows.GetString(5), rows.IsDBNull(6) ? null : rows.GetString(6), rows.GetInt32(7), rows.GetInt32(8)));
        return new(scope, ver, state, stamp, rules, connectors.ToArray());
    }

    public async Task<byte[]> SaveDraftAsync(Scope scope, int version, Rules rules, string maker, byte[]? expectedStamp, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(maker);
        if (expectedStamp != null && expectedStamp.Length != 8) throw new ArgumentException("Invalid stamp");
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = Command(db, scope, $"""
   SET XACT_ABORT ON;
   BEGIN TRAN;
   IF @stamp IS NULL
     INSERT dbo.cs_version(Org,Product,Ver,Maker,Document) VALUES(@o,@p,@v,@maker,@doc);
   ELSE BEGIN
     UPDATE dbo.cs_version SET Maker=@maker,Document=@doc WHERE {Filter} AND Ver=@v AND Stamp=@stamp AND State='Draft';
     IF @@ROWCOUNT<>1 THROW 51004,'Stale draft',1;
   END;
   INSERT dbo.cs_config_audit(Org,Product,Ver,Actor,EventKind,Document) VALUES(@o,@p,@v,@maker,'Draft',@doc);
   DECLARE @result binary(8);
   SELECT @result=Stamp FROM dbo.cs_version WHERE {Filter} AND Ver=@v;
   COMMIT;
   SELECT @result;
   """, ("@v", version), ("@maker", maker), ("@doc", Projection.Encode(rules)));
        cmd.Parameters.Add("@stamp", SqlDbType.Binary, 8).Value = (object?)expectedStamp ?? DBNull.Value;
        return (byte[])(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task PublishAsync(Scope scope, int version, byte[] stamp, int expectedLive, string checker, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checker);
        var draft = await LoadAsync(scope, version, ct) ?? throw new KeyNotFoundException();
        if (draft.State != Lifecycle.Draft || !draft.Stamp.SequenceEqual(stamp)) throw new DBConcurrencyException();
        draft.Rules.Validate();
        Projection.Encode(draft.Rules);
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = Command(db, scope, "EXEC dbo.cs_publish @o,@p,@v,@stamp,@live,@checker",
         ("@v", version), ("@stamp", draft.Stamp), ("@live", expectedLive), ("@checker", checker));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<Change>> HistoryAsync(Scope scope, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = Command(db, scope, $"SELECT Ver,Actor,EventKind,AtUtc,Document FROM dbo.cs_config_audit WHERE {Filter} ORDER BY EventId");
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        List<Change> changes = [];
        while (await rows.ReadAsync(ct)) changes.Add(new(rows.GetInt32(0), rows.GetString(1), rows.GetString(2),
         DateTime.SpecifyKind(rows.GetDateTime(3), DateTimeKind.Utc), JsonSerializer.Deserialize<Rules>(rows.GetString(4))!));
        return changes;
    }

    static byte[] Context(Scope s, Guid id, int version) => Encoding.UTF8.GetBytes($"{s.OrganizationCode}/{s.ProductCode}/{id:N}/{version}");

    public async Task<Guid> SaveAsync(Scope scope, Evaluation evaluation, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(evaluation);
        var e = JsonSerializer.Deserialize<Evaluation>(bytes)!;
        e.Validate();
        Projection.Exact(e.Requested); Projection.Exact(e.Eligible); Projection.Exact(e.Approved);
        var pinned = await LoadAsync(scope, e.Ver, ct);
        if (pinned == null || pinned.State == Lifecycle.Draft) throw new InvalidDataException("Unpublished version");
        e.CheckAgainst(pinned.Rules);
        var keyRef = keys.Current(scope);
        var blob = new byte[28 + bytes.Length];
        RandomNumberGenerator.Fill(blob.AsSpan(0, 12));
        using var cipher = new AesGcm(keys.Resolve(scope, keyRef), 16);
        cipher.Encrypt(blob.AsSpan(0, 12), bytes, blob.AsSpan(28), blob.AsSpan(12, 16), Context(scope, e.EvaluationId, e.Ver));
        CryptographicOperations.ZeroMemory(bytes);
        // Only structural metadata and decision data are projected outside the envelope.
        var projection = new
        {
            e.Trials,
            e.SourceCalls,
            e.CategoryResults,
            e.Findings,
            e.Reasons,
            ResolvedFacts = e.ResolvedFacts.Select(x => x with { Raw = null, Typed = null, Provenance = "sealed" }),
            GateResults = e.GateResults.Select(x => x with { Observed = null }),
            Awards = e.Awards.Select(x => x with { Computed = null })
        };
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        using var cmd = Command(db, scope, $"""
   SET XACT_ABORT ON;
   DECLARE @existing uniqueidentifier,@prior binary(32);
   SELECT @existing=EvaluationId,@prior=Fingerprint FROM dbo.cs_evaluation WITH(UPDLOCK,HOLDLOCK)
    WHERE {Filter} AND RequestId=@request;
   IF @existing IS NOT NULL BEGIN
     IF @prior<>@fp THROW 51005,'Request conflict',1;
     SELECT @existing;
     RETURN;
   END;
   INSERT dbo.cs_evaluation(Org,Product,Ver,EvaluationId,RequestId,CorrelationId,Fingerprint,Engine,ParentId,Requested,Eligible,Approved,Decision,KeyRef,Envelope)
   VALUES(@o,@p,@v,@id,@request,@corr,@fp,@engine,@parent,@requested,@eligible,@approved,@decision,@ref,@blob);
   {Details}
   SELECT @id;
   """, ("@v", e.Ver), ("@id", e.EvaluationId), ("@request", e.RequestId), ("@corr", e.CorrelationId),
         ("@fp", Convert.FromHexString(e.Fingerprint)), ("@engine", e.Engine), ("@decision", e.Decision),
         ("@ref", keyRef), ("@blob", blob), ("@doc", Projection.Encode(projection)));
        cmd.Parameters.Add("@parent", SqlDbType.UniqueIdentifier).Value = (object?)e.ParentId ?? DBNull.Value;
        foreach (var (key, value) in new[] { ("@requested", e.Requested), ("@eligible", e.Eligible), ("@approved", e.Approved) })
        {
            var p = cmd.Parameters.Add(key, SqlDbType.Decimal);
            p.Precision = 23; p.Scale = 8; p.Value = (object?)value ?? DBNull.Value;
        }
        cmd.Transaction = tx;
        var result = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
        await tx.CommitAsync(ct);
        return result;
    }

    public Task<Evaluation?> ReadAsync(Scope scope, Guid id, CancellationToken ct) => Find(scope, id, false, ct);
    public Task<Evaluation?> ByRequestAsync(Scope scope, Guid request, CancellationToken ct) => Find(scope, request, true, ct);
    async Task<Evaluation?> Find(Scope scope, Guid id, bool request, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = Command(db, scope, $"SELECT EvaluationId,Ver,KeyRef,Envelope FROM dbo.cs_evaluation WHERE {Filter} AND {(request ? "RequestId" : "EvaluationId")}=@id", ("@id", id));
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) return null;
        var blob = (byte[])rows[3];
        using var cipher = new AesGcm(keys.Resolve(scope, rows.GetString(2)), 16);
        var plain = new byte[blob.Length - 28];
        try
        {
            cipher.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain, Context(scope, rows.GetGuid(0), rows.GetInt32(1)));
            return JsonSerializer.Deserialize<Evaluation>(plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
