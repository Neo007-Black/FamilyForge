using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.UI;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FamilyForge.Revit.UI
{
    /// <summary>A WPF window whose whole surface is the HTML app in web\ (served from a virtual host).</summary>
    public class FamilyCreatorWindow : Window
    {
        public const string Host = "familyforge.local";
        private readonly WebView2 _web = new WebView2();
        private readonly CreatorSession _session;
        private readonly UIApplication _uiapp;

        public FamilyCreatorWindow(UIApplication uiapp)
        {
            _uiapp = uiapp;
            Title = "FamilyForge — Family Creator";
            Width = 1320; Height = 860; MinWidth = 980; MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Content = _web;
#if REVIT2018
            new WindowInteropHelper(this).Owner = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
#else
            new WindowInteropHelper(this).Owner = uiapp.MainWindowHandle;
#endif
            _session = new CreatorSession(uiapp, this, PostJson);
            Loaded += async (s, e) =>
            {
                try
                {
                    // One WebView2 profile per Revit version, in a folder the user can write to.
                    string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "FamilyForge", "WebView2", uiapp.Application.VersionNumber);
                    Directory.CreateDirectory(data);
                    var env = await CoreWebView2Environment.CreateAsync(null, data);
                    await _web.EnsureCoreWebView2Async(env);
                    var core = _web.CoreWebView2;
                    core.AddWebResourceRequestedFilter($"https://{Host}/*", CoreWebView2WebResourceContext.All);
                    core.WebResourceRequested += (o, a) => WebAssets.Serve(env, a);
#if DEBUG
                    core.Settings.AreDevToolsEnabled = true;
#else
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.AreDefaultContextMenusEnabled = false;
#endif
                    core.Settings.IsStatusBarEnabled = false;
                    core.WebMessageReceived += (o, a) => _session.OnMessage(a.WebMessageAsJson);
                    _web.Source = new Uri($"https://{Host}/index.html");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "WebView2 could not start. Install the Microsoft Edge WebView2 Runtime and try again.\n\n" + ex.Message,
                        "FamilyForge", MessageBoxButton.OK, MessageBoxImage.Error);
                    Close();
                }
            };
            Closed += (s, e) => _session.Dispose();
        }

        private void PostJson(string json)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => PostJson(json))); return; }
            try { _web.CoreWebView2?.PostWebMessageAsJson(json); } catch (InvalidOperationException) { /* closing */ }
        }

        private bool _full;
        private WindowState _beforeState = WindowState.Normal;
        private WindowStyle _beforeStyle = WindowStyle.SingleBorderWindow;

        /// <summary>Full screen on/off (F11 or the header button): no title bar, the whole screen. Esc leaves it.</summary>
        public void ToggleFullScreen(bool? on = null)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ToggleFullScreen(on))); return; }
            bool want = on ?? !_full;
            if (want == _full) return;
            if (want)
            {
                _beforeState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
                _beforeStyle = WindowStyle;
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowStyle = _beforeStyle;
                WindowState = _beforeState;
            }
            _full = want;
            PostJson("{\"type\":\"fullscreen\",\"on\":" + (want ? "true" : "false") + "}");
        }

        /// <summary>The "+" button: another independent window.</summary>
        public void OpenAnother() => new FamilyCreatorWindow(_uiapp).Show();
    }
}
