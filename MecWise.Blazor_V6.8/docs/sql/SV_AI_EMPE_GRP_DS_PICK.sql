/*
    SV_AI_EMPE_GRP_DS_PICK -- every datasource ONCE, for the "Pick Datasource" button on
    AI_EMPE_GRP_DS_BLZ. Datasources exist once per AI model; this collapses them to one row per
    index + datasource name, which is what AI_EMPE_GRP_DS stores.

      Document datasources come from MF_OPENAI_ACES: it is the only table that lists the
      datasource names inside each Azure Search index.
      Database datasources come straight from the AI model lines (MF_OPENAI_DETL, MDL_CLAS
      'SQL'), named by their TITLE -- the name the chat and the agents match them on. They need
      no MF_OPENAI_ACES row, so a database line is pickable as soon as it is added to a model.

    DS_INDX_NAME is NULL for database datasources, which have no index.
*/
CREATE OR ALTER VIEW [dbo].[SV_AI_EMPE_GRP_DS_PICK]
AS
SELECT a.COMP_CODE,
       d.INDX_NAME AS DS_INDX_NAME,
       a.DATA_SRC  AS DS_DATA_SRC,
       'Document'  AS DS_TYPE
FROM dbo.MF_OPENAI_ACES a
JOIN dbo.MF_OPENAI_DETL d
  ON  d.COMP_CODE = a.COMP_CODE
  AND d.DOC_TYPE  = a.DOC_TYPE
  AND d.DEPT_CODE = a.DEPT_CODE
  AND d.RUN_NO    = a.RUN_NO
  AND d.LINE_NO   = a.LINE_NO
WHERE d.MDL_CLAS <> 'SQL'

UNION

SELECT d.COMP_CODE,
       NULL       AS DS_INDX_NAME,
       d.TITLE    AS DS_DATA_SRC,
       'Database' AS DS_TYPE
FROM dbo.MF_OPENAI_DETL d
WHERE d.MDL_CLAS = 'SQL'
  AND ISNULL(d.TITLE, '') <> '';
GO

GRANT SELECT ON SV_AI_EMPE_GRP_DS_PICK TO SDA_ROLE
GO
GRANT SELECT ON SV_AI_EMPE_GRP_DS_PICK TO HR_ROLE
GO

/* Check:
SELECT * FROM SV_AI_EMPE_GRP_DS_PICK WHERE COMP_CODE = 'SDA' ORDER BY DS_TYPE, DS_DATA_SRC;
*/
