/* ============================================================================
   AI_VIEW_CATALOG_SQL2016.sql -- the View Builder's catalogue ("index cards")
   for SQL Server 2016 SP1 or later, at ANY compatibility level.

   The same as AI_VIEW_CATALOG.sql (SQL Server 2017 or later), with three
   changes so it runs on SQL Server 2016 (15 Dec 2026):
     - STRING_SPLIT (needs level 130) -> dbo.CF_AI_VIEW_SPLIT, our own split;
       the rebuild stores each cleaned text before cutting it
     - STRING_AGG   (needs 2017)      -> words joined one word number at a time
                                         (the module list: FOR XML PATH)
     - CF_AI_VIEW_SEARCH is a step-by-step function (each step worked out once)
   Run the ONE file that fits the server. Both make the same tables and cards.
   To switch an installed database to the other file later, drop
   dbo.CF_AI_VIEW_SEARCH first (the two files make it in different kinds).
   A change to one file must be made in the other one too.
   ----------------------------------------------------------------------------
   The AI never reads the database itself. It reads these cards: one per table
   or view, one per column, plus the joins that already link them. The cards
   hold NAMES, plain-word captions and counts only, never data.

     AI_VIEW_CATALOG          one row per dbo table / view
     AI_VIEW_CATALOG_COL      one row per column (caption, type, key, sensitive;
                              a view's ROW ID and link fields for the map)
     AI_VIEW_WORD             the search words of each object (name tokens and
                              caption words), used by CF_AI_VIEW_SEARCH
     AI_VIEW_JOIN_HINT        which column links which objects:
                                FK   = a real foreign key
                                VIEW = seen in an existing view's JOIN / WHERE
                                       (filled by the JoinMiner program)
                                NAME = same key column name as a master table
     AI_VIEW_SENSITIVE_RULE   column-name patterns that count as sensitive
     AI_VIEW_WORD_RULE        our own short-form meanings (LEV = LEAVE); they
                              win over the framework glossary

     UP_AI_VIEW_CATALOG_BUILD rebuilds the cards (keeps the VIEW hints)
     CF_AI_VIEW_WORDS         LEV_APLN_DETL -> LEAVE APPLICATION DETAIL for one
                              name (the framework glossary DDM_GLOSSARY_TE);
                              the rebuild does the same for all names at once
     CF_AI_VIEW_SEARCH        words -> the best matching objects

   Needs SQL Server 2016 SP1 or later (CREATE OR ALTER), any compatibility
   level. Our own tables, none of them framework tables.
   First version 3 Dec 2026.
   ============================================================================ */
SET NOCOUNT ON;
GO

/* ---------------------------------------------------------------- 1. tables */
IF OBJECT_ID('dbo.AI_VIEW_SENSITIVE_RULE') IS NULL
CREATE TABLE dbo.AI_VIEW_SENSITIVE_RULE (
    PATTERN   NVARCHAR(60)  NOT NULL,          -- LIKE pattern on the column name
    REASON    NVARCHAR(60)  NOT NULL,
    TIME_LOG  DATETIME      NULL,
    USER_LOG  NVARCHAR(30)  NULL,
    CONSTRAINT PK_AI_VIEW_SENSITIVE_RULE PRIMARY KEY (PATTERN)
);
GO

IF OBJECT_ID('dbo.AI_VIEW_CATALOG') IS NULL
CREATE TABLE dbo.AI_VIEW_CATALOG (
    OBJ_NAME       NVARCHAR(128)  NOT NULL,
    OBJ_TYPE       NVARCHAR(5)    NOT NULL,    -- TABLE / VIEW
    CAPTION        NVARCHAR(300)  NULL,        -- plain words
    MDULE_IDS      NVARCHAR(2000) NULL,        -- modules the table belongs to (SC_MDULE_TBL)
    ROW_CNT        BIGINT         NULL,        -- tables only
    COL_CNT        INT            NOT NULL,
    HAS_COMP_CODE  BIT            NOT NULL,
    SENS_CNT       INT            NOT NULL,    -- sensitive columns
    IS_SECURE      BIT            NOT NULL,    -- SV_ view: carries the framework's data-access check
    IS_HISTORY     BIT            NOT NULL,    -- audit / archive / log / backup copies
    REF_CNT        INT            NOT NULL,    -- how many views, functions and procedures read it (popularity)
    BUILT_ON       DATETIME       NOT NULL,
    CONSTRAINT PK_AI_VIEW_CATALOG PRIMARY KEY (OBJ_NAME)
);
GO
IF COL_LENGTH('dbo.AI_VIEW_CATALOG', 'REF_CNT') IS NULL
    ALTER TABLE dbo.AI_VIEW_CATALOG ADD REF_CNT INT NOT NULL CONSTRAINT DF_AI_VIEW_CATALOG_REF_CNT DEFAULT 0;
GO
/* when its data last changed: MAX(TIME_LOG) of a table, the newest of its base tables for a view. An old module's
   tables (no change in years) look like the real thing by name; this tells them apart. */
IF COL_LENGTH('dbo.AI_VIEW_CATALOG', 'LAST_CHANGE') IS NULL
    ALTER TABLE dbo.AI_VIEW_CATALOG ADD LAST_CHANGE DATETIME NULL;
GO
/* a view's ROW ID table (17 Dec 2026): the table it is named after whose whole key it shows; its IS_ROW_ID columns are that
   key. NULL for a table and for a view without one (see the rebuild) */
IF COL_LENGTH('dbo.AI_VIEW_CATALOG', 'ROW_ID_FROM') IS NULL
    ALTER TABLE dbo.AI_VIEW_CATALOG ADD ROW_ID_FROM NVARCHAR(128) NULL;
GO

IF OBJECT_ID('dbo.AI_VIEW_CATALOG_COL') IS NULL
CREATE TABLE dbo.AI_VIEW_CATALOG_COL (
    OBJ_NAME      NVARCHAR(128) NOT NULL,
    COL_NAME      NVARCHAR(128) NOT NULL,
    COL_NO        INT           NOT NULL,
    CAPTION       NVARCHAR(300) NULL,
    DATA_TYPE     NVARCHAR(30)  NOT NULL,
    MAX_LEN       INT           NULL,          -- characters; -1 = MAX
    IS_KEY        BIT           NOT NULL,
    IS_SENSITIVE  BIT           NOT NULL,
    SENS_REASON   NVARCHAR(60)  NULL,
    CONSTRAINT PK_AI_VIEW_CATALOG_COL PRIMARY KEY (OBJ_NAME, COL_NAME)
);
GO
/* for the View Builder's map (17 Dec 2026), views only: IS_ROW_ID = one of the fields that together pick out one row of the
   view (its ROW ID); IS_LINK = the key of another table the view shows whole (EMPE_ID of EMPE_PROFILE). IS_KEY is unchanged:
   the AI's list of key columns */
IF COL_LENGTH('dbo.AI_VIEW_CATALOG_COL', 'IS_ROW_ID') IS NULL
    ALTER TABLE dbo.AI_VIEW_CATALOG_COL ADD IS_ROW_ID BIT NOT NULL CONSTRAINT DF_AI_VIEW_CATALOG_COL_IS_ROW_ID DEFAULT 0;
GO
IF COL_LENGTH('dbo.AI_VIEW_CATALOG_COL', 'IS_LINK') IS NULL
    ALTER TABLE dbo.AI_VIEW_CATALOG_COL ADD IS_LINK BIT NOT NULL CONSTRAINT DF_AI_VIEW_CATALOG_COL_IS_LINK DEFAULT 0;
GO

IF OBJECT_ID('dbo.AI_VIEW_WORD') IS NULL
BEGIN
    CREATE TABLE dbo.AI_VIEW_WORD (
        OBJ_NAME  NVARCHAR(128) NOT NULL,
        WORD      NVARCHAR(100) NOT NULL,
        KIND      NCHAR(1)      NOT NULL,      -- N = token of the object's own name, C = caption / column word
        CONSTRAINT PK_AI_VIEW_WORD PRIMARY KEY (OBJ_NAME, WORD)
    );
    CREATE INDEX IX_AI_VIEW_WORD_WORD ON dbo.AI_VIEW_WORD (WORD) INCLUDE (KIND);
END
GO

IF OBJECT_ID('dbo.AI_VIEW_JOIN_HINT') IS NULL
BEGIN
    CREATE TABLE dbo.AI_VIEW_JOIN_HINT (
        OBJ_A        NVARCHAR(100) NOT NULL,   -- names here are at most 65 characters long
        COL_A        NVARCHAR(100) NOT NULL,
        OBJ_B        NVARCHAR(100) NOT NULL,
        COL_B        NVARCHAR(100) NOT NULL,
        SRC          NVARCHAR(4)   NOT NULL,   -- FK / VIEW / NAME
        EVIDENCE     INT           NOT NULL,   -- FK 100, VIEW = number of views using it, NAME 1
        SAMPLE_VIEW  NVARCHAR(128) NULL,
        BUILT_ON     DATETIME      NOT NULL,
        CONSTRAINT PK_AI_VIEW_JOIN_HINT PRIMARY KEY (OBJ_A, COL_A, OBJ_B, COL_B, SRC)
    );
    CREATE INDEX IX_AI_VIEW_JOIN_HINT_B ON dbo.AI_VIEW_JOIN_HINT (OBJ_B);
END
GO

IF OBJECT_ID('dbo.AI_VIEW_WORD_RULE') IS NULL
CREATE TABLE dbo.AI_VIEW_WORD_RULE (
    TOK       NVARCHAR(60)  NOT NULL,          -- the short form as it appears in names
    WORDS     NVARCHAR(100) NOT NULL,          -- plain words
    TIME_LOG  DATETIME      NULL,
    USER_LOG  NVARCHAR(30)  NULL,
    CONSTRAINT PK_AI_VIEW_WORD_RULE PRIMARY KEY (TOK)
);
GO

IF OBJECT_ID('dbo.AI_VIEW_SYNONYM') IS NULL
CREATE TABLE dbo.AI_VIEW_SYNONYM (
    WORD      NVARCHAR(60)  NOT NULL,          -- an everyday word people use in an ask
    MEANS     NVARCHAR(200) NOT NULL,          -- the words and short forms the names use, space-separated
    TIME_LOG  DATETIME      NULL,
    USER_LOG  NVARCHAR(30)  NULL,
    CONSTRAINT PK_AI_VIEW_SYNONYM PRIMARY KEY (WORD)
);
GO

IF OBJECT_ID('dbo.AI_VIEW_PURPOSE') IS NULL
CREATE TABLE dbo.AI_VIEW_PURPOSE (
    OBJ_NAME  NVARCHAR(128) NOT NULL,          -- a table or view
    PURPOSE   NVARCHAR(300) NOT NULL,          -- what it holds, in plain words
    GRAIN     NVARCHAR(120) NULL,              -- "one row per employee and claim type"
    SCOPE     NVARCHAR(120) NULL,              -- "all claim types" / "medical claims only" / "not for balances"
    TIME_LOG  DATETIME      NULL,
    USER_LOG  NVARCHAR(30)  NULL,
    CONSTRAINT PK_AI_VIEW_PURPOSE PRIMARY KEY (OBJ_NAME)
);
GO
/* purpose lines can be long (a report view lists its columns): 1000 characters */
IF COL_LENGTH('dbo.AI_VIEW_PURPOSE', 'PURPOSE') < 2000
    ALTER TABLE dbo.AI_VIEW_PURPOSE ALTER COLUMN PURPOSE NVARCHAR(1000) NOT NULL;
GO
/* PREFER 1 = a good source (its purpose words help find it); 0 = a known trap, described so the agent avoids it (ranked down) */
IF COL_LENGTH('dbo.AI_VIEW_PURPOSE', 'PREFER') IS NULL
    ALTER TABLE dbo.AI_VIEW_PURPOSE ADD PREFER BIT NOT NULL CONSTRAINT DF_AI_VIEW_PURPOSE_PREFER DEFAULT 1;
GO

/* ------------------------------------------------- 2. sensitive-name rules */
MERGE dbo.AI_VIEW_SENSITIVE_RULE AS t
USING (VALUES
    (N'%NRIC%',      N'identity number'),
    (N'%PASSPORT%',  N'identity number'),
    (N'%PASSPOT%',   N'identity number'),      -- 4 Dec: MecWise spells passport PASSPOT (PASSPOT_NO)
    (N'%PASS_NO%',   N'identity number'),      -- employment / dependant pass numbers (EMPT_PASS_NO)
    (N'%PMT_NO%',    N'identity number'),      -- work permit number (WK_PMT_NO)
    (N'%PERMIT_NO%', N'identity number'),
    (N'%PERMIT_NUMBER%', N'identity number'),
    (N'%FIN_NO%',    N'identity number'),
    (N'%IC_NO%',     N'identity number'),
    (N'%BANK%',      N'bank details'),
    (N'%ACCT_NO%',   N'bank details'),
    (N'%SAL',        N'pay'),
    (N'%SAL_%',      N'pay'),
    (N'SAL_%',       N'pay'),
    (N'%SALARY%',    N'pay'),
    (N'%WAGE%',      N'pay'),
    (N'%GROSS%',     N'pay'),
    (N'%NET_PAY%',   N'pay'),
    (N'%MVC%',       N'pay'),
    (N'%ALLOW%',     N'pay'),
    (N'%BONUS%',     N'pay'),
    (N'%CPF%',       N'pay'),
    (N'%BASIC%',     N'pay'),                  -- 4 Dec: basic pay (BASIC_600100, MONTHLY_BASIC...)
    (N'%OVERTIME%',  N'pay'),
    (N'%TOTAL_COST%', N'pay'),
    (N'SDF',         N'pay'),                  -- skills development levy per employee
    (N'FWL',         N'pay'),                  -- foreign worker levy per employee
    (N'%EMAIL%',     N'contact details'),
    (N'%MOBILE%',    N'contact details'),
    (N'%PHONE%',     N'contact details'),
    (N'%TEL_NO%',    N'contact details'),
    (N'%HP_NO%',     N'contact details'),
    (N'%ADDR%',      N'home address'),
    (N'%POSTAL%',    N'home address'),
    (N'%BIRTH%',     N'date of birth'),
    (N'%DOB%',       N'date of birth'),
    (N'%MEDICAL%',   N'medical'),
    (N'%RELIGION%',  N'personal'),
    (N'%RACE%',      N'personal'),
    (N'%MARITAL%',   N'personal'),
    (N'%PASSWORD%',  N'secret'),
    (N'%PWD%',       N'secret'),
    (N'%PIN_NO%',    N'secret')
) AS s (PATTERN, REASON)
ON t.PATTERN = s.PATTERN
WHEN NOT MATCHED THEN INSERT (PATTERN, REASON, TIME_LOG, USER_LOG) VALUES (s.PATTERN, s.REASON, GETDATE(), SYSTEM_USER);
GO

