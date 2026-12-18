using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace RigTune.Ui
{
    /// <summary>
    /// Spring physics for every movement in the window. A spring keeps its speed when it gets a new goal, so a
    /// movement can change direction halfway without a jump. It only runs while something is moving, so an idle
    /// window costs nothing.
    /// </summary>
    static class Spring
    {
        /// <summary>Off: every change lands at once. Set from the Animations switch on the Settings page.</summary>
        public static bool Enabled = true;

        sealed class Mover
        {
            public Tuple<DependencyObject, DependencyProperty> Key;
            public double Value, Velocity, Goal, Omega, Zeta, Delay, Tolerance;
            public Action Done;
        }

        static readonly Dictionary<Tuple<DependencyObject, DependencyProperty>, Mover> moving = new Dictionary<Tuple<DependencyObject, DependencyProperty>, Mover>();
        static bool hooked;
        static TimeSpan last;

        /// <summary>
        /// Moves a property to a goal. Response is roughly the time in seconds to get there; damping below 1 lets it
        /// overshoot a little and settle, 1 arrives without overshoot.
        /// </summary>
        public static void To(DependencyObject target, DependencyProperty property, double goal, double response, double damping)
        {
            To(target, property, goal, response, damping, 0, null);
        }

        public static void To(DependencyObject target, DependencyProperty property, double goal, double response, double damping, double delay, Action done)
        {
            if (target == null) return;
            var key = Tuple.Create(target, property);
            if (!Enabled)
            {
                moving.Remove(key);
                target.SetValue(property, goal);
                if (done != null) done();
                return;
            }
            Mover m;
            if (!moving.TryGetValue(key, out m))
            {
                m = new Mover { Key = key, Value = Convert.ToDouble(target.GetValue(property)) };
                moving[key] = m;
            }
            m.Goal = goal;
            m.Omega = 2 * Math.PI / Math.Max(0.05, response);
            m.Zeta = damping;
            m.Delay = delay;
            m.Done = done;
            m.Tolerance = Math.Abs(goal) <= 1.5 && Math.Abs(m.Value) <= 1.5 ? 0.002 : 0.05;
            Hook();
        }

        /// <summary>Starts from a given value at rest, for things coming into view.</summary>
        public static void From(DependencyObject target, DependencyProperty property, double from, double goal, double response, double damping, double delay)
        {
            if (target == null) return;
            moving.Remove(Tuple.Create(target, property));
            target.SetValue(property, Enabled ? from : goal);
            if (Enabled) To(target, property, goal, response, damping, delay, null);
        }

        /// <summary>Puts a property at a value straight away and stops any movement on it.</summary>
        public static void Jump(DependencyObject target, DependencyProperty property, double value)
        {
            if (target == null) return;
            moving.Remove(Tuple.Create(target, property));
            target.SetValue(property, value);
        }

        /// <summary>Shifts where a property is now by delta and keeps its speed: for when what it is measured from moves.</summary>
        public static void Shift(DependencyObject target, DependencyProperty property, double delta)
        {
            if (target == null) return;
            Mover m;
            if (moving.TryGetValue(Tuple.Create(target, property), out m)) { m.Value += delta; target.SetValue(property, m.Value); }
            else target.SetValue(property, Convert.ToDouble(target.GetValue(property)) + delta);
        }

        public static bool IsMoving(DependencyObject target, DependencyProperty property)
        {
            return moving.ContainsKey(Tuple.Create(target, property));
        }

        public static double GoalOf(DependencyObject target, DependencyProperty property)
        {
            Mover m;
            return moving.TryGetValue(Tuple.Create(target, property), out m) ? m.Goal : Convert.ToDouble(target.GetValue(property));
        }

        public static int Moving { get { return moving.Count; } }

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        static void OnFrame(object sender, EventArgs e)
        {
            var args = e as RenderingEventArgs;
            TimeSpan now = args != null ? args.RenderingTime : TimeSpan.FromTicks(DateTime.UtcNow.Ticks);
            if (now == last) return; // the same frame reported twice
            double dt = last == TimeSpan.Zero ? 1 / 60.0 : (now - last).TotalSeconds;
            last = now;
            Step(Math.Max(0, Math.Min(dt, 0.034))); // a long pause shouldn't make things jump
        }

        /// <summary>Moves time forward by dt seconds. The tests call it directly.</summary>
        public static void Step(double dt)
        {
            foreach (Mover m in new List<Mover>(moving.Values))
            {
                if (m.Delay > 0) { m.Delay -= dt; continue; }
                Advance(m, dt);
                bool settled = Math.Abs(m.Value - m.Goal) < m.Tolerance && Math.Abs(m.Velocity) < m.Tolerance * 20;
                if (settled) { m.Value = m.Goal; m.Velocity = 0; moving.Remove(m.Key); }
                m.Key.Item1.SetValue(m.Key.Item2, m.Value);
                if (settled && m.Done != null) m.Done();
            }
            if (moving.Count == 0 && hooked)
            {
                CompositionTarget.Rendering -= OnFrame;
                hooked = false;
            }
        }

        // The exact solution of a damped spring, so the result doesn't depend on the frame rate.
        static void Advance(Mover m, double t)
        {
            double w = m.Omega, z = m.Zeta, x0 = m.Value - m.Goal, v0 = m.Velocity, x, v;
            if (z < 1)
            {
                double wd = w * Math.Sqrt(1 - z * z);
                double b = (v0 + z * w * x0) / wd;
                double decay = Math.Exp(-z * w * t), cos = Math.Cos(wd * t), sin = Math.Sin(wd * t);
                x = decay * (x0 * cos + b * sin);
                v = decay * (-z * w * (x0 * cos + b * sin) + (-x0 * wd * sin + b * wd * cos));
            }
            else
            {
                double b = v0 + w * x0;
                double decay = Math.Exp(-w * t);
                x = decay * (x0 + b * t);
                v = decay * (b - w * (x0 + b * t));
            }
            m.Value = m.Goal + x;
            m.Velocity = v;
        }
    }

    /// <summary>A number that springs can move, for things that aren't a property: a ring, a counter, a scroll position.</summary>
    class Tween : DependencyObject
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Tween),
            new PropertyMetadata(0.0, (d, e) => { var t = (Tween)d; if (t.Changed != null) t.Changed((double)e.NewValue); }));

        public Action<double> Changed;
        public double Value { get { return (double)GetValue(ValueProperty); } }

        public Tween(Action<double> changed) { Changed = changed; }

        public void To(double goal, double response, double damping) { Spring.To(this, ValueProperty, goal, response, damping); }
        public void Jump(double value) { Spring.Jump(this, ValueProperty, value); }
        public double Goal { get { return Spring.GoalOf(this, ValueProperty); } }
        public bool IsMoving { get { return Spring.IsMoving(this, ValueProperty); } }
    }
}
