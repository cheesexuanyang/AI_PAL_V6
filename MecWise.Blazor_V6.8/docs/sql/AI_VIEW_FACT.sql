/* ===========================================================================================================================
   AI_VIEW_FACT.sql - View Builder step 3 (7 Dec 2026): MEASURED facts about the sources the agent uses most.
   Our own tables (not framework). Filled by the fact job (ChatApp\ViewBuilder\FactMiner.cs; run it with
   C:\AI_PAL_V5\_build_view_builder\tests\fact_miner). Run this script first; running it again keeps the measured facts.

     AI_VIEW_FACT_TARGET  which sources are measured, and why (the ~150 "trusted" ones)
     AI_VIEW_FACT         per source and company: real rows, employees, the columns that make a row unique, how it went
     AI_VIEW_FACT_COL     per source, company and column: how many rows have a value, how many different values

   The catalogue's ROW_CNT of a view is the row count of its biggest BASE table (563,647 for many unrelated views), so the
   agent could not tell a 2-row view from a 186-row one. These facts are per company and measured on the view itself.
   No values are kept: counts only.
   =========================================================================================================================== */
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AI_VIEW_FACT_TARGET') IS NULL
    CREATE TABLE dbo.AI_VIEW_FACT_TARGET (
        OBJ_NAME  NVARCHAR(128) NOT NULL CONSTRAINT PK_AI_VIEW_FACT_TARGET PRIMARY KEY,
        REASON    NVARCHAR(200) NULL,
        ADDED_ON  DATETIME      NOT NULL CONSTRAINT DF_AI_VIEW_FACT_TARGET_ADDED DEFAULT (GETDATE()));

IF OBJECT_ID('dbo.AI_VIEW_FACT') IS NULL
    CREATE TABLE dbo.AI_VIEW_FACT (
        OBJ_NAME     NVARCHAR(128) NOT NULL,
        COMP_CODE    NVARCHAR(10)  NOT NULL,          -- '*' = the whole source (when it could not be measured per company)
        ROW_CNT      BIGINT        NULL,
        EMPE_CNT     BIGINT        NULL,              -- different EMPE_ID (null: the source has no EMPE_ID)
        KEY_COLS     NVARCHAR(400) NULL,              -- the fewest key columns (in key order) that make every row unique, comma-separated
        KEY_CNT      BIGINT        NULL,              -- different values of KEY_COLS (= ROW_CNT when they are unique)
        STATUS       NVARCHAR(20)  NOT NULL,          -- ok / slow (no answer within the time cap, even for the rows only) / error
        NOTE         NVARCHAR(400) NULL,              -- "rows only (...)" when the full count was too slow or failed; "no rows at all"
                                                      -- (one '*' row with ROW_CNT 0); the error message of a source that cannot be read
        SECONDS      DECIMAL(9,1)  NULL,
        MEASURED_ON  DATETIME      NOT NULL,
        CONSTRAINT PK_AI_VIEW_FACT PRIMARY KEY (OBJ_NAME, COMP_CODE));

IF OBJECT_ID('dbo.AI_VIEW_FACT_COL') IS NULL
    CREATE TABLE dbo.AI_VIEW_FACT_COL (
        OBJ_NAME      NVARCHAR(128) NOT NULL,
        COMP_CODE     NVARCHAR(10)  NOT NULL,
        COL_NAME      NVARCHAR(128) NOT NULL,
        FILLED        BIGINT        NULL,             -- rows with a value
        DISTINCT_CNT  BIGINT        NULL,             -- different values (null: not counted for this type)
        CONSTRAINT PK_AI_VIEW_FACT_COL PRIMARY KEY (OBJ_NAME, COMP_CODE, COL_NAME));
GO

/* ---------------------------------------------------------------------------------------------------------------------------
   Which sources: fixed rules, never the held-out exam questions (81-90), so that set stays a fair test.
   --------------------------------------------------------------------------------------------------------------------------- */
-- 1. every source with a checked purpose note (the traps too: their facts show why they are wrong)
INSERT INTO dbo.AI_VIEW_FACT_TARGET (OBJ_NAME, REASON)
SELECT p.OBJ_NAME, 'purpose note'
FROM dbo.AI_VIEW_PURPOSE p
WHERE NOT EXISTS (SELECT 1 FROM dbo.AI_VIEW_FACT_TARGET t WHERE t.OBJ_NAME = p.OBJ_NAME)
  AND EXISTS (SELECT 1 FROM dbo.AI_VIEW_CATALOG c WHERE c.OBJ_NAME = p.OBJ_NAME);

