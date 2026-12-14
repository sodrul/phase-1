# Relational design

The diagram uses table suffixes. Every engine table has prefix cs_. Org and Product are natural keys. V denotes (Org, Product, Ver). E extends V with EvaluationId. T extends E with TrialNo. All references inherit the entire parent scope, including optional references when populated. The active index allows at most one Published row per product. A new product without a publication cannot accept evaluations.

```mermaid
erDiagram
 organization ||--o{ product : owns
 organization ||--o{ source_api : provisions
 product ||--o{ version : versions
 version ||--o{ config_audit : records
 version ||--o| config_snapshot : freezes
 version ||--o| policy : defines
 version ||--o{ request_field : accepts
 version ||--o{ org_constant : supplies
 version ||--o{ operation : pins
 source_api ||--o{ operation : revision
 operation ||--o{ source_api_param : inputs
 request_field o|--o{ source_api_param : maps
 org_constant o|--o{ source_api_param : maps
 fact_definition o|--o{ source_api_param : upstream
 version ||--o{ fact_definition : types
 fact_definition ||--o{ fact_enum_value : permits
 fact_definition ||--o{ fact_source_binding : resolves
 operation o|--o{ fact_source_binding : provides
 request_field o|--o{ fact_source_binding : supplies
 org_constant o|--o{ fact_source_binding : supplies
 fact_definition ||--o| calculation : derives
 calculation ||--o{ dependency : needs
 fact_definition ||--o{ dependency : input
 fact_definition ||--o{ gate : tests
 gate ||--o{ tier : varies
 version ||--o{ grade : grades
 version ||--o{ category : contains
 category ||--o{ category_rule : thresholds
 category ||--o{ parameter : allocates
 fact_definition ||--o{ parameter : measures
 parameter ||--o{ band : awards
 config_snapshot ||--o{ evaluation : pins
 evaluation o|--o{ evaluation : assesses
 evaluation ||--|{ evaluation_trial : includes
 evaluation ||--o{ evaluation_call : reuses
 operation ||--o{ evaluation_call : invokes
 evaluation_trial ||--o{ evaluation_fact : resolves
 evaluation_trial ||--o{ evaluation_gate : checks
 evaluation_trial ||--o{ evaluation_category : sums
 evaluation_trial ||--o{ evaluation_threshold : compares
 evaluation_trial ||--o{ evaluation_line : awards
 evaluation_trial ||--o{ evaluation_reason : explains
 grade o|--o{ evaluation_trial : classifies
```

## Catalog and workbook crosswalk

All 22 workbook tables are listed in workbook order. Keys after V, E or T are local identifiers. sql/01-schema.sql gives types and constraints.

|Workbook suffix|Treatment and target tables|Grain and purpose|
|---|---|---|
|organization|Split into organization, product, version, policy|Org, product route, V lifecycle and draft document, V singleton total, scale, search grid and hard limit|
|org_constant|Revised org_constant|V + code, typed literal|
|request_field|Extended request_field|V + code, kind and conditional requirement|
|fact_definition|Split into fact_definition, calculation, dependency|V + code, kind and missing policy. Strategy per output and one edge per prerequisite|
|fact_enum_value|Retained fact_enum_value|V + fact + symbol|
|source_api|Split into source_api, operation|Org + API + revision for endpoint, verb, vault reference, authentication, token URL, retry and timeout. V + operation pins revision and error behavior|
|source_api_param|Revised source_api_param|V + operation + argument with placement and exactly one input source|
|fact_source_binding|Extended fact_source_binding|V + fact + priority, origin, condition, path, conversion, selection|
|gate|Extended gate, tier|V + code, comparison and failure action. Gate + salary floor for DBR ceiling|
|category|Retained category|V + code, title and points|
|category_rule|Revised category_rule|V + rule code, category, minimum, effect, optional cap and reason|
|parameter|Revised parameter|V + code, category, typed inputs, multiplier, duration, applicability, domain and maximum|
|band|Revised band|V + parameter + band ID, interval flags or symbol and award|
|grade|Revised grade|V + grade, interval, risk, loan limit and decision|
|config_change|Merged into version and config_audit|Draft maker, optimistic stamp and change post-images. Publish event identifies checker|
|config_snapshot|Revised config_snapshot and version|V + digest over immutable version document and its pinned references|
|config_audit|Extended config_audit|Ordered event ID, V, actor, UTC and document|
|evaluation|Split into evaluation, evaluation_trial, evaluation_call, evaluation_reason|E request, correlation, engine, parent, amounts, envelope. T trial amounts, tenor, scores, grade, limit and decision. E + operation + keyed input hash for call metadata. T + code for reasons|
|evaluation_fact|Revised evaluation_fact|T + fact, kind, origin, time and status. Sensitive values in envelope|
|evaluation_gate|Retained evaluation_gate|T + gate verdict, sealed observation|
|evaluation_category|Split into evaluation_category, evaluation_threshold|T + category subtotal and applicable maximum. T + rule captures each comparison, adjusted minimum, effect and cap|
|evaluation_line|Revised evaluation_line|T + parameter, optional band, applicability, earned points and sealed computation|

demo_customer exists only in 02-demo.sql. It provides four synthetic request records and no live connector. 04-admin.sql adds discard protection and source registration permissions. The SQL seed and readable JSON fixtures describe the same policies. Version 2 of JBPLC/E_LOAN is an unapproved copy for review.

## Orchestration contract

1. Authorize scope and applicant, check idempotency, pin the active version and record engine build and business date. Trial zero holds shared facts and summary, positive trials hold amount-specific results. Partial breakdowns may exist for early termination. The writer checks supplied outcomes but cannot prove the future evaluator emitted every required row. Emit all applicable comparisons, including passed rules.
2. Traverse declared calculation dependencies, binding conditions and operation fact inputs. Select enabled bindings by ascending priority. Resolve prerequisites first, skip inactive branches, and run independent ready operations concurrently. Use one in-flight task per evaluation, pinned operation and HMAC of normalized resolved inputs (sorted keys, invariant numbers, ISO dates, unambiguous nulls, normalized placement). Share its response across facts and trials. Record attempts, elapsed milliseconds, HTTP status and safe outcome. A changed input creates another call. No cross-customer cache.
3. Use JSONPath then list selection (Single requires one match, All preserves the series, First/Last require defined ordering), date format or JSON value map, then strict kind conversion. On connector error follow OnError. Treat missing, invalid, ambiguous or unmapped required data as INCOMPLETE with MISSING_factCode and an auditable fact status. Only explicit defaults may produce DEFAULTED. Optional absence never implies zero. Inactive conditional dependencies need no value.
4. For eligibility omit requested and approved amounts. Try maximum down to minimum by increment at the pinned tenor. Recompute the amount-dependent closure at every probe. Highest passing probe within its effective limit wins. Persist rejected probes too. No jump, early failure exit or binary search unless monotonicity or amount independence is proven for every affected rule. A cap alone does not prove affordability.
5. A later assessment is a new request with ParentId and the original V. Read the parent within scope and confirm the same customer and eligibility purpose. Reassess selected amount and tenor, recompute eligibility for tenor changes and record proposed EMI, DBR and ratios for each probe. Requested is the choice, assessed is a trial, eligible is the highest valid amount and approved is a separately tested amount at most requested and eligible. Re-test any reduction. Persist score and winning breakdown even when a successful trial is below the requested amount. Do not overwrite the original.
