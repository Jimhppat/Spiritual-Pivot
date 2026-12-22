using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class BusDialog : Window
{
    private readonly Action<BusDefinition> _apply = null!;
    private readonly Guid _id;

    public BusDialog() => InitializeComponent();

    internal BusDialog(BusRow? row, Action<BusDefinition> apply) : this()
    {
        _apply = apply;
        _id = row?.Bus.Id ?? Guid.CreateVersion7();
        if (row is not null) Title = "编辑总线";
        BusName.Text = row?.Name;
        Parameters.IsEnabled = row?.Active != true;
        if (row?.Bus.Endpoint is SerialEndpoint serial)
        {
            PortName.Text = serial.PortName;
            Baud.Text = serial.BaudRate.ToString();
            Bits.SelectedIndex = serial.DataBits - 5;
            Stops.SelectedIndex = serial.StopBits - 1;
            Parity.SelectedIndex = (int)serial.Parity;
            Flow.SelectedIndex = (int)serial.FlowControl;
        }
        if (row?.Bus.Endpoint is TcpClientEndpoint tcp)
        {
            Kind.SelectedIndex = 1;
            Address.Text = tcp.Address;
            Port.Text = tcp.Port.ToString();
        }
        var timeouts = row?.Bus.Timeouts ?? new BusTimeouts();
        OpenMs.Text = timeouts.OpenMs.ToString();
        ReadMs.Text = timeouts.ReadMs.ToString();
        WriteMs.Text = timeouts.WriteMs.ToString();
        Kind.SelectionChanged += (_, _) => ShowFields();
        ShowFields();
        Opened += (_, _) => BusName.Focus();
    }

    private void ShowFields()
    {
        SerialFields.IsVisible = Kind.SelectedIndex == 0;
        TcpFields.IsVisible = !SerialFields.IsVisible;
        Error.IsVisible = false;
    }

    private static int Number(TextBox box, string label) => int.TryParse(box.Text, out var value) && value > 0
        ? value : throw new ArgumentException($"{label}必须为正整数。");

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            BusEndpoint endpoint = Kind.SelectedIndex == 0
                ? new SerialEndpoint(PortName.Text ?? "", Number(Baud, "波特率"), Bits.SelectedIndex + 5,
                    (SerialParity)Parity.SelectedIndex, Stops.SelectedIndex + 1, (SerialFlowControl)Flow.SelectedIndex)
                : new TcpClientEndpoint(Address.Text ?? "", Number(Port, "远端端口"));
            var timeouts = new BusTimeouts(Number(OpenMs, "连接超时"), Number(ReadMs, "读取超时"), Number(WriteMs, "写入超时"));
            _apply(new BusDefinition(_id, BusName.Text ?? "", endpoint, timeouts));
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
            Error.BringIntoView();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
