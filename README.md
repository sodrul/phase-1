# Jamuna credit scoring • Phase 1

.NET 10, Microsoft.Data.SqlClient, SQL Server 2022 (compatibility 160). All seed configurations are demonstrations. Never deploy the demo script or test runner against bank data. There is no web host, scoring engine, external call or portal in this phase.

## Reproduce

From the solution root with .NET 10 SDK, Bash, SQL Server and sqlcmd available. Use an empty disposable database. The example assumes a local developer instance, an authorized setup login and a password already set in SQLCMDPASSWORD. TrustServerCertificate is for local tests only. For production validate the certificate. Use a connection string builder for credentials containing delimiters.

```bash
dotnet restore Engine.slnx
dotnet build Engine.slnx -c Release --no-restore
dotnet run --project Checks -c Release --no-build
export SQLHOST=localhost,1433
export SQLUSER=sa
sqlcmd -S "$SQLHOST" -U "$SQLUSER" -C -b -Q "CREATE DATABASE CreditTest"
for file in sql/01-schema.sql sql/02-demo.sql sql/03-roles.sql; do
  sqlcmd -S "$SQLHOST" -U "$SQLUSER" -C -b -d CreditTest -i "$file" || exit 1
done
export CREDIT_SQL="Server=$SQLHOST;Database=CreditTest;User ID=$SQLUSER;Password=$SQLCMDPASSWORD;Encrypt=True;TrustServerCertificate=True"
dotnet run --project Checks -c Release --no-build -- --sql
```

The console suite fails with a nonzero exit code. The default run reads both rule fixtures and the statement locally. The SQL run includes those checks and **changes** demo versions and inserts synthetic audits. The ephemeral test key is discarded at exit. Verification.txt records a Release run. Seed IDs, policies and test inputs are deterministic. UTC timestamps, rowversions, test IDs and nonces are generated. See [design and crosswalk](Design.md) and [policy decisions](Policy.md).

## Persistence boundary

* Domain/Contracts.cs defines IScorecards and IEvaluations. Instantiate Persistence.Store with a private connection string and IKeys implemented by the deployment's tenant-specific vault provider. Separate editor, publisher and writer connections in production. Use trusted principals for actor names. Scope accepts canonical uppercase organization and product codes, digits and underscores. Authorize both against authenticated claims before calling any method. The DB roles are service roles across organizations, not customer logins. There is no SQL row-level security. Composite keys protect the graph and every repository lookup includes both codes.
* LoadAsync(scope, null, ct) pins the published version and immutable source revisions. Pass the returned version through every trial and SaveAsync. A specific version loads draft, published or retired records for authorized admin/replay callers. SaveDraftAsync with no stamp creates a new version. Replace the entire draft using the exact returned eight-byte rowversion. Omitted array entries remove draft rules. HistoryAsync returns ordered full post-images, including maker and publication events. The preceding event for that version supplies the before-image.
* PublishAsync reads and validates its own copy. The SQL transaction locks the live key range and target, rechecks stamp, checker different from last maker, expected live number (zero for first) and increasing version. One candidate wins. On stale stamp or live conflict reload and reconcile. Never silently overwrite. Insert normalized rules, retire predecessor, publish and hash the frozen UTF-16 document with SHA-256 in that transaction. Retired records remain replayable. The digest covers connector identities and revisions, whose referenced rows cannot be edited. Provision new revisions through a controlled migration. Secret rotation does not change a stored result.
* The trusted DAL checks totals, band maxima, continuous numeric domains, symbol coverage, grade coverage, search bounds, tier starting point, declared calculation and operation cycles, and input types. These span rows and cannot be expressed as simple CHECKs. SQL enforces uniqueness, foreign keys, immutable rows, binding shapes and local bounds. Only the trusted publisher should execute cs_publish. Direct execution bypasses the C# checks. The seed is an explicit bootstrap exception. Formula text and JSONPath are inert metadata. Phase 2 must allowlist strategies and operators, parse expressions safely, verify declared dependencies against parsed inputs, validate integration schemas and disallow arbitrary code execution before live publication.
* RequestId is unique within organization and product. Before scoring use ByRequestAsync and compare a 32-byte HMAC (64 hex characters) over canonical business input including parent, amount and tenor, excluding transport IDs and current live version. Same payload returns the original ID, differing fingerprint raises 51005. Use a stable, separate tenant HMAC key. SaveAsync validates candidates, then uses a serializable update/range lock and one transaction across header and details. Rollback on any failure. Retry a deadlock or unknown commit with the identical request and fingerprint, then read the stored result. This prevents duplicate commits, not concurrent outbound calls before commit.
* The sealed aggregate is authoritative. AES-GCM uses a fresh 96-bit nonce, 128-bit tag and associated organization, product, evaluation ID and version. Persist nonce, tag and ciphertext together. Use 256-bit keys, retain old key versions for replay, rotate via new references and restrict decryption. Raw and typed facts, request, observations, computed values and provenance exist only inside the envelope. Typed values use JSON literals with an explicit kind. SQL can query scores, amounts, decisions, timestamps, category names, static reasons and source metadata. These are confidential too. Use TLS, encrypted backups, TDE, least privilege and an approved retention job. No retention job or real vault integration ships here. Never log DTOs (including record ToString), SQL parameters, headers, payloads, credentials, account numbers or exception detail. Only emit opaque correlation IDs, safe codes and timings. Reason text must come from approved templates without customer data. Do not put credentials in constants, paths, URLs or draft JSON.
