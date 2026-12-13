SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
SET XACT_ABORT ON;
CREATE TABLE dbo.cs_organization(Org varchar(32) PRIMARY KEY, DisplayName nvarchar(120) NOT NULL);
CREATE TABLE dbo.cs_product(Org varchar(32) REFERENCES dbo.cs_organization, Product varchar(32), PRIMARY KEY(Org,Product));
CREATE TABLE dbo.cs_source_api(Org varchar(32) REFERENCES dbo.cs_organization, Api varchar(64), Revision int CHECK(Revision>0),
 Endpoint nvarchar(500) NOT NULL CHECK(Endpoint LIKE 'https://%'), Verb varchar(6) NOT NULL CHECK(Verb IN ('GET','POST')),
 Auth varchar(30) NOT NULL CHECK(Auth IN ('Bearer','Basic','ApiKey','OAuth2ClientCredentials')),
 SecretRef nvarchar(250) NOT NULL CHECK(SecretRef LIKE 'vault://_%'), TokenEndpoint nvarchar(500), TimeoutMs int NOT NULL CHECK(TimeoutMs BETWEEN 1 AND 120000),
 Retries int NOT NULL CHECK(Retries BETWEEN 0 AND 5), PRIMARY KEY(Org,Api,Revision),
 CHECK(Auth<>'OAuth2ClientCredentials' OR (TokenEndpoint IS NOT NULL AND TokenEndpoint LIKE 'https://%')));
CREATE TABLE dbo.cs_version(Org varchar(32),Product varchar(32),Ver int CHECK(Ver>0),
 State varchar(10) NOT NULL DEFAULT 'Draft' CHECK(State IN ('Draft','Published','Retired')),
 Maker nvarchar(100) NOT NULL, Document nvarchar(max) NOT NULL CHECK(ISJSON(Document)=1),
 Stamp rowversion, CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), PublishedUtc datetime2,
 PRIMARY KEY(Org,Product,Ver), FOREIGN KEY(Org,Product) REFERENCES dbo.cs_product);
CREATE UNIQUE INDEX UX_live ON dbo.cs_version(Org,Product) WHERE State='Published';
CREATE TABLE dbo.cs_config_audit(Org varchar(32),Product varchar(32),Ver int, EventId bigint IDENTITY PRIMARY KEY,
 Actor nvarchar(100) NOT NULL, EventKind varchar(20) NOT NULL, Document nvarchar(max) NOT NULL,
 AtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version);
CREATE INDEX IX_changes ON dbo.cs_config_audit(Org,Product,Ver,EventId);
CREATE TABLE dbo.cs_config_snapshot(Org varchar(32), Product varchar(32), Ver int, Digest binary(32) NOT NULL,
 CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), PRIMARY KEY(Org,Product,Ver),FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version);
GO
CREATE TRIGGER dbo.version_guard ON dbo.cs_version AFTER UPDATE,DELETE AS
BEGIN
 IF EXISTS(SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.Org=d.Org AND i.Product=d.Product AND i.Ver=d.Ver
 WHERE i.Ver IS NULL OR d.State='Retired' OR (d.State='Published' AND (i.State<>'Retired' OR CONVERT(varbinary(max),i.Document)<>CONVERT(varbinary(max),d.Document) OR i.Maker<>d.Maker OR i.PublishedUtc<>d.PublishedUtc OR i.PublishedUtc IS NULL))
 OR (d.State='Draft' AND i.State='Retired')) THROW 51000,'Illegal version mutation',1;
END
GO
CREATE TABLE dbo.cs_policy(Org varchar(32), Product varchar(32), Ver int, [PolicyId] int NOT NULL,
 [Total] decimal(23,8) NOT NULL,
 [ScaleTo] decimal(23,8) NOT NULL,
 [Minimum] decimal(23,8) NOT NULL,
 [Maximum] decimal(23,8) NOT NULL,
 [IncrementBy] decimal(23,8) NOT NULL,
 [ProductLimit] decimal(23,8) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,PolicyId),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 CHECK(PolicyId=1 AND Total>0 AND ScaleTo>0 AND Minimum>0 AND Maximum>=Minimum AND IncrementBy>0 AND ProductLimit>=Maximum));
