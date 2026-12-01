USE [SparkFinance];
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRY
    BEGIN TRANSACTION;

    IF (
        SELECT COUNT(*)
        FROM [accounting].[TaxTypes]
        WHERE [Id] = 1
          AND [CountryCode] = N'AE'
          AND [Code] = N'VAT'
          AND [Treatment] = N'GeneralVat'
          AND [IsActive] = 1
    ) <> 1
    BEGIN
        THROW 51000, 'The Dubai VAT type is no longer in the expected state.', 1;
    END;

    IF (
        SELECT COUNT(*)
        FROM [sales].[SalesInvoices]
        WHERE [Id] IN (4, 5)
          AND [Branch] = N'Dubai'
          AND [Status] = N'Draft'
          AND [UsesTaxSettings] = 1
          AND [TaxTreatment] = N'GeneralVat'
    ) <> 2
    BEGIN
        THROW 51001, 'The Dubai draft invoices have changed. No data was updated.', 1;
    END;

    IF (
        SELECT COUNT(*)
        FROM [sales].[SalesInvoiceItems]
        WHERE [SalesInvoiceId] IN (4, 5)
          AND [TaxSettingId] = 1
          AND [TaxRate] = 5
          AND CHARINDEX(
                N'"treatment":"GeneralVat"',
                [TaxSettingSnapshotJson]) > 0
    ) <> 2
    BEGIN
        THROW 51002, 'The saved invoice tax snapshots have changed. No data was updated.', 1;
    END;

    IF EXISTS (
        SELECT 1
        FROM [sales].[SalesInvoiceItems]
        WHERE [TaxSettingId] = 1
          AND [SalesInvoiceId] NOT IN (4, 5)
    ) OR EXISTS (
        SELECT 1
        FROM [estimates].[SalesEstimateItems]
        WHERE [TaxSettingId] = 1
    ) OR EXISTS (
        SELECT 1
        FROM [purchases].[PurchaseOrderItems]
        WHERE [TaxSettingId] = 1
    ) OR EXISTS (
        SELECT 1
        FROM [purchases].[BillItems]
        WHERE [TaxSettingId] = 1
    )
    BEGIN
        THROW 51003, 'Other documents now use this VAT setting. No data was updated.', 1;
    END;

    UPDATE [accounting].[TaxTypes]
    SET [Treatment] = N'UaeVat'
    WHERE [Id] = 1;

    IF @@ROWCOUNT <> 1
    BEGIN
        THROW 51004, 'The VAT type update was incomplete.', 1;
    END;

    UPDATE [sales].[SalesInvoiceItems]
    SET [TaxSettingSnapshotJson] = REPLACE(
        [TaxSettingSnapshotJson],
        N'"treatment":"GeneralVat"',
        N'"treatment":"UaeVat"')
    WHERE [SalesInvoiceId] IN (4, 5)
      AND [TaxSettingId] = 1;

    IF @@ROWCOUNT <> 2
    BEGIN
        THROW 51005, 'The invoice snapshot update was incomplete.', 1;
    END;

    UPDATE [sales].[SalesInvoices]
    SET [TaxTreatment] = N'UaeVat'
    WHERE [Id] IN (4, 5)
      AND [Status] = N'Draft';

    IF @@ROWCOUNT <> 2
    BEGIN
        THROW 51006, 'The invoice treatment update was incomplete.', 1;
    END;

    COMMIT TRANSACTION;

    SELECT [Id], [Status], [TaxTreatment], [TaxTotal]
    FROM [sales].[SalesInvoices]
    WHERE [Id] IN (4, 5)
    ORDER BY [Id];
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;

    THROW;
END CATCH;
