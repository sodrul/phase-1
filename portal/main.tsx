import { useState, useEffect } from "react";
import { createRoot } from "react-dom/client";
import {
  Layers3,
  ShieldCheck,
  Database,
  FlaskConical,
  History,
  LogOut,
  ArrowRight,
  Pencil,
  Trash2,
  Plus,
  X,
  Check,
  Copy,
  Play,
  Save,
  Upload,
  Braces,
  ChevronRight,
  LockKeyhole,
  CircleCheck,
  CircleAlert,
  ChartNoAxesCombined,
} from "lucide-react";
import fields from "./fields.json";
import "./style.css";

type Data = Record<string, any>;
type Scope = { OrganizationCode: string; ProductCode: string };
type Session = {
  Actor: string;
  Roles: string[];
  Scopes: Scope[];
  Synthetic: boolean;
};
type Version = { Version: number; State: string; Maker: string };
type Rules = Record<string, Data[]>;
type Call = (path: string, body?: unknown, method?: string) => Promise<any>;
const schema: Record<string, Record<string, string>> = fields;
const nav = [
  {
    name: "Scorecard",
    icon: Layers3,
    tabs: ["Categories", "Parameters", "Bands", "Thresholds", "Policies"],
  },
  {
    name: "Decision rules",
    icon: ShieldCheck,
    tabs: ["Gates", "Tiers", "Grades"],
  },
  {
    name: "Data sources",
    icon: Database,
    tabs: [
      "Connectors",
      "Operations",
      "Inputs",
      "Bindings",
      "Facts",
      "Choices",
      "Fields",
      "Constants",
      "Calculations",
      "Dependencies",
    ],
  },
  { name: "JSONPath lab", icon: Braces, tabs: [] },
  { name: "Simulator", icon: FlaskConical, tabs: [] },
  { name: "History", icon: History, tabs: [] },
];
const colors = ["#007f74", "#5a73d5", "#e2a344", "#a06abb", "#54a7c4"];
const title = (s: string) =>
  s.replace(/([a-z])([A-Z])/g, "$1 $2").replaceAll("_", " ");
const label = (s: string) =>
  (
    ({
      E_LOAN: "e-Loan",
      SME_WC: "SME working capital",
      JBPLC: "Jamuna Bank",
      DEMO: "Demo lender",
    }) as Data
  )[s] ?? s;
const format = (v: any) =>
  v == null ? "—" : typeof v === "boolean" ? (v ? "Yes" : "No") : String(v);
const total = (rows: Data[]) => rows.reduce((s, c) => s + c.Points, 0);
const sample = (product: string) =>
  product === "SME_WC"
    ? {
        account_no: "FICTION-003",
        customer_id: "TEST-S1",
        collateral_value: 300000,
      }
    : {
        account_no: "FICTION-001",
        segment: "PAYROLL",
        employment_status: "PERMANENT",
        date_of_joining: "2016-03-01",
        other_bank_emi_total: 1500,
        other_bank_cc_limit_total: 20000,
      };