/* ------------------------------------------- 2b. our own short forms */
MERGE dbo.AI_VIEW_WORD_RULE AS t
USING (VALUES
    (N'LEV', N'LEAVE'), (N'LEAV', N'LEAVE'), (N'APLN', N'APPLICATION'), (N'APLNS', N'APPLICATIONS'),
    (N'EMPE', N'EMPLOYEE'), (N'EMPES', N'EMPLOYEES'), (N'STAFF', N'STAFF EMPLOYEE'),
    (N'ETLMT', N'ENTITLEMENT'), (N'BAL', N'BALANCE'), (N'UTD', N'USED TO DATE'), (N'ETD', N'EARNED TO DATE'),
    (N'YR', N'YEAR'), (N'CURR', N'CURRENT'), (N'PREV', N'PREVIOUS'), (N'SUM', N'SUMMARY'), (N'DETL', N'DETAIL'),
    (N'DTL', N'DETAIL'), (N'HDR', N'HEADER'), (N'TRNS', N'TRANSACTION'), (N'TRN', N'TRANSACTION'),
    (N'APVR', N'APPROVER'), (N'APRV', N'APPROVAL'), (N'APRVD', N'APPROVED'), (N'PEND', N'PENDING'),
    (N'REJ', N'REJECTED'), (N'CANC', N'CANCELLED'), (N'STS', N'STATUS'), (N'STAT', N'STATUS'),
    (N'PGRS', N'PROGRESSION'), (N'MGT', N'MANAGEMENT'), (N'SAL', N'SALARY'), (N'BASC', N'BASIC'),
    (N'MVC', N'MVC VARIABLE SALARY'), (N'ALLOW', N'ALLOWANCE'), (N'DEDN', N'DEDUCTION'), (N'OT', N'OVERTIME'),
    (N'CLM', N'CLAIM'), (N'CLMS', N'CLAIMS'), (N'TMS', N'TIME MANAGEMENT ATTENDANCE'), (N'ATTN', N'ATTENDANCE'),
    (N'PAYR', N'PAYROLL'), (N'PAY', N'PAY PAYROLL'), (N'PRFM', N'PERFORMANCE APPRAISAL'), (N'APPRS', N'APPRAISAL'),
    (N'TRG', N'TRAINING'), (N'TRNG', N'TRAINING'), (N'OBRD', N'ONBOARDING OFFBOARDING'), (N'DECL', N'DECLARATION'),
    (N'TRVL', N'TRAVEL'), (N'RECU', N'RECRUITMENT'), (N'ITVW', N'INTERVIEW'), (N'CAND', N'CANDIDATE'),
    (N'ORG', N'ORGANISATION'), (N'DEPT', N'DEPARTMENT'), (N'POS', N'POSITION'), (N'DESIG', N'DESIGNATION'),
    (N'GRD', N'GRADE'), (N'MF', N'MASTER FILE SETUP'), (N'SCHM', N'SCHEME'), (N'SCH', N'SCHEME SCHEDULE'),
    (N'SCHDL', N'SCHEDULE'), (N'MDULE', N'MODULE'), (N'ACES', N'ACCESS'), (N'SC', N'SECURITY'),
    (N'COMP', N'COMPANY'), (N'CO', N'COMPANY'), (N'CTY', N'COUNTRY'), (N'CCY', N'CURRENCY'), (N'AMT', N'AMOUNT'),
    (N'QTY', N'QUANTITY'), (N'NO', N'NUMBER'), (N'CNT', N'COUNT'), (N'DT', N'DATE'), (N'FR', N'FROM'),
    (N'EFF', N'EFFECTIVE'), (N'EXP', N'EXPIRY'), (N'IND', N'INDICATOR FLAG'), (N'FLG', N'FLAG'),
    (N'DOB', N'DATE OF BIRTH BIRTHDAY'), (N'BIRTH', N'BIRTH BIRTHDAY'), (N'NRIC', N'NRIC IDENTITY NUMBER'),
    (N'ADDR', N'ADDRESS'), (N'TEL', N'TELEPHONE PHONE'), (N'HP', N'MOBILE PHONE'), (N'EMAIL', N'EMAIL'),
    (N'BANK', N'BANK'), (N'AC', N'ACCOUNT'), (N'ACCT', N'ACCOUNT'), (N'CPF', N'CPF CONTRIBUTION'),
    (N'IR8A', N'IR8A TAX IRAS'), (N'IR21', N'IR21 TAX IRAS'), (N'TAX', N'TAX'), (N'KPI', N'KPI TARGET'),
    (N'WF', N'WORKFLOW'), (N'RTE', N'ROUTE'), (N'NOTI', N'NOTIFICATION'), (N'MSG', N'MESSAGE'),
    (N'MED', N'MEDICAL'), (N'MC', N'MEDICAL CERTIFICATE'), (N'HOSP', N'HOSPITALISATION'),
    (N'RESIGN', N'RESIGNATION'), (N'TERM', N'TERMINATION'), (N'CONF', N'CONFIRMATION'), (N'PROB', N'PROBATION'),
    (N'CONTR', N'CONTRACT'), (N'SRVC', N'SERVICE'), (N'SVC', N'SERVICE'), (N'PRJ', N'PROJECT'), (N'PROJ', N'PROJECT'),
    (N'RPT', N'REPORT'), (N'RV', N'REPORT VIEW'), (N'QV', N'QUERY VIEW'), (N'BV', N'VIEW'), (N'SV', N'SECURE VIEW')
) AS s (TOK, WORDS)
ON t.TOK = s.TOK
WHEN NOT MATCHED THEN INSERT (TOK, WORDS, TIME_LOG, USER_LOG) VALUES (s.TOK, s.WORDS, GETDATE(), SYSTEM_USER);
GO

/* ------------------------------------------- 2c. everyday words -> the words the names use */
MERGE dbo.AI_VIEW_SYNONYM AS t
USING (VALUES
    (N'STAFF', N'EMPLOYEE EMPE'), (N'WORKER', N'EMPLOYEE EMPE'), (N'PEOPLE', N'EMPLOYEE EMPE'), (N'PERSON', N'EMPLOYEE EMPE'),
    (N'HEADCOUNT', N'EMPLOYEE EMPE PROFILE'), (N'EMPLOYEE', N'EMPE'), (N'EMPLOYEES', N'EMPE'),
    (N'JOINER', N'JOIN JOINED HIRE ONBOARD COMMENCING'), (N'JOINERS', N'JOIN JOINED HIRE ONBOARD COMMENCING'), (N'HIRE', N'JOIN JOINED ONBOARD'), (N'HIRED', N'JOIN JOINED ONBOARD'),
    (N'NEWCOMER', N'JOIN JOINED ONBOARD'), (N'JOINED', N'JOIN JOINED COMMENCING'), (N'ONBOARDING', N'ONBOARD OBRD'),
    (N'RESIGNED', N'RESIGN CESSATION LEFT TERMINATION INACTIVE'), (N'RESIGNATION', N'RESIGN CESSATION LEFT TERMINATION'),
    (N'LEAVER', N'RESIGN CESSATION LEFT'), (N'LEAVERS', N'RESIGN CESSATION LEFT'), (N'QUIT', N'RESIGN CESSATION LEFT'),
    (N'TERMINATED', N'TERMINATION CESSATION LEFT'), (N'EXIT', N'CESSATION OFFBOARD RESIGN'),
    (N'BOSS', N'APPROVER APVR SUPERVISOR SPVR MANAGER HOD'), (N'MANAGER', N'APPROVER APVR SUPERVISOR SPVR HOD MGR'),
    (N'SUPERVISOR', N'SPVR APPROVER APVR'), (N'HEAD', N'HOD HEAD'), (N'APPROVER', N'APVR APPROVER'),
    (N'DEPARTMENT', N'DEPT ORG UNIT'), (N'DEPARTMENTS', N'DEPT ORG UNIT'), (N'DIVISION', N'DIV ORG UNIT'),
    (N'ORGANISATION', N'ORG'), (N'ORGANIZATION', N'ORG'), (N'UNIT', N'ORG UNIT'), (N'COMPANY', N'COMP'),
    (N'POSITION', N'POS'), (N'POSITIONS', N'POS'), (N'JOB', N'POS APPT'), (N'TITLE', N'DESIG DESIGNATION APPT'),
    (N'GRADE', N'GRD GRADE SAL SCHEME'), (N'RANK', N'RANK GRD'),
    (N'SALARY', N'SAL PAY'), (N'SALARIES', N'SAL PAY'), (N'PAYSLIP', N'PAYROLL PYMT PAYMENT'), (N'PAYSLIPS', N'PAYROLL PYMT PAYMENT'),
    (N'WAGES', N'SAL PAY WAGE'), (N'PAYMENT', N'PYMT'), (N'PAYMENTS', N'PYMT'), (N'CONTRIBUTION', N'CPF'), (N'CONTRIBUTIONS', N'CPF'),
    (N'TODAY', N'CURR CURRENT'), (N'NOW', N'CURR CURRENT'), (N'CURRENT', N'CURR'), (N'LATEST', N'CURR LAST'),
    (N'CLOCK', N'INOUT ATTENDANCE TIMESHEET ATT'), (N'PUNCH', N'INOUT ATTENDANCE TIMESHEET'), (N'ATTENDANCE', N'ATT ATTN TMS'),
    (N'TIMESHEET', N'TMS'), (N'ROSTER', N'ROSTER SCHDL SHIFT'), (N'SHIFT', N'SHFT SCHDL'),
    (N'BIRTHDAY', N'BIRTH DOB'), (N'BIRTHDAYS', N'BIRTH DOB'), (N'AGE', N'BIRTH DOB'),
    (N'PHONE', N'MOBILE TEL HP'), (N'ADDRESS', N'ADDR'), (N'EMAIL', N'EMAIL'), (N'CONTACT', N'TEL MOBILE EMAIL ADDR'),
    (N'IDENTITY', N'NRIC FIN PASSPORT'), (N'IC', N'NRIC'),
    (N'MEDICAL', N'MED MC MEDICAL'), (N'CLAIM', N'CLM'), (N'CLAIMS', N'CLM'), (N'TRANSPORT', N'TPT'), (N'TAXI', N'TPT'),
    (N'TRAVEL', N'TRVL'), (N'FLIGHT', N'FLIGHT TRVL'), (N'EXPENSE', N'CLM'), (N'EXPENSES', N'CLM'), (N'REIMBURSEMENT', N'CLM'),
    (N'TRAINING', N'TRG TRNG'), (N'COURSE', N'TRG COURSE'), (N'COURSES', N'TRG COURSE'), (N'NOMINATION', N'NOM'),
    (N'APPRAISAL', N'PRFM REVW APPRS'), (N'APPRAISALS', N'PRFM REVW APPRS'), (N'REVIEW', N'REVW'), (N'SCORE', N'RATING SCORE RANK'),
    (N'PERFORMANCE', N'PRFM'), (N'KPI', N'KPI'),
    (N'PENDING', N'PEND'), (N'WAITING', N'PEND'), (N'APPROVAL', N'APRV'), (N'APPROVED', N'APRV'), (N'REJECTED', N'REJ'),
    (N'CANCELLED', N'CANC'), (N'STATUS', N'STS STAT'),
    (N'WORKFLOW', N'WF'), (N'REQUEST', N'REQ'), (N'REQUESTS', N'REQ'), (N'NOTIFICATION', N'NOTI'),
    (N'LEAVE', N'LEV LEAV'), (N'LEAVES', N'LEV LEAV'), (N'HOLIDAY', N'VACATION HOLIDAY'), (N'HOLIDAYS', N'VACATION HOLIDAY'),
    (N'ENTITLEMENT', N'ETLMT'), (N'BALANCE', N'BAL'), (N'APPLICATION', N'APLN'), (N'APPLICATIONS', N'APLN'),
    (N'OVERTIME', N'OT'), (N'ALLOWANCE', N'ALLOW'), (N'DEDUCTION', N'DEDN'), (N'BONUS', N'BONUS'),
    (N'BANK', N'BANK'), (N'ACCOUNT', N'AC ACCT'), (N'TAX', N'IR8A IR21 TAX'), (N'IRAS', N'IR8A IR21'),
    (N'SETUP', N'MF'), (N'MASTER', N'MF'), (N'TYPE', N'TYPE'), (N'SCHEME', N'SCHM SCHEME'),
    (N'DETAIL', N'DETL DTL'), (N'DETAILS', N'DETL DTL'), (N'SUMMARY', N'SUM'), (N'HISTORY', N'HIST TRNS'),
    (N'MONTH', N'MONTH MTH PERD PERIOD'), (N'MONTHLY', N'MTH PERD'), (N'YEAR', N'YR'), (N'YEARLY', N'YR ANNUAL'),
    (N'DATE', N'DATE DT'), (N'NUMBER', N'NO NUM'), (N'AMOUNT', N'AMT'), (N'HOURS', N'HRS HOUR'), (N'DAYS', N'DAY'),
    (N'COST', N'COST AMT'), (N'BUDGET', N'BUDGET'), (N'PROJECT', N'PROJ PRJ'),
    (N'CANDIDATE', N'CAND RECRUIT APPLICANT'), (N'RECRUITMENT', N'RECU RECRUIT'), (N'INTERVIEW', N'ITVW'),
    (N'CONFIRMATION', N'CONF'), (N'PROBATION', N'PROB'), (N'CONTRACT', N'CONTR'), (N'PROMOTION', N'PGRS PROMO'),
    (N'TRANSFER', N'PGRS TRANSFER'), (N'INCREMENT', N'PGRS INCR SAL'), (N'MOVEMENT', N'PGRS TRNS'),
    (N'DECLARATION', N'DECL'), (N'SECURITY', N'SC'), (N'USER', N'USER'), (N'ACCESS', N'ACES ACCESS'),
    (N'MOBILE', N'MOBILE HP'), (N'VEHICLE', N'VEH CAR'), (N'PARKING', N'PARK'), (N'LOAN', N'LN LOAN'), (N'LOANS', N'LN LOAN'),
    (N'SPOUSE', N'SPOUSE FAMILY'), (N'CHILD', N'CHILD FAMILY DEPENDANT'), (N'CHILDREN', N'CHILD FAMILY DEPENDANT'), (N'FAMILY', N'FAMILY DEPENDANT'),
    (N'EDUCATION', N'EDU QUAL'), (N'QUALIFICATION', N'QUAL EDU'), (N'SKILL', N'SKILL CMPETNC COMPETENCY'), (N'SKILLS', N'SKILL CMPETNC COMPETENCY'),
    (N'AWARD', N'AWRD'), (N'AWARDS', N'AWRD'), (N'DISCIPLINE', N'DISC'), (N'WARNING', N'DISC WARN'),
    (N'INSURANCE', N'INS'), (N'BENEFIT', N'BENEFIT FLEXI'), (N'BENEFITS', N'BENEFIT FLEXI'),
    (N'HOSPITAL', N'HOSP'), (N'DOCTOR', N'MED CLINIC'), (N'CLINIC', N'CLINIC MED'),
    (N'OFFICE', N'ORG UNIT LOC'), (N'LOCATION', N'LOC'), (N'BRANCH', N'LOC ORG UNIT'), (N'COUNTRY', N'CTY'), (N'NATIONALITY', N'NATIONALITY CTY'),
    (N'GENDER', N'SEX GENDER'), (N'RACE', N'RACE'), (N'RELIGION', N'RELIGION'), (N'MARITAL', N'MARITAL')
) AS s (WORD, MEANS)
ON t.WORD = s.WORD
WHEN MATCHED AND t.MEANS <> s.MEANS THEN UPDATE SET MEANS = s.MEANS, TIME_LOG = GETDATE(), USER_LOG = SYSTEM_USER
WHEN NOT MATCHED THEN INSERT (WORD, MEANS, TIME_LOG, USER_LOG) VALUES (s.WORD, s.MEANS, GETDATE(), SYSTEM_USER);
GO

/* ------------------------------------------- 2d. purpose lines: what the important views hold
   Written by people (or drafted by the AI and approved). A card with a purpose line is curated:
   the agent trusts it over name matching, and the search ranks it higher. First rows 3 Dec 2026
   from the first two real test cases (leave balance, claim balance). */
