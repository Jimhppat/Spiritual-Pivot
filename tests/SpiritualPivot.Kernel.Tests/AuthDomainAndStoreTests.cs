using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Persistence.Auth;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class AuthDomainAndStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp-auth-{Guid.NewGuid():N}");

    public AuthDomainAndStoreTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void UserRole_MapsFourBuiltInTiersAndRejectsUnknown()
    {
        Assert.Equal([UserRole.Operator, UserRole.Technician, UserRole.Engineer, UserRole.Developer], UserRoleInfo.All);
        Assert.Equal("操作员", UserRoleInfo.LabelOf(UserRole.Operator));
        Assert.Equal("技术员", UserRoleInfo.LabelOf(UserRole.Technician));
        Assert.Equal("工程师", UserRoleInfo.LabelOf(UserRole.Engineer));
        Assert.Equal("开发者", UserRoleInfo.LabelOf(UserRole.Developer));
        Assert.False(UserRoleInfo.IsDefined((UserRole)0));
        Assert.Throws<ArgumentOutOfRangeException>(() => UserRoleInfo.LabelOf((UserRole)99));
    }

    [Fact]
    public void UserAccount_ValidatesUuidV7UsernameAndBuiltInInvariants()
    {
        var id = Guid.CreateVersion7();
        var builtIn = new UserAccount(id, "  jimhppat  ", UserRole.Developer, isBuiltIn: true, hasPassword: false);
        Assert.Equal("Jimhppat", builtIn.Username);
        Assert.Equal("Jimhppat · 开发者", builtIn.DisplayLabel);

        Assert.Throws<ArgumentException>(() => new UserAccount(Guid.NewGuid(), "op1", UserRole.Operator, false, false));
        Assert.Throws<ArgumentException>(() => new UserAccount(id, "   ", UserRole.Operator, false, false));
        Assert.Throws<ArgumentException>(() => new UserAccount(id, "op\n1", UserRole.Operator, false, false));
        Assert.Throws<ArgumentException>(() => new UserAccount(id, new string('a', 65), UserRole.Operator, false, false));
        Assert.Throws<ArgumentException>(() => new UserAccount(id, "other", UserRole.Developer, isBuiltIn: true, hasPassword: false));
        Assert.Throws<ArgumentException>(() => new UserAccount(id, "Jimhppat", UserRole.Engineer, isBuiltIn: true, hasPassword: false));
    }

    [Fact]
    public void SqliteUserStore_SeedsPasswordlessJimhppatIdempotently()
    {
        var dbPath = Path.Combine(_tempDir, "auth.db");
        var store = new SqliteUserStore(dbPath);

        var users = store.ListUsers();
        var builtIn = Assert.Single(users);
        Assert.Equal("Jimhppat", builtIn.Username);
        Assert.Equal(UserRole.Developer, builtIn.Role);
        Assert.True(builtIn.IsBuiltIn);
        Assert.False(builtIn.HasPassword);

        var authed = store.AuthenticatePassword("jimhppat", "");
        Assert.Equal(builtIn.Id, authed.Id);

        var ex = Assert.Throws<InvalidOperationException>(() => store.AuthenticatePassword("Jimhppat", "123"));
        Assert.Contains("未设置密码", ex.Message);

        // 再次打开不会重复插入内置账号。
        var reopened = new SqliteUserStore(dbPath);
        Assert.Single(reopened.ListUsers());
    }

    [Fact]
    public void SqliteUserStore_SupportsMultiAccountCrudEmptyAndHashedPasswords()
    {
        var dbPath = Path.Combine(_tempDir, "auth.db");
        var store = new SqliteUserStore(dbPath);

        var eng = store.CreateUser("  eng01 ", UserRole.Engineer, "SuperSecret#88");
        var op = store.CreateUser("op01", UserRole.Operator, null);
        Assert.True(eng.HasPassword);
        Assert.False(op.HasPassword);

        // 数据库文件中绝不包含明文密码。
        var rawBytes = File.ReadAllBytes(dbPath);
        Assert.DoesNotContain("SuperSecret#88", Encoding.UTF8.GetString(rawBytes));

        // 大小写不敏感防重名，但密码区分大小写。
        Assert.Throws<InvalidOperationException>(() => store.CreateUser("ENG01", UserRole.Technician, "123"));
        Assert.Throws<InvalidOperationException>(() => store.CreateUser("jimhppat", UserRole.Operator, "123"));
        Assert.Throws<ArgumentException>(() => store.CreateUser("tech01", UserRole.Technician, "   "));

        Assert.Equal(eng.Id, store.AuthenticatePassword("ENG01", "SuperSecret#88").Id);
        Assert.Throws<InvalidOperationException>(() => store.AuthenticatePassword("eng01", ""));
        Assert.Throws<InvalidOperationException>(() => store.AuthenticatePassword("eng01", "supersecret#88"));
        Assert.Equal(op.Id, store.AuthenticatePassword("op01", null).Id);

        // 只改角色不改密码时，原密码继续有效。
        var promoted = store.UpdateUser(eng.Id, "eng01-lead", UserRole.Developer, changePassword: false, newPassword: null);
        Assert.Equal(UserRole.Developer, promoted.Role);
        Assert.True(promoted.HasPassword);
        Assert.Equal(eng.Id, store.AuthenticatePassword("eng01-lead", "SuperSecret#88").Id);

        // 清空密码后可直接空密码登录。
        var cleared = store.UpdateUser(eng.Id, "eng01-lead", UserRole.Engineer, changePassword: true, newPassword: "");
        Assert.False(cleared.HasPassword);
        Assert.Equal(eng.Id, store.AuthenticatePassword("eng01-lead", "").Id);

        store.DeleteUser(op.Id);
        Assert.Null(store.FindByUsername("op01"));
    }

    [Fact]
    public void SqliteUserStore_ProtectsBuiltInJimhppatWhileAllowingPasswordChangeAndClear()
    {
        var store = new SqliteUserStore(Path.Combine(_tempDir, "auth.db"));
        var builtIn = store.FindByUsername("Jimhppat")!;

        Assert.Throws<InvalidOperationException>(() => store.DeleteUser(builtIn.Id));
        Assert.Throws<InvalidOperationException>(() =>
            store.UpdateUser(builtIn.Id, "Admin", UserRole.Developer, changePassword: false, newPassword: null));
        Assert.Throws<InvalidOperationException>(() =>
            store.UpdateUser(builtIn.Id, "Jimhppat", UserRole.Engineer, changePassword: false, newPassword: null));

        var withPass = store.UpdateUser(builtIn.Id, "Jimhppat", UserRole.Developer, changePassword: true, newPassword: "Dev#2026");
        Assert.True(withPass.HasPassword);
        Assert.Equal(builtIn.Id, store.AuthenticatePassword("Jimhppat", "Dev#2026").Id);

        var cleared = store.UpdateUser(builtIn.Id, "Jimhppat", UserRole.Developer, changePassword: true, newPassword: null);
        Assert.False(cleared.HasPassword);
        Assert.Equal(builtIn.Id, store.AuthenticatePassword("Jimhppat", "").Id);
    }

    [Fact]
    public void SqliteUserStore_RejectsUnsupportedSchemaVersion()
    {
        var dbPath = Path.Combine(_tempDir, "future.db");
        using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            conn.Open();
            conn.Execute("PRAGMA user_version = 99;");
        }

        Assert.Throws<InvalidDataException>(() => new SqliteUserStore(dbPath));
    }

    [Fact]
    public void SqliteUserStore_RejectsForeignZeroVersionDatabase_AndCorruptedBuiltInRow()
    {
        var foreignDb = Path.Combine(_tempDir, "foreign.db");
        using (var conn = new SqliteConnection($"Data Source={foreignDb};Pooling=False"))
        {
            conn.Open();
            conn.Execute("CREATE TABLE ForeignTable (Id INTEGER PRIMARY KEY);");
        }
        Assert.Throws<InvalidDataException>(() => new SqliteUserStore(foreignDb));
        using (var verify = new SqliteConnection($"Data Source={foreignDb};Pooling=False"))
        {
            verify.Open();
            Assert.Equal(0, verify.ExecuteScalar<long>("PRAGMA user_version;"));
            Assert.Equal(["ForeignTable"], verify.Query<string>("SELECT name FROM sqlite_master WHERE type='table';").ToArray());
        }

        var corruptedDb = Path.Combine(_tempDir, "corrupt-builtin.db");
        _ = new SqliteUserStore(corruptedDb);
        using (var conn = new SqliteConnection($"Data Source={corruptedDb};Pooling=False"))
        {
            conn.Open();
            conn.Execute("UPDATE Users SET IsBuiltIn = 0 WHERE Username = 'Jimhppat';");
        }
        Assert.Throws<InvalidDataException>(() => new SqliteUserStore(corruptedDb));
    }

    [Fact]
    public void JsonLoginCache_RoundTripsAndClearsTokenWhenUnchecked()
    {
        var cache = new JsonLoginCache(Path.Combine(_tempDir, "login.json"));
        Assert.Equal(default, cache.Load());

        cache.Save(new LoginCacheEntry(" eng01 ", RememberPassword: true, RememberToken: " token-abc "));
        var loaded = cache.Load();
        Assert.Equal("eng01", loaded.LastUsername);
        Assert.True(loaded.RememberPassword);
        Assert.Equal("token-abc", loaded.RememberToken);

        cache.Save(new LoginCacheEntry("eng01", RememberPassword: false, RememberToken: "should-drop"));
        var uncheckedEntry = cache.Load();
        Assert.Equal("eng01", uncheckedEntry.LastUsername);
        Assert.False(uncheckedEntry.RememberPassword);
        Assert.Null(uncheckedEntry.RememberToken);
    }
}
