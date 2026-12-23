using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ManagedShell.Common.Helpers;

namespace DeskShell;

/// <summary>Shared by the full app drawer and the smaller shell.</summary>
public sealed class PowerButton : Button
{
    readonly DispatcherTimer _timeout = new() { Interval = TimeSpan.FromSeconds(3) };
    MenuItem? _armed;
    internal Action? CloseHost { get; set; }

    public PowerButton()
    {
        Tag = "\uE7E8";
        Content = "Power";
        ContextMenu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.Top, MinWidth = 214 };
        Add("Lock", ShellHelper.Lock);
        Add("Sleep", PowerHelper.Sleep);
        ContextMenu.Items.Add(new Separator());
        Add("Restart", PowerHelper.Reboot, confirm: true);
        Add("Shut down", PowerHelper.Shutdown, confirm: true);
        ContextMenu.Closed += (_, _) => Disarm();
        _timeout.Tick += (_, _) => Disarm();
    }

    protected override void OnClick()
    {
        base.OnClick();
        ContextMenu.IsOpen = true;
    }

    void Add(string title, Action execute, bool confirm = false)
    {
        var item = new MenuItem { Header = title, Tag = title, StaysOpenOnClick = true };
        ContextMenu.Items.Add(item);
        item.Click += (_, _) =>
        {
            if (confirm && _armed != item)
            {
                Disarm();
                _armed = item;
                item.Header = $"Click again to {title.ToLowerInvariant()}";
                item.SetResourceReference(ForegroundProperty, "DangerBrush");
                _timeout.Start();
                return;
            }
            Dismiss();
            CloseHost?.Invoke();
            execute();
        };
    }

    internal void Dismiss()
    {
        ContextMenu.IsOpen = false;
        Disarm();
    }

    void Disarm()
    {
        _timeout.Stop();
        if (_armed == null) return;
        _armed.Header = _armed.Tag;
        _armed.ClearValue(ForegroundProperty);
        _armed = null;
    }
}
