/* ============================================================================
   Tile Labelling photo list (browse TRN_LABEL_B) -- list view
   ----------------------------------------------------------------------------
   One row per photo (one TRN_LABEL row), plus what the list shows that the
   table itself doesn't have: how many tiles the photo has, how many of them
   are done, how many boxes it has, and a readable status.

   A tile counts as done once it is no longer TO_DO (HAS_BOXES, NO_OBJECTS, or
   NO_PLANTS for the mostly-ground tiles the import skips) -- the same rule as
   the screen's "Tiles done".

   Boxes counts the boxes in use: a box left out of training on Tile Labelling
   (the tile's Use ticks, 17 Nov 2026) is kept with RSRV_CHAR_2 = 'OUT' and
   doesn't count -- the same rule as the screen and the export.

   Safe to run more than once (CREATE OR ALTER). Read-only: changes no data.

   Use it in the Browse Definition: "Select from (View)" = SV_TRN_LABEL_BRWS
   ============================================================================ */

SET NOCOUNT ON;
GO

CREATE OR ALTER VIEW dbo.SV_TRN_LABEL_BRWS AS
SELECT
    h.COMP_CODE,
    h.DOC_TYPE,
    h.DEPT_CODE,
    h.RUN_NO,
    h.LINE_NO,
    h.TRNS_DATE,
    h.BATCH_ID,
    h.USE_CASE,
    h.IMG_NAME,
    h.SRC_IMG_PATH,
    h.AI_MODEL,
    h.DATA_SPLIT,
    ISNULL(t.TILE_CNT, 0)                                      AS TILE_CNT,
    ISNULL(t.DONE_CNT, 0)                                      AS DONE_CNT,
    CONCAT(ISNULL(t.DONE_CNT, 0), N' / ', ISNULL(t.TILE_CNT, 0)) AS DONE_TXT,
    ISNULL(b.BOX_CNT, 0)                                       AS BOX_CNT,
    h.LBL_STS,
    CASE UPPER(ISNULL(h.LBL_STS, N''))
         WHEN N'DONE'        THEN N'Done'
         WHEN N'IN_PROGRESS' THEN N'In progress'
         ELSE N'To do'
    END                                                        AS LBL_STS_DESC,
    h.SUBMIT_ID,
    h.DATA_ACES_ID,
    h.CREA_DATE,
    h.CREA_BY,
    h.TIME_LOG,
    h.USER_LOG
FROM dbo.TRN_LABEL h
LEFT JOIN (
    SELECT COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO,
           COUNT(*)                                                       AS TILE_CNT,
           SUM(CASE WHEN ISNULL(TILE_STS, N'TO_DO') <> N'TO_DO' THEN 1 ELSE 0 END) AS DONE_CNT
    FROM dbo.TRN_LABEL_DETL
    GROUP BY COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO
) t
    ON  t.COMP_CODE = h.COMP_CODE
    AND t.DOC_TYPE  = h.DOC_TYPE
    AND t.DEPT_CODE = h.DEPT_CODE
    AND t.RUN_NO    = h.RUN_NO
LEFT JOIN (
    SELECT COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, COUNT(*) AS BOX_CNT
    FROM dbo.TRN_LABEL_BOX
    WHERE ISNULL(RSRV_CHAR_2, N'') <> N'OUT'          -- left-out boxes don't count
    GROUP BY COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO
) b
    ON  b.COMP_CODE = h.COMP_CODE
    AND b.DOC_TYPE  = h.DOC_TYPE
    AND b.DEPT_CODE = h.DEPT_CODE
    AND b.RUN_NO    = h.RUN_NO;
GO

/* Check: one row per photo (empty until photos are imported) */
SELECT RUN_NO, IMG_NAME, USE_CASE, DONE_TXT, BOX_CNT, LBL_STS_DESC
FROM dbo.SV_TRN_LABEL_BRWS;
GO

/* The browse's SQL (Browse Definition TRN_LABEL_B), same shape as the review list's:

SELECT IMG_NAME, TRNS_DATE, USE_CASE, BATCH_ID, DONE_TXT, BOX_CNT, LBL_STS_DESC,
       COMP_CODE, DEPT_CODE, DOC_TYPE, LINE_NO, RUN_NO
FROM %<:DBOWNER>SV_TRN_LABEL_BRWS
WHERE COMP_CODE = %<=:COMP_CODE>
ORDER BY TRNS_DATE DESC

   Visible columns: Image, Imported, Use case, Batch, Tiles done, Boxes, Status.
   Hidden: the five keys (COMP_CODE, DEPT_CODE, DOC_TYPE, LINE_NO, RUN_NO).
*/

/* To undo:
DROP VIEW dbo.SV_TRN_LABEL_BRWS;
*/
