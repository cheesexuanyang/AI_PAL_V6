/* ============================================================================
   view-builder-agent.sql -- the View Builder agent (AI Pal), test record
   ----------------------------------------------------------------------------
   One AGENTIC_AI header + one AGENTIC_AI_DETL row of SRC_TYPE = VIEW. The row
   turns the View Builder skill on (AgentService -> ViewBuilderPlugin); the
   skill's own rules live in code (ViewBuilderPlugin.BuildInstruction), the
   header holds only the short prompt. Needs the catalogue
   (AI_VIEW_CATALOG.sql, rebuilt, plus the JoinMiner) on the same database.

   The Agentic AI Configuration screen does not list VIEW among its source
   types yet (its dropdown is designer metadata): until that is added, this
   row is made here. Re-runnable: guarded by NOT EXISTS.
   3 Dec 2026.
   ============================================================================ */
SET NOCOUNT ON;
DECLARE @COMP NVARCHAR(4) = N'SDA', @DOC NVARCHAR(3) = N'AGT', @DEPT NVARCHAR(3) = N'GEN', @RUN NVARCHAR(10) = N'2612000001';
DECLARE @BY NVARCHAR(30) = N'eplatform';

IF NOT EXISTS (SELECT 1 FROM dbo.AGENTIC_AI WHERE COMP_CODE = @COMP AND DOC_TYPE = @DOC AND DEPT_CODE = @DEPT AND RUN_NO = @RUN)
INSERT INTO dbo.AGENTIC_AI (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG,
                           AGT_NAME, AGT_DESC, SYSTEM_PROMPT, MODEL_ID, RETAIN_HIST, CITE_SOURCES, FALLBACK_GEN)
VALUES (@COMP, @DOC, @DEPT, @RUN, 10, GETDATE(), GETDATE(), @BY, GETDATE(), @BY,
        N'View Builder Agent',
        N'Designs a database view from a request in plain words, for Adhoc Query and reports. Admins only.',
        N'You are the View Builder agent for MecWise HR. You help an administrator design a database view from a request in plain words, using the catalogue tools. Follow the VIEW BUILDER SKILL instructions exactly.',
        N'gpt-5.4', N'0', N'0', N'0');

IF NOT EXISTS (SELECT 1 FROM dbo.AGENTIC_AI_DETL WHERE COMP_CODE = @COMP AND DOC_TYPE = @DOC AND DEPT_CODE = @DEPT AND RUN_NO = @RUN AND LINE_NO = 10)
INSERT INTO dbo.AGENTIC_AI_DETL (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG,
                                SRC_TYPE, SRC_NAME, SRC_DESC)
VALUES (@COMP, @DOC, @DEPT, @RUN, 10, GETDATE(), GETDATE(), @BY, GETDATE(), @BY,
        N'VIEW', N'View Builder catalogue', N'The index cards of the database (AI_VIEW_CATALOG): names, captions, counts and join hints. No data.');

SELECT RUN_NO, AGT_NAME, MODEL_ID FROM dbo.AGENTIC_AI WHERE COMP_CODE = @COMP AND RUN_NO = @RUN;
SELECT RUN_NO, LINE_NO, SRC_TYPE, SRC_NAME FROM dbo.AGENTIC_AI_DETL WHERE COMP_CODE = @COMP AND RUN_NO = @RUN;
