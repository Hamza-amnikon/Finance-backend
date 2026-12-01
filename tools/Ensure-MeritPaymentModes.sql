SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'SparkFinance'
BEGIN
    THROW 50000, 'This script must run against SparkFinance.', 1;
END;

DECLARE @PaymentModes table
(
    Name nvarchar(50) NOT NULL PRIMARY KEY
);

INSERT INTO @PaymentModes (Name)
VALUES
    (N'Bank Transfer'),
    (N'Cash'),
    (N'Cheque');

BEGIN TRANSACTION;

UPDATE mode
SET IsActive = 1
FROM sales.PaymentModes mode
JOIN @PaymentModes required
    ON required.Name = mode.Name
WHERE mode.IsActive = 0;

INSERT INTO sales.PaymentModes
(
    Name,
    IsActive
)
SELECT
    required.Name,
    1
FROM @PaymentModes required
WHERE NOT EXISTS
(
    SELECT 1
    FROM sales.PaymentModes mode WITH (UPDLOCK, HOLDLOCK)
    WHERE mode.Name = required.Name
);

COMMIT TRANSACTION;

SELECT Id, Name, IsActive
FROM sales.PaymentModes
WHERE Name IN (N'Bank Transfer', N'Cash', N'Cheque')
ORDER BY Name;
