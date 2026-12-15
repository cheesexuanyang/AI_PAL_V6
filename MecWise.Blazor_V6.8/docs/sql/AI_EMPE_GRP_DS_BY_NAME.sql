/*
    AI_EMPE_GRP_DS: grant a datasource by its NAME, not by one AI model's copy of it.
    (Option 1, approved 07-Oct-2026.)

    Every datasource is copied into each AI model (MF_OPENAI_ACES has one row per model), so
    the 5 columns that pointed at a single copy - DS_DOC_TYPE, DS_DEPT_CODE, DS_RUN_NO,
    DS_LINE_NO, DS_SRL_NO - granted one model only. They become:
        DS_INDX_NAME  = MF_OPENAI_DETL.INDX_NAME   (NULL for database/SQL sources, which have no index)
        DS_DATA_SRC   = MF_OPENAI_ACES.DATA_SRC
    which match the copy in every model, including models added later.

    Change the designer fields (DDM_FIELD) of AI_EMPE_GRP_DS the same way first.
    Existing rows are converted, not deleted. Re-running is safe.
*/

/* 1. The link to one MF_OPENAI_ACES row (created on Devt) - a name points at no single row. */
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_AI_EMPE_GRP_DS_ACES')
    ALTER TABLE AI_EMPE_GRP_DS DROP CONSTRAINT FK_AI_EMPE_GRP_DS_ACES;
GO

/* 2. The two name columns. */
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_INDX_NAME') IS NULL
    ALTER TABLE AI_EMPE_GRP_DS ADD DS_INDX_NAME NVARCHAR(1000) NULL;
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_DATA_SRC') IS NULL
    ALTER TABLE AI_EMPE_GRP_DS ADD DS_DATA_SRC NVARCHAR(100) NULL;
GO

