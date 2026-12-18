SET NOCOUNT ON;
-- this year's leave applications (published query): p = a plain number per person; no names/IDs
DECLARE @s NVARCHAR(MAX) = (
 SELECT DENSE_RANK() OVER (ORDER BY a.EMPE_ID) p, a.LEAV_DESC k, CONVERT(char(10),a.LV_APLN_DATE,120) t, a.APPLICATION_STATUS s
 FROM AV_THIS_YEAR_S_LEAVE_APPLICATIONS_BY_LEAVE a WHERE a.COMP_CODE='SDA' ORDER BY NEWID() FOR JSON PATH);
SELECT ISNULL(@s, N'[]');
