/*
    "Add Employees" multipick on the AI Employee Group screen (AI_EMPE_GRP_BLZ).

    The button opens browse EMPE_PROFILE_ES with tick boxes. For each ticked employee the
    framework (EpfScreen/ExecMultiPickSelection) calls UPD_PROCE of the EPF_MP row below,
    passing the SQL_STAT keys from the screen (COMP_CODE, EMPE_GRP_ID) followed by the
    PKLT_RTN_FLDS of the picked row (EMPE_ID). It always passes CMD 'U', so the generated
    UP_AI_EMPE_GRP_DETL cannot be used - its 'U' branch only updates and would add no one.
    Same pattern as UP_SC_From_USR_PRF_To_USR_GRP ("Pick from User Profile to User Group").

    Run once per database. Re-running is safe.
*/

/* 1. The procedure: adds one picked employee to the group, skips one already in it. */
CREATE OR ALTER PROCEDURE [dbo].[UP_AI_EMPE_GRP_DETL_MP]
    @RET_VAL     INTEGER OUTPUT,
    @CMD         NVARCHAR(1),
    @COMP_CODE   NVARCHAR(4),
    @EMPE_GRP_ID NVARCHAR(20),
    @EMPE_ID     NVARCHAR(15),
    @USER_LOG    NVARCHAR(30),
    @TIME_LOG    DATETIME
AS
BEGIN
    IF (@USER_LOG IS NULL) SET @USER_LOG = USER;
    IF (@TIME_LOG IS NULL) SET @TIME_LOG = dbo.GetLocDate();

    -- The group must be saved first. Without this, a pick made while the group's own save
    -- failed would leave employees under a group that does not exist.
    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID)
    BEGIN
        RAISERROR(N'Save the AI Employee Group before adding employees to it.', 16, 1);
        SET @RET_VAL = 1;
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM AI_EMPE_GRP_DETL
                   WHERE COMP_CODE = @COMP_CODE AND EMPE_GRP_ID = @EMPE_GRP_ID AND EMPE_ID = @EMPE_ID)
    BEGIN
        INSERT INTO AI_EMPE_GRP_DETL (COMP_CODE, EMPE_GRP_ID, EMPE_ID, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG)
        VALUES (@COMP_CODE, @EMPE_GRP_ID, @EMPE_ID, @TIME_LOG, @USER_LOG, @TIME_LOG, @USER_LOG);
    END

    SET @RET_VAL = @@ERROR;
END
GO

GRANT EXECUTE ON UP_AI_EMPE_GRP_DETL_MP TO SDA_ROLE
GO
GRANT EXECUTE ON UP_AI_EMPE_GRP_DETL_MP TO HR_ROLE
GO

/* 2. The multipick setup row. EPF_MP is per company: set the company the groups belong to. */
DECLARE @COMP_CODE VARCHAR(4) = 'SDA';

IF NOT EXISTS (SELECT 1 FROM EPF_MP WHERE COMP_CODE = @COMP_CODE AND MP_ID = 'AI_EMPE_GRP' AND SERIAL_NO = 10)
    INSERT INTO EPF_MP (COMP_CODE, MP_ID, SERIAL_NO, BRWS_ID, UPD_PROCE, SQL_STAT, PKLT_RTN_FLDS, FORM_MODE,
                        TRGT_TBL, REMK_0, TIME_LOG, USER_LOG)
    VALUES (@COMP_CODE, 'AI_EMPE_GRP', 10, 'EMPE_PROFILE_ES', 'UP_AI_EMPE_GRP_DETL_MP',
            '%<COMP_CODE,EMPE_GRP_ID:v>%s', 'EMPE_ID', 'N',
            'AI_EMPE_GRP_DETL', 'Pick employees into an AI Employee Group', GETDATE(), SYSTEM_USER);
GO

/* 3. Pick Employees inside the Employees row popup (AI_EMPE_GRP_DETL_BLZ, New on the Employees grid), which
      replaces the Add Employees button above. Same list and procedure; FORM_MODE B closes the popup after OK
      (FieldMultiPick.multiPick_OnClose -> HistoryBack). The employee rows have no dates, so SQL_STAT stays the two keys. */
DECLARE @COMP_CODE VARCHAR(4) = 'SDA';

IF NOT EXISTS (SELECT 1 FROM EPF_MP WHERE COMP_CODE = @COMP_CODE AND MP_ID = 'AI_EMPE_GRP_DETL' AND SERIAL_NO = 10)
    INSERT INTO EPF_MP (COMP_CODE, MP_ID, SERIAL_NO, BRWS_ID, UPD_PROCE, SQL_STAT, PKLT_RTN_FLDS, FORM_MODE,
                        TRGT_TBL, REMK_0, TIME_LOG, USER_LOG)
    VALUES (@COMP_CODE, 'AI_EMPE_GRP_DETL', 10, 'EMPE_PROFILE_ES', 'UP_AI_EMPE_GRP_DETL_MP',
            '%<COMP_CODE,EMPE_GRP_ID:v>%s', 'EMPE_ID', 'B',
            'AI_EMPE_GRP_DETL', 'Pick employees in the AI Employee Group Employees popup', GETDATE(), SYSTEM_USER);
GO

/* Check:
SELECT * FROM EPF_MP WHERE MP_ID IN ('AI_EMPE_GRP', 'AI_EMPE_GRP_DETL');
*/
