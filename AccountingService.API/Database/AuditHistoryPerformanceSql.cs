namespace AccountingService.API.Database
{
    public static class AuditHistoryPerformanceSql
    {
        // A narrow, exact shortcut. All other events retain the full JSON comparison.
        public const string RoutineExpression = """
            CONVERT(bit, CASE WHEN [EntityType]=N'PaymentBankingLink' AND [Action]=N'Updated'
                AND [ActorKind]=N'System' AND ISJSON([BeforeJson])=1 AND ISJSON([AfterJson])=1
                AND [AfterJson] COLLATE Latin1_General_100_BIN2 =
                    (LEFT([BeforeJson], CASE WHEN LEN([BeforeJson])>0 THEN LEN([BeforeJson])-1 ELSE 0 END)
                    + N',"Other fields changed (values excluded)":"NextAttemptAtUtc, UpdatedAtUtc"'
                    + NCHAR(125)) COLLATE Latin1_General_100_BIN2
                THEN 1 ELSE 0 END)
            """;

        public const string Create = """
            SET ANSI_NULLS ON;
            SET ANSI_PADDING ON;
            SET ANSI_WARNINGS ON;
            SET ARITHABORT ON;
            SET CONCAT_NULL_YIELDS_NULL ON;
            SET QUOTED_IDENTIFIER ON;
            SET NUMERIC_ROUNDABORT OFF;
            IF COL_LENGTH(N'audit.Events',N'IsRoutineSynchronization') IS NULL
            BEGIN
                ALTER TABLE audit.Events ADD IsRoutineSynchronization AS
            """ + " " + RoutineExpression + "; END;" + """

            IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'audit.Events')
                AND name=N'IX_AuditEvents_RoutineSynchronization_Id')
                CREATE INDEX IX_AuditEvents_RoutineSynchronization_Id
                ON audit.Events(IsRoutineSynchronization,Id DESC)
                INCLUDE(AtUtc,Service,EntityType,Action,ActorKind,Branch,CompanyId)
                WITH(MAXDOP=1,DATA_COMPRESSION=PAGE);
            """;
    }
}
