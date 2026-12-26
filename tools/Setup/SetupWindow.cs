using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FamilyForge.Setup
{
    /// <summary>
    /// The setup window, built in code (no XAML) so the exe stays one file. Three steps:
    /// 1 Revit versions, 2 AI provider (one must be chosen and pass its check), 3 Install.
    /// </summary>
    public sealed class SetupWindow : Window
    {
        // FamilyForge colours
        static readonly Brush Bg = Hex("#0D0E11"), PanelB = Hex("#17181C"), LineB = Hex("#2A2C33"), Text = Hex("#E8E6E1"),
            Muted = Hex("#8B8F98"), Gold = Hex("#C9A96E"), GoldDark = Hex("#1A1A1A"), Good = Hex("#7FC48A"), Bad = Hex("#E07A6A");
        static readonly Version SetupVersion = typeof(SetupWindow).Assembly.GetName().Version;
        static readonly string SetupVersionLabel = ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(SetupWindow).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute)))?.InformationalVersion?.Split('+')[0] ?? SetupVersion.ToString(3);
        const string CreatorCredit = "Created by TYRO";

        int _step = 1;
        readonly List<string> _years;
        readonly List<string> _upgradeYears;
        bool IsUpdate => _upgradeYears.Count > 0;
        readonly Dictionary<string, CheckBox> _yearBoxes = new Dictionary<string, CheckBox>();
        readonly Dictionary<string, RadioButton> _radios = new Dictionary<string, RadioButton>();
        readonly Dictionary<string, TextBlock> _status = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, PasswordBox> _keys = new Dictionary<string, PasswordBox>();
        readonly Dictionary<string, CheckResult> _checks = new Dictionary<string, CheckResult>();
        readonly Border[] _dots = new Border[3];
        readonly TextBlock[] _dotLabels = new TextBlock[3];
        Grid _body;
        Button _next, _back, _cancel, _uninstall;
        bool _installed, _checking;
        readonly Dictionary<string, Button> _actions = new Dictionary<string, Button>();

        public SetupWindow()
        {
            Title = "FamilyForge setup";
            Width = 640; Height = 560; ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Bg; Foreground = Text; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            BorderBrush = LineB; BorderThickness = new Thickness(1);
            try { using (var z = SetupCore.OpenPayload()) _years = SetupCore.PayloadYears(z); }
            catch (Exception e) { _years = new List<string>(); Loaded += (s, a) => { MessageBox.Show(this, e.Message, "FamilyForge setup", MessageBoxButton.OK, MessageBoxImage.Error); Close(); }; }
            _upgradeYears = SetupCore.UpgradeYears(_years, SetupVersion);
            if (IsUpdate) Title = "FamilyForge update";
            Content = Build();
            ShowStep();
        }

        // ---------------------------------------------------------------- layout

        UIElement Build()
        {
            var root = new DockPanel();

            // header (drag to move)
            var head = new Grid { Background = PanelB, Height = 112 };
            head.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 22, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            brand.Children.Add(Logo());
            var names = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = "F A M I L Y F O R G E", Foreground = Text, FontSize = 15, FontWeight = FontWeights.SemiBold });
            names.Children.Add(new TextBlock { Text = "AI family creator for Autodesk Revit", Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
            brand.Children.Add(names);
            head.Children.Add(brand);
            var close = new Button { Content = "✕", Width = 40, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Style = FlatButton(Brushes.Transparent, Muted, Hex("#2A2C33")) };
            close.Click += (s, e) => Close();
            head.Children.Add(close);
            if (!IsUpdate) head.Children.Add(Stepper());
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // footer
            var foot = new Grid { Height = 64, Background = PanelB };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition());
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _uninstall = Ghost("Uninstall FamilyForge");
            _uninstall.Margin = new Thickness(28, 0, 0, 0);
            _uninstall.VerticalAlignment = VerticalAlignment.Center;
            _uninstall.Click += (s, e) => Uninstall();
            foot.Children.Add(_uninstall);
            var tag = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            tag.Children.Add(new TextBlock { Text = CreatorCredit, Foreground = Gold, FontWeight = FontWeights.SemiBold, FontSize = 12 });
            tag.Children.Add(new TextBlock { Text = "   v" + SetupVersionLabel, Foreground = Muted, FontSize = 12 });
            Grid.SetColumn(tag, 1);
            foot.Children.Add(tag);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
            _cancel = Ghost("Cancel"); _cancel.Click += (s, e) => Close();
            _back = Ghost("Back"); _back.Click += (s, e) => { if (_step > 1) { _step--; ShowStep(); } };
            _next = GoldButton("Next"); _next.Click += async (s, e) => await NextAsync();
            buttons.Children.Add(_cancel); buttons.Children.Add(_back); buttons.Children.Add(_next);
            Grid.SetColumn(buttons, 2);
            foot.Children.Add(buttons);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(new Border { Height = 1, Background = LineB });   // divider above footer is drawn by body margin

            _body = new Grid { Margin = new Thickness(28, 20, 28, 12) };
            root.Children.Add(_body);
            return root;
        }

        UIElement Logo()
        {
            var c = new Canvas { Width = 34, Height = 34 };
            var hex = new Polygon { Stroke = Gold, StrokeThickness = 2, Points = new PointCollection { new Point(17, 2), new Point(31, 10), new Point(31, 24), new Point(17, 32), new Point(3, 24), new Point(3, 10) } };
            var inner = new Polyline { Stroke = Gold, StrokeThickness = 2, Points = new PointCollection { new Point(3, 10), new Point(17, 18), new Point(31, 10) } };
            var mid = new Line { X1 = 17, Y1 = 18, X2 = 17, Y2 = 32, Stroke = Gold, StrokeThickness = 2 };
            c.Children.Add(hex); c.Children.Add(inner); c.Children.Add(mid);
            return c;
        }

        UIElement Stepper()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(28, 0, 0, 14) };
            string[] labels = { "Revit", "AI provider", "Install" };
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) row.Children.Add(new Border { Width = 40, Height = 1, Background = LineB, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                _dots[i] = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                _dotLabels[i] = new TextBlock { Text = labels[i], Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
                row.Children.Add(_dots[i]); row.Children.Add(_dotLabels[i]);
            }
            return row;
        }

        void ShowStep()
        {
            for (int i = 0; !IsUpdate && i < 3; i++)
            {
                bool on = i + 1 == _step, done = i + 1 < _step;
                _dots[i].Background = on ? Gold : done ? Hex("#3A3424") : Brushes.Transparent;
                _dots[i].BorderBrush = on || done ? Gold : LineB;
                ((TextBlock)_dots[i].Child).Foreground = on ? GoldDark : done ? Gold : Muted;
                _dotLabels[i].Foreground = on ? Text : Muted;
            }
            _body.Children.Clear();
            _body.Children.Add(IsUpdate || _step == 3 ? InstallPage() : _step == 1 ? RevitPage() : AiPage());
            _uninstall.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
            _back.Visibility = _step > 1 && !_installed ? Visibility.Visible : Visibility.Collapsed;
            _next.Content = _installed ? "Finish" : IsUpdate ? "Update" : _step == 3 ? "Install" : "Next";
            UpdateNext();
        }

        // ---------------------------------------------------------------- step 1: Revit versions

        UIElement RevitPage()
        {
            var p = new StackPanel();
            p.Children.Add(H("Which Revit versions?"));
            p.Children.Add(Sub("The Revit versions found on this PC are ticked."));
            var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            foreach (var y in _years)
            {
                bool found = SetupCore.RevitFound(y), has = SetupCore.FamilyForgeInstalled(y);
                var installed = SetupCore.InstalledVersion(y);
                bool newer = installed != null && !SetupCore.CanReplaceInstalled(y, installed, SetupVersion);
                if (!_yearBoxes.TryGetValue(y, out var cb))
                {
                    cb = new CheckBox { IsChecked = found && !newer, IsEnabled = !newer, Style = CheckStyle() };
                    cb.Checked += (s, e) => UpdateNext(); cb.Unchecked += (s, e) => UpdateNext();
                    _yearBoxes[y] = cb;
                }
                (cb.Parent as Panel)?.Children.Remove(cb);
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cb.Content = new TextBlock { Text = "Revit " + y, Foreground = Text, FontSize = 14, Margin = new Thickness(10, 0, 0, 0) };
                g.Children.Add(cb);
                var st = new TextBlock { Text = installed != null ? $"FamilyForge v{installed.ToString(3)} installed" : has ? "FamilyForge installed" : found ? "found" : "not found", Foreground = has ? Gold : found ? Good : Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(st, 1); g.Children.Add(st);
                list.Children.Add(Card(g, new Thickness(14, 10, 14, 10)));
            }
            p.Children.Add(list);
            if (SetupCore.RevitRunning()) p.Children.Add(Warn("Revit is running. Close it before you install or uninstall."));
            return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        // ---------------------------------------------------------------- step 2: AI provider

        UIElement AiPage()
        {
            var p = new StackPanel();
            p.Children.Add(H("Which AI should FamilyForge use?"));
            p.Children.Add(Sub("Choose one provider. Setup can install its CLI from the provider and open sign-in."));
            var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var pr in Provider.All)
            {
                if (!_radios.TryGetValue(pr.Kind, out var rb))
                {
                    rb = new RadioButton { GroupName = "ai", Style = RadioStyle() };
                    var k = pr;
                    rb.Checked += async (s, e) => { UpdateNext(); if (!_checking && !k.IsKey && !_checks.ContainsKey(k.Kind)) await CheckAsync(k); };
                    _radios[pr.Kind] = rb;
                    _status[pr.Kind] = new TextBlock { Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(26, 4, 0, 0) };
                    if (pr.IsKey)
                    {
                        var pb = new PasswordBox { Height = 28, Background = Bg, Foreground = Text, BorderBrush = LineB, CaretBrush = Text, Padding = new Thickness(6, 4, 6, 4), ToolTip = pr.KeyHint };
                        pb.PasswordChanged += (s, e) => { _checks.Remove(k.Kind); _status[k.Kind].Text = ""; rb.IsChecked = true; UpdateNext(); };
                        _keys[pr.Kind] = pb;
                    }
                }
                foreach (var el in new FrameworkElement[] { rb, _status[pr.Kind], _keys.TryGetValue(pr.Kind, out var kb) ? kb : null }) if (el != null) (el.Parent as Panel)?.Children.Remove(el);

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel();
                rb.Content = new StackPanel
                {
                    Margin = new Thickness(10, 0, 0, 0),
                    Children = { new TextBlock { Text = pr.Title, Foreground = Text, FontSize = 14 }, new TextBlock { Text = pr.Note, Foreground = Muted, FontSize = 11.5 } }
                };
                left.Children.Add(rb);
                if (pr.IsKey) { var kb2 = _keys[pr.Kind]; kb2.Margin = new Thickness(26, 6, 0, 0); kb2.Width = 300; kb2.HorizontalAlignment = HorizontalAlignment.Left; left.Children.Add(kb2); }
                left.Children.Add(_status[pr.Kind]);
                g.Children.Add(left);
                var chk = Ghost("Check"); chk.Padding = new Thickness(12, 4, 12, 4); chk.VerticalAlignment = VerticalAlignment.Top;
                _actions[pr.Kind] = chk;
                chk.Click += async (s, e) =>
                {
                    bool ready = _checks.TryGetValue(pr.Kind, out var previous) && previous.Ok;
                    await CheckAsync(pr, connect: !pr.IsKey && !ready);
                };
                Grid.SetColumn(chk, 1); g.Children.Add(chk);
                list.Children.Add(Card(g, new Thickness(14, 9, 10, 9)));
                ShowCheck(pr);
            }
            p.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 300 });
            return p;
        }

        async Task CheckAsync(Provider p, bool connect = false)
        {
            if (_checking) return;
            _checking = true;
            _radios[p.Kind].IsChecked = true;
            _body.IsEnabled = _back.IsEnabled = _next.IsEnabled = false;
            _status[p.Kind].Foreground = Muted;
            _status[p.Kind].Text = "Checking…";
            try
            {
                var progress = new Progress<string>(message => _status[p.Kind].Text = message);
                _checks[p.Kind] = p.IsKey
                    ? await AiCheck.CheckKeyAsync(p, _keys[p.Kind].Password)
                    : await AiCheck.CheckCliAsync(p, connect, progress);
                ShowCheck(p);
            }
            finally
            {
                _checking = false;
                _body.IsEnabled = _back.IsEnabled = true;
                UpdateNext();
            }
        }

        void ShowCheck(Provider p)
        {
            if (!p.IsKey)
            {
                bool ready = _checks.TryGetValue(p.Kind, out var check) && check.Ok;
                _actions[p.Kind].Content = AiCheck.FindExe(p) == null ? "Install & sign in" : ready ? "Check" : "Sign in";
            }
            if (!_checks.TryGetValue(p.Kind, out var r)) return;
            _status[p.Kind].Foreground = r.Ok ? Good : Bad;
            _status[p.Kind].Text = (r.Ok ? "✓ " : "✕ ") + r.Message;
        }

        Provider Chosen() => Provider.All.FirstOrDefault(p => _radios.TryGetValue(p.Kind, out var rb) && rb.IsChecked == true);

        // ---------------------------------------------------------------- step 3: install

        ProgressBar _bar; StackPanel _log;

        UIElement InstallPage()
        {
            var p = new StackPanel();
            var ai = Chosen();
            var years = SelectedYears();
            if (!_installed)
            {
                p.Children.Add(H(IsUpdate ? "Update FamilyForge" : "Ready to install"));
                p.Children.Add(Sub(IsUpdate ? $"Update existing add-ins to v{SetupVersionLabel}. Your AI settings and saved families are kept." : "Check the summary, then press Install."));
                var sum = new StackPanel();
                sum.Children.Add(Row("Revit", string.Join(", ", years)));
                if (!IsUpdate)
                {
                    sum.Children.Add(Row("AI provider", ai?.Title ?? "-"));
                    sum.Children.Add(Row("Installs to", @"%APPDATA%\Autodesk\Revit\Addins\<year>\FamilyForge"));
                }
                p.Children.Add(Card(sum, new Thickness(14, 10, 14, 10)));
                if (SetupCore.RevitRunning()) p.Children.Add(Warn("Revit is running. Close it first, or the files can't be replaced."));
            }
            _bar = new ProgressBar { Height = 6, Margin = new Thickness(0, 16, 0, 8), Background = PanelB, Foreground = Gold, BorderThickness = new Thickness(0), Visibility = _installed ? Visibility.Visible : Visibility.Collapsed, Value = _installed ? 100 : 0 };
            p.Children.Add(_bar);
            _log = new StackPanel();
            p.Children.Add(_log);
            return p;
        }

        async Task InstallAsync()
        {
            var years = SelectedYears(); var ai = Chosen();
            if (SetupCore.RevitRunning())
            {
                if (IsUpdate)
                {
                    MessageBox.Show(this, "Close Revit before updating FamilyForge.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (MessageBox.Show(this, "Revit is running. Close it first so FamilyForge can be installed.\n\nInstall anyway?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }
            _next.IsEnabled = _back.IsEnabled = _cancel.IsEnabled = _uninstall.IsEnabled = false;
            _bar.Visibility = Visibility.Visible; _bar.Maximum = years.Count + (IsUpdate ? 0 : 1); _bar.Value = 0;
            int ok = 0;
            string key = ai != null && ai.IsKey ? _keys[ai.Kind].Password : null;
            string exe = ai != null && _checks.TryGetValue(ai.Kind, out var cr) ? cr.Path : null;
            await Task.Run(() =>
            {
                using (var zip = SetupCore.OpenPayload())
                    foreach (var y in years)
                    {
                        try { SetupCore.InstallYear(zip, y); ok++; Log((IsUpdate ? "✓ Updated for Revit " : "✓ Installed for Revit ") + y, Good); }
                        catch (Exception e) { Log("✕ Revit " + y + ": " + e.Message, Bad); }
                        Dispatcher.Invoke(() => _bar.Value++);
                    }
                try { if (ai != null) { SettingsWriter.Save(ai, exe, key); Log("✓ AI provider set to " + ai.Title, Good); } }
                catch (Exception e) { Log("✕ Could not save the AI choice: " + e.Message + " (set it in FamilyForge settings)", Bad); }
                if (!IsUpdate) Dispatcher.Invoke(() => _bar.Value++);
            });
            _cancel.IsEnabled = true;
            _uninstall.IsEnabled = true;
            if (ok == 0) { _next.IsEnabled = true; _back.IsEnabled = true; return; }
            _installed = true;
            Log("Done. Start Revit and open the FamilyForge tab.", Text);
            _next.Content = "Finish"; _next.IsEnabled = true;
            _back.Visibility = Visibility.Collapsed; _cancel.Visibility = Visibility.Collapsed;
        }

        void Uninstall()
        {
            if (SetupCore.RevitRunning())
            {
                MessageBox.Show(this, "Close Revit before uninstalling FamilyForge.", "FamilyForge setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(this, "Remove FamilyForge from every Revit version?\nYour settings and saved symbols are kept.", "FamilyForge setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var removed = new List<string>();
            foreach (var y in _years) { try { if (SetupCore.UninstallYear(y)) removed.Add(y); } catch (Exception e) { MessageBox.Show(this, "Revit " + y + ": " + e.Message); } }
            MessageBox.Show(this, removed.Count == 0 ? "FamilyForge was not installed." : "Removed from Revit " + string.Join(", ", removed) + ".", "FamilyForge setup");
            if (IsUpdate)
            {
                _upgradeYears.RemoveAll(y => !SetupCore.FamilyForgeInstalled(y));
                if (!IsUpdate) { Close(); return; }
            }
            ShowStep();
        }

        void Log(string text, Brush color) => Dispatcher.Invoke(() => _log.Children.Add(new TextBlock { Text = text, Foreground = color, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }));

        // ---------------------------------------------------------------- navigation

        List<string> SelectedYears() => IsUpdate ? _upgradeYears.ToList()
            : _years.Where(y => _yearBoxes.TryGetValue(y, out var cb) && cb.IsChecked == true).ToList();

        void UpdateNext()
        {
            if (_next == null) return;
            if (_installed || IsUpdate) { _next.IsEnabled = true; return; }
            switch (_step)
            {
                case 1: _next.IsEnabled = SelectedYears().Count > 0; break;
                case 2: var c = Chosen(); _next.IsEnabled = c != null && _checks.TryGetValue(c.Kind, out var r) && r.Ok; break;
                default: _next.IsEnabled = true; break;
            }
            _next.ToolTip = _next.IsEnabled ? null : _step == 1 ? "Tick at least one Revit version" : "Choose an AI provider and check it";
            ToolTipService.SetShowOnDisabled(_next, true);
        }

        async Task NextAsync()
        {
            if (_installed) { Close(); return; }
            if (!IsUpdate && _step < 3) { _step++; ShowStep(); return; }
            await InstallAsync();
        }

        // ---------------------------------------------------------------- small helpers

        static Brush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h); b.Freeze(); return b; }
        static TextBlock H(string t) => new TextBlock { Text = t, FontSize = 20, Foreground = Text, FontFamily = new FontFamily("Georgia") };
        static TextBlock Sub(string t) => new TextBlock { Text = t, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        static Border Card(UIElement child, Thickness pad) => new Border { Background = PanelB, BorderBrush = LineB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = pad, Margin = new Thickness(0, 0, 0, 8), Child = child };
        static UIElement Warn(string t) => new Border { Background = Hex("#2E2618"), BorderBrush = Gold, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0), Child = new TextBlock { Text = t, Foreground = Gold, TextWrapping = TextWrapping.Wrap } };
        static UIElement Row(string k, string v)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = k, Foreground = Muted });
            var t = new TextBlock { Text = v, Foreground = Text, TextWrapping = TextWrapping.Wrap }; Grid.SetColumn(t, 1); g.Children.Add(t);
            return g;
        }

        static Button GoldButton(string t) => new Button { Content = t, MinWidth = 96, Height = 34, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold, Style = FlatButton(Gold, GoldDark, Hex("#D8BC86")) };
        static Button Ghost(string t) => new Button { Content = t, MinWidth = 80, Height = 34, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 0, 14, 0), Style = FlatButton(Brushes.Transparent, Text, Hex("#24262C"), LineB) };

        /// <summary>Flat rounded button with hover and a dimmed disabled state.</summary>
        static Style FlatButton(Brush bg, Brush fg, Brush hover, Brush border = null)
        {
            var s = new Style(typeof(Button));
            s.Setters.Add(new Setter(Control.BackgroundProperty, bg));
            s.Setters.Add(new Setter(Control.ForegroundProperty, fg));
            s.Setters.Add(new Setter(Control.BorderBrushProperty, border ?? Brushes.Transparent));
            s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(border == null ? 0 : 1)));
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetBinding(FrameworkElement.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.AppendChild(cp);
            var tpl = new ControlTemplate(typeof(Button)) { VisualTree = bd };
            var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(Border.BackgroundProperty, hover, "bd"));
            var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
            tpl.Triggers.Add(over); tpl.Triggers.Add(off);
            s.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return s;
        }

        /// <summary>Square gold tick box.</summary>
        static Style CheckStyle() => MarkStyle(typeof(CheckBox), false);
        /// <summary>Round gold radio.</summary>
        static Style RadioStyle() => MarkStyle(typeof(RadioButton), true);

        static Style MarkStyle(Type t, bool round)
        {
            var s = new Style(t);
            s.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
            s.Setters.Add(new Setter(Control.ForegroundProperty, Text));
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            row.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            var box = new FrameworkElementFactory(typeof(Border), "box");
            box.SetValue(FrameworkElement.WidthProperty, 16.0);
            box.SetValue(FrameworkElement.HeightProperty, 16.0);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 0));
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(round ? 8 : 4));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            box.SetValue(Border.BorderBrushProperty, Muted);
            box.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var mark = new FrameworkElementFactory(round ? typeof(Ellipse) : typeof(Path), "mark");
            if (round) { mark.SetValue(FrameworkElement.WidthProperty, 8.0); mark.SetValue(FrameworkElement.HeightProperty, 8.0); mark.SetValue(Shape.FillProperty, GoldDark); }
            else { mark.SetValue(Path.DataProperty, Geometry.Parse("M 3,8 L 6.5,11.5 L 13,4.5")); mark.SetValue(Shape.StrokeProperty, GoldDark); mark.SetValue(Shape.StrokeThicknessProperty, 2.0); }
            mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            mark.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            mark.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            box.AppendChild(mark);
            row.AppendChild(box);
            row.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var tpl = new ControlTemplate(t) { VisualTree = row };
            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, Gold, "box"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Gold, "box"));
            on.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "mark"));
            var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(Border.BorderBrushProperty, Gold, "box"));
            tpl.Triggers.Add(over); tpl.Triggers.Add(on);
            s.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return s;
        }
    }
}
