/* ============================================================================
   UP_MF_OPENAI_ACES -- CRUD procedure for MF_OPENAI_ACES
   ----------------------------------------------------------------------------
   Update and delete match on SRL_NO as well, since it is part of the key, and
   the update therefore does not set it.

   CP_CHK_RIGHTS refuses every command unless MF_OPENAI_ACES is registered in
   SC_MDULE_TBL -- see MF_OPENAI_ACES.sql.
   ============================================================================ */

Create Procedure [dbo].[UP_MF_OPENAI_ACES]
       @RET_VAL INTEGER OUTPUT,
       @CMD NVARCHAR(2),
       @COMP_CODE NVARCHAR(4),
       @DOC_TYPE NVARCHAR(3),
       @DEPT_CODE NVARCHAR(3),
       @RUN_NO NVARCHAR(10),
       @LINE_NO NUMERIC(8,0),
       @SRL_NO NUMERIC(8,0),
       @DATA_SRC NVARCHAR(100),
       @DATA_ACES_ID NVARCHAR(50),
       @CREA_DATE DATETIME,
       @CREA_BY NVARCHAR(30),
       @TIME_LOG DATETIME,
       @USER_LOG NVARCHAR(30)
As
Declare @ERR_NO INT
Set @ERR_NO = 0
Exec @RET_VAL = CP_CHK_RIGHTS @CMD, N'MF_OPENAI_ACES'
If (@RET_VAL <> 0)
Begin
    Return @RET_VAL
End
Set @TIME_LOG = dbo.GetLocDate()

If (@CMD = N'I')
Begin
	Insert Into MF_OPENAI_ACES (
        COMP_CODE,
        DOC_TYPE,
        DEPT_CODE,
        RUN_NO,
        LINE_NO,
        SRL_NO,
        DATA_SRC,
        DATA_ACES_ID,
        CREA_DATE,
        CREA_BY,
        TIME_LOG,
        USER_LOG)
	Values(
        @COMP_CODE,
        @DOC_TYPE,
        @DEPT_CODE,
        @RUN_NO,
        @LINE_NO,
        @SRL_NO,
        @DATA_SRC,
        @DATA_ACES_ID,
        @TIME_LOG,
        @USER_LOG,
        @TIME_LOG,
        @USER_LOG)
	Set @ERR_NO = @@ERROR
End
If (@CMD = N'U')
Begin
	Update MF_OPENAI_ACES Set
       DATA_SRC=@DATA_SRC,
       DATA_ACES_ID=@DATA_ACES_ID,
       TIME_LOG=@TIME_LOG,
       USER_LOG=@USER_LOG
	Where COMP_CODE=@COMP_CODE
	And DOC_TYPE=@DOC_TYPE
	And DEPT_CODE=@DEPT_CODE
	And RUN_NO=@RUN_NO
	And LINE_NO=@LINE_NO
	And SRL_NO=@SRL_NO
	Set @ERR_NO = @@ERROR
End
If (@CMD = N'D')
Begin
	Delete From MF_OPENAI_ACES
	Where COMP_CODE=@COMP_CODE
	And DOC_TYPE=@DOC_TYPE
	And DEPT_CODE=@DEPT_CODE
	And RUN_NO=@RUN_NO
	And LINE_NO=@LINE_NO
	And SRL_NO=@SRL_NO
	Set @ERR_NO = @@ERROR
End
Set @RET_VAL = @ERR_NO
GO

GRANT EXEC ON dbo.[UP_MF_OPENAI_ACES] TO SDA_ROLE
GO

GRANT EXEC ON dbo.[UP_MF_OPENAI_ACES] TO HR_ROLE
GO
