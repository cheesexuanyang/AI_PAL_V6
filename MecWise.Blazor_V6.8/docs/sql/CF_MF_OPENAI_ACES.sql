/*
    CF_MF_OPENAI_ACES -- the AI chat datasources a user may see in one AI model.
    Filters MF_OPENAI_ACES by the selected model (COMP_CODE, DOC_TYPE, DEPT_CODE,
    RUN_NO) and by the user's Data Access IDs.

    Requires CF_AIPAL_SC_ACCESS.sql to have been run first.

    The function is dropped and recreated, which removes any grants on it, so they
    are granted again at the end.
*/
IF OBJECT_ID('dbo.CF_MF_OPENAI_ACES', 'IF') IS NOT NULL
    DROP FUNCTION dbo.CF_MF_OPENAI_ACES;
GO

CREATE FUNCTION [dbo].[CF_MF_OPENAI_ACES]
(
  @USER      VARCHAR(100),
  @COMP_CODE NVARCHAR(4),
  @DOC_TYPE  NVARCHAR(3),
  @DEPT_CODE NVARCHAR(3),
  @RUN_NO    NVARCHAR(10)
)
RETURNS TABLE
AS
RETURN
(
  SELECT DISTINCT d.INDX_NAME, d.MDL_CLAS, a.DATA_SRC
    FROM dbo.MF_OPENAI_ACES a
    INNER JOIN dbo.MF_OPENAI_DETL d
        ON  d.COMP_CODE = a.COMP_CODE
        AND d.DOC_TYPE  = a.DOC_TYPE
        AND d.DEPT_CODE = a.DEPT_CODE
        AND d.RUN_NO    = a.RUN_NO
        AND d.LINE_NO   = a.LINE_NO
   WHERE d.COMP_CODE = @COMP_CODE
     AND d.DOC_TYPE  = @DOC_TYPE
     AND d.DEPT_CODE = @DEPT_CODE
     AND d.RUN_NO    = @RUN_NO
     AND EXISTS ( SELECT 1
                    FROM dbo.CF_AIPAL_SC_ACCESS(@USER) s
                   WHERE s.TBL_ID = 'MF_OPENAI_ACES'
                     AND RTRIM(LTRIM(a.DATA_ACES_ID)) LIKE RTRIM(LTRIM(s.DATA_ACES_ID)) )
);
GO

GRANT SELECT ON CF_MF_OPENAI_ACES TO SDA_ROLE
GO
GRANT SELECT ON CF_MF_OPENAI_ACES TO HR_ROLE
GO

/* Test -- replace the user and model with ones from the target database:
SELECT * FROM dbo.CF_MF_OPENAI_ACES('0001_TEST', 'SDA', 'AIM', 'GEN', '2026000004');
*/