MERGE dbo.AI_VIEW_PURPOSE AS t
USING (VALUES
    (N'SV_LEV_EMPE_ETLMT_DETL_DESC', N'Leave entitlement, used to date and balance per employee, leave type and leave year (CURR_YR_LEAV_AMT, LEAV_UTD, LEAV_BAL_YR, LEAV_BAL_ETD); filter LEAV_TYPE by code and the current period on POST_YR_FR/POST_YR_TO', N'one row per employee, leave type and leave year', N'all leave types'),
    /* 7 Dec: corrected - it holds EVERY leave year (8 years, 8,867 rows for 8,689 employee + type + year in the test company), not the latest only */
    (N'BV_LEV_EMPE_ETLMT_APLN_SUM',  N'Leave entitlement and approved applications totalled per employee, leave type and leave year (POST_YR_FR / POST_YR_TO) - ALL leave years, not only the latest: for this year filter CURRENT PERIOD on POST_YR_FR / POST_YR_TO', N'one row per employee, leave type and leave year (a few repeat)', N'all leave types'),
    (N'RV_LEV_EMPE_REC',             N'The employee leave record report: every leave type of the employee''s scheme per leave year, types with nothing used included, with EMPE_NAME, ORG_UNIT_CODE / ORG_UNIT_DESC, LEAV_SCHM, posting date RSRV_DATE_1, brought forward BF_AMT, forfeited BF_FORFEIT, full-year entitlement FULL_YR_ETLMT, entitlement CURR_YR_LEAV_AMT, earned LEAV_ETD, adjusted LEAV_ADJ, used LEAV_UTD, balance for the year LEAV_BAL_YR, balance earned so far LEAV_BAL_ETD, next-year leave approved RSRV_NUM_1; current year = CURRENT PERIOD on POST_YR_FR / POST_YR_TO', N'one row per employee, leave type and leave year', N'all leave types, all employees'),
    (N'RV_LEV_EMPE_REC_BAL',         N'The leave record with used days recomputed from approved applications: EMPE_NAME, LEAV_SCHM, POSTING_DATE, BF_AMT, BF_FORFEIT, CURR_YR_LEAV_AMT, LEAV_ETD, LEAV_ADJ, LEAV_UTD, LEAV_BAL_YR, LEAV_BAL_ETD, booked in next year LEAV_USED_NY, every leave type included; no org unit (RV_LEV_EMPE_REC has it)', N'one row per employee, leave type and leave year', N'all leave types, all employees'),
    (N'SV_LEV_APRV_EMPE_ETLMT',      N'Leave entitlements joined to each employee''s leave APPROVER, for approver screens: repeats per approver, and employees without an approval route are missing', N'one row per employee, leave type and approver', N'approver screens only'),
    (N'SV_LEV_APRV_EMPE_ETLMT_ACES', N'Leave entitlements joined to heads of department (approver access), for approver screens: not a list of all employees', N'one row per employee, leave type and approver', N'approver screens only'),
    (N'SV_LEV_APRV_EMPE_ETLMT_ESS',  N'Leave entitlements per approver for self-service screens: not a list of all employees', N'one row per employee, leave type and approver', N'approver screens only'),
    /* 7 Dec: corrected - it is NOT one row per application (10,376 rows against 1,055 applications in the test company) */
    (N'SV_LEV_APLN_PEND_USED_EMPE',  N'Leave entitlement per employee, leave type and entitlement period (EFF_DATE_FR / EFF_DATE_TO, POST_YR_FR) with the used and pending figures; APLN_BAL is the balance left for applying (pending leave deducted). Not a list of applications (that is SV_LEV_APLN) and not the balance report (RV_LEV_EMPE_REC)', N'one row per employee, leave type and entitlement period (some repeat)', N'not for balances, not for applications'),
    (N'QV_CLM_TRNS_CLM_TYPE_BAL',    N'Claim yearly limit (STAFF_ETLMT), claimed so far (EMPE_CLM_AMT), waiting for approval (EMPE_CLM_PEND) and balance left (STAFF_BALANCE) per employee and claim type, with the period POST_YR_FR/POST_YR_TO', N'one row per employee and claim type', N'all claim types'),
    (N'QV_CLM_CAT_BAL', N'Claim limit, claimed, pending and balance per employee, scheme, claim category, claim group and entitlement type for the current claim year; the limit STAFF_ETLMT and balance STAFF_BALANCE are 0 when the claim type has no claim group (most rows in the test company)', N'one row per employee, scheme, claim category, claim group and entitlement type', N'current claim year, all claim types'),
    (N'SV_CLM_EMPE_ETLMT_DETL_DESC', N'Claim entitlement setup per employee, claim type and period with the claimed amount and balance; no pending amount', N'one row per employee, claim type and period', N'all claim types'),
    (N'SV_MED_EntitAndBalance_Use',  N'Medical claim entitlement, claimed, pending and balance', N'one row per employee and medical claim type', N'medical claims only'),
    (N'SV_CLM_TRNS_MED_USED_PEND', N'Medical claim lines with the used and pending amounts - only lines with status 2, 3 or 9 and an allowed amount (drafts, rejected and withdrawn left out)', N'one row per medical claim line (status 2, 3 or 9)', N'medical claims only'),
    (N'SV_LEV_EMPE_PROFILE',         N'Employee master record for leave: the same as SV_EMPE_PROFILE plus EMPE_NAME', N'one row per employee', N'all employees'),
    (N'SV_PGRS_MGT_SAL_CURR', N'Current progression record per employee: department ORG_UNIT (DEPT_CODE is a document key, not the department), appointment APPT_CODE, designation DESN_CODE / DESN_TITLE, scheme SCH_OF_SRVC, salary BASC_SAL, joined date CMMC_DATE, confirmation date CONF_DATE, review / probation end date EXT_DATE, last day of service END_DATE. It also holds leavers (END_DATE set): current staff are the employees with no end date on SV_EMPE_PROFILE (EMPE_END_DATE blank) - join this view on EMPE_ID for their department and position', N'one row per employee', N'each employee''s current record, leavers included'),
    /* 3 Dec, from the ten-case round */
    /* 7 Dec: corrected - it repeats applications (401 rows for 295 in the test company) and holds cancellations with negative days: a trap for lists and totals */
    (N'RV_LEV_APLN_PEND_APRV', N'The approvers'' report of leave applications AND cancellations waiting for approval (LV_APLN_DATE, TO_DATE, LEAV_DAYS, ROUTING_STS): an application can repeat on several rows and cancellations show negative days. Not for a list or a count of waiting applications: use SV_LEV_APLN with CIRCULATE_STS = 2 and LEAV_STS = ''NORMAL'' (pending approval)', N'several rows per pending application, cancellations included', N'approver report - not for lists or totals'),
    (N'CLM_TRNS_MEDICAL',            N'Medical claims, the header: claim date (TRNS_DATE), employee, claimed (CLM_AMT) and approved (ALWD_CLM_AMT) totals, status', N'one row per medical claim', N'medical claims, current module'),
    (N'CLM_TRNS_MEDICAL_DETL',       N'Medical claim lines: treatment date, patient, clinic (CLNC_NAME), claimed (CLM_AMT) and approved (ALWD_CLM_AMT) amounts; join CLM_TRNS_MEDICAL on COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO for the claim date and status', N'one row per claim line', N'medical claims, current module'),
    (N'SV_CL_CLM_TRNS_MED',          N'Medical claims of the OLD CL claims module (a few rows, last used 2020); the current medical claims are CLM_TRNS_MEDICAL and CLM_TRNS_MEDICAL_DETL', N'one row per claim line', N'old module, not in use'),
    (N'SV_TRG_APPL_NOM',             N'Training applications (nominations): EMPE_ID is the employee who applied; course (COURS_DESC), dates, hours (DUR_IN_HRS), fee and total cost', N'one row per training application', N'all courses'),
    (N'SV_TRG_APPL_NOM_ATTEND_NOM', N'Training attendees with their course: EMPE_ID and EMPE_NAME are the ATTENDEE; NOM_ID and NOM_NAME are the person who applied (often someone else); course, dates, hours, fee. A few rows repeat (634 rows for 605 attendee lines in the test company) and the application''s fee repeats on each attendee: total fees from SV_TRG_APPL_NOM', N'about one row per attendee per course (a few repeat)', N'all courses'),
    (N'SV_PAYR_PYMT_EMPE_DTL', N'Payroll lines per employee per pay run with PAY_YR, PAY_MTH, finalised flag FINAL_IND (COM) and amount paid AMT_PD. Some employee-runs have copied lines, so totals double count, and the wage and CPF totals (TOT_OW, TOT_AW, TOT_EMPE_CPF, TOT_EMPR_CPF = TOTAL CPF incl. the employee share) are filled only from 2025. For pay per employee per run and monthly totals use RV_PAYR_PYMT_LISTING_BY_GRP', N'about one row per employee per pay run (some copied lines)', N'all pay runs'),
    (N'SV_TMS_TIMESHEET_TOT_OT_HRS', N'Overtime per employee and month, but only from the 1st of LAST month (this year''s weeks), and TOT_OT_HRS holds MINUTES: empty when there is no recent timesheet. For overtime of any period sum OT1_MINS to OT3_MINS of SV_TMS_TIMESHEET', N'one row per employee and month (last month onward)', N'recent months only - minutes, not hours'),
    (N'SV_PRFM_REVW_EMPE_ALL', N'Appraisal reviews with the employee name (FAM_NAME): appraisal type ACTN_CODE, review period, year RSRV_NUM_1, reporting officer, status APR_STS; the score and grade columns are often empty. DEPT_CODE is a document key (one value), not the department, and ORG_UNIT is empty: for the department join SV_PGRS_MGT_SAL_CURR on EMPE_ID (ORG_UNIT)', N'one row per review', N'all reviews'),
    (N'SV_ORG_STAFF_STRENGTH',       N'Establishment per organisation unit: approved posts, actual staff and vacancies from the establishment setup (not counted from employee records)', N'one row per organisation unit', N'establishment setup'),
    /* 4 Dec */
    (N'SV_CLM_TRNS_MED',             N'Medical claim lines of the current module with clinic (CLNC_NAME), treatment date, claimed and approved amounts and status CLM_STS - INCLUDING unsubmitted drafts (CLM_STS 0 = new)', N'one row per claim line', N'medical claims, all statuses'),
    (N'RV_CLM_TRNS_MED',             N'Medical claim lines for listing reports: only SUBMITTED claims (CLM_STS not 0), with status description, payment month and approver', N'one row per claim line', N'medical claims, submitted only'),
    (N'SV_MF_DEFA',                  N'MecWise general code table: one code list per FIELD_NAME (TYPE_CODE = TYPE_DESC), e.g. MF-CIRCULATE-STS = the status of applications and claims; read it with the CodeList tool, not as a view source', N'one row per code', N'code lists'),
    (N'LEV_MF_VACATION',             N'Public holidays (VCTN_DATE, VCTN_DESC, VCTN_YR) set up PER LEAVE SCHEME: each holiday repeats once per scheme (LEAV_SCHM). For one row per holiday group by VCTN_DATE and VCTN_DESC with a COUNT of the schemes, or filter one LEAV_SCHM', N'one row per leave scheme and holiday', N'holiday setup'),
    /* 4 Dec, from the ten random cases */
    (N'SV_EMPE_BANK',                N'Employees'' bank accounts: BANK_CODE, BANK_BR (branch), BANK_AC (account number), EMPE_ACT_NAME (name on the account), PYMT_PC (share of pay); an employee may have more than one account (SRL_NO)', N'one row per employee bank account', N'current bank details'),
    (N'RV_PAYR_PYMT_BCC', N'Salary payment listing by bank, cheque or cash (PAYR_TYPE B / C / Q) per payroll payment run, with the employee profile - repeats per run. Not the list of employees'' accounts (that is SV_EMPE_BANK), and no pay items (no overtime amounts)', N'about one row per employee per pay run (copied pay lines repeat)', N'payroll bank file'),
    (N'SV_WF_REQUEST', N'Workflow requests: APP_ID = the kind of request, SUBMIT_ID = who submitted, REQ_ON = when, CURR_RECIP_ID = who it is waiting on, WF_STATE = PEND (waiting for action), CPLT (completed), TERM (terminated), WIHD (withdrawn), CLSD (closed), also NOTY; the steps and approvers of each request are in SV_WF_ROUTING_LIST', N'one row per request', N'all states - filter WF_STATE = PEND for waiting'),
    (N'WF_REQUEST', N'Workflow requests (the table behind SV_WF_REQUEST): APP_ID kind, SUBMIT_ID submitter, REQ_ON submitted on, CURR_RECIP_ID waiting on, WF_STATE PEND / CPLT / TERM / WIHD / CLSD / NOTY', N'one row per request', N'all states - filter WF_STATE = PEND for waiting'),
    (N'SV_EMPE_RELATION',            N'Employees'' family members and other relations: REL_CODE (WIFE, HUS, SON, DAU, BRO, SIS...), REL_FAM_NAME and REL_GIVE_NAME, BIRTH_DATE, contact details', N'one row per relation', N'ALL relations - filter REL_CODE: spouse = WIFE, HUS; children = SON, DAU'),
    (N'SV_EMPE_NEXT_OF_KIN',         N'Employees'' family members and next of kin with the relation''s description (REL_DESC): REL_CODE (WIFE, HUS, SON, DAU, BRO, SIS...), names, BIRTH_DATE', N'one row per relation', N'ALL relations - filter REL_CODE: spouse = WIFE, HUS; children = SON, DAU'),
    (N'CLM_TRNS_TPT',                N'Transport claims, the header: claim date TRNS_DATE, employee, claimed CLM_AMT and approved ALWD_CLM_AMT, status CLM_STS', N'one row per transport claim', N'transport claims, current module'),
    (N'SV_CLM_TRNS_TPT_DETL',        N'Transport claim trip lines (from, to, mileage, amounts). The claim date is on the header CLM_TRNS_TPT (TRNS_DATE): join on COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO', N'one row per trip line', N'transport claims, current module'),
    (N'SV_EMPE_NEW_HIRE_LIST_SB',    N'A customer-specific new-hire list (a subset, slow). For joiners use SV_PGRS_MGT_SAL_CURR with CMMC_DATE (joined date)', N'one row per new hire', N'customer-specific subset'),
    (N'SV_TMS_TIMESHEET_BRWS_PUB_WHOD3jas', N'A timesheet browse variant with a non-standard name (slow); for days off see LEV_MF_VACATION', N'one row per timesheet day', N'non-standard variant'),
    /* 4 Dec, from the colleague's ten report prompts (checked against the data, company SDA) */
    (N'SV_ORG_UNIT_DESC',            N'Department (organisation unit) NAMES with exactly one row per ORG_UNIT_CODE: join it on ORG_UNIT_CODE to add the department name to employee lists without repeating anyone', N'one row per organisation unit', N'all units'),
    (N'SV_ORG_UNIT',                 N'Organisation units with their cost centres (COST_CTR_CODE): one row per unit AND cost centre, and a few units have several (397 rows, 389 codes) - a join on ORG_UNIT_CODE alone repeats some employees. For the department NAME use SV_ORG_UNIT_DESC', N'one row per organisation unit and cost centre', N'all units'),
    (N'SV_EMPE_PROFILE', N'Employee master record, current and past employees: names, personal details, citizenship EMPE_CITZS, work passes (WK_PMT_NO / WK_PMT_EXPY work permit, EMPT_PASS_NO / EMPT_PASS_EXPY employment pass, PERM_RES_DATE / PERM_EXPY_DATE permanent residence), joined date EMPE_CMMC_DATE, leaving date EMPE_END_DATE (blank = still employed), reason for leaving REAS_FOR_LEAVG (often empty); EMPT_STS is an include-in-headcount flag, not the employment status; no department, position or salary (those are on SV_PGRS_MGT_SAL_CURR). Leavers = EMPE_END_DATE IS NOT NULL', N'one row per employee', N'all employees, current and past'),
    (N'SV_RP_EMPE_ALL_AWRD_LEFT_SVC', N'Employees'' AWARDS (long service and others) with profile details - a 1999 report view: NOT a list of leavers. For leavers use SV_EMPE_PROFILE (EMPE_END_DATE set; RS actions on SV_PGRS_MGT_SAL for resignations)', N'one row per employee award', N'awards only'),
    (N'SV_RP_EMPE_PROFILE_PGRS_ALL', N'Employee profile with each employee''s LATEST progression record only - not the history (a few employees have two records on the same latest date). For promotions, transfers, increments and other history use SV_PGRS_MGT_SAL (one row per action); for hires SV_EMPE_PROFILE (EMPE_CMMC_DATE) or SV_PGRS_MGT_SAL_CURR (CMMC_DATE)', N'about one row per employee (the latest record)', N'latest record per employee'),
    (N'RV_PAYR_COST_ANALYSIS_SB',    N'A customer-specific monthly payroll cost analysis (2010): one row per pay run and cost centre with one column per pay code - it has NO employee column. Never join it to employee pay lines (the totals multiply); for pay per employee per pay run use SV_PAYR_PYMT_EMPE_DTL', N'one row per pay run and cost centre', N'customer-specific'),
    (N'SV_GET_EMPE_APVR',            N'Each employee''s approvers, with the reporting officer RO_EMPE_ID / RO_NAME: an employee repeats once per approver, so joining it repeats employees', N'one row per employee and approver', N'approval routes'),
    (N'LEV_APLN', N'Leave applications (the table behind SV_LEV_APLN): FR_DATE, TO_DATE, days CUR_APLN_AMT, status CIRCULATE_STS (3 = approved; 1, 2, 11, 12, 15 = waiting; 4, 7, 14, 16 = rejected; 6 = withdrawn). LEAV_STS = NORMAL is an application, CANCEL a cancellation request (its days are positive too): count or list applications on LEAV_STS = ''NORMAL''; an approved cancellation takes back earlier leave', N'one row per leave application or cancellation request', N'all leave types, all statuses'),
    (N'SV_LEV_APLN', N'Leave applications with the framework access check: FR_DATE, TO_DATE, days CUR_APLN_AMT, status CIRCULATE_STS (3 = approved; 1, 2, 11, 12, 15 = waiting; 4, 7, 14, 16 = rejected; 6 = withdrawn). LEAV_STS = NORMAL is an application, CANCEL a cancellation request (its days are positive too): count or list applications on LEAV_STS = ''NORMAL''. An approved cancellation takes back earlier leave, so for leave actually taken use SV_LEV_APLN_DAILY_SUMMARY (per day) or LEAV_UTD on RV_LEV_EMPE_REC (per year) - do not total applications onto a leave record (rows repeat, years mix)', N'one row per leave application or cancellation request', N'all leave types, all statuses'),
    /* 7 Dec, from the exam's wrong-table answers (tuned questions only) and a check of the notes against the measured facts; each claim checked on the data */
    (N'QV_LEV_EMPE_TRNS_WITH_HOD',   N'Leave transactions joined to each employee''s heads of department, for HOD screens: an application repeats once per HOD (2,154 rows for 1,728 applications in the test company). Not for lists or totals of leave applications: use SV_LEV_APLN', N'one row per leave application and HOD', N'HOD screens - not for lists or totals'),
    (N'SV_PAYR_PYMT_LISTING_BY_COST_ALLOC', N'Payroll listing split by cost allocation: an employee''s pay in a run is spread over cost centres (ORG_UNIT, COST_CTR_CODE, ALLOC_PC), so an employee can repeat within a run, and it holds far fewer runs than the payroll (822 rows against 5,392 payroll lines in the test company). For pay per employee per pay run use SV_PAYR_PYMT_EMPE_DTL', N'one row per employee, pay run and cost allocation', N'cost allocation reports only'),
    (N'SV_MF_COURSE',                N'The training course catalogue: course code COURS_CODE, title COURS_DESC, type COURS_TYPE, method COURS_METH, duration COURS_DUR, lead trainer, effective dates EFF_DATE_FR / EFF_DATE_TO - every course set up, run or not', N'one row per course', N'all courses'),
    (N'SV_TRG_SCDL', N'Training schedules (HR-scheduled course runs): course COURS_CODE, COURS_DESC, venue, start and end dates, duration DUR_IN_DAY / DUR_IN_HRS, fee COURS_FEE, TOT_AMT. EMPE_ID is the one person who set up the schedule, NOT the participants (those are in SV_TRG_SCDL_SPONSOR). Only courses that were scheduled; the list of courses is SV_MF_COURSE', N'one row per scheduled course run', N'scheduled courses only'),
    (N'SV_ACTIVE_LIST_CURR_BY_PERIOD', N'A period-based list of active staff that is too slow to read (over a minute for one company): previews time out and a draft on it cannot be checked. For current employees use SV_EMPE_PROFILE with EMPE_END_DATE empty, or SV_PGRS_MGT_SAL_CURR for department, designation and salary', NULL, N'too slow - not for drafts'),
    /* 7 Dec, broad notes for the common HR topics (drafted per area, every claim checked on the data, reviewed) */
    (N'EMPE_IR8A_DTL', N'The OLD IR8A table (Malaysian captions): 50 rows for 11 employees, income year 2019 only, no change since Dec 2023. For IR8A per employee use SV_EMPE_IRAS_8A', N'per employee, income year and employer tax ref (catalogue key)', N'old module - 2019 only'),
    (N'QV_IR8A_BRKDOWN', N'A DUMMY placeholder for an ad hoc query: it returns one row of NULLs, never data. For IR8A (year-end tax) figures per employee use SV_EMPE_IRAS_8A', N'one row of NULLs', N'placeholder - no data'),
    (N'QV_PAYR_CHECK_SDL_BY_YR_MTH', N'SDL (skills development levy) per pay month, all finalised runs of the month together: LE_CNT and SDL_LE for employees with CPF, FE_CNT and SDL_FE for employees without CPF, total SDF_TOTAL, by PAY_YR and PAY_MTH. Employee rows with zero gross are left out', N'one row per pay month', N'all months with pay'),
    (N'QV_PAYR_PT_PAY_DETAIL', N'A customer-specific part-time pay query: it keeps only payroll modes MXF, YLF, GSF, MXFMF, so it returns NO rows for the test company (payroll modes M and H). For gross and net pay per employee use RV_PAYR_PYMT_LISTING_BY_GRP', N'one row per employee, pay month, pay centre, org unit and appointment', N'customer-specific payroll modes only'),
    (N'QV_PAYR_PYMT_SDL', N'An SDL (skills development levy) query that hard-codes the year 2019 in its definition: it never shows other years. For SDL per month use QV_PAYR_CHECK_SDL_BY_YR_MTH; per employee per run the SDF column of RV_PAYR_PYMT_LISTING_BY_GRP', N'2019 rows only (fixed in the definition)', N'2019 only - hard-coded'),
    (N'QV_TMS_EMPE_DAILY_CLOCK_IN_OUT', N'Raw clock punches, not a daily record: one row per punch (about 2 a day), each shown as CLOCK_IN_DATE / CLOCK_IN_TIME whether it was an in or an out (the log''s in/out type INOUT_STS is not selected), with terminal and temperature. For first in, last out, lateness and absence per day use SV_TMS_TIME_IN_EMPE', N'one row per clock punch', N'raw punches - not for daily attendance'),
    (N'QV_WF_APPROVER_DETAILS', N'Medical claims only (APP_ID fixed to SDA_MED), no COMP_CODE, and each request repeats once per recipient line while always showing its first recipient (TOP 1). For the approvers of any request use SV_WF_ROUTING_LIST; for who a request waits on use SV_WF_REQUEST (CURR_RECIP_ID)', N'one row per recipient line, all showing the request''s first recipient', N'medical claim workflow only, all companies'),
    (N'RV_LEV_SICK_LEAVE', N'A 2010 customer report (Work-Life Harmony) that totals ONE hard-coded leave code SL per division status (3 columns, no employee or date): empty where there is no SL type, as in the test company. For sick leave use SV_LEV_APLN or SV_LEV_APLN_DAILY_SUMMARY with the sick LEAV_TYPE codes from SV_LEV_MF_TYPE (LEAV_DESC)', N'one row per division status (DIV_STS)', N'customer-specific, leave code SL only - not for sick leave lists or totals'),
    (N'RV_LV_EMPE_INDV_MC', N'A customer-specific MC report (CAAS): only leave under document type DMC or leave types FPCS / URS, read through a CAAS-only profile view - 3 rows in the test company against 110 sick and medical leave applications. Not for MC or medical leave lists: use SV_LEV_APLN with the sick or medical LEAV_TYPE codes found in SV_LEV_MF_TYPE', N'one row per leave transaction of the customer''s MC document types', N'customer-specific - not for MC or medical leave lists'),
    (N'RV_LV_MC_CNT', N'A customer-specific monthly MC count with hard-coded leave codes (OSL, OSLN, HL, ESL, FESL, ISL, IHL, INL, NPSL) per employee and month of the FROM date: other codes are missed (the test company''s MC type is not counted) and 174 of its 189 rows are zero. For MC or sick leave days per month use SV_LEV_APLN_DAILY_SUMMARY filtered on LEAV_TYPE', N'one row per employee and month (APLN_MTH yyyymm) with any approved leave', N'customer-specific leave codes - not for MC counts'),
    (N'RV_MTH_TURNOVER_RPT', N'An old (2002) turnover report base built on each employee''s CURRENT record: HIRED = latest action is NA, RESIGNED = RS or TM, STRENGTH = any other, so it is not hires or leavers in a period, and it repeats employees (1,025 rows for 794 in the test company) through the org unit join. For joiners use CMMC_DATE on SV_PGRS_MGT_SAL_CURR, for leavers EMPE_END_DATE on SV_EMPE_PROFILE', N'several rows per employee (org unit join)', N'old report - not for turnover or hire counts'),
    (N'RV_PAYR_PYMT_LISTING_BY_GRP', N'Pay per employee per pay run, one column per pay group: BASIC, OT, ALLWCY / ALLWCN allowances, BONUS, DEDCY / DEDCN deductions, NPL, GROSS (= basic, NWC, overtime, ALLWCY and bonus, minus DEDCY and no-pay leave - ALLWCN is NOT in it: for a total of pay add ALLWCN), NET (= amount paid), EMPE_CPF, EMPR_CPF (employer share), SDF (skills levy), FWL; PAY_YR, PAY_MTH, department ORG_UNIT at pay time. Name: EMPE_NAME of SV_LEV_EMPE_PROFILE on EMPE_ID (leavers included); department name: SV_ORG_UNIT_DESC on ORG_UNIT = ORG_UNIT_CODE (the department paid, not today''s). Best for monthly totals and cost by department', N'one row per employee per pay run (an employee can have 2 runs in one month)', N'finalised pay runs; employees in the employee master'),
    (N'RV_TMS_TIME_IN_EMPE_ROST_PATT', N'BROKEN: reading all rows fails with ''conversion of the nvarchar value ... overflowed an int column'' (RV_TMS_TIME_IN_EMPE_ROST_PATT2 too), so previews and counts cannot run. It is daily attendance plus roster off days; for attendance, lateness and absence use SV_TMS_TIME_IN_EMPE', N'one row per employee per day, attendance plus planned off days', N'broken - not for drafts'),
    (N'RV_TRG_SCDL_EXPENDITURE', N'Not for spend: a 2015 report view with no year and no COMP_CODE - fees of all years land in one JAN to DEC column per employee - and a scheduled course''s fee is counted once per participant. For training cost use COURS_FEE of SV_TRG_SCDL (one per scheduled course) or SV_TRG_APPL_NOM (one per application; CIRCULATE_STS 3 = approved)', N'one row per employee and calendar month, all years added together', N'no year, no company - not for totals'),
    (N'SV_CANCELLED_LEAVE_DATA', N'Cancelled leave imported from an outside system (EMPE_CANCLEAVE, a 2018 customer query): the source table is EMPTY for every company. Cancelled leave in MecWise is in SV_LEV_APLN: LEAV_STS = CANCEL rows are cancellation requests (CIRCULATE_STS 3 = cancellation approved); withdrawn applications have CIRCULATE_STS 6', N'one row per imported cancelled absence', N'empty import - not for cancelled leave'),
    (N'SV_CF_LEV_EMPE_ETLMT_DETL', N'Leave entitlement and balance AS AT TODAY per employee, scheme and leave type (CF = a function, not carry forward): brought forward BF_AMT, BF_EXPIRY_DAYS, forfeited BF_FORFEIT, projected forfeiture PJ_FORFEIT, CURR_YR_LEAV_AMT, CURR_YR_USED, LEAV_PENDING, LEAV_BAL, ORG_UNIT_DESC, IS_RESIGNED; check POST_YR_TO, some rows are an older leave year', N'one row per employee, leave scheme and leave type (the entitlement in effect today)', N'today only; includes resigned staff (IS_RESIGNED = Y) and rows whose leave year ended (POST_YR_TO before today)'),
    (N'SV_CLM_MF_CLAIM_TYPE', N'Claim type setup: code CLM_TYPE, name CLM_TYPE_DESC, category CLM_CAT (named in code list CLM_CAT_TYPE: MEDICAL, TPT transport, TRVL travel, MISC, ENT, PETTYCASH...). It leaves out types whose CLM_CAT is not in that list (10 of 142 in the test company, e.g. EXAM, MEAL, FIN-OTHER, used on 82 claim lines): for every type use CLM_MF_CLAIM_TYPE', N'one row per claim type', N'claim types whose category is in the CLM_CAT_TYPE code list'),
    (N'SV_CLM_PYMT_DETL', N'Claim payments - which claims were paid, when and how much: a payment line per claim in a payment batch; the claim paid is REF_DOC_TYPE + REF_DEPT_CODE + REF_RUN_NO; EMPE_ID, CLM_TYPE, CLM_DATE, paid CLM_AMT, payment value date VAL_DATE; batch header SV_CLM_PYMT. Paid claims also carry CLM_STS 9 on the claim itself', N'one row per payment line; a claim can repeat (222 lines for 178 claims in the test company)', N'paid claims of all kinds'),
    (N'SV_CLM_TRNS_ALL', N'Claims of ALL kinds (transport, general, medical, overseas, travel, all-claims CLM, mobile): DOC_TYPE, claim date TRNS_DATE, EMPE_ID, CLM_AMT, ALWD_CLM_AMT, status CLM_STS (0 = new draft). Medical claims come one row per line and a few CLM claims repeat as header plus medical lines: count claims by DISTINCT DOC_TYPE, DEPT_CODE, RUN_NO; no claim type', N'one row per claim; medical claims one per line (2,144 rows for 2,032 claims in the test company)', N'all claim kinds except overtime and hospital; drafts included'),
    (N'SV_CLM_TRNS_PTY', N'General claims of many kinds, not only petty cash (DOC_TYPE PTY general staff, MIS miscellaneous, ENT entertainment, FBT flexi-benefit, WFE welfare...), the header: claim date TRNS_DATE, EMPE_ID, CLM_AMT before GST, ALWD_CLM_AMT with GST, status CLM_STS (0 = new draft, 2 = pending, 3 = approved, 9 = paid). Lines with claim type: SV_CLM_TRNS_PTY_DETL', N'one row per general claim', N'general claims; medical, transport, travel and mobile claims are in their own tables'),
    (N'SV_CLM_TRNS_TRVL', N'Travel claims (not local transport - that is CLM_TRNS_TPT), the header: submission date TRNS_DATE, EMPE_ID, CLM_AMT before GST, allowable ALWD_CLM_AMT, NET_ALWD_CLM_AMT, travel request TRVL_REQ_RUN_NO, status CLM_STS (code list TRVL-CLAIM-STS: 0 = new draft, 2 = pending, 3 = approved, 9 = paid)', N'one row per travel claim', N'travel claims, all statuses (most are drafts)'),
    (N'SV_EMPE_IRAS_8A', N'IR8A year-end tax forms per employee (current IRAS module): PAY_YR income year, GROSS_SAL, BONUS_AMT, DIR_FEE_AMT, allowances, CPF and other boxes. One row per employee per IR8A batch (RUN_NO; batch header SV_EMPE_IRAS): an employee repeats when a year was prepared more than once, so filter one RUN_NO per year before totals', N'one row per employee per IR8A batch', N'income years 2019-2026; several batches per year'),
    (N'SV_EMPE_MTHLY_HEADCNT', N'Monthly headcount, joiners and leavers with NO company column: every figure adds up all companies (4,211 staff at end November 2026 over 31 companies), so it cannot be limited to one company. Current staff: SV_EMPE_PROFILE with EMPE_END_DATE blank. Joiners and leavers by month: CMMC_DATE on SV_PGRS_MGT_SAL_CURR and EMPE_END_DATE on SV_EMPE_PROFILE', N'one row per calendar month (last 20 years)', N'all companies together - not for one company'),
    (N'SV_EMPE_MTHLY_HEADCNT_ORGUNIT', N'Monthly headcount per org unit and pay centre (START_HEADCNT, NEW_HIRE, LEFT_SRVC, END_HEADCNT, filter CAL_YR) counted from raw progression records, including IDs with no employee profile: 954 at end November 2026 in the test company, more than the staff on the employee record. NEW_HIRE and LEFT_SRVC do match. For headcount use SV_EMPE_PROFILE with EMPE_END_DATE blank', N'one row per org unit, pay centre and month', N'headcount overcounted - not for staff numbers'),
    (N'SV_LEV_APLN_DAILY_SUMMARY', N'Approved leave by calendar date - who is on leave on a day, leave calendar, absence per month: LV_APLN_DATE, LEAV_TYPE and LEAV_DESC, days CURR_APLN_AMT (0.5 = half day, LEAV_DUR AM or PM), EMPE_NAME, ORG_UNIT_CODE, APLN_DATE_YR, APLN_DATE_MTH; approved cancellations already taken off; pending leave not included', N'one row per employee, leave type and leave date', N'approved leave only; employees with no current progression record left out (old leave of some leavers)'),
    (N'SV_LEV_MF_TYPE', N'The leave type setup list: code LEAV_TYPE, name LEAV_DESC, unit LEAV_TYPE_UOM (DAY or HOUR), paid or unpaid RSRV_CHAR_1 (PL / UL, mostly empty), HAS_ETLMT, HAS_BF, HAS_BAL. Codes differ per company: find sick, medical, hospitalisation or MC leave by LEAV_DESC (test company: OSL, OSLN, MC, HL, ESL)', N'one row per leave type', N'every leave type set up, used or not'),
    (N'SV_MF_COMP_FWL', N'Foreign worker levy RATES setup: one row per levy type FRGN_WKR_LEVY_TYPE with LEVY_DESC, MTHLY_LEVY_AMT, DAILY_LEVY_AMT, MAX_MTHLY_LEVY_AMT, only types effective today. Not the levy charged (column FWL of RV_PAYR_PYMT_LISTING_BY_GRP) and not employees'' work passes: pass expiry is on SV_EMPE_PROFILE (WK_PMT_EXPY work permit, EMPT_PASS_EXPY employment pass, PERM_EXPY_DATE permanent residence)', N'one row per levy type', N'levy rates effective today'),
    (N'SV_MF_PAYR_TRNS', N'The pay code setup: one row per pay code TRNS_CODE with its name TRNS_DESC, group TRNS_GRP (code list MF-TRNS-GRP, e.g. BASIC, ALLWCY, OT1, BNS, DEDCY, CPF-EE, CPF-ER, SDF, FWL), ALLW_DEDU_IND (A = allowance, D = deduction), CPF_IND and TAX_IND (Y = subject to CPF / tax). Join pay items on TRNS_CODE for the pay code name', N'one row per pay code', N'all pay codes set up, used or not'),
    (N'SV_MF_PAY_CENTRE', N'Pay centres = payroll COST CENTRES: PAY_CTR_CODE (caption Cost Centre Code), name PAY_CTR_DESC, effective dates. NOT the pay codes (salary items): those are SV_MF_PAYR_TRNS. Pay lines carry PAY_CTR_CODE but only 2,101 of 4,880 employee-run rows of RV_PAYR_PYMT_LISTING_BY_GRP have a code found here; ORG_UNIT is the complete department', N'one row per pay centre', N'cost centre setup'),
    (N'SV_PAYR_BAT_DETL', N'The payroll CALCULATION work table (draft), not paid payroll: only 6 calculation batches in the test company (952 of its 989 lines in one June 2026 batch) and none is linked to a payment run. For paid pay items use SV_PAYR_PYMT_EMPE_TRNS_ALL; for pay per employee per run RV_PAYR_PYMT_LISTING_BY_GRP', N'one row per pay item line per employee per calculation batch', N'work in progress - a few batches only'),
    (N'SV_PAYR_PYMT', N'The pay runs (payment headers): one row per run with PAY_YR, PAY_MTH, PAY_PERD (4 = month end, 2 = mid-month), value date VAL_DATE and FINAL_IND: COM = completed (finalised); NEW and IP = not finalised, and 82 of those 83 runs have no pay lines. EMPE_ID_FR is the payroll mode (M monthly, H hourly), not an employee. A month can have several runs', N'one row per pay run', N'all runs incl. unfinished - filter FINAL_IND = COM'),
    (N'SV_PAYR_PYMT_EMPE_CPF', N'CPF per employee per pay month (all runs of the month together), for CPF checking: CPF wages ORD_WAGE and ADD_WAGE, EMPE_CPF_AMT, EMPR_CPF_AMT (the TOTAL CPF incl. the employee share, not the employer share), EMPE_SDF (skills levy), EMPE_FWL, funds EMPE_CDAC / MBMF / SINDA / ECF, ORG_UNIT. Employer share only: EMPR_CPF of RV_PAYR_PYMT_LISTING_BY_GRP', N'one row per employee per pay month', N'finalised runs'),
    (N'SV_PAYR_PYMT_EMPE_ENQ', N'Monthly pay per employee whose GROSS_PAY is BASIC pay only (groups BASIC, MVC, NPC, NPVP): allowances and overtime are in TOT_ALLW and bonus is in no column but NET_PAY, so the parts do not add up. For gross, net and pay groups per employee use RV_PAYR_PYMT_LISTING_BY_GRP (group by PAY_YR, PAY_MTH)', N'one row per employee per pay month', N'finalised runs'),
    (N'SV_PAYR_PYMT_EMPE_TRNS_ALL', N'Pay item lines of finalised pay runs: PAY_YR, PAY_MTH, pay code TRNS_CODE, group TRNS_GRP (list MF-TRNS-GRP: BASIC, ALLWCY/ALLWCN, OT1-OT6, BNS bonus, DEDCY/DEDCN, NPL, CPF-EE, CPF-ER, SDF levy, FWL, FUNDS), CURR_PD_AMT, ALLW_DEDU_IND A/D, ORG_UNIT. CPF-ER holds TOTAL CPF (employer share = CPF-ER minus CPF-EE); CPF-ER, SDF, FWL are not deducted from pay', N'one row per pay item line per employee per pay run (a pay code can repeat in a run)', N'finalised runs only; employees in the employee master'),
    (N'SV_PGRS_ACTIVE_EMPE', N'A name list of ''active'' employees for the card module that only drops a current record of resignation (RS) or termination (TM): end of contract and other leavers stay in (658 rows, 46 of them already left, in the test company). For current staff use SV_EMPE_PROFILE with EMPE_END_DATE blank', N'one row per employee', N'card module list - not a headcount'),
    (N'SV_PGRS_MGT_SAL', N'Career history: every progression action of each employee, ACTN_CODE (NA new appointment, PM promotion, TR transfer, AI annual increment, CF confirmation, RD re-designation, SR salary revision, RS resignation, EC end of contract) on ACTN_DATE, with department ORG_UNIT, APPT_CODE, BASC_SAL as recorded then. Today''s state only: SV_PGRS_MGT_SAL_CURR', N'one row per progression action (KEY_FIELD)', N'all actions since hire, leavers included'),
    (N'SV_PGRS_MGT_SAL_CURR_ACTIVE', N'Employees with a current job record (END_DATE empty or after today) and their department ORG_UNIT / ORG_UNIT_DESC, appointment APPT_CODE (name in SV_MF_SCH_OF_SRVC_APPT on SCH_OF_SRVC and APPT_CODE), joined date CMMC_DATE - for staff lists by department. Not the headcount: current staff are the employees with no end date on SV_EMPE_PROFILE (EMPE_END_DATE blank), which also counts people without a job record. DESN_TITLE is mostly empty; 7 staff with an empty or unknown ORG_UNIT are left out Not for past records (pay, leave or claim history): leavers are missing and the department is today''s - take names from SV_LEV_EMPE_PROFILE (EMPE_NAME) and department names from SV_ORG_UNIT_DESC on the record''s own ORG_UNIT', N'one row per employee with a current job record', N'staff with a current job record - not the headcount'),
    (N'SV_POS_MGT_HOD', N'Head of department positions: one row per HOD position POS_CODE with its holder EMPE_ID and FAM_NAME (blank = vacant) and the org unit it heads ORG_UNIT_INCHG. Only 54 org units have one in the test company and 8 of the 51 holders are not current staff, so check END_DATE on SV_PGRS_MGT_SAL_CURR', N'one row per HOD position', N'HOD posts only - reporting officers are on SV_GET_EMPE_APVR'),
    (N'SV_RP_EMPE_QUAL', N'Employees'' education: one row per qualification with QUAL_CODE and QUAL_DESC, QUAL_TYPE (HQ = highest qualification, also HGST_QUAL_YN = Y), school SCHO_DESC and date attained QUAL_ATTAIN_DATE (often empty). Few employees have one (89 in the test company, 51 of them current staff). Training courses and nominations are not qualifications', N'one row per employee qualification (a few exact repeats)', N'employees with a qualification recorded, current and past'),
    (N'SV_STAFF_RESIGNATION', N'A customer-specific table of resignation reasons with the 9 PCF branch units as fixed columns, counting only people whose END_DATE is today or later: every count is 0 in the test company. For resignations use RS actions on SV_PGRS_MGT_SAL (ACTN_DATE); for all leavers EMPE_END_DATE on SV_EMPE_PROFILE', N'one row per reason code (MF_REASON)', N'customer-specific - not for resignation counts'),
    (N'SV_STAFF_TURNOVER', N'A customer-specific turnover table with the period and units written into the view: only July to December 2023 and the 9 PCF branch units. For turnover count leavers by EMPE_END_DATE on SV_EMPE_PROFILE against current staff (EMPE_END_DATE blank)', N'one row per PCF org unit and month, Jul-Dec 2023 only', N'customer-specific, 2023 only - not for turnover'),
    (N'SV_TMS_MF_SHIFT_ROSTER_DETL', N'Shift roster: the shift planned for each employee on each date - PLAN_DATE, DAY_NAME, SHFT_CODE (e.g. 08:30-17:30, O, R), TIME_FR and TIME_TO as hhmm text. Data 2012 to 12 Jun 2026, mostly 2019 on. The newer schedule plan with ORG_UNIT and PLAN_GRP is SV_TMS_SCHDL_PLAN_DETL_LATEST (17 Mar to 31 Jul 2026, 29 employees)', N'one row per employee per planned date', N'rostered employees; latest plan date 12 Jun 2026'),
    (N'SV_TMS_OT_SUMMARRY_MTHLY', N'Do not total: only Mar-Jun 2026, and an employee-month repeats 1 to 7 times (one row per distinct daily OT value set, equal days merged), so sums undercount (OT1 527 h vs 1,269 h in daily data). OT1_HRS to OT3_HRS are h.mm cast to numbers (1h30 = 1.30); OT1_AMT = basic salary x hours. Monthly OT: sum OT1_MINS-OT3_MINS of SV_TMS_TIMESHEET / 60', N'1 to 7 rows per employee and month, one per distinct daily OT value set', N'Mar-Jun 2026 only - not for totals'),
    (N'SV_TMS_TIMESHEET', N'Daily timesheet with EMPE_NAME: TRNS_DATE, TIME_IN, TIME_OUT, SHFT_CODE, LEAV_STS (ABS = absent; AL, MC, TRG = leave), APRV_STS. The _HRS columns are hh:mm TEXT - to add up use the _MINS numbers (TOT_WK_MINS, LATE_MINS, EARLY_MINS, UNDERTIME_MINS, OT1_MINS to OT3_MINS, PLAN_MINS). No department (join SV_PGRS_MGT_SAL_CURR). Data to Jun 2026', N'one row per employee per day', N'all timesheet days; latest month Jun 2026'),
    (N'SV_TMS_TIMESHEET_BRWS_PUB', N'Returns NO rows for this company, and neither do SV_TMS_TIMESHEET_PUB and SV_TMS_TIMESHEET_BRWS_PUB_CUTOFF (2022 timesheet calculation views with public-holiday and rest-day OT rules). For daily attendance, lateness (LATE_MINS) and overtime use SV_TMS_TIME_IN_EMPE or SV_TMS_TIMESHEET', N'no rows for the test company', N'empty here - not for drafts'),
    (N'SV_TMS_TIME_IN_EMPE', N'Daily attendance per employee: TRNS_DATE, FIRST_TIME_IN, LAST_TIME_OUT, SHFT_CODE, department ORG_UNIT_CODE, minutes LATE_MINS, EARLY_MINS, UNDERTIME_MINS, ABS_MINS, OT1_MINS to OT3_MINS, planned PLAN_MINS (APRV_ columns = approved minutes); absent day = LEAV_STS ABS; no name (join SV_EMPE_PROFILE). Data Aug 2022 to 12 Jun 2026, mostly Jan-Jun 2026', N'one row per employee per day', N'all attendance days; latest date 12 Jun 2026'),
    (N'SV_TMS_TIME_IN_OUT_STAT', N'Too slow and repeats rows: 266 s for one company and 579,958 rows built from 3,109 daily records, because the clocking list is joined on SRL_NO only. Not for drafts; for daily time in and out, planned (PLAN_MINS) and worked (TOT_WK_MINS) time use SV_TMS_TIME_IN_EMPE', N'many rows per employee-day (each daily record repeated)', N'too slow and repeating - not for drafts'),
    (N'SV_TRG_SCDL_SPONSOR', N'Participants of HR-scheduled training: EMPE_ID = the participant, ORG_UNIT_CODE, APPT_CODE, TOT_AMT, bond LOAN_AMT, hours TOT_HRS_ATTD (6% filled), CIRCULATE_STS = attendance (N nominated, C completed, D did not attend, W withdrawn, P partly). Course, dates and fee: join SV_TRG_SCDL on COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO (96 rows lack one)', N'one row per participant per scheduled course', N'scheduled courses only - applications are SV_TRG_APPL_NOM'),
    (N'SV_WF_ROUTING_LIST', N'Approval steps per workflow request: RECIP_SEQUENCE = step order, RECIP_ID and FAM_NAME = person at the step, ROLE_DESC_0 = role, RECIP_STATUS_0 = action in words (Approved, Rejected...), RECIP_ACT_ON = when, WF_STATE = state of the request. Blank action also on steps never reached: for what waits now use SV_WF_REQUEST WF_STATE = PEND and CURR_RECIP_ID', N'one row per request and routing step', N'requests whose app has roles set up - 6,335 of 7,448 in the test company')
) AS s (OBJ_NAME, PURPOSE, GRAIN, SCOPE)
ON t.OBJ_NAME = s.OBJ_NAME
WHEN MATCHED AND (t.PURPOSE <> s.PURPOSE OR ISNULL(t.GRAIN, N'') <> ISNULL(s.GRAIN, N'') OR ISNULL(t.SCOPE, N'') <> ISNULL(s.SCOPE, N''))
    THEN UPDATE SET PURPOSE = s.PURPOSE, GRAIN = s.GRAIN, SCOPE = s.SCOPE, TIME_LOG = GETDATE(), USER_LOG = SYSTEM_USER
