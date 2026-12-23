using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace SparkFinance.Database
{
    public sealed class DocumentNumberCounter
    {
        public string ScopeKey { get; set; } = string.Empty;

        public int LastNumber { get; set; }
    }

    public static class DocumentNumbering
    {
        public static void MapDocumentNumberCounters(this ModelBuilder model)
        {
            model.Entity<DocumentNumberCounter>(entity =>
            {
                entity.ToTable("DocumentNumberCounters", "dbo");
                entity.HasKey(counter => counter.ScopeKey);
                entity.Property(counter => counter.ScopeKey).HasMaxLength(40);
            });
        }

        public static async Task<string> NextAsync(
            DbContext context,
            string documentType,
            string branch,
            DateOnly date,
            CancellationToken cancellationToken)
        {
            if (context.Database.CurrentTransaction == null)
            {
                throw new InvalidOperationException("Document numbering requires an active transaction.");
            }

            if (documentType is not ("INV" or "QTN" or "CDN" or "PAY" or "PUR" or "BILL" or "VCN" or "PMT"))
            {
                throw new ArgumentException("Unsupported document type.", nameof(documentType));
            }

            var sqlServer = context.Database.IsSqlServer();
            var helper = context.GetService<ISqlGenerationHelper>();
            string Table(string schema, string name)
            {
                if (sqlServer)
                {
                    return helper.DelimitIdentifier(name, schema);
                }

                if (context.Database.ProviderName == "MySql.EntityFrameworkCore" &&
                    context is IMySqlTableMappingContext mappings &&
                    mappings.MySqlTableMappings.TryGetValue(schema + "." + name, out var physicalName))
                {
                    return helper.DelimitIdentifier(physicalName);
                }

                throw new NotSupportedException("Configure verified document numbering table mappings for this database provider.");
            }

            var branches = Table("amnikon", "Branches");
            var counters = Table("dbo", "DocumentNumberCounters");
            var prefixColumn = helper.DelimitIdentifier("InvoiceNumberPrefix");
            var nameColumn = helper.DelimitIdentifier("Name");
            var activeColumn = helper.DelimitIdentifier("IsActive");
            var keyColumn = helper.DelimitIdentifier("ScopeKey");
            var valueColumn = helper.DelimitIdentifier("LastNumber");
            var connection = context.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.Transaction = context.Database.CurrentTransaction.GetDbTransaction();
            command.CommandTimeout = context.Database.GetCommandTimeout() ?? 30;
            command.CommandText = $"SELECT {prefixColumn} FROM {branches} WHERE {nameColumn} = @branch AND {activeColumn} = 1";
            AddParameter(command, "@branch", branch);
            var code = (await command.ExecuteScalarAsync(cancellationToken) as string)?.Trim();

            if (string.IsNullOrEmpty(code) || code.Length > 10 ||
                code.Any(character => !char.IsAsciiLetterOrDigit(character)))
            {
                throw new ArgumentException("Configure a branch code of 1–10 letters or digits in the active branch's invoice details before issuing this document.");
            }

            var year = date.Year.ToString("D4", CultureInfo.InvariantCulture);
            var scopeKey = $"{documentType}-{code}-{year}";
            command.Parameters.Clear();
            AddParameter(command, "@key", scopeKey);
            command.CommandText = sqlServer
                ? $"SELECT {valueColumn} FROM {counters} WITH (UPDLOCK, HOLDLOCK) WHERE {keyColumn} = @key"
                : $"SELECT {valueColumn} FROM {counters} WHERE {keyColumn} = @key FOR UPDATE";
            var current = await command.ExecuteScalarAsync(cancellationToken);
            var previous = current == null || current == DBNull.Value
                ? 0
                : Convert.ToInt32(current, CultureInfo.InvariantCulture);

            if (previous < 0 || previous >= 999999)
            {
                throw new InvalidOperationException("This document number sequence requires review.");
            }

            var next = previous + 1;
            AddParameter(command, "@next", next);
            command.CommandText = current == null || current == DBNull.Value
                ? $"INSERT INTO {counters} ({keyColumn}, {valueColumn}) VALUES (@key, @next)"
                : $"UPDATE {counters} SET {valueColumn} = @next WHERE {keyColumn} = @key";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return $"{scopeKey}-{next.ToString("D6", CultureInfo.InvariantCulture)}";
        }

        private static void AddParameter(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            if (value is string text)
            {
                parameter.DbType = DbType.String;
                parameter.Size = text.Length;
            }
            command.Parameters.Add(parameter);
        }
    }
}
