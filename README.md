# Jamuna Credit Score Engine

The .NET 10 service hosts a React 19 and TypeScript administration portal, a SQL Server persistence layer and a versioned credit score engine. The supplied policies, limits and source integrations are **demonstrations only**. Read [policy reconciliation](Policy.md) before using the rules. [Design](Design.md) covers the ER diagram, workbook crosswalk and orchestration. [Verification](Verification.txt) records test outcomes.

## Start a local demonstration

Use Bash, .NET 10 SDK, Python 3, Node 22.12+ or 24, npm, sqlcmd and SQL Server 2022 with compatibility level 160. Run from the solution root. Use an **empty disposable database** with an authorized test login. Supply SQLCMDPASSWORD outside the repo. The example assumes a password with no connection-string delimiters. Use a SQL connection string builder for other passwords.

```bash
export SQLHOST=localhost,1433 SQLUSER=sa
read -rsp "Local SQL password " SQLCMDPASSWORD
export SQLCMDPASSWORD
sqlcmd -S "$SQLHOST" -U "$SQLUSER" -C -b -Q "CREATE DATABASE CreditTest"
for file in sql/01-schema.sql sql/02-demo.sql sql/03-roles.sql sql/04-admin.sql; do
  sqlcmd -S "$SQLHOST" -U "$SQLUSER" -C -b -d CreditTest -i "$file" || exit 1
done
export CREDIT_SQL="Server=$SQLHOST;Database=CreditTest;User ID=$SQLUSER;Password=$SQLCMDPASSWORD;Encrypt=True;TrustServerCertificate=True"
npm ci --prefix portal
npm run build --prefix portal
dotnet restore Engine.slnx
dotnet build Engine.slnx -c Release --no-restore
umask 077
test -f .demo.local || python3 scripts/demo-env.py > .demo.local
source .demo.local
dotnet run -c Release --project Api --no-build --no-launch-profile
```

For an existing Phase 1 test database, apply only 04-admin.sql after the roles exist. Never rerun the schema or seed on populated databases. The browser and API share **http://127.0.0.1:5088/**. The portal is built into Api/wwwroot. A clean checkout requires the npm build. Generate .demo.local once per test database and keep it private. Changing the audit key prevents historical decryption. Credentials used by the console tests are ephemeral and unrelated to the API.

Open the portal and copy the value of Users__0__Key from the local file for **Maker**. The key stays in React memory until sign-out or reload. Choose organization, product and version. Create a draft, edit entries through the tables, validate and save. Save accepts a work in progress. The simulator and validation use current edits. Sign out and use Users__1__Key for **Checker**, select the saved draft and publish. Users__2__Key is a reader limited to JBPLC/E_LOAN. Changes to source registrations create immutable organization-level revisions immediately. Select a revision in Operations to pin it in a draft.

The simulator accepts mock responses grouped by operation code. Load the samples and change CBS fields to explore decisions. It never sends live traffic or persists a decision, even on a connected host. The JSONPath lab supports the root, dot properties, numeric indexes and array wildcards with Single, First, Last or All. All on the root preserves the original JSON document. Conditional bindings compare a fact with a configured value. A lower priority number takes precedence. Operation dependencies come from fact-valued input mappings.

## Evaluate and assess

Every API operation requires a bearer key with the exact organization and product assignment. Use a new UUID per business request. Example from a second terminal in the same directory follows.

```bash
source .demo.local
url=http://127.0.0.1:5088/api/v1
id=$(python3 -c 'import uuid; print(uuid.uuid4())')
curl --fail-with-body "$url/credit-score/evaluate" \
  -H "Authorization: Bearer $Users__0__Key" -H 'Content-Type: application/json' \
  -d "{\"OrganizationCode\":\"JBPLC\",\"ProductCode\":\"E_LOAN\",\"RequestId\":\"$id\",
  \"Fields\":{\"account_no\":\"FICTION-001\",\"segment\":\"PAYROLL\",\"date_of_joining\":\"2016-03-01\",
  \"employment_status\":\"PERMANENT\",\"other_bank_emi_total\":1500,\"other_bank_cc_limit_total\":20000}}"
```

Omit RequestedAmount for eligibility. For a subsequent assessment post a new RequestId, the same route codes, ParentId equal to the eligible EvaluationId, an empty Fields object, RequestedAmount and optional TenorMonths. The service reloads the original applicant fields and version and refreshes sources. Direct applications may include top-level RequestedAmount and TenorMonths with initial Fields. CorrelationId is optional. Trial 0 is the summary. Positive trials include unsuccessful probes. A selected amount between grid steps is assessed explicitly. A lower approval must have a passing trial. The default search is exhaustive downwards, bounded to 500 grid probes plus the selected amount. A required missing value produces an audited INCOMPLETE result. The output includes gate observations and financial measures. Release it only to authorized staff or a trusted lending service.

