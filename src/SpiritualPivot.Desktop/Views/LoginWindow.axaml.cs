using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class LoginWindow : Window
{
    public LoginWindow() => InitializeComponent();

    internal LoginWindow(AuthSession session, bool isSwitchMode = false) : this()
    {
        if (isSwitchMode)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
        }

        DataContext = new LoginViewModel(session, isSwitchMode);
        Opened += OnOpened;
    }

    private LoginViewModel ViewModel => (LoginViewModel)DataContext!;

    private void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        if (string.IsNullOrWhiteSpace(ViewModel.Username))
        {
            UsernameBox.Focus();
            return;
        }

        PasswordBox.Focus();
    }

    private void OnPickAccountClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.Accounts.Count == 0) return;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var account in ViewModel.Accounts)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = account.DisplayLabel, FontWeight = FontWeight.Bold }
            };
            item.Click += (_, _) =>
            {
                ViewModel.SelectAccount(account);
                PasswordBox.Focus();
            };
            menu.Items.Add(item);
        }

        menu.ShowAt(UsernameRow);
    }

    private void OnLoginClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.TryLogin(out _))
            Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
