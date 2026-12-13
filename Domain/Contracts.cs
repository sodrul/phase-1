namespace Credit;

public sealed record Scope(string OrganizationCode, string ProductCode);
public enum Lifecycle { Draft, Published, Retired }
public enum Outcome { INCOMPLETE, DECLINE, REFER, ELIGIBLE, AUTO_APPROVE, AUTO_APPROVE_CRM }
public enum Origin { ExternalApi, SystemConfig, Calculative, RequestParam }
public sealed record Connector(string Api, int Revision, string Endpoint, string Verb, string Auth, string SecretRef, string? TokenEndpoint, int TimeoutMs, int Retries);
public sealed record Versioned(Scope Scope, int Version, Lifecycle State, byte[] Stamp, Rules Rules, Connector[] Sources);
public sealed record Change(int Version, string Actor, string Event, DateTime Utc, Rules Rules);
public interface IScorecards
{
    Task<Versioned?> LoadAsync(Scope scope, int? version, CancellationToken ct);
    Task<byte[]> SaveDraftAsync(Scope scope, int version, Rules rules, string maker, byte[]? expectedStamp, CancellationToken ct);
    Task PublishAsync(Scope scope, int version, byte[] stamp, int expectedLive, string checker, CancellationToken ct);
    Task<List<Change>> HistoryAsync(Scope scope, CancellationToken ct);
}
public interface IEvaluations
{
    Task<Guid> SaveAsync(Scope scope, Evaluation evaluation, CancellationToken ct);
    Task<Evaluation?> ReadAsync(Scope scope, Guid id, CancellationToken ct);
    Task<Evaluation?> ByRequestAsync(Scope scope, Guid request, CancellationToken ct);
}
