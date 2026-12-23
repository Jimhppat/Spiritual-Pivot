using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SpiritualPivot.Persistence;

/// <summary>基于命名 Mutex 的单项目跨进程访问锁。</summary>
internal sealed class ProjectAccessLock : IDisposable
{
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly Mutex _mutex;
    private bool _disposed;

    private ProjectAccessLock(Mutex mutex)
    {
        _mutex = mutex;
    }

    /// <summary>按规范化数据库路径生成单项目锁名。</summary>
    internal static string GetMutexName(string databaseFilePath)
    {
        var fullPath = Path.GetFullPath(databaseFilePath);
        var canonicalPath = OperatingSystem.IsWindows()
            ? fullPath.ToUpperInvariant()
            : fullPath;
        var hashHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath)));

        return OperatingSystem.IsWindows()
            ? $@"Local\SpiritualPivot.Project.{hashHex}"
            : $"SpiritualPivot.Project.{hashHex}";
    }

    public static ProjectAccessLock Acquire(string databaseFilePath) =>
        Acquire(databaseFilePath, DefaultTimeout);

    internal static ProjectAccessLock Acquire(string databaseFilePath, TimeSpan timeout)
    {
        var fullPath = Path.GetFullPath(databaseFilePath);
        var mutexName = GetMutexName(fullPath);
        var mutex = new Mutex(initiallyOwned: false, name: mutexName);
        var acquired = false;

        try
        {
            try
            {
                acquired = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException ex)
            {
                // 接管前进程遗弃的锁并记录警告。
                acquired = true;
                Trace.TraceWarning(
                    $"[SpiritualPivot] 检测到持有项目锁的先前进程异常退出，已接管锁并将执行完整性校验：{fullPath}。详情：{ex.Message}");
            }

            if (!acquired)
            {
                throw new TimeoutException(
                    $"获取项目访问锁超时（>{timeout.TotalSeconds:0.#} 秒），项目正被其他操作或进程占用：{fullPath}。");
            }

            return new ProjectAccessLock(mutex);
        }
        finally
        {
            if (!acquired)
            {
                mutex.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
