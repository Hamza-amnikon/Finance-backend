-- Review the preview before setting @Execute to 1.
-- Stop MERIT writers and take a fresh full backup before execution.
-- Audit history, setup data, permissions, chart of accounts, organization,
-- and EF migration history are intentionally absent from this target list.
-- Reusing identity values while retaining audit history can make old and new
-- records share the same numeric ID.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_NAME() <> N'SparkFinance'
BEGIN
    THROW 50000, 'This script must run against SparkFinance.', 1;
END;

DECLARE @Execute bit = 0;

DECLARE @Targets table
(
    SchemaName sysname NOT NULL,
    TableName sysname NOT NULL,
    PRIMARY KEY (SchemaName, TableName)
);

INSERT INTO @Targets (SchemaName, TableName)
VALUES
    (N'accounting', N'JournalEntries'),
    (N'accounting', N'JournalEntryLines'),
    (N'banking', N'BankReconciliations'),
    (N'banking', N'BankStatementLines'),
    (N'banking', N'BankTransactions'),
    (N'banking', N'BankTransfers'),
    (N'banking', N'InternalPaymentRequestLines'),
    (N'banking', N'InternalPaymentRequests'),
    (N'banking', N'InternalPaymentRequestTransfers'),
    (N'banking', N'PaymentBankingLinks'),
    (N'estimates', N'EstimateNumberCounters'),
    (N'estimates', N'SalesEstimateItems'),
    (N'estimates', N'SalesEstimates'),
    (N'expenses', N'ExpenseClaimHistory'),
    (N'expenses', N'ExpenseClaimReceipts'),
    (N'expenses', N'ExpenseClaims'),
    (N'expenses', N'Expenses'),
    (N'expenses', N'Receipts'),
    (N'purchases', N'BillItems'),
    (N'purchases', N'BillNumberCounters'),
    (N'purchases', N'Bills'),
    (N'purchases', N'PaymentMadeNumberCounters'),
    (N'purchases', N'PaymentsMade'),
    (N'purchases', N'PurchaseOrderItems'),
    (N'purchases', N'PurchaseOrderNumberCounters'),
    (N'purchases', N'PurchaseOrders'),
    (N'purchases', N'VendorCreditApplications'),
    (N'purchases', N'VendorCreditItems'),
    (N'purchases', N'VendorCreditNumberCounters'),
    (N'purchases', N'VendorCredits'),
    (N'sales', N'CreditNoteNumberCounters'),
    (N'sales', N'CustomerCreditApplications'),
    (N'sales', N'InvoiceNumberCounters'),
    (N'sales', N'SalesCreditNoteItems'),
    (N'sales', N'SalesCreditNotes'),
    (N'sales', N'SalesInvoiceItems'),
    (N'sales', N'SalesInvoicePayments'),
    (N'sales', N'SalesInvoices');

IF (SELECT COUNT(*) FROM sys.tables) <> 72 OR
    (SELECT COUNT(*) FROM @Targets) <> 38 OR
    EXISTS
    (
        SELECT 1
        FROM @Targets target
        WHERE OBJECT_ID(QUOTENAME(target.SchemaName) + N'.' + QUOTENAME(target.TableName), N'U') IS NULL
    )
BEGIN
    THROW 50001, 'Table layout changed. Review the reset scope again.', 1;
END;

IF EXISTS
(
    SELECT 1
    FROM sys.foreign_keys foreignKey
    JOIN @Targets parentTarget
        ON OBJECT_ID(QUOTENAME(parentTarget.SchemaName) + N'.' + QUOTENAME(parentTarget.TableName), N'U') = foreignKey.referenced_object_id
    WHERE NOT EXISTS
    (
        SELECT 1
        FROM @Targets childTarget
        WHERE OBJECT_ID(QUOTENAME(childTarget.SchemaName) + N'.' + QUOTENAME(childTarget.TableName), N'U') = foreignKey.parent_object_id
    )
)
BEGIN
    THROW 50002, 'A retained table references a table scheduled for deletion.', 1;
END;

WITH rowCounts AS
(
    SELECT object_id, SUM(row_count) AS TotalRows
    FROM sys.dm_db_partition_stats
    WHERE index_id IN (0, 1)
    GROUP BY object_id
)
SELECT
    target.SchemaName,
    target.TableName,
    ISNULL(rowCounts.TotalRows, 0) AS RowsToDelete,
    CASE WHEN identityColumn.last_value IS NULL THEN 0 ELSE 1 END AS ReseedIdentity
FROM @Targets target
JOIN sys.tables tableInfo
    ON tableInfo.object_id = OBJECT_ID(QUOTENAME(target.SchemaName) + N'.' + QUOTENAME(target.TableName), N'U')
