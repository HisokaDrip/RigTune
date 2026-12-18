using System;
using System.Windows;
using System.Windows.Media;

namespace RigTune.Ui
{
    /// <summary>A progress ring: a soft track and a glowing accent arc that starts at the top and runs clockwise.</summary>
    class Ring : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Ring),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register("Track", typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty GlowProperty = DependencyProperty.Register("Glow", typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public double Thickness = 10;

        public Ring()
        {
            SetResourceReference(TrackProperty, "BarFree");
            SetResourceReference(FillProperty, "AccentBlend");
            SetResourceReference(GlowProperty, "AccentGlow");
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= Thickness * 2) return;
            var centre = new Point(ActualWidth / 2, ActualHeight / 2);
            double r = (size - Thickness) / 2 - 3;
            dc.DrawEllipse(null, Pen((Brush)GetValue(TrackProperty), Thickness), centre, r, r);

            double v = Math.Max(0, Math.Min(1, Value));
            if (v <= 0.002) return;
            Geometry arc = v >= 0.9995 ? (Geometry)new EllipseGeometry(centre, r, r) : Arc(centre, r, v);
            dc.DrawGeometry(null, Pen((Brush)GetValue(GlowProperty), Thickness + 6), arc); // a soft halo under the arc
            dc.DrawGeometry(null, Pen((Brush)GetValue(FillProperty), Thickness), arc);
        }

        static Pen Pen(Brush brush, double width)
        {
            var p = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            return p;
        }

        static Geometry Arc(Point c, double r, double part)
        {
            double angle = part * 2 * Math.PI - Math.PI / 2;
            var start = new Point(c.X, c.Y - r);
            var end = new Point(c.X + r * Math.Cos(angle), c.Y + r * Math.Sin(angle));
            var g = new StreamGeometry();
            using (StreamGeometryContext s = g.Open())
            {
                s.BeginFigure(start, false, false);
                s.ArcTo(end, new Size(r, r), 0, part > 0.5, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            return g;
        }
    }
}
