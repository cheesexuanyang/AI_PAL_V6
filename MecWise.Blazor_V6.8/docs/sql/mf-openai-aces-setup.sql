/* ============================================================================
   MF_OPENAI_ACES -- full setup script
   ----------------------------------------------------------------------------
   Creates the AI datasource entitlement table, its view, the framework
   registration, and all 27 entitlement rows as at 23 Sep 2026.

   Run against a database that already has the MecWise security tables
   (SC_ACCESS, SC_MDULE_TBL, SC_MDULE_REF).

   WHAT THIS TABLE DOES
   One row per datasource that may be seen. INDX_NAME and DATA_SRC identify
   the datasource -- they are matched by name against what Azure Search
   returns, not joined to MF_OPENAI_DETL. DATA_ACES_ID carries the sensitivity
   level; MDULE_ID is the older module-based scheme, kept for now because the
   running C# still reads it.

   Levels:
     SRC-L1-xxx   reference material, no personal data
     SRC-L2-xxx   per-employee records
     SRC-L3-xxx   restricted (tender documents; resumes once added)
     SRC-DEV-xxx  source code, a separate domain rather than a higher tier

   KNOWN ISSUE -- read before enabling the filter at the end.
   The data access filter relies on SV_SC_ACCESS, whose own definition ends
   with "A.USER_ID = UPPER(USER)". USER is the SQL Server login, so the filter
   only distinguishes users if each one connects with their own login.
   DBHelper.ChangeConnection does that only when IsAdmin is true, and no
   MecWise user at this site has a SQL Server login -- verified against
   sys.server_principals, including users holding real DATA_ACES_ID values
   such as PFMY and LNUS. For everyone else USER resolves to dbo, so
   SV_SC_ACCESS returns only the '%' row and the filter denies every row
   rather than restricting it. Section 5 is therefore left commented out.
   ============================================================================ */

SET NOCOUNT ON;
GO

/* ===========================================================================
   1. Table
   =========================================================================== */
IF OBJECT_ID('dbo.MF_OPENAI_ACES', 'U') IS NOT NULL
BEGIN
    PRINT 'MF_OPENAI_ACES already exists -- skipping create.';
END
ELSE
BEGIN
    CREATE TABLE dbo.MF_OPENAI_ACES (
        SRL_NO       NUMERIC(18,0)   NOT NULL,
        INDX_NAME    NVARCHAR(1000)  NOT NULL,   -- Azure Search index
        DATA_SRC     NVARCHAR(500)   NOT NULL,   -- datasource within that index
        MDULE_ID     NVARCHAR(100)   NOT NULL,   -- module scheme (being retired)
        DATA_ACES_ID NVARCHAR(50)    NULL,       -- data access scheme
        COMP_CODE    NVARCHAR(50)    NULL,       -- provenance only: where the
        DOC_TYPE     NVARCHAR(50)    NULL,       -- datasource was first seen in
        DEPT_CODE    NVARCHAR(50)    NULL,       -- MF_OPENAI_DETL. NOT a key --
        RUN_NO       NVARCHAR(50)    NULL,       -- the same index serves every
        LINE_NO      NUMERIC(18,0)   NULL,       -- company and chatbot version.
        CREA_DATE    DATETIME        NULL,
        CREA_BY      NVARCHAR(100)   NULL,
        TIME_LOG     DATETIME        NULL,
        USER_LOG     NVARCHAR(100)   NULL,
        CONSTRAINT PK_MF_OPENAI_ACES PRIMARY KEY (SRL_NO),
        CONSTRAINT UQ_MF_OPENAI_ACES UNIQUE (INDX_NAME, DATA_SRC, MDULE_ID)
    );
    PRINT 'MF_OPENAI_ACES created.';
END
GO

/* ===========================================================================
   2. View -- unfiltered. MecWise reads everything through SV_ views and
   ChatAppRepository.GetPermittedDataSources depends on this one existing.
   =========================================================================== */
IF OBJECT_ID('dbo.SV_MF_OPENAI_ACES', 'V') IS NOT NULL
    DROP VIEW dbo.SV_MF_OPENAI_ACES;
GO
CREATE VIEW dbo.SV_MF_OPENAI_ACES AS SELECT * FROM dbo.MF_OPENAI_ACES;
GO
PRINT 'SV_MF_OPENAI_ACES created (unfiltered).';
GO

/* ===========================================================================
   3. Framework registration
   SV_SC_ACCESS joins SC_ACCESS to SC_MDULE_TBL, so a table absent from
   SC_MDULE_TBL resolves to nothing at all. MF_OPENAI_ACES was created by hand
   rather than through the designer, so this row has to be added explicitly.
   AI-AGENT is used because no AI-DATASOURCE module exists -- AI-DATASOURCE is
   a security group, not a module. Worth replacing with a purpose-made module.
   =========================================================================== */
