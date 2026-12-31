using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Swipe
{
    // Картинка, один раз уменьшенная точно под свой размер на экране: в движении её не приходится ужимать на каждом кадре.
    public sealed class Pic : FrameworkElement
    {
        ImageSource full; ImageSource fit; int fitW; readonly bool grow;
        public Pic(ImageSource s, bool grow) { this.grow = grow; full = s; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center; }
        public void Set(ImageSource s) { full = s; fit = null; InvalidateMeasure(); InvalidateVisual(); }

        protected override Size MeasureOverride(Size a)
        {
            if (full == null || full.Width <= 0 || full.Height <= 0) return new Size();
            double k = Math.Min(a.Width / full.Width, a.Height / full.Height);
            if (double.IsInfinity(k) || (!grow && k > 1)) k = 1;
            return new Size(full.Width * k, full.Height * k);
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (full == null || ActualWidth < 1 || ActualHeight < 1) return;
            var src = PresentationSource.FromVisual(this); double dpi = src == null ? 1 : src.CompositionTarget.TransformToDevice.M11;
            int w = (int)Math.Round(ActualWidth * dpi);
            if (fit == null || fitW != w)
            {
                fitW = w; fit = full; var bmp = full as BitmapSource;
                if (bmp != null && bmp.PixelWidth > w * 1.02)
                    try { double k = (double)w / bmp.PixelWidth; var c = new CachedBitmap(new TransformedBitmap(new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0), new ScaleTransform(k, k)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); c.Freeze(); fit = c; }
                    catch (Exception ex) { Log.Write("pic: " + ex.Message); }
            }
            dc.DrawImage(fit, new Rect(0, 0, ActualWidth, ActualHeight));
        }
    }
}
