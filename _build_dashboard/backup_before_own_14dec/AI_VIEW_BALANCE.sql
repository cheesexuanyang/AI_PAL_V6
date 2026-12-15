/* AI_VIEW_BALANCE (14-Dec-2026): the View Builder list's balance marks, read by the Dashboard component.
   A balance is a figure at one point in time (a leave balance, a claim entitlement) written again on every period's record.
   Added up over every record it counts the same days several times (balances 10, 12 and 14 over three years = 14 days, not 36).
   For a view marked here, the dashboard reads each balance column on the latest record only - one per PER_COLS, the newest by
   LATEST_BY - so a total adds each employee's current figure once. Row counts and every other column are as before.
   Views not listed here are read as before. Safe to run again (creates the table once, then updates the two rows).
   Run: sqlcmd -S <server> -d <database> -E -C -f i:65001 -i AI_VIEW_BALANCE.sql */

IF OBJECT_ID('dbo.AI_VIEW_BALANCE') IS NULL
CREATE TABLE dbo.AI_VIEW_BALANCE (
    OBJ_NAME   NVARCHAR(128)  NOT NULL,        -- the view
    BAL_COLS   NVARCHAR(2000) NOT NULL,        -- its balance columns, comma separated
    PER_COLS   NVARCHAR(500)  NOT NULL,        -- one balance per these columns: "EMPE_ID, LEAV_TYPE"
    LATEST_BY  NVARCHAR(500)  NOT NULL,        -- the latest record: newest first by these columns
    NOTE       NVARCHAR(500)  NULL,            -- why, in plain words
    TIME_LOG   DATETIME       NULL,
    USER_LOG   NVARCHAR(30)   NULL,
    CONSTRAINT PK_AI_VIEW_BALANCE PRIMARY KEY (OBJ_NAME)
);
GO

MERGE dbo.AI_VIEW_BALANCE AS t
USING (VALUES
    (N'SV_LEV_EMPE_ETLMT_DETL_DESC',
     N'BF_AMT, CURR_YR_LEAV_AMT, LEAV_ETD, LEAV_UTD, LEAV_ADJ, LEAV_ADJ_SRVC_YR, LEAV_BAL, YR1_BF, YR2_BF, RSRV_NUM_1, RSRV_NUM_2, RSRV_NUM_3, FULL_YR_ETLMT, PREV_ETLMT, BF_EXPIRY_DAYS, LEAV_BAL_YR, LEAV_BAL_ETD, POST_PERD, POST_PERD_ETLMT, POST_PERD_MP1, POST_PERD_ETLMT_MP1, POST_PERD_MP2, POST_PERD_ETLMT_MP2, DAYS_PER_WEEK, ACC_UTD, CALC_ETLMT, CALC_YR1_BF, CALC_YR2_BF, CALC_LEAV_ETD, BF_FORFEIT, WTHHLD_MTHS, SUB_LEAV_USED, APLN_BAL',
     N'EMPE_ID, LEAV_TYPE',
     N'EFF_DATE_FR, SRL_NO, LINE_NO',
     N'One record per employee, leave type and period; every figure is for its period (about 3 periods per employee and leave type), so only the latest period counts.'),
    (N'SV_CLM_TRNS_MOBILE_DETL',
     N'CLM_ETLMT, CLMD_AMT, CLM_PEND, CLM_BAL_AMT',
     N'EMPE_ID',
     N'EVT_DATE, RUN_NO, LINE_NO',
     N'One record per claim line; entitlement, claimed, pending and balance are the running figures at that claim, so only each employee''s latest claim counts. The claim amounts still add up.')
) AS s (OBJ_NAME, BAL_COLS, PER_COLS, LATEST_BY, NOTE)
ON t.OBJ_NAME = s.OBJ_NAME
WHEN MATCHED THEN UPDATE SET BAL_COLS = s.BAL_COLS, PER_COLS = s.PER_COLS, LATEST_BY = s.LATEST_BY, NOTE = s.NOTE, TIME_LOG = GETDATE(), USER_LOG = N'AI_PAL'
WHEN NOT MATCHED THEN INSERT (OBJ_NAME, BAL_COLS, PER_COLS, LATEST_BY, NOTE, TIME_LOG, USER_LOG)
     VALUES (s.OBJ_NAME, s.BAL_COLS, s.PER_COLS, s.LATEST_BY, s.NOTE, GETDATE(), N'AI_PAL');
GO
