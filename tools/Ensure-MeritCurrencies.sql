SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'SparkFinance'
BEGIN
    THROW 50000, 'This script must run against SparkFinance.', 1;
END;

DECLARE @Currencies table
(
    CurrencyCode nvarchar(3) NOT NULL PRIMARY KEY,
    CurrencyName nvarchar(100) NOT NULL,
    DecimalPlaces int NOT NULL
);

INSERT INTO @Currencies (CurrencyCode, CurrencyName, DecimalPlaces)
VALUES
    (N'AED', N'UAE Dirham', 2),
    (N'INR', N'Indian Rupee', 2),
    (N'USD', N'US Dollar', 2);

BEGIN TRANSACTION;

UPDATE currency
SET IsActive = 1
FROM sales.CurrencyMasters currency
JOIN @Currencies required
    ON required.CurrencyCode = currency.CurrencyCode
WHERE currency.IsActive = 0;

INSERT INTO sales.CurrencyMasters
(
    CurrencyCode,
    CurrencyName,
    DecimalPlaces,
    IsActive
)
SELECT
    required.CurrencyCode,
    required.CurrencyName,
    required.DecimalPlaces,
    1
FROM @Currencies required
WHERE NOT EXISTS
(
    SELECT 1
    FROM sales.CurrencyMasters currency WITH (UPDLOCK, HOLDLOCK)
    WHERE currency.CurrencyCode = required.CurrencyCode
);

COMMIT TRANSACTION;

SELECT CurrencyCode, CurrencyName, DecimalPlaces, IsActive
FROM sales.CurrencyMasters
WHERE CurrencyCode IN (N'AED', N'INR', N'USD')
ORDER BY CurrencyCode;