WHEN NOT MATCHED THEN INSERT (OBJ_NAME, PURPOSE, GRAIN, SCOPE, TIME_LOG, USER_LOG) VALUES (s.OBJ_NAME, s.PURPOSE, s.GRAIN, s.SCOPE, GETDATE(), SYSTEM_USER);
GO
UPDATE dbo.AI_VIEW_PURPOSE SET PREFER = CASE WHEN OBJ_NAME IN (N'SV_CL_CLM_TRNS_MED', N'SV_EMPE_NEW_HIRE_LIST_SB', N'SV_TMS_TIMESHEET_BRWS_PUB_WHOD3jas',
    N'SV_LEV_APRV_EMPE_ETLMT', N'SV_LEV_APRV_EMPE_ETLMT_ACES', N'SV_LEV_APRV_EMPE_ETLMT_ESS',
    N'SV_RP_EMPE_ALL_AWRD_LEFT_SVC', N'RV_PAYR_COST_ANALYSIS_SB',
    N'RV_LEV_APLN_PEND_APRV', N'QV_LEV_EMPE_TRNS_WITH_HOD', N'SV_PAYR_PYMT_LISTING_BY_COST_ALLOC', N'SV_ACTIVE_LIST_CURR_BY_PERIOD',
    N'SV_STAFF_TURNOVER', N'RV_MTH_TURNOVER_RPT', N'SV_EMPE_MTHLY_HEADCNT', N'SV_EMPE_MTHLY_HEADCNT_ORGUNIT', N'SV_PGRS_ACTIVE_EMPE', N'SV_STAFF_RESIGNATION', N'RV_LV_EMPE_INDV_MC', N'RV_LV_MC_CNT', N'RV_LEV_SICK_LEAVE', N'SV_CANCELLED_LEAVE_DATA', N'SV_PAYR_BAT_DETL', N'SV_PAYR_PYMT_EMPE_ENQ', N'QV_PAYR_PYMT_SDL', N'QV_IR8A_BRKDOWN', N'QV_PAYR_PT_PAY_DETAIL', N'EMPE_IR8A_DTL', N'RV_TMS_TIME_IN_EMPE_ROST_PATT', N'QV_TMS_EMPE_DAILY_CLOCK_IN_OUT', N'SV_TMS_TIME_IN_OUT_STAT', N'SV_TMS_OT_SUMMARRY_MTHLY', N'RV_TRG_SCDL_EXPENDITURE', N'QV_WF_APPROVER_DETAILS', N'SV_TMS_TIMESHEET_BRWS_PUB') THEN 0 ELSE 1 END;   -- 7 Dec: four more traps, then the broad notes' traps
