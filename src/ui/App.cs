using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RigTune.Ui
{
    static class App
    {
        public static int Run(string page)
        {
            try
            {
                var app = new Application();
                var model = new MainModel();
                Window window = Build(model);
                app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Write("Unexpected: " + e.Exception);
                    e.Handled = true;
                    model.Crashed(e.Exception);
                };
                window.Loaded += delegate { model.Start(page); };
                return app.Run(window);
            }
            catch (Exception ex)
            {
                Log.Write("RigTune could not start: " + ex);
                MessageBox.Show("RigTune couldn't start: " + ex.Message + "\n\nThe details are in " + Log.FilePath, "RigTune", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        public static Window Build(MainModel model)
        {
            Window window;
            using (Stream s = Resource("Main.xaml")) window = (Window)XamlReader.Load(s);
            window.DataContext = model;
            window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width);
            window.Height = Math.Min(window.Height, SystemParameters.WorkArea.Height);
            SetIcon(window);
            Prefs.Load();
            Chrome.Attach(window);
            Theme.Apply(window);

            window.SourceInitialized += delegate
            {
                Theme.Apply(window); // again, now that there is a title bar to colour
                HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook(delegate(IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled)
                {
                    if (message == 0x1A && l != IntPtr.Zero && Marshal.PtrToStringUni(l) == "ImmersiveColorSet") Theme.Apply(window);
                    return IntPtr.Zero;
                });
            };
            SystemParameters.StaticPropertyChanged += delegate(object s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == "HighContrast") Theme.Apply(window); };

            window.Activated += delegate { if (model.OnClean) model.RefreshBusyApps(); };
            window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                e.Cancel = !model.TryClose();
                if (!e.Cancel) model.CleanupLiveBoost();
            };
            window.Closed += delegate { model.CleanupLiveBoost(); };
            model.CloseRequested += window.Close;
            model.BackdropChanged += () => Theme.Apply(window);
            var spaceScroll = (ScrollViewer)window.FindName("SpaceScroll");
            model.SpaceMoved += () => window.Dispatcher.BeginInvoke(new Action(spaceScroll.ScrollToTop));
            MoveFocus(window, model);
            Motion.Attach(window, model);
            model.StartBoostLoop(window.Dispatcher);
            return window;
        }

        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        static void SetIcon(Window window)
        {
            using (Stream s = Resource("RigTune.ico"))
            {
                BitmapDecoder icon = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                window.Icon = icon.Frames.OrderByDescending(f => f.PixelWidth).First();
                ((Image)window.FindName("Logo")).Source = icon.Frames.OrderBy(f => f.PixelWidth).First(f => f.PixelWidth >= 44);
            }
        }

        /// <summary>Puts the keyboard on the dialog while it's open, and back where it was afterwards.</summary>
        static void MoveFocus(Window window, MainModel model)
        {
            IInputElement before = null;
            bool open = false;
            model.DialogChanged += delegate
            {
                if (model.DialogOpen && !open) before = Keyboard.FocusedElement;
                open = model.DialogOpen;
                window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                {
                    if (!window.IsActive && before == null) return;
                    if (model.DialogOpen) ((Button)window.FindName(model.DialogHasOk ? "DialogOk" : "DialogCancel")).Focus(); // never on a red button
                    else if (before != null) { Keyboard.Focus(before); before = null; }
                }));
            };
        }
    }
}
