using System.Diagnostics;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Functions;

/// <summary>一个开关点位的共同能力，怎么保持由子类决定。</summary>
public abstract class PointSwitch : IAsyncDisposable
{
    private readonly IPointAccess _access;
    private readonly DeviceDefinition _device;
    private readonly PlcPoint _point;
    private readonly PlcPoint[] _singlePoint;
    private readonly TimeSpan _interval;
    private readonly Lock _gate = new();
    private PointPreset? _current;
    private bool _isSetting;
    private bool _isWriting;
    private bool _isDisposed;
    private int _writes;

    /// <param name="interval">读取间隔，默认 1 秒。</param>
    /// <exception cref="ArgumentException">点位不能下发，或没有选项。</exception>
    protected PointSwitch(IPointAccess access, DeviceDefinition device, PlcPoint point, TimeSpan? interval = null)
    {
        if (!PointControl.Supports(point)) throw new ArgumentException($"点位 {point.Address} 不能下发。", nameof(point));
        Options = PointControl.OptionsOf(point);
        if (Options.Count == 0) throw new ArgumentException($"点位 {point.Address} 没有配置点表，不能当开关用。", nameof(point));
        (_access, _device, _point) = (access, device, point);
        _singlePoint = [point];
        var actual = interval ?? TimeSpan.FromSeconds(1);
        if (actual <= TimeSpan.Zero) throw new ArgumentException("读取间隔应大于 0。", nameof(interval));
        _interval = actual;
    }

    /// <summary>可以选的内容，来自点位表。</summary>
    public IReadOnlyList<PointPreset> Options { get; }

    /// <summary>PLC 中的当前选项，不能确定时为空。</summary>
    public PointPreset? Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>当前选项变了，可能不在界面线程。</summary>
    public event Action? Changed;

    /// <summary>切换到一个选项，写入后读回核对。</summary>
    /// <exception cref="InvalidOperationException">没有下发，如上一次还没完成。</exception>
    public async Task<PointWriteResult> SetAsync(PointPreset option)
    {
        lock (_gate)
        {
            if (_isSetting) throw new InvalidOperationException("上一次操作还没有完成，没有下发。");
            _isSetting = true;
        }

        try
        {
            var result = await ApplyAsync(option).ConfigureAwait(false);
            if (result.IsConfirmed) Trace.TraceInformation("[SpiritualPivot] {0}已切换到“{1}”。", Title, option.Name);
            else Trace.TraceWarning("[SpiritualPivot] {0}切换到“{1}”失败：{2}", Title, option.Name, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("[SpiritualPivot] {0}切换到“{1}”失败：{2}", Title, option.Name, ex.Message);
            throw;
        }
        finally
        {
            lock (_gate) _isSetting = false;
        }
    }

    /// <summary>定时读取直到取消，断线后自动恢复。</summary>
    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        string? last = null;
        try
        {
            while (true)
            {
                var (_, error) = await ReadAsync(cancellationToken).ConfigureAwait(false);
                if (error is null && last is not null) Trace.TraceInformation("[SpiritualPivot] {0}已恢复读取。", Title);
                else if (error != last) Trace.TraceWarning("[SpiritualPivot] {0}读取失败：{1}", Title, error);
                last = error;
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            Show(null);
        }
    }

    /// <summary>不再下发，不改变 PLC 中的值。</summary>
    public virtual ValueTask DisposeAsync()
    {
        lock (_gate) _isDisposed = true;
        return ValueTask.CompletedTask;
    }

    protected bool IsDisposed
    {
        get { lock (_gate) return _isDisposed; }
    }

    protected string Title => $"模块“{_device.Name}”的点位 {_point.Address}“{_point.Name}”";

    /// <summary>执行一次切换，不会同时调用两次。</summary>
    protected abstract Task<PointWriteResult> ApplyAsync(PointPreset option);

    /// <summary>写一次并更新当前选项，不能同时写两次。</summary>
    protected async Task<PointWriteResult> WriteAsync(PointPreset option)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _isWriting = true;
            _writes++;
        }

        try
        {
            var result = await _access.WriteAsync(_device, _point, option).ConfigureAwait(false);
            Show(result.IsConfirmed ? option : null);
            return result;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            // 不确定有没有执行；没有下发时状态不变。
            Show(null);
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _isWriting = false;
                _writes++;
            }
        }
    }

    /// <summary>读一次并更新当前选项。</summary>
    /// <returns>读到的选项，没有读到时附出错原因。</returns>
    protected async Task<(PointPreset? Value, string? Error)> ReadAsync(CancellationToken cancellationToken)
    {
        int writes;
        lock (_gate) writes = _writes;
        string? text = null, error;
        try
        {
            error = await _access.ReadAsync(_device, _singlePoint, samples =>
            {
                if (samples.Count > 0) text = samples[0].Text;
                return true;
            }, cancellationToken).ConfigureAwait(false);
            if (text is null) error ??= "驱动不支持这个点位。";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            error = ex.Message;
        }

        var value = Options.FirstOrDefault(option => option.Name == text);
        Show(value, writes);
        return (value, error);
    }

    /// <summary>更新当前选项，有变化时通知。</summary>
    /// <param name="writes">读取开始时的写入计数，写入时不填。</param>
    protected void Show(PointPreset? value, int? writes = null)
    {
        lock (_gate)
        {
            // 读取途中写过，读到的可能是旧值。
            if (writes is not null && (_isWriting || writes != _writes) || value == _current) return;
            _current = value;
        }

        if (Changed is not { } handlers) return;
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try { handler(); }
            catch (Exception ex) { Trace.TraceError("[SpiritualPivot] 开关状态订阅回调失败：{0}", ex); }
        }
    }
}