function App() {
  const [key, setKey] = useState(""),
    [session, setSession] = useState<Session>(),
    [error, setError] = useState("");
  const call: Call = async (path, body, method) => {
    const r = await fetch("/api/v1" + path, {
      method: method ?? (body ? "POST" : "GET"),
      headers: {
        Authorization: "Bearer " + key,
        "Content-Type": "application/json",
      },
      body: body ? JSON.stringify(body) : undefined,
    });
    const json = await r.json().catch(() => null);
    if (!r.ok)
      throw Error(
        json?.Error ??
          (
            {
              401: "Access key not recognized",
              403: "Permission denied",
            } as Data
          )[r.status] ??
          "Request failed (" + r.status + ")",
      );
    return json;
  };
  if (!session)
    return (
      <div className="login">
        <form
          onSubmit={async (e) => {
            e.preventDefault();
            try {
              setSession(await call("/session"));
            } catch (e) {
              setError(String(e));
            }
          }}
        >
          <Brand />
          <h1>Scorecard Studio</h1>
          <p>Sign in with your assigned access key.</p>
          <label>
            Access key
            <input
              required
              type="password"
              autoComplete="off"
              value={key}
              onChange={(e) => setKey(e.target.value)}
            />
          </label>
          {error && <p className="bad">{error}</p>}
          <button className="primary">
            Open workspace <ArrowRight />
          </button>
        </form>
      </div>
    );
  return (
    <Workspace
      session={session}
      call={call}
      logout={() => {
        setSession(undefined);
        setKey("");
        setError("");
      }}
    />
  );
}
function Brand() {
  return (
    <div className="brand">
      <span>
        <ChartNoAxesCombined />
      </span>
      <div>
        Jamuna <small>Credit engine</small>
      </div>
    </div>
  );
}
function Workspace({
  session,
  call,
  logout,
}: {
  session: Session;
  call: Call;
  logout: () => void;
}) {
  const [scope, setScope] = useState(session.Scopes[0]),
    [page, setPage] = useState(0),
    [tab, setTab] = useState("Categories"),
    [versions, setVersions] = useState<Version[]>([]),
    [card, setCard] = useState<Data>(),
    [connectors, setConnectors] = useState<Data[]>([]),
    [history, setHistory] = useState<Data[]>([]),
    [dirty, setDirty] = useState(false),
    [busy, setBusy] = useState(false),
    [message, setMessage] = useState(""),
    [edit, setEdit] = useState<number>(),
    [filter, setFilter] = useState("");
  const path = "/admin/" + scope.OrganizationCode + "/" + scope.ProductCode;
  const request: Call = (suffix, ...args) => call(path + suffix, ...args);
  const rules: Rules = card?.Rules;
  const draft = card?.State === "Draft",
    canEdit = session.Roles.includes("Edit"),
    canPublish = session.Roles.includes("Publish");
  const active = versions.find((x) => x.State === "Published")?.Version ?? 0;
  const writable = canEdit && (draft || tab === "Connectors");
  const guard = () => !dirty || confirm("Discard unsaved changes?");
  async function run(fn: () => Promise<void>) {
    setBusy(true);
    setMessage("");
    try {
      await fn();
    } catch (e) {
      setMessage(String(e));
    } finally {
      setBusy(false);
    }
  }
  async function reload(v?: number) {
    const list: Version[] = await request("/versions");
    const id =
      v ??
      list.find((x) => x.State === "Published")?.Version ??
      list[0]?.Version;
    const [model, sources, events] = await Promise.all([
      request("/versions/" + id),
      request("/sources"),
      request("/history"),
    ]);
    setVersions(list);
    setCard(model);
    setConnectors(sources);
    setHistory(events);
    setDirty(false);
    setEdit(undefined);
  }
  useEffect(() => {
    setCard(undefined);
    setVersions([]);
    setEdit(undefined);
    void run(() => reload());
  }, [path]);
  useEffect(() => {
    const warn = (e: BeforeUnloadEvent) => {
      if (dirty) e.preventDefault();
    };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);
  function jump(i: number, t = nav[i].tabs[0]) {
    setPage(i);
    setTab(t);
    setFilter("");
    setEdit(undefined);
    setMessage("");
  }
  function update(rows: Data[]) {
    setCard({ ...card, Rules: { ...rules, [tab]: rows } });
    setDirty(true);
    setEdit(undefined);
  }
  const rows = tab === "Connectors" ? connectors : (rules?.[tab] ?? []);
  const valid =
    rules &&
    rules.Policies.length === 1 &&
    total(rules.Categories) === rules.Policies[0].Total &&
    rules.Categories.every(
      (c) =>
        total(rules.Parameters.filter((p) => p.CategoryCode === c.Code)) ===
        c.Points,
    ) &&
    rules.Parameters.every(
      (p) =>
        Math.max(
          ...rules.Bands.filter((b) => b.ParameterCode === p.Code).map(
            (b) => b.Award,
          ),
        ) === p.Points,
    );
  const orgs = [...new Set(session.Scopes.map((s) => s.OrganizationCode))];
  const max = Math.max(
    0,
    ...versions.map((x) => x.Version),
    ...history.map((x) => x.Version),
  );
  return (
    <div className="shell">
      <aside>
        <Brand />
        <small>Workspace</small>
        {nav.map(({ name, icon: Icon }, i) => (
          <button
            key={name}
            className={page === i ? "selected" : ""}
            onClick={() => jump(i)}
          >
            <Icon />
            {name}
          </button>
        ))}
        <div className="user">
          <b>{session.Actor[0]}</b>
          <div>
            {session.Actor}
            <small>
              {session.Synthetic ? "Demo environment" : "Connected"}
            </small>
          </div>
          <button aria-label="Sign out" onClick={() => guard() && logout()}>
            <LogOut />
          </button>
        </div>
      </aside>
      <main>
        <header>
          <label>
            Organization
            <select
              disabled={busy}
              value={scope.OrganizationCode}
              onChange={(e) =>
                guard() &&
                setScope(
                  session.Scopes.find(
                    (s) => s.OrganizationCode === e.target.value,
                  )!,
                )
              }
            >
              {orgs.map((o) => (
                <option key={o} value={o}>
                  {label(o)}
                </option>
              ))}
            </select>
          </label>
          <label>
            Product
            <select
              disabled={busy}
              value={scope.ProductCode}
              onChange={(e) =>
                guard() &&
                setScope(
                  session.Scopes.find(
                    (s) =>
                      s.OrganizationCode === scope.OrganizationCode &&
                      s.ProductCode === e.target.value,
                  )!,
                )
              }
            >
              {session.Scopes.filter(
                (s) => s.OrganizationCode === scope.OrganizationCode,
              ).map((s) => (
                <option key={s.ProductCode} value={s.ProductCode}>
                  {label(s.ProductCode)}
                </option>
              ))}
            </select>
          </label>
          <label>
            Version
            <select
              disabled={busy}
              value={card?.Version ?? ""}
              onChange={(e) => guard() && run(() => reload(+e.target.value))}
            >
              {versions.map((v) => (
                <option key={v.Version} value={v.Version}>
                  v{v.Version} · {v.State}
                </option>
              ))}
            </select>
          </label>
          <span className="spacer" />
          {dirty && <em>Unsaved</em>}
          {busy && <em>Working…</em>}
          {card && (
            <span className={"pill " + (draft ? "amber" : "")}>
              {draft ? <Pencil /> : <LockKeyhole />}
              {card.State}
            </span>
          )}
        </header>
        <article>
          {message && (
            <div
              role="alert"
              className={"notice " + (message.startsWith("Error") ? "bad" : "")}
            >
              <span>{message}</span>
              <button onClick={() => setMessage("")}>
                <X />
              </button>
            </div>
          )}
          {card && (
            <>
              <div className="heading">
                <div>
                  <small>
                    {label(scope.ProductCode)} / v{card.Version}
                  </small>
                  <h1>{nav[page].name}</h1>
                </div>
                {page < 3 && (
                  <div className="row">
                    <button
                      disabled={busy}
                      onClick={() =>
                        run(async () => {
                          await request("/validate", rules);
                          setMessage("Rule validation passed.");
                        })
                      }
                    >
                      <Check />
                      Validate
                    </button>
                    {draft && canEdit && (
                      <>
                        <button
                          title="Discard draft"
                          disabled={busy}
                          onClick={() =>
                            confirm("Discard this draft permanently?") &&
                            run(async () => {
                              await request(
                                "/drafts/" +
                                  card.Version +
                                  "?stamp=" +
                                  encodeURIComponent(card.Stamp),
                                undefined,
                                "DELETE",
                              );
                              await reload();
                            })
                          }
                        >
                          <Trash2 />
                        </button>
                        <button
                          disabled={!dirty || busy}
                          className="primary"
                          onClick={() =>
                            run(async () => {
                              await request(
                                "/drafts/" + card.Version,
                                {
                                  Version: card.Version,
                                  Rules: rules,
                                  Stamp: card.Stamp,
                                },
                                "PUT",
                              );
                              await reload(card.Version);
                              setMessage("Draft saved.");
                            })
                          }
                        >
                          <Save />
                          Save draft
                        </button>
                      </>
                    )}
                    {!draft && canEdit && (
                      <button
                        disabled={busy}
                        className="primary"
                        onClick={() =>
                          run(async () => {
                            await request("/drafts", {
                              Version: max + 1,
                              Rules: rules,
                            });
                            await reload(max + 1);
                          })
                        }
                      >
                        <Copy />
                        Create draft
                      </button>
                    )}
                    {draft && canPublish && (
                      <button
                        className="primary"
                        disabled={
                          dirty || busy || !valid || card.Version <= active
                        }
                        onClick={() =>
                          confirm(
                            "Publish this version for new evaluations?",
                          ) &&
                          run(async () => {
                            await request(
                              "/versions/" + card.Version + "/publish",
                              { Stamp: card.Stamp, ExpectedLive: active },
                            );
                            await reload();
                            setMessage("Version published.");
                          })
                        }
                      >
                        <Upload />
                        Publish
                      </button>
                    )}
                  </div>
                )}
              </div>
              {page === 0 && (
                <section className="weights">
                  <div className="row">
                    <h3>Score allocation</h3>
                    <span className="spacer" />
                    <span className={valid ? "good" : "bad"}>
                      {valid ? <CircleCheck /> : <CircleAlert />}
                      {valid ? "Weights balanced" : "Review weights"}
                    </span>
                  </div>
                  <div className="meter">
                    <strong>
                      {total(rules.Categories)}{" "}
                      <span>/ {rules.Policies[0]?.Total ?? 0} pts</span>
                    </strong>
                    <div>
                      {rules.Categories.map((c, i) => (
                        <div
                          key={i}
                          style={{ background: colors[i % 5], flex: c.Points }}
                        >
                          {c.Points}
                        </div>
                      ))}
                    </div>
                  </div>
                  <div className="legend">
                    {rules.Categories.map((c, i) => (
                      <span key={i}>
                        <i style={{ background: colors[i % 5] }} />
                        {c.Title}
                      </span>
                    ))}
                  </div>
                </section>
              )}
              {page < 3 && (
                <section>
                  <div className="tabs">
                    {nav[page].tabs.map((t) => (
                      <button
                        key={t}
                        className={tab === t ? "current" : ""}
                        onClick={() => jump(page, t)}
                      >
                        {t}
                      </button>
                    ))}
                  </div>
                  <div className="toolbar">
                    <h3>
                      {tab} <em>{rows.length}</em>
                    </h3>
                    <span className="spacer" />
                    <input
                      placeholder={"Search " + tab.toLowerCase()}
                      value={filter}
                      onChange={(e) => setFilter(e.target.value)}
                    />
                    {writable && (
                      <button disabled={busy} onClick={() => setEdit(-1)}>
                        <Plus />
                        Add
                      </button>
                    )}
                  </div>
                  {tab === "Categories" ? (
                    rows.map((c, i) => {
                      const children = rules.Parameters.filter(
                        (p) => p.CategoryCode === c.Code,
                      );
                      return (
                        JSON.stringify(c)
                          .toLowerCase()
                          .includes(filter.toLowerCase()) && (
                          <div className="category" key={i}>
                            <i style={{ background: colors[i % 5] }} />
                            <div className="spacer">
                              <b>{c.Title}</b>
                              <small>{children.length} parameters</small>
                            </div>
                            <div className="bar">
                              <div
                                style={{
                                  background: colors[i % 5],
                                  width:
                                    (100 * c.Points) /
                                      rules.Policies[0]?.Total +
                                    "%",
                                }}
                              />
                            </div>
                            <strong
                              className={
                                total(children) !== c.Points ? "bad" : ""
                              }
                            >
                              {c.Points} pts
                            </strong>
                            <button
                              disabled={busy}
                              aria-label={"Open " + c.Title}
                              onClick={() => {
                                if (writable) setEdit(i);
                                else {
                                  jump(0, "Parameters");
                                  setFilter(c.Code);
                                }
                              }}
                            >
                              {writable ? <Pencil /> : <ChevronRight />}
                            </button>
                          </div>
                        )
                      );
                    })
                  ) : (
                    <Grid
                      rows={rows}
                      filter={filter}
                      edit={writable && !busy ? setEdit : undefined}
                    />
                  )}
                </section>
              )}
              {page === 3 && <Lab request={request} />}
              {page === 4 && (
                <Simulator
                  key={path + card.Version}
                  request={request}
                  scope={scope}
                  card={card}
                />
              )}
              {page === 5 && (
                <section>
                  <Grid
                    rows={history
                      .map(({ Document, Rules, ...rest }) => rest)
                      .reverse()}
                  />
                </section>
              )}
              {edit !== undefined && (
                <Editor
                  tab={tab}
                  rules={rules}
                  sources={connectors}
                  data={rows[edit]}
                  close={() => setEdit(undefined)}
                  remove={
                    edit >= 0
                      ? () => update(rows.filter((_, i) => i !== edit))
                      : undefined
                  }
                  save={async (value) => {
                    if (tab === "Connectors") {
                      await request("/sources", value);
                      setConnectors(await request("/sources"));
                      setEdit(undefined);
                      return;
                    }
                    update(
                      edit === -1
                        ? [...rows, value]
                        : rows.map((x, i) => (i === edit ? value : x)),
                    );
                  }}
                />
              )}
            </>
          )}
        </article>
      </main>
    </div>
  );
}
function Grid({
  rows,
  edit,
  filter = "",
}: {
  rows: Data[];
  edit?: (i: number) => void;
  filter?: string;
}) {
  if (!rows.length) return <p className="empty">No records yet.</p>;
  const cols = Object.keys(rows[0]);
  return (
    <div className="scroll">
      <table>
        <thead>
          <tr>
            {edit && <th />}
            {cols.map((k) => (
              <th key={k}>{title(k)}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map(
            (r, i) =>
              JSON.stringify(r)
                .toLowerCase()
                .includes(filter.toLowerCase()) && (
                <tr key={i}>
                  {edit && (
                    <td>
                      <button onClick={() => edit(i)}>
                        <Pencil />
                      </button>
                    </td>
                  )}
                  {cols.map((k) => (
                    <td key={k}>{format(r[k])}</td>
                  ))}
                </tr>
              ),
          )}
        </tbody>
      </table>
    </div>
  );
}
function Editor({
  tab,
  rules,
  sources,
  data,
  close,
  save,
  remove,
}: {
  tab: string;
  rules: Rules;
  sources: Data[];
  data?: Data;
  close: () => void;
  save: (v: Data) => Promise<void>;
  remove?(): void;
}) {
  const [error, setError] = useState("");
  const options: Data = {
    Mode: [
      "Status",
      "Duration",
      "BalanceRange",
      "Percentage",
      "Ratio",
      "NumberRange",
    ],
    Kind: ["NUMBER", "ENUM", "DATE", "TEXT", "BOOLEAN", "SERIES"],
    Origin: ["RequestParam", "ExternalApi", "Calculative", "SystemConfig"],
    Selection: ["Single", "All", "First", "Last"],
    Strategy: [
      "Expression",
      "TrialAmount",
      "VerifiedSalary",
      "AvgBalance180Days",
    ],
    Comparison: ["EQ", "IN", "GT", "LT", "LTE", "GTE", "BETWEEN", "TierLTE"],
    Effect: ["CAP_LIMIT", "DECLINE", "REFER"],
    Decision: ["AUTO_APPROVE", "AUTO_APPROVE_CRM", "DECLINE", "REFER"],
    Failure: ["DECLINE", "REFER"],
    Missing: ["REQUIRED", "OPTIONAL", "DEFAULT_VALUE"],
    Verb: ["GET", "POST"],
    Placement: ["BODY", "HEADER", "QUERY"],
    Auth: ["ApiKey", "Basic", "Bearer", "OAuth2ClientCredentials"],
    DurationUnit: ["MONTHS", "YEARS"],
    OnError: ["TREAT_AS_MISSING"],
  };
  for (const [k, t] of Object.entries({
    FactCode: "Facts",
    Divisor: "Facts",
    Needs: "Facts",
    WhenFact: "Facts",
    ApplicableFlag: "Facts",
    SalaryFact: "Facts",
    CategoryCode: "Categories",
    OperationCode: "Operations",
    ParameterCode: "Parameters",
    FieldCode: "Fields",
    ConstantCode: "Constants",
    GateCode: "Gates",
  }))
    options[k] = rules[t].map((r) => r.Code);
  if (tab === "Operations")
    options.Api = [...new Set(sources.map((c) => c.Api))];
  return (
    <div className="shade">
      <form
        className="drawer"
        onSubmit={async (e) => {
          e.preventDefault();
          const form = new FormData(e.currentTarget);
          const value: Data = {};
          for (const [name, type] of Object.entries(schema[tab])) {
            const v = form.get(name);
            value[name] =
              type === "bool"
                ? !!v
                : v === "" && type.endsWith("?")
                  ? null
                  : type.startsWith("string")
                    ? v
                    : Number(v);
          }
          try {
            await save(value);
          } catch (e) {
            setError(String(e));
          }
        }}
      >
        <div className="row">
          <h2>
            {data ? "Edit" : "Add"} · {tab}
          </h2>
          <span className="spacer" />
          <button type="button" onClick={close}>
            <X />
          </button>
        </div>
        {tab === "Connectors" && (
          <p>
            Register a new immutable revision using a server-approved vault
            profile. Never enter a credential.
          </p>
        )}
        {Object.entries(schema[tab]).map(([k, t]) => (
          <label key={k}>
            {title(k)}
            {t.endsWith("?") ? " (optional)" : ""}
            {t === "bool" ? (
              <input name={k} type="checkbox" defaultChecked={data?.[k]} />
            ) : options[k] ? (
              <select
                name={k}
                required={!t.endsWith("?")}
                defaultValue={data?.[k] ?? ""}
              >
                <option value="">Select…</option>
                {options[k].map((v: string) => (
                  <option key={v}>{v}</option>
                ))}
              </select>
            ) : (
              <input
                type={t.startsWith("string") ? "text" : "number"}
                name={k}
                step={t.startsWith("int") ? 1 : "any"}
                required={!t.endsWith("?")}
                defaultValue={data?.[k] ?? ""}
              />
            )}
          </label>
        ))}
        {error && <p className="bad">{error}</p>}
        <footer>
          {remove && (
            <button type="button" className="bad" onClick={remove}>
              <Trash2 />
              Remove
            </button>
          )}
          <span className="spacer" />
          <button className="primary">
            {tab === "Connectors" ? "Register revision" : "Apply changes"}
          </button>
        </footer>
      </form>
    </div>
  );
}
function Lab({ request }: { request: Call }) {
  const [payload, setPayload] = useState(
      '{"data": {"customers": [{"balance": 42000}, {"balance": 17500}]}}',
    ),
    [path, setPath] = useState("$.data.customers[*].balance"),
    [selection, setSelection] = useState("All"),
    [output, setOutput] = useState("");
  useEffect(() => {
    let current = true;
    const timer = setTimeout(async () => {
      try {
        const result = await request("/extract", {
          Payload: JSON.parse(payload),
          Path: path,
          Selection: selection,
        });
        if (current) setOutput(JSON.stringify(result, null, 2));
      } catch (e) {
        if (current) setOutput(String(e));
      }
    }, 250);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [payload, path, selection]);
  return (
    <section className="panel">
      <h3>Test a response binding</h3>
      <p>
        Use synthetic data. Paths support properties, array indexes and [*].
      </p>
      <div className="row">
        <label className="spacer">
          JSONPath
          <input value={path} onChange={(e) => setPath(e.target.value)} />
        </label>
        <label>
          Selection
          <select
            value={selection}
            onChange={(e) => setSelection(e.target.value)}
          >
            {["Single", "All", "First", "Last"].map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </label>
      </div>
      <label>
        Sample payload
        <textarea
          rows={9}
          value={payload}
          onChange={(e) => setPayload(e.target.value)}
        />
      </label>
      <h3>Live result</h3>
      <pre>{output}</pre>
    </section>
  );
}
function Simulator({
  request,
  scope,
  card,
}: {
  request: Call;
  scope: Scope;
  card: Data;
}) {
  const [inputs, setInputs] = useState<Data>(sample(scope.ProductCode)),
    [sources, setSources] = useState(""),
    [result, setResult] = useState<Data>(),
    [error, setError] = useState(""),
    [loading, setLoading] = useState(false),
    [n, setN] = useState(1);
  const summary = result?.Trials[0];
  const lines = (k: string) =>
    result?.[k].filter((x: Data) => x.TrialNo === n || x.TrialNo === 0);
  return (
    <div
      className="sim"
      onChangeCapture={(e) => {
        if (
          (e.target as HTMLElement).closest(".panel")?.querySelector("textarea")
        )
          setResult(undefined);
      }}
    >
      <section className="panel">
        <h3>Applicant details</h3>
        <p>Synthetic data only. No decision is saved.</p>
        {card.Rules.Fields.map((f: Data) => (
          <label key={f.Code}>
            {title(f.Code)}
            {f.Code === "requested_amount" ? " (blank for eligibility)" : ""}
            <input
              type={
                f.Kind === "NUMBER"
                  ? "number"
                  : f.Kind === "DATE"
                    ? "date"
                    : "text"
              }
              value={inputs[f.Code] ?? ""}
              onChange={(e) =>
                setInputs({
                  ...inputs,
                  [f.Code]:
                    e.target.value === ""
                      ? undefined
                      : f.Kind === "NUMBER"
                        ? +e.target.value
                        : e.target.value,
                })
              }
            />
          </label>
        ))}
        <details>
          <summary>Mock source responses</summary>
          <button
            onClick={async () => {
              try {
                setResult(undefined);
                setSources(JSON.stringify(await request("/samples"), null, 2));
              } catch (e) {
                setError(String(e));
              }
            }}
          >
            Load sample data
          </button>
          <textarea
            placeholder="Blank uses demo responses"
            rows={10}
            value={sources}
            onChange={(e) => setSources(e.target.value)}
          />
        </details>
        <button
          className="primary"
          disabled={loading}
          onClick={async () => {
            setError("");
            setLoading(true);
            setResult(undefined);
            try {
              const { requested_amount, tenor_months, ...rest } = inputs;
              const data = await request("/simulate", {
                Rules: card.Rules,
                Version: card.Version,
                Request: {
                  ...scope,
                  RequestId: crypto.randomUUID(),
                  RequestedAmount: requested_amount,
                  TenorMonths: tenor_months,
                  Fields: rest,
                },
                Responses: sources ? JSON.parse(sources) : null,
              });
              setResult(data);
              setN(
                data.Trials.slice(1).find(
                  (t: Data) => t.Assessed === data.Trials[0].Assessed,
                )?.TrialNo ?? 0,
              );
            } catch (e) {
              setError(String(e));
            } finally {
              setLoading(false);
            }
          }}
        >
          <Play />
          {loading ? "Calculating…" : "Run simulation"}
        </button>
        {error && <p className="bad">{error}</p>}
      </section>
      {!result ? (
        <section className="empty">
          <FlaskConical />
          <h3>Decision breakdown</h3>
          <p>Run a simulation to inspect grades, gates and amount trials.</p>
        </section>
      ) : (
        <div className="results">
          <section className="panel">
            <div className="row">
              <span className="pill">{title(result.Decision)}</span>
              <span className="spacer" />
              Grade {summary.GradeCode ?? "—"}
            </div>
            <h1>
              {summary.FinalScore ?? "—"}{" "}
              <em>/ {card.Rules.Policies[0].ScaleTo}</em>
            </h1>
            <p>
              Eligible BDT {result.Eligible?.toLocaleString() ?? "—"} · Approved
              BDT {result.Approved?.toLocaleString() ?? "—"}
            </p>
            {n > 0 && (
              <label>
                Inspect trial
                <select value={n} onChange={(e) => setN(+e.target.value)}>
                  {result.Trials.slice(1).map((t: Data) => (
                    <option key={t.TrialNo} value={t.TrialNo}>
                      BDT {t.Assessed.toLocaleString()} · {title(t.Decision)} ·
                      score {t.FinalScore ?? "—"}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {lines("Reasons").map((x: Data) => (
              <p className="bad" key={x.ReasonCode}>
                {x.Explanation}
              </p>
            ))}
            {lines("CategoryResults").map((x: Data) => (
              <div className="score" key={x.CategoryCode}>
                <span>{title(x.CategoryCode)}</span>
                <b>
                  {x.Earned} / {x.Available}
                </b>
              </div>
            ))}
          </section>
          {[
            "GateResults",
            "Findings",
            "Awards",
            "Facts",
            "SourceCalls",
            "Trials",
          ].map((k) => (
            <details key={k}>
              <summary>{title(k)}</summary>
              <Grid
                rows={
                  ["SourceCalls", "Trials"].includes(k) ? result[k] : lines(k)
                }
              />
            </details>
          ))}
        </div>
      )}
    </div>
  );
}
createRoot(document.getElementById("root")!).render(<App />);
