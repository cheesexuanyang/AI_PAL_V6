/* ============================================================================
   Agent datasource entitlement -- MF_OPENAI_ACES rows
   ----------------------------------------------------------------------------
   Adds the entitlement rows the agent side needs. No schema change: these are
   ordinary MF_OPENAI_ACES rows, the same table the chat side already uses.

   BEFORE RUNNING
   1. Create the modules on the Project Definition screen (DDM_SC_MDULE_REF_BS),
      ticking Select only. Watch for trailing spaces in the Module ID.
   2. Replace the three placeholders below with those module IDs.
   3. After running, add each module to a security group that has users in it.
      Creating a module and its row grants nobody anything until step 3 is done.

   Re-runnable: every insert is guarded by NOT EXISTS on the unique key
   (INDX_NAME, DATA_SRC, MDULE_ID), so running twice adds nothing.
   ============================================================================ */

SET NOCOUNT ON;
GO

/* ---------------------------------------------------------------------------
   Module IDs -- fill these in.
   Using the sensitivity split: resume data, employee records, and competency
   reference data each get their own module.
   --------------------------------------------------------------------------- */
DECLARE @MOD_RESUME     nvarchar(100) = N'SRC-0??';  -- hr-knowledge + hr-cv (candidate resumes)
DECLARE @MOD_HR_RECORDS nvarchar(100) = N'SRC-0??';  -- per-employee records (leave, claims, appraisal...)
DECLARE @MOD_HR_REF     nvarchar(100) = N'SRC-0??';  -- competency / career reference data

DECLARE @CREA_BY nvarchar(100) = N'SYSTEM';          -- or your user id

/* Refuse to run with the placeholders still in place. */
IF @MOD_RESUME LIKE N'%?%' OR @MOD_HR_RECORDS LIKE N'%?%' OR @MOD_HR_REF LIKE N'%?%'
BEGIN
    RAISERROR (N'Fill in the module IDs at the top of this script first.', 16, 1);
    SET NOEXEC ON;
END
GO

/* ---------------------------------------------------------------------------
   The rows to add.
   Documents are keyed on (Azure Search index, datasource).
   SQL skills are keyed on the literal index name 'Database Sources' and the
   chat-side TITLE -- the agent reaches that title through RSRV_CHAR_2.
   --------------------------------------------------------------------------- */
DECLARE @rows TABLE (INDX_NAME nvarchar(1000), DATA_SRC nvarchar(500), MDULE_ID nvarchar(100));

/* Candidate resumes -- two indexes, same underlying data, so one module.
   Splitting them would only let someone hold half and still see nothing. */
INSERT INTO @rows VALUES
    (N'hr-knowledge', N'ResumeApplicant', @MOD_RESUME),
    (N'hr-cv',        N'ResumeApplicant', @MOD_RESUME);

/* Agent SQL skills -- per-employee records.
   These reach individual employee data and SQLPlugin does not scope to the
   asking user's EMPE_ID, so anyone entitled can ask about any colleague in
   their company. Keep this module narrow. */
INSERT INTO @rows VALUES
    (N'Database Sources', N'HR Employee Leave',                  @MOD_HR_RECORDS),
    (N'Database Sources', N'HR Employee Claims',                 @MOD_HR_RECORDS),
    (N'Database Sources', N'HR Employee Performance Appraisal',  @MOD_HR_RECORDS),
    (N'Database Sources', N'HR Employee Promotion Movement',     @MOD_HR_RECORDS),
    (N'Database Sources', N'HR Employee Contract Renewal',       @MOD_HR_RECORDS);

/* Agent SQL skills -- competency and career reference data.
   Structural rather than personal: what a role requires, not what a person did. */
INSERT INTO @rows VALUES
    (N'Database Sources', N'HR Acquired Competencies',           @MOD_HR_REF),
    (N'Database Sources', N'HR Career Progression',              @MOD_HR_REF),
    (N'Database Sources', N'HR Competency Assessment',           @MOD_HR_REF),
    (N'Database Sources', N'HR Competency Matrix',               @MOD_HR_REF),
    (N'Database Sources', N'HR Entry Requirements',              @MOD_HR_REF),
    (N'Database Sources', N'HR Required Competencies',           @MOD_HR_REF),
    (N'Database Sources', N'HR Required Competencies by Position', @MOD_HR_REF),
    (N'Database Sources', N'HR Training Gap',                    @MOD_HR_REF);

/* Agent SQL skills on other agents.
   Without a row these agents disappear, so they need entitling even though
   neither looks sensitive. Review the module choice -- if either should be
   open to everyone, change it to '%'. */
INSERT INTO @rows VALUES
    (N'Database Sources', N'Contacts',  @MOD_HR_REF),
    (N'Database Sources', N'Star*Chat', @MOD_HR_REF);

