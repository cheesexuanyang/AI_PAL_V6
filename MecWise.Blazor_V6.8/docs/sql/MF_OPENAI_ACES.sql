/* ============================================================================
   MF_OPENAI_ACES -- AI chat datasource entitlement
   ----------------------------------------------------------------------------
   One row per datasource that may be seen, hanging off the MF_OPENAI_DETL row
   it belongs to. COMP_CODE/DOC_TYPE/DEPT_CODE/RUN_NO/LINE_NO identify that
   parent row, DATA_SRC names the datasource within it, and DATA_ACES_ID
   carries the access level.

   SRL_NO is part of the key: one index holds several separately-entitled
   datasources (training-materials holds four), so a key stopping at LINE_NO
   would reject every datasource after the first.
   ============================================================================ */

CREATE TABLE [dbo].[MF_OPENAI_ACES](
	[COMP_CODE] [nvarchar](4) NOT NULL,
	[DOC_TYPE] [nvarchar](3) NOT NULL,
	[DEPT_CODE] [nvarchar](3) NOT NULL,
	[RUN_NO] [nvarchar](10) NOT NULL,
	[LINE_NO] [numeric](8, 0) NOT NULL,
	[SRL_NO] [numeric](8, 0) NOT NULL,
	[DATA_SRC] [nvarchar](100) NOT NULL,
	[DATA_ACES_ID] [nvarchar](50) NULL,
	[CREA_DATE] [datetime] NULL,
	[CREA_BY] [nvarchar](30) NULL,
	[TIME_LOG] [datetime] NULL,
	[USER_LOG] [nvarchar](30) NULL,
 CONSTRAINT [PK_MF_OPENAI_ACES] PRIMARY KEY CLUSTERED
(
	[COMP_CODE] ASC,
	[DOC_TYPE] ASC,
	[DEPT_CODE] ASC,
	[RUN_NO] ASC,
	[LINE_NO] ASC,
	[SRL_NO] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO

/* Framework registration. SV_SC_ACCESS joins SC_ACCESS to SC_MDULE_TBL and
   CP_CHK_RIGHTS reads the same flags, so a table absent from SC_MDULE_TBL
   resolves to nothing and every write through UP_MF_OPENAI_ACES is refused.
   AI-AGENT is used because no AI-DATASOURCE module exists. */
INSERT INTO SC_MDULE_TBL
    (TBL_ID, MDULE_ID, SEL_FLAG, DEL_FLAG, INS_FLAG, UPD_FLAG, ACES_TYPE_ID, TIME_LOG, USER_LOG)
VALUES
    ('MF_OPENAI_ACES', 'AI-AGENT', 1, 0, 0, 0, NULL, GETDATE(), SYSTEM_USER)
GO