CREATE TABLE dbo.cs_request_field(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Kind] varchar(64) NOT NULL,
 [Mandatory] bit NOT NULL,
 [RequiredFor] varchar(64) NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version);
CREATE TABLE dbo.cs_org_constant(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Kind] varchar(64) NOT NULL,
 [Literal] nvarchar(500) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version);
CREATE TABLE dbo.cs_fact_definition(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Kind] varchar(64) NOT NULL,
 [Missing] varchar(64) NOT NULL,
 [Fallback] nvarchar(500) NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 CHECK(Kind IN ('NUMBER','DATE','BOOLEAN','ENUM','TEXT','SERIES') AND Missing IN ('REQUIRED','DEFAULT_VALUE','OPTIONAL')));
CREATE TABLE dbo.cs_fact_enum_value(Org varchar(32), Product varchar(32), Ver int, [FactCode] varchar(64) NOT NULL,
 [Symbol] varchar(64) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,FactCode,Symbol),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition);
CREATE TABLE dbo.cs_operation(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Api] varchar(64) NOT NULL,
 [Revision] int NOT NULL,
 [OnError] varchar(64) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version);
ALTER TABLE dbo.cs_operation ADD FOREIGN KEY(Org,Api,Revision) REFERENCES dbo.cs_source_api;
CREATE TABLE dbo.cs_source_api_param(Org varchar(32), Product varchar(32), Ver int, [OperationCode] varchar(64) NOT NULL,
 [Arg] varchar(64) NOT NULL,
 [Placement] varchar(64) NOT NULL,
 [FieldCode] varchar(64) NULL,
 [FactCode] varchar(64) NULL,
 [ConstantCode] varchar(64) NULL,
 PRIMARY KEY(Org,Product,Ver,OperationCode,Arg),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,OperationCode) REFERENCES dbo.cs_operation,
 FOREIGN KEY(Org,Product,Ver,FieldCode) REFERENCES dbo.cs_request_field,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition,
 FOREIGN KEY(Org,Product,Ver,ConstantCode) REFERENCES dbo.cs_org_constant,
 CHECK((IIF(FieldCode IS NULL,0,1)+IIF(FactCode IS NULL,0,1)+IIF(ConstantCode IS NULL,0,1))=1));
CREATE TABLE dbo.cs_calculation(Org varchar(32), Product varchar(32), Ver int, [FactCode] varchar(64) NOT NULL,
 [Strategy] varchar(64) NOT NULL,
 [Formula] nvarchar(500) NULL,
 [ArrayPath] nvarchar(500) NULL,
 [BalanceField] varchar(64) NULL,
 [DateField] varchar(64) NULL,
 PRIMARY KEY(Org,Product,Ver,FactCode),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition);
CREATE TABLE dbo.cs_dependency(Org varchar(32), Product varchar(32), Ver int, [FactCode] varchar(64) NOT NULL,
 [Needs] varchar(64) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,FactCode,Needs),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_calculation,
 FOREIGN KEY(Org,Product,Ver,Needs) REFERENCES dbo.cs_fact_definition,
 CHECK(FactCode<>Needs));
