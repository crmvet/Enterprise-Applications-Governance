-- Azure SQL migration 0015: the notice outbox (wave 10, W10-03).
-- Written by hand. Every statement checks before it acts, so the script can run again after a stop part way.
--
-- host.NoticeOutbox: one row per notice the daily due-state refresh records (an Audit Entry with the operation
-- reminder-sent or flag-notice-sent), so the approval runner's notice flow can pull it and deliver it by Outlook email or
-- a Teams chat message (document 23, S2 step 5; claim C-094). The store writes a new row when an engine commit inserts
-- such an Audit Entry, in the same transaction as the engine's rows. The runner's notice routes claim rows with a lease,
-- mark them sent and give them back, each as a compare and set on RowVersion; the host settles a row it finds no message
-- for as skipped, with a reason from a closed list. Sent and skipped rows never change again. The row holds IDs, states
-- and times only: no name, no subject line and no other text a person wrote, so the table needs no erasure step and no
-- row-level security, as host.ApprovalOutbox (0005). The app identity reads, inserts and updates it, and never deletes
-- from it. A database that recorded notices before this script keeps them as recorded only: only notices recorded from
-- now on get a row.

IF OBJECT_ID(N'[host].[NoticeOutbox]', N'U') IS NULL
    CREATE TABLE [host].[NoticeOutbox]
    (
        [AuditEntryId] varchar(36) COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [PK_NoticeOutbox] PRIMARY KEY,
        [EnqueuedOn] datetime2(7) NOT NULL,
        [State] varchar(16) COLLATE Latin1_General_BIN2 NOT NULL
            CONSTRAINT [CK_NoticeOutbox_State] CHECK ([State] IN ('pending', 'claimed', 'sent', 'failed', 'skipped')),
        [ClaimId] varchar(64) COLLATE Latin1_General_BIN2 NULL,
        [ClaimedUntil] datetime2(7) NULL,
        [Attempts] int NOT NULL CONSTRAINT [DF_NoticeOutbox_Attempts] DEFAULT (0),
        [MessageRef] nvarchar(400) NULL,
        [RunnerRunUrl] nvarchar(2048) NULL,
        [SkipReason] varchar(32) COLLATE Latin1_General_BIN2 NULL
            CONSTRAINT [CK_NoticeOutbox_SkipReason] CHECK ([SkipReason] IS NULL OR [SkipReason] IN ('no-recipient', 'no-subject', 'no-persona', 'before-presenter', 'demo-cap')),
        [UpdatedOn] datetime2(7) NOT NULL,
        [RowVersion] bigint NOT NULL CONSTRAINT [DF_NoticeOutbox_RowVersion] DEFAULT (1)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_NoticeOutbox_State' AND [object_id] = OBJECT_ID(N'[host].[NoticeOutbox]'))
    CREATE INDEX [IX_NoticeOutbox_State] ON [host].[NoticeOutbox] ([State], [EnqueuedOn]) INCLUDE ([ClaimedUntil]);
GO

GRANT SELECT, INSERT, UPDATE ON [host].[NoticeOutbox] TO [product_app];
DENY DELETE ON [host].[NoticeOutbox] TO [product_app];
GO
