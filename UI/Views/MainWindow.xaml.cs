using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Storage;
using RCMenuManager.UI.ViewModels;

namespace RCMenuManager.UI.Views;

public partial class MainWindow : Window
{
    private const int WM_DROPFILES = 0x0233;
    private readonly ISettingsStore _settings;

    public MainWindow(ISettingsStore settings)
    {
        _settings = settings;
        InitializeComponent();
        RestoreGeometry();
        SourceInitialized += OnSourceInitialized;
        Closing += OnWindowClosing;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Enable drag-and-drop even when running elevated (UIPI bypass for WM_DROPFILES).
        UacService.AllowElevatedDragDrop(hwnd);
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == SingleInstanceGuard.ActivateMessage)
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_DROPFILES && DataContext is MainShellViewModel vm)
        {
            var count = DragQueryFile(wParam, 0xFFFFFFFF, null, 0);
            if (count > 0)
            {
                var paths = new string[count];
                for (uint i = 0; i < count; i++)
                {
                    var len = DragQueryFile(wParam, i, null, 0);
                    var sb = new StringBuilder((int)len + 2);
                    DragQueryFile(wParam, i, sb, (uint)sb.Capacity);
                    paths[i] = sb.ToString();
                }
                _ = vm.HandleDroppedPathsAsync(paths);
            }
            DragFinish(wParam);
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void RestoreGeometry()
    {
        var wa = SystemParameters.WorkArea;
        var (left, top, width, height) = SettingsStore.ClampBounds(
            _settings.Current, wa.Left, wa.Top, wa.Width, wa.Height);
        Left = left;
        Top = top;
        Width = width;
        Height = height;

        var ratio = Math.Clamp(_settings.Current.ListColumnRatio, 0.7, 3.0);
        ListCol.Width = new GridLength(ratio, GridUnitType.Star);
        InspectorCol.Width = new GridLength(1.0, GridUnitType.Star);
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _settings.Current.WindowLeft = Left;
            _settings.Current.WindowTop = Top;
            _settings.Current.WindowWidth = Width;
            _settings.Current.WindowHeight = Height;
        }
        if (InspectorCol.ActualWidth > 1)
            _settings.Current.ListColumnRatio = Math.Clamp(ListCol.ActualWidth / InspectorCol.ActualWidth, 0.7, 3.0);
        _settings.Save();
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e) => SetDragState(e);
    private void OnWindowDragOver(object sender, DragEventArgs e) => SetDragState(e);

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        if (DataContext is MainShellViewModel vm) vm.IsDragOver = false;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        vm.IsDragOver = false;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _ = vm.HandleDroppedPathsAsync(files);
        }
    }

    private void SetDragState(DragEventArgs e)
    {
        var hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (DataContext is MainShellViewModel vm) vm.IsDragOver = hasFiles;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ListPane.FocusSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            vm.RefreshCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && vm.CanAddRootEntry)
        {
            vm.AddRootEntryCommand.Execute(null);
            e.Handled = true;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);
}
