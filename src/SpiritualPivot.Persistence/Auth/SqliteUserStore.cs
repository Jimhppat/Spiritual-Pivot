using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Kernel.Auth;

namespace SpiritualPivot.Persistence.Auth;

/// <summary>本机离线多账号 SQLite 存储。</summary>
public sealed class SqliteUserStore : IUserStore
{
    private const int FormatVersion = 1;

    private const string CreateSchemaSql = """
        CREATE TABLE Users (
            Id                TEXT    PRIMARY KEY,
            Username          TEXT    NOT NULL COLLATE NOCASE UNIQUE,
            Role              INTEGER NOT NULL,
            PasswordHash      BLOB    NULL,
            PasswordSalt      BLOB    NULL,
            RememberTokenHash BLOB    NULL,
            IsBuiltIn         INTEGER NOT NULL DEFAULT 0,
            CreatedAtUtc      TEXT    NOT NULL,
            CHECK ((PasswordHash IS NULL AND PasswordSalt IS NULL)
                OR (PasswordHash IS NOT NULL AND PasswordSalt IS NOT NULL))
        );
        """;

    private const string SelectColumns =
        "SELECT Id, Username, Role, PasswordHash, PasswordSalt, RememberTokenHash, IsBuiltIn FROM Users";

    private readonly string _databasePath;
    private readonly Lock _gate = new();

    public SqliteUserStore(string? databasePath = null)
    {
        var target = string.IsNullOrWhiteSpace(databasePath) ? DefaultDatabasePath : databasePath;
        _databasePath = Path.GetFullPath(target);
        EnsureInitialized();
    }

    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Spiritual Pivot", "auth.db");

    public string DatabasePath => _databasePath;

    public IReadOnlyList<UserAccount> ListUsers() => WithConnection(connection =>
    {
        var rows = connection.Query<UserRow>(
            $"{SelectColumns} ORDER BY IsBuiltIn DESC, Role DESC, Username COLLATE NOCASE ASC;");
        return rows.Select(ToAccount).ToArray();
    });

