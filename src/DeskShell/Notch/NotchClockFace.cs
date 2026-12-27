using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;

namespace DeskShell.Notch;

/// <summary>The same face is used on every monitor and in the settings preview.</summary>
internal sealed class NotchClockFace : Grid
{
    readonly TextBlock _time = new();
    readonly TextBlock? _date;
    readonly string _format;

    internal NotchClockFace(ClockFaceStyle face, bool seconds, FrameworkElement? activity, Pet pet, bool inlineDate = false)
    {
        Width = face.Width;
        Height = face.Height;
        IsHitTestVisible = false;
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _format = (face.TwelveHour ? "h:mm" : "HH:mm") + (seconds ? ":ss" : "") + (face.TwelveHour ? " tt" : "");
        _time.FontFamily = face.Font switch
        {
            "mono" => new FontFamily("Consolas"),
            "serif" => new FontFamily("Georgia"),
            _ => UI.Font
        };
        _time.FontSize = face.FontSize;
        _time.FontWeight = face.Bold ? FontWeights.SemiBold : FontWeights.Normal;
        _time.SetResourceReference(TextBlock.ForegroundProperty, face.Accent ? "AccentBrush" : "TextBrush");
        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        var alignment = face.Centred || inlineDate ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        // Give each line its own space. A long time with seconds and AM/PM must not shrink the date.
        var inset = Math.Min(15, face.Width / 10.0);
        var lines = new StackPanel
        {
            Orientation = inlineDate ? Orientation.Horizontal : Orientation.Vertical,
            HorizontalAlignment = inlineDate ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(inset, 2, face.Centred ? inset : 5, 3)
        };
        Viewbox Line(TextBlock text, double maxHeight) => new()
        {
            Child = text, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = alignment, MaxHeight = maxHeight
        };
        lines.Children.Add(Line(_time, face.Height - (face.Date && !inlineDate ? 19 : 5)));
        if (face.Date)
        {
            _date = new TextBlock { FontFamily = UI.Font, FontSize = 11 };
            _date.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            var date = Line(_date, 14);
            if (inlineDate) date.Margin = new Thickness(10, 0, 0, 0);
            lines.Children.Add(date);
        }
        if (inlineDate) Children.Add(new Viewbox { Child = lines, StretchDirection = StretchDirection.DownOnly });
        else Children.Add(lines);

        var extras = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (face.Activity && activity != null) extras.Children.Add(activity);
        if (face.Pet) extras.Children.Add(pet);
        else if (activity != null) activity.Margin = new Thickness(0, 0, 8, 0);
        var side = new Viewbox
        {
            Child = extras, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = Math.Min(face.Width * 0.52, Math.Max(32, face.Width - (face.TwelveHour && seconds ? 116 : 92))),
            MaxHeight = face.Height - 4
        };
        SetColumn(side, 1);
        Children.Add(side);
        if (face.Centred && !inlineDate)
        {
            // Centre on the whole notch, shifting left only when the pet or activity needs room.
            var shift = new TranslateTransform();
            lines.RenderTransform = shift;
            void Reposition(object sender, SizeChangedEventArgs args)
            {
                var textWidth = lines.Children.OfType<Viewbox>().Max(line => line.ActualWidth);
                shift.X = Math.Clamp((lines.ActualWidth - textWidth) / 2, 0, side.ActualWidth / 2);
            }
            lines.SizeChanged += Reposition;
            side.SizeChanged += Reposition;
            foreach (Viewbox line in lines.Children) line.SizeChanged += Reposition;
        }
    }

    internal void UpdateTime(DateTime now)
    {
        _time.Text = now.ToString(_format);
        if (_date != null) _date.Text = now.ToString("ddd, d MMM");
    }
}
