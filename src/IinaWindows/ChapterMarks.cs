using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace IinaWindows
{
    /// <summary>Repères des chapitres, dessinés derrière la barre de progression.</summary>
    public sealed class ChapterMarks : FrameworkElement
    {
        /// <summary>Demi-largeur du pouce du curseur (App.xaml) : son centre ne va pas jusqu'aux bords.</summary>
        public const double ThumbRadius = 5;

        private const double MarkWidth = 2;
        private const double MarkHeight = 10;
        private const double MinGap = 4;

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill), typeof(Brush), typeof(ChapterMarks),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private IReadOnlyList<double> _times = Array.Empty<double>();
        private double _duration;

        public Brush Fill
        {
            get => (Brush)GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        public void Show(IReadOnlyList<double> times, double duration)
        {
            _times = times;
            _duration = duration;
            InvalidateVisual();
        }

        /// <summary>Position horizontale d'un instant sur une barre de cette largeur, alignée sur le centre du pouce.</summary>
        public static double ToX(double time, double duration, double width) =>
            ThumbRadius + Math.Max(0, Math.Min(1, time / duration)) * (width - 2 * ThumbRadius);

        /// <summary>Instant désigné par une position horizontale (inverse de <see cref="ToX"/>).</summary>
        public static double ToTime(double x, double duration, double width) =>
            Math.Max(0, Math.Min(1, (x - ThumbRadius) / (width - 2 * ThumbRadius))) * duration;

        protected override void OnRender(DrawingContext drawing)
        {
            if (_duration <= 0 || ActualWidth <= 2 * ThumbRadius) return;

            double last = double.NegativeInfinity;
            foreach (double time in _times)
            {
                if (time < 1 || time > _duration - 1) continue;   // le début et la fin se voient déjà
                double x = Math.Round(ToX(time, _duration, ActualWidth) - MarkWidth / 2);
                if (x - last < MinGap) continue;                  // trop serrés, ils formeraient un trait plein
                drawing.DrawRectangle(Fill, null, new Rect(x, Math.Round((ActualHeight - MarkHeight) / 2), MarkWidth, MarkHeight));
                last = x;
            }
        }
    }
}