CREATE TABLE dbo.cs_fact_source_binding(Org varchar(32), Product varchar(32), Ver int, [FactCode] varchar(64) NOT NULL,
 [Priority] int NOT NULL,
 [Origin] varchar(64) NOT NULL,
 [OperationCode] varchar(64) NULL,
 [FieldCode] varchar(64) NULL,
 [ConstantCode] varchar(64) NULL,
 [JsonPath] nvarchar(500) NULL,
 [Conversion] nvarchar(500) NULL,
 [Selection] varchar(64) NULL,
 [WhenFact] varchar(64) NULL,
 [WhenValue] varchar(64) NULL,
 PRIMARY KEY(Org,Product,Ver,FactCode,Priority),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition,
 FOREIGN KEY(Org,Product,Ver,OperationCode) REFERENCES dbo.cs_operation,
 FOREIGN KEY(Org,Product,Ver,FieldCode) REFERENCES dbo.cs_request_field,
 FOREIGN KEY(Org,Product,Ver,ConstantCode) REFERENCES dbo.cs_org_constant,
 FOREIGN KEY(Org,Product,Ver,WhenFact) REFERENCES dbo.cs_fact_definition,
 CHECK(Priority>0 AND Origin IN ('ExternalApi','SystemConfig','Calculative','RequestParam')));
CREATE TABLE dbo.cs_gate(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [FactCode] varchar(64) NOT NULL,
 [Comparison] varchar(64) NOT NULL,
 [Operand] nvarchar(500) NOT NULL,
 [Second] nvarchar(500) NULL,
 [Failure] varchar(64) NOT NULL,
 [Explanation] nvarchar(500) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition,
 CHECK(Failure IN ('DECLINE','REFER')));
CREATE TABLE dbo.cs_tier(Org varchar(32), Product varchar(32), Ver int, [GateCode] varchar(64) NOT NULL,
 [SalaryFact] varchar(64) NOT NULL,
 [FloorSalary] decimal(23,8) NOT NULL,
 [CeilingPct] decimal(23,8) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,GateCode,FloorSalary),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,GateCode) REFERENCES dbo.cs_gate,
 FOREIGN KEY(Org,Product,Ver,SalaryFact) REFERENCES dbo.cs_fact_definition,
 CHECK(CeilingPct BETWEEN 0 AND 100));
CREATE TABLE dbo.cs_category(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Title] nvarchar(500) NOT NULL,
 [Points] decimal(23,8) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 CHECK(Points>0));
CREATE TABLE dbo.cs_category_rule(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [CategoryCode] varchar(64) NOT NULL,
 [Minimum] decimal(23,8) NOT NULL,
 [Effect] varchar(64) NOT NULL,
 [Cap] decimal(23,8) NULL,
 [Explanation] nvarchar(500) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,CategoryCode) REFERENCES dbo.cs_category,
 CHECK(Minimum>=0 AND ((Effect='CAP_LIMIT' AND Cap IS NOT NULL AND Cap>0) OR (Effect IN ('DECLINE','REFER') AND Cap IS NULL))));
CREATE TABLE dbo.cs_parameter(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [CategoryCode] varchar(64) NOT NULL,
 [Mode] varchar(64) NOT NULL,
 [FactCode] varchar(64) NOT NULL,
 [Divisor] varchar(64) NULL,
 [Factor] decimal(23,8) NOT NULL,
 [DurationUnit] varchar(64) NULL,
 [Points] decimal(23,8) NOT NULL,
 [DomainMin] decimal(23,8) NULL,
 [ApplicableFlag] varchar(64) NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,CategoryCode) REFERENCES dbo.cs_category,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition,
 FOREIGN KEY(Org,Product,Ver,Divisor) REFERENCES dbo.cs_fact_definition,
 FOREIGN KEY(Org,Product,Ver,ApplicableFlag) REFERENCES dbo.cs_fact_definition,
 CHECK(Points>0 AND Factor>0));
CREATE TABLE dbo.cs_band(Org varchar(32), Product varchar(32), Ver int, [ParameterCode] varchar(64) NOT NULL,
 [BandId] int NOT NULL,
 [Lo] decimal(23,8) NULL,
 [IncludeLo] bit NOT NULL,
 [Hi] decimal(23,8) NULL,
 [IncludeHi] bit NOT NULL,
 [Symbol] varchar(64) NULL,
 [Award] decimal(23,8) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,ParameterCode,BandId),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 FOREIGN KEY(Org,Product,Ver,ParameterCode) REFERENCES dbo.cs_parameter,
 CHECK(Award>=0 AND (Lo<=Hi OR Lo IS NULL OR Hi IS NULL)));