LEFT JOIN rowCounts
    ON rowCounts.object_id = tableInfo.object_id
OUTER APPLY
(
    SELECT TOP (1) last_value
    FROM sys.identity_columns
    WHERE object_id = tableInfo.object_id
) identityColumn
ORDER BY target.SchemaName, target.TableName;

IF @Execute = 0
BEGIN
    PRINT 'Preview only. No database rows or identities were changed.';
    RETURN;
END;

IF NOT EXISTS
(
    SELECT 1
    FROM msdb.dbo.backupset
    WHERE database_name = N'SparkFinance'
        AND type = 'D'
        AND backup_finish_date >= DATEADD(MINUTE, -30, GETDATE())
)
BEGIN
    THROW 50003, 'Take a fresh full SparkFinance backup before clearing data.', 1;
END;

DECLARE @SchemaName sysname;
DECLARE @TableName sysname;
DECLARE @ConstraintName sysname;
DECLARE @Sql nvarchar(max);
DECLARE @Remaining bigint;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE constraintCursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT
            SCHEMA_NAME(tableInfo.schema_id),
            tableInfo.name,
            foreignKey.name
        FROM sys.foreign_keys foreignKey
        JOIN sys.tables tableInfo
            ON tableInfo.object_id = foreignKey.parent_object_id
        JOIN @Targets target
            ON target.SchemaName = SCHEMA_NAME(tableInfo.schema_id)
                AND target.TableName = tableInfo.name;

    OPEN constraintCursor;
    FETCH NEXT FROM constraintCursor INTO @SchemaName, @TableName, @ConstraintName;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'ALTER TABLE ' + QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName) +
            N' NOCHECK CONSTRAINT ' + QUOTENAME(@ConstraintName) + N';';
        EXEC sys.sp_executesql @Sql;

        FETCH NEXT FROM constraintCursor INTO @SchemaName, @TableName, @ConstraintName;
    END;

    CLOSE constraintCursor;
    DEALLOCATE constraintCursor;

    DECLARE tableCursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT SchemaName, TableName
        FROM @Targets
        ORDER BY SchemaName, TableName;

    OPEN tableCursor;
    FETCH NEXT FROM tableCursor INTO @SchemaName, @TableName;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'DELETE FROM ' + QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName) + N';';
        EXEC sys.sp_executesql @Sql;

        SET @Sql = N'SELECT @Remaining = COUNT_BIG(*) FROM ' +
            QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName) + N';';
        EXEC sys.sp_executesql @Sql, N'@Remaining bigint OUTPUT', @Remaining OUTPUT;

        IF @Remaining <> 0
        BEGIN
            THROW 50004, 'A target table still contains rows.', 1;
        END;

        IF EXISTS
        (
            SELECT 1
            FROM sys.identity_columns
            WHERE object_id = OBJECT_ID(QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName), N'U')
                AND last_value IS NOT NULL
        )
        BEGIN
            SET @Sql = N'DBCC CHECKIDENT (N''' +
                REPLACE(QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName), N'''', N'''''') +
                N''', RESEED, 0) WITH NO_INFOMSGS;';
            EXEC sys.sp_executesql @Sql;
        END;

        FETCH NEXT FROM tableCursor INTO @SchemaName, @TableName;
    END;

    CLOSE tableCursor;
    DEALLOCATE tableCursor;

    DECLARE restoreCursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT
            SCHEMA_NAME(tableInfo.schema_id),
            tableInfo.name,
            foreignKey.name
        FROM sys.foreign_keys foreignKey
        JOIN sys.tables tableInfo
            ON tableInfo.object_id = foreignKey.parent_object_id
        JOIN @Targets target
            ON target.SchemaName = SCHEMA_NAME(tableInfo.schema_id)
                AND target.TableName = tableInfo.name;

    OPEN restoreCursor;
    FETCH NEXT FROM restoreCursor INTO @SchemaName, @TableName, @ConstraintName;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'ALTER TABLE ' + QUOTENAME(@SchemaName) + N'.' + QUOTENAME(@TableName) +
            N' WITH CHECK CHECK CONSTRAINT ' + QUOTENAME(@ConstraintName) + N';';
        EXEC sys.sp_executesql @Sql;

        FETCH NEXT FROM restoreCursor INTO @SchemaName, @TableName, @ConstraintName;
    END;

    CLOSE restoreCursor;
    DEALLOCATE restoreCursor;

    COMMIT TRANSACTION;
    PRINT 'Transaction data cleared and identity values reset.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;

    THROW;
END CATCH;
