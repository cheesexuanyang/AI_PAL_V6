/*
    Multi-pick for the Agent and Datasource tabs of AI Employee Group (AI_EMPE_GRP_BLZ).

    The Pick Agent / Pick Datasource button inside the row popup (AI_EMPE_GRP_AGT_BLZ / AI_EMPE_GRP_DS_BLZ)
    becomes a one-step multipick. For each ticked row the framework (EpfScreen/ExecMultiPickSelection) calls
    UPD_PROCE of the EPF_MP row, passing the SQL_STAT values from the popup (COMP_CODE, EMPE_GRP_ID,
    EFF_DATE_FR, EFF_DATE_TO) followed by the PKLT_RTN_FLDS of the picked row. It always passes CMD 'U'.
    Each procedure adds one row with the popup's dates, or skips the item when the group already has it for
    an overlapping period (same rule as message AI_EMPE_GRP_OVERLAP; blank dates are open-ended).
    The framework shows no message, so a skipped item simply does not appear.

    Part 3 adds the two EPF_MP rows (MP_ID AI_EMPE_GRP_AGT and AI_EMPE_GRP_DS). The Multi Pick screen
    (EPF_MP_HDR) has no Add mode, so like AI_EMPE_GRP_MULTIPICK.sql this is done by script.
    FORM_MODE B closes the popup after OK (FieldMultiPick.multiPick_OnClose -> HistoryBack).

    The parameter ORDER matters: the framework fills them by position (SQL_STAT first, then
    PKLT_RTN_FLDS); only USER_LOG and TIME_LOG are matched by name.

    Run once per database. Re-running is safe.
*/

/* 1. Agents: adds one picked agent to the group with the popup's dates, the agent name as remark. */
CREATE OR ALTER PROCEDURE [dbo].[UP_AI_EMPE_GRP_AGT_MP]
    @RET_VAL     INTEGER OUTPUT,
    @CMD         NVARCHAR(1),
    @COMP_CODE   NVARCHAR(4),
    @EMPE_GRP_ID NVARCHAR(20),
    @EFF_DATE_FR DATETIME,
    @EFF_DATE_TO DATETIME,
    @DOC_TYPE    NVARCHAR(3),
    @DEPT_CODE   NVARCHAR(3),
    @RUN_NO      NVARCHAR(10),
    @LINE_NO     NUMERIC(8, 0),
    @AGT_NAME    NVARCHAR(100),
    @USER_LOG    NVARCHAR(30),
    @TIME_LOG    DATETIME
AS
BEGIN
    IF (@USER_LOG IS NULL) SET @USER_LOG = USER;
    IF (@TIME_LOG IS NULL) SET @TIME_LOG = dbo.GetLocDate();

    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID)
    BEGIN
        RAISERROR(N'Save the AI Employee Group before adding agents to it.', 16, 1);
        SET @RET_VAL = 1;
        RETURN;
    END

    IF (@EFF_DATE_FR IS NOT NULL AND @EFF_DATE_TO IS NOT NULL AND CAST(@EFF_DATE_FR AS date) > CAST(@EFF_DATE_TO AS date))
    BEGIN
        RAISERROR(N'Effective Date From must be on or before Effective Date To.', 16, 1);
        SET @RET_VAL = 1;
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP_AGT
                   WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID
                     AND AGT_DOC_TYPE = @DOC_TYPE AND AGT_DEPT_CODE = @DEPT_CODE
                     AND AGT_RUN_NO = @RUN_NO AND AGT_LINE_NO = @LINE_NO
                     AND ISNULL(CAST(@EFF_DATE_FR AS date), '19000101') <= ISNULL(CAST(EFF_DATE_TO AS date), '99991231')
                     AND ISNULL(CAST(@EFF_DATE_TO AS date), '99991231') >= ISNULL(CAST(EFF_DATE_FR AS date), '19000101'))
    BEGIN
        DECLARE @SRL_NO NUMERIC(8, 0) =
            (SELECT ISNULL(MAX(SRL_NO), 0) + 10 FROM AI_EMPE_GRP_AGT WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID);

        INSERT INTO AI_EMPE_GRP_AGT (COMP_CODE, EMPE_GRP_ID, SRL_NO, AGT_DOC_TYPE, AGT_DEPT_CODE, AGT_RUN_NO, AGT_LINE_NO,
                                     EFF_DATE_FR, EFF_DATE_TO, AGT_REMK, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG)
        VALUES (@COMP_CODE, @EMPE_GRP_ID, @SRL_NO, @DOC_TYPE, @DEPT_CODE, @RUN_NO, @LINE_NO,
                @EFF_DATE_FR, @EFF_DATE_TO, NULLIF(LTRIM(RTRIM(@AGT_NAME)), N''), @TIME_LOG, @USER_LOG, @TIME_LOG, @USER_LOG);
    END

    SET @RET_VAL = @@ERROR;
END
GO

GRANT EXECUTE ON UP_AI_EMPE_GRP_AGT_MP TO SDA_ROLE
GO
GRANT EXECUTE ON UP_AI_EMPE_GRP_AGT_MP TO HR_ROLE
GO

/* 2. Datasources: adds one picked datasource with the popup's dates, the datasource name as remark.
      Database datasources have no index (NULL), so the index is compared with ISNULL. */
