using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using DeskBox.Helpers;
using DeskBox.Platform;
using DeskBox.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace DeskBox.Views;

/// <summary>
/// iTop-style capture overlay (ported from the bbkien fork, commit 414c7719):
/// a frozen monitor snapshot is taken before this window appears, so the
/// user sees a still screen while clicking a window or dragging a free
/// region. Desktop/taskbar clicks select the whole monitor. Every
/// System.Drawing usage of the source is replaced by the GDI/WIC pipeline
/// in <see cref="ScreenCaptureService"/>; nothing here touches the disk
/// outside the save picker destination.
/// </summary>
public sealed partial class ScreenshotCaptureWindow : Window
{
    private const double DragActivationThreshold = 4;

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private readonly Win32Helper.RECT _monitorRect;
    private CapturedFrame? _frozenFrame;
    private readonly LocalizationService _localization = App.Current.LocalizationService;

    private IntPtr _selectedWindow;
    private Win32Helper.RECT _selectedRect;
    private Windows.Foundation.Point? _dragStart;
    private bool _isDraggingRegion;
    private bool _isManualRegion;
    private bool _selectionLocked;
    private bool _isCapturing;

    public ScreenshotCaptureWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        if (!Win32Helper.GetCursorPos(out Win32Helper.POINT cursor) ||
            !Win32Helper.TryGetMonitorWorkArea(cursor.X, cursor.Y, out Win32Helper.RECT monitor, out _))
        {
            monitor = new Win32Helper.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        }

        _monitorRect = monitor;
        WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        WindowShellState.TryApplyBorderlessOverlappedPresenter(_appWindow);
        WindowShellState.TryHideFromSwitchers(_appWindow);
        _appWindow.MoveAndResize(new RectInt32(
            monitor.Left,
            monitor.Top,
            Math.Max(1, monitor.Right - monitor.Left),
            Math.Max(1, monitor.Bottom - monitor.Top)));

