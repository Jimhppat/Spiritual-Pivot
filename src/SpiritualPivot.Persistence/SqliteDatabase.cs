using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace SpiritualPivot.Persistence;

/// <summary>SQLite 连接、事务与 Guid 映射基础设施。</summary>
internal static class SqliteDatabase
{
    public const int CorruptErrorCode = 11;
    public const int NotADatabaseErrorCode = 26;

    static SqliteDatabase()
    {
        SqlMapper.RemoveTypeMap(typeof(Guid));
        SqlMapper.RemoveTypeMap(typeof(Guid?));
        SqlMapper.AddTypeHandler(new SqliteGuidTypeHandler());
    }

    public static SqliteConnection OpenConnection(
        string databaseFilePath, SqliteOpenMode mode, int defaultTimeout = 3, bool foreignKeys = true)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = mode,
            ForeignKeys = foreignKeys,
            Pooling = false,
            DefaultTimeout = defaultTimeout
        };

        var connection = new SqliteConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            if (foreignKeys) connection.Execute("PRAGMA foreign_keys = ON;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static SqliteTransaction BeginImmediateTransaction(SqliteConnection connection) =>
        connection.BeginTransaction(IsolationLevel.Unspecified, deferred: false);

    public static bool TableExists(SqliteConnection connection, SqliteTransaction? transaction, string tableName) =>
        connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;",
            new { TableName = tableName },
            transaction) == 1;

    public static bool ColumnExists(
        SqliteConnection connection, SqliteTransaction? transaction, string tableName, string columnName) =>
        connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM pragma_table_info(@tableName) WHERE name = @columnName;",
            new { tableName, columnName },
            transaction) == 1;

    private sealed class SqliteGuidTypeHandler : SqlMapper.TypeHandler<Guid>
    {
        public override void SetValue(IDbDataParameter parameter, Guid value)
        {
            parameter.DbType = DbType.String;
            parameter.Value = value.ToString("D");
        }

        public override Guid Parse(object value) => value switch
        {
            Guid guid => guid,
            string text when Guid.TryParseExact(text, "D", out var parsed) => parsed,
            _ => throw new InvalidDataException($"数据库中的 UUID 字段值非法：\"{value}\"。")
        };
    }
}