/* 3. Existing rows: take the names from the copy each row pointed at.
      Dynamic SQL, so a re-run after the old columns are gone still compiles. */
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_SRL_NO') IS NOT NULL
    EXEC (N'UPDATE g SET DS_INDX_NAME = d.INDX_NAME, DS_DATA_SRC = a.DATA_SRC
            FROM AI_EMPE_GRP_DS g
            JOIN MF_OPENAI_ACES a ON a.COMP_CODE = g.COMP_CODE AND a.DOC_TYPE = g.DS_DOC_TYPE
                                 AND a.DEPT_CODE = g.DS_DEPT_CODE AND a.RUN_NO = g.DS_RUN_NO
                                 AND a.LINE_NO = g.DS_LINE_NO AND a.SRL_NO = g.DS_SRL_NO
            JOIN MF_OPENAI_DETL d ON d.COMP_CODE = a.COMP_CODE AND d.DOC_TYPE = a.DOC_TYPE
                                 AND d.DEPT_CODE = a.DEPT_CODE AND d.RUN_NO = a.RUN_NO
                                 AND d.LINE_NO = a.LINE_NO
            WHERE g.DS_DATA_SRC IS NULL;');
GO

/* 4. Stop here, changing nothing more, if a row's datasource no longer exists: the old
      columns are still there to look at. */
IF EXISTS (SELECT 1 FROM AI_EMPE_GRP_DS WHERE DS_DATA_SRC IS NULL)
BEGIN
    RAISERROR(N'Some AI_EMPE_GRP_DS rows point at a datasource that no longer exists. Fix or delete them, then run this script again.', 16, 1);
    SET NOEXEC ON;
END
GO

ALTER TABLE AI_EMPE_GRP_DS ALTER COLUMN DS_DATA_SRC NVARCHAR(100) NOT NULL;
GO

/* 5. The old copy-pointing columns. */
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_DOC_TYPE')  IS NOT NULL ALTER TABLE AI_EMPE_GRP_DS DROP COLUMN DS_DOC_TYPE;
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_DEPT_CODE') IS NOT NULL ALTER TABLE AI_EMPE_GRP_DS DROP COLUMN DS_DEPT_CODE;
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_RUN_NO')    IS NOT NULL ALTER TABLE AI_EMPE_GRP_DS DROP COLUMN DS_RUN_NO;
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_LINE_NO')   IS NOT NULL ALTER TABLE AI_EMPE_GRP_DS DROP COLUMN DS_LINE_NO;
IF COL_LENGTH('AI_EMPE_GRP_DS', 'DS_SRL_NO')    IS NOT NULL ALTER TABLE AI_EMPE_GRP_DS DROP COLUMN DS_SRL_NO;
GO

/* 6. The designer view is SELECT *, which does not pick up column changes by itself. */
IF OBJECT_ID('dbo.SV_AI_EMPE_GRP_DS', 'V') IS NOT NULL
    EXEC sp_refreshview 'dbo.SV_AI_EMPE_GRP_DS';
GO

/* 7. The designer procedure, regenerated for the new columns (parameters in DDM_FIELD order). */
/*
    - Version 6.0.0.0, Created by eplatform on 06-Oct-2026
    - Initial Release for AI_AGENT
    - 07-Oct-2026: datasource by name (DS_INDX_NAME, DS_DATA_SRC) instead of DS_DOC_TYPE..DS_SRL_NO
*/
CREATE OR ALTER PROCEDURE [dbo].[UP_AI_EMPE_GRP_DS]
       @RET_VAL INTEGER OUTPUT,
       @CMD NVARCHAR(2),
       @COMP_CODE NVARCHAR(4),
       @EMPE_GRP_ID NVARCHAR(20),
       @SRL_NO NUMERIC(8,0),
       @EFF_DATE_FR DATETIME,
       @EFF_DATE_TO DATETIME,
       @CREA_DATE DATETIME,
       @CREA_BY NVARCHAR(30),
       @TIME_LOG DATETIME,
       @USER_LOG NVARCHAR(30),
       @DS_REMK NVARCHAR(255),
       @DS_INDX_NAME NVARCHAR(1000),
       @DS_DATA_SRC NVARCHAR(100)
As
Declare @ERR_NO INT
Set @ERR_NO = 0
Exec @RET_VAL = CP_CHK_RIGHTS @CMD, N'AI_EMPE_GRP_DS'
If (@RET_VAL <> 0)
Begin
    Return @RET_VAL
End
Set @TIME_LOG = dbo.GetLocDate()

If (@CMD = N'I')
Begin
	Insert Into AI_EMPE_GRP_DS (
        COMP_CODE,
        EMPE_GRP_ID,
        SRL_NO,
        EFF_DATE_FR,
        EFF_DATE_TO,
        CREA_DATE,
        CREA_BY,
        TIME_LOG,
        USER_LOG,
        DS_REMK,
        DS_INDX_NAME,
        DS_DATA_SRC)
	Values(
        @COMP_CODE,
        @EMPE_GRP_ID,
        @SRL_NO,
        @EFF_DATE_FR,
        @EFF_DATE_TO,
        @TIME_LOG,
        @USER_LOG,
        @TIME_LOG,
        @USER_LOG,
        @DS_REMK,
        @DS_INDX_NAME,
        @DS_DATA_SRC)
	Set @ERR_NO = @@ERROR
End
If (@CMD = N'U')
Begin
	Update AI_EMPE_GRP_DS Set
       EFF_DATE_FR=@EFF_DATE_FR,
       EFF_DATE_TO=@EFF_DATE_TO,
       TIME_LOG=@TIME_LOG,
       USER_LOG=@USER_LOG,
       DS_REMK=@DS_REMK,
       DS_INDX_NAME=@DS_INDX_NAME,
       DS_DATA_SRC=@DS_DATA_SRC
	Where COMP_CODE=@COMP_CODE
	And EMPE_GRP_ID=@EMPE_GRP_ID
	And SRL_NO=@SRL_NO
	Set @ERR_NO = @@ERROR
End
If (@CMD = N'D')
Begin
	Delete From AI_EMPE_GRP_DS
	Where COMP_CODE=@COMP_CODE
	And EMPE_GRP_ID=@EMPE_GRP_ID
	And SRL_NO=@SRL_NO
	Set @ERR_NO = @@ERROR
End
Set @RET_VAL = @ERR_NO
GO

GRANT EXECUTE ON UP_AI_EMPE_GRP_DS TO SDA_ROLE
GO
GRANT EXECUTE ON UP_AI_EMPE_GRP_DS TO HR_ROLE
GO

SET NOEXEC OFF;
GO

/* Check:
SELECT COMP_CODE, EMPE_GRP_ID, SRL_NO, DS_INDX_NAME, DS_DATA_SRC, EFF_DATE_FR, EFF_DATE_TO FROM SV_AI_EMPE_GRP_DS;
*/