    public UserAccount? FindByUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        var trimmed = username.Trim();
        return WithConnection(connection =>
        {
            var row = QueryByUsername(connection, null, trimmed);
            return row is null ? null : ToAccount(row);
        });
    }

    public UserAccount AuthenticatePassword(string username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("请输入账号名称。", nameof(username));

        var trimmed = username.Trim();
        return WithConnection(connection =>
        {
            var row = QueryByUsername(connection, null, trimmed)
                ?? throw new InvalidOperationException("账号不存在。");
            var account = ToAccount(row);

            if (!account.HasPassword)
            {
                if (!string.IsNullOrEmpty(password))
                    throw new InvalidOperationException("该账号未设置密码，请留空直接登录。");
                return account;
            }

            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException("请输入密码。");
            if (!PasswordHasher.VerifyPassword(password, row.PasswordHash, row.PasswordSalt))
                throw new InvalidOperationException("密码错误。");

            return account;
        });
    }

    public UserAccount? TryAuthenticateToken(string username, string rememberToken)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        var trimmed = username.Trim();
        return WithConnection(connection =>
        {
            var row = QueryByUsername(connection, null, trimmed);
            if (row is null) return null;
            var account = ToAccount(row);
            if (!account.HasPassword) return account;
            return PasswordHasher.VerifyRememberToken(rememberToken, row.RememberTokenHash) ? account : null;
        });
    }

    public string? IssueRememberToken(Guid userId) => WithTransaction((connection, tx) =>
    {
        var row = QueryById(connection, tx, userId) ?? throw new InvalidOperationException("账号不存在。");
        var account = ToAccount(row);
        if (!account.HasPassword)
        {
            connection.Execute("UPDATE Users SET RememberTokenHash = NULL WHERE Id = @Id;", new { Id = userId }, tx);
            return null;
        }

        var (token, hash) = PasswordHasher.CreateRememberToken();
        connection.Execute("UPDATE Users SET RememberTokenHash = @Hash WHERE Id = @Id;",
            new { Id = userId, Hash = hash }, tx);
        return token;
    });

    public void ClearRememberToken(Guid userId) => WithTransaction((connection, tx) =>
    {
        connection.Execute("UPDATE Users SET RememberTokenHash = NULL WHERE Id = @Id;", new { Id = userId }, tx);
        return 0;
    });

    public UserAccount CreateUser(string username, UserRole role, string? password)
    {
        var normalizedName = UserAccount.NormalizeUsername(username);
        if (!UserRoleInfo.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "未知的角色级别。");
        var normalizedPassword = PasswordHasher.NormalizePassword(password);

        return WithTransaction((connection, tx) =>
        {
            EnsureUniqueUsername(connection, tx, normalizedName, excludeId: null);
            var (hash, salt) = normalizedPassword is null
                ? ((byte[]?)null, (byte[]?)null)
                : PasswordHasher.HashPassword(normalizedPassword);

            var account = new UserAccount(
                Guid.CreateVersion7(), normalizedName, role, isBuiltIn: false, hasPassword: hash is not null);

            connection.Execute(
                """
                INSERT INTO Users (Id, Username, Role, PasswordHash, PasswordSalt, RememberTokenHash, IsBuiltIn, CreatedAtUtc)
                VALUES (@Id, @Username, @Role, @Hash, @Salt, NULL, 0, @CreatedAtUtc);
                """,
                new
                {
                    account.Id,
                    account.Username,
                    Role = (int)account.Role,
                    Hash = hash,
                    Salt = salt,
                    CreatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
                }, tx);

            return account;
        });
    }

    public UserAccount UpdateUser(Guid userId, string username, UserRole role, bool changePassword, string? newPassword)
    {
        var normalizedName = UserAccount.NormalizeUsername(username);
        if (!UserRoleInfo.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "未知的角色级别。");
        var normalizedPassword = changePassword ? PasswordHasher.NormalizePassword(newPassword) : null;

        return WithTransaction((connection, tx) =>
        {
            var row = QueryById(connection, tx, userId) ?? throw new InvalidOperationException("账号不存在。");
            var current = ToAccount(row);
            if (current.IsBuiltIn)
            {
                if (!UserAccount.UsernameComparer.Equals(normalizedName, UserAccount.BuiltInUsername))
                    throw new InvalidOperationException($"内置开发者账号名称固定为 {UserAccount.BuiltInUsername}，不能修改。");
                if (role != UserRole.Developer)
                    throw new InvalidOperationException("内置开发者账号角色不能降级。");
                normalizedName = UserAccount.BuiltInUsername;
            }

            EnsureUniqueUsername(connection, tx, normalizedName, userId);

            var (hash, salt, tokenHash) = changePassword
                ? normalizedPassword is null
                    ? ((byte[]?)null, (byte[]?)null, (byte[]?)null)
                    : (PasswordHasher.HashPassword(normalizedPassword) is var pair ? (pair.Hash, pair.Salt, (byte[]?)null) : default)
                : (row.PasswordHash, row.PasswordSalt, row.RememberTokenHash);

            connection.Execute(
                """
                UPDATE Users
                SET Username = @Username, Role = @Role, PasswordHash = @Hash, PasswordSalt = @Salt, RememberTokenHash = @TokenHash
                WHERE Id = @Id;
                """,
                new
                {
                    Id = userId,
                    Username = normalizedName,
                    Role = (int)role,
                    Hash = hash,
                    Salt = salt,
                    TokenHash = tokenHash
                }, tx);

            return new UserAccount(userId, normalizedName, role, current.IsBuiltIn, hash is not null);
        });
    }

    public void DeleteUser(Guid userId) => WithTransaction((connection, tx) =>
    {
        var row = QueryById(connection, tx, userId) ?? throw new InvalidOperationException("账号不存在。");
        if (row.IsBuiltIn != 0)
            throw new InvalidOperationException("内置开发者账号不能删除。");

        connection.Execute("DELETE FROM Users WHERE Id = @Id;", new { Id = userId }, tx);
        return 0;
    });

    private void EnsureInitialized()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        WithTransaction((connection, tx) =>
        {
            var version = connection.ExecuteScalar<int>("PRAGMA user_version;", transaction: tx);
            var exists = SqliteDatabase.TableExists(connection, tx, "Users");
            if (version == 0 && !exists && connection.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master;", transaction: tx) == 0)
            {
                connection.Execute(CreateSchemaSql, transaction: tx);
                connection.Execute($"PRAGMA user_version = {FormatVersion};", transaction: tx);
            }
            else if (version != FormatVersion || !exists)
            {
                throw new InvalidDataException($"账号数据库版本或结构不受支持（版本 {version}）。");
            }

            SeedBuiltInDeveloper(connection, tx);
            return 0;
        });
    }

    private static void SeedBuiltInDeveloper(SqliteConnection connection, SqliteTransaction tx)
    {
        var matches = connection.Query<UserRow>(
            $"{SelectColumns} WHERE IsBuiltIn = 1 OR Username = @Name COLLATE NOCASE;",
            new { Name = UserAccount.BuiltInUsername }, tx).ToArray();

        if (matches.Length > 1)
            throw new InvalidDataException("账号数据库中存在多条内置开发者账号记录。");
        if (matches.Length == 1)
        {
            var builtIn = matches[0];
            if (builtIn.IsBuiltIn != 1 || !UserAccount.UsernameComparer.Equals(builtIn.Username, UserAccount.BuiltInUsername)
                || (UserRole)builtIn.Role != UserRole.Developer)
                throw new InvalidDataException("内置开发者账号元数据已损坏。");
            _ = ToAccount(builtIn);
            return;
        }

        connection.Execute(
            """
            INSERT INTO Users (Id, Username, Role, PasswordHash, PasswordSalt, RememberTokenHash, IsBuiltIn, CreatedAtUtc)
            VALUES (@Id, @Username, @Role, NULL, NULL, NULL, 1, @CreatedAtUtc);
            """,
            new
            {
                Id = Guid.CreateVersion7(),
                Username = UserAccount.BuiltInUsername,
                Role = (int)UserRole.Developer,
                CreatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            }, tx);
    }

    private static void EnsureUniqueUsername(SqliteConnection connection, SqliteTransaction tx, string username, Guid? excludeId)
    {
        var existing = QueryByUsername(connection, tx, username);
        if (existing is not null && existing.Id != excludeId)
            throw new InvalidOperationException($"账号“{username}”已存在。");
    }

    private static UserRow? QueryByUsername(SqliteConnection connection, SqliteTransaction? tx, string username) =>
        connection.QueryFirstOrDefault<UserRow>(
            $"{SelectColumns} WHERE Username = @Username COLLATE NOCASE;",
            new { Username = username }, tx);

    private static UserRow? QueryById(SqliteConnection connection, SqliteTransaction? tx, Guid id) =>
        connection.QueryFirstOrDefault<UserRow>($"{SelectColumns} WHERE Id = @Id;", new { Id = id }, tx);

    private static UserAccount ToAccount(UserRow row)
    {
        var hasHash = row.PasswordHash is not null;
        var hasSalt = row.PasswordSalt is not null;
        if (hasHash != hasSalt)
            throw new InvalidDataException($"账号“{row.Username}”的密码存储数据已损坏。");
        if (hasHash && (row.PasswordHash!.Length != PasswordHasher.HashSize || row.PasswordSalt!.Length != PasswordHasher.SaltSize))
            throw new InvalidDataException($"账号“{row.Username}”的密码摘要长度异常。");
        if (!UserRoleInfo.IsDefined((UserRole)row.Role))
            throw new InvalidDataException($"账号“{row.Username}”的角色级别非法：{row.Role}。");

        try { return new UserAccount(row.Id, row.Username, (UserRole)row.Role, row.IsBuiltIn != 0, hasHash); }
        catch (ArgumentException ex) { throw new InvalidDataException($"账号“{row.Username}”数据损坏：{ex.Message}", ex); }
    }

    private T WithConnection<T>(Func<SqliteConnection, T> action)
    {
        lock (_gate)
        {
            try
            {
                using var connection = SqliteDatabase.OpenConnection(_databasePath, SqliteOpenMode.ReadWriteCreate);
                return action(connection);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteDatabase.CorruptErrorCode or SqliteDatabase.NotADatabaseErrorCode)
            {
                throw new InvalidDataException("账号数据库文件已损坏。", ex);
            }
        }
    }

    private T WithTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> action) => WithConnection(connection =>
    {
        using var tx = SqliteDatabase.BeginImmediateTransaction(connection);
        var result = action(connection, tx);
        tx.Commit();
        return result;
    });

    private sealed class UserRow
    {
        public Guid Id { get; init; }
        public string Username { get; init; } = "";
        public int Role { get; init; }
        public byte[]? PasswordHash { get; init; }
        public byte[]? PasswordSalt { get; init; }
        public byte[]? RememberTokenHash { get; init; }
        public long IsBuiltIn { get; init; }
    }
}
