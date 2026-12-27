using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskShell.Services;
using ManagedShell.AppBar;

namespace DeskShell.Notch;

/// <summary>
/// The notch: a customisable clock against the top edge of the screen, its edges glowing in a
/// colour of your choice. Rest the mouse on it and it grows into the Home panel: cards for screen
/// time, system load, weather, a focus timer, the clipboard and notes, with a tab bar for more.
/// </summary>
public sealed partial class NotchWindow : Window
{
    // Sizes in device-independent pixels. The body's width doesn't include the two flares (Ear).
    internal ClockFaceStyle Face => _style.Face;
    const double BigW = 760, BigH = 382, BigR = 28;
    const double PopW = 400, PopH = 70, PopR = 24;
    internal const double Ear = 11;
    /// <summary>Room around the shape for the glow.</summary>
    const double Room = 16;

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(NotchWindow),
        new PropertyMetadata(0.0, (d, _) => ((NotchWindow)d).Layout()));

    /// <summary>0 = the small notch, 1 = the open panel.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public static readonly DependencyProperty PopProgressProperty = DependencyProperty.Register(nameof(PopProgress), typeof(double), typeof(NotchWindow),
        new PropertyMetadata(0.0, (d, _) => ((NotchWindow)d).Layout()));

    /// <summary>0 = the small notch, 1 = grown wide for a notification.</summary>
    public double PopProgress { get => (double)GetValue(PopProgressProperty); set => SetValue(PopProgressProperty, value); }

    // ---------- notification pop-ups ----------

    readonly Grid _pop = new() { IsHitTestVisible = false };
    readonly Image _popIcon = new() { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _popBell = UI.Glyph("", 18, UI.Dim);
    readonly TextBlock _popTitle = UI.Label("", 13.5, bold: true);
    readonly TextBlock _popBody = new() { FontSize = 12, Foreground = UI.Dim, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxHeight = 32 };
    DispatcherTimer? _popTimer;
    Action? _popClick;
    bool _inPop;
    // A new song: the pop-up gets back / play-pause / next buttons.
    readonly StackPanel _popControls = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed };
    Button? _popPlay;
    bool _songPop, _songKnown;
    string? _songKey;
    /// <summary>How many notches are on screen.</summary>
    static int _open;

    Button _copyCode = null!;
    string? _code;
    long _codeUntil;

    void BuildPop()
    {
        _pop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        _pop.ColumnDefinitions.Add(new ColumnDefinition());
        _pop.Margin = new Thickness(0);
        var icon = new Grid { Margin = new Thickness(16, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Children = { _popBell, _popIcon } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 18, 2) };
        _popBody.FontFamily = UI.Font;
        words.Children.Add(_popTitle);
        words.Children.Add(_popBody);
        Grid.SetColumn(words, 1);
        _pop.Children.Add(icon);
        _pop.Children.Add(words);
        _pop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = UI.Round("", 30, () => _ = _media.PreviousAsync(), "Previous");
        _popPlay = UI.Round("", 34, () => _ = _media.PlayPauseAsync(), "Play or pause", light: true);
        var next = UI.Round("", 30, () => _ = _media.NextAsync(), "Next");
        back.Margin = new Thickness(0, 0, 8, 0);
        _popPlay.Margin = new Thickness(0, 0, 8, 0);
        next.Margin = new Thickness(0);
        _popControls.Children.Add(back);
        _popControls.Children.Add(_popPlay);
        _popControls.Children.Add(next);
        Grid.SetColumn(_popControls, 2);
        _pop.Children.Add(_popControls);
        _copyCode = UI.Pill("Copy code", () =>
        {
            if (_code != null && Environment.TickCount64 < _codeUntil) _ = NotificationCode.Copy(_code);
            EndPop();
        }, primary: true);
        _copyCode.VerticalAlignment = VerticalAlignment.Center;
        _copyCode.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_copyCode, 2);
        _pop.Children.Add(_copyCode);
        // With song buttons the pop-up takes the mouse itself; a click anywhere else on it still opens it.
        _pop.Background = Brushes.Transparent;
        _pop.MouseLeftButtonUp += (_, e) =>
        {
            if (!_inPop) return;
            e.Handled = true;
            var open = _popClick;
            EndPop();
            open?.Invoke();
        };
        _pop.Opacity = 0;
        _canvas.Children.Add(_pop);

        NotificationWatcher.Arrived += OnToast;
        TelegramDesktop.Summary += OnToast;
        DiscordLink.MessageArrived += OnDiscordMessage;
        Claude.ClaudeHub.Changed += OnClaudeChanged;
        Claude.ClaudeHub.Finished += OnClaudeFinished;
        Claude.ClaudeHub.ApprovalArrived += OnClaudeApproval;
        SubscribeSage(true);
        _open++;
        Closed += (_, _) =>
        {
            _open--;
            NotificationWatcher.Arrived -= OnToast;
            TelegramDesktop.Summary -= OnToast;
            DiscordLink.MessageArrived -= OnDiscordMessage;
            Claude.ClaudeHub.Changed -= OnClaudeChanged;
            Claude.ClaudeHub.Finished -= OnClaudeFinished;
            Claude.ClaudeHub.ApprovalArrived -= OnClaudeApproval;
            SubscribeSage(false);
            _popTimer?.Stop();
        };
    }

    // ---------- Claude ----------

    /// <summary>The pet in the closed notch shows what Claude is up to.</summary>
    void OnClaudeChanged()
    {
        _pet.Mood = Claude.ClaudeHub.Overall switch
        {
            Claude.ClaudeState.NeedsYou => PetMood.NeedsYou,
            Claude.ClaudeState.Working => PetMood.Working,
            _ => PetMood.Idle
        };
        // A request answered somewhere else (in Claude, or the Claude tab): its pop-up goes.
        if (_popApproval != null && !Claude.ClaudeHub.Approvals.Contains(_popApproval))
        {
            _popApproval = null;
            EndPop();
        }
    }

    Claude.ClaudeApproval? _popApproval;

    /// <summary>Done: the pet hops, and after a longer job the notch says so.</summary>
    void OnClaudeFinished(Claude.ClaudeSession session, TimeSpan took)
    {
        if (Face.Pet) _pet.Hop();
        if (took > TimeSpan.FromSeconds(20))
            ShowPop(null, false, $"Claude finished · {session.Project}", session.Prompt, OpenClaude);
    }

    /// <summary>A request to allow something: it stays up until it's answered (click to answer it in the Claude tab).</summary>
    void OnClaudeApproval(Claude.ClaudeApproval approval)
    {
        _popApproval = approval;
        ShowPop(null, false, $"Claude needs your OK · {approval.Project}", approval.Summary, OpenClaude, Claude.ClaudeHook.ApprovalWaitSeconds);
    }

    void OpenClaude()
    {
        Expand();
        ShowTab("claude");
    }

    // ---------- Sage ----------

    Sage.SageApproval? _popSage;
    string? _sageVoiceOp;
    readonly System.Text.StringBuilder _sageReply = new();
    DispatcherTimer? _sageFlush;
    static readonly Dictionary<Color, ImageSource> SageIcons = [];

    static ImageSource SageIcon(Color color)
    {
        if (!SageIcons.TryGetValue(color, out var icon)) SageIcons[color] = icon = SageOrb.Icon(color);
        return icon;
    }

    void SubscribeSage(bool on)
    {
        if (on)
        {
            Sage.SageLink.WakeDetected += OnSageWake;
            Sage.SageLink.Heard += OnSageHeard;
            Sage.SageLink.VoiceChatStarted += OnSageVoiceChat;
            Sage.SageLink.ChatDelta += OnSageDelta;
            Sage.SageLink.ChatCompleted += OnSageDone;
            Sage.SageLink.ChatFailed += OnSageFailed;
            Sage.SageLink.ApprovalArrived += OnSageApproval;
            Sage.SageLink.ApprovalGone += OnSageApprovalGone;
        }
        else
        {
            Sage.SageLink.WakeDetected -= OnSageWake;
            Sage.SageLink.Heard -= OnSageHeard;
            Sage.SageLink.VoiceChatStarted -= OnSageVoiceChat;
            Sage.SageLink.ChatDelta -= OnSageDelta;
            Sage.SageLink.ChatCompleted -= OnSageDone;
            Sage.SageLink.ChatFailed -= OnSageFailed;
            Sage.SageLink.ApprovalArrived -= OnSageApproval;
            Sage.SageLink.ApprovalGone -= OnSageApprovalGone;
            _sageFlush?.Stop();
        }
    }

    void OnSageWake() => ShowPop(SageIcon(SageOrb.Listen), true, Sage.SageLink.Name, "Listening…", OpenSage, 12);

    void OnSageHeard(string text)
    {
        if (_sageVoiceOp != null) return;
        ShowPop(SageIcon(SageOrb.Think), true, $"{Sage.SageLink.Name} · you said", text, OpenSage, 12);
    }

    /// <summary>Something said out loud: the notch shows it, then Sage's answer as it comes in.</summary>
    void OnSageVoiceChat(string op, string conversation, string text)
    {
        _sageVoiceOp = op;
        _sageReply.Clear();
        ShowPop(SageIcon(SageOrb.Think), true, Sage.SageLink.Name, text.Length > 0 ? $"“{text}”" : "Thinking…", OpenSage, 30);
    }

    void OnSageDelta(string op, string text)
    {
        if (op != _sageVoiceOp) return;
        _sageReply.Append(text);
        // A few updates a second is plenty (each one redraws the notch).
        if (_sageFlush == null)
        {
            _sageFlush = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            _sageFlush.Tick += (_, _) =>
            {
                _sageFlush!.Stop();
                if (_sageVoiceOp != null) ShowPop(SageIcon(SageOrb.Talk), true, Sage.SageLink.Name, Tail(_sageReply.ToString()), OpenSage, 30);
            };
        }
        if (!_sageFlush.IsEnabled) _sageFlush.Start();
    }

    void OnSageDone(string op, string content)
    {
        if (op != _sageVoiceOp) return;
        _sageVoiceOp = null;
        _sageFlush?.Stop();
        var reply = _sageReply.Length > 0 ? _sageReply.ToString() : content;
        if (reply.Trim().Length == 0) { EndPop(); return; }
        // Long enough to read (or hear) the end of it.
        var words = reply.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        ShowPop(SageIcon(SageOrb.Talk), true, Sage.SageLink.Name, Tail(reply), OpenSage, Math.Clamp(words / 2.5, 6, 30));
    }

    void OnSageFailed(string op, string error, bool cancelled)
    {
        if (op != _sageVoiceOp) return;
        _sageVoiceOp = null;
        _sageFlush?.Stop();
        if (cancelled) EndPop();
        else ShowPop(SageIcon(SageOrb.Trouble), true, Sage.SageLink.Name, error, OpenSage, 8);
    }

    void OnSageApproval(Sage.SageApproval approval)
    {
        _popSage = approval;
        var seconds = Math.Clamp((approval.ExpiresAt - DateTimeOffset.Now).TotalSeconds, 5, 120);
        ShowPop(SageIcon(SageOrb.Ask), true, $"{Sage.SageLink.Name} needs your OK", approval.Summary, OpenSage, seconds);
    }

    void OnSageApprovalGone(Sage.SageApproval approval)
    {
        if (_popSage != approval) return;
        _popSage = null;
        EndPop();
    }

    /// <summary>The last line or so of a reply, for the one-line pop-up.</summary>
    static string Tail(string text)
    {
        text = text.ReplaceLineEndings(" ").Replace("**", "").Trim();
        if (text.Length <= 110) return text;
        var cut = text.IndexOf(' ', text.Length - 105);
        return "…" + text[(cut > 0 ? cut + 1 : text.Length - 105)..];
    }

    void OpenSage()
    {
        Expand();
        ShowTab("sage");
    }

    void OnToast(ToastItem item) => Dispatcher.BeginInvoke(() =>
    {
        if (TelegramDesktop.IsTelegram(item.AppId))
        {
            var icon = _context.Apps.Find(TelegramDesktop.AppId)?.Icon;
            ShowPop(icon, true, $"Telegram · {item.Title}", item.Body, TelegramDesktop.Open, notification: true, telegram: true);
            return;
        }
        var app = _context.Apps.Find(item.AppId);
        ShowPop(app?.Icon, false, app != null ? $"{app.Name} · {item.Title}" : item.Title, item.Body, OpenNotifications, notification: true);
    });

    void OpenNotifications() => Dispatcher.BeginInvoke(() =>
    {
        Expand();
        ShowTab("notifications");
    });

    /// <summary>Discord DMs and mentions (from the AIChat plugin); ones Discord marks quiet only go to the list.</summary>
    void OnDiscordMessage(DiscordMessage message) => Dispatcher.BeginInvoke(() =>
    {
        if (!App.Settings.Island.DiscordMessages || message.Quiet) return;
        ShowPop(DiscordLink.Avatar(message.Avatar), true, message.Title, message.Text, () => DiscordLink.Open(message), notification: true);
    });

    /// <summary>Grows the notch wide to show a notification for a few seconds. Resting the mouse on it keeps it; clicking opens it.</summary>
    void ShowPop(ImageSource? icon, bool round, string title, string body, Action click, double? seconds = null, bool song = false, bool notification = false, bool telegram = false)
    {
        if (App.SensitiveHidden) return;
        // Not over a game or with Do Not Disturb on, and not while Home is open.
        if (!_style.Popups || !IsVisible || _drawerOpen || _expanded || GameMode.Active || DoNotDisturb.IsOn) return;
        // With a notch on every screen, only the one where you are pops up.
        if (_open > 1 && WindowManagement.ZoneManager.ScreenAtCursor().HMonitor != Screen.HMonitor) return;
        _songPop = song;
        _popControls.Visibility = song ? Visibility.Visible : Visibility.Collapsed;
        _code = notification && App.Settings.CodeActions ? NotificationCode.Find(title + " " + body) : null;
        _codeUntil = Environment.TickCount64 + 60_000;
        _copyCode.Visibility = _code == null ? Visibility.Collapsed : Visibility.Visible;
        _pop.IsHitTestVisible = song || _code != null;
        _popIcon.Source = icon;
        _popIcon.Clip = round ? new EllipseGeometry(new Point(18, 18), 18, 18) : song ? new RectangleGeometry(new Rect(0, 0, 36, 36), 8, 8) : null;
        _popIcon.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
        _popBell.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        _popTitle.Text = title.ReplaceLineEndings(" ");
        _popBody.Text = body.ReplaceLineEndings(" ");
        _popBody.Visibility = body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _popClick = click;

        if (_bar != null)
        {
            _anchor = _bar.Anchor(song ? "media" : telegram ? "telegram" : "notifications");
            if (_inPop) SetSize(false);
        }
        if (!_inPop)
        {
            _inPop = true;
            if (_bar == null) HideGlow();
            SetSize(false);
            AnimateTo(PopProgressProperty, 1, 180);
        }
        _popTimer ??= new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _popTimer.Tick -= PopTimeUp;
        _popTimer.Tick += PopTimeUp;
        _popTimer.Stop();
        _popTimer.Interval = TimeSpan.FromSeconds(seconds ?? Math.Clamp(_style.PopupSeconds, 2, 30));
        if (_bar == null ? !IsMouseOver : !_pop.IsMouseOver && !_body.IsMouseOver) _popTimer.Start();
    }

    void PopTimeUp(object? sender, EventArgs e) => EndPop();

    void EndPop(bool animate = true)
    {
        _popTimer?.Stop();
        _pop.IsHitTestVisible = false;
        _songPop = false;
        _code = null;
        _popClick = null;
        if (!_inPop) return;
        _inPop = false;
        if (!animate)
        {
            BeginAnimation(PopProgressProperty, null);
            PopProgress = 0;
            return;
        }
        AnimateTo(PopProgressProperty, 0, 140, () =>
        {
            if (_inPop || _expanded) return;
            SetSize(false);
            RefreshGlow();
        });
    }

    readonly NotchStyle _style = App.Settings.Notch;
    readonly Canvas _canvas = new() { ClipToBounds = false };
    readonly Path _body = new() { StrokeThickness = 1 };
    readonly NotchShape.Outline _outline = new();
    readonly TranslateTransform _clipOrigin = new();
    readonly TranslateTransform _popClipOrigin = new();
    readonly NotchGlow _glowWin;
    readonly NotchClockFace _small;
    readonly ShellBar? _bar;
    readonly TextBlock _side = UI.Label("", 12.5, bold: true);
    readonly Grid _panel = new() { Width = BigW, Height = BigH };
    readonly Border _pageHost = new();
    readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _headGlyph = UI.Glyph("", 13, UI.Background);
    readonly TextBlock _headTitle = UI.Label("", 15, bold: true);
    readonly TextBlock _headDate = UI.Label("", 13, brush: UI.Dim);
    string? _modeWarning;
    readonly Popup _colours = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom };
    readonly DispatcherTimer _hoverTimer, _leaveTimer, _tickTimer, _clockTimer;
    readonly Dictionary<string, NotchPage> _pages = new();
    readonly NotchContext _context;
    readonly MediaService _media;
    Brush _accent;
    NotchPage? _page;
    double _winW, _winH;
    bool _expanded, _allowClose, _menuOpen, _musicPlaying;
    IntPtr _previousForeground;

    public AppBarScreen Screen { get; }

    public NotchWindow(ManagedShell.ShellManager shell, AppBarScreen screen, MediaService media, ClipboardHistory clipboard, AppIndex apps)
    {
        Screen = screen;
        _media = media;
        Title = "DeskShell Notch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Left = Top = -20000;
        FontFamily = UI.Font;
        Foreground = UI.Text;
        ThemeManager.Use(Resources);
        _accent = UI.Accent;

        _context = new NotchContext
        {
            Shell = shell,
            Media = media,
            Clipboard = clipboard,
            Apps = apps,
            Accent = () => _accent,
            ShowTab = ShowTab,
            Collapse = () => Collapse(),
            Paste = PasteSelection,
            Activate = TakeFocus,
            BeginAppMenu = BeginAppMenu
        };

        _glowWin = new NotchGlow();

        _glowWin.Configure(_style);
        BindActivity();
        var activity = new StackPanel { Orientation = Orientation.Horizontal, Children = { _camera, _speakers, _wave, _side } };
        _small = new NotchClockFace(Face, _style.Seconds, activity, _pet, inlineDate: App.Settings.UseShellBar);
        if (App.Settings.UseShellBar)
        {
            _bar = new ShellBar(screen.Bounds.Width / WindowManagement.WmNative.ScaleFor(screen.HMonitor),
                App.Settings.TopBarHeight, Face.Width, OpenBarPanel, () => _ = _media.PlayPauseAsync(), right =>
                {
                    Collapse(false);
                    ShellSidebar.Toggle(Screen, right, OpenDockTab);
                });
            _canvas.Children.Add(_bar);
            _anchor = _bar.Width / 2;
            _outline.Geometry.Figures[0].IsClosed = false;
            _glowWin.SetContour(_bar.Width);
        }
        else _glowWin.SetEdge(NotchShape.Edge(Room, Face.Width, Face.Height, Ear, Face.Radius));
        BuildShape();
        BuildSmall();
        BuildPop();
        BuildPanel();
        if (_bar != null)
        {
            _flyout.Clip = new GeometryGroup { Children = { _outline.Geometry }, Transform = _clipOrigin };
            _canvas.Children.Add(_flyout);
            foreach (var child in new FrameworkElement[] { _body, _pop, _panel, _flyout }) Canvas.SetTop(child, _bar.Height);
            Canvas.SetTop(_small, (_bar.Height - Face.Height) / 2);
        }
        Content = _canvas;
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (e.Handled || App.Private || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Handled || App.Private || !e.AllowedEffects.HasFlag(DragDropEffects.Copy) ||
                !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            try
            {
                if (ClipStore.Read(e.Data, true) is not { Files: not null } clip || !clipboard.Store.Add(clip)) return;
                e.Effects = DragDropEffects.Copy;
                if (_expanded) ShowTab("clipboard"); else Expand("clipboard");
            }
            catch (Exception ex) { Log.Error("Could not stash the dropped files", ex); }
        };

        _hoverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(Math.Clamp(_style.HoverDelay, 0, 2000)), DispatcherPriority.Normal, (_, _) => { _hoverTimer!.Stop(); Expand(); }, Dispatcher);
        _hoverTimer.Stop();
        if (_bar != null)
        {
            var clock = new Border { Background = Brushes.Transparent, Width = Face.Width, Height = _bar.Height, Cursor = Cursors.Hand };
            Canvas.SetLeft(clock, (_bar.Width - Face.Width) / 2);
            _canvas.Children.Add(clock);
            clock.ContextMenu = _body.ContextMenu;
            foreach (var surface in new UIElement[] { _pop, _body })
            {
                surface.MouseEnter += (_, _) => { if (_inPop) _popTimer?.Stop(); };
                surface.MouseLeave += (_, _) => { if (_inPop) _popTimer?.Start(); };
            }
            clock.MouseEnter += (_, _) => { if (!_expanded && !_inPop && !_drawerOpen) _hoverTimer.Start(); };
            clock.MouseLeave += (_, _) => _hoverTimer.Stop();
            clock.MouseLeftButtonUp += (_, _) =>
            {
                _hoverTimer.Stop();
                if (_expanded && _compact == null) Collapse();
                else OpenDockTab("home");
            };
        }
        _leaveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(380), DispatcherPriority.Normal, (_, _) => { _leaveTimer!.Stop(); if (!KeepOpen) Collapse(); }, Dispatcher);
        _leaveTimer.Stop();
        _tickTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => (_compact ?? _page)?.Tick(), Dispatcher);
        _tickTimer.Stop();
        _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _clockTimer.Tick += (_, _) => UpdateClock();

        MouseEnter += (_, _) =>
        {
            _leaveTimer.Stop();
            // Over a notification: keep it up (click opens it) instead of opening Home.
            if (_inPop && _bar == null) _popTimer?.Stop();
            else if (!_expanded && _bar == null) _hoverTimer.Start();
        };
        MouseLeave += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_inPop && _popTimer != null)
            {
                _popTimer.Interval = TimeSpan.FromSeconds(2);
                _popTimer.Start();
            }
            if (_expanded && !KeepOpen) _leaveTimer.Start();
        };
        Deactivated += (_, _) =>
        {
            if (_expanded && !IsMouseOver && !KeepOpen) Collapse(giveFocusBack: false);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _expanded)
            {
                if (_tabDraft != null) EndTabEdit();
                else if (_page is not MediaPage music || !music.CloseSearch()) Collapse();
                e.Handled = true;
            }
        };
        _colours.Closed += (_, _) => { if (_expanded && !IsMouseOver) _leaveTimer.Start(); };

        _media.Changed += OnMediaChanged;
        FocusTimer.Changed += UpdateSide;
        App.ProgressChanged += UpdateSide;
        DiscordLink.CallChanged += OnCallChanged;
        if (App.Fullscreen != null) App.Fullscreen.Changed += UpdateVisibility;

        SourceInitialized += (_, _) => Native.MakeNonActivating(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) =>
        {
            SetSize(_expanded);
            UpdateClock();
            UpdateSide();
            OnMediaChanged();
            OnClaudeChanged();
            UpdateVisibility();
        };
        Closed += (_, _) =>
        {
            ShellSidebar.Dismiss(Screen);
            _media.Changed -= OnMediaChanged;
            FocusTimer.Changed -= UpdateSide;
            App.ProgressChanged -= UpdateSide;
            DiscordLink.CallChanged -= OnCallChanged;
            _expanded = false;
            _speakerHold?.Stop();
            _hoverTimer.Stop();
            _leaveTimer.Stop();
            _appMenuWatch?.Stop();
            _colours.IsOpen = false;
            if (App.Fullscreen != null) App.Fullscreen.Changed -= UpdateVisibility;
            _clockTimer.Stop();
            _tickTimer.Stop();
            _glowWin.Close();
            ThemeManager.Release(Resources);
        };
    }

    /// <summary>A menu or the colour picker is open, or you're typing in the panel: don't fold away.</summary>
    bool KeepOpen => _tabDraft != null || _menuOpen || _appMenu || _colours.IsOpen ||
        (IsActive && IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox);

    // ---------- the shape and its glow ----------

    void BuildShape()
    {
        _body.Data = _outline.Geometry;
        _panel.Clip = new GeometryGroup { Children = { _outline.Geometry }, Transform = _clipOrigin };
        _pop.Clip = new GeometryGroup { Children = { _outline.Geometry }, Transform = _popClipOrigin };
        _body.SetResourceReference(Shape.FillProperty, "IslandBrush");
        _body.SetResourceReference(Shape.StrokeProperty, "IslandEdgeBrush");
        _canvas.Children.Add(_body);
    }

    internal void RefreshGlow()
    {
        _glowWin.Configure(_style);
        if (!_style.Glow || _bar == null && (_expanded || _inPop) || !IsVisible)
        {
            HideGlow();
            return;
        }
        if (!_glowWin.IsVisible) _glowWin.Show();
        PlaceGlow();
    }

    void HideGlow()
    {
        if (_glowWin.IsVisible) _glowWin.Hide();
    }

    // ---------- the small notch: clock, and a timer or music note on the right ----------

    void BuildSmall()
    {
        _side.Margin = new Thickness(0, 0, 4, 1);
        _speakers.Margin = new Thickness(0, 0, 4, 0);
        _canvas.Children.Add(_small);

        var menu = new ContextMenu();
        menu.Items.Add(Item("Open Home", () => Expand()));
        menu.Items.Add(Item("Open the shell", () => App.Instance.ToggleShell()));
        menu.Items.Add(Item("All apps", () => App.Instance.ToggleAppDrawer()));
        var tools = new MenuItem { Header = "Tools" };
        ToolsMenu.Fill(tools);
        menu.Items.Add(tools);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Windows Settings", () => ToolsMenu.WindowsSettings()));
        menu.Items.Add(Item("Customise clock notch", () => { Collapse(); App.Instance.ShowClockSettings(); }));
        menu.Items.Add(Item("DeskShell settings", () => App.Instance.ShowSettings()));
#if WPF_RUST
        menu.Items.Add(Item("Quit WPF preview", () => App.Instance.Quit()));
#endif
        menu.Opened += (_, _) => { _hoverTimer.Stop(); _menuOpen = true; };
        menu.Closed += (_, _) => _menuOpen = false;
        _body.ContextMenu = menu;
        if (_bar != null) _bar.ContextMenu = menu;
        _body.MouseLeftButtonUp += (_, _) =>
        {
            if (_expanded) return;
            _hoverTimer.Stop();
            if (_inPop)
            {
                var open = _popClick;
                EndPop();
                open?.Invoke();
                return;
            }
            Expand();
        };
    }

    static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        _small.UpdateTime(now);
        if (!_style.Seconds || now.Minute != _agendaMinute)
        {
            _agendaMinute = now.Minute;
            AgendaChanged();
        }
        _headDate.Text = _modeWarning ?? now.ToString("dddd, d MMM");
        // Wake again exactly when the shown time changes.
        _clockTimer.Interval = _style.Seconds ? TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5)
            : TimeSpan.FromMilliseconds((60 - now.Second) * 1000 - now.Millisecond + 20);
        _clockTimer.Start();
    }

    // In a call: who's talking (and who talked a moment ago, so faces don't flicker between words)
    readonly StackPanel _speakers = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>The pet, at the notch's right end; its mood follows Claude.</summary>
    readonly Pet _pet = new() { Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Dictionary<string, long> _lastSpoke = new();
    DispatcherTimer? _speakerHold;
    const long SpeakerHoldMs = 1200;

    static bool InCall => App.Settings.Island.ShowCalls && DiscordLink.Call != null;

    void OnCallChanged()
    {
        // The Voice call tab comes and goes with the call.
        var hasTab = _tabs.Children.OfType<Button>().Any(b => b.Content is Border { Tag: "call" });
        if (hasTab != InCall)
        {
            BuildTabs();
            if (!InCall && _page?.Id == "call") ShowTab("home");
            else MarkTab();
        }
        if (IsVisible) UpdateSide();
    }

    int _agendaMinute = -1;
    bool _canWave;

    void UpdateSide()
    {
        if (!Face.Activity) return;
        _canWave = false;
        _wave.Visibility = Visibility.Collapsed;
        _camera.Visibility = _cameraOn || InCall && DiscordLink.Call?.Self?.Video == true ? Visibility.Visible : Visibility.Collapsed;
        _side.ToolTip = null;
        _speakers.Children.Clear();
        if (_showVolume > Environment.TickCount64 && _lastVolume is int volume)
        {
            _side.FontFamily = UI.Font;
            _side.Text = $"{volume}%";
            _side.Foreground = _accent;
            _side.ToolTip = "Output volume";
            return;
        }
        if (InCall)
        {
            var call = DiscordLink.Call!;
            var now = Environment.TickCount64;
            foreach (var p in call.Peers.Where(p => p.Speaking)) _lastSpoke[p.Id] = now;
            var talking = call.Peers.Where(p => p.Speaking || now - _lastSpoke.GetValueOrDefault(p.Id, long.MinValue / 2) < SpeakerHoldMs).ToList();
            foreach (var peer in talking.Take(4))
            {
                var face = Avatars.Make(peer, 22, badge: false);
                face.Margin = new Thickness(2, 0, 0, 0);
                _speakers.Children.Add(face);
            }
            _side.FontFamily = talking.Count > 4 ? UI.Font : UI.Icons;
            _side.FontSize = 12;
            var quiet = call.Self is { Muted: true } or { Deafened: true };
            _side.Text = talking.Count > 4 ? $"+{talking.Count - 4}" : quiet ? call.Self!.Deafened ? "\uE74F" : "\uE720" : talking.Count == 0 ? "" : "";
            _side.Foreground = quiet ? UI.Accent : Avatars.Talking;
            _side.Margin = new Thickness(0, 0, talking.Count > 0 && talking.Count <= 4 ? 2 : 4, 1);
            // Look again when someone's moment after talking runs out.
            if (talking.Any(p => !p.Speaking))
            {
                _speakerHold ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => { _speakerHold!.Stop(); UpdateSide(); }, Dispatcher);
                _speakerHold.Start();
            }
            return;
        }
        _side.Margin = new Thickness(0, 0, 4, 1);
        if (FocusTimer.Running || FocusTimer.Current != FocusTimer.Phase.Ready)
        {
            _side.FontFamily = UI.Font;
            _side.FontSize = 12.5;
            _side.Text = FocusTimer.Text;
            _side.Foreground = FocusTimer.Running ? _accent : UI.Dim;
        }
        else if (App.ProgressItems.FirstOrDefault() is { } task)
        {
            _side.FontFamily = UI.Font;
            _side.FontSize = 12;
            _side.Text = task.Caption;
            _side.Foreground = _accent;
        }
        else if (Planner.Current.NextEvent(DateTime.Now) is { Start: { } start } entry && start <= DateTime.Now.AddMinutes(60))
        {
            _side.FontFamily = UI.Font;
            _side.FontSize = 12;
            _side.Text = $"{Math.Max(1, Math.Ceiling((start - DateTime.Now).TotalMinutes))}m";
            _side.ToolTip = $"{entry.Title} · {entry.When}";
            _side.Foreground = _accent;
        }
        else if (_musicPlaying)
        {
            _canWave = true;
            _side.FontFamily = UI.Icons;
            _side.FontSize = 12;
            _side.Text = "";
            _side.Foreground = _accent;
        }
        else _side.Text = "";
    }

    void OnMediaChanged() => Dispatcher.BeginInvoke(async () =>
    {
        var now = await _media.GetAsync();
        _bar?.UpdateMedia(now);
        _musicPlaying = now?.IsPlaying == true;
        UpdateSide();
        SongChanged(now);
    });

    /// <summary>A new song starts playing: pop out of the notch with it and back / play-pause / next.</summary>
    void SongChanged(NowPlaying? now)
    {
        var key = now == null ? null : $"{now.Title}\n{now.Artist}";
        if (_songPop)
        {
            if (_popPlay != null) ((TextBlock)((Border)_popPlay.Content).Child).Text = now?.IsPlaying == true ? "" : "";
            // Players often send the song's picture a moment after its name.
            if (key == _songKey && now?.Art != null && _popIcon.Source == null)
            {
                _popIcon.Source = now.Art;
                _popIcon.Visibility = Visibility.Visible;
                _popBell.Visibility = Visibility.Collapsed;
            }
        }
        if (!_songKnown)
        {
            _songKnown = true; // whatever was playing when DeskShell started isn't news
            _songKey = key;
            return;
        }
        // Between songs players briefly report "paused"; wait for the new one to actually play.
        if (now == null || key == _songKey || !now.IsPlaying) return;
        _songKey = key;
        if (!_style.SongPopups) return;
        ShowPop(now.Art, false, now.Title, now.Artist, OpenMusic, song: true);
        if (_songPop && _popPlay != null) ((TextBlock)((Border)_popPlay.Content).Child).Text = "";
    }

    void OpenMusic()
    {
        Expand();
        ShowTab("media");
    }

    // ---------- the open panel ----------

    void BuildPanel()
    {
        _panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        _panel.RowDefinitions.Add(new RowDefinition());
        _panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _panel.Margin = new Thickness(0);

        // Header: the tab's icon and name, today's date; colours, settings and close on the right.
        var badge = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Background = UI.Accent, Child = _headGlyph };
        _headGlyph.Foreground = ThemeManager.Brushes.OnAccent;
        _headTitle.Margin = new Thickness(11, 0, 0, 0);
        var divider = new Border { Width = 1, Height = 18, Background = UI.Faint, Margin = new Thickness(16, 0, 16, 0) };
        var agenda = new Button { Content = _agenda, Template = UI.Bare(), Margin = new(14,0,10,0), Cursor = Cursors.Hand, Focusable = false };
        agenda.Click += (_, _) => ShowTab("planner");
        var left = new DockPanel { Children = { badge, _headTitle, divider, _headDate, agenda } };
        var mode = HeaderButton("", "Light and dark mode", SwitchMode);
        ModeButton.Attach(mode, (TextBlock)((Border)mode.Content).Child);
        var colours = HeaderButton("", "Colours", () => _colours.IsOpen = !_colours.IsOpen);
        _colours.PlacementTarget = colours;
        _colours.Child = BuildColourPicker();
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                mode,
                HeaderButton("\uE9D9", "Control centre", () => { Collapse(); App.Instance.OpenCentre(); }),
                HeaderButton("\uE70F", "Edit bar", BeginTabEdit),
                colours,
                HeaderButton("", "Windows Settings", () => { Collapse(); ToolsMenu.WindowsSettings(); }),
                HeaderButton("", "DeskShell settings", () => { Collapse(); App.Instance.ShowSettings(); }),
                HeaderButton("", "Close", () => Collapse())
            }
        };
        _editActions.Children.Add(UI.Pill("Cancel", EndTabEdit));
        _editActions.Children.Add(UI.Pill("Done", SaveTabEdit, primary: true));
        foreach (Button action in _editActions.Children) action.Focusable = true;
        var header = new Grid { Margin = new Thickness(20, 14, 16, 0), Children = { left, right, _editActions } };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        Grid.SetColumn(_editActions, 1);
        _headerActions = right;
        _panel.Children.Add(header);

        _pageHost.Margin = new Thickness(14, 12, 14, 10);
        Grid.SetRow(_pageHost, 1);
        _panel.Children.Add(_pageHost);

        var bar = new Border
        {
            Background = UI.Card,
            BorderBrush = UI.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            MaxWidth = BigW - 24,
            Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                Child = new Grid { Children = { _tabs, _dropMarker } } }
        };
        WireTabDrag();
        Grid.SetRow(bar, 2);
        _panel.Children.Add(bar);
        BuildTabs();

        _panel.Visibility = Visibility.Collapsed;
        _canvas.Children.Add(_panel);
    }

    static Button HeaderButton(string glyph, string tip, Action click)
    {
        var bg = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Brushes.Transparent, Child = UI.Glyph(glyph, 13, UI.Dim) };
        var button = new Button { Content = bg, Template = UI.Bare(), Cursor = Cursors.Hand, Focusable = false, ToolTip = tip, Margin = new Thickness(4, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.MouseEnter += (_, _) => bg.Background = UI.Raised;
        button.MouseLeave += (_, _) => bg.Background = Brushes.Transparent;
        button.Click += (_, _) => click();
        return button;
    }

    void BuildTabs()
    {
        if (_source >= 0) ClearDrag();
        _tabs.Children.Clear();
        var ids = (_tabDraft ?? _style.Tabs).Prepend("home").Distinct()
            .Where(id => id != "call" && (id != "sage" || App.Settings.Sage) && NotchPage.All.Any(t => t.Id == id)).ToList();
        if (InCall) ids.Insert(1, "call"); // only while you're in a call
        foreach (var id in ids)
        {
            var (_, title, glyph) = NotchPage.All.First(t => t.Id == id);
            var icon = UI.Glyph(glyph, 14, UI.Dim);
            var bg = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = icon, Tag = id };
            var button = new Button { Content = bg, Template = UI.Bare(), Cursor = Cursors.Hand, Focusable = _tabDraft != null, ToolTip = title, Margin = new Thickness(1, 0, 1, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            button.MouseEnter += (_, _) => { if (_page?.Id != id) bg.Background = UI.Raised; };
            button.MouseLeave += (_, _) => { if (_page?.Id != id) bg.Background = Brushes.Transparent; };
            button.Click += (_, _) =>
            {
                if (_tabDraft != null) return;
                ShowTab(id);
                if (_page is AppsPage) FocusAppsSearch();
                else if (_page is ClipboardPage clips) { TakeFocus(); clips.FocusSearch(); }
            };
            _tabs.Children.Add(button);
        }
        if (_tabDraft != null) return;
        _tabs.Children.Add(new Border { Width = 1, Height = 22, Background = UI.Faint, Margin = new Thickness(6, 0, 6, 0) });

        // + : choose which tabs the bar shows
        var add = HeaderButton("", "Choose tabs", () => { });
        add.Margin = new Thickness(0, 0, 2, 0);
        ((Border)add.Content).Width = ((Border)add.Content).Height = 36;
        ((Border)add.Content).CornerRadius = new CornerRadius(10);
        var menu = new ContextMenu();
        menu.Items.Add(Item("Edit bar", BeginTabEdit));
        var layout = new MenuItem { Header = "Reorder tabs in Settings" };
        layout.Click += (_, _) => { Collapse(); App.Instance.ShowBarSettings(); };
        menu.Items.Add(layout);
        menu.Items.Add(new Separator());
        foreach (var (id, title, _) in NotchPage.All.Where(t => t.Id is not "home" and not "call" && (t.Id != "sage" || App.Settings.Sage)))
        {
            var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = ids.Contains(id) };
            item.Click += (_, _) =>
            {
                var tabs = _style.Tabs.Where(tab => tab != id).ToList();
                if (item.IsChecked) tabs.Add(id);
                App.Instance.UpdateNotchTabs(tabs);
            };
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (_expanded && !IsMouseOver) _leaveTimer.Start();
        };
        add.ContextMenu = menu;
        add.Click += (_, _) =>
        {
            menu.PlacementTarget = add;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        };
        _tabs.Children.Add(add);
    }

    internal void RefreshTabs()
    {
        if (_tabDraft != null) EndTabEdit();
        BuildTabs();
        var id = _page?.Id;
        if (id != null && !_tabs.Children.OfType<Button>().Any(button => button.Content is Border { Tag: string tab } && tab == id))
            ShowTab("home");
        else
            MarkTab();
    }

    void MarkTab()
    {
        foreach (var button in _tabs.Children.OfType<Button>())
        {
            if (button.Content is not Border { Tag: string id } bg) continue;
            var on = _page?.Id == id;
            bg.Background = on ? UI.Accent : Brushes.Transparent;
            ((TextBlock)bg.Child).Foreground = on ? ThemeManager.Brushes.OnAccent : UI.Dim;
        }
    }

    void ShowTab(string id)
    {
        if (_compact != null)
        {
            ClearFlyout();
            SetSize(true);
            _panel.Visibility = Visibility.Visible;
        }
        if (!_pages.TryGetValue(id, out var page)) _pages[id] = page = NotchPage.Create(id, _context);
        _page = page;
        _pageHost.Child = page.View;
        AgendaChanged();
        _headGlyph.Text = page.Glyph;
        _headTitle.Text = page.Title;
        MarkTab();
        page.Refresh();
    }

    // Only an explicit tab selection or hotkey should take the keyboard. Hovering
    // can reopen the last page while the user is still typing in another app.
    void FocusAppsSearch()
    {
        if (_page is not AppsPage apps || !_expanded) return;
        TakeFocus();
        apps.FocusSearch();
        Dispatcher.InvokeAsync(() =>
        {
            if (_expanded && _page == apps && IsActive && _tabDraft == null && !_pageHost.IsKeyboardFocusWithin)
                apps.FocusSearch();
        }, DispatcherPriority.Input);
    }

    UIElement BuildColourPicker()
    {
        string[] swatches = ["#E040FB", "#FF6A1F", "#FF3B5C", "#FFC233", "#3DDC84", "#22D3EE", "#3B82F6", "#8B5CF6", "#FFFFFF"];
        var stack = new StackPanel();

        WrapPanel Row(string title, Func<string> current, Action<string> pick)
        {
            stack.Children.Add(new TextBlock { Text = title, Foreground = UI.Dim, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, stack.Children.Count == 0 ? 0 : 10, 0, 6) });
            var row = new WrapPanel { Width = 9 * 28 };
            foreach (var hex in swatches)
            {
                var colour = UI.Parse(hex, Colors.White);
                var dot = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = UI.Frozen(colour), BorderThickness = new Thickness(2) };
                var button = new Button { Content = dot, Template = UI.Bare(), Cursor = Cursors.Hand, Focusable = false, Margin = new Thickness(0, 0, 8, 0), Tag = hex };
                button.Click += (_, _) =>
                {
                    pick(hex);
                    App.Settings.Save();
                    Mark(row, current());
                };
                row.Children.Add(button);
            }
            Mark(row, current());
            stack.Children.Add(row);
            return row;
        }

        static void Mark(WrapPanel row, string current)
        {
            foreach (var b in row.Children.OfType<Button>())
                ((Border)b.Content).BorderBrush = string.Equals((string)b.Tag, current, StringComparison.OrdinalIgnoreCase) ? UI.Text : Brushes.Transparent;
        }

        Row("EDGE GLOW", () => _style.GlowColor, hex => { _style.GlowColor = hex; App.Instance.RefreshNotchGlows(); });
        // The accent is the theme's (Settings → Theme has the rest of the colours).
        Row("ACCENT", () => ThemeManager.ToHex(ThemeManager.Current.Accent), hex =>
        {
            App.Settings.Theme.Colors["accent"] = hex;
            App.Settings.Theme.WindowsAccent = false;
            App.Settings.Save();
            ThemeManager.Refresh(); // everything redraws in the new colour
        });

        var motion = UI.Pill(MotionText(), () => { });
        motion.Margin = new Thickness(0, 12, 0, 0);
        motion.HorizontalAlignment = HorizontalAlignment.Left;
        void UpdateMotionLabel() =>
            ((TextBlock)((StackPanel)((Border)motion.Content).Child).Children[^1]).Text = MotionText();
        _colours.Opened += (_, _) => UpdateMotionLabel();
        motion.Click += (_, _) =>
        {
            _style.Breathing = !_style.Breathing;
            App.Settings.Save();
            App.Instance.RefreshNotchGlows();
            UpdateMotionLabel();
        };
        var popups = UI.Pill(PopupsText(), () => { });
        popups.Margin = new Thickness(8, 12, 0, 0);
        popups.Click += (_, _) =>
        {
            _style.Popups = !_style.Popups;
            App.Settings.Save();
            App.Instance.ApplyBanners(); // without the notch's pop-ups, Windows' banners come back
            ((TextBlock)((StackPanel)((Border)popups.Content).Child).Children[^1]).Text = PopupsText();
        };
        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { motion, popups } });
        var effects = UI.Pill("Glow effects and speed", () => { Collapse(); App.Instance.ShowClockSettings(); });
        effects.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(effects);

        return new Border
        {
            Background = UI.Card,
            BorderBrush = UI.CardEdge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 6, 12),
            Margin = new Thickness(0, 6, 0, 0),
            Child = stack
        };
    }

    string MotionText() => _style.Breathing ? "Motion on" : "Motion off";
    string PopupsText() => _style.Popups ? "Pop-ups: on" : "Pop-ups: off";

    // ---------- opening and closing ----------

    /// <summary>From the hotkey: open Home with the keyboard (Esc or clicking elsewhere closes it), or close it.</summary>
    public void Toggle()
    {
        if (_expanded)
        {
            Collapse();
            return;
        }
        Expand();
        if (_page is AppsPage) FocusAppsSearch();
        else TakeFocus();
    }

    internal void ToggleTab(string tab)
    {
        if (_expanded && (_compact ?? _page)?.Id == tab) Collapse();
        else OpenDockTab(tab);
    }

    internal void OpenDockTab(string tab)
    {
        if (App.Private || !IsVisible) return;
        if (_expanded) ShowTab(tab); else Expand(tab);
        TakeFocus();
    }

    internal void OpenClipboard()
    {
        if (App.Private || !IsVisible) return;
        if (_expanded && _page is ClipboardPage && IsActive) { Collapse(); return; }
        if (_expanded) ShowTab("clipboard"); else Expand("clipboard");
        if (_page is ClipboardPage clips) { TakeFocus(); clips.FocusSearch(); }
    }

    async void PasteSelection()
    {
        var target = _previousForeground;
        var sequence = ClipboardHistory.GetClipboardSequenceNumber();
        Collapse();
        if (target == 0) return;
        // Only paste into the app that yielded focus to this panel. If focus or
        // clipboard contents changed, leave the item copied for a manual paste.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(20);
            if (App.Private || GetForegroundWindow() != target || ClipboardHistory.GetClipboardSequenceNumber() != sequence) return;
            if (new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x0D }.Any(k => (WindowManagement.WmNative.GetAsyncKeyState(k) & 0x8000) != 0)) continue;
            WindowManagement.WmNative.keybd_event(0x11, 0, 0, 0);
            WindowManagement.WmNative.keybd_event(0x56, 0, 0, 0);
            WindowManagement.WmNative.keybd_event(0x56, 0, 2, 0);
            WindowManagement.WmNative.keybd_event(0x11, 0, 2, 0);
            return;
        }
    }

    async void SwitchMode()
    {
        var tab = _page?.Id ?? "home";
        var change = ModeButton.ToggleAsync();
        // A matching palette rebuilds the notch synchronously. Keep this panel on its tab.
        var current = App.Instance.NotchOn(Screen) ?? this;
        if (current != this) current.Expand(tab);
        var warning = await change;
        if (warning == null || !current._expanded) return;
        current._modeWarning = warning;
        current._headDate.Text = warning;
        await Task.Delay(4000);
        if (current._modeWarning != warning) return;
        current._modeWarning = null;
        current._headDate.Text = DateTime.Now.ToString("dddd, d MMM");
    }

    void Expand(string? restoreTab = null)
    {
        if (_expanded || !IsVisible) return;
        _expanded = true;
        _leaveTimer.Stop();
        if (_inPop)
        {
            // Grow straight from the notification into Home.
            _code = null;
            _popClick = null;
            _pop.IsHitTestVisible = false;
            _popTimer?.Stop();
            _inPop = false;
            AnimateTo(PopProgressProperty, 0, 200);
        }
        if (_bar == null) HideGlow();
        else
        {
            ClearFlyout();
            _anchor = _bar.Anchor(restoreTab ?? "home");
        }
        SetSize(true);
        _panel.Visibility = Visibility.Visible;
        ShowTab(restoreTab ?? (_bar == null ? _page?.Id : null) ?? "home");
        _tickTimer.Start();
        AnimateTo(ProgressProperty, 1, _bar != null || restoreTab == null ? 200 : 0);
    }

    void AnimateTo(DependencyProperty property, double target, int milliseconds, Action? finished = null)
    {
        var current = (double)GetValue(property);
        var duration = SystemParameters.ClientAreaAnimation && (_bar == null || App.Settings.ShellMotion) ? milliseconds * Math.Abs(target - current) : 0;
        if (duration < 1)
        {
            BeginAnimation(property, null);
            SetValue(property, target);
            finished?.Invoke();
            return;
        }
        var animation = new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(duration))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (finished != null) animation.Completed += (_, _) => finished();
        BeginAnimation(property, animation);
    }

    void Collapse(bool giveFocusBack = true)
    {
        if (!_expanded) return;
        if (_tabDraft != null) EndTabEdit();
        _expanded = false;
        _bar?.SelectPanel(null);
        _hoverTimer.Stop();
        _leaveTimer.Stop();
        _tickTimer.Stop();
        _colours.IsOpen = false;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(this, null);
        if (hwnd != IntPtr.Zero) Native.MakeNonActivating(hwnd);
        if (giveFocusBack && GetForegroundWindow() == hwnd && _previousForeground != IntPtr.Zero)
            Native.SetForegroundWindow(_previousForeground);
        _previousForeground = IntPtr.Zero;
        AnimateTo(ProgressProperty, 0, 155, () =>
        {
            if (_expanded) return;
            _panel.Visibility = Visibility.Collapsed;
            ClearFlyout();
            SetSize(false);
            RefreshGlow();
        });
    }

    // ---------- a tray app's own menu ----------

    bool _appMenu;
    uint _appMenuPid;
    DateTime _appMenuSince;
    DispatcherTimer? _appMenuWatch;

    /// <summary>
    /// A tray app (Background apps tab) is about to show its menu. Many of those menus aren't
    /// "always on top", so they'd open behind the panel: drop below them and stay open while the menu is up.
    /// </summary>
    void BeginAppMenu(IntPtr owner)
    {
        WindowManagement.WmNative.GetWindowThreadProcessId(owner, out _appMenuPid);
        _appMenu = true;
        _appMenuSince = DateTime.UtcNow;
        _leaveTimer.Stop();
        Topmost = false;
        _appMenuWatch ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Normal, (_, _) => WatchAppMenu(), Dispatcher);
        _appMenuWatch.Start();
    }

    void WatchAppMenu()
    {
        var foreground = WindowManagement.WmNative.GetForegroundWindow();
        if (foreground == new WindowInteropHelper(this).Handle)
        {
            EndAppMenu(); // the menu closed and you're back in the panel
            return;
        }
        WindowManagement.WmNative.GetWindowThreadProcessId(foreground, out var pid);
        var opened = pid == _appMenuPid && IsAppWindow(foreground);
        var waited = DateTime.UtcNow - _appMenuSince;
        // The menu is still up (or the app is still getting to it).
        if (!opened && waited < TimeSpan.FromMinutes(2) && (MenuShowing(_appMenuPid) || waited < TimeSpan.FromSeconds(1.5))) return;
        EndAppMenu();
        // The app opened its window, or you clicked away from the menu: get out of the way.
        if (opened || !IsMouseOver) Collapse(giveFocusBack: false);
    }

    void EndAppMenu()
    {
        if (!_appMenu) return;
        _appMenu = false;
        _appMenuWatch?.Stop();
        Topmost = true;
    }

    /// <summary>A normal app window, as opposed to a menu, popup or an app's hidden helper window.</summary>
    bool IsAppWindow(IntPtr hwnd)
    {
        if (_context.Shell.Tasks.GroupedWindows?.OfType<ManagedShell.WindowsTasks.ApplicationWindow>().Any(w => w.Handle == hwnd) == true) return true;
        if (!WindowManagement.WmNative.IsWindowVisible(hwnd)) return false;
        var style = WindowManagement.WmNative.GetWindowLongPtr(hwnd, -16 /* GWL_STYLE */).ToInt64();
        var exStyle = WindowManagement.WmNative.GetWindowLongPtr(hwnd, WindowManagement.WmNative.GWL_EXSTYLE).ToInt64();
        const long WS_CAPTION = 0x00C00000;
        return (style & WS_CAPTION) == WS_CAPTION && (exStyle & WindowManagement.WmNative.WS_EX_TOOLWINDOW) == 0;
    }

    /// <summary>Whether the app has a menu on screen: a visible, always-on-top popup window of its own.</summary>
    static bool MenuShowing(uint pid)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            if (!WindowManagement.WmNative.IsWindowVisible(hwnd)) return true;
            WindowManagement.WmNative.GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid) return true;
            var style = WindowManagement.WmNative.GetWindowLongPtr(hwnd, -16).ToInt64();
            var exStyle = WindowManagement.WmNative.GetWindowLongPtr(hwnd, WindowManagement.WmNative.GWL_EXSTYLE).ToInt64();
            const long WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x8;
            if ((style & WS_POPUP) == 0 || (exStyle & WS_EX_TOPMOST) == 0) return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    /// <summary>Typing in the panel: take the keyboard (and give it back to your app when the panel closes).</summary>
    void TakeFocus()
    {
        if (!_expanded || !IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.AllowActivation(hwnd);
        var foreground = GetForegroundWindow();
        if (foreground == hwnd) return;
        _previousForeground = foreground;
        WindowManagement.WmNative.Activate(hwnd);
    }

    /// <summary>Sizes the window for the open panel (big), a notification, or the small notch.</summary>
    void SetSize(bool big)
    {
        _winW = _bar?.Width ?? (big ? BigW : _inPop ? PopW : Face.Width) + 2 * Ear + 2 * Room;
        _winH = _bar == null ? (big ? BigH : _inPop ? PopH : Face.Height) + Room :
            _bar.Height + (big ? _compact == null ? BigH : _flyout.Height : _inPop ? PopH : 0);
        Width = _winW;
        Height = _winH;
        _canvas.Width = _winW;
        _canvas.Height = _winH;
        _body.Width = _winW;
        _body.Height = _winH - (_bar?.Height ?? 0);
        Canvas.SetLeft(_small, (_winW - Face.Width) / 2);
        _pop.Width = PopW;
        _pop.Height = PopH;
        var popLeft = _bar == null ? (_winW - PopW) / 2 : PanelLeft(_winW, _anchor, PopW);
        Canvas.SetLeft(_pop, popLeft);
        _popClipOrigin.X = -popLeft;
        var panelLeft = _bar == null ? (_winW - BigW) / 2 : PanelLeft(_winW, _anchor, _compact == null ? BigW : _flyout.Width);
        Canvas.SetLeft(_compact == null ? _panel : _flyout, panelLeft);
        _clipOrigin.X = -panelLeft;
        Place();
        Layout();
    }

    /// <summary>Top centre of its monitor, in physical pixels (the window is per-monitor DPI aware).</summary>
    public void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var scale = WindowManagement.WmNative.ScaleFor(Screen.HMonitor);
        var b = Screen.Bounds;
        var w = (int)Math.Round(_winW * scale);
        var h = (int)Math.Round(_winH * scale);
        for (var i = 0; i < 2; i++)
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, (int)(b.Left + (b.Width - w) / 2), (int)b.Top, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        if (_glowWin.IsVisible) PlaceGlow();
    }

    /// <summary>Shell uses a narrow strip along the lower edge. Classic uses the clock outline.</summary>
    void PlaceGlow()
    {
        var scale = WindowManagement.WmNative.ScaleFor(Screen.HMonitor);
        var b = Screen.Bounds;
        var width = _bar?.Width ?? Face.Width + 2 * Ear + 2 * Room;
        var height = _bar == null ? Face.Height + Room :
            2 * GlowStrip.PaddingY + (_drawerOpen && !_expanded ? _drawerDepth : Math.Max(0, _winH - _bar.Height));
        var y = b.Top + (_bar == null ? 0 : (int)Math.Round((_bar.Height - GlowStrip.PaddingY) * scale));
        var w = (int)Math.Round(width * scale);
        var h = (int)Math.Round(height * scale);
        for (var i = 0; i < 2; i++)
            _glowWin.PlaceOver((int)(b.Left + (b.Width - w) / 2), (int)y, w, h, width, height);
    }

    /// <summary>Draws the shape for the current <see cref="Progress"/>, between the small notch and the open panel.</summary>
    void Layout()
    {
        if (_winW <= 0) return;
        var p = Progress;
        var m = PopProgress;
        if (_bar != null) { LayoutBar(p, m); return; }
        // Small → (a notification's size) → the open panel
        var w0 = Face.Width + (PopW - Face.Width) * m;
        var h0 = Face.Height + (PopH - Face.Height) * m;
        var r0 = Face.Radius + (PopR - Face.Radius) * Math.Clamp(m, 0, 1);
        var w = w0 + (BigW - w0) * p;
        var h = h0 + (BigH - h0) * p;
        var r = r0 + (BigR - r0) * Math.Clamp(p, 0, 1);
        var left = (_winW - (w + 2 * Ear)) / 2;

        _outline.Resize(left, w, h, Ear, r);

        _small.Opacity = Math.Clamp(1 - p * 4, 0, 1) * Math.Clamp(1 - m * 3, 0, 1);

        _pop.Opacity = Math.Clamp((m - 0.45) / 0.45, 0, 1) * Math.Clamp(1 - p * 4, 0, 1);
        _panel.Opacity = Math.Clamp((p - 0.45) / 0.45, 0, 1);
    }

    bool _drawerOpen;
    double _drawerDepth;

    internal void DrawerContour(double x, double width, double height, double ear, double radius)
    {
        if (_bar != null && _drawerOpen && !_expanded)
            _glowWin.SetContour(_bar.Width, x, width, height, ear, radius);
    }

    /// <summary>Keep Shell visible above its drawer. The classic notch steps aside.</summary>
    public void SetDrawerOpen(bool open, double depth = 0)
    {
        _drawerDepth = depth;
        _drawerOpen = open;
        if (_bar != null && open) { _hoverTimer.Stop(); Collapse(false); EndPop(false); }
        if (_bar != null && !open) Layout();
        UpdateVisibility();
    }

    internal void RefreshPrivacy()
    {
        UpdateVisibility();
        if (App.SensitiveHidden)
        {
            _colours.IsOpen = false;
            _popTitle.Text = _popBody.Text = "";
            _popIcon.Source = null;
            _popClick = null;
        }
        else UpdateSide();
    }

    void UpdateVisibility()
    {
        var covered = App.SensitiveHidden || _bar == null && _drawerOpen || App.Settings.Island.HideFullscreen && App.Fullscreen?.IsCovered(Screen.HMonitor) == true;
        Visibility = covered ? Visibility.Hidden : Visibility.Visible;
        if (covered)
        {
            ShellSidebar.Dismiss(Screen);
            var wasPop = _inPop;
            EndPop(animate: false);
            if (wasPop) SetSize(false);
            Collapse(giveFocusBack: false);
            HideGlow();
        }
        else if (!_expanded) RefreshGlow();
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) e.Cancel = true; // Alt+F4 can't close it
        base.OnClosing(e);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
}