GO

/* ---------------------------------------- 2b. text -> words (SQL 2016) */
/* The same words as STRING_SPLIT(@S, N' '), which needs compatibility level
   130: the text cut at every space. Empty words come back too (every caller
   drops them) and the order is not kept (no caller needs it).
   Up to 4,000 characters: every text it gets is shorter (the longest is a
   purpose line, 1,000). Not NVARCHAR(MAX): that made the search 200 times slower. */
CREATE OR ALTER FUNCTION dbo.CF_AI_VIEW_SPLIT (@S NVARCHAR(4000))
RETURNS TABLE
AS
RETURN
(
    WITH e1 AS (SELECT n FROM (VALUES (1),(1),(1),(1),(1),(1),(1),(1),(1),(1)) v(n)),
         e4 AS (SELECT a.n FROM e1 a CROSS JOIN e1 b CROSS JOIN e1 c CROSS JOIN e1 d),
         pos AS (SELECT TOP (ISNULL(LEN(@S), 0) + 1) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS N FROM e4)
    SELECT CAST(SUBSTRING(@S, p.N, ISNULL(NULLIF(CHARINDEX(N' ', @S, p.N), 0), LEN(@S) + 1) - p.N) AS NVARCHAR(4000)) AS value
    FROM pos p
    WHERE @S IS NOT NULL
      AND (p.N = 1 OR SUBSTRING(@S, p.N - 1, 1) = N' ')
);
GO