CREATE TABLE dbo.cs_grade(Org varchar(32), Product varchar(32), Ver int, [Code] varchar(64) NOT NULL,
 [Lo] decimal(23,8) NOT NULL,
 [Hi] decimal(23,8) NOT NULL,
 [IncludeHi] bit NOT NULL,
 [LoanLimit] decimal(23,8) NOT NULL,
 [Decision] varchar(64) NOT NULL,
 [Risk] nvarchar(500) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,Code),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_version,
 CHECK(Lo>=0 AND Hi>Lo AND LoanLimit>=0));
CREATE TABLE dbo.cs_evaluation(Org varchar(32),Product varchar(32),Ver int,EvaluationId uniqueidentifier,
 RequestId uniqueidentifier NOT NULL, CorrelationId uniqueidentifier NOT NULL, Fingerprint binary(32) NOT NULL, Engine varchar(64) NOT NULL,
 ParentId uniqueidentifier, Requested decimal(23,8) CHECK(Requested>0),Eligible decimal(23,8) CHECK(Eligible>=0), Approved decimal(23,8) CHECK(Approved>=0),
 Decision varchar(32) NOT NULL, KeyRef varchar(100) NOT NULL, Envelope varbinary(max) NOT NULL, AtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 PRIMARY KEY(Org,Product,Ver,EvaluationId), UNIQUE(Org,Product,EvaluationId), UNIQUE(Org,Product,RequestId),
 FOREIGN KEY(Org,Product,Ver) REFERENCES dbo.cs_config_snapshot, FOREIGN KEY(Org,Product,Ver,ParentId) REFERENCES dbo.cs_evaluation(Org,Product,Ver,EvaluationId),
 CHECK(Approved IS NULL OR (Requested IS NOT NULL AND Eligible IS NOT NULL AND Approved<=Requested AND Approved<=Eligible)));
CREATE INDEX IX_eval_time ON dbo.cs_evaluation(Org,Product,AtUtc);
CREATE TABLE dbo.cs_evaluation_trial(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [Assessed] decimal(23,8) NULL,
 [Tenor] int NULL,
 [RawScore] decimal(23,8) NULL,
 [FinalScore] decimal(23,8) NULL,
 [GradeCode] varchar(64) NULL,
 [EffectiveLimit] decimal(23,8) NULL,
 [Decision] varchar(64) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,GradeCode) REFERENCES dbo.cs_grade,
 CHECK(TrialNo>=0 AND (TrialNo=0 OR (Assessed IS NOT NULL AND Assessed>0 AND Tenor IS NOT NULL AND Tenor>0))));
CREATE TABLE dbo.cs_evaluation_call(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [OperationCode] varchar(64) NOT NULL,
 [InputHash] varchar(64) NOT NULL,
 [HttpStatus] int NULL,
 [ElapsedMs] int NOT NULL,
 [Attempts] int NOT NULL,
 [Outcome] varchar(64) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,OperationCode,InputHash),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,OperationCode) REFERENCES dbo.cs_operation,
 CHECK(ElapsedMs>=0 AND Attempts>0));
CREATE TABLE dbo.cs_evaluation_fact(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [FactCode] varchar(64) NOT NULL,
 [Kind] varchar(64) NOT NULL,
 [Origin] varchar(64) NOT NULL,
 [Provenance] nvarchar(500) NOT NULL,
 [StatusCode] varchar(64) NOT NULL,
 [AsOf] datetimeoffset NOT NULL,
 [Raw] nvarchar(500) NULL,
 [Typed] nvarchar(max) NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,FactCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial,
 FOREIGN KEY(Org,Product,Ver,FactCode) REFERENCES dbo.cs_fact_definition);
CREATE TABLE dbo.cs_evaluation_gate(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [GateCode] varchar(64) NOT NULL,
 [Passed] bit NOT NULL,
 [Observed] nvarchar(500) NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,GateCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial,
 FOREIGN KEY(Org,Product,Ver,GateCode) REFERENCES dbo.cs_gate);
