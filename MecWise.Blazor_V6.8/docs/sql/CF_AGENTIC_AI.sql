/*
    CF_AGENTIC_AI -- the AI agents whose header Data Access ID a user's groups reach.
    Same pattern as CF_MF_OPENAI_ACES. The application also requires every document
    and database source an agent reads to be entitled to the user, so an agent can
    never reach data the chat would hide.

    Requires CF_AIPAL_SC_ACCESS.sql to have been run first.
*/

/* 1. Link the agent table to the AI-AGENT module, so the Data Access IDs on the AI
      groups (e.g. SRC-L1-%) apply to agents as well as to datasources. */
IF NOT EXISTS (SELECT 1 FROM SC_MDULE_TBL WHERE TBL_ID = 'AGENTIC_AI' AND MDULE_ID = 'AI-AGENT')
    INSERT INTO SC_MDULE_TBL
        (TBL_ID, MDULE_ID, SEL_FLAG, DEL_FLAG, INS_FLAG, UPD_FLAG, ACES_TYPE_ID, TIME_LOG, USER_LOG)
    VALUES
        ('AGENTIC_AI', 'AI-AGENT', 1, 0, 0, 0, NULL, GETDATE(), SYSTEM_USER);
GO

/* 2. The function */
CREATE OR ALTER FUNCTION [dbo].[CF_AGENTIC_AI]
(
    @USER VARCHAR(100)
)
RETURNS TABLE
AS
RETURN
(
    SELECT E.*
    FROM AGENTIC_AI E
    WHERE EXISTS (
        SELECT 1
        FROM dbo.CF_AIPAL_SC_ACCESS(@USER) A
        WHERE A.TBL_ID = 'AGENTIC_AI'
          AND E.DATA_ACES_ID LIKE A.DATA_ACES_ID
    )
);
GO

GRANT SELECT ON CF_AGENTIC_AI TO SDA_ROLE
GO
GRANT SELECT ON CF_AGENTIC_AI TO HR_ROLE
GO

/* Test -- replace the user with one from the target database:
SELECT RUN_NO, AGT_NAME, DATA_ACES_ID FROM dbo.CF_AGENTIC_AI('0001_TEST');
*/
