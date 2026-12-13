namespace Credit;

public sealed record Policy(int PolicyId, decimal Total, decimal ScaleTo, decimal Minimum, decimal Maximum, decimal IncrementBy, decimal ProductLimit);
public sealed record Field(string Code, string Kind, bool Mandatory, string? RequiredFor);
public sealed record Constant(string Code, string Kind, string Literal);
public sealed record Fact(string Code, string Kind, string Missing, string? Fallback);
public sealed record Choice(string FactCode, string Symbol);
public sealed record Operation(string Code, string Api, int Revision, string OnError);
public sealed record Input(string OperationCode, string Arg, string Placement, string? FieldCode, string? FactCode, string? ConstantCode);
public sealed record Calculation(string FactCode, string Strategy, string? Formula, string? ArrayPath, string? BalanceField, string? DateField);
public sealed record Dependency(string FactCode, string Needs);
public sealed record Binding(string FactCode, int Priority, string Origin, string? OperationCode, string? FieldCode, string? ConstantCode, string? JsonPath, string? Conversion, string? Selection, string? WhenFact, string? WhenValue);
public sealed record Gate(string Code, string FactCode, string Comparison, string Operand, string? Second, string Failure, string Explanation);
public sealed record Tier(string GateCode, string SalaryFact, decimal FloorSalary, decimal CeilingPct);
public sealed record Category(string Code, string Title, decimal Points);
public sealed record Threshold(string Code, string CategoryCode, decimal Minimum, string Effect, decimal? Cap, string Explanation);
public sealed record Parameter(string Code, string CategoryCode, string Mode, string FactCode, string? Divisor, decimal Factor, string? DurationUnit, decimal Points, decimal? DomainMin, string? ApplicableFlag);
public sealed record Band(string ParameterCode, int BandId, decimal? Lo, bool IncludeLo, decimal? Hi, bool IncludeHi, string? Symbol, decimal Award);
public sealed record Grade(string Code, decimal Lo, decimal Hi, bool IncludeHi, decimal LoanLimit, string Decision, string Risk);
public sealed record Rules(
 Policy[] Policies,
 Field[] Fields,
 Constant[] Constants,
 Fact[] Facts,
 Choice[] Choices,
 Operation[] Operations,
 Input[] Inputs,
 Calculation[] Calculations,
 Dependency[] Dependencies,
 Binding[] Bindings,
 Gate[] Gates,
 Tier[] Tiers,
 Category[] Categories,
 Threshold[] Thresholds,
 Parameter[] Parameters,
 Band[] Bands,
 Grade[] Grades);
public sealed record Trial(int TrialNo, decimal? Assessed, int? Tenor, decimal? RawScore, decimal? FinalScore, string? GradeCode, decimal? EffectiveLimit, string Decision);
public sealed record SourceCall(string OperationCode, string InputHash, int? HttpStatus, int ElapsedMs, int Attempts, string Outcome);
public sealed record Resolved(int TrialNo, string FactCode, string Kind, string Origin, string Provenance, string StatusCode, DateTimeOffset AsOf, string? Raw, string? Typed);
public sealed record GateResult(int TrialNo, string GateCode, bool Passed, string? Observed);
public sealed record CategoryResult(int TrialNo, string CategoryCode, decimal Earned, decimal Available);
public sealed record Finding(int TrialNo, string RuleCode, decimal AppliedMinimum, bool Passed, string Effect, decimal? Cap);
public sealed record Award(int TrialNo, string ParameterCode, int? BandId, string? Computed, decimal Earned, bool Applicable);
public sealed record Reason(int TrialNo, string ReasonCode, string Explanation);
public sealed record Evaluation(Guid EvaluationId, Guid RequestId, Guid CorrelationId, string Fingerprint, int Ver, string Engine, Guid? ParentId, decimal? Requested, decimal? Eligible, decimal? Approved, string Decision, string RequestJson,
 Trial[] Trials,
 SourceCall[] SourceCalls,
 Resolved[] ResolvedFacts,
 GateResult[] GateResults,
 CategoryResult[] CategoryResults,
 Finding[] Findings,
 Award[] Awards,
 Reason[] Reasons);
