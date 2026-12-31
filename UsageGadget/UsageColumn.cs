using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using UsageGadget.Core;

namespace UsageGadget;

/// <summary>
/// One provider: a name line and two rows of bar plus text (5-hour, weekly). A row glows in the
/// provider's colour when its window is about to reset.
/// </summary>
internal sealed class UsageColumn : Border
{
    /// <summary>Just fits the widest row, "100% · 4h59" (55 px), next to the bar.</summary>
    public const double ColumnWidth = 100;
    private const double HorizontalPadding = 4, SuffixGap = 4;
    private const double BarWidth = 32, BarHeight = 4, BarGap = 4;
    private const double WeeklyOpacity = 0.6, DimmedOpacity = 0.45;

    private readonly Color _brand;
    private readonly TextBlock _name = Text(10.5, FontWeights.SemiBold);
    private readonly TextBlock _suffix = Text(10, FontWeights.Normal);
    private readonly (Border Track, Border Fill, TextBlock Label) _five, _week;
    private readonly Glow _fiveGlow, _weekGlow;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _tip = new() { MaxWidth = 380, TextWrapping = TextWrapping.Wrap };

    public UsageColumn(ProviderKind kind)
    {
        _brand = kind switch
        {
            ProviderKind.ClaudeWork or ProviderKind.ClaudePersonal or ProviderKind.ClaudeExtra => Color.FromRgb(0xD9, 0x77, 0x57),
            ProviderKind.Codex => Color.FromRgb(0x10, 0xA3, 0x7F),
            _ => Color.FromRgb(0x42, 0x85, 0xF4),
        };
        Padding = new Thickness(HorizontalPadding, 0, HorizontalPadding, 0);
        Background = Brushes.Transparent;
        Cursor = System.Windows.Input.Cursors.Hand;

        var nameLine = new StackPanel { Orientation = Orientation.Horizontal, Height = 14 };
        nameLine.Children.Add(_name);
        nameLine.Children.Add(_suffix);
        _suffix.Margin = new Thickness(SuffixGap, 0, 0, 0);

        _five = BarRow(1.0);
        _week = BarRow(WeeklyOpacity);
        _fiveGlow = new Glow(_brand);
        _weekGlow = new Glow(_brand);
        _rows.Children.Add(Row(_five, _fiveGlow));
        _rows.Children.Add(Row(_week, _weekGlow));

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(nameLine);
        stack.Children.Add(_rows);
        Child = stack;

        ToolTip = new ToolTip { Content = _tip, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        ToolTipService.SetInitialShowDelay(this, 250);
        ToolTipService.SetShowDuration(this, 60_000);
    }

    public void Show(ColumnView v)
    {
        var fg = Theme.Foreground;
        _suffix.Text = string.IsNullOrEmpty(v.Suffix) ? "" : "· " + v.Suffix;
        _name.Text = Fits(v.Name) ? v.Name : v.ShortName;
        _name.Foreground = new SolidColorBrush(_brand);
        _suffix.Foreground = v.Status switch
        {
            ColumnStatus.LoginNeeded => Theme.Warning,
            ColumnStatus.Error => Theme.Error,
            _ => Theme.Muted,
        };
        _rows.Opacity = v.Dimmed ? DimmedOpacity : 1.0;
        SetRow(_five, v.FiveHourPercent, v.FiveHourText, fg);
        SetRow(_week, v.WeeklyPercent, v.WeeklyText, fg);
        _fiveGlow.Show(v.FiveHourResetsSoon);
        _weekGlow.Show(v.WeeklyResetsSoon);
        _tip.Text = v.Tooltip;
    }

    /// <summary>Whether the full name plus the current status fits on the name line without clipping.</summary>
    private bool Fits(string name)
    {
        var width = TextWidth(_name, name);
        if (_suffix.Text.Length > 0) width += SuffixGap + TextWidth(_suffix, _suffix.Text);
        return width <= ColumnWidth - 2 * HorizontalPadding;
    }

    private double TextWidth(TextBlock style, string text) => new FormattedText(text,
        System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch),
        style.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private static void SetRow((Border Track, Border Fill, TextBlock Label) row, double? pct, string text, Brush fg)
    {
        row.Track.Background = Theme.Track;
        row.Fill.Width = pct is { } p ? Math.Clamp(p, 0, 100) / 100 * BarWidth : 0;
        row.Label.Text = text;
        row.Label.Foreground = fg;
    }

    private (Border, Border, TextBlock) BarRow(double fillOpacity)
    {
        var fill = new Border
        {
            Background = new SolidColorBrush(_brand),
            Opacity = fillOpacity,
            CornerRadius = new CornerRadius(BarHeight / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
        };
        var track = new Border
        {
            Width = BarWidth,
            Height = BarHeight,
            CornerRadius = new CornerRadius(BarHeight / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = fill,
        };
        return (track, fill, Text(10.5, FontWeights.Normal));
    }

    private static FrameworkElement Row((Border Track, Border Fill, TextBlock Label) r, Glow glow)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 13 };
        r.Label.Margin = new Thickness(BarGap, 0, 0, 0);
        panel.Children.Add(r.Track);
        panel.Children.Add(r.Label);
        var row = new Grid();
        row.Children.Add(glow);
        row.Children.Add(panel);
        return row;
    }

    private static TextBlock Text(double size, FontWeight weight) => new()
    {
        FontSize = size,
        FontWeight = weight,
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        VerticalAlignment = VerticalAlignment.Center,
    };
}

/// <summary>
/// Soft pulsing light behind a row. Steady instead of pulsing when animations are turned off in Windows.
/// </summary>
internal sealed class Glow : Border
{
    private const double Dimmest = 0.35, Brightest = 1.0;
    private const int FramesPerSecond = 15; // the window is drawn in software, so keep the pulse cheap
    private bool _on;