IF NOT EXISTS (SELECT 1 FROM SC_MDULE_TBL
               WHERE TBL_ID = 'MF_OPENAI_ACES' AND MDULE_ID = 'AI-AGENT')
BEGIN
    INSERT INTO SC_MDULE_TBL
        (TBL_ID, MDULE_ID, SEL_FLAG, DEL_FLAG, INS_FLAG, UPD_FLAG, ACES_TYPE_ID, TIME_LOG, USER_LOG)
    VALUES
        ('MF_OPENAI_ACES', 'AI-AGENT', 1, 0, 0, 0, NULL, GETDATE(), SYSTEM_USER);
    PRINT 'Registered MF_OPENAI_ACES against AI-AGENT.';
END
ELSE
BEGIN
    PRINT 'Already registered.';
END
GO

/* ===========================================================================
   4. Entitlement rows -- 27, as at 23 Sep 2026.
   Re-runnable: each insert is guarded on the unique key.
   =========================================================================== */
DECLARE @rows TABLE (
    SRL_NO NUMERIC(18,0), INDX_NAME NVARCHAR(1000), DATA_SRC NVARCHAR(500),
    MDULE_ID NVARCHAR(100), DATA_ACES_ID NVARCHAR(50),
    COMP_CODE NVARCHAR(50), DOC_TYPE NVARCHAR(50), DEPT_CODE NVARCHAR(50),
    RUN_NO NVARCHAR(50), LINE_NO NUMERIC(18,0));

INSERT INTO @rows VALUES
 ( 10,'company-documentation','ESS-Guide',                           'SRC-001','SRC-L1-010','SVSG','AIM','GEN','2606000002', 10),
 ( 20,'company-documentation','Company Handbook',                    'SRC-002','SRC-L1-011','SVSG','AIM','GEN','2606000002', 10),
 ( 30,'training-materials',   'LowcodeGuide',                        'SRC-003','SRC-DEV-006','SVIT','AIM','GEN','2606000002', 20),
 ( 40,'training-materials',   'General Training',                    'SRC-004','SRC-L1-012','SVIT','AIM','GEN','2606000002', 20),
 ( 50,'training-materials',   'ISO-27001',                           'SRC-005','SRC-L1-014','SVIT','AIM','GEN','2606000002', 20),
 ( 60,'training-materials',   'KSH Leave Processing Rules',          'SRC-006','SRC-L1-013','SVIT','AIM','GEN','2606000002', 20),
 ( 70,'miscellaneous',        'Jeeves',                              'SRC-007','SRC-L1-015','SDA', 'AIM','GEN','2026000002', 40),
 ( 80,'miscellaneous',        'HDB AI Tender',                       'SRC-008','SRC-L3-003','SDA', 'AIM','GEN','2026000002', 40),
 ( 90,'code-repository-v2',   'MWDV68Modules',                       'SRC-009','SRC-DEV-001','SDA','AIM','GEN','2026000004',210),
 (100,'code-repository-v2',   'MWPV68Modules',                       'SRC-010','SRC-DEV-002','SDA','AIM','GEN','2026000004',210),
 (110,'code-repository-v2',   'SQLObjects',                          'SRC-011','SRC-DEV-003','SDA','AIM','GEN','2026000004',210),
 (120,'code-repository-v2',   'MecWiseFrameworkV68',                 'SRC-012','SRC-DEV-004','SDA','AIM','GEN','2026000004',210),
 (130,'Database Sources',     'Contacts',                            'SRC-013','SRC-L1-009',NULL,NULL,NULL,NULL,NULL),
 (140,'Database Sources',     'Star*Chat',                           'SRC-014','SRC-DEV-005',NULL,NULL,NULL,NULL,NULL),
 (150,'Database Sources',     'HR Training Gap',                     'SRC-015','SRC-L1-008',NULL,NULL,NULL,NULL,NULL),
 (160,'Database Sources',     'HR Competency Assessment',            'SRC-016','SRC-L1-003',NULL,NULL,NULL,NULL,NULL),
 (170,'Database Sources',     'HR Entry Requirements',               'SRC-017','SRC-L1-005',NULL,NULL,NULL,NULL,NULL),
 (180,'Database Sources',     'HR Career Progression',               'SRC-018','SRC-L1-002',NULL,NULL,NULL,NULL,NULL),
 (190,'Database Sources',     'HR Competency Matrix',                'SRC-019','SRC-L1-004',NULL,NULL,NULL,NULL,NULL),
 (200,'Database Sources',     'HR Acquired Competencies',            'SRC-020','SRC-L1-001',NULL,NULL,NULL,NULL,NULL),
 (210,'Database Sources',     'HR Required Competencies',            'SRC-021','SRC-L1-006',NULL,NULL,NULL,NULL,NULL),
 (220,'Database Sources',     'HR Required Competencies by Position','SRC-022','SRC-L1-007',NULL,NULL,NULL,NULL,NULL),
 (230,'Database Sources',     'HR Employee Performance Appraisal',   'SRC-023','SRC-L2-003',NULL,NULL,NULL,NULL,NULL),
 (240,'Database Sources',     'HR Employee Contract Renewal',        'SRC-024','SRC-L2-005',NULL,NULL,NULL,NULL,NULL),
 (250,'Database Sources',     'HR Employee Promotion Movement',      'SRC-025','SRC-L2-004',NULL,NULL,NULL,NULL,NULL),
 (260,'Database Sources',     'HR Employee Leave',                   'SRC-026','SRC-L2-001',NULL,NULL,NULL,NULL,NULL),
 (270,'Database Sources',     'HR Employee Claims',                  'SRC-027','SRC-L2-002',NULL,NULL,NULL,NULL,NULL);