        ApplyLocalizedText();
    }

    /// <summary>
    /// Captures the frozen monitor snapshot on a background thread (a
    /// full-screen BitBlt + copy is tens of MB on HiDPI screens) and only
    /// then shows the overlay. Showing after the capture is what keeps the
    /// frozen frame free of this window; the constructor leaves the window
    /// hidden for exactly that reason.
    /// </summary>
    internal async Task InitializeAsync()
    {
        Win32Helper.RECT monitor = _monitorRect;
        CapturedFrame? frozenFrame = await Task.Run(() => ScreenCaptureService.TryCaptureScreenRegion(
            monitor.Left,
            monitor.Top,
            Math.Max(1, monitor.Right - monitor.Left),
            Math.Max(1, monitor.Bottom - monitor.Top)));
        if (frozenFrame is not { } frame)
        {
            App.Log("[Screenshot] Frozen monitor snapshot failed; selection is disabled.");
        }
        else
        {
            _frozenFrame = frame;
            _ = LoadFrozenImageAsync(frame);
        }

        Win32Helper.SetWindowPos(
            _hwnd,
            Win32Helper.HWND_TOPMOST,
            monitor.Left,
            monitor.Top,
            monitor.Right - monitor.Left,
            monitor.Bottom - monitor.Top,
            Win32Helper.SWP_SHOWWINDOW);
    }

    private async Task LoadFrozenImageAsync(CapturedFrame frame)
    {
        try
        {
            // Deliberately not disposed: BitmapImage decodes asynchronously
            // and the in-memory stream must outlive this method.
            var stream = new InMemoryRandomAccessStream();
            if (!await ScreenCaptureService.TryEncodePngToStreamAsync(frame, stream.AsStreamForWrite()))
            {
                return;
            }

            stream.Seek(0);
            DispatcherQueue.TryEnqueue(() =>
            {
                var image = new BitmapImage();
                image.SetSource(stream);
                FrozenScreenImage.Source = image;
            });
        }
        catch (Exception ex)
        {
            App.Log($"[Screenshot] Frozen image load failed: {ex.Message}");
        }
    }

    private void ApplyLocalizedText()
    {
        Title = _localization.T("Screenshot.Title");
        SelectionHintText.Text = _localization.T("Screenshot.Instruction");
        CopyButton.Content = _localization.T("Screenshot.Copy");
        SaveButton.Content = _localization.T("Screenshot.Save");
        ResetButton.Content = _localization.T("Screenshot.ReSelect");
        CancelButton.Content = _localization.T("Screenshot.Cancel");
    }

    private void FrozenScreenImage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionLocked)
        {
            return;
        }

        Windows.Foundation.Point point = e.GetCurrentPoint(FrozenScreenImage).Position;
        if (_dragStart is { } start)
        {
            if (!_isDraggingRegion &&
                (Math.Abs(point.X - start.X) >= DragActivationThreshold ||
                 Math.Abs(point.Y - start.Y) >= DragActivationThreshold))
            {
                _isDraggingRegion = true;
                _isManualRegion = true;
                _selectedWindow = IntPtr.Zero;
            }

            if (_isDraggingRegion)
            {
                UpdateManualRegion(start, point);
                return;
            }
        }

        UpdateSelectionFromCursor();
    }

    private void FrozenScreenImage_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionLocked || _frozenFrame is null ||
            !e.GetCurrentPoint(FrozenScreenImage).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragStart = e.GetCurrentPoint(FrozenScreenImage).Position;
        _isDraggingRegion = false;
        _isManualRegion = false;
        FrozenScreenImage.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void FrozenScreenImage_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_selectionLocked || _dragStart is null || _frozenFrame is null)
        {
            return;
        }

        FrozenScreenImage.ReleasePointerCapture(e.Pointer);
        if (_isDraggingRegion)
        {
            LockSelection(_localization.Format(
                "Screenshot.RegionSelected",
                _selectedRect.Right - _selectedRect.Left,
                _selectedRect.Bottom - _selectedRect.Top));
        }
        else
        {
            UpdateSelectionFromCursor();
            LockSelection(_selectedWindow == IntPtr.Zero
                ? _localization.T("Screenshot.FullscreenSelected")
                : _localization.Format(
                    "Screenshot.WindowSelected",
                    GetWindowTitle(_selectedWindow, _localization)));
        }

        _dragStart = null;
        e.Handled = true;
    }

    private void LockSelection(string hint)
    {
        _selectionLocked = true;
        CopyButton.Visibility = Visibility.Visible;
        SaveButton.Visibility = Visibility.Visible;
        ResetButton.Visibility = Visibility.Visible;
        SelectionHintText.Text = hint;
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _selectionLocked = false;
        _dragStart = null;
        _isDraggingRegion = false;
        _isManualRegion = false;
        _selectedWindow = IntPtr.Zero;
        CopyButton.Visibility = Visibility.Collapsed;
        SaveButton.Visibility = Visibility.Collapsed;
        ResetButton.Visibility = Visibility.Collapsed;
        SelectionHintText.Text = _localization.T("Screenshot.Instruction");
        SelectionBorder.Visibility = Visibility.Collapsed;
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e) =>
        _ = ExportSelectionAsync(copyToClipboard: true);

    private void SaveButton_Click(object sender, RoutedEventArgs e) =>
        _ = ExportSelectionAsync(copyToClipboard: false);

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private void EscapeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Close();
    }

    private void CopyAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Ctrl+C is only claimed by the overlay once a selection is locked;
        // the export path is shared with the copy button so clipboard
        // bookkeeping stays identical.
        if (!_selectionLocked || _isCapturing)
        {
            return;
        }

        args.Handled = true;
        _ = ExportSelectionAsync(copyToClipboard: true);
    }

    private void UpdateSelectionFromCursor()
    {
        if (!Win32Helper.GetCursorPos(out Win32Helper.POINT cursor))
        {
            return;
        }

        _selectedWindow = FindWindowAtPoint(cursor, out _selectedRect);
        if (_selectedWindow == IntPtr.Zero)
        {
            SelectionBorder.Visibility = Visibility.Collapsed;
            SelectionHintText.Text = _localization.T("Screenshot.FullscreenHint");
            return;
        }

        SelectionHintText.Text = GetWindowTitle(_selectedWindow, _localization);
        ShowSelectionBorder(_selectedRect);
    }

    private void UpdateManualRegion(Windows.Foundation.Point start, Windows.Foundation.Point end)
    {
        double left = Math.Min(start.X, end.X);
        double top = Math.Min(start.Y, end.Y);
        double right = Math.Max(start.X, end.X);
        double bottom = Math.Max(start.Y, end.Y);
        _selectedRect = new Win32Helper.RECT
        {
            Left = ToCaptureX(left),
            Top = ToCaptureY(top),
            Right = ToCaptureX(right),
            Bottom = ToCaptureY(bottom),
        };
        if (_selectedRect.Right <= _selectedRect.Left)
        {
            _selectedRect.Right = Math.Min(_monitorRect.Right, _selectedRect.Left + 1);
        }
        if (_selectedRect.Bottom <= _selectedRect.Top)
        {
            _selectedRect.Bottom = Math.Min(_monitorRect.Bottom, _selectedRect.Top + 1);
        }

        ShowSelectionBorder(_selectedRect);
        SelectionHintText.Text = _localization.Format(
            "Screenshot.RegionHint",
            _selectedRect.Right - _selectedRect.Left,
            _selectedRect.Bottom - _selectedRect.Top);
    }

    private void ShowSelectionBorder(Win32Helper.RECT rect)
    {
        double left = ToVisualX(Math.Max(rect.Left, _monitorRect.Left));
        double top = ToVisualY(Math.Max(rect.Top, _monitorRect.Top));
        double right = ToVisualX(Math.Min(rect.Right, _monitorRect.Right));
        double bottom = ToVisualY(Math.Min(rect.Bottom, _monitorRect.Bottom));
        SelectionBorder.Width = Math.Max(1, right - left);
        SelectionBorder.Height = Math.Max(1, bottom - top);
        SelectionBorder.Margin = new Thickness(left, top, 0, 0);
        SelectionBorder.HorizontalAlignment = HorizontalAlignment.Left;
        SelectionBorder.VerticalAlignment = VerticalAlignment.Top;
        SelectionBorder.Visibility = Visibility.Visible;
    }

    // Visual (DIP) to physical mapping rides the FrozenScreenImage fill
    // ratio — an exact round-trip is unnecessary because the same transform
    // is applied in both directions.
    private int ToCaptureX(double x) => _monitorRect.Left + (int)Math.Round(
        Math.Clamp(x, 0, Math.Max(1, FrozenScreenImage.ActualWidth)) *
        Math.Max(1, _monitorRect.Right - _monitorRect.Left) / Math.Max(1, FrozenScreenImage.ActualWidth));

    private int ToCaptureY(double y) => _monitorRect.Top + (int)Math.Round(
        Math.Clamp(y, 0, Math.Max(1, FrozenScreenImage.ActualHeight)) *
        Math.Max(1, _monitorRect.Bottom - _monitorRect.Top) / Math.Max(1, FrozenScreenImage.ActualHeight));

    private double ToVisualX(int x) => (x - _monitorRect.Left) * FrozenScreenImage.ActualWidth /
        Math.Max(1, _monitorRect.Right - _monitorRect.Left);

    private double ToVisualY(int y) => (y - _monitorRect.Top) * FrozenScreenImage.ActualHeight /
        Math.Max(1, _monitorRect.Bottom - _monitorRect.Top);

    private async Task ExportSelectionAsync(bool copyToClipboard)
    {
        if (_isCapturing || !_selectionLocked || _frozenFrame is null)
        {
            return;
        }

        _isCapturing = true;
        CopyButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        try
        {
            CapturedFrame frozen = _frozenFrame.Value;
            Win32Helper.RECT selectedRect = _selectedRect;
            Win32Helper.RECT monitorRect = _monitorRect;
            CapturedFrame? windowFrame = null;
            if (_selectedWindow != IntPtr.Zero && !_isManualRegion)
            {
                // Unobstructed window content via PrintWindow; a blank or
                // failed capture falls back to cropping the frozen frame.
                windowFrame = await Task.Run(() => ScreenCaptureService.TryCaptureWindow(
                    _selectedWindow,
                    Math.Max(1, selectedRect.Right - selectedRect.Left),
                    Math.Max(1, selectedRect.Bottom - selectedRect.Top)));
            }

            CapturedFrame frame = windowFrame ?? await Task.Run(() => ScreenCaptureService.Crop(
                frozen,
                selectedRect.Left - monitorRect.Left,
                selectedRect.Top - monitorRect.Top,
                selectedRect.Right - selectedRect.Left,
                selectedRect.Bottom - selectedRect.Top));

            if (frame.Width <= 0 || frame.Height <= 0)
            {
                throw new InvalidOperationException("Empty capture frame.");
            }

            if (copyToClipboard)
            {
                using var stream = new InMemoryRandomAccessStream();
                if (!await ScreenCaptureService.TryEncodePngToStreamAsync(frame, stream.AsStreamForWrite()))
                {
                    throw new InvalidOperationException("PNG encode failed.");
                }

                stream.Seek(0);
                var dataPackage = new DataPackage();
                dataPackage.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
                Clipboard.SetContent(dataPackage);
                Clipboard.Flush();
                DeskBoxClipboardWriteScope.MarkWrite(hasImage: true);
                App.Log($"[Screenshot] Copied mode={GetCaptureMode()}");
                Close();
                return;
            }

            string? destinationPath = await FileSavePickerService.PickSaveFileAsync(
                _hwnd,
                $"DeskBox-{DateTime.Now:yyyyMMdd-HHmmss}",
                [".png"]);
            if (destinationPath is null)
            {
                return;
            }

            if (!await ScreenCaptureService.TryEncodePngAsync(frame, destinationPath))
            {
                throw new InvalidOperationException($"PNG write failed for '{destinationPath}'.");
            }

            App.Log($"[Screenshot] Saved mode={GetCaptureMode()} path={destinationPath}");
            Close();
        }
        catch (Exception ex)
        {
            App.Log($"[Screenshot] Export failed: {ex}");
            SelectionHintText.Text = _localization.T("Screenshot.SaveFailed");
        }
        finally
        {
            _isCapturing = false;
            CopyButton.IsEnabled = true;
            SaveButton.IsEnabled = true;
        }
    }

    private string GetCaptureMode() => _isManualRegion
        ? "region"
        : _selectedWindow == IntPtr.Zero
            ? "monitor"
            : "window";

    private IntPtr FindWindowAtPoint(Win32Helper.POINT point, out Win32Helper.RECT rect)
    {
        Win32Helper.RECT selectedRect = default;
        IntPtr result = IntPtr.Zero;
        uint currentProcessId = (uint)Environment.ProcessId;
        Win32Helper.EnumWindows((window, _) =>
        {
            if (window == _hwnd || !Win32Helper.IsWindowVisible(window) ||
                Win32Helper.GetWindowThreadProcessId(window, out uint processId) == 0 ||
                processId == currentProcessId ||
                // Cloaked windows (suspended UWP, minimized-to-shell, virtual
                // desktops) pass IsWindowVisible but render nothing; picking
                // one feeds PrintWindow a blank target. -1 = unknown, keep.
                Win32Helper.TryGetDwmCloakState(window) > 0 ||
                // Click-through helpers and tool windows are not capture targets.
                (Win32Helper.GetWindowLong(window, Win32Helper.GWL_EXSTYLE) &
                    (Win32Helper.WS_EX_TRANSPARENT | Win32Helper.WS_EX_TOOLWINDOW)) != 0 ||
                !TryGetCaptureBounds(window, out Win32Helper.RECT candidate) ||
                candidate.Right <= candidate.Left || candidate.Bottom <= candidate.Top ||
                point.X < candidate.Left || point.X >= candidate.Right ||
                point.Y < candidate.Top || point.Y >= candidate.Bottom)
            {
                return true;
            }

            if (GetWindowClassName(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "DV2ControlHost")
            {
                return true;
            }

            result = window;
            selectedRect = candidate;
            return false;
        }, IntPtr.Zero);
        rect = selectedRect;
        return result;
    }

    private static bool TryGetCaptureBounds(IntPtr window, out Win32Helper.RECT bounds)
    {
        if (Win32Helper.TryGetExtendedFrameBounds(window, out Win32Helper.NativeRect frame) &&
            frame.Right > frame.Left && frame.Bottom > frame.Top)
        {
            bounds = new Win32Helper.RECT
            {
                Left = frame.Left,
                Top = frame.Top,
                Right = frame.Right,
                Bottom = frame.Bottom,
            };
            return true;
        }

        return Win32Helper.GetWindowRect(window, out bounds);
    }

    private static string GetWindowTitle(IntPtr window, LocalizationService localization)
    {
        var text = new StringBuilder(256);
        Win32Helper.GetWindowText(window, text, text.Capacity);
        string title = text.ToString();
        return string.IsNullOrWhiteSpace(title)
            ? localization.T("Screenshot.WindowFallbackTitle")
            : title;
    }

    private static string GetWindowClassName(IntPtr window)
    {
        var text = new StringBuilder(128);
        Win32Helper.GetClassName(window, text, text.Capacity);
        return text.ToString();
    }
}