/* Document sources already entitled by the chat work (SRC-008..SRC-012) are
   not repeated here -- the agent side reuses those rows as they are. */

/* ---------------------------------------------------------------------------
   Insert what is missing. SRL_NO follows the MAX+10 convention.
   --------------------------------------------------------------------------- */
DECLARE @INDX_NAME nvarchar(1000), @DATA_SRC nvarchar(500), @MDULE_ID nvarchar(100);
DECLARE @next numeric(18,0), @added int = 0, @skipped int = 0;

DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT INDX_NAME, DATA_SRC, MDULE_ID FROM @rows;
OPEN c;
FETCH NEXT FROM c INTO @INDX_NAME, @DATA_SRC, @MDULE_ID;

WHILE @@FETCH_STATUS = 0
BEGIN
    IF EXISTS (SELECT 1 FROM MF_OPENAI_ACES
               WHERE INDX_NAME = @INDX_NAME
                 AND DATA_SRC  = @DATA_SRC
                 AND RTRIM(LTRIM(MDULE_ID)) = RTRIM(LTRIM(@MDULE_ID)))
    BEGIN
        SET @skipped = @skipped + 1;
    END
    ELSE
    BEGIN
        SELECT @next = ISNULL(MAX(SRL_NO), 0) + 10 FROM MF_OPENAI_ACES;

        INSERT INTO MF_OPENAI_ACES
            (SRL_NO, INDX_NAME, DATA_SRC, MDULE_ID, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG)
        VALUES
            (@next, @INDX_NAME, @DATA_SRC, @MDULE_ID, GETDATE(), @CREA_BY, GETDATE(), @CREA_BY);

        SET @added = @added + 1;
    END

    FETCH NEXT FROM c INTO @INDX_NAME, @DATA_SRC, @MDULE_ID;
END

CLOSE c;
DEALLOCATE c;

PRINT N'Added: '   + CAST(@added   AS nvarchar(10));
PRINT N'Skipped: ' + CAST(@skipped AS nvarchar(10)) + N' (already present)';
GO

SET NOEXEC OFF;
GO

/* ============================================================================
   Checks
   ============================================================================ */

/* What is now entitled, and under which module. */
SELECT INDX_NAME, DATA_SRC, MDULE_ID
FROM MF_OPENAI_ACES
ORDER BY INDX_NAME, DATA_SRC;

/* Any agent SQL skill still without a row -- each of these hides its agent.
   Expect one: agent 2607000005 line 20, whose RSRV_CHAR_2 is NULL. That row
   is unresolvable and should be fixed on the admin screen rather than
   entitled around. */
SELECT d.RUN_NO, d.LINE_NO, d.RSRV_CHAR_2, o.TITLE,
       CASE WHEN o.TITLE IS NULL THEN 'no pointer / dangling'
            ELSE 'no entitlement row' END AS problem
FROM AGENTIC_AI_DETL d
LEFT JOIN SV_MF_OPENAI_DETL o
       ON d.RSRV_CHAR_2 = o.COMP_CODE + '|' + o.DOC_TYPE + '|' + o.DEPT_CODE + '|'
                        + o.RUN_NO + '|' + CAST(o.LINE_NO AS nvarchar(50))
WHERE d.SRC_TYPE = 'SQL'
  AND NOT EXISTS (SELECT 1 FROM MF_OPENAI_ACES a
                  WHERE a.INDX_NAME = 'Database Sources'
                    AND a.DATA_SRC = o.TITLE)
ORDER BY d.RUN_NO, d.LINE_NO;

/* Any agent DOC source without a row -- same effect. */
SELECT DISTINCT d.SRC_REF, d.RSRV_CHAR_1
FROM AGENTIC_AI_DETL d
WHERE d.SRC_TYPE = 'DOC'
  AND d.SRC_REF IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM MF_OPENAI_ACES a
                  WHERE a.INDX_NAME = d.SRC_REF
                    AND a.DATA_SRC = d.RSRV_CHAR_1)
ORDER BY d.SRC_REF;

/* Preview what one user will see. Whatever this returns is what their agent
   dropdown can draw on -- an agent needs every one of its sources in here. */
/*
DECLARE @user nvarchar(100) = N'0001_TEST';
SELECT DISTINCT a.INDX_NAME, a.DATA_SRC
FROM SV_MF_OPENAI_ACES a
WHERE RTRIM(LTRIM(a.MDULE_ID)) = '%'
   OR EXISTS (SELECT 1 FROM SV_SC_USER_MDULE u
              WHERE u.USER_ID = @user
                AND RTRIM(LTRIM(u.MDULE_ID)) LIKE RTRIM(LTRIM(a.MDULE_ID)));
*/