CREATE TABLE dbo.cs_evaluation_category(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [CategoryCode] varchar(64) NOT NULL,
 [Earned] decimal(23,8) NOT NULL,
 [Available] decimal(23,8) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,CategoryCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial,
 FOREIGN KEY(Org,Product,Ver,CategoryCode) REFERENCES dbo.cs_category,
 CHECK(Earned BETWEEN 0 AND Available));
CREATE TABLE dbo.cs_evaluation_threshold(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [RuleCode] varchar(64) NOT NULL,
 [AppliedMinimum] decimal(23,8) NOT NULL,
 [Passed] bit NOT NULL,
 [Effect] varchar(64) NOT NULL,
 [Cap] decimal(23,8) NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,RuleCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial,
 FOREIGN KEY(Org,Product,Ver,RuleCode) REFERENCES dbo.cs_category_rule);
CREATE TABLE dbo.cs_evaluation_line(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [ParameterCode] varchar(64) NOT NULL,
 [BandId] int NULL,
 [Computed] nvarchar(500) NULL,
 [Earned] decimal(23,8) NOT NULL,
 [Applicable] bit NOT NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,ParameterCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial,
 FOREIGN KEY(Org,Product,Ver,ParameterCode) REFERENCES dbo.cs_parameter,
 FOREIGN KEY(Org,Product,Ver,ParameterCode,BandId) REFERENCES dbo.cs_band,
 CHECK(Earned>=0));
CREATE TABLE dbo.cs_evaluation_reason(Org varchar(32), Product varchar(32), Ver int, EvaluationId uniqueidentifier, [TrialNo] int NOT NULL,
 [ReasonCode] varchar(64) NOT NULL,
 [Explanation] nvarchar(500) NOT NULL,
 PRIMARY KEY(Org,Product,Ver,EvaluationId,TrialNo,ReasonCode),
 FOREIGN KEY(Org,Product,Ver,EvaluationId) REFERENCES dbo.cs_evaluation,
 FOREIGN KEY(Org,Product,Ver,EvaluationId,TrialNo) REFERENCES dbo.cs_evaluation_trial);
GO
CREATE TRIGGER dbo.lock_policy ON dbo.cs_policy AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_request_field ON dbo.cs_request_field AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_org_constant ON dbo.cs_org_constant AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_fact_definition ON dbo.cs_fact_definition AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_fact_enum_value ON dbo.cs_fact_enum_value AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_operation ON dbo.cs_operation AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_source_api_param ON dbo.cs_source_api_param AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_calculation ON dbo.cs_calculation AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_dependency ON dbo.cs_dependency AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_fact_source_binding ON dbo.cs_fact_source_binding AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_gate ON dbo.cs_gate AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_tier ON dbo.cs_tier AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_category ON dbo.cs_category AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_category_rule ON dbo.cs_category_rule AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_parameter ON dbo.cs_parameter AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_band ON dbo.cs_band AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_grade ON dbo.cs_grade AFTER UPDATE,DELETE,INSERT AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_version v ON v.Org=i.Org AND v.Product=i.Product AND v.Ver=i.Ver WHERE v.State<>'Draft') THROW 51001,'Frozen',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_trial ON dbo.cs_evaluation_trial AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_call ON dbo.cs_evaluation_call AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_fact ON dbo.cs_evaluation_fact AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_gate ON dbo.cs_evaluation_gate AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_category ON dbo.cs_evaluation_category AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_threshold ON dbo.cs_evaluation_threshold AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_line ON dbo.cs_evaluation_line AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation_reason ON dbo.cs_evaluation_reason AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_evaluation ON dbo.cs_evaluation AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_config_snapshot ON dbo.cs_config_snapshot AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_config_audit ON dbo.cs_config_audit AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE TRIGGER dbo.lock_source_api ON dbo.cs_source_api AFTER UPDATE,DELETE AS BEGIN IF EXISTS(SELECT 1 FROM deleted) THROW 51002,'Append only',1; END
GO
CREATE PROCEDURE dbo.cs_publish @o varchar(32),@p varchar(32),@v int,@stamp binary(8),@expected int,@actor nvarchar(100) AS
BEGIN
 SET XACT_ABORT ON;
 BEGIN TRAN;
 DECLARE @live int=0,@doc nvarchar(max);
 SELECT @live=Ver FROM dbo.cs_version WITH(UPDLOCK,HOLDLOCK) WHERE Org=@o AND Product=@p AND State='Published';
 SELECT @doc=Document FROM dbo.cs_version WITH(UPDLOCK,HOLDLOCK) WHERE Org=@o AND Product=@p AND Ver=@v AND State='Draft' AND Stamp=@stamp AND Maker<>@actor;
 IF @doc IS NULL OR @live<>@expected OR @v<=@live THROW 51003,'Stale publication or same maker',1;
