namespace SpiritualPivot.Kernel.BlackBox;

/// <summary>纯内存定长黑匣子环形事件窗。</summary>
public sealed class BlackBoxRing
{
    public const int DefaultCapacity = 2000;

    private readonly BlackBoxEvent[] _buffer;
    private int _head;
    private int _count;
    private long _latestSequence;

    public BlackBoxRing(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity), "环形缓冲容量必须大于 0。");
        _buffer = new BlackBoxEvent[capacity];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;
    public long LatestSequence => _latestSequence;

    /// <summary>按严格递增序号追加事件，满时覆盖最早项。</summary>
    public void Add(BlackBoxEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Sequence <= _latestSequence)
            throw new InvalidOperationException($"黑匣子事件序号必须严格递增：{item.Sequence} <= {_latestSequence}。");

        if (_count < _buffer.Length)
        {
            _buffer[(_head + _count) % _buffer.Length] = item;
            _count++;
        }
        else
        {
            _buffer[_head] = item;
            _head = (_head + 1) % _buffer.Length;
        }

        _latestSequence = item.Sequence;
    }

    /// <summary>按时间先后返回当前保留的全部事件。</summary>
    public IReadOnlyList<BlackBoxEvent> Snapshot() => CopyRange(0, _count);

    /// <summary>截取最近 count 条事件作为现场快照。</summary>
    public IReadOnlyList<BlackBoxEvent> CaptureTail(int count)
    {
        if (count <= 0 || _count == 0) return [];
        var take = Math.Min(count, _count);
        return CopyRange(_count - take, take);
    }

    /// <summary>截取指定序号前后的事件窗口用于事故回放。</summary>
    public IReadOnlyList<BlackBoxEvent> CaptureWindow(long centerSequence, int before, int after)
    {
        if (before < 0) throw new ArgumentOutOfRangeException(nameof(before));
        if (after < 0) throw new ArgumentOutOfRangeException(nameof(after));
        if (_count == 0) return [];

        var center = FindIndexBySequence(centerSequence);
        if (center < 0) return [];

        var start = (int)Math.Max(0L, (long)center - before);
        var end = (int)Math.Min(_count - 1L, (long)center + after);
        return CopyRange(start, end - start + 1);
    }

    /// <summary>筛选当前窗口内作用于指定对象的事件。</summary>
    public IReadOnlyList<BlackBoxEvent> GetByTarget(Guid targetId)
    {
        if (_count == 0) return [];
        var matched = new List<BlackBoxEvent>();
        for (var i = 0; i < _count; i++)
        {
            var item = At(i);
            if (item.TargetId == targetId) matched.Add(item);
        }

        return Array.AsReadOnly(matched.ToArray());
    }

    private BlackBoxEvent At(int offset) => _buffer[(_head + offset) % _buffer.Length];

    private IReadOnlyList<BlackBoxEvent> CopyRange(int start, int length)
    {
        if (length <= 0) return [];
        var result = new BlackBoxEvent[length];
        for (var i = 0; i < length; i++) result[i] = At(start + i);
        return Array.AsReadOnly(result);
    }

    private int FindIndexBySequence(long sequence)
    {
        var lo = 0;
        var hi = _count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            var midSeq = At(mid).Sequence;
            if (midSeq == sequence) return mid;
            if (midSeq < sequence) lo = mid + 1;
            else hi = mid - 1;
        }

        return -1;
    }
}