CREATE OR ALTER PROCEDURE [dbo].[UP_AI_EMPE_GRP_DS_MP]
    @RET_VAL      INTEGER OUTPUT,
    @CMD          NVARCHAR(1),
    @COMP_CODE    NVARCHAR(4),
    @EMPE_GRP_ID  NVARCHAR(20),
    @EFF_DATE_FR  DATETIME,
    @EFF_DATE_TO  DATETIME,
    @DS_INDX_NAME NVARCHAR(1000),
    @DS_DATA_SRC  NVARCHAR(100),
    @USER_LOG     NVARCHAR(30),
    @TIME_LOG     DATETIME
AS
BEGIN
    IF (@USER_LOG IS NULL) SET @USER_LOG = USER;
    IF (@TIME_LOG IS NULL) SET @TIME_LOG = dbo.GetLocDate();

    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID)
    BEGIN
        RAISERROR(N'Save the AI Employee Group before adding datasources to it.', 16, 1);
        SET @RET_VAL = 1;
        RETURN;
    END

    IF (@EFF_DATE_FR IS NOT NULL AND @EFF_DATE_TO IS NOT NULL AND CAST(@EFF_DATE_FR AS date) > CAST(@EFF_DATE_TO AS date))
    BEGIN
        RAISERROR(N'Effective Date From must be on or before Effective Date To.', 16, 1);
        SET @RET_VAL = 1;
        RETURN;
    END

    SET @DS_INDX_NAME = NULLIF(@DS_INDX_NAME, N'');

    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP_DS
                   WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID
                     AND ISNULL(DS_INDX_NAME, N'') = ISNULL(@DS_INDX_NAME, N'') AND DS_DATA_SRC = @DS_DATA_SRC
                     AND ISNULL(CAST(@EFF_DATE_FR AS date), '19000101') <= ISNULL(CAST(EFF_DATE_TO AS date), '99991231')
                     AND ISNULL(CAST(@EFF_DATE_TO AS date), '99991231') >= ISNULL(CAST(EFF_DATE_FR AS date), '19000101'))
    BEGIN
        DECLARE @SRL_NO NUMERIC(8, 0) =
            (SELECT ISNULL(MAX(SRL_NO), 0) + 10 FROM AI_EMPE_GRP_DS WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID);

        INSERT INTO AI_EMPE_GRP_DS (COMP_CODE, EMPE_GRP_ID, SRL_NO, DS_INDX_NAME, DS_DATA_SRC,
                                    EFF_DATE_FR, EFF_DATE_TO, DS_REMK, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG)
        VALUES (@COMP_CODE, @EMPE_GRP_ID, @SRL_NO, @DS_INDX_NAME, @DS_DATA_SRC,
                @EFF_DATE_FR, @EFF_DATE_TO, @DS_DATA_SRC, @TIME_LOG, @USER_LOG, @TIME_LOG, @USER_LOG);
    END

    SET @RET_VAL = @@ERROR;
END
GO

GRANT EXECUTE ON UP_AI_EMPE_GRP_DS_MP TO SDA_ROLE
GO
GRANT EXECUTE ON UP_AI_EMPE_GRP_DS_MP TO HR_ROLE
GO

/* 3. The multipick setup rows. EPF_MP is per company: set the company the groups belong to. */
DECLARE @COMP_CODE VARCHAR(4) = 'SDA';

IF NOT EXISTS (SELECT 1 FROM EPF_MP WHERE COMP_CODE = @COMP_CODE AND MP_ID = 'AI_EMPE_GRP_AGT' AND SERIAL_NO = 10)
    INSERT INTO EPF_MP (COMP_CODE, MP_ID, SERIAL_NO, BRWS_ID, UPD_PROCE, SQL_STAT, PKLT_RTN_FLDS, FORM_MODE,
                        TRGT_TBL, REMK_0, TIME_LOG, USER_LOG)
    VALUES (@COMP_CODE, 'AI_EMPE_GRP_AGT', 10, 'AGENTIC_AI_B', 'UP_AI_EMPE_GRP_AGT_MP',
            '%<COMP_CODE,EMPE_GRP_ID,EFF_DATE_FR,EFF_DATE_TO:v>%s', 'DOC_TYPE,DEPT_CODE,RUN_NO,LINE_NO,AGT_NAME', 'B',
            'AI_EMPE_GRP_AGT', 'Pick agents into an AI Employee Group', GETDATE(), SYSTEM_USER);

IF NOT EXISTS (SELECT 1 FROM EPF_MP WHERE COMP_CODE = @COMP_CODE AND MP_ID = 'AI_EMPE_GRP_DS' AND SERIAL_NO = 10)
    INSERT INTO EPF_MP (COMP_CODE, MP_ID, SERIAL_NO, BRWS_ID, UPD_PROCE, SQL_STAT, PKLT_RTN_FLDS, FORM_MODE,
                        TRGT_TBL, REMK_0, TIME_LOG, USER_LOG)
    VALUES (@COMP_CODE, 'AI_EMPE_GRP_DS', 10, 'AI_EMPE_GRP_DS_PICK_B', 'UP_AI_EMPE_GRP_DS_MP',
            '%<COMP_CODE,EMPE_GRP_ID,EFF_DATE_FR,EFF_DATE_TO:v>%s', 'DS_INDX_NAME,DS_DATA_SRC', 'B',
            'AI_EMPE_GRP_DS', 'Pick datasources into an AI Employee Group', GETDATE(), SYSTEM_USER);
GO

/* Check:
SELECT * FROM EPF_MP WHERE MP_ID IN ('AI_EMPE_GRP_AGT', 'AI_EMPE_GRP_DS');
*/
