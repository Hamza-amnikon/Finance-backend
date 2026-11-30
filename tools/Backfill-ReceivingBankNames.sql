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

    UPDATE payment
    SET payment.[BankAccountName] =
        COALESCE(
            NULLIF(LTRIM(RTRIM(account.[BankName])), N''),
            account.[Name]
        )
    FROM [sales].[SalesInvoicePayments] AS payment
    INNER JOIN [expenses].[BankAccounts] AS account
        ON account.[Id] = payment.[BankAccountId]
    WHERE payment.[BankAccountId] IS NOT NULL
        AND
        (
            payment.[BankAccountName] IS NULL
            OR LTRIM(RTRIM(payment.[BankAccountName])) = N''
        );

    SELECT @@ROWCOUNT AS [UpdatedPayments];

    COMMIT TRANSACTION;

    SELECT
        payment.[Id],
        payment.[BankAccountId],
        payment.[BankAccountName]
    FROM [sales].[SalesInvoicePayments] AS payment
    WHERE payment.[Id] IN (1, 2, 3)
    ORDER BY payment.[Id];
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
    BEGIN
        ROLLBACK TRANSACTION;
    END;

    THROW;
END CATCH;