INSERT dbo.cs_policy SELECT @o,@p,@v,[PolicyId],[Total],[ScaleTo],[Minimum],[Maximum],[IncrementBy],[ProductLimit] FROM OPENJSON(@doc,'$.Policies') WITH ([PolicyId] int '$.PolicyId', [Total] decimal(23,8) '$.Total', [ScaleTo] decimal(23,8) '$.ScaleTo', [Minimum] decimal(23,8) '$.Minimum', [Maximum] decimal(23,8) '$.Maximum', [IncrementBy] decimal(23,8) '$.IncrementBy', [ProductLimit] decimal(23,8) '$.ProductLimit');
INSERT dbo.cs_request_field SELECT @o,@p,@v,[Code],[Kind],[Mandatory],[RequiredFor] FROM OPENJSON(@doc,'$.Fields') WITH ([Code] varchar(64) '$.Code', [Kind] varchar(64) '$.Kind', [Mandatory] bit '$.Mandatory', [RequiredFor] varchar(64) '$.RequiredFor');
INSERT dbo.cs_org_constant SELECT @o,@p,@v,[Code],[Kind],[Literal] FROM OPENJSON(@doc,'$.Constants') WITH ([Code] varchar(64) '$.Code', [Kind] varchar(64) '$.Kind', [Literal] nvarchar(500) '$.Literal');
INSERT dbo.cs_fact_definition SELECT @o,@p,@v,[Code],[Kind],[Missing],[Fallback] FROM OPENJSON(@doc,'$.Facts') WITH ([Code] varchar(64) '$.Code', [Kind] varchar(64) '$.Kind', [Missing] varchar(64) '$.Missing', [Fallback] nvarchar(500) '$.Fallback');
INSERT dbo.cs_fact_enum_value SELECT @o,@p,@v,[FactCode],[Symbol] FROM OPENJSON(@doc,'$.Choices') WITH ([FactCode] varchar(64) '$.FactCode', [Symbol] varchar(64) '$.Symbol');
INSERT dbo.cs_operation SELECT @o,@p,@v,[Code],[Api],[Revision],[OnError] FROM OPENJSON(@doc,'$.Operations') WITH ([Code] varchar(64) '$.Code', [Api] varchar(64) '$.Api', [Revision] int '$.Revision', [OnError] varchar(64) '$.OnError');
INSERT dbo.cs_source_api_param SELECT @o,@p,@v,[OperationCode],[Arg],[Placement],[FieldCode],[FactCode],[ConstantCode] FROM OPENJSON(@doc,'$.Inputs') WITH ([OperationCode] varchar(64) '$.OperationCode', [Arg] varchar(64) '$.Arg', [Placement] varchar(64) '$.Placement', [FieldCode] varchar(64) '$.FieldCode', [FactCode] varchar(64) '$.FactCode', [ConstantCode] varchar(64) '$.ConstantCode');
INSERT dbo.cs_calculation SELECT @o,@p,@v,[FactCode],[Strategy],[Formula],[ArrayPath],[BalanceField],[DateField] FROM OPENJSON(@doc,'$.Calculations') WITH ([FactCode] varchar(64) '$.FactCode', [Strategy] varchar(64) '$.Strategy', [Formula] nvarchar(500) '$.Formula', [ArrayPath] nvarchar(500) '$.ArrayPath', [BalanceField] varchar(64) '$.BalanceField', [DateField] varchar(64) '$.DateField');
INSERT dbo.cs_dependency SELECT @o,@p,@v,[FactCode],[Needs] FROM OPENJSON(@doc,'$.Dependencies') WITH ([FactCode] varchar(64) '$.FactCode', [Needs] varchar(64) '$.Needs');
INSERT dbo.cs_fact_source_binding SELECT @o,@p,@v,[FactCode],[Priority],[Origin],[OperationCode],[FieldCode],[ConstantCode],[JsonPath],[Conversion],[Selection],[WhenFact],[WhenValue] FROM OPENJSON(@doc,'$.Bindings') WITH ([FactCode] varchar(64) '$.FactCode', [Priority] int '$.Priority', [Origin] varchar(64) '$.Origin', [OperationCode] varchar(64) '$.OperationCode', [FieldCode] varchar(64) '$.FieldCode', [ConstantCode] varchar(64) '$.ConstantCode', [JsonPath] nvarchar(500) '$.JsonPath', [Conversion] nvarchar(500) '$.Conversion', [Selection] varchar(64) '$.Selection', [WhenFact] varchar(64) '$.WhenFact', [WhenValue] varchar(64) '$.WhenValue');
INSERT dbo.cs_gate SELECT @o,@p,@v,[Code],[FactCode],[Comparison],[Operand],[Second],[Failure],[Explanation] FROM OPENJSON(@doc,'$.Gates') WITH ([Code] varchar(64) '$.Code', [FactCode] varchar(64) '$.FactCode', [Comparison] varchar(64) '$.Comparison', [Operand] nvarchar(500) '$.Operand', [Second] nvarchar(500) '$.Second', [Failure] varchar(64) '$.Failure', [Explanation] nvarchar(500) '$.Explanation');
INSERT dbo.cs_tier SELECT @o,@p,@v,[GateCode],[SalaryFact],[FloorSalary],[CeilingPct] FROM OPENJSON(@doc,'$.Tiers') WITH ([GateCode] varchar(64) '$.GateCode', [SalaryFact] varchar(64) '$.SalaryFact', [FloorSalary] decimal(23,8) '$.FloorSalary', [CeilingPct] decimal(23,8) '$.CeilingPct');
INSERT dbo.cs_category SELECT @o,@p,@v,[Code],[Title],[Points] FROM OPENJSON(@doc,'$.Categories') WITH ([Code] varchar(64) '$.Code', [Title] nvarchar(500) '$.Title', [Points] decimal(23,8) '$.Points');
INSERT dbo.cs_category_rule SELECT @o,@p,@v,[Code],[CategoryCode],[Minimum],[Effect],[Cap],[Explanation] FROM OPENJSON(@doc,'$.Thresholds') WITH ([Code] varchar(64) '$.Code', [CategoryCode] varchar(64) '$.CategoryCode', [Minimum] decimal(23,8) '$.Minimum', [Effect] varchar(64) '$.Effect', [Cap] decimal(23,8) '$.Cap', [Explanation] nvarchar(500) '$.Explanation');
INSERT dbo.cs_parameter SELECT @o,@p,@v,[Code],[CategoryCode],[Mode],[FactCode],[Divisor],[Factor],[DurationUnit],[Points],[DomainMin],[ApplicableFlag] FROM OPENJSON(@doc,'$.Parameters') WITH ([Code] varchar(64) '$.Code', [CategoryCode] varchar(64) '$.CategoryCode', [Mode] varchar(64) '$.Mode', [FactCode] varchar(64) '$.FactCode', [Divisor] varchar(64) '$.Divisor', [Factor] decimal(23,8) '$.Factor', [DurationUnit] varchar(64) '$.DurationUnit', [Points] decimal(23,8) '$.Points', [DomainMin] decimal(23,8) '$.DomainMin', [ApplicableFlag] varchar(64) '$.ApplicableFlag');
INSERT dbo.cs_band SELECT @o,@p,@v,[ParameterCode],[BandId],[Lo],[IncludeLo],[Hi],[IncludeHi],[Symbol],[Award] FROM OPENJSON(@doc,'$.Bands') WITH ([ParameterCode] varchar(64) '$.ParameterCode', [BandId] int '$.BandId', [Lo] decimal(23,8) '$.Lo', [IncludeLo] bit '$.IncludeLo', [Hi] decimal(23,8) '$.Hi', [IncludeHi] bit '$.IncludeHi', [Symbol] varchar(64) '$.Symbol', [Award] decimal(23,8) '$.Award');
INSERT dbo.cs_grade SELECT @o,@p,@v,[Code],[Lo],[Hi],[IncludeHi],[LoanLimit],[Decision],[Risk] FROM OPENJSON(@doc,'$.Grades') WITH ([Code] varchar(64) '$.Code', [Lo] decimal(23,8) '$.Lo', [Hi] decimal(23,8) '$.Hi', [IncludeHi] bit '$.IncludeHi', [LoanLimit] decimal(23,8) '$.LoanLimit', [Decision] varchar(64) '$.Decision', [Risk] nvarchar(500) '$.Risk');
 UPDATE dbo.cs_version SET State='Retired' WHERE Org=@o AND Product=@p AND Ver=@live;
 UPDATE dbo.cs_version SET State='Published',PublishedUtc=SYSUTCDATETIME() WHERE Org=@o AND Product=@p AND Ver=@v;
 INSERT dbo.cs_config_snapshot(Org,Product,Ver,Digest) VALUES(@o,@p,@v,HASHBYTES('SHA2_256',@doc));
 INSERT dbo.cs_config_audit(Org,Product,Ver,Actor,EventKind,Document) VALUES(@o,@p,@v,@actor,'Publish',@doc);
 COMMIT;
