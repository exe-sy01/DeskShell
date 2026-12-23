using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DeskShell.Notch;
using Path = System.Windows.Shapes.Path;

namespace DeskShell;

public partial class SettingsWindow
{
    readonly DispatcherTimer _previewTime = new(DispatcherPriority.Background);
    NotchClockFace? _previewFace;
    readonly GlowStrip _previewGlow = new();
    bool _loadingFace;

    internal void ShowClockPage() => ClockNav.IsChecked = true;
    void ClockSettings_Click(object sender, RoutedEventArgs e) => ShowClockPage();
    void FaceSwatch_Click(object sender, RoutedEventArgs e) => PickColour(FaceSwatch, FaceColour);

    void InitClockEditor()
    {
        LoadClockSettings();
        _previewTime.Tick += (_, _) => _previewFace?.UpdateTime(DateTime.Now);
        ClockPage.IsVisibleChanged += (_, _) =>
        {
            if (ClockPage.IsVisible) DrawClockPreview();
            else
            {
                _previewTime.Stop();
                ClearClockPreview();
                _previewFace = null;
            }
        };
        Closed += (_, _) => _previewTime.Stop();
        FaceAnimation.SelectionChanged += (_, _) => DrawGlowPreview();
        FaceSpeed.ValueChanged += (_, _) => DrawGlowPreview();
        FaceGlow.Checked += (_, _) => DrawGlowPreview();
        FaceGlow.Unchecked += (_, _) => DrawGlowPreview();
        foreach (var slider in new[] { FaceWidth, FaceHeight, FaceRadius, FaceSize })
            slider.ValueChanged += (_, _) => DrawClockPreview();
        foreach (var toggle in new[] { FaceBold, FaceCentre, FaceTwelve, FaceSeconds, FaceDate, FaceAccent,
                     FacePet, FaceActivity })
        {
            toggle.Checked += (_, _) => DrawClockPreview();
            toggle.Unchecked += (_, _) => DrawClockPreview();
        }
        FaceFont.SelectionChanged += (_, _) => DrawClockPreview();
        FaceColour.TextChanged += (_, _) => DrawGlowPreview();
    }

    void LoadClockSettings()
    {
        var notch = _draft.Notch;
        FaceGlow.IsChecked = notch.Glow;
        FaceAnimation.SelectedValue = notch.ActiveGlow;
        if (FaceAnimation.SelectedIndex < 0) FaceAnimation.SelectedValue = "breathing";
        FaceSpeed.Value = notch.GlowSpeed;
        FaceColour.Text = notch.GlowColor;
        FaceDelay.Value = notch.HoverDelay;
        SetFace(notch.Face, notch.Seconds);
    }

    void SetFace(ClockFaceStyle face, bool seconds)
    {
        _loadingFace = true;
        FaceHeight.Minimum = face.Date ? 40 : 28;
        FaceWidth.Value = face.Width;
        FaceHeight.Value = face.Height;
        FaceRadius.Maximum = face.Height / 2.0;
        FaceRadius.Value = face.Radius;
        FaceSize.Value = face.FontSize;
        FaceFont.SelectedValue = face.Font;
        if (FaceFont.SelectedIndex < 0) FaceFont.SelectedIndex = 0;
        FaceBold.IsChecked = face.Bold;
        FaceCentre.IsChecked = face.Centred;
        FaceTwelve.IsChecked = face.TwelveHour;
        FaceDate.IsChecked = face.Date;
        FaceAccent.IsChecked = face.Accent;
        FacePet.IsChecked = face.Pet;
        FaceActivity.IsChecked = face.Activity;
        FaceSeconds.IsChecked = seconds;
        _loadingFace = false;
        DrawClockPreview();
    }

    void ClockPreset_Click(object sender, RoutedEventArgs e)
    {
        switch (((Button)sender).CommandParameter)
        {
            case "minimal":
                SetFace(new(Width: 112, Height: 28, Radius: 9, FontSize: 14, Bold: false, Centred: true, Pet: false, Activity: false), false);
                break;
            case "digital":
                SetFace(new(Width: 216, Height: 40, Radius: 5, FontSize: 21, Font: "mono", Centred: true, Accent: true, Pet: false), true);
                break;
            case "calendar":
                SetFace(new(Width: 240, Height: 56, Radius: 22, FontSize: 19, Font: "serif", Date: true), false);
                break;
            default:
                SetFace(new(), false);
                break;
        }
    }