    public Glow(Color color)
    {
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        Margin = new Thickness(-3, 0, -3, 0);
        // Cached, so a pulse only blends a finished bitmap instead of blurring again on every frame.
        CacheMode = new BitmapCache { RenderAtScale = 2 };
        Child = new Border
        {
            Background = new SolidColorBrush(color) { Opacity = 0.6 },
            CornerRadius = new CornerRadius(5),
            Effect = new BlurEffect { Radius = 5 },
        };
    }

    public void Show(bool on)
    {
        if (on == _on) return; // called on every redraw: do not restart the pulse
        _on = on;
        Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(OpacityProperty, null);
            return;
        }
        var pulse = new DoubleAnimation(Dimmest, Brightest, TimeSpan.FromSeconds(1.2))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(pulse, FramesPerSecond);
        BeginAnimation(OpacityProperty, pulse);
    }
}

/// <summary>Taskbar colours follow Windows' light or dark system theme.</summary>
internal static class Theme
{
    public static event Action? Changed;

    public static bool Light { get; private set; } = ReadLight();

    static Theme()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            var light = ReadLight();
            if (light == Light) return;
            Light = light;
            Application.Current?.Dispatcher.InvokeAsync(() => Changed?.Invoke());
        };
    }

    public static Brush Foreground => Light ? Brush(0x1A, 0x1A, 0x1A) : Brush(0xF2, 0xF2, 0xF2);
    public static Brush Muted => Light ? Brush(0x5F, 0x5F, 0x5F) : Brush(0xA8, 0xA8, 0xA8);
    public static Brush Warning => Light ? Brush(0xA0, 0x62, 0x00) : Brush(0xF0, 0xB4, 0x29);
    public static Brush Error => Light ? Brush(0xC4, 0x2B, 0x1C) : Brush(0xFF, 0x7B, 0x72);
    public static Brush Track => Light
        ? new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))
        : new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    private static SolidColorBrush Brush(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private static bool ReadLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }
}