END
GO
CREATE TRIGGER dbo.draft_only ON dbo.cs_version AFTER INSERT AS
BEGIN
 IF EXISTS(SELECT 1 FROM inserted WHERE State<>'Draft' OR PublishedUtc IS NOT NULL)
 THROW 51006,'Start from a draft',1;
END
GO
ALTER TABLE dbo.cs_evaluation_fact ADD CONSTRAINT CK_protected_fact CHECK(Raw IS NULL AND Typed IS NULL AND Provenance='sealed');
ALTER TABLE dbo.cs_evaluation_gate ADD CONSTRAINT CK_protected_gate CHECK(Observed IS NULL);
ALTER TABLE dbo.cs_evaluation_line ADD CONSTRAINT CK_protected_line CHECK(Computed IS NULL);
ALTER TABLE dbo.cs_evaluation ADD CONSTRAINT CK_decision CHECK(Decision IN ('DECLINE','REFER','INCOMPLETE','ELIGIBLE','AUTO_APPROVE','AUTO_APPROVE_CRM'));
ALTER TABLE dbo.cs_fact_source_binding ADD CONSTRAINT CK_binding_shape CHECK(
 ((WhenFact IS NULL AND WhenValue IS NULL) OR (WhenFact IS NOT NULL AND WhenValue IS NOT NULL)) AND
 ((Origin='ExternalApi' AND OperationCode IS NOT NULL AND JsonPath IS NOT NULL AND FieldCode IS NULL AND ConstantCode IS NULL) OR
 (Origin='RequestParam' AND FieldCode IS NOT NULL AND OperationCode IS NULL AND ConstantCode IS NULL) OR
 (Origin='SystemConfig' AND ConstantCode IS NOT NULL AND OperationCode IS NULL AND FieldCode IS NULL) OR
 (Origin='Calculative' AND ConstantCode IS NULL AND FieldCode IS NULL AND OperationCode IS NULL)));
GO