## HTTP reference

All paths below are relative to /api/v1. The administration prefix A is /admin/{org}/{product}. Read is required for all administration routes. Edit and Publish are additional permissions.

|Method and path|Body or result|
|---|---|
|GET /session|Actor, authorized scopes, roles and synthetic-mode flag|
|POST /credit-score/evaluate|Evaluate role. ScoreRequest as above|
|GET /credit-score/{org}/{product}/{id}|Evaluate role. Scoped decision breakdown|
|GET A/versions, A/versions/{v}, A/history|Visible versions, specific rule set with stamp, full change images|
|POST A/drafts|Edit. Version and Rules copied from a version or fixture. Use a fresh increasing version number|
|PUT A/drafts/{v}|Edit. Version, Rules and base64 Stamp. Replaces all child collections atomically, including deletions|
|DELETE A/drafts/{v}?stamp=...|Edit. URL-encode the current base64 stamp. Logical discard is irreversible and preserves audit history|
|POST A/versions/{v}/publish|Publish. Stamp and ExpectedLive version number. Checker must differ from last maker|
|GET or POST A/sources|List connector revisions or register a Connector record with Edit permission|
|POST A/validate|Rules object. Validates scoring and dependencies. SQL enforces remaining references and constraints on publication|
|POST A/extract|Payload JSON value, Path and Selection|
|GET A/samples|Synthetic responses for the current Dhaka date|
|POST A/simulate|Version, Rules, Request and optional Responses. Scope must match route|

Conflicts return 409. Unknown resources return 404. Invalid keys and permissions return 401 and 403. The seed uses the four fact origins and a salary-tier gate. Declare one dependency per formula identifier. Expressions are parsed without evaluating arbitrary code. The grammar accepts numeric and single-quoted literals, fact identifiers, arithmetic, comparisons, negation and the functions in Application/Expressions.cs. PMT accepts annual percentage rate, months and principal. The parser and fixed-precision adaptation build on the expression evaluator in sodrul/loan-credit-score.

## Verify

These checks mutate the selected test database. Use a fresh seed and demo host with the generated actors above. Set CREDIT_SQL in this shell as in setup.

```bash
source .demo.local
dotnet run -c Release --project Checks --no-build
dotnet run -c Release --project Checks --no-build -- --sql
python3 tests/api.py
python3 -m pip install playwright
export CHROMIUM=/usr/bin/chromium
python3 tests/browser.py
```

The browser test uses an installed Chromium executable. The SQL suite publishes copies, the API suite publishes another version and registers a .invalid connector, and the browser suite creates and discards a draft. No tests require bank access.

## Deployment boundary

* Synthetic=true uses generated source responses for persisted evaluations. Use only on a dedicated test database. Never treat these results as loan approvals. For live use, disable Synthetic, provision approved connectors, apply bank-approved policies and validate customer authorization and offer expiry upstream. Existing endpoints are placeholders. The adapter expects final daily closing balances. Raw transaction feeds require the reconciliation described in Policy.md.
* The demo host uses scoped static bearer credentials, one SQL service identity, and separate base64 32-byte AuditKey and FingerprintKey values. Supply secrets through a protected configuration provider. Introduce institutional identity, key rotation and retention controls before production. Require TLS, trusted certificates, restricted network egress and least-privilege SQL grants. The reader/writer/editor/publisher service roles span tenants. There is no per-customer identity layer or database row-level security. API and database permissions are separate.
* In connected mode configure Profiles__0__Org, Profiles__0__Reference (vault URI), Profiles__0__Credential__Endpoint, Profiles__0__Credential__Secret and, for OAuth, Profiles__0__Credential__TokenEndpoint and Profiles__0__Credential__ClientId. Increment the profile index for additional operations. The host resolves the reference from protected configuration and checks both URLs. No vendor vault client is bundled. Basic accepts a user/password pair separated by a colon, Bearer accepts the token, ApiKey uses X-Api-Key and OAuth uses client credentials. Use read-only idempotent endpoints with bounded retries. The adapter supports POST JSON bodies, query parameters and noncredential X- headers. Redirects and cookies are disabled.
* Keep raw data, typed values, application credentials, caller keys and request bodies out of logs. The audit envelope protects sensitive fact values with AES-GCM. Configuration, safe reason templates, scores, decisions and amounts are queryable in SQL. Use protected backups and restrict reporting access. Never store secrets in configuration documents, JSONPath examples or source metadata. See [persistence details](Persistence.md).
