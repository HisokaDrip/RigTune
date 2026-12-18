using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RigTune.Ui
{
    /// <summary>
    /// All of the window's movement, built on springs: pages that glide in with their parts in a short cascade,
    /// a navigation marker that stretches as it travels, switches with a springy knob, dialogs, messages,
    /// smooth wheel scrolling, the overview ring and its rolling count.
    /// </summary>
    static class Motion
    {
        static bool classHandlers;

        public static void Attach(Window window, MainModel model)
        {
            Spring.Enabled = Prefs.Animations;
            RegisterClassHandlers();

            var pages = new Dictionary<string, FrameworkElement>();
            foreach (NavItem n in model.Nav)
            {
                var p = window.FindName("Page" + char.ToUpperInvariant(n.Id[0]) + n.Id.Substring(1)) as FrameworkElement;
                if (p != null) pages[n.Id] = p;
            }
            List<string> order = model.Nav.Select(n => n.Id).ToList();

            string current = model.Page;
            bool dialogWasOpen = model.DialogOpen, hadMessage = model.HasMessage, hadBanner = model.HasBanner, barsShown = false;
            var dialogLayer = (FrameworkElement)window.FindName("DialogLayer");
            var dialogCard = (FrameworkElement)window.FindName("DialogCard");
            var messageBar = (FrameworkElement)window.FindName("MessageBar");
            var banner = (FrameworkElement)window.FindName("WarnBanner");
            var spaceCard = (FrameworkElement)window.FindName("SpaceRowsCard");

            var nav = new NavMarker(window, model);
            var ring = new RingGauge(window, model);

            PropertyChangedEventHandler changed = null;
            changed = delegate(object sender, PropertyChangedEventArgs e)
            {
                if (!window.Dispatcher.CheckAccess()) { window.Dispatcher.BeginInvoke(changed, sender, e); return; }
                if (model.Page != current)
                {
                    int from = order.IndexOf(current), to = order.IndexOf(model.Page);
                    current = model.Page;
                    FrameworkElement page;
                    if (pages.TryGetValue(current, out page)) EnterPage(window, page, to >= from ? 1 : -1);
                    nav.Move();
                }
                if (e.PropertyName == "ShownTweakGroups" && model.OnTweaks && pages.ContainsKey("tweaks"))
                    After(window, () => Cascade(pages["tweaks"], 6, 0.018)); // the search changed what shows

                if (model.HasMessage != hadMessage)
                {
                    hadMessage = model.HasMessage;
                    if (hadMessage) Enter(messageBar, 26, 0, 0.36, 0.78);
                }
                else if (e.PropertyName == "Message" && model.HasMessage) Enter(messageBar, 10, 0, 0.3, 0.8); // a new message replaces the old

                if (model.HasBanner != hadBanner)
                {
                    hadBanner = model.HasBanner;
                    if (hadBanner) Enter(banner, -16, 0, 0.4, 0.8);
                }

                if (!barsShown && model.NotScanning && model.DriveFree.Length > 0)
                {
                    barsShown = true;
                    Sweep((FrameworkElement)window.FindName("DriveBar"), 0.05);
                    Sweep((FrameworkElement)window.FindName("MemoryBar"), 0.14);
                }
                ring.Update();
            };
            model.PropertyChanged += changed;

            Action dialog = null;
            dialog = delegate
            {
                if (!window.Dispatcher.CheckAccess()) { window.Dispatcher.BeginInvoke(dialog); return; }
                if (model.DialogOpen && !dialogWasOpen)
                {
                    Spring.From(dialogLayer, UIElement.OpacityProperty, 0, 1, 0.22, 1, 0);
                    Group g = Group.Of(dialogCard);
                    Spring.From(g.Scale, ScaleTransform.ScaleXProperty, 0.92, 1, 0.38, 0.74, 0);
                    Spring.From(g.Scale, ScaleTransform.ScaleYProperty, 0.92, 1, 0.38, 0.74, 0);
                    Spring.From(g.Move, TranslateTransform.YProperty, 22, 0, 0.4, 0.8, 0);
                }
                else if (model.DialogOpen)
                {
                    Group g = Group.Of(dialogCard); // the same dialog moves on to progress or results
                    Spring.From(g.Scale, ScaleTransform.ScaleXProperty, 0.975, 1, 0.3, 0.7, 0);
                    Spring.From(g.Scale, ScaleTransform.ScaleYProperty, 0.975, 1, 0.3, 0.7, 0);
                }
                dialogWasOpen = model.DialogOpen;
            };
            model.DialogChanged += dialog;

            model.SpaceMoved += delegate { window.Dispatcher.BeginInvoke(new Action(delegate { if (model.HasSpace) Enter(spaceCard, 14, 0, 0.36, 0.86); })); };
            window.Loaded += delegate { nav.Move(); ring.Update(); };
        }

        // ---------------------------------------------------------------- pages

        static void EnterPage(Window window, FrameworkElement page, int direction)
        {
            Enter(page, 22 * direction, 0, 0.42, 0.9);
            After(window, () => Cascade(page, 10, 0.03));
        }

        /// <summary>Runs once the new layout is in, so the parts being moved exist and have a size.</summary>
        static void After(Window window, Action work)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, work);
        }

        /// <summary>The page's parts rise into place one after another.</summary>
        static void Cascade(FrameworkElement page, int most, double gap)
        {
            int i = 0;
            foreach (FrameworkElement part in Parts(page))
            {
                if (i >= most) break;
                Enter(part, 14, i * gap, 0.46, 0.9);
                i++;
            }
        }

        static IEnumerable<FrameworkElement> Parts(FrameworkElement page)
        {
            ScrollViewer sv = Find<ScrollViewer>(page);
            if (sv == null) yield break;
            foreach (FrameworkElement f in Split(sv.Content as FrameworkElement)) yield return f;
        }

        static IEnumerable<FrameworkElement> Split(FrameworkElement e)
        {
            if (e == null || !e.IsVisible) yield break;
            var items = e as ItemsControl;
            var panel = e as Panel;
            var border = e as Border;
            if (items != null)
            {
                for (int i = 0; i < items.Items.Count; i++)
                {
                    var c = items.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                    if (c != null && c.IsVisible) yield return c;
                }
            }
            else if (panel != null)
            {
                foreach (UIElement child in panel.Children)
                {
                    var f = child as FrameworkElement;
                    if (f == null || !f.IsVisible) continue;
                    var card = f as Border;
                    if (card != null && card.Child is ItemsControl) { foreach (FrameworkElement r in Split(card.Child as FrameworkElement)) yield return r; }
                    else if (f is ItemsControl) { foreach (FrameworkElement r in Split(f)) yield return r; }
                    else yield return f;
                }
            }
            else if (border != null && border.Child is ItemsControl)
            {
                foreach (FrameworkElement r in Split(border.Child as FrameworkElement)) yield return r;
            }
            else yield return e;
        }

        /// <summary>Slides an element in from an offset while it fades in. Leaves no values behind once it's there.</summary>
        static void Enter(FrameworkElement e, double fromY, double delay, double response, double damping)
        {
            if (e == null) return;
            TranslateTransform t = Group.Of(e).Move;
            Spring.From(t, TranslateTransform.YProperty, fromY, 0, response, damping, delay);
            if (!Spring.Enabled) return;
            e.Opacity = 0;
            Spring.To(e, UIElement.OpacityProperty, 1, response * 0.6, 1, delay, () => e.ClearValue(UIElement.OpacityProperty));
        }

        static void Sweep(FrameworkElement bar, double delay)
        {
            if (bar == null) return;
            Group g = Group.Of(bar);
            bar.RenderTransformOrigin = new Point(0, 0.5);
            Spring.From(g.Scale, ScaleTransform.ScaleXProperty, 0.02, 1, 0.8, 0.92, delay);
        }

        static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                var hit = c as T ?? Find<T>(c);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>A scale and a move on one element, made once and reused.</summary>
        class Group
        {
            public ScaleTransform Scale;
            public TranslateTransform Move;
            static readonly ConditionalWeakTable<UIElement, Group> All = new ConditionalWeakTable<UIElement, Group>();

            public static Group Of(UIElement e)
            {
                Group g;
                if (All.TryGetValue(e, out g)) return g;
                g = new Group { Scale = new ScaleTransform(1, 1), Move = new TranslateTransform() };
                var tg = new TransformGroup();
                tg.Children.Add(g.Scale);
                tg.Children.Add(g.Move);
                e.RenderTransform = tg;
                if (e.RenderTransformOrigin == new Point(0, 0)) e.RenderTransformOrigin = new Point(0.5, 0.5);
                All.Add(e, g);
                return g;
            }
        }

        // ---------------------------------------------------------------- switches and scrolling

        static void RegisterClassHandlers()
        {
            if (classHandlers) return;
            classHandlers = true;
            EventManager.RegisterClassHandler(typeof(ToggleButton), ToggleButton.CheckedEvent, new RoutedEventHandler((s, e) => Knob((ToggleButton)s, true)));
            EventManager.RegisterClassHandler(typeof(ToggleButton), ToggleButton.UncheckedEvent, new RoutedEventHandler((s, e) => Knob((ToggleButton)s, true)));
            EventManager.RegisterClassHandler(typeof(ToggleButton), UIElement.MouseEnterEvent, new MouseEventHandler((s, e) => Squash((ToggleButton)s)));
            EventManager.RegisterClassHandler(typeof(ToggleButton), UIElement.MouseLeaveEvent, new MouseEventHandler((s, e) => Squash((ToggleButton)s)));
            EventManager.RegisterClassHandler(typeof(ToggleButton), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, e) => Squash((ToggleButton)s, true)), true);
            EventManager.RegisterClassHandler(typeof(ToggleButton), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, e) => Squash((ToggleButton)s, false)), true);
            EventManager.RegisterClassHandler(typeof(ToggleButton), UIElement.LostMouseCaptureEvent, new MouseEventHandler((s, e) => Squash((ToggleButton)s, false)), true);
            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(Wheel));
        }

        /// <summary>
        /// The switch template puts the knob and fill where they belong. When it flips, the knob is carried from where
        /// it was and springs into place with a little bounce, while the accent fill fades in or out.
        /// </summary>
        static void Knob(ToggleButton b, bool animate)
        {
            if (b.Template == null || !animate || !b.IsLoaded || !b.IsVisible || !Spring.Enabled) return;
            var knob = b.Template.FindName("knob", b) as FrameworkElement;
            if (knob == null) return; // not a switch
            bool on = b.IsChecked == true;
            Group g = Group.Of(knob);
            Spring.Shift(g.Move, TranslateTransform.XProperty, on ? -20 : 20); // the template just moved it 20 across
            Spring.To(g.Move, TranslateTransform.XProperty, 0, 0.32, 0.66);
            Fade((UIElement)b.Template.FindName("onFill", b), on, 0.2);
            Fade((UIElement)b.Template.FindName("knobOn", b), on, 0.18);
            Fade((UIElement)b.Template.FindName("knobOff", b), !on, 0.18);
        }

        /// <summary>Fades from where it was to what the template now says, then hands back to the template.</summary>
        static void Fade(UIElement e, bool show, double response)
        {
            if (e == null) return;
            object local = e.ReadLocalValue(UIElement.OpacityProperty);
            e.Opacity = local is double ? (double)local : show ? 0 : 1;
            Spring.To(e, UIElement.OpacityProperty, show ? 1 : 0, response, 1, 0, () => e.ClearValue(UIElement.OpacityProperty));
        }

        static readonly ConditionalWeakTable<ToggleButton, object> Pressed = new ConditionalWeakTable<ToggleButton, object>();

        static void Squash(ToggleButton b, bool down)
        {
            object ignored;
            if (down) { if (!Pressed.TryGetValue(b, out ignored)) Pressed.Add(b, true); }
            else Pressed.Remove(b);
            Squash(b);
        }

        /// <summary>The knob grows under the pointer and stretches while it's held, like Windows 11's own switches.</summary>
        static void Squash(ToggleButton b)
        {
            if (b.Template == null || !b.IsEnabled) return;
            var knob = b.Template.FindName("knob", b) as FrameworkElement;
            if (knob == null) return;
            object ignored;
            bool held = Pressed.TryGetValue(b, out ignored) && b.IsMouseOver;
            double sy = b.IsMouseOver ? 1.17 : 1, sx = held ? 1.42 : sy;
            Group g = Group.Of(knob);
            Spring.To(g.Scale, ScaleTransform.ScaleXProperty, sx, 0.22, 0.7);
            Spring.To(g.Scale, ScaleTransform.ScaleYProperty, sy, 0.22, 0.7);
        }

        sealed class Scroll { public Tween T; public double Last; }
        static readonly ConditionalWeakTable<ScrollViewer, Scroll> Scrolls = new ConditionalWeakTable<ScrollViewer, Scroll>();

        /// <summary>Wheel scrolling glides to where it's going instead of jumping in steps.</summary>
        static void Wheel(object sender, MouseWheelEventArgs e)
        {
            var sv = (ScrollViewer)sender;
            if (e.Handled || !Spring.Enabled || sv.ScrollableHeight <= 0 || sv.CanContentScroll) return;
            Scroll s = Scrolls.GetValue(sv, v =>
            {
                var made = new Scroll();
                made.T = new Tween(x => { made.Last = x; v.ScrollToVerticalOffset(x); });
                v.ScrollChanged += (o, a) => { if (!made.T.IsMoving && Math.Abs(a.VerticalOffset - made.Last) > 0.5) made.T.Jump(a.VerticalOffset); };
                return made;
            });
            double start = s.T.IsMoving ? s.T.Goal : sv.VerticalOffset;
            if (!s.T.IsMoving) s.T.Jump(sv.VerticalOffset);
            double goal = Math.Max(0, Math.Min(sv.ScrollableHeight, start - e.Delta * 0.75));
            s.T.To(goal, 0.3, 1);
            e.Handled = true;
        }

        // ---------------------------------------------------------------- navigation marker

        /// <summary>
        /// One accent marker for the whole list. Moving to another page, its leading edge goes first and the
        /// trailing edge catches up, so it stretches on the way and settles back to its size.
        /// </summary>
        class NavMarker
        {
            readonly ListBox list;
            readonly FrameworkElement pill, layer;
            readonly Tween top, bottom;
            bool placed;

            public NavMarker(Window window, MainModel model)
            {
                list = (ListBox)window.FindName("NavList");
                pill = (FrameworkElement)window.FindName("NavPill");
                layer = (FrameworkElement)window.FindName("NavPillLayer");
                top = new Tween(v => Draw());
                bottom = new Tween(v => Draw());
                list.SizeChanged += delegate { Move(false); };
                list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => Move(false)));
            }

            void Draw()
            {
                Canvas.SetTop(pill, top.Value);
                pill.Height = Math.Max(3, bottom.Value - top.Value);
            }

            public void Move() { Move(placed); }

            void Move(bool animate)
            {
                list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    var item = list.SelectedItem == null ? null : list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as FrameworkElement;
                    if (item == null || !item.IsVisible || !layer.IsVisible) { pill.Visibility = Visibility.Hidden; return; }
                    pill.Visibility = Visibility.Visible;
                    double centre = item.TranslatePoint(new Point(0, item.ActualHeight / 2), layer).Y;
                    double t = centre - 8, b = centre + 8;
                    if (!animate || !placed)
                    {
                        top.Jump(t); bottom.Jump(b); placed = true;
                        return;
                    }
                    bool down = t > top.Goal;
                    top.To(t, down ? 0.44 : 0.26, down ? 0.92 : 0.8);
                    bottom.To(b, down ? 0.26 : 0.44, down ? 0.8 : 0.92);
                }));
            }
        }

        // ---------------------------------------------------------------- overview ring

        class RingGauge
        {
            readonly MainModel model;
            readonly Ring ring;
            readonly Tween sweep, count;
            readonly TextBlock number;
            int shown = -1;

            public RingGauge(Window window, MainModel model)
            {
                this.model = model;
                var host = window.FindName("RingHost") as Border;
                number = window.FindName("RingCount") as TextBlock;
                if (host == null || number == null) return;
                ring = new Ring();
                host.Child = ring;
                sweep = new Tween(v => ring.Value = v);
                count = new Tween(v => number.Text = Math.Round(v).ToString("0"));
            }

            public void Update()
            {
                if (ring == null || !model.RingReady || model.RingOn == shown) return;
                shown = model.RingOn;
                sweep.To(model.RingTotal == 0 ? 0 : model.RingOn / (double)model.RingTotal, 0.9, 0.95);
                count.To(model.RingOn, 0.8, 1);
            }
        }
    }
}
