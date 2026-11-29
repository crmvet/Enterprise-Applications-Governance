-- Azure SQL migration 0010: the seed bundles.
-- Written by hand. Every statement checks before it acts, so the script can run again after a stop part way.
--
-- host.SeedBundle: the seed each version of the working set came from (document 21, sections 4.8 and 4.9). A bundle is
-- the shipped presets and overlays composed as one bundle, never the client binding patch, with its preset keys, its
-- Content Hash (SHA-256 over canonical JSON, as the engine hashes a snapshot) and when it was staged. The local server's
-- seed, bootstrap and upgrade-configuration commands write it (Product.Azure.Stores, SeedBundles.cs), so an upgrade can
-- compare the seed the client started from, the seed this build ships and the working set in force. A bundle from the
-- seed or the bootstrap names the version it gave; a bundle from an upgrade names its upgrade draft, whose Resulting
-- Version says which version it gave once accepted. A row is kept once and never changes. It holds shipped preset
-- content only, never a name or other text a person wrote, so the table needs no row-level security. It is never a
-- configuration row, and the engine never reads it. The app identity reads and inserts rows, and never updates or
-- deletes them.
--
-- The table starts empty on a database of any age: a version from an earlier build has no kept seed, and an upgrade then
-- reads the Origin of the rows in force, so nothing needs to be built here from existing rows.

IF OBJECT_ID(N'[host].[SeedBundle]', N'U') IS NULL
    CREATE TABLE [host].[SeedBundle]
    (
        [SeedBundleId] varchar(36) COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [PK_SeedBundle] PRIMARY KEY,
        [ConfigurationSetKey] varchar(64) COLLATE Latin1_General_BIN2 NOT NULL,
        [Source] varchar(16) COLLATE Latin1_General_BIN2 NOT NULL
            CONSTRAINT [CK_SeedBundle_Source] CHECK ([Source] IN ('seed', 'bootstrap', 'upgrade')),
        [VersionNumber] int NULL CONSTRAINT [CK_SeedBundle_VersionNumber] CHECK ([VersionNumber] > 0),
        [ConfigurationDraftId] varchar(36) COLLATE Latin1_General_BIN2 NULL,
        [PresetKeys] nvarchar(4000) NOT NULL CONSTRAINT [CK_SeedBundle_PresetKeys] CHECK (ISJSON([PresetKeys]) = 1),
        [ContentHash] char(64) COLLATE Latin1_General_BIN2 NOT NULL,
        [Content] nvarchar(max) NOT NULL CONSTRAINT [CK_SeedBundle_Content] CHECK (ISJSON([Content]) = 1),
        [StagedOn] datetime2(7) NOT NULL,
        CONSTRAINT [CK_SeedBundle_Names] CHECK (([Source] = 'upgrade' AND [ConfigurationDraftId] IS NOT NULL AND [VersionNumber] IS NULL)
            OR ([Source] <> 'upgrade' AND [VersionNumber] IS NOT NULL AND [ConfigurationDraftId] IS NULL))
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_SeedBundle_Set' AND [object_id] = OBJECT_ID(N'[host].[SeedBundle]'))
    CREATE INDEX [IX_SeedBundle_Set] ON [host].[SeedBundle] ([ConfigurationSetKey], [StagedOn]);
GO

GRANT SELECT, INSERT ON [host].[SeedBundle] TO [product_app];
DENY UPDATE, DELETE ON [host].[SeedBundle] TO [product_app];
GO
