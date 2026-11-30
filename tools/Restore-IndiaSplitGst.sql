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

    IF NOT EXISTS
    (
        SELECT 1
        FROM [expenses].[Companies] WITH (UPDLOCK, HOLDLOCK)
        WHERE [Id] = 2 AND [Country] = N'IN'
    )
    BEGIN
        THROW 51010, 'Company 2 is not the India company.', 1;
    END;

    IF EXISTS
    (
        SELECT 1
        FROM [accounting].[TaxRates] AS rate
        INNER JOIN [accounting].[TaxTypes] AS taxType
            ON taxType.[Id] = rate.[TaxTypeId]
        WHERE taxType.[CountryCode] = N'IN'
            AND taxType.[Code] = N'GST'
    )
    BEGIN
        THROW 51011, 'Single GST rates must be reviewed before restoring the split.', 1;
    END;

    IF EXISTS
    (
        SELECT 1
        FROM [accounting].[JournalEntryLines] AS line
        INNER JOIN [accounting].[Accounts] AS account
            ON account.[Id] = line.[AccountId]
        WHERE account.[CompanyId] = 2
            AND account.[SystemKey] IN (N'INPUT_GST', N'OUTPUT_GST')
    )
    BEGIN
        THROW 51012, 'Single GST postings must be reviewed before restoring the split.', 1;
    END;

    IF
    (
        SELECT COUNT(*)
        FROM [accounting].[TaxTypes]
        WHERE [CountryCode] = N'IN'
            AND
            (
                ([Code] = N'GST_LOCAL'
                    AND [Treatment] = N'IndiaCgstSgst'
                    AND [ComponentNamesJson] = N'["CGST","SGST"]')
                OR ([Code] = N'GST_INTER'
                    AND [Treatment] = N'IndiaIgst'
                    AND [ComponentNamesJson] = N'["IGST"]')
            )
    ) <> 2
    BEGIN
        THROW 51013, 'The earlier India tax types do not match their expected settings.', 1;
    END;

    IF
    (
        SELECT COUNT(*)
        FROM [accounting].[Accounts]
        WHERE [CompanyId] = 2
            AND
            (
                ([Code] = N'1171' AND [SystemKey] = N'INPUT_CGST')
                OR ([Code] = N'1172' AND [SystemKey] = N'INPUT_SGST')
                OR ([Code] = N'1173' AND [SystemKey] = N'INPUT_IGST')
                OR ([Code] = N'2121' AND [SystemKey] = N'OUTPUT_CGST')
                OR ([Code] = N'2122' AND [SystemKey] = N'OUTPUT_SGST')
                OR ([Code] = N'2123' AND [SystemKey] = N'OUTPUT_IGST')
            )
    ) <> 6
    BEGIN
        THROW 51014, 'The earlier India tax accounts are missing or changed.', 1;
    END;

    UPDATE [accounting].[TaxTypes]
    SET [IsActive] = 1
    WHERE [CountryCode] = N'IN'
        AND [Code] IN (N'GST_LOCAL', N'GST_INTER')
        AND [IsActive] = 0;

    UPDATE [accounting].[TaxTypes]
    SET [IsActive] = 0
    WHERE [CountryCode] = N'IN'
        AND [Code] = N'GST'
        AND [IsActive] = 1;

    UPDATE [accounting].[Accounts]
    SET [IsActive] = 1, [ModifiedDate] = SYSUTCDATETIME()
    WHERE [CompanyId] = 2
        AND [SystemKey] IN
        (
            N'INPUT_CGST', N'INPUT_SGST', N'INPUT_IGST',
            N'OUTPUT_CGST', N'OUTPUT_SGST', N'OUTPUT_IGST'
        )
        AND [IsActive] = 0;

    UPDATE [accounting].[Accounts]
    SET [IsActive] = 0, [ModifiedDate] = SYSUTCDATETIME()
    WHERE [CompanyId] = 2
        AND [SystemKey] IN (N'INPUT_GST', N'OUTPUT_GST')
        AND [IsActive] = 1;

    COMMIT TRANSACTION;

    SELECT [Code], [Treatment], [ComponentNamesJson], [IsActive]
    FROM [accounting].[TaxTypes]
    WHERE [CountryCode] = N'IN'
    ORDER BY [Code];

    SELECT [Code], [SystemKey], [IsActive]
    FROM [accounting].[Accounts]
    WHERE [CompanyId] = 2
        AND [SystemKey] IN
        (
            N'INPUT_GST', N'OUTPUT_GST',
            N'INPUT_CGST', N'INPUT_SGST', N'INPUT_IGST',
            N'OUTPUT_CGST', N'OUTPUT_SGST', N'OUTPUT_IGST'
        )
    ORDER BY [Code];
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;

    THROW;
END CATCH;
