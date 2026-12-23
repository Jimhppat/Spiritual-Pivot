using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>黑匣子列表中的一条记录。</summary>
public sealed class BlackBoxRow(BlackBoxEvent source)
{
    public BlackBoxEvent Event => source;
    public string Time { get; } = source.UtcAt.ToLocalTime().ToString("MM-dd HH:mm:ss.fff");
    public string Mode => source.IsSimulated ? "仿真" : "实机";
    public bool IsSimulated => source.IsSimulated;
    public string Target => source.TargetName ?? "—";
    public string Summary => source.Summary;
    public bool IsWarning => source.Severity == BlackBoxSeverity.Warning;
    public bool IsFault => source.Severity == BlackBoxSeverity.Fault;
    public bool IsCritical => source.Severity == BlackBoxSeverity.Critical;

    public string Severity => source.Severity switch
    {
        BlackBoxSeverity.Warning => "警告",
        BlackBoxSeverity.Fault => "故障",
        BlackBoxSeverity.Critical => "严重",
        _ => "信息"
    };

    public string Category => source.Category switch
    {
        BlackBoxCategory.Project => "项目",
        BlackBoxCategory.Operation => "操作",
        BlackBoxCategory.Scan => "扫码",
        BlackBoxCategory.Control => "控制",
        BlackBoxCategory.Bus => "总线",
        _ => "系统"
    };

    /// <summary>详情面板与复制使用的完整内容。</summary>
    public string Detail
    {
        get
        {
            var lines = new List<string>
            {
                source.Summary,
                "",
                $"时间  {source.UtcAt.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}",
                $"类型  {Mode} · {Severity} · {Category} · {source.Action}"
            };
            if (source.TargetName is not null || source.TargetId is not null) lines.Add($"对象  {source.TargetName} {source.TargetId}".TrimEnd());
            if (source.ProjectId is { } project) lines.Add($"项目  {project}");
            lines.Add($"运行  {source.RunId} 第 {source.Sequence} 条");
            if (source.DetailJson is { } detail) lines.AddRange(["", detail]);
            return string.Join(Environment.NewLine, lines);
        }
    }
}