INSERT INTO dbo.MF_OPENAI_ACES
    (SRL_NO, INDX_NAME, DATA_SRC, MDULE_ID, DATA_ACES_ID,
     COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO,
     CREA_DATE, CREA_BY, TIME_LOG, USER_LOG)
SELECT r.SRL_NO, r.INDX_NAME, r.DATA_SRC, r.MDULE_ID, r.DATA_ACES_ID,
       r.COMP_CODE, r.DOC_TYPE, r.DEPT_CODE, r.RUN_NO, r.LINE_NO,
       GETDATE(), 'eplatform', GETDATE(), 'eplatform'
FROM @rows r
WHERE NOT EXISTS (SELECT 1 FROM dbo.MF_OPENAI_ACES a
                  WHERE a.INDX_NAME = r.INDX_NAME
                    AND a.DATA_SRC  = r.DATA_SRC
                    AND a.MDULE_ID  = r.MDULE_ID);

PRINT CAST(@@ROWCOUNT AS NVARCHAR(10)) + ' row(s) inserted.';
GO

/* Not included: hr-knowledge and hr-cv, both using ResumeApplicant. Those
   indexes are agent-only, and the agent side is not built yet. They would be
   SRC-L3-001 and SRC-L3-002. */

/* ===========================================================================
   5. The data access filter -- NOT ENABLED. See the note at the top.
   Enabling this hides every datasource from every non-admin user, because
   USER resolves to dbo and SV_SC_ACCESS then returns only its '%' row.
   For it to filter rather than deny, each MecWise user needs their own
   SQL Server login.
   =========================================================================== */
/*
ALTER VIEW [dbo].[SV_MF_OPENAI_ACES]
AS
SELECT * FROM MF_OPENAI_ACES E
WHERE EXISTS (SELECT TOP 1 1
              FROM SV_SC_ACCESS A
              WHERE A.TBL_ID = 'MF_OPENAI_ACES'
                AND E.DATA_ACES_ID LIKE A.DATA_ACES_ID);
GO
*/

/* To undo section 5:
ALTER VIEW [dbo].[SV_MF_OPENAI_ACES] AS SELECT * FROM MF_OPENAI_ACES;
GO
*/


/* ===========================================================================
   6. Checks
   =========================================================================== */

/* Every row and its level. */
SELECT SRL_NO, INDX_NAME, DATA_SRC, MDULE_ID, DATA_ACES_ID
FROM dbo.MF_OPENAI_ACES
ORDER BY DATA_ACES_ID;

/* Registration resolved for the current connection.
   Run as a normal user, not sa -- as sa this returns the '%' row and tells
   you nothing. */
SELECT * FROM SV_SC_ACCESS WHERE TBL_ID = 'MF_OPENAI_ACES';

/* Who the database thinks you are. Anything other than the MecWise user id
   means the filter in section 5 cannot identify this user. */
SELECT USER AS CONNECTED_AS;

/* Whether MecWise users have SQL Server logins at all. Empty means no. */
SELECT p.USER_ID, l.name AS SQL_LOGIN
FROM SC_USER_PROFILE p
LEFT JOIN sys.server_principals l ON l.name = p.USER_ID
WHERE p.USER_ID IN ('0001_TEST', 'eplatform');