/* ------------------------------------------- 3. one name -> plain words */
/* @MODE 0 = caption: each token replaced by its glossary keyword (LEV -> LEAVE),
             the view prefixes SV BV RV QV dropped
   @MODE 1 = search words: token + keyword + alias, every one of them
   For one name at a time (the agent); the rebuild below does all names at once. */
CREATE OR ALTER FUNCTION dbo.CF_AI_VIEW_WORDS (@NAME NVARCHAR(128), @MODE INT)
RETURNS NVARCHAR(1000)
AS
BEGIN
    DECLARE @out NVARCHAR(1000) = N'', @s NVARCHAR(140) = UPPER(@NAME) + N'_',
            @p INT, @tok NVARCHAR(128), @kw NVARCHAR(200), @al NVARCHAR(200);
    WHILE LEN(@s) > 0
    BEGIN
        SET @p = CHARINDEX(N'_', @s);
        IF @p = 0 BREAK;
        SET @tok = LEFT(@s, @p - 1);
        SET @s = SUBSTRING(@s, @p + 1, 140);
        IF @tok = N'' CONTINUE;
        SET @kw = NULL; SET @al = NULL;
        SELECT @kw = UPPER(WORDS) FROM dbo.AI_VIEW_WORD_RULE WHERE TOK = @tok;
        IF @kw IS NULL
            SELECT TOP 1 @kw = NULLIF(UPPER(LTRIM(RTRIM(KEYWORD))), N''),
                         @al = CASE WHEN UPPER(ALIAS) LIKE N'%(NULL)%' OR UPPER(ALIAS) LIKE N'%E.G%' THEN NULL
                                    ELSE NULLIF(UPPER(LTRIM(RTRIM(ALIAS))), N'') END
            FROM dbo.DDM_GLOSSARY_TE WHERE ABBREV = @tok ORDER BY TIME_LOG DESC;
        IF @MODE = 0
        BEGIN
            IF @tok IN (N'SV', N'BV', N'RV', N'QV') CONTINUE;
            SET @out = @out + N' ' + ISNULL(@kw, @tok);
        END
        ELSE
            SET @out = @out + N' ' + @tok + ISNULL(N' ' + @kw, N'') + ISNULL(N' ' + @al, N'');
    END
    RETURN LTRIM(@out);
END
GO

