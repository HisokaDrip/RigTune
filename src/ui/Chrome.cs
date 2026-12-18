using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace RigTune.Ui
{
    /// <summary>
    /// The window frame: RigTune draws its own title bar like Windows 11 apps do, keeps Windows' snap layouts on the
    /// maximize button, and puts the Mica material behind everything when Windows offers it.
    /// </summary>
    static class Chrome
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);

        const int TitleHeight = 40;

        /// <summary>Mica needs Windows 11 22H2 or later.</summary>
        public static bool MicaPossible { get { return Machine.Build >= 22621 && !SystemParameters.HighContrast; } }

        public static bool MicaOn(Window window)
        {
            return MicaPossible && Prefs.Backdrop && new WindowInteropHelper(window).Handle != IntPtr.Zero && window.Tag as string != "no-backdrop";
        }

        public static void Attach(Window window)
        {
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = TitleHeight,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });

            var min = (Button)window.FindName("MinButton");
            var max = (Button)window.FindName("MaxButton");
            var close = (Button)window.FindName("CloseButton");
            min.Click += delegate { SystemCommands.MinimizeWindow(window); };
            max.Click += delegate { ToggleMaximize(window); };
            close.Click += delegate { SystemCommands.CloseWindow(window); };

            window.StateChanged += delegate { Fit(window); };
            var bar = (FrameworkElement)window.FindName("TitleBar");
            bar.MouseRightButtonUp += (s, e) => { SystemCommands.ShowSystemMenu(window, window.PointToScreen(e.GetPosition(window))); e.Handled = true; };
            window.PreviewKeyDown += (s, e) =>
            {
                // Without a system menu style these two keys are ours to handle.
                if (e.Key != System.Windows.Input.Key.System) return;
                if (e.SystemKey == System.Windows.Input.Key.Space) { SystemCommands.ShowSystemMenu(window, window.PointToScreen(new Point(8, TitleHeight))); e.Handled = true; }
                else if (e.SystemKey == System.Windows.Input.Key.F4) { SystemCommands.CloseWindow(window); e.Handled = true; }
            };
            window.Activated += delegate { ((FrameworkElement)window.FindName("TitleBar")).Opacity = 1; };
            window.Deactivated += delegate { ((FrameworkElement)window.FindName("TitleBar")).Opacity = 0.6; };
            window.SourceInitialized += delegate
            {
                IntPtr handle = new WindowInteropHelper(window).Handle;
                SetWindowLong(handle, -16, GetWindowLong(handle, -16) & ~0x80000); // no system menu, so Windows draws no buttons of its own under ours
                HwndSource.FromHwnd(handle).AddHook(delegate(IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled)
                {
                    return SnapLayouts(window, max, message, w, l, ref handled);
                });
                Fit(window);
            };
        }

        static void ToggleMaximize(Window window)
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        }

        /// <summary>A maximized window hangs over the screen edge by its frame, so pad it back in.</summary>
        static void Fit(Window window)
        {
            var root = (FrameworkElement)window.FindName("Root");
            var max = (Button)window.FindName("MaxButton");
            bool big = window.WindowState == WindowState.Maximized;
            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            double edge = big ? (GetSystemMetrics(32) + GetSystemMetrics(92)) / scale : 0; // frame + padded border
            root.Margin = new Thickness(edge);
            max.Content = big ? "\uE923" : "\uE922";
            System.Windows.Automation.AutomationProperties.SetName(max, big ? "Restore" : "Maximize");
        }

        /// <summary>
        /// Windows 11 shows its snap layouts when the pointer rests on a maximize button it knows about, so tell
        /// Windows where RigTune's is and press it ourselves.
        /// </summary>
        static IntPtr SnapLayouts(Window window, Button max, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            const int HitTest = 0x84, NcMouseMove = 0xA0, NcDown = 0xA1, NcUp = 0xA2, NcLeave = 0x2A2, MaxButton = 9;
            switch (message)
            {
                case HitTest:
                    if (!Machine.IsWindows11 || !max.IsVisible) return IntPtr.Zero;
                    int x = unchecked((short)(long)l), y = unchecked((short)((long)l >> 16));
                    Point p;
                    try { p = max.PointFromScreen(new Point(x, y)); }
                    catch (InvalidOperationException) { return IntPtr.Zero; }
                    if (p.X < 0 || p.Y < 0 || p.X >= max.ActualWidth || p.Y >= max.ActualHeight) { Hover(max, false); return IntPtr.Zero; }
                    handled = true;
                    Hover(max, true);
                    return (IntPtr)MaxButton;
                case NcMouseMove:
                    if ((int)w != MaxButton) Hover(max, false);
                    return IntPtr.Zero;
                case NcLeave:
                    Hover(max, false);
                    return IntPtr.Zero;
                case NcDown:
                    if ((int)w != MaxButton) return IntPtr.Zero;
                    handled = true;
                    max.Tag = "pressed";
                    return IntPtr.Zero;
                case NcUp:
                    if ((int)w != MaxButton) return IntPtr.Zero;
                    handled = true;
                    max.Tag = null;
                    ToggleMaximize(window);
                    return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        static void Hover(Button max, bool on)
        {
            string want = on ? "hover" : null;
            if (max.Tag as string == "pressed" && on) return;
            if (max.Tag as string != want) max.Tag = want;
        }

        /// <summary>Dark or light frame, and Mica behind the window when Windows can draw it.</summary>
        public static void Refresh(Window window, bool dark)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref on, 4);
            int round = 2;
            DwmSetWindowAttribute(handle, 33, ref round, 4);

            HwndSource source = HwndSource.FromHwnd(handle);
            bool mica = MicaOn(window);
            if (mica)
            {
                window.Background = Brushes.Transparent;
                if (source != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            else
            {
                window.SetResourceReference(Control.BackgroundProperty, "Base");
                if (source != null) source.CompositionTarget.BackgroundColor = ((SolidColorBrush)window.Resources["Base"]).Color;
            }
            if (Machine.Build >= 22621)
            {
                int kind = mica ? 2 : 1; // 2: Mica, 1: none
                DwmSetWindowAttribute(handle, 38, ref kind, 4);
            }
        }
    }
}
