using System.ComponentModel;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class ScanPageViewModel : INotifyPropertyChanged
{
    private TopologyProject? _project;
    private Guid? _scopeNodeId;
    private SqliteScanSessionStore? _store;
    private ScanSessionService? _service;

    public bool HasProject => _project is not null;
    public bool HasSession => _service is not null;
    public bool CanScan => _service is { Session.IsComplete: false } && !IsBusy;
    public string? SessionsDirectory =>
        _project is null ? null : SqliteScanSessionStore.GetSessionsDirectory(_project.DatabaseFilePath);

    public IReadOnlyList<ScanNodeItemViewModel> Nodes { get; private set; } = [];

    public string ScopeText => _project is null ? string.Empty :
        _scopeNodeId is Guid id && id != _project.Root.Id && _project.TryGetNode(id, out var node)
            ? $"新建会话范围：{node.Name} 及其下级" : "新建会话范围：整个项目";

    public string SessionTitle => _service?.Session is { } session
        ? $"会话 {session.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "尚未开始扫描会话";

    public string Progress => _service?.Session is { } session
        ? $"已扫 {session.ScannedTotal} / {session.ExpectedTotal}" : string.Empty;

    public string CursorText
    {
        get
        {
            if (_service?.Session is not { } session) return string.Empty;
            if (session.Cursor is not { } cursor) return "全部条码已扫描完成";
            var node = session.GetNode(cursor.NodeId);
            return $"{node.Path}　第 {cursor.SlotIndex} / {node.ExpectedCount} 个";
        }
    }

    public string? InputText
    {
        get;
        set
        {
            field = value;
            Notify(nameof(InputText));
        }
    }

    public string Message
    {
        get;
        private set
        {
            field = value;
            Notify(nameof(Message));
        }
    } = string.Empty;

    public bool IsBusy
    {
        get;
        private set
        {
            field = value;
            Notify(nameof(IsBusy), nameof(CanScan));
        }
    }

    public ScanNodeItemViewModel? SelectedNode
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            // 选中节点后扫描优先写入该节点；取消选中恢复按 DFS 顺序推进。
            _service?.Session.Focus(value?.NodeId);
            Notify(nameof(SelectedNode));
            RefreshCursor();
        }
    }

    /// <summary>
    /// 切换到扫描页时同步当前项目与新建会话的范围；项目变化时关闭原会话文件。
    /// </summary>
    public void Attach(TopologyProject? project, Guid? scopeNodeId)
    {
        if (!ReferenceEquals(project, _project))
        {
            Close();
            _project = project;
        }

        _scopeNodeId = scopeNodeId;
        Notify(nameof(HasProject), nameof(ScopeText), nameof(SessionsDirectory));
    }

    public async Task NewSessionAsync()
    {
        if (_project is not { } project || IsBusy) return;
        var scope = _scopeNodeId is Guid id && project.TryGetNode(id, out _) ? id : project.Root.Id;
        await RunAsync(() =>
        {
            var session = ScanSession.Create(project.SnapshotTree(), scope);
            return (SqliteScanSessionStore.Create(project.DatabaseFilePath, session), session);
        });
        Message = "已新建扫描会话，请开始扫码";
    }

    public async Task OpenSessionAsync(string sessionFilePath)
    {
        if (_project is not { } project || IsBusy) return;
        await RunAsync(() =>
        {
            var (store, session) = SqliteScanSessionStore.Open(sessionFilePath);
            if (session.ProjectId != project.Root.Id)
            {
                store.Dispose();
                throw new InvalidDataException("该扫描会话不属于当前项目。");
            }

            return (store, session);
        });
        Message = "已打开扫描会话，从第一个未扫槽位继续";
    }

    /// <summary>
    /// 提交一次扫码输入（扫码枪以回车结束）。成功或失败都清空输入框，以便直接扫下一枪；失败原因显示在消息行，会话保持不变。
    /// </summary>
    public void Submit()
    {
        if (_service is null || IsBusy) return;
        var raw = InputText;
        InputText = string.Empty;
        try
        {
            var slot = _service.Scan(raw);
            var node = _service.Session.GetNode(slot.NodeId);
            Message = $"已记录　{node.Path}　第 {slot.SlotIndex} 个　{node.GetBarcode(slot.SlotIndex)}";
            Refresh(slot.NodeId);
        }
        catch (Exception ex)
        {
            Message = $"未记录　{ex.Message}";
        }
    }

    public void ClearSelectedNode()
    {
        if (_service is null || SelectedNode is not { } item || IsBusy) return;
        _service.ClearNode(item.NodeId);
        Message = $"已清空　{item.Path}，请重新扫描该节点";
        Refresh(item.NodeId);
    }

    public void Close()
    {
        _store?.Dispose();
        _store = null;
        _service = null;
        Nodes = [];
        SelectedNode = null;
        Message = string.Empty;
        NotifySession();
    }

    private async Task RunAsync(Func<(SqliteScanSessionStore Store, ScanSession Session)> open)
    {
        IsBusy = true;
        try
        {
            var (store, session) = await Task.Run(open);
            Close();
            _store = store;
            _service = new ScanSessionService(session, store);
            Nodes = session.Nodes.Select(static node => new ScanNodeItemViewModel(node)).ToArray();
            NotifySession();
            RefreshCursor();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Refresh(Guid nodeId)
    {
        Nodes.First(item => item.NodeId == nodeId).Refresh();
        Notify(nameof(Progress), nameof(CanScan));
        RefreshCursor();
    }

    private void RefreshCursor()
    {
        var cursorNodeId = _service?.Session.Cursor?.NodeId;
        foreach (var item in Nodes) item.IsCurrent = item.NodeId == cursorNodeId;
        Notify(nameof(CursorText));
    }

    private void NotifySession() =>
        Notify(nameof(HasSession), nameof(CanScan), nameof(Nodes), nameof(SessionTitle), nameof(Progress), nameof(CursorText));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}

public sealed class ScanNodeItemViewModel(NodeScanContext node) : INotifyPropertyChanged
{
    public Guid NodeId => node.NodeId;
    public string Path => node.Path;
    public string TypeName => TopologyNodeViewModel.Label(node.Type);
    public string ProgressText => $"{node.ScannedCount} / {node.ExpectedCount}";

    public string StatusText => node.Status switch
    {
        NodeScanStatus.Complete => "已完成",
        NodeScanStatus.Partial => "进行中",
        _ => "未扫描"
    };

    public IReadOnlyList<string> Slots =>
        node.Barcodes.Select(static (value, index) => $"{index + 1:D2}　{value ?? "—"}").ToArray();

    public bool IsCurrent
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsCurrent)));
        }
    }

    internal void Refresh()
    {
        foreach (var name in (string[])[nameof(ProgressText), nameof(StatusText), nameof(Slots)])
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