    ClockFaceStyle EditedFace() => new(
        Width: (int)FaceWidth.Value, Height: (int)FaceHeight.Value, Radius: (int)FaceRadius.Value,
        FontSize: FaceSize.Value, Font: FaceFont.SelectedValue as string ?? "system", Bold: FaceBold.IsChecked == true,
        Centred: FaceCentre.IsChecked == true, Accent: FaceAccent.IsChecked == true, TwelveHour: FaceTwelve.IsChecked == true,
        Date: FaceDate.IsChecked == true, Pet: FacePet.IsChecked == true, Activity: FaceActivity.IsChecked == true);

    internal void ReadClockSettings(NotchStyle target)
    {
        target.Face = EditedFace();
        target.Seconds = FaceSeconds.IsChecked == true;
        target.HoverDelay = (int)FaceDelay.Value;
        target.Glow = FaceGlow.IsChecked == true;
        // Preserve changes made in the notch's quick colour picker while Settings was open.
        if (FaceAnimation.SelectedValue is string effect && effect != _draft.Notch.ActiveGlow)
        {
            target.Breathing = effect != "steady";
            if (target.Breathing) target.GlowAnimation = effect;
        }
        target.GlowSpeed = FaceSpeed.Value;
        if (FaceColour.Text != _draft.Notch.GlowColor) target.GlowColor = FaceColour.Text.Trim();
    }

    void ClearClockPreview() => FaceCanvas.Children.Clear();

    void DrawGlowPreview()
    {
        if (!ClockPage.IsVisible || _loadingFace) return;
        var effect = FaceAnimation.SelectedValue as string ?? "breathing";
        var colour = UI.Parse(FaceColour.Text, Colors.Transparent);
        FaceColourChip.Background = UI.Frozen(colour);
        FaceSpeedRow.Visibility = effect == "steady" ? Visibility.Collapsed : Visibility.Visible;
        MotionHint.Visibility = !SystemParameters.ClientAreaAnimation && effect != "steady" ? Visibility.Visible : Visibility.Collapsed;
        _previewGlow.Configure(colour, effect, FaceSpeed.Value);
        _previewGlow.Visibility = FaceGlow.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void DrawClockPreview()
    {
        if (_loadingFace || !ClockPage.IsVisible) return;
        FaceDisabledHint.Visibility = ShowIsland.IsChecked == true && UseNotch.IsChecked == true
            ? Visibility.Collapsed : Visibility.Visible;
        _loadingFace = true;
        FaceHeight.Minimum = FaceDate.IsChecked == true ? 40 : 28;
        FaceRadius.Maximum = Math.Floor(FaceHeight.Value / 2);
        _loadingFace = false;
        var face = EditedFace();
        var seconds = FaceSeconds.IsChecked == true;
        FaceDimensions.Text = $"{face.Width} × {face.Height}";
        ThemeManager.Preview(ClockPreview.Resources, ThemeManager.Resolve(_themeEdited ? _draft.Theme : App.Settings.Theme));
        const double ear = NotchWindow.Ear;
        const double margin = 10;
        ClearClockPreview();
        FaceCanvas.Width = face.Width + 2 * (ear + margin);
        FaceCanvas.Height = face.Height + margin;
        var body = new Path { Data = NotchShape.Fill(margin, face.Width, face.Height, ear, face.Radius), StrokeThickness = 1 };
        body.SetResourceReference(Path.FillProperty, "IslandBrush");
        body.SetResourceReference(Path.StrokeProperty, "IslandEdgeBrush");
        FaceCanvas.Children.Add(body);

        var pet = new Pet { Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _previewFace = new NotchClockFace(face, seconds, null, pet);
        Canvas.SetLeft(_previewFace, ear + margin);
        FaceCanvas.Children.Add(_previewFace);
        _previewFace.UpdateTime(DateTime.Now);
        _previewTime.Interval = TimeSpan.FromSeconds(1);
        _previewTime.Start();

        _previewGlow.Width = FaceCanvas.Width;
        _previewGlow.Height = FaceCanvas.Height;
        _previewGlow.SetEdge(NotchShape.Edge(margin, face.Width, face.Height, ear, face.Radius));
        DrawGlowPreview();
        FaceCanvas.Children.Add(_previewGlow);
    }
}
