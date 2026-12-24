using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ConfigPad;

public partial class MainWindow : Window
{
    readonly Engine _engine;
    readonly string _file = Store.DefaultPath;
    readonly Store _store;
    readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(400) };
    Part _selected = new(Ctl.A);
    IReadOnlyList<PadInfo>? _pads;
    PadInfo? _pad;
    bool _ps, _filling;
    long _switchedAt = -2000;
    string? _saveError;

    Profile P => _store.Current;

    public MainWindow(string[] args)
    {
#if DEBUG
        if (args is ["--shot", ..]) _file = Path.GetFullPath(args[1]);
#endif
        _store = Store.Load(_file);
        _engine = new(new Hider(new HidHideDriver(), Path.Combine(Path.GetDirectoryName(_file)!, "hidden.json"), HidHideDriver.AppPath));
        _ps = _store.PlayStationLook ?? false;
        InitializeComponent();

        foreach (var part in Part.All) List.Items.Add(new ListBoxItem { DataContext = part });
        List.SelectionChanged += (_, _) => { if (!_filling && List.SelectedItem is ListBoxItem { DataContext: Part p }) Pick(p); };
        Pad.Picked += Pick;

        PadBox.SelectionChanged += (_, _) => { if (!_filling && PadBox.SelectedItem is ComboBoxItem { Tag: uint id }) _engine.Use(id); };
        LayoutBox.SelectionChanged += (_, _) =>
        {
            if (_filling || LayoutBox.SelectedIndex < 0) return;
            UseLayout(LayoutBox.SelectedIndex);
            Edited();
        };
        SaveAs.Click += (_, _) =>
        {
            if (Ask("Save as new layout", "Label for this layout", "Save", "") is not { } name) return;
            _store.Profiles.Add(P.Clone(name));
            UseLayout(_store.Profiles.Count - 1);
            FillLayouts();
            Edited();
        };
        Rename.Click += (_, _) =>
        {
            if (Ask("Rename layout", "Label for this layout", "Rename", P.Name) is not { } name) return;
            P.Name = name;
            FillLayouts();
            Edited();
        };
        Delete.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"Delete the layout \"{P.Name}\"? This can't be undone.", "Delete layout",
                MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            _store.DeleteSelected();
            FillLayouts();
            Edited();
        };
        ResetAll.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"Clear every change in \"{P.Name}\"?", "Put everything back to normal",
                MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            foreach (var part in Part.All) part.Reset(P);
            Edited();
        };
        XboxLook.Click += (_, _) => SetLook(false);
        PsLook.Click += (_, _) => SetLook(true);
        Power.Checked += (_, _) => Switch(true);
        Power.Unchecked += (_, _) => Switch(false);
        Help.Click += (_, _) => Open(_engine.DriverMissing
            ? "https://github.com/nefarius/ViGEmBus/releases/latest"
            : "https://github.com/nefarius/HidHide/releases/latest");

        _tick.Tick += (_, _) => Tick();
        _save.Tick += (_, _) => { _save.Stop(); Save(); };
        Closed += (_, _) => { _tick.Stop(); _save.Stop(); Save(); _engine.Dispose(); };

        Push();
        FillLayouts();
        Refresh();
        _tick.Start();
#if DEBUG
        if (args is ["--shot", ..]) Shoot(args);
