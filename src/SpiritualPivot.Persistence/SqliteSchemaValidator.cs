using Dapper;
using Microsoft.Data.Sqlite;

namespace SpiritualPivot.Persistence;

/// <summary>数据库结构校验失败结果。</summary>
internal sealed record SchemaError(string Message, string Details = "")
{
    public InvalidDataException ToException() => new(Message + Details);
}

/// <summary>TopologyNodes 表结构、外键与索引校验器。</summary>
internal static class SqliteSchemaValidator
{
    private const string TableName = "TopologyNodes";
    private const string SiblingNameUniqueIndex = "UX_TopologyNodes_ParentId_Name";
    private const string SingleRootUniqueIndex = "UX_TopologyNodes_SingleRoot";

    private sealed record ColumnDefinition(string Name, string Type, bool NotNull = true, bool PrimaryKey = false);

    private static readonly ColumnDefinition[] ExpectedColumns =
    [
        new("Id", "TEXT", PrimaryKey: true),
        new("ParentId", "TEXT", NotNull: false),
        new("Type", "INTEGER"),
        new("Name", "TEXT"),
        new("BarcodeCount", "INTEGER")
    ];

    public static SchemaError? GetSchemaError(SqliteConnection connection, SqliteTransaction? transaction)
    {
        if (!SqliteDatabase.TableExists(connection, transaction, TableName))
            return new($"数据库缺少必需的数据表 {TableName}。");

        return CheckColumns(connection, transaction)
            ?? CheckForeignKeys(connection, transaction)
            ?? CheckIndexes(connection, transaction);
    }

    private static SchemaError? CheckColumns(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var columns = connection.Query<TableColumnInfo>("PRAGMA table_info(TopologyNodes);", transaction: transaction)
            .ToDictionary(static c => c.Name, StringComparer.OrdinalIgnoreCase);

        if (columns.Count != ExpectedColumns.Length)
        {
            var expectedNames = ExpectedColumns.Select(static c => c.Name).ToArray();
            var missing = string.Join(", ", expectedNames.Except(columns.Keys, columns.Comparer));
            var extra = string.Join(", ", columns.Keys.Except(expectedNames, columns.Comparer));
            return new(
                "项目数据库结构与当前版本不兼容。" +
                (missing.Length > 0 ? $"缺少必需列 {missing}。" : string.Empty) +
                (extra.Length > 0 ? $"多余列 {extra}。" : string.Empty),
                $"数据表 {TableName} 期望 {ExpectedColumns.Length} 列（{string.Join(", ", expectedNames)}），实际 {columns.Count} 列。");
        }

        foreach (var expected in ExpectedColumns)
        {
            if (GetColumnError(columns, expected) is { } error) return error;
        }

        return null;
    }

    private static SchemaError? GetColumnError(Dictionary<string, TableColumnInfo> columns, ColumnDefinition expected)
    {
        if (!columns.TryGetValue(expected.Name, out var column))
            return new($"数据表 {TableName} 缺少必需列 {expected.Name}。");
        if (!string.Equals(column.Type, expected.Type, StringComparison.OrdinalIgnoreCase))
            return new($"数据表 {TableName} 列 {expected.Name} 类型非法：期望 {expected.Type}，实际 {column.Type}。");
        if ((column.NotNull != 0) != expected.NotNull)
            return new($"数据表 {TableName} 列 {expected.Name} 的 NOT NULL 约束不符合规范。");
        if ((column.Pk != 0) != expected.PrimaryKey)
            return new($"数据表 {TableName} 列 {expected.Name} 的主键约束不符合规范。");
        return null;
    }

    private static SchemaError? CheckForeignKeys(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var foreignKeys = connection.Query<ForeignKeyInfo>(
            "PRAGMA foreign_key_list(TopologyNodes);", transaction: transaction).ToList();
        var hasCascadeSelfFk = foreignKeys.Any(static fk =>
            string.Equals(fk.Table, TableName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.From, "ParentId", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.To, "Id", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(fk.On_Delete, "CASCADE", StringComparison.OrdinalIgnoreCase));

        if (!hasCascadeSelfFk)
            return new($"数据表 {TableName} 缺少指向自身的 ParentId -> Id ON DELETE CASCADE 外键约束。");

        if (connection.Query("PRAGMA foreign_key_check(TopologyNodes);", transaction: transaction).Any())
            return new($"数据表 {TableName} 存在违反外键完整性的损坏数据。");

        return null;
    }

    private static SchemaError? CheckIndexes(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var indexes = connection.Query<IndexInfo>("PRAGMA index_list(TopologyNodes);", transaction: transaction)
            .ToDictionary(static idx => idx.Name, StringComparer.OrdinalIgnoreCase);

        if (!indexes.TryGetValue(SiblingNameUniqueIndex, out var siblingIndex) || siblingIndex.Unique != 1)
            return new($"数据表 {TableName} 缺少同父级名称唯一索引 {SiblingNameUniqueIndex}。");
        if (!indexes.TryGetValue(SingleRootUniqueIndex, out var rootIndex) || rootIndex.Unique != 1)
            return new($"数据表 {TableName} 缺少单根节点唯一索引 {SingleRootUniqueIndex}。");

        return null;
    }

    private sealed class TableColumnInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public int NotNull { get; init; }
        public int Pk { get; init; }
    }

    private sealed class ForeignKeyInfo
    {
        public string Table { get; init; } = string.Empty;
        public string From { get; init; } = string.Empty;
        public string To { get; init; } = string.Empty;
        public string On_Delete { get; init; } = string.Empty;
    }

    private sealed class IndexInfo
    {
        public string Name { get; init; } = string.Empty;
        public int Unique { get; init; }
    }
}
