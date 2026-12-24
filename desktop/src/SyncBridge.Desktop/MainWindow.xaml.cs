using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private System.Windows.Point _pressPoint;
    private DateTime _pressTime;
    private bool _longPressTriggered;
    private readonly DispatcherTimer _longPressTimer;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        _longPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        _longPressTimer.Tick += async (_, _) =>
        {
            _longPressTimer.Stop();
            if (_longPressTriggered || _vm.SelectedDevice is not { IsOnline: true } dev)
                return;

            _longPressTriggered = true;
            if (TryNormalizePoint(_pressPoint, out var nx, out var ny))
            {
                await dev.Session.LongPressAsync(nx, ny, 600);
            }
        };
    }

    private bool TryNormalizePoint(System.Windows.Point pt, out double nx, out double ny)
    {
        nx = 0;
        ny = 0;
        if (ScreenImage.ActualWidth <= 0 || ScreenImage.ActualHeight <= 0)
            return false;

        nx = Math.Clamp(pt.X / ScreenImage.ActualWidth, 0.0, 1.0);
        ny = Math.Clamp(pt.Y / ScreenImage.ActualHeight, 0.0, 1.0);
        return true;
    }

    private void ScreenImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ScreenHostBorder.Focus();
        _pressPoint = e.GetPosition(ScreenImage);
        _pressTime = DateTime.UtcNow;
        _longPressTriggered = false;
        _longPressTimer.Stop();
        _longPressTimer.Start();
        ScreenImage.CaptureMouse();
    }

    private void ScreenImage_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_longPressTimer.IsEnabled)
            return;

        var cur = e.GetPosition(ScreenImage);
        if ((cur - _pressPoint).Length > 6)
        {
            _longPressTimer.Stop();
        }
    }

    private async void ScreenImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _longPressTimer.Stop();
        if (ScreenImage.IsMouseCaptured)
            ScreenImage.ReleaseMouseCapture();

        if (_longPressTriggered || _vm.SelectedDevice is not { IsOnline: true } dev)
            return;

        var releasePoint = e.GetPosition(ScreenImage);
        if (!TryNormalizePoint(_pressPoint, out var x1, out var y1) ||
            !TryNormalizePoint(releasePoint, out var x2, out var y2))
            return;

        if ((releasePoint - _pressPoint).Length > 8)
        {
            var ms = Math.Clamp((int)(DateTime.UtcNow - _pressTime).TotalMilliseconds, 80, 1500);
            await dev.Session.SwipeAsync(x1, y1, x2, y2, ms);
        }
        else
        {
            await dev.Session.TapAsync(x2, y2);
        }
    }

    private async void ScreenImage_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedDevice is { IsOnline: true } dev)
            await dev.Session.KeyAsync("back");
    }

    private async void ScreenImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm.SelectedDevice is not { IsOnline: true } dev)
            return;

        var pt = e.GetPosition(ScreenImage);
        if (TryNormalizePoint(pt, out var nx, out var ny))
        {
            var dy = e.Delta < 0 ? 1 : -1;
            await dev.Session.ScrollAsync(nx, ny, dy);
        }
    }

    private void ScreenHost_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (_vm.SelectedDevice is { IsOnline: true } dev && !string.IsNullOrEmpty(e.Text))
        {
            // Ignore control chars like \r or \b handled by PreviewKeyDown
            if (!char.IsControl(e.Text[0]))
            {
                dev.QueueTextInput(e.Text);
            }
        }
    }

    private async void ScreenHost_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_vm.SelectedDevice is not { IsOnline: true } dev)
            return;

        switch (e.Key)
        {
            case Key.Back:
                e.Handled = true;
                await dev.Session.BackspaceAsync();
                break;
            case Key.Enter:
                e.Handled = true;
                await dev.Session.EnterAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                await dev.Session.KeyAsync("back");
                break;
        }
    }

    private void FilesTab_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void FilesTab_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (_vm.SelectedDevice is not { IsOnline: true } dev)
            return;

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            await dev.UploadFilesAsync(files);
        }
    }
}
