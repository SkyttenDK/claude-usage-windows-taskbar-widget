using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace UsageGadget;

/// <summary>
/// Small dark popup menu. A normal ContextMenu does not behave on a no-activate topmost window,
/// so this is its own window that closes when it loses focus. Adapted from upstream (MIT).
/// </summary>
internal sealed class ContextMenuWindow : Window
{
    private static readonly Brush Hover = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
    private readonly StackPanel _items = new();
    private bool _closing;

    public ContextMenuWindow()
    {
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true;
        Title = "Usage Gadget menu";
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            Child = _items,
        };
        Deactivated += (_, _) => CloseMenu();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseMenu(); };
    }

    private void CloseMenu()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    public void AddItem(string header, Action onClick, bool? isChecked = null, bool enabled = true)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var check = new TextBlock
        {
            Text = isChecked == true ? "✓" : "",
            Foreground = Brushes.White,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = header,
            Foreground = enabled ? Brushes.White : Dim,
            FontSize = 11.5,
            Margin = new Thickness(2, 0, 10, 0),
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(check);
        row.Children.Add(label);

        var item = new Border { Child = row, CornerRadius = new CornerRadius(4), Padding = new Thickness(0, 4, 0, 4) };
        if (enabled)
        {
            item.Cursor = Cursors.Hand;
            item.Background = Brushes.Transparent;
            item.MouseEnter += (_, _) => item.Background = Hover;
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) => { CloseMenu(); onClick(); };
        }
        _items.Children.Add(item);
    }

    public void AddSeparator() => _items.Children.Add(new Border
    {
        Height = 1,
        Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
        Margin = new Thickness(4, 3, 4, 3),
    });

    /// <summary>Shows the menu with its bottom edge just above <paramref name="y"/> (WPF units).</summary>
    public void ShowAbove(double x, double y)
    {
        Left = -10000;
        Top = -10000;
        Show();
        UpdateLayout();
        Left = x;
        Top = y - ActualHeight - 4;
        SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002);
        Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