#endif
    }

    // ---- state ----

    void Pick(Part p) { _selected = p; Refresh(); }

    /// <summary>Picks a layout for the controller on screen; other controllers keep theirs.</summary>
    void UseLayout(int index)
    {
        _store.Selected = index;
        if (_pad != null) _store.Pads[_pad.Key] = index;
    }

    void Push()
    {
        _engine.Profile = P;
        _engine.SetLayouts(_store.Pads.Select(x => KeyValuePair.Create(x.Key, _store.Profiles[x.Value])));
    }

    void Edited()
    {
        Push();
        SaveSoon();
        ShowShared();
        Refresh();
    }

    void SaveSoon() { _save.Stop(); _save.Start(); }

    /// <summary>Two controllers on one layout change together, which is a surprise unless said.</summary>
    void ShowShared()
    {
        var others = _pad == null || _pads == null ? []
            : _pads.Where(p => p.Id != _pad.Id && _store.Pads.TryGetValue(p.Key, out var i) && i == _store.Selected).Select(Label).ToList();
        Shared.Text = others.Count == 0 ? "" : $"{string.Join(" and ", others)} also uses this layout. Choose Save as new to change only this controller.";
        Shared.Visibility = others.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    string Label(PadInfo p)
    {
        var twins = _pads!.Where(x => x.Name == p.Name).ToList();
        return twins.Count > 1 ? $"{p.Name} {twins.IndexOf(p) + 1}" : p.Name;
    }

    void Save()
    {
        try { _store.Save(_file); _saveError = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { _saveError = "Your changes work now but could not be saved: " + e.Message; }
    }

    void SetLook(bool ps)
    {
        _ps = ps;
        _store.PlayStationLook = ps;
        Edited();
    }

    void Switch(bool on)
    {
        if (_filling) return;
        _engine.On = on;
        _switchedAt = Environment.TickCount64;
    }

    void Tick()
    {
        var input = Mapper.Shown(P, _engine.Input);
        Pad.Live(input);

        if (!ReferenceEquals(_pads, _engine.Pads) || _pad != _engine.Current)
        {
            _pads = _engine.Pads;
            _pad = _engine.Current;
            if (_store.Meet(_pads)) SaveSoon();
            if (_pad != null && _store.Pads.TryGetValue(_pad.Key, out var layout)) _store.Selected = layout;
            if (_store.PlayStationLook == null && _pad != null) _ps = _pad.PlayStation;
            FillPads();
            FillLayouts();
            Push();
            ShowShared();
            Refresh();
        }

        foreach (ListBoxItem row in List.Items)
        {
            var on = ((Part)row.DataContext).IsPressed(input) ? "on" : null;
            if (!Equals(row.Tag, on)) row.Tag = on;
        }

        // Creating the virtual pad takes a moment; don't flick the switch back meanwhile.
        if (_engine.Error != null || Environment.TickCount64 > _switchedAt + 2000)
        {
            _filling = true;
            Power.IsChecked = _engine.On;
            _filling = false;
        }
        var status = _engine.Error ?? _saveError ?? (_pad, _engine.On) switch
        {
            (null, _) => "No controller found. Plug one in or pair it over Bluetooth. You can edit the layout while you wait.",
            ({ Guessed: true }, false) => "This pad's buttons are a best guess. Press each one and check that the right control lights up.",
            (_, false) => "Click a control to change it. Pressing your pad only lights it up here. Turn remapping on when you want games to use this layout.",
            _ => _engine.Hiding switch
            {
                Hiding.Hidden => "Games now see only the virtual Xbox pad with this layout. If a game was already open, restart it. Keep ConfigPad open while you play.",
                Hiding.Failed => "Remapping is on, but your real pad could not be hidden, so games may still read it. " + _engine.HidingError,
                _ => "Remapping is on, but games can still read your real pad too, so a disabled stick or a changed button can leak through. HidHide is a free driver that stops this. Install it, then restart the game.",
            },
        };
        if (Status.Text != status) Status.Text = status;
        var needsVirtualPad = _engine.DriverMissing;
        var helpText = needsVirtualPad ? "Get the ViGEmBus driver" : "Get HidHide";
        if (!helpText.Equals(Help.Content)) Help.Content = helpText;
        var help = needsVirtualPad || _engine.On && _pad != null && _engine.Hiding == Hiding.NoDriver ? Visibility.Visible : Visibility.Hidden;
        if (Help.Visibility != help) Help.Visibility = help;
    }

    // ---- lists ----

    void FillPads()
    {
        _filling = true;
        PadBox.Items.Clear();
        foreach (var p in _pads!)
        {
            PadBox.Items.Add(new ComboBoxItem { Tag = p.Id, Content = Label(p) });
            if (p.Id == _pad?.Id) PadBox.SelectedIndex = PadBox.Items.Count - 1;
        }
        if (PadBox.Items.Count == 0) { PadBox.Items.Add("No controller found"); PadBox.SelectedIndex = 0; }
        PadBox.IsEnabled = _pads.Count > 0;
        _filling = false;
    }

    void FillLayouts()
    {
        _filling = true;
        LayoutBox.Items.Clear();
        foreach (var p in _store.Profiles) LayoutBox.Items.Add(new ComboBoxItem { Content = p.Name });
        LayoutBox.SelectedIndex = _store.Selected;
        Delete.IsEnabled = _store.Profiles.Count > 1;
        _filling = false;
    }

    void Refresh()
    {
        XboxLook.Tag = _ps ? null : "on";
        PsLook.Tag = _ps ? "on" : null;
        _filling = true;
        foreach (ListBoxItem row in List.Items)
        {
            var part = (Part)row.DataContext;
            row.Content = RowContent(part);
            System.Windows.Automation.AutomationProperties.SetName(row, $"{part.Normal(_ps)}, game gets {part.Now(P, _ps)}");
            if (part == _selected) { List.SelectedItem = row; List.ScrollIntoView(row); }
        }
        _filling = false;
        ResetAll.IsEnabled = Part.All.Any(p => p.IsChanged(P));
        Pad.Show(P, _ps, _selected);
        BuildEditor();
    }

    UIElement RowContent(Part part)
    {
        var now = new TextBlock { Text = part.Now(P, _ps) };
        FrameworkElement right = now;
        if (part.IsChanged(P))
            right = new Border { Background = Res("ChangedFill"), CornerRadius = new(4), Padding = new(6, 1, 6, 1), Margin = new(0, 0, -6, 0), Child = now };
        else now.Foreground = Res("Muted");
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel { Children = { right, new TextBlock { Text = part.Normal(_ps), VerticalAlignment = VerticalAlignment.Center } } };
    }

    // ---- editor ----

    void BuildEditor()
    {
        Editor.Children.Clear();
        var part = _selected;
        string normal = part.Normal(_ps);
        Editor.Children.Add(new TextBlock { Text = normal, FontSize = 26, Margin = new(0, 0, 0, 4) });
        string says = !part.IsChanged(P) ? "Works as normal. Pick what it should do instead."
            : part.IsOff(P) ? "Disabled. The game gets nothing from it."
            : part.Now(P, _ps) == normal ? "Still the " + normal.ToLowerInvariant() + ", with adjusted movement."
            : $"Normally sends {Mid(normal)}. The game now gets {Mid(part.Now(P, _ps))}.";
        Editor.Children.Add(Para(says));

        if (part.IsStick) StickEditor(part); else ButtonEditor(part.Button);

        if (part.IsChanged(P))
            Editor.Children.Add(Choice($"Put {(part.IsStick ? "it" : normal)} back to normal", false, () => { part.Reset(P); Edited(); }, new(0, 14, 0, 0)));
    }

    /// <summary>"Left stick" reads "left stick" inside a sentence, but A, L1 and D-pad stay as they are.</summary>
    static string Mid(string s) => s.StartsWith("Left") || s.StartsWith("Right") ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    void ButtonEditor(Ctl c)
    {
        Editor.Children.Add(Choice("Disable", P[c] == Ctl.Off, () => { P[c] = Ctl.Off; Edited(); }, new(0, 0, 0, 4)));

        var twin = P[c];
        if (twin is not Ctl.Off && twin != c && twin <= Ctl.Right && P[twin] == twin)
        {
            string a = Names.Of(c, _ps), b = Names.Of(twin, _ps);
            var box = new StackPanel();
            box.Children.Add(new TextBlock { Text = $"{b} still sends {b} too, and nothing may be left to send {a}.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) });
            box.Children.Add(Choice($"Swap: make {b} send {a}", false, () => { P[twin] = c; Edited(); }, new(0)));
            Editor.Children.Add(new Border { Background = Res("Hover"), CornerRadius = new(6), Padding = new(12), Margin = new(0, 6, 0, 4), Child = box });
        }

        Group("Main buttons", c, Ctl.A, Ctl.B, Ctl.X, Ctl.Y);
        Group("D-pad", c, Ctl.Up, Ctl.Down, Ctl.Left, Ctl.Right);
        Group("Shoulders and triggers", c, Ctl.LB, Ctl.RB, Ctl.LT, Ctl.RT);
        Group("Menu and stick clicks", c, Ctl.Back, Ctl.Start, Ctl.Guide, Ctl.L3, Ctl.R3);
        Group("Push the left stick", c, Ctl.LsUp, Ctl.LsDown, Ctl.LsLeft, Ctl.LsRight);
        Group("Push the right stick", c, Ctl.RsUp, Ctl.RsDown, Ctl.RsLeft, Ctl.RsRight);

        if (c is < Ctl.Up or > Ctl.Right) return;
        Heading("Make the whole D-pad act as");
        var wrap = new WrapPanel();
        Ctl[] pad = [Ctl.Up, Ctl.Down, Ctl.Left, Ctl.Right];
        foreach (var (name, first) in new[] { ("Left stick", Ctl.LsUp), ("Right stick", Ctl.RsUp), ("D-pad", Ctl.Up) })
            wrap.Children.Add(Choice(name, pad.Select((d, i) => P[d] == first + i).All(x => x), () =>
            {
                for (int i = 0; i < 4; i++) P[pad[i]] = first + i;
                Edited();
            }));
        Editor.Children.Add(wrap);
    }

    void Group(string title, Ctl input, params Ctl[] targets)
    {
        Heading(title);
        var wrap = new WrapPanel();
        foreach (var t in targets)
        {
            string label = t >= Ctl.LsUp ? Names.Short(t, _ps)[1..] : Names.Short(t, _ps);
            var b = Choice(label, P[input] == t, () => { P[input] = t; Edited(); });
            b.ToolTip = Names.Of(t, _ps);
            System.Windows.Automation.AutomationProperties.SetName(b, Names.Of(t, _ps));
            wrap.Children.Add(b);
        }
        Editor.Children.Add(wrap);
    }

    void StickEditor(Part part)
    {
        var m = part.Map(P);
        Heading("Act as");
        var wrap = new WrapPanel();
        foreach (var to in Enum.GetValues<StickTo>())
            wrap.Children.Add(Choice(to == StickTo.Off ? "Disable" : Names.Of(to, _ps), m.To == to, () => { m.To = to; Edited(); }));
        Editor.Children.Add(wrap);
        if (m.To == StickTo.Off) return;

        Heading("Direction");
        var flips = new WrapPanel();
        flips.Children.Add(Choice("Flip up and down", m.InvertY, () => { m.InvertY = !m.InvertY; Edited(); }));
        flips.Children.Add(Choice("Flip left and right", m.InvertX, () => { m.InvertX = !m.InvertX; Edited(); }));
        Editor.Children.Add(flips);

        if (m.To is StickTo.LeftStick or StickTo.RightStick)
            Slider("Dead zone", "Ignores small movement. Raise it if the stick drifts.", m.DeadZone, 0, 0.5, v => m.DeadZone = v);
        else
            Slider("Push needed", "How far to push before it counts as a press.", m.PressAt, 0.15, 0.95, v => m.PressAt = v);
    }

    void Slider(string title, string about, double value, double min, double max, Action<double> set)
    {
        Heading(title);
        Editor.Children.Add(Para(about));
        var number = new TextBlock { Text = $"{value:P0}", Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(number, Dock.Right);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Foreground = Res("Ink"), TickFrequency = 0.01, IsSnapToTickEnabled = true, SmallChange = 0.01, LargeChange = 0.05 };
        System.Windows.Automation.AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, e) =>
        {
            set(e.NewValue);
            number.Text = $"{e.NewValue:P0}";
            // Rebuilding the editor here would drop the drag, so apply without a full refresh.
            Push();
            SaveSoon();
        };
        slider.LostMouseCapture += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Editor.Children.Add(new DockPanel { Children = { number, slider } });
    }

    void Heading(string s) => Editor.Children.Add(new TextBlock { Text = s, Foreground = Res("Muted"), FontSize = 13, Margin = new(0, 12, 0, 6) });
    TextBlock Para(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new(0, 0, 0, 10) };
    Brush Res(string key) => (Brush)FindResource(key);

    Button Choice(string text, bool on, Action click, Thickness? margin = null)
    {
        var b = new Button { Content = text, Tag = on ? "on" : null, Style = (Style)FindResource("Choice"), HorizontalAlignment = HorizontalAlignment.Left };
        if (margin is { } m) b.Margin = m;
        b.Click += (_, _) => click();
        return b;
    }

    // ---- dialogs ----

    Window Dialog(string title, StackPanel body) => new()
    {
        Title = title, Owner = this, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = Res("Panel"),
        Foreground = Res("Ink"), FontFamily = FontFamily, FontSize = 14, Content = body,
    };

    string? Ask(string title, string label, string action, string value)
    {
        var box = new TextBox { Text = value, MaxLength = 40, Margin = new(0, 6, 0, 16) };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        var ok = Choice(action, true, () => { });
        var cancel = Choice("Cancel", false, () => { });
        ok.IsDefault = cancel.IsCancel = true;
        ok.IsEnabled = value.Trim() != "";
        box.TextChanged += (_, _) => ok.IsEnabled = box.Text.Trim() != "";
        var d = Dialog(title, new StackPanel
        {
            Margin = new(20),
            Children = { new TextBlock { Text = label }, box, new StackPanel { Orientation = Orientation.Horizontal, Children = { ok, cancel } } },
        });
        ok.Click += (_, _) => d.DialogResult = true;
        d.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return d.ShowDialog() == true ? box.Text.Trim() : null;
    }

    static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

#if DEBUG
    // --shot <mappings file> <png> [selected index]: renders the window for checking, then exits.
    async void Shoot(string[] a)
    {
        if (a.Length > 3) { Pick(Part.All[int.Parse(a[3])]); }
        await Task.Delay(2500);
        var root = (FrameworkElement)Content;
        var bmp = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using (var f = File.Create(a[2])) png.Save(f);
        Close();
    }
#endif
}
