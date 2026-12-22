using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop.Controls;

public partial class ProjectErrorToast : UserControl
{
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(200);
    // 3 秒包含两段淡变，计时从淡入开始，在最后 200 毫秒启动淡出。
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) - FadeDuration };

    public ProjectErrorToast()
    {
        InitializeComponent();
        Capsule.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = FadeDuration }];
        _timer.Tick += (_, _) => Dismiss();
        DetachedFromVisualTree += (_, _) => Dismiss();
    }

    internal void Show(string title, Exception error)
    {
        AppLog.Failure("界面", title, error);
        ShowLogged(title, error.Message);
    }

    internal void Show(string title, string message)
    {
        AppLog.For("界面").Error("{Title}：{Reason}", title, message);
        ShowLogged(title, message);
    }

    /// <summary>仅在故障已交由专用日志记录器处理时使用。</summary>
    internal void ShowLogged(string title, string message)
    {
        _timer.Stop();
        Heading.Text = title;
        Reason.Text = message;
        Capsule.Opacity = 1;
        _timer.Start();
    }

    internal void Dismiss()
    {
        _timer.Stop();
        Capsule.Opacity = 0;
    }
}
