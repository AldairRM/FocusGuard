using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using FocusGuard.Desktop.ViewModels;
using Hardcodet.Wpf.TaskbarNotification;

namespace FocusGuard.Desktop.Services;

/// <summary>Ícone na área de notificação com menu: abrir, estado, iniciar/encerrar sessão e sair.</summary>
public sealed class TrayIconService : IDisposable
{
    private static readonly BitmapImage IdleIcon = LoadIcon("focusguard.ico");
    private static readonly BitmapImage ActiveIcon = LoadIcon("focusguard-active.ico");

    private readonly MainViewModel _viewModel;
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _statusItem;
    private readonly MenuItem _startItem;

    public TrayIconService(MainViewModel viewModel)
    {
        _viewModel = viewModel;

        var openItem = new MenuItem { Header = "_Abrir painel", FontWeight = System.Windows.FontWeights.SemiBold };
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        _statusItem = new MenuItem { IsEnabled = false };
        _startItem = new MenuItem { Command = viewModel.StartSessionCommand };
        var endItem = new MenuItem { Header = "_Encerrar sessão", Command = viewModel.EndSessionCommand };

        var exitItem = new MenuItem { Header = "_Sair do FocusGuard" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new ContextMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(_startItem);
        menu.Items.Add(endItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        menu.Opened += (_, _) => RefreshMenu();

        _icon = new TaskbarIcon
        {
            IconSource = IdleIcon,
            ContextMenu = menu,
            MenuActivation = PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
        };
        _icon.TrayLeftMouseUp += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.NotificationRequested += OnNotificationRequested;
        Refresh();
    }

    public event EventHandler? OpenRequested;

    public event EventHandler? ExitRequested;

    public void ShowInfo(string title, string message) => _icon.ShowBalloonTip(title, message, BalloonIcon.Info);

    private void OnNotificationRequested(object? sender, NotificationEventArgs e) =>
        _icon.ShowBalloonTip(e.Title, e.Message, e.IsWarning ? BalloonIcon.Warning : BalloonIcon.Info);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.TrayStatusText) or nameof(MainViewModel.IsSessionActive))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var icon = _viewModel.IsSessionActive ? ActiveIcon : IdleIcon;
        if (!ReferenceEquals(_icon.IconSource, icon))
        {
            _icon.IconSource = icon;
        }

        _icon.ToolTipText = $"FocusGuard — {_viewModel.TrayStatusText}";
    }

    private void RefreshMenu()
    {
        _statusItem.Header = $"Estado: {_viewModel.TrayStatusText}";
        _startItem.Header = _viewModel.StartSessionLabel;
    }

    private static BitmapImage LoadIcon(string name)
    {
        var image = new BitmapImage(new Uri($"pack://application:,,,/Assets/{name}", UriKind.Absolute));
        image.Freeze();
        return image;
    }

    public void Dispose()
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.NotificationRequested -= OnNotificationRequested;
        _icon.Dispose();
    }
}