/* ------------------------------------------------------------- 4. rebuild */
CREATE OR ALTER PROCEDURE dbo.UP_AI_VIEW_CATALOG_BUILD
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @now DATETIME = GETDATE();

    /* the objects: dbo tables and views, not the catalogue itself */
    SELECT o.object_id,
           o.name COLLATE DATABASE_DEFAULT AS OBJ_NAME,
           CASE o.type WHEN 'U' THEN N'TABLE' ELSE N'VIEW' END AS OBJ_TYPE
    INTO #obj
    FROM sys.objects o
    JOIN sys.schemas s ON s.schema_id = o.schema_id
    WHERE s.name = 'dbo' AND o.type IN ('U', 'V') AND o.is_ms_shipped = 0
      AND o.name NOT LIKE 'AI[_]VIEW[_]%'
      AND o.name NOT IN ('sysdiagrams', 'dtproperties');
    CREATE UNIQUE INDEX IX_obj ON #obj (OBJ_NAME);

    /* the columns */
    SELECT ob.OBJ_NAME, ob.object_id, ob.OBJ_TYPE,
           c.name COLLATE DATABASE_DEFAULT AS COL_NAME,
           c.column_id AS COL_NO,
           UPPER(t.name) COLLATE DATABASE_DEFAULT AS DATA_TYPE,
           CASE WHEN t.name IN ('nvarchar', 'nchar') AND c.max_length > 0 THEN c.max_length / 2
                WHEN t.name IN ('varchar', 'char', 'nvarchar', 'nchar', 'varbinary', 'binary') THEN c.max_length
                ELSE NULL END AS MAX_LEN,
           CAST(0 AS BIT) AS IS_KEY,
           CAST(0 AS BIT) AS IS_ROW_ID,
           CAST(0 AS BIT) AS IS_LINK
    INTO #col
    FROM #obj ob
    JOIN sys.columns c ON c.object_id = ob.object_id
    JOIN sys.types t ON t.user_type_id = c.user_type_id;
    CREATE UNIQUE INDEX IX_col ON #col (OBJ_NAME, COL_NAME);
    CREATE INDEX IX_col_name ON #col (COL_NAME);

    /* primary-key columns of the tables */
    UPDATE co SET IS_KEY = 1
    FROM #col co
    WHERE EXISTS (SELECT 1
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id
                  WHERE i.object_id = co.object_id AND i.is_primary_key = 1
                    AND c2.name COLLATE DATABASE_DEFAULT = co.COL_NAME);

    /* which base tables each view reads, through other views too (up to 4 levels) */
    ;WITH chain AS (
        SELECT d.referencing_id AS VIEW_ID, d.referenced_id AS REF_ID, 1 AS LVL
        FROM sys.sql_expression_dependencies d
        JOIN sys.objects v ON v.object_id = d.referencing_id AND v.type = 'V'
        WHERE d.referenced_id IS NOT NULL
        UNION ALL
        SELECT c.VIEW_ID, d.referenced_id, c.LVL + 1
        FROM chain c
        JOIN sys.objects mid ON mid.object_id = c.REF_ID AND mid.type = 'V'
        JOIN sys.sql_expression_dependencies d ON d.referencing_id = mid.object_id AND d.referenced_id IS NOT NULL
        WHERE c.LVL < 4
    )
    SELECT DISTINCT c.VIEW_ID, c.REF_ID AS BASE_ID
    INTO #dep
    FROM chain c
    JOIN sys.objects bo ON bo.object_id = c.REF_ID AND bo.type = 'U'
    OPTION (MAXRECURSION 10);
    CREATE INDEX IX_dep ON #dep (VIEW_ID, BASE_ID);

    /* how many views, functions and procedures read each object */
    SELECT d.referenced_id AS object_id, COUNT(DISTINCT d.referencing_id) AS REF_CNT
    INTO #refs
    FROM sys.sql_expression_dependencies d
    WHERE d.referenced_id IS NOT NULL
    GROUP BY d.referenced_id;

    /* when each table's data last changed: MAX(TIME_LOG), the column almost every MecWise table carries */
    CREATE TABLE #last (object_id INT NOT NULL PRIMARY KEY, LAST_CHANGE DATETIME NULL);
    DECLARE @oid INT, @tn SYSNAME, @q NVARCHAR(MAX), @lc DATETIME;
    DECLARE lc CURSOR LOCAL FAST_FORWARD FOR
        SELECT ob.object_id, ob.OBJ_NAME
        FROM #obj ob
        WHERE ob.OBJ_TYPE = N'TABLE'
          AND EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                      WHERE c.object_id = ob.object_id AND c.name = 'TIME_LOG'
                        AND t.name IN ('datetime', 'datetime2', 'smalldatetime', 'date'));
    OPEN lc;
    FETCH NEXT FROM lc INTO @oid, @tn;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @lc = NULL;
        SET @q = N'SELECT @r = MAX(TIME_LOG) FROM dbo.' + QUOTENAME(@tn) + N' WITH (NOLOCK)';
        BEGIN TRY
            EXEC sp_executesql @q, N'@r DATETIME OUTPUT', @r = @lc OUTPUT;
        END TRY
        BEGIN CATCH
            SET @lc = NULL;
        END CATCH
        INSERT INTO #last (object_id, LAST_CHANGE) VALUES (@oid, @lc);
        FETCH NEXT FROM lc INTO @oid, @tn;
    END
    CLOSE lc;
    DEALLOCATE lc;

    /* a view column is a key when a base table has it as a key column (the AI's "Key columns" list; the map shows a view's ROW ID
       and link fields instead, below) */
    UPDATE co SET IS_KEY = 1
    FROM #col co
    WHERE co.OBJ_TYPE = N'VIEW'
      AND EXISTS (SELECT 1 FROM #dep dp
                  JOIN #col bc ON bc.object_id = dp.BASE_ID AND bc.IS_KEY = 1 AND bc.COL_NAME = co.COL_NAME
                  WHERE dp.VIEW_ID = co.object_id);

    /* a view has no key of its own. Its ROW ID (17 Dec 2026, the user's picks, for the View Builder's map) = the key of the table
       the view is named after (the table's name is inside the view's name: SV_CLM_PYMT_DETL -> CLM_PYMT_DETL) when the view
       shows that WHOLE key by name; of several such tables the one with the most key columns, then the longest name. Together
       those fields pick out one row. No such table = no ROW ID: counted on 114 views with rows, "the most detailed table whose
       whole key it shows" was wrong on 29 (a pending-leave view got EMPE_ID: 537 rows for 93 people), the named table on 6 of 73.
       Its link fields = the keys of the other base tables it shows whole (EMPE_ID of EMPE_PROFILE), not COMP_CODE */
    CREATE INDEX IX_col_oid ON #col (object_id, COL_NAME) INCLUDE (IS_KEY);
    SELECT dp.VIEW_ID, dp.BASE_ID, COUNT(*) AS KEY_COLS
    INTO #fit
    FROM #dep dp
    JOIN #col bk ON bk.object_id = dp.BASE_ID AND bk.IS_KEY = 1
    LEFT JOIN #col vc ON vc.object_id = dp.VIEW_ID AND vc.COL_NAME = bk.COL_NAME
    GROUP BY dp.VIEW_ID, dp.BASE_ID
    HAVING COUNT(vc.COL_NAME) = COUNT(*);                  -- every key column shown

    SELECT VIEW_ID, BASE_ID
    INTO #rowid
    FROM (SELECT f.VIEW_ID, f.BASE_ID,
                 ROW_NUMBER() OVER (PARTITION BY f.VIEW_ID ORDER BY f.KEY_COLS DESC, LEN(bo.OBJ_NAME) DESC, bo.OBJ_NAME) AS RN
          FROM #fit f
          JOIN #obj vo ON vo.object_id = f.VIEW_ID
          JOIN #obj bo ON bo.object_id = f.BASE_ID
          WHERE CHARINDEX(bo.OBJ_NAME, vo.OBJ_NAME) > 0) x
    WHERE RN = 1;

    UPDATE co SET IS_ROW_ID = 1
    FROM #col co
    JOIN #rowid r ON r.VIEW_ID = co.object_id
    WHERE EXISTS (SELECT 1 FROM #col bk WHERE bk.object_id = r.BASE_ID AND bk.IS_KEY = 1 AND bk.COL_NAME = co.COL_NAME);

    UPDATE co SET IS_LINK = 1
    FROM #col co
    WHERE co.OBJ_TYPE = N'VIEW' AND co.IS_ROW_ID = 0 AND co.COL_NAME <> N'COMP_CODE'
      AND EXISTS (SELECT 1 FROM #fit f
                  JOIN #col bk ON bk.object_id = f.BASE_ID AND bk.IS_KEY = 1 AND bk.COL_NAME = co.COL_NAME
                  WHERE f.VIEW_ID = co.object_id);

    /* ---- every name cut into its tokens, in order (portable, no STRING_SPLIT ordinal) ---- */
    ;WITH names AS (
        SELECT N'O' AS KIND, OBJ_NAME AS OWNER_OBJ, N'' AS COL_NAME, UPPER(OBJ_NAME) AS NM FROM #obj
        UNION ALL
        SELECT N'C', OBJ_NAME, COL_NAME, UPPER(COL_NAME) FROM #col
    ), split AS (
        SELECT KIND, OWNER_OBJ, COL_NAME, 1 AS POS,
               CAST(LEFT(NM, CHARINDEX(N'_', NM + N'_') - 1) AS NVARCHAR(128)) AS TOK,
               CAST(SUBSTRING(NM, CHARINDEX(N'_', NM + N'_') + 1, 128) AS NVARCHAR(128)) AS REST
        FROM names
        UNION ALL
        SELECT KIND, OWNER_OBJ, COL_NAME, POS + 1,
               CAST(LEFT(REST, CHARINDEX(N'_', REST + N'_') - 1) AS NVARCHAR(128)),
               CAST(SUBSTRING(REST, CHARINDEX(N'_', REST + N'_') + 1, 128) AS NVARCHAR(128))
        FROM split
        WHERE REST <> N''
    )
    SELECT KIND, OWNER_OBJ, COL_NAME, POS, TOK
    INTO #tok
    FROM split
    WHERE TOK <> N''
    OPTION (MAXRECURSION 0);
    CREATE INDEX IX_tok ON #tok (TOK);

    /* the word list: our own rules first, then the framework glossary (one row per short form,
       its '(null)' and 'e.g.' leftovers dropped, punctuation turned into spaces) */
    SELECT TOK, KW, AL
    INTO #gl
    FROM (SELECT UPPER(TOK) AS TOK, UPPER(WORDS) AS KW, CAST(NULL AS NVARCHAR(200)) AS AL, 1 AS RN
          FROM dbo.AI_VIEW_WORD_RULE
          UNION ALL
          SELECT UPPER(LTRIM(RTRIM(ABBREV))) COLLATE DATABASE_DEFAULT,
                 NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(KEYWORD),
                        N'(NULL)', N' '), N',', N' '), N'.', N' '), N'/', N' '), N'(', N' '), N')', N' '), N'-', N' '))), N'') COLLATE DATABASE_DEFAULT,
                 CASE WHEN UPPER(ALIAS) LIKE N'%E.G%' THEN NULL
                      ELSE NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(UPPER(ALIAS),
                        N'(NULL)', N' '), N',', N' '), N'.', N' '), N'/', N' '), N'(', N' '), N')', N' '), N'-', N' '))), N'') END COLLATE DATABASE_DEFAULT,
                 ROW_NUMBER() OVER (PARTITION BY UPPER(LTRIM(RTRIM(ABBREV))) ORDER BY TIME_LOG DESC) + 1
          FROM dbo.DDM_GLOSSARY_TE g
          WHERE NOT EXISTS (SELECT 1 FROM dbo.AI_VIEW_WORD_RULE r WHERE r.TOK = UPPER(LTRIM(RTRIM(g.ABBREV))) COLLATE DATABASE_DEFAULT)) g
    WHERE RN = 1 OR RN = 2;
    CREATE UNIQUE INDEX IX_gl ON #gl (TOK);

    /* plain-word captions from the tokens: LEV_APLN_DETL -> LEAVE APPLICATION DETAIL
       (SQL 2016: the words are numbered, then joined one word number at a time.
        Not FOR XML PATH: that turns a line break inside a name into "&#x0D;") */
    SELECT t.KIND, t.OWNER_OBJ, t.COL_NAME,
           ROW_NUMBER() OVER (PARTITION BY t.KIND, t.OWNER_OBJ, t.COL_NAME ORDER BY t.POS) AS RN,
           CAST(ISNULL(g.KW, t.TOK) AS NVARCHAR(MAX)) AS W
    INTO #capw
    FROM #tok t
    LEFT JOIN #gl g ON g.TOK = t.TOK
    WHERE NOT (t.KIND = N'O' AND t.POS = 1 AND t.TOK IN (N'SV', N'BV', N'RV', N'QV'));
    CREATE UNIQUE CLUSTERED INDEX IX_capw ON #capw (RN, KIND, OWNER_OBJ, COL_NAME);

    SELECT KIND, OWNER_OBJ, COL_NAME, W AS CAP
    INTO #cap
    FROM #capw
    WHERE RN = 1;
    CREATE UNIQUE CLUSTERED INDEX IX_cap ON #cap (KIND, OWNER_OBJ, COL_NAME);

    DECLARE @wn INT = 2;
    WHILE EXISTS (SELECT 1 FROM #capw WHERE RN = @wn)
    BEGIN
        UPDATE cp SET CAP = cp.CAP + N' ' + w.W
        FROM #cap cp
        JOIN #capw w ON w.RN = @wn AND w.KIND = cp.KIND AND w.OWNER_OBJ = cp.OWNER_OBJ AND w.COL_NAME = cp.COL_NAME;
        SET @wn = @wn + 1;
    END

    /* the dictionary captions worth having: FIELD_DESC that is not just the name again, HR project first */
    SELECT TBL_NAME, FIELD_NAME, FIELD_DESC
    INTO #dict
    FROM (SELECT CAST(TBL_NAME AS NVARCHAR(128)) COLLATE DATABASE_DEFAULT AS TBL_NAME,
                 CAST(FIELD_NAME AS NVARCHAR(128)) COLLATE DATABASE_DEFAULT AS FIELD_NAME,
                 LEFT(LTRIM(RTRIM(FIELD_DESC)), 300) COLLATE DATABASE_DEFAULT AS FIELD_DESC,
                 ROW_NUMBER() OVER (PARTITION BY TBL_NAME, FIELD_NAME
                                    ORDER BY CASE PROJ_CODE WHEN 'HR' THEN 0 ELSE 1 END, PROJ_CODE) AS RN
          FROM dbo.DDM_FIELD
          WHERE NULLIF(LTRIM(RTRIM(FIELD_DESC)), '') IS NOT NULL
            AND UPPER(LTRIM(RTRIM(FIELD_DESC))) <> UPPER(FIELD_NAME)) x
    WHERE RN = 1;
    CREATE INDEX IX_dict ON #dict (TBL_NAME, FIELD_NAME);

    /* sensitive columns */
    SELECT co.OBJ_NAME, co.COL_NAME, MIN(r.REASON) AS REASON
    INTO #sens
    FROM #col co
    JOIN dbo.AI_VIEW_SENSITIVE_RULE r ON co.COL_NAME LIKE r.PATTERN
    GROUP BY co.OBJ_NAME, co.COL_NAME;
    CREATE INDEX IX_sens ON #sens (OBJ_NAME, COL_NAME);

    /* ---- write the cards ---- */
    DELETE FROM dbo.AI_VIEW_WORD;
    DELETE FROM dbo.AI_VIEW_CATALOG_COL;
    DELETE FROM dbo.AI_VIEW_CATALOG;

    INSERT INTO dbo.AI_VIEW_CATALOG_COL (OBJ_NAME, COL_NAME, COL_NO, CAPTION, DATA_TYPE, MAX_LEN, IS_KEY, IS_ROW_ID, IS_LINK, IS_SENSITIVE, SENS_REASON)
    SELECT co.OBJ_NAME, co.COL_NAME, co.COL_NO,
           COALESCE(d1.FIELD_DESC,
                    (SELECT TOP 1 d2.FIELD_DESC
                     FROM #dep dp
                     JOIN #obj bo ON bo.object_id = dp.BASE_ID
                     JOIN #dict d2 ON d2.TBL_NAME = bo.OBJ_NAME AND d2.FIELD_NAME = co.COL_NAME
                     WHERE dp.VIEW_ID = co.object_id),
                    LEFT(cp.CAP, 300)),
           co.DATA_TYPE, co.MAX_LEN, co.IS_KEY, co.IS_ROW_ID, co.IS_LINK,
           CASE WHEN s.COL_NAME IS NULL THEN 0 ELSE 1 END, s.REASON
    FROM #col co
    LEFT JOIN #dict d1 ON d1.TBL_NAME = co.OBJ_NAME AND d1.FIELD_NAME = co.COL_NAME
    LEFT JOIN #cap cp ON cp.KIND = N'C' AND cp.OWNER_OBJ = co.OBJ_NAME AND cp.COL_NAME = co.COL_NAME
    LEFT JOIN #sens s ON s.OBJ_NAME = co.OBJ_NAME AND s.COL_NAME = co.COL_NAME;

    INSERT INTO dbo.AI_VIEW_CATALOG (OBJ_NAME, OBJ_TYPE, CAPTION, MDULE_IDS, ROW_CNT, COL_CNT, HAS_COMP_CODE, SENS_CNT, IS_SECURE, IS_HISTORY, REF_CNT, LAST_CHANGE, ROW_ID_FROM, BUILT_ON)
    SELECT ob.OBJ_NAME, ob.OBJ_TYPE,
           COALESCE((SELECT TOP 1 LEFT(LTRIM(RTRIM(t.TBL_DESC)), 300)
                     FROM dbo.DDM_TBL t
                     WHERE t.TBL_NAME COLLATE DATABASE_DEFAULT = ob.OBJ_NAME
                       AND NULLIF(LTRIM(RTRIM(t.TBL_DESC)), '') IS NOT NULL
                     ORDER BY CASE t.PROJ_CODE WHEN 'HR' THEN 0 ELSE 1 END),
                    LEFT(cp.CAP, 300)),
           LEFT(REPLACE(REPLACE(REPLACE(
               STUFF((SELECT N',' + CAST(x.MDULE_ID AS NVARCHAR(MAX))
                      FROM (SELECT DISTINCT m.MDULE_ID FROM dbo.SC_MDULE_TBL m WHERE m.TBL_ID COLLATE DATABASE_DEFAULT = ob.OBJ_NAME) x
                      ORDER BY x.MDULE_ID
                      FOR XML PATH('')), 1, 1, N''),
               N'&lt;', N'<'), N'&gt;', N'>'), N'&amp;', N'&'), 2000),
           CASE WHEN ob.OBJ_TYPE = N'TABLE'
                THEN (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = ob.object_id AND p.index_id IN (0, 1))
                ELSE (SELECT MAX(x.ROWS_) FROM (SELECT SUM(p.rows) AS ROWS_          -- a view: its biggest base table
                                                FROM #dep dp JOIN sys.partitions p ON p.object_id = dp.BASE_ID AND p.index_id IN (0, 1)
                                                WHERE dp.VIEW_ID = ob.object_id GROUP BY dp.BASE_ID) x)
                END,
           (SELECT COUNT(*) FROM #col c WHERE c.OBJ_NAME = ob.OBJ_NAME),
           CASE WHEN EXISTS (SELECT 1 FROM #col c WHERE c.OBJ_NAME = ob.OBJ_NAME AND c.COL_NAME = N'COMP_CODE') THEN 1 ELSE 0 END,
           (SELECT COUNT(*) FROM #sens s WHERE s.OBJ_NAME = ob.OBJ_NAME),
           CASE WHEN ob.OBJ_NAME LIKE N'SV[_]%' THEN 1 ELSE 0 END,
           CASE WHEN ob.OBJ_NAME LIKE N'%[_]AD' OR ob.OBJ_NAME LIKE N'%[_]ARCHIVE%' OR ob.OBJ_NAME LIKE N'%[_]BAK%'
                  OR ob.OBJ_NAME LIKE N'%[_]BKUP%' OR ob.OBJ_NAME LIKE N'%[_]HIST%' OR ob.OBJ_NAME LIKE N'%[_]LOG'
                  OR ob.OBJ_NAME LIKE N'%[_]TEMP%' OR ob.OBJ_NAME LIKE N'%[_]TMP%' OR ob.OBJ_NAME LIKE N'%[_]OLD%'
                  OR ob.OBJ_NAME LIKE N'%[_]COPY%' OR ob.OBJ_NAME LIKE N'%[_]TEST%' OR ob.OBJ_NAME LIKE N'%[_]ADT'
                THEN 1 ELSE 0 END,
           ISNULL(rf.REF_CNT, 0),
           CASE WHEN ob.OBJ_TYPE = N'TABLE'
                THEN (SELECT l.LAST_CHANGE FROM #last l WHERE l.object_id = ob.object_id)
                ELSE (SELECT MAX(l.LAST_CHANGE) FROM #dep dp JOIN #last l ON l.object_id = dp.BASE_ID WHERE dp.VIEW_ID = ob.object_id)
           END,
           (SELECT bo.OBJ_NAME FROM #rowid r JOIN #obj bo ON bo.object_id = r.BASE_ID WHERE r.VIEW_ID = ob.object_id),
           @now
    FROM #obj ob
    LEFT JOIN #cap cp ON cp.KIND = N'O' AND cp.OWNER_OBJ = ob.OBJ_NAME AND cp.COL_NAME = N''
    LEFT JOIN #refs rf ON rf.object_id = ob.object_id;

    /* ---- the search words: name tokens, their glossary words, caption words ---- */
    /* SQL 2016: each text is cleaned and STORED first, then cut into words
       (cutting a text that is still being cleaned cleans it again for every letter) */
    SELECT TOK, CAST(ISNULL(KW, N'') + N' ' + ISNULL(AL, N'') AS NVARCHAR(4000)) AS TXT
    INTO #gltxt
    FROM #gl;
    SELECT g.TOK, v.value AS WORD
    INTO #glword
    FROM #gltxt g
    CROSS APPLY dbo.CF_AI_VIEW_SPLIT(g.TXT) v;
    CREATE INDEX IX_glword ON #glword (TOK);

    SELECT c.OBJ_NAME, CAST(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(c.CAPTION,
                N'/', N' '), N'-', N' '), N'(', N' '), N')', N' '), N',', N' '), N'.', N' '), N':', N' ') AS NVARCHAR(4000)) AS TXT
    INTO #captxt
    FROM dbo.AI_VIEW_CATALOG c
    UNION ALL
    SELECT c.OBJ_NAME, CAST(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(c.CAPTION,
                N'/', N' '), N'-', N' '), N'(', N' '), N')', N' '), N',', N' '), N'.', N' '), N':', N' ') AS NVARCHAR(4000))
    FROM dbo.AI_VIEW_CATALOG_COL c;

    ;WITH w AS (
        SELECT t.OWNER_OBJ AS OBJ_NAME, CASE WHEN t.KIND = N'O' THEN N'N' ELSE N'C' END AS KIND, t.TOK AS WORD
        FROM #tok t
        UNION ALL
        SELECT t.OWNER_OBJ, CASE WHEN t.KIND = N'O' THEN N'N' ELSE N'C' END, gw.WORD
        FROM #tok t
        JOIN #glword gw ON gw.TOK = t.TOK
        UNION ALL
        SELECT ct.OBJ_NAME, N'C', v.value
        FROM #captxt ct
        CROSS APPLY dbo.CF_AI_VIEW_SPLIT(ct.TXT) v
    )
    INSERT INTO dbo.AI_VIEW_WORD (OBJ_NAME, WORD, KIND)
    SELECT OBJ_NAME, LEFT(UPPER(LTRIM(RTRIM(WORD))), 100), MAX(KIND)      -- N beats C: a name token stays N
    FROM w
    WHERE LEN(LTRIM(RTRIM(WORD))) > 1
    GROUP BY OBJ_NAME, LEFT(UPPER(LTRIM(RTRIM(WORD))), 100);

    /* ---- join hints: foreign keys ---- */
    DELETE FROM dbo.AI_VIEW_JOIN_HINT WHERE SRC IN (N'FK', N'NAME');

    INSERT INTO dbo.AI_VIEW_JOIN_HINT (OBJ_A, COL_A, OBJ_B, COL_B, SRC, EVIDENCE, SAMPLE_VIEW, BUILT_ON)
    SELECT x.OBJ_A, x.COL_A, x.OBJ_B, x.COL_B, N'FK', 100, NULL, @now
    FROM (SELECT DISTINCT
                 CASE WHEN p.OBJ_NAME <= r.OBJ_NAME THEN p.OBJ_NAME ELSE r.OBJ_NAME END AS OBJ_A,
                 CASE WHEN p.OBJ_NAME <= r.OBJ_NAME THEN p.COL_NAME ELSE r.COL_NAME END AS COL_A,
                 CASE WHEN p.OBJ_NAME <= r.OBJ_NAME THEN r.OBJ_NAME ELSE p.OBJ_NAME END AS OBJ_B,
                 CASE WHEN p.OBJ_NAME <= r.OBJ_NAME THEN r.COL_NAME ELSE p.COL_NAME END AS COL_B
          FROM sys.foreign_key_columns f
          JOIN #col p ON p.object_id = f.parent_object_id AND p.COL_NO = f.parent_column_id
          JOIN #col r ON r.object_id = f.referenced_object_id AND r.COL_NO = f.referenced_column_id
          WHERE p.OBJ_NAME <> r.OBJ_NAME) x;

    /* ---- join hints: same key column name as a master table ----
       a master table = one business key column besides COMP_CODE, and the table is named
       after it: EMPE_PROFILE -> EMPE_ID, ORG_UNIT -> ORG_UNIT_ID, LEAV_TYPE -> LEAV_TYPE */
    SELECT MASTER_NAME, KEY_COL
    INTO #master
    FROM (SELECT m.MASTER_NAME, m.KEY_COL,
                 ROW_NUMBER() OVER (PARTITION BY m.KEY_COL
                                    ORDER BY (SELECT COUNT(*) FROM sys.sql_expression_dependencies d
                                              JOIN #obj ob ON ob.object_id = d.referenced_id
                                              WHERE ob.OBJ_NAME = m.MASTER_NAME) DESC,       -- the one most views read
                                             LEN(m.MASTER_NAME), m.MASTER_NAME) AS RN
          FROM (SELECT co.OBJ_NAME AS MASTER_NAME, MIN(co.COL_NAME) AS KEY_COL
                FROM #col co
                WHERE co.OBJ_TYPE = N'TABLE' AND co.IS_KEY = 1 AND co.COL_NAME <> N'COMP_CODE'
                  AND co.OBJ_NAME NOT LIKE N'%[_]TMP%' AND co.OBJ_NAME NOT LIKE N'%[_]TEMP%'
                  AND co.OBJ_NAME NOT LIKE N'%[_]TEST%' AND co.OBJ_NAME NOT LIKE N'%[_]COPY%'
                  AND co.OBJ_NAME NOT LIKE N'%[_]AD' AND co.OBJ_NAME NOT LIKE N'%[_]BAK%'
                GROUP BY co.OBJ_NAME
                HAVING COUNT(*) = 1
                   AND MIN(co.COL_NAME) NOT IN (N'DOC_TYPE', N'DEPT_CODE', N'RUN_NO', N'LINE_NO', N'SRL_NO', N'SEQ_NO', N'REC_NO',
                                                N'ID', N'CODE', N'NAME', N'KEY_CODE', N'PROJ_CODE', N'LANG_ID', N'USER_ID', N'TYPE', N'NO')
                   AND LEFT(MIN(co.COL_NAME), CHARINDEX(N'_', MIN(co.COL_NAME) + N'_') - 1)
                     = LEFT(co.OBJ_NAME, CHARINDEX(N'_', co.OBJ_NAME + N'_') - 1)) m) x
    WHERE RN = 1;                                   -- one master per key column: the one with the most rows

    INSERT INTO dbo.AI_VIEW_JOIN_HINT (OBJ_A, COL_A, OBJ_B, COL_B, SRC, EVIDENCE, SAMPLE_VIEW, BUILT_ON)
    SELECT x.OBJ_A, x.COL_A, x.OBJ_B, x.COL_B, N'NAME', 1, NULL, @now
    FROM (SELECT DISTINCT
                 CASE WHEN m.MASTER_NAME <= o.OBJ_NAME THEN m.MASTER_NAME ELSE o.OBJ_NAME END AS OBJ_A,
                 m.KEY_COL AS COL_A,
                 CASE WHEN m.MASTER_NAME <= o.OBJ_NAME THEN o.OBJ_NAME ELSE m.MASTER_NAME END AS OBJ_B,
                 m.KEY_COL AS COL_B
          FROM #master m
          JOIN #col o ON o.COL_NAME = m.KEY_COL AND o.OBJ_NAME <> m.MASTER_NAME) x
    WHERE NOT EXISTS (SELECT 1 FROM dbo.AI_VIEW_JOIN_HINT h
                      WHERE h.OBJ_A = x.OBJ_A AND h.COL_A = x.COL_A AND h.OBJ_B = x.OBJ_B AND h.COL_B = x.COL_B AND h.SRC = N'FK');

    SELECT (SELECT COUNT(*) FROM dbo.AI_VIEW_CATALOG) AS OBJECTS,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_CATALOG_COL) AS COLUMNS_,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_CATALOG_COL WHERE IS_SENSITIVE = 1) AS SENSITIVE_COLUMNS,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_WORD) AS WORDS,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_JOIN_HINT WHERE SRC = N'FK') AS FK_HINTS,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_JOIN_HINT WHERE SRC = N'NAME') AS NAME_HINTS,
           (SELECT COUNT(*) FROM dbo.AI_VIEW_JOIN_HINT WHERE SRC = N'VIEW') AS VIEW_HINTS_KEPT,
           (SELECT COUNT(*) FROM #master) AS MASTER_TABLES;
END
GO

/* -------------------------------------------------------------- 5. search */
/* words -> objects. Each word of the ask is tried as itself, its singular,
   and the glossary short forms whose keyword is the word (EMPLOYEE -> EMPE).
   A hit on the object's own name scores 3, a hit in its captions 1.
   Ranked by how many of the ask's words were hit, then by points. */
/* SQL 2016: a step-by-step function. Each step is worked out once and kept
   (the ask is cleaned once, then cut into words), so it stays quick without
   STRING_SPLIT / STRING_AGG. The same 18 columns and the same rows as the
   one-query function in AI_VIEW_CATALOG.sql. An inline function cannot be
   ALTERed into this kind, so an old one is dropped first. */
IF OBJECT_ID(N'dbo.CF_AI_VIEW_SEARCH', N'IF') IS NOT NULL
    DROP FUNCTION dbo.CF_AI_VIEW_SEARCH;
GO
CREATE OR ALTER FUNCTION dbo.CF_AI_VIEW_SEARCH (@ASK NVARCHAR(400), @TOP INT)
RETURNS @res TABLE (
    OBJ_NAME    NVARCHAR(128)  NOT NULL,
    OBJ_TYPE    NVARCHAR(5)    NOT NULL,
    CAPTION     NVARCHAR(300)  NULL,
    ROW_CNT     BIGINT         NULL,
    COL_CNT     INT            NOT NULL,
    SENS_CNT    INT            NOT NULL,
    IS_SECURE   BIT            NOT NULL,
    IS_HISTORY  BIT            NOT NULL,
    REF_CNT     INT            NOT NULL,
    WORDS_HIT   INT            NULL,
    WORDS_ASKED INT            NULL,
    SCORE       INT            NULL,
    MATCHED     NVARCHAR(MAX)  NULL,
    PURPOSE     NVARCHAR(1000) NULL,
    GRAIN       NVARCHAR(120)  NULL,
    SCOPE       NVARCHAR(120)  NULL,
    LAST_CHANGE DATETIME       NULL,
    PREFER      BIT            NULL)
AS
BEGIN
    /* the ask's words, punctuation turned into spaces, stop words dropped */
    DECLARE @clean NVARCHAR(400) =
        REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@ASK,
             N',', N' '), N'.', N' '), N'?', N' '), N'''', N' '), N'-', N' '), N'/', N' '), N'(', N' '), N')', N' '), N'_', N' '),
             N'%', N' '), N'[', N' ');

    DECLARE @tok TABLE (T NVARCHAR(400) NOT NULL PRIMARY KEY);
    INSERT INTO @tok (T)
    SELECT DISTINCT raw.T
    FROM (SELECT UPPER(LTRIM(RTRIM(value))) AS T
          FROM dbo.CF_AI_VIEW_SPLIT(@clean)
          WHERE LEN(LTRIM(RTRIM(value))) > 1) raw
    WHERE raw.T NOT IN (SELECT T FROM (VALUES (N'THE'),(N'AN'),(N'OF'),(N'FOR'),(N'AND'),(N'OR'),(N'WITH'),(N'BY'),(N'IN'),(N'ON'),(N'TO'),
                              (N'ALL'),(N'LIST'),(N'SHOW'),(N'ME'),(N'EACH'),(N'PER'),(N'WHO'),(N'IS'),(N'ARE'),(N'WANT'),
                              (N'NEED'),(N'GET'),(N'GIVE'),(N'VIEW'),(N'REPORT'),(N'QUERY'),(N'TABLE'),(N'DATA'),(N'FROM'),
                              (N'THEIR'),(N'THIS'),(N'THAT'),(N'MY'),(N'OUR'),(N'AT'),(N'AS'),(N'BE'),(N'HAS'),(N'HAVE'),
                              (N'HOW'),(N'MANY'),(N'WHICH'),(N'WHAT'),(N'PLEASE'),(N'CAN'),(N'YOU'),(N'ONLY'),(N'ALSO'),
                              (N'INTO'),(N'IT'),(N'ITS'),(N'WE'),(N'US'),(N'DO'),(N'DOES'),(N'NOT'),(N'NO'),(N'ANY'),
                              (N'SOME'),(N'THERE'),(N'THEY'),(N'THEM'),(N'HIS'),(N'HER'),(N'INFO'),(N'INFORMATION'),
                              (N'DETAILS'),(N'DETAIL'),(N'RECORD'),(N'RECORDS'),(N'MAKE'),(N'CREATE'),(N'BUILD'),(N'ABOUT'),
                              /* words that describe a filter or a total, not which table to read (4 Dec) */
                              (N'YEAR'),(N'YEARS'),(N'MONTH'),(N'MONTHS'),(N'WEEK'),(N'DAY'),(N'DAYS'),(N'TODAY'),(N'CURRENT'),(N'LAST'),
                              (N'NEXT'),(N'NEW'),(N'TOTAL'),(N'TOTALS'),(N'NUMBER'),(N'COUNT'),(N'AVERAGE'),(N'SUM'),(N'SQL'),(N'SERVER'),
                              (N'SHOWS'),(N'LISTS'),(N'STILL'),(N'EVERY'),(N'WHOSE'),(N'BOTH'),(N'SO'),(N'FAR')) v(T));

    /* each word as itself, its singular, and the short forms that mean it
       (the lengths are guarded: SQL Server may work LEFT out before the WHERE) */
    DECLARE @var TABLE (TOK NVARCHAR(400) NOT NULL, V NVARCHAR(4000) NULL);
    INSERT INTO @var (TOK, V)
    SELECT T, T FROM @tok
    UNION SELECT T, LEFT(T, CASE WHEN LEN(T) > 3 THEN LEN(T) - 1 ELSE 0 END) FROM @tok WHERE T LIKE N'%S' AND T NOT LIKE N'%SS' AND LEN(T) > 3
    UNION SELECT T, LEFT(T, CASE WHEN LEN(T) > 4 THEN LEN(T) - 2 ELSE 0 END) FROM @tok WHERE T LIKE N'%ES' AND LEN(T) > 4
    UNION SELECT T, LEFT(T, CASE WHEN LEN(T) > 4 THEN LEN(T) - 3 ELSE 0 END) + N'Y' FROM @tok WHERE T LIKE N'%IES' AND LEN(T) > 4
    UNION SELECT t.T, UPPER(LTRIM(RTRIM(g.ABBREV))) COLLATE DATABASE_DEFAULT
          FROM @tok t JOIN dbo.DDM_GLOSSARY_TE g
            ON UPPER(LTRIM(RTRIM(g.KEYWORD))) COLLATE DATABASE_DEFAULT = t.T
            OR UPPER(LTRIM(RTRIM(g.ALIAS))) COLLATE DATABASE_DEFAULT = t.T
    UNION SELECT t.T, UPPER(LTRIM(RTRIM(g.ABBREV))) COLLATE DATABASE_DEFAULT
          FROM @tok t JOIN dbo.DDM_GLOSSARY_TE g
            ON t.T LIKE N'%S' AND LEN(t.T) > 3
           AND UPPER(LTRIM(RTRIM(g.KEYWORD))) COLLATE DATABASE_DEFAULT = LEFT(t.T, CASE WHEN LEN(t.T) > 3 THEN LEN(t.T) - 1 ELSE 0 END)
    /* our own short forms whose meaning holds the word: EMPLOYEE -> EMPE */
    UNION SELECT t.T, UPPER(r.TOK)
          FROM @tok t JOIN dbo.AI_VIEW_WORD_RULE r ON N' ' + UPPER(r.WORDS) + N' ' LIKE N'% ' + t.T + N' %'
    /* everyday words: JOINER -> JOIN HIRE ONBOARD */
    UNION SELECT t.T, UPPER(LTRIM(RTRIM(m.value)))
          FROM @tok t JOIN dbo.AI_VIEW_SYNONYM s ON s.WORD = t.T
          CROSS APPLY dbo.CF_AI_VIEW_SPLIT(s.MEANS) m
          WHERE LEN(LTRIM(RTRIM(m.value))) > 0;

    /* the words of a curated purpose line find its view (good sources only):
       each line cleaned and kept first, then cut into words */
    DECLARE @pw TABLE (OBJ_NAME NVARCHAR(128) NOT NULL, TXT NVARCHAR(1000) NULL);
    INSERT INTO @pw (OBJ_NAME, TXT)
    SELECT p.OBJ_NAME, REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(p.PURPOSE,
                N',', N' '), N'(', N' '), N')', N' '), N'.', N' '), N'-', N' '), N'''', N' '), N':', N' ')
    FROM dbo.AI_VIEW_PURPOSE p
    WHERE p.PREFER = 1;

    DECLARE @pww TABLE (OBJ_NAME NVARCHAR(128) NOT NULL, WORD NVARCHAR(1000) NOT NULL);
    INSERT INTO @pww (OBJ_NAME, WORD)
    SELECT p.OBJ_NAME, UPPER(LTRIM(RTRIM(s.value)))
    FROM @pw p
    CROSS APPLY dbo.CF_AI_VIEW_SPLIT(p.TXT) s
    WHERE LEN(LTRIM(RTRIM(s.value))) > 2;

    /* a hit on the object's own name scores 3, a hit in its captions 1 */
    DECLARE @hit TABLE (OBJ_NAME NVARCHAR(128) NOT NULL, TOK NVARCHAR(400) NOT NULL, PTS INT NOT NULL);
    INSERT INTO @hit (OBJ_NAME, TOK, PTS)
    SELECT OBJ_NAME, TOK, MAX(PTS)
    FROM (SELECT w.OBJ_NAME, v.TOK, CASE w.KIND WHEN N'N' THEN 3 ELSE 1 END AS PTS
          FROM @var v JOIN dbo.AI_VIEW_WORD w ON w.WORD = v.V
          UNION ALL
          SELECT pw.OBJ_NAME, v.TOK, 3
          FROM @var v JOIN @pww pw ON pw.WORD = v.V) x
    GROUP BY OBJ_NAME, TOK;

    INSERT INTO @res (OBJ_NAME, OBJ_TYPE, CAPTION, ROW_CNT, COL_CNT, SENS_CNT, IS_SECURE, IS_HISTORY, REF_CNT,
                      WORDS_HIT, WORDS_ASKED, SCORE, MATCHED, PURPOSE, GRAIN, SCOPE, LAST_CHANGE, PREFER)
    SELECT TOP (@TOP)
           c.OBJ_NAME, c.OBJ_TYPE, c.CAPTION, c.ROW_CNT, c.COL_CNT, c.SENS_CNT, c.IS_SECURE, c.IS_HISTORY, c.REF_CNT,
           sc.WORDS_HIT,
           (SELECT COUNT(*) FROM @tok) AS WORDS_ASKED,
           sc.PTS + CASE WHEN c.IS_SECURE = 1 THEN 1 ELSE 0 END
                  + CASE WHEN c.OBJ_NAME LIKE N'BV[_]%' OR c.OBJ_NAME LIKE N'QV[_]%' OR c.OBJ_NAME LIKE N'RV[_]%' THEN 1 ELSE 0 END   -- ready-made query/report views
                  - CASE WHEN c.IS_HISTORY = 1 THEN 4 ELSE 0 END
                  + CASE WHEN c.REF_CNT >= 100 THEN 3 WHEN c.REF_CNT >= 20 THEN 2 WHEN c.REF_CNT >= 5 THEN 1 ELSE 0 END
                  + CASE WHEN p.PREFER = 1 THEN 2 WHEN p.PREFER = 0 THEN -3 ELSE 0 END                                         -- a curated purpose line: good source, or a known trap
                  - CASE WHEN c.LAST_CHANGE < DATEADD(YEAR, -2, GETDATE()) THEN 3 ELSE 0 END                                      -- no change in 2 years: an old module
                  - CASE WHEN c.OBJ_NAME COLLATE Latin1_General_CS_AS <> UPPER(c.OBJ_NAME) THEN 2 ELSE 0 END AS SCORE,           -- lower-case letters: not a standard MecWise name
           NULL, p.PURPOSE, p.GRAIN, p.SCOPE, c.LAST_CHANGE, p.PREFER
    FROM (SELECT OBJ_NAME, COUNT(*) AS WORDS_HIT, SUM(PTS) AS PTS FROM @hit GROUP BY OBJ_NAME) sc
    JOIN dbo.AI_VIEW_CATALOG c ON c.OBJ_NAME = sc.OBJ_NAME
    LEFT JOIN dbo.AI_VIEW_PURPOSE p ON p.OBJ_NAME = c.OBJ_NAME
    ORDER BY sc.WORDS_HIT DESC,
             sc.PTS + CASE WHEN c.IS_SECURE = 1 THEN 1 ELSE 0 END
                    + CASE WHEN c.OBJ_NAME LIKE N'BV[_]%' OR c.OBJ_NAME LIKE N'QV[_]%' OR c.OBJ_NAME LIKE N'RV[_]%' THEN 1 ELSE 0 END
                    + CASE WHEN p.PREFER = 1 THEN 2 WHEN p.PREFER = 0 THEN -3 ELSE 0 END
                    - CASE WHEN c.LAST_CHANGE < DATEADD(YEAR, -2, GETDATE()) THEN 3 ELSE 0 END
                    - CASE WHEN c.OBJ_NAME COLLATE Latin1_General_CS_AS <> UPPER(c.OBJ_NAME) THEN 2 ELSE 0 END
                    - CASE WHEN c.IS_HISTORY = 1 THEN 4 ELSE 0 END
                    + CASE WHEN c.REF_CNT >= 100 THEN 3 WHEN c.REF_CNT >= 20 THEN 2 WHEN c.REF_CNT >= 5 THEN 1 ELSE 0 END DESC,
             c.REF_CNT DESC,                                                  -- the objects most views read
             LEN(c.OBJ_NAME) - LEN(REPLACE(c.OBJ_NAME, N'_', N'')),           -- then the shorter, more general names
             c.OBJ_NAME;

    /* the words each top object matched, A to Z: numbered, then joined one
       word number at a time (instead of STRING_AGG) */
    DECLARE @m TABLE (OBJ_NAME NVARCHAR(128) NOT NULL, RN INT NOT NULL, TOK NVARCHAR(400) NOT NULL, PRIMARY KEY (RN, OBJ_NAME));
    INSERT INTO @m (OBJ_NAME, RN, TOK)
    SELECT h.OBJ_NAME, ROW_NUMBER() OVER (PARTITION BY h.OBJ_NAME ORDER BY h.TOK), h.TOK
    FROM @hit h
    WHERE h.OBJ_NAME IN (SELECT OBJ_NAME FROM @res);

    DECLARE @wn INT = 1;
    WHILE EXISTS (SELECT 1 FROM @m WHERE RN = @wn)
    BEGIN
        UPDATE r SET MATCHED = CASE WHEN @wn = 1 THEN m.TOK ELSE r.MATCHED + N' ' + m.TOK END
        FROM @res r
        JOIN @m m ON m.RN = @wn AND m.OBJ_NAME = r.OBJ_NAME;
        SET @wn = @wn + 1;
    END

    RETURN;
END;
GO
