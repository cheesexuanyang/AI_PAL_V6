SET NOCOUNT ON;
-- medical leave lines of the test company (published query SV_RPT_MEDICAL_LEAVE): p = a plain number per person, no names/IDs
DECLARE @s NVARCHAR(MAX) = (
 SELECT DENSE_RANK() OVER (ORDER BY m.EMPE_ID) p, m.ORG_UNIT_DESC d, m.LEAV_DESC k,
        CONVERT(char(10),m.FR_DATE,120) f, CONVERT(char(10),m.TO_DATE,120) t, CAST(m.CUR_APLN_AMT AS float) a
 FROM AV_SV_RPT_MEDICAL_LEAVE m
 WHERE m.COMP_CODE='SDA' ORDER BY NEWID() FOR JSON PATH);
SELECT ISNULL(@s, N'[]');
