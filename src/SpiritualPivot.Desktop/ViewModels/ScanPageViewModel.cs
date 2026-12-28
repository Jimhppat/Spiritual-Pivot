using System.ComponentModel;
using System.Data.Common;
using SpiritualPivot.Application.Scanning;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class ScanPageViewModel : INotifyPropertyChanged, IDisposable
{
    private TopologyProject? _project;
    private Guid? _scopeNodeId;
    private SqliteScanSessionStore? _store;
    private ScanSessionService? _service;
    private int _version;

    public bool HasProject => _project is not null;
    public bool HasSession => _service is not null;

    /// <summary>打开会话后录入或清空过条码。</summary>
    internal bool HasChanges { get; private set; }
    public bool CanScan => _service is { Session.IsComplete: false } && !IsBusy;
    public string? SessionsDirectory =>
        _project is null ? null : SqliteScanSessionStore.GetSessionsDirectory(_project.DatabaseFilePath, IsSimulated);

    /// <summary>仿真与实机的会话分目录存放，切换时关闭当前会话。</summary>
    internal bool IsSimulated
    {
        get;
        set
        {
            if (field == value) return;
            Close();
            field = value;
            Notify(nameof(SessionsDirectory));
        }
    }

    public IReadOnlyList<ScanNodeItemViewModel> Nodes { get; private set; } = [];

    public string ScopeText => _project is null ? string.Empty :
        _scopeNodeId is Guid id && id != _project.Root.Id && _project.TryGetNode(id, out var node)
            ? $"新建会话范围：{node.Name} 及其下级" : "新建会话范围：整个项目";

    public string SessionTitle => _service?.Session is { } session
        ? session.ControlGroupName ?? $"会话 {session.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
        : "尚未开始扫描会话";

    public string Progress => _service?.Session is { } session
        ? $"已扫 {session.ScannedTotal} / {session.ExpectedTotal}" : string.Empty;

    public string CursorText
    {
        get
        {
            if (_service?.Session is not { } session) return string.Empty;
            if (session.Cursor is not { } cursor) return "全部条码已扫描完成";
            var node = session.GetNode(cursor.NodeId);
            return $"待扫　{node.Path}　第 {cursor.SlotIndex} / {node.ExpectedCount} 个";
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
            // 聚焦节点优先扫码，取消聚焦恢复 DFS。
            _service?.Session.Focus(value?.NodeId);
            Notify(nameof(SelectedNode));
            RefreshCursor();
        }
    }

    /// <summary>挂载项目与扫码范围，切项目时关闭旧会话。</summary>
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
        var simulated = IsSimulated;
        if (await RunAsync(() =>
        {
            var session = ScanSession.Create(project.SnapshotTree(), scope);
            return (SqliteScanSessionStore.Create(project.DatabaseFilePath, session, simulated), session);
        })) Message = "已新建扫描会话";
    }

    public async Task OpenSessionAsync(string sessionFilePath)
    {
        if (_project is not { } project || IsBusy) return;
        var simulated = IsSimulated;
        if (await RunAsync(() =>
        {
            // 打开另一种方式的会话会把仿真条码写进实机记录，或者相反。
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(sessionFilePath)),
                    SqliteScanSessionStore.GetSessionsDirectory(project.DatabaseFilePath, !simulated), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(simulated ? "这是实机的扫描会话，不能在仿真中打开。" : "这是仿真的扫描会话，不能在实机中打开。");

            var (store, session) = SqliteScanSessionStore.Open(sessionFilePath);
            if (session.ProjectId != project.Root.Id)
            {
                store.Dispose();
                throw new InvalidDataException("该扫描会话不属于当前项目。");
            }

            return (store, session);
        })) Message = "已打开扫描会话";
    }

    /// <summary>打开或续扫指定控制组的扫码会话。</summary>
    public async Task OpenControlGroupAsync(Guid controlGroupId)
    {
        if (_project is not { } project || IsBusy) return;
        var simulated = IsSimulated;
        var resumed = false;
        if (await RunAsync(() =>
        {
            var tree = project.SnapshotTree();
            var groups = new LogicalTree(tree, NodeGroupKind.Control, project.GetControlGroups());
            var session = ScanSession.CreateForControlGroup(tree, groups.Resolve(controlGroupId));
            if (TryResume(project.DatabaseFilePath, session, simulated) is { } existing)
            {
                resumed = true;
                return existing;
            }

            return (SqliteScanSessionStore.Create(project.DatabaseFilePath, session, simulated), session);
        })) Message = resumed ? "已继续上次未扫完的会话" : "已新建扫描会话";
    }

    /// <summary>提交一次扫码输入并清空输入框。</summary>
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
            // 输入校验记警告，落盘等异常记错误。
            var log = AppLog.For("扫码");
            if (ex is InvalidOperationException or ArgumentException) log.Warning("未记录：{Reason}", ex.Message);
            else log.Error(ex, "未记录：{Reason}", ex.Message);
            Message = $"未记录　{ex.Message}";
        }
    }

    public void ClearSelectedNode()
    {
        if (_service is null || SelectedNode is not { } item || IsBusy) return;
        _service.ClearNode(item.NodeId);
        Message = $"已清空　{item.Path}";
        Refresh(item.NodeId);
    }

    /// <summary>在界面线程复制当前会话的产品条码。</summary>
    internal MonitorScanSource CaptureMonitorSource() => MonitorScanLookup.Capture(
        _project ?? throw new InvalidOperationException("当前没有打开项目。"), IsSimulated, _store?.FilePath, _service?.Session);

    public void Dispose() => Close();

    public void Close()
    {
        _version++;
        ClearSession();
    }

    private void ClearSession()
    {
        _store?.Dispose();
        _store = null;
        _service = null;
        Nodes = [];
        SelectedNode = null;
        Message = string.Empty;
        NotifySession();
    }

    private async Task<bool> RunAsync(Func<(SqliteScanSessionStore Store, ScanSession Session)> open)
    {
        var version = ++_version;
        IsBusy = true;
        try
        {
            var (store, session) = await Task.Run(open);
            if (version != _version) { store.Dispose(); return false; }
            ClearSession();
            _store = store;
            _service = new ScanSessionService(session, store, AppBlackBox.Recorder);
            HasChanges = false;
            Nodes = session.Nodes.Select(static node => new ScanNodeItemViewModel(node)).ToArray();
            NotifySession();
            RefreshCursor();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // 仅当最近会话未完成且顺序一致时续扫。
    private static (SqliteScanSessionStore Store, ScanSession Session)? TryResume(
        string projectDatabaseFilePath, ScanSession current, bool simulated)
    {
        if (current.ControlGroupId is not Guid groupId ||
            SqliteScanSessionStore.FindLatestSessionFile(projectDatabaseFilePath, groupId, simulated) is not { } path)
            return null;

        try
        {
            var (store, session) = SqliteScanSessionStore.Open(path);
            if (session.ProjectId == current.ProjectId && !session.IsComplete && session.HasSameScanOrder(current))
                return (store, session);
            store.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or DbException)
        {
            // 旧会话无法打开时直接新建，不影响本次扫码。
            AppLog.For("扫码").Warning(ex, "无法继续上次会话，将新建会话：{Path}", path);
        }

        return null;
    }

    private void Refresh(Guid nodeId)
    {
        HasChanges = true;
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
