using SpiritualPivot.Application.Auth;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Auth;
using SpiritualPivot.Persistence.Auth;
using SpiritualPivot.Persistence.BlackBox;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class AuthSessionAndViewModelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp-auth-vm-{Guid.NewGuid():N}");

    public AuthSessionAndViewModelTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void FirstLaunch_PrefillsJimhppatAndLogsInWithoutPassword()
    {
        var session = CreateSession();
        var vm = new LoginViewModel(session);

        Assert.Equal("登录", vm.WindowTitle);
        Assert.Equal("退出", vm.CancelText);
        Assert.Equal("Jimhppat", vm.Username);
        Assert.Equal("未设密码，留空登录", vm.PasswordPlaceholder);
        Assert.False(vm.UseRememberedToken);

        Assert.True(vm.TryLogin(out var loggedIn));
        Assert.NotNull(loggedIn);
        Assert.Equal("Jimhppat", session.CurrentUser?.Username);
        Assert.Equal(UserRole.Developer, session.CurrentUser?.Role);
    }

    [Fact]
    public void RememberPassword_PersistsTokenWithoutPlaintextAndSkipsPasswordOnRestart()
    {
        var dbPath = Path.Combine(_tempDir, "auth.db");
        var cachePath = Path.Combine(_tempDir, "login.json");

        var firstSession = new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath));
        firstSession.CreateUser("eng01", UserRole.Engineer, "BurnIn#2026");

        var firstVm = new LoginViewModel(firstSession)
        {
            Username = "eng01",
            Password = "BurnIn#2026",
            RememberPassword = true
        };
        Assert.True(firstVm.TryLogin(out _));

        // 缓存文件不含明文密码。
        var cacheJson = File.ReadAllText(cachePath);
        Assert.DoesNotContain("BurnIn#2026", cacheJson);

        // 重启后自动带出账号和已记住的令牌，无需输入密码即可登录。
        var secondSession = new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath));
        var secondVm = new LoginViewModel(secondSession);
        Assert.Equal("eng01", secondVm.Username);
        Assert.True(secondVm.RememberPassword);
        Assert.True(secondVm.UseRememberedToken);
        Assert.Equal("已记住密码", secondVm.PasswordPlaceholder);

        Assert.True(secondVm.TryLogin(out var relogged));
        Assert.Equal("eng01", relogged?.Username);
    }

    [Fact]
    public void RememberedToken_ExitsTokenModeWhenUncheckedEditedOrPasswordChanged()
    {
        var dbPath = Path.Combine(_tempDir, "auth.db");
        var cachePath = Path.Combine(_tempDir, "login.json");

        var setup = new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath));
        var eng = setup.CreateUser("eng01", UserRole.Engineer, "Pass#1");
        setup.Login("eng01", "Pass#1", rememberPassword: true);

        // 取消勾选“记住密码”后必须输入密码。
        var vmUncheck = new LoginViewModel(new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath)));
        Assert.True(vmUncheck.UseRememberedToken);
        vmUncheck.RememberPassword = false;
        Assert.False(vmUncheck.UseRememberedToken);
        Assert.False(vmUncheck.TryLogin(out _));
        Assert.True(vmUncheck.HasError);

        // 切换到其他账号时不再复用原账号令牌。
        var vmSwitch = new LoginViewModel(new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath)));
        vmSwitch.Username = "Jimhppat";
        Assert.False(vmSwitch.UseRememberedToken);
        Assert.True(vmSwitch.TryLogin(out var dev));
        Assert.Equal("Jimhppat", dev?.Username);

        // 重新记住 eng01，随后修改密码会使旧令牌自动失效。
        setup.Login("eng01", "Pass#1", rememberPassword: true);
        setup.UpdateUser(eng.Id, "eng01", UserRole.Engineer, changePassword: true, newPassword: "Pass#2");

        var vmAfterChange = new LoginViewModel(new AuthSession(new SqliteUserStore(dbPath), new JsonLoginCache(cachePath)));
        Assert.Equal("eng01", vmAfterChange.Username);
        Assert.False(vmAfterChange.UseRememberedToken);
        Assert.False(vmAfterChange.RememberPassword);
    }

    [Fact]
    public async Task AuthSession_RecordsBlackBoxAuditEventsAndBlocksDeletingActiveUser()
    {
        await using var engine = new BlackBoxEngine(new SqliteBlackBoxStore(Path.Combine(_tempDir, "bb")));
        var session = new AuthSession(
            new SqliteUserStore(Path.Combine(_tempDir, "auth.db")),
            new JsonLoginCache(Path.Combine(_tempDir, "login.json")),
            engine);

        session.Login("Jimhppat", "", rememberPassword: false);
        var usersVm = new UserManagementViewModel(session);
        var tech = usersVm.Create("tech01", UserRole.Technician, "T#123");
        var op = usersVm.Create("op01", UserRole.Operator, null);

        Assert.Throws<InvalidOperationException>(() => session.Login("tech01", "wrong", rememberPassword: false));

        // 当前已登录账号禁止自删，其他普通账号可删除。
        Assert.True(usersVm.Items.Single(item => item.IsCurrent).IsBuiltIn);
        usersVm.SelectedItem = usersVm.Items.Single(item => item.IsCurrent);
        Assert.False(usersVm.CanSwitch);
        usersVm.SelectedItem = usersVm.Items.Single(item => item.Id == tech.Id);
        Assert.True(usersVm.CanSwitch);
        var switchVm = usersVm.PrepareSwitch(usersVm.SelectedItem);
        Assert.Equal("切换账号", switchVm.WindowTitle);
        Assert.Equal("tech01", switchVm.Username);
        switchVm.Password = "T#123";
        Assert.True(switchVm.TryLogin(out _));

        usersVm.Reload();
        Assert.False(usersVm.CanSwitch);
        var techRow = usersVm.Items.Single(item => item.Id == tech.Id);
        var opRow = usersVm.Items.Single(item => item.Id == op.Id);
        Assert.False(techRow.CanDelete);
        Assert.True(opRow.CanDelete);
        Assert.Throws<InvalidOperationException>(() => usersVm.Delete(techRow));

        usersVm.Update(techRow, "tech01-senior", UserRole.Engineer, changePassword: false, newPassword: null);
        Assert.Equal("tech01-senior", session.CurrentUser?.Username);
        Assert.Equal(UserRole.Engineer, session.CurrentUser?.Role);

        usersVm.Delete(opRow);
        Assert.DoesNotContain(usersVm.Items, item => item.Id == op.Id);

        var actions = engine.GetRecent().Select(item => item.Action).ToArray();
        Assert.Contains("Auth.Login", actions);
        Assert.Contains("Auth.UserCreated", actions);
        Assert.Contains("Auth.LoginFailed", actions);
        Assert.Contains("Auth.Switched", actions);
        Assert.Contains("Auth.UserUpdated", actions);
        Assert.Contains("Auth.UserDeleted", actions);
    }

    private AuthSession CreateSession() => new(
        new SqliteUserStore(Path.Combine(_tempDir, "auth.db")),
        new JsonLoginCache(Path.Combine(_tempDir, "login.json")));
}
