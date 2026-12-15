/* ============================================================================
   SV_MF_OPENAI_ACES -- view over MF_OPENAI_ACES
   ----------------------------------------------------------------------------
   Unfiltered, as the designer generates it.
   ChatAppRepository.GetPermittedDataSources reads this view.
   ============================================================================ */

CREATE VIEW [dbo].[SV_MF_OPENAI_ACES] As
Select * From MF_OPENAI_ACES
GO
GRANT SELECT ON dbo.[SV_MF_OPENAI_ACES] TO SDA_ROLE
GO
GRANT SELECT ON dbo.[SV_MF_OPENAI_ACES] TO HR_ROLE
GO
