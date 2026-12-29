using System.ComponentModel.DataAnnotations;
using AccountingService.API.Data;
using AccountingService.API.Models;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Database;

namespace AccountingService.API.Services
{
    public static class AuditActivityFilter
    {
        // Only timestamp-only synchronization updates are technical. Financial changes remain visible.
        private const string Technical = """
            e.EntityType = N'PaymentBankingLink' AND e.Action = N'Updated'
            AND e.ActorKind = N'System'
            AND ISJSON(ISNULL(e.BeforeJson, N'')) = 1 AND ISJSON(ISNULL(e.AfterJson, N'')) = 1
            AND NOT EXISTS
            (
                SELECT changes.[key], changes.[value], changes.[type]
                FROM
                (
                    SELECT [key] COLLATE Latin1_General_100_BIN2 AS [key],
                        [value] COLLATE Latin1_General_100_BIN2 AS [value], [type]
                    FROM OPENJSON(CASE WHEN e.AfterJson COLLATE Latin1_General_100_BIN2 =
                (LEFT(e.BeforeJson, CASE WHEN LEN(e.BeforeJson)>0 THEN LEN(e.BeforeJson)-1 ELSE 0 END) +
                N',"Other fields changed (values excluded)":"NextAttemptAtUtc, UpdatedAtUtc"' +
                NCHAR(125)) COLLATE Latin1_General_100_BIN2 THEN NCHAR(123) + NCHAR(125)
                        WHEN ISJSON(e.BeforeJson) = 1 THEN e.BeforeJson ELSE NCHAR(123) + NCHAR(125) END)
                    UNION ALL
                    SELECT [key] COLLATE Latin1_General_100_BIN2,
                        [value] COLLATE Latin1_General_100_BIN2, [type]
                    FROM OPENJSON(CASE WHEN e.AfterJson COLLATE Latin1_General_100_BIN2 =
                (LEFT(e.BeforeJson, CASE WHEN LEN(e.BeforeJson)>0 THEN LEN(e.BeforeJson)-1 ELSE 0 END) +
                N',"Other fields changed (values excluded)":"NextAttemptAtUtc, UpdatedAtUtc"' +
                NCHAR(125)) COLLATE Latin1_General_100_BIN2 THEN NCHAR(123) + NCHAR(125)
                        WHEN ISJSON(e.AfterJson) = 1 THEN e.AfterJson ELSE NCHAR(123) + NCHAR(125) END)
                ) changes
                WHERE changes.[key] NOT IN
                    (N'Other fields changed (values excluded)', N'NextAttemptAtUtc', N'UpdatedAtUtc')
                GROUP BY changes.[key], changes.[value], changes.[type]
                HAVING COUNT_BIG(*) <> 2
            )
            AND NOT EXISTS
            (
                SELECT 1 FROM STRING_SPLIT(
                    ISNULL(JSON_VALUE(CASE WHEN e.AfterJson COLLATE Latin1_General_100_BIN2 =
                (LEFT(e.BeforeJson, CASE WHEN LEN(e.BeforeJson)>0 THEN LEN(e.BeforeJson)-1 ELSE 0 END) +
                N',"Other fields changed (values excluded)":"NextAttemptAtUtc, UpdatedAtUtc"' +
                NCHAR(125)) COLLATE Latin1_General_100_BIN2 THEN NCHAR(123) + NCHAR(125) WHEN ISJSON(e.AfterJson) = 1 THEN e.AfterJson ELSE NCHAR(123) + NCHAR(125) END, '$."Other fields changed (values excluded)"'), N''), N',') item
                WHERE LTRIM(RTRIM(item.[value])) NOT IN (N'', N'NextAttemptAtUtc', N'UpdatedAtUtc')
            )
            """;

