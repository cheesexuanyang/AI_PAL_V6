/* ============================================================================
   Tile Labelling screen (TRN_LABEL_BLZ) -- screen wiring
   ----------------------------------------------------------------------------
   Safe to run more than once: every step only changes what is not already right.

   WHAT THIS DOES
   Tells the screen to load its JavaScript (the tile editor), TRN_LABEL_BLZ.js,
   from <WebClient>\wwwroot\js\user-include\.

   It is written in BOTH places the platform keeps it:
     EPF_SCRN.INCLUDE_FILES   what the running screen reads
     DDM_FORMS.INCLUDE_FILES  what the Form Builder writes back when the form is
                              saved. The Form Builder holds this in a hidden box,
                              so without this row a later designer Save would
                              quietly drop the script and the screen would be empty.

   RUN IT AFTER the Program ID has been set and saved in the Form Builder (a Form
   Builder page that was open before this ran still holds the old, empty value).

   NOT DONE HERE -- set in the Form Builder instead, once the DLLs are deployed:
     Program ID = Mecwise.HR.Labelling.Client.LABELLING_BLZ
   (Setting it before the DLL is on the server stops the screen opening.)
   ============================================================================ */

SET NOCOUNT ON;
GO

DECLARE @script NVARCHAR(200) = N'TRN_LABEL_BLZ.js';

/* 1. The running screen */
UPDATE dbo.EPF_SCRN
SET INCLUDE_FILES = @script
WHERE SCRN_ID = N'TRN_LABEL_BLZ'
  AND ISNULL(INCLUDE_FILES, N'') <> @script;
PRINT 'EPF_SCRN: ' + CAST(@@ROWCOUNT AS NVARCHAR(10)) + ' row(s) set.';

/* 2. The Form Builder's copy, so a designer Save keeps it */
UPDATE dbo.DDM_FORMS
SET INCLUDE_FILES = @script
WHERE PROJ_CODE = N'LABEL'
  AND FORM_ID = N'TRN_LABEL_BLZ'
  AND ISNULL(INCLUDE_FILES, N'') <> @script;
PRINT 'DDM_FORMS: ' + CAST(@@ROWCOUNT AS NVARCHAR(10)) + ' row(s) set.';
GO

/* 3. Check -- both should show TRN_LABEL_BLZ.js, and the Program ID should be the labelling BO */
SELECT 'EPF_SCRN' AS [table], SCRN_ID AS form, INCLUDE_FILES FROM dbo.EPF_SCRN WHERE SCRN_ID = N'TRN_LABEL_BLZ'
UNION ALL
SELECT 'DDM_FORMS', FORM_ID, INCLUDE_FILES FROM dbo.DDM_FORMS WHERE PROJ_CODE = N'LABEL' AND FORM_ID = N'TRN_LABEL_BLZ';
SELECT SCRN_ID, PROG_ID FROM dbo.EPF_SCRN_EVENTS WHERE SCRN_ID = N'TRN_LABEL_BLZ' AND OBJ_ID = N'EPF_FORM';
GO

/* To undo:
UPDATE dbo.EPF_SCRN  SET INCLUDE_FILES = NULL WHERE SCRN_ID = N'TRN_LABEL_BLZ';
UPDATE dbo.DDM_FORMS SET INCLUDE_FILES = NULL WHERE PROJ_CODE = N'LABEL' AND FORM_ID = N'TRN_LABEL_BLZ';
*/
