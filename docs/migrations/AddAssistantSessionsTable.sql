BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261120130638_AddAssistantSessionsTable'
)
BEGIN
    CREATE TABLE [assistant_sessions] (
        [id] uniqueidentifier NOT NULL,
        [user_id] uniqueidentifier NOT NULL,
        [messages_json] nvarchar(max) NOT NULL,
        [state_json] nvarchar(max) NOT NULL,
        [created_at] datetime2 NOT NULL,
        [last_activity_at] datetime2 NOT NULL,
        [expires_at] datetime2 NOT NULL,
        [row_version] rowversion NOT NULL,
        CONSTRAINT [PK_assistant_sessions] PRIMARY KEY ([id]),
        CONSTRAINT [FK_assistant_sessions_users_user_id] FOREIGN KEY ([user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261120130638_AddAssistantSessionsTable'
)
BEGIN
    CREATE INDEX [ix_assistant_sessions_expires_at] ON [assistant_sessions] ([expires_at]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261120130638_AddAssistantSessionsTable'
)
BEGIN
    CREATE INDEX [ix_assistant_sessions_user_id] ON [assistant_sessions] ([user_id]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261120130638_AddAssistantSessionsTable'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261120130638_AddAssistantSessionsTable', N'9.0.0');
END;

COMMIT;
GO

