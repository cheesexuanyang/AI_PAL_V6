/*
    AI access by employee group. Replaces the Data Access ID lookups (CF_MF_OPENAI_ACES,
    CF_AGENTIC_AI) for the AIPal chat and AI agents, which cannot tell ESS users apart.

    An employee may use a datasource or agent when one of their groups grants it:
      - the employee is a member of the group (AI_EMPE_GRP_DETL)
      - the group is active (AI_EMPE_GRP.ACTV = 1)
      - today falls inside the grant's dates; a blank From means "from the start", a blank
        To means "no end", and the To date itself still counts
    Datasources are granted by NAME (AI_EMPE_GRP_DS.DS_INDX_NAME + DS_DATA_SRC), so every AI
    model's copy of the datasource matches.

    Requires AI_EMPE_GRP_DS_BY_NAME.sql to have been run first. Re-running is safe.
*/

/* Datasources: one row per AI model line the employee may use, with the datasource name.
     Documents: the MF_OPENAI_ACES rows -- the only list of datasource names inside an index.
     Database:  the model's SQL lines themselves, named by TITLE (the name the chat and the
                agents match on). They need no MF_OPENAI_ACES row. SRL_NO is NULL for them. */
CREATE OR ALTER FUNCTION [dbo].[CF_AI_EMPE_ACES_DS]
(
    @EMPE_ID   NVARCHAR(15),
    @COMP_CODE NVARCHAR(4)
)
RETURNS TABLE
AS
RETURN
(
    WITH GRANTED AS (
        SELECT s.DS_INDX_NAME, s.DS_DATA_SRC
        FROM dbo.AI_EMPE_GRP_DETL m
        INNER JOIN dbo.AI_EMPE_GRP g
            ON g.COMP_CODE = m.COMP_CODE AND g.EMPE_GRP_ID = m.EMPE_GRP_ID AND g.ACTV = 1
        INNER JOIN dbo.AI_EMPE_GRP_DS s
            ON s.COMP_CODE = m.COMP_CODE AND s.EMPE_GRP_ID = m.EMPE_GRP_ID
        WHERE m.COMP_CODE = @COMP_CODE
          AND m.EMPE_ID   = @EMPE_ID
          AND ISNULL(CAST(s.EFF_DATE_FR AS date), '19000101') <= CAST(dbo.GetLocDate() AS date)
          AND ISNULL(CAST(s.EFF_DATE_TO AS date), '99991231') >= CAST(dbo.GetLocDate() AS date)
    )
    SELECT a.COMP_CODE, a.DOC_TYPE, a.DEPT_CODE, a.RUN_NO, a.LINE_NO, a.SRL_NO,
           d.INDX_NAME, d.MDL_CLAS, a.DATA_SRC
    FROM dbo.MF_OPENAI_ACES a
    INNER JOIN dbo.MF_OPENAI_DETL d
        ON  d.COMP_CODE = a.COMP_CODE
        AND d.DOC_TYPE  = a.DOC_TYPE
        AND d.DEPT_CODE = a.DEPT_CODE
        AND d.RUN_NO    = a.RUN_NO
        AND d.LINE_NO   = a.LINE_NO
    WHERE a.COMP_CODE = @COMP_CODE
      AND d.MDL_CLAS <> 'SQL'
      AND EXISTS ( SELECT 1 FROM GRANTED x
                   WHERE x.DS_DATA_SRC = a.DATA_SRC
                     AND ISNULL(x.DS_INDX_NAME, '') = ISNULL(d.INDX_NAME, '') )

    UNION ALL

    SELECT d.COMP_CODE, d.DOC_TYPE, d.DEPT_CODE, d.RUN_NO, d.LINE_NO, CAST(NULL AS NUMERIC(8,0)),
           d.INDX_NAME, d.MDL_CLAS, d.TITLE
    FROM dbo.MF_OPENAI_DETL d
    WHERE d.COMP_CODE = @COMP_CODE
      AND d.MDL_CLAS = 'SQL'
      AND EXISTS ( SELECT 1 FROM GRANTED x
                   WHERE x.DS_DATA_SRC = d.TITLE
                     AND ISNULL(x.DS_INDX_NAME, '') = '' )
);
GO

/* Agents: the AGENTIC_AI rows the employee may use. */
CREATE OR ALTER FUNCTION [dbo].[CF_AI_EMPE_ACES_AGT]
(
    @EMPE_ID   NVARCHAR(15),
    @COMP_CODE NVARCHAR(4)
)
RETURNS TABLE
AS
RETURN
(
    SELECT e.*
    FROM dbo.AGENTIC_AI e
    WHERE e.COMP_CODE = @COMP_CODE
      AND EXISTS ( SELECT 1
                   FROM dbo.AI_EMPE_GRP_DETL m
                   INNER JOIN dbo.AI_EMPE_GRP g
                       ON g.COMP_CODE = m.COMP_CODE AND g.EMPE_GRP_ID = m.EMPE_GRP_ID AND g.ACTV = 1
                   INNER JOIN dbo.AI_EMPE_GRP_AGT s
                       ON s.COMP_CODE = m.COMP_CODE AND s.EMPE_GRP_ID = m.EMPE_GRP_ID
                   WHERE m.COMP_CODE = @COMP_CODE
                     AND m.EMPE_ID   = @EMPE_ID
                     AND s.AGT_DOC_TYPE  = e.DOC_TYPE
                     AND s.AGT_DEPT_CODE = e.DEPT_CODE
                     AND s.AGT_RUN_NO    = e.RUN_NO
                     AND s.AGT_LINE_NO   = e.LINE_NO
                     AND ISNULL(CAST(s.EFF_DATE_FR AS date), '19000101') <= CAST(dbo.GetLocDate() AS date)
                     AND ISNULL(CAST(s.EFF_DATE_TO AS date), '99991231') >= CAST(dbo.GetLocDate() AS date) )
);
GO

GRANT SELECT ON CF_AI_EMPE_ACES_DS TO SDA_ROLE
GO
GRANT SELECT ON CF_AI_EMPE_ACES_DS TO HR_ROLE
GO
GRANT SELECT ON CF_AI_EMPE_ACES_AGT TO SDA_ROLE
GO
GRANT SELECT ON CF_AI_EMPE_ACES_AGT TO HR_ROLE
GO

/* Test -- replace the employee with one from the target database:
SELECT * FROM dbo.CF_AI_EMPE_ACES_DS('0001_TEST', 'SDA');
SELECT RUN_NO, AGT_NAME FROM dbo.CF_AI_EMPE_ACES_AGT('0001_TEST', 'SDA');
*/