-- 2. the views other views read most (SV_ / RV_ / QV_ / BV_), with a company column, rows, not a history copy, changed in the
--    last two years, no customer suffix
INSERT INTO dbo.AI_VIEW_FACT_TARGET (OBJ_NAME, REASON)
SELECT TOP (90) c.OBJ_NAME, 'read by ' + CAST(c.REF_CNT AS NVARCHAR(10)) + ' views'
FROM dbo.AI_VIEW_CATALOG c
WHERE c.OBJ_TYPE = 'VIEW' AND (c.OBJ_NAME LIKE 'SV[_]%' OR c.OBJ_NAME LIKE 'RV[_]%' OR c.OBJ_NAME LIKE 'QV[_]%' OR c.OBJ_NAME LIKE 'BV[_]%')
  AND c.HAS_COMP_CODE = 1 AND c.IS_HISTORY = 0 AND ISNULL(c.ROW_CNT, 0) > 0
  AND (c.LAST_CHANGE IS NULL OR c.LAST_CHANGE >= DATEADD(YEAR, -2, GETDATE()))
  AND c.OBJ_NAME NOT LIKE '%[_]SB' AND c.REF_CNT > 0
  AND NOT EXISTS (SELECT 1 FROM dbo.AI_VIEW_FACT_TARGET t WHERE t.OBJ_NAME = c.OBJ_NAME)
ORDER BY c.REF_CNT DESC, c.OBJ_NAME;

-- 3. the sources the agent picked for the tuned exam questions (1-75, 7 Dec 2026): the wrong picks included, so the agent sees why
INSERT INTO dbo.AI_VIEW_FACT_TARGET (OBJ_NAME, REASON)
SELECT v.OBJ_NAME, 'picked by the agent in the exam (tuned questions)'
FROM (VALUES (N'CLM_TRNS_TPT'), (N'EMPE_PROFILE'), (N'LEV_MF_TYPE'), (N'LEV_MF_VACATION'), (N'MF_NATIONALITY'), (N'MF_RACE'), (N'ORG_UNIT_HDR'),
             (N'QV_CLM_TRNS_CLM_TYPE_BAL'), (N'QV_LEV_EMPE_TRNS_WITH_HOD'), (N'RV_CLM_TRNS_MED'), (N'RV_LEV_APLN_PEND_APRV'), (N'RV_LEV_EMPE_REC'),
             (N'RV_LV_EMPE_INDV_MC'), (N'RV_PYMT_ALLOC_COST_MTH'), (N'SV_ACTIVE_LIST_CURR_BY_PERIOD'), (N'SV_CLM_EMPE_PROFILE'), (N'SV_CLM_TRNS_CLAIM'),
             (N'SV_CLM_TRNS_MED'), (N'SV_CLM_TRNS_TPT'), (N'SV_CLM_TRNS_TPT_APRV'), (N'SV_EMPE_BANK'), (N'SV_EMPE_NEXT_OF_KIN'), (N'SV_EMPE_PROFILE'),
             (N'SV_EMPE_PROFILE_AGNCY_DESC'), (N'SV_EMPE_PROFILE_SB'), (N'SV_EMPE_RELATION'), (N'SV_GET_EMPE_APVR'), (N'SV_GET_EMPE_APVR_CATEGORISED'),
             (N'SV_GET_EMPE_APVR_ROW'), (N'SV_LEV_APLN'), (N'SV_LEV_EMPE_DESN'), (N'SV_LEV_EMPE_ETLMT_DETL_DESC'), (N'SV_LEV_EMPE_PGRS_CURR'),
             (N'SV_LEV_EMPE_PROFILE'), (N'SV_LEV_MF_TYPE'), (N'SV_MF_COUNTRY'), (N'SV_MF_COURSE'), (N'SV_MF_DESN'), (N'SV_MF_PAYR_TRNS'), (N'SV_MF_PAY_CENTRE'),
             (N'SV_MF_RELATION'), (N'SV_MF_SCH_OF_SRVC_APPT'), (N'SV_ORG_UNIT_DESC'), (N'SV_PAYR_BAT_DETL'), (N'SV_PAYR_BAT_REGRY'), (N'SV_PAYR_PYMT_EMPE_DTL'),
             (N'SV_PGRS_EMPE_CURR_ALL'), (N'SV_PGRS_MGT_SAL_CURR'), (N'SV_PGRS_MGT_SAL_CURR_ACTIVE'), (N'SV_POS_MGT_HOD_IMMD_SPVR_CURR'), (N'SV_PRFM_REVW_DESC'),
             (N'SV_PRFM_REVW_EMPE_ALL'), (N'SV_TMS_EMPE_PGRS_CURR'), (N'SV_TMS_EMPE_PROFILE'), (N'SV_TMS_TIMESHEET_TOT_OT_HRS'), (N'SV_TMS_TIME_IN_EMPE_NME'),
             (N'SV_TMS_TIME_IN_EMPE_NME_PLAN'), (N'SV_TMS_TIME_IN_OUT_STAT'), (N'SV_TRG_APPL_NOM_ATTEND_NOM'), (N'SV_TRG_SCDL'), (N'SV_WF_REQUEST')) v(OBJ_NAME)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AI_VIEW_FACT_TARGET t WHERE t.OBJ_NAME = v.OBJ_NAME)
  AND EXISTS (SELECT 1 FROM dbo.AI_VIEW_CATALOG c WHERE c.OBJ_NAME = v.OBJ_NAME);

SELECT REASON = CASE WHEN REASON LIKE 'read by%' THEN 'most read' ELSE REASON END, COUNT(*) AS SOURCES
FROM dbo.AI_VIEW_FACT_TARGET GROUP BY CASE WHEN REASON LIKE 'read by%' THEN 'most read' ELSE REASON END;
SELECT COUNT(*) AS TARGETS FROM dbo.AI_VIEW_FACT_TARGET;
