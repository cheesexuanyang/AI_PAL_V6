SET NOCOUNT ON;
-- claim lines of the test company for the slider mock: no employee IDs (p = a plain number per person), no free text
DECLARE @s NVARCHAR(MAX) = (
 SELECT DENSE_RANK() OVER (ORDER BY c.EMPE_ID) p,
        CONVERT(char(10), c.TRNS_DATE, 120) t,
        CAST(c.CLM_AMT AS float) a,
        CAST(c.ALWD_CLM_AMT AS float) w,
        c.CLM_TYPE_DESC k,
        c.CLM_STS s
 FROM SV_CLM_TRNS_DETL_ALL c
 WHERE c.COMP_CODE = 'SDA'
 ORDER BY NEWID() FOR JSON PATH);
SELECT ISNULL(@s, N'[]');
