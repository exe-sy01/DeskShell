using DeskShell.WindowManagement;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskShell.Services;
using System.Diagnostics;

internal static class WorkspaceOverviewSmoke
{
    internal static void Run(Action<bool, string> require)
    {
        DesktopSwitcher.Read();
        var ids = DesktopSwitcher.Ids;
        var windows = new WorkspaceWindows();
        var original = DesktopSwitcher.Current;
        require(ids.Length >= 2 && original >= 0, "Existing desktops available");
        var target = (original + 1) % ids.Length;
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--workspace-fixture")
            { UseShellExecute = false })!;
        try
        {
            WorkspaceWindows.Entry? item = null;
            for (int i = 0; i < 50 && item == null; ++i)
            {
                Thread.Sleep(100);
                item = windows.Scan().FirstOrDefault(w => w.Pid == child.Id && w.Title == "DeskShell overview fixture");
            }
            if (item == null) throw new InvalidOperationException("Fixture not enumerated");
            require(item.Desktop == ids[original], "Found fixture on the active workspace");
            var host = new Window { Width = 1280, Height = 780, Top = -16000, Left = -16000, WindowStyle = WindowStyle.None,
                ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize };
            try
            {
                var hwnd = new WindowInteropHelper(host).EnsureHandle();
                using var board = new WorkspaceBoard(hwnd, host, () => { }, () => windows.Scan().Where(w => w.Pid == child.Id).ToList());
                host.Content = board;
                host.Show();
                void Layout()
                {
                    host.Dispatcher.Invoke(() => host.UpdateLayout(), DispatcherPriority.ApplicationIdle);
                }
                Layout();
                require(board.PreviewCount == 2, "DWM registered strip and full-size previews");
                Point Centre(int row, int index)
                {
                    var grid = board.Children.OfType<UniformGrid>().Single(g => Grid.GetRow(g) == row);
                    var box = (Border)grid.Children[index];
                    return box.TranslatePoint(new Point(box.ActualWidth / 2, box.ActualHeight / 2), board);
                }
                var from = Centre(3, 0);
                var to = Centre(1, target);
                board.Press(item, from);
                require(board.IsMouseCaptured, "Overview captures a preview drag");
                board.Track(to);
                board.Cancel();
                require(!board.IsMouseCaptured && windows.DesktopOf(item.Handle) == item.Desktop, "Cancel leaves the window in place");
                board.Press(item, from);
                board.Track(to);
                board.Release(to);
                Layout();
                require(windows.DesktopOf(item.Handle) == ids[target], "Dropping on the workspace moves the fixture");
                require(board.PreviewCount == 1, "Inactive desktop thumbnail remains registered");
                var moved = windows.Scan().Single(w => w.Handle == item.Handle);
                require(moved.Desktop == ids[target], "Inactive workspace enumerates the moved fixture");
                require(!windows.Move(item, ids[target]), "Stale source rejected");
                var mini = Centre(1, target);
                var back = Centre(1, original);
                board.Press(moved, mini, fromStrip: true);
                board.Track(back);
                board.Release(back);
                Layout();
                require(windows.DesktopOf(item.Handle) == ids[original], "Return drag from the inactive preview");
                board.Dispose();
                require(board.PreviewCount == 0, "Closing releases all thumbnails");
            }
            finally { host.Close(); }
            DesktopSwitcher.Read();
            require(DesktopSwitcher.Current == original, "Active desktop did not change");
        }
        finally
        {
            if (!child.HasExited) child.CloseMainWindow();
            if (!child.WaitForExit(1200)) child.Kill();
        }
    }
}