        public static IQueryable<AuditEvent> Apply(AccountingDbContext context, string? activity)
        {
            if (context.Database.IsFinanceMySql())
            {
                const string technical = """
                    e.EntityType = 'PaymentBankingLink' AND e.Action = 'Updated'
                    AND e.ActorKind = 'System'
                    AND CASE WHEN JSON_VALID(e.BeforeJson) AND JSON_VALID(e.AfterJson)
                        THEN JSON_REMOVE(e.BeforeJson, '$.NextAttemptAtUtc', '$.UpdatedAtUtc') =
                             JSON_REMOVE(e.AfterJson, '$.NextAttemptAtUtc', '$.UpdatedAtUtc',
                                 '$."Other fields changed (values excluded)"')
                        ELSE FALSE END
                    AND (JSON_UNQUOTE(JSON_EXTRACT(e.AfterJson,
                        '$."Other fields changed (values excluded)"')) IS NULL OR
                        JSON_UNQUOTE(JSON_EXTRACT(e.AfterJson,
                        '$."Other fields changed (values excluded)"')) = 'NextAttemptAtUtc, UpdatedAtUtc')
                    """;
                var mysqlPredicate = activity switch
                {
                    null or "" or "All" => "1 = 1",
                    "Business" => "e.Action <> 'Snapshot' AND NOT (" + technical + ")",
                    "Technical" => technical,
                    "Snapshots" => "e.Action = 'Snapshot'",
                    _ => throw new ValidationException("Select Business, Technical, Snapshots or All activity.")
                };
                var mysqlSql = """
                    SELECT e.Id, e.AtUtc, e.Service, e.EntityType, e.EntityId,
                        e.Action, e.Actor, e.ActorKind,
                        CASE WHEN e.Service = 'BankingService.API'
                            AND NULLIF(TRIM(e.Branch), '') IS NULL
                            THEN mapped.Name ELSE e.Branch END AS Branch,
                        e.CompanyId, e.CorrelationId, e.BeforeJson, e.AfterJson
                    FROM audit__Events e
                    LEFT JOIN (
                        SELECT AccountingCompanyId, MIN(Name) AS Name
                        FROM amnikon__Branches
                        GROUP BY AccountingCompanyId
                        HAVING COUNT(*) = 1
                    ) mapped ON mapped.AccountingCompanyId = e.CompanyId
                    WHERE
                    """ + " " + mysqlPredicate;
                return context.AuditEvents.FromSqlRaw(mysqlSql).AsNoTracking();
            }

            var predicate = activity switch
            {
                null or "" or "All" => "1 = 1",
                "Business" => "e.IsRoutineSynchronization = 0 AND e.Action <> N'Snapshot' AND NOT (" + Technical + ")",
                "Technical" => "e.IsRoutineSynchronization = 1",
                "Snapshots" => "e.Action = N'Snapshot'",
                _ => throw new ValidationException("Select Business, Technical, Snapshots or All activity.")
            };

            // Display fallback uses the recorded company and a unique current mapping.
            // Original audit events, snapshots and recorded branches remain unchanged.
            var sql = """
                SELECT e.Id, e.AtUtc, e.Service, e.EntityType, e.EntityId,
                    e.Action, e.Actor, e.ActorKind,
                    CASE WHEN e.Service = N'BankingService.API'
                        AND NULLIF(LTRIM(RTRIM(e.Branch)), N'') IS NULL
                        THEN mapped.Name ELSE e.Branch END AS Branch,
                    e.CompanyId, e.CorrelationId, e.BeforeJson, e.AfterJson
                FROM audit.Events e
                LEFT JOIN
                (
                    SELECT AccountingCompanyId, MIN(Name) AS Name
                    FROM amnikon.Branches
                    GROUP BY AccountingCompanyId
                    HAVING COUNT(*) = 1
                ) mapped ON mapped.AccountingCompanyId = e.CompanyId
                WHERE
                """ + " " + predicate;

            if (activity == "Technical")
            {
                var comparison = sql[..sql.LastIndexOf("WHERE", StringComparison.Ordinal)] +
                    " WHERE e.IsRoutineSynchronization = 0 AND (" + Technical + ")";
                sql += " UNION ALL " + comparison;
            }

            return context.AuditEvents.FromSqlRaw(sql).AsNoTracking();
        }
    }
}
