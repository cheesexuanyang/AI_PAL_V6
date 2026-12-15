/*
    Readable lists for the Employee and Agent tabs of AI Employee Group (AI_EMPE_GRP_BLZ).
    The tables only hold codes; these views add the employee name and the agent name.
    Browses AI_EMPE_GRP_DETL_B and AI_EMPE_GRP_AGT_B select from them. Each keeps the table's
    key columns, which the grids need to open a row. Re-running is safe.
*/

/* Employee tab: members of a group, with their names. */
CREATE OR ALTER VIEW [dbo].[SV_AI_EMPE_GRP_DETL_LIST]
AS
SELECT m.COMP_CODE,
       m.EMPE_GRP_ID,
       m.EMPE_ID,
       e.EMPE_NAME
FROM dbo.AI_EMPE_GRP_DETL m
LEFT JOIN dbo.SV_EMPE_PROFILE_DESC e
       ON e.COMP_CODE = m.COMP_CODE AND e.EMPE_ID = m.EMPE_ID;
GO

/* Agent tab: agents granted to a group, with their names. */
CREATE OR ALTER VIEW [dbo].[SV_AI_EMPE_GRP_AGT_LIST]
AS
SELECT g.COMP_CODE,
       g.EMPE_GRP_ID,
       g.SRL_NO,
       g.AGT_DOC_TYPE,
       g.AGT_DEPT_CODE,
       g.AGT_RUN_NO,
       g.AGT_LINE_NO,
       a.AGT_NAME,
       g.EFF_DATE_FR,
       g.EFF_DATE_TO,
       g.AGT_REMK
FROM dbo.AI_EMPE_GRP_AGT g
LEFT JOIN dbo.AGENTIC_AI a
       ON  a.COMP_CODE = g.COMP_CODE
       AND a.DOC_TYPE  = g.AGT_DOC_TYPE
       AND a.DEPT_CODE = g.AGT_DEPT_CODE
       AND a.RUN_NO    = g.AGT_RUN_NO
       AND a.LINE_NO   = g.AGT_LINE_NO;
GO

GRANT SELECT ON SV_AI_EMPE_GRP_DETL_LIST TO SDA_ROLE
GO
GRANT SELECT ON SV_AI_EMPE_GRP_DETL_LIST TO HR_ROLE
GO
GRANT SELECT ON SV_AI_EMPE_GRP_AGT_LIST TO SDA_ROLE
GO
GRANT SELECT ON SV_AI_EMPE_GRP_AGT_LIST TO HR_ROLE
GO
