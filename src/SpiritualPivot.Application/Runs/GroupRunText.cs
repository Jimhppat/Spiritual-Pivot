using SpiritualPivot.Kernel.Runs;

namespace SpiritualPivot.Application.Runs;

/// <summary>控制组与产品运行状态的显示文字。</summary>
public static class GroupRunText
{
    public static string Of(GroupRunState state) => state switch
    {
        GroupRunState.Initializing => "初始化",
        GroupRunState.WaitingSelfTest => "等待自检",
        GroupRunState.SelfTesting => "自检中",
        GroupRunState.WaitingAging => "等待老化",
        GroupRunState.Aging => "老化中",
        GroupRunState.Paused => "已暂停",
        GroupRunState.Completed => "已完成",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "未知的控制组运行状态。")
    };

    public static string Of(RunProductState state) => state switch
    {
        RunProductState.Initializing => "初始化",
        RunProductState.Waiting => "等待自检",
        RunProductState.NotScanned => "未扫码",
        RunProductState.NoChannel => "无通道",
        RunProductState.SelfTesting => "自检中",
        RunProductState.SelfTestPassed => "自检合格",
        RunProductState.SelfTestFailed => "自检不良",
        RunProductState.Aging => "老化中",
        RunProductState.Paused => "已暂停",
        RunProductState.Pass => "合格",
        RunProductState.Fail => "不良",
        RunProductState.Unjudged => "未判定",
        RunProductState.Aborted => "中止",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "未知的产品运行状态。")
    };
}
