using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FHUCDownloader;

/// <summary>
/// A Lucide icon (LucideIcons.cs): 24 x 24 line art drawn as round strokes in the inherited text colour,
/// so it follows a button's hover and disabled colours like its text does.
/// </summary>
sealed class Icon : FrameworkElement
{
    static readonly Dictionary<string, Geometry> Cache = new();

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string),
        typeof(Icon), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double),
        typeof(Icon), new FrameworkPropertyMetadata(18.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeWidthProperty = DependencyProperty.Register(nameof(StrokeWidth), typeof(double),
        typeof(Icon), new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Icon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Drawn size in px (the icon is square).</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    /// <summary>Stroke on the 24 px grid (Lucide's own is 2).</summary>
    public double StrokeWidth { get => (double)GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double),
        typeof(Icon), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    /// <summary>Space after the icon (only when there is one): for icons in front of text.</summary>
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    public Icon()
    {
        SnapsToDevicePixels = true;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    static Geometry Get(string kind)
    {
        if (string.IsNullOrEmpty(kind)) return null;
        if (Cache.TryGetValue(kind, out var g)) return g;
        g = LucideIcons.Data.TryGetValue(kind, out var data) ? Geometry.Parse(data) : null;
        g?.Freeze();
        return Cache[kind] = g;
    }

    protected override Size MeasureOverride(Size available) => Get(Kind) == null ? new Size(0, 0) : new Size(Size + Gap, Size);

    protected override void OnRender(DrawingContext dc)
    {
        var g = Get(Kind);
        if (g == null) return;
        var pen = new Pen(Foreground, StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(Size / 24, Size / 24));
        dc.DrawGeometry(null, pen, g);
        dc.Pop();
    }
}

/// <summary>
/// Upper-case text with letter spacing (WPF has no tracking of its own): captions, buttons, labels.
/// Font properties inherit like a TextBlock's.
/// </summary>
sealed class TrackedText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string),
        typeof(TrackedText), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackingProperty = DependencyProperty.Register(nameof(Tracking), typeof(double),
        typeof(TrackedText), new FrameworkPropertyMetadata(0.08, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UpperProperty = DependencyProperty.Register(nameof(Upper), typeof(bool),
        typeof(TrackedText), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(TrackedText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(TrackedText),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(TrackedText),
        new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(TrackedText),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Extra space between letters, in em.</summary>
    public double Tracking { get => (double)GetValue(TrackingProperty); set => SetValue(TrackingProperty, value); }
    public bool Upper { get => (bool)GetValue(UpperProperty); set => SetValue(UpperProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    string Shown => Upper ? (Text ?? "").ToUpperInvariant() : Text ?? "";

    IEnumerable<(FormattedText Ft, double X)> Layout()
    {
        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tf = new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal);
        var gap = Tracking * FontSize;
        double x = 0;
        foreach (var ch in Shown)
        {
            var ft = new FormattedText(ch.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, FontSize, Foreground, dip);
            yield return (ft, x);
            x += ft.WidthIncludingTrailingWhitespace + gap;
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = 0, h = 0;
        var gap = Tracking * FontSize;
        foreach (var (ft, x) in Layout())
        {
            w = x + ft.WidthIncludingTrailingWhitespace;
            h = Math.Max(h, ft.Height);
        }
        if (h == 0)
        {
            var ft = new FormattedText("X", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, Foreground,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            h = ft.Height;
        }
        return new Size(Math.Ceiling(w), Math.Ceiling(h));
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var (ft, x) in Layout()) dc.DrawText(ft, new Point(x, 0));
    }
}

/// <summary>
/// Flat progress bar: the muted accent while running, bone at 40 % when paused, on a faint track.
/// No gradient, no glow, nothing on the leading edge. Indeterminate: a flat segment sliding across.
/// </summary>
sealed class ProgressLine : FrameworkElement
{
    double value, phase = 0.4; // the sliding segment starts in view
    bool paused, indeterminate, hooked;
    TimeSpan last;

    public ProgressLine()
    {
        Height = 4;
        SnapsToDevicePixels = true;
        IsVisibleChanged += (_, _) => Hook();
        Unloaded += (_, _) => { indeterminate = false; Hook(); };
    }

    public double Value { get => value; set { this.value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1); InvalidateVisual(); } }
    public bool Paused { get => paused; set { paused = value; InvalidateVisual(); } }
    public bool Indeterminate { get => indeterminate; set { indeterminate = value; Hook(); InvalidateVisual(); } }

    void Hook()
    {
        var want = indeterminate && IsVisible && !DevChecks.Rendering;
        if (want == hooked) return;
        hooked = want;
        last = TimeSpan.Zero;
        if (want) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
    }

    void Tick(object sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = last == TimeSpan.Zero ? 0 : (now - last).TotalSeconds;
        last = now;
        phase = (phase + dt * 0.5) % 1.3;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Theme.Brush("C.Line12"), null, new Rect(0, 0, w, h));
        if (indeterminate)
        {
            var sw = w * 0.3;
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            dc.DrawRectangle(Theme.Brush("C.Accent"), null, new Rect((phase - 0.3) * w, 0, sw, h));
            dc.Pop();
            return;
        }
        var fw = Math.Round(w * value);
        if (fw < 1) return;
        dc.DrawRectangle(paused ? new SolidColorBrush(Color.FromArgb(0x66, 0xED, 0xEB, 0xE7)) : Theme.Brush("C.Accent"), null, new Rect(0, 0, fw, h));
    }
}

/// <summary>
/// The last minute of the download, like Steam's: network speed as a bone line over a fill that reaches the floor, and
/// disk writes as a muted-gold line on top, both on one scale. No baseline of its own: it rests on whatever is under it
/// (the footer's hairline in the dock). The newest sample is at the right edge.
/// </summary>
sealed class SpeedGraph : FrameworkElement
{
    const int Capacity = 120; // samples, one per tick (500 ms) = 1 minute
    readonly List<(double Net, double Disk)> samples = new();

    /// <summary>Highest network speed in view.</summary>
    public double Peak { get; private set; }

    public void Add(double netBytesPerSecond, double diskBytesPerSecond)
    {
        samples.Add((Math.Max(0, netBytesPerSecond), Math.Max(0, diskBytesPerSecond)));
        if (samples.Count > Capacity) samples.RemoveAt(0);
        Peak = samples.Max(s => s.Net);
        InvalidateVisual();
    }

    public void Clear()
    {
        samples.Clear();
        Peak = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (samples.Count < 2) return;

        var top = Math.Max(samples.Max(s => Math.Max(s.Net, s.Disk)), 1024 * 1024);
        var step = w / (Capacity - 1);
        var x0 = w - (samples.Count - 1) * step;
        // the highest point reaches 85 % of the height: a little air above the line
        Point P(int i, bool disk) => new(x0 + i * step, h - (disk ? samples[i].Disk : samples[i].Net) / top * h * 0.85);

        StreamGeometry Line(bool disk, bool closed)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(closed ? new Point(x0, h) : P(0, disk), closed, closed);
                for (var i = closed ? 0 : 1; i < samples.Count; i++) c.LineTo(P(i, disk), true, true);
                if (closed) c.LineTo(new Point(w, h), true, false);
            }
            g.Freeze();
            return g;
        }

        // the fill stays visible down to the floor, so the graph sits on it instead of floating
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x2C, 0xED, 0xEB, 0xE7), Color.FromArgb(0x0E, 0xED, 0xEB, 0xE7), 90), null, Line(false, true));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xD9, 0xED, 0xEB, 0xE7)), 1.25) { LineJoin = PenLineJoin.Round }, Line(false, false));
        dc.DrawGeometry(null, new Pen(Theme.Brush("C.Accent"), 1.5) { LineJoin = PenLineJoin.Round }, Line(true, false));
    }
}

/// <summary>Small rotating arc for "busy".</summary>
sealed class Spinner : FrameworkElement
{
    readonly RotateTransform rotate = new();
    readonly DoubleAnimation spin = new(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };

    public Spinner()
    {
        Width = Height = 16;
        RenderTransform = rotate;
        RenderTransformOrigin = new Point(0.5, 0.5);
        IsVisibleChanged += (_, _) =>
            rotate.BeginAnimation(RotateTransform.AngleProperty, IsVisible && !DevChecks.Rendering ? spin : null);
    }

    public Brush Stroke { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Math.Min(ActualWidth, ActualHeight) / 2 - 1.5;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(Theme.Brush("C.Track"), 2), c, r, r);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
            ctx.ArcTo(new Point(c.X + r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke ?? Theme.Brush("C.Bone"), 1.6) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }, g);
    }
}

/// <summary>Design renders only: forces a control's look ("Hover", "Pressed", "Disabled") without a mouse.</summary>
static class Preview
{
    public static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(string), typeof(Preview), new FrameworkPropertyMetadata(""));
    public static string GetState(DependencyObject o) => (string)o.GetValue(StateProperty);
    public static void SetState(DependencyObject o, string v) => o.SetValue(StateProperty, v);
}

/// <summary>Ui.Icon on a button: a Lucide icon drawn before its text (CapsContent in Theme.xaml). Empty = no icon, no space.</summary>
/// <summary>
/// Whether the keyboard focus ring (Theme.xaml FocusRing) shows. WPF keeps it on a control until focus moves, so after
/// a Tab it stayed even while the mouse was used. Now: hidden on any mouse press, shown again on a navigation key
/// (Tab, arrows, Space, Enter, Escape, Home/End, Page Up/Down). Focus doesn't move, so Tab carries on from the same place.
/// </summary>
public sealed class FocusCue : System.ComponentModel.INotifyPropertyChanged
{
    public static FocusCue Instance { get; } = new();
    bool visible = true;

    public Visibility RingVisibility => visible ? Visibility.Visible : Visibility.Hidden;
    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

    void Set(bool v)
    {
        if (visible == v) return;
        visible = v;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(RingVisibility)));
    }

    /// <summary>Once, at startup: watches every window's mouse and keyboard input.</summary>
    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent,
            new System.Windows.Input.MouseButtonEventHandler((_, _) => Instance.Set(false)), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent,
            new System.Windows.Input.KeyEventHandler((_, e) =>
            {
                if (e.Key is System.Windows.Input.Key.Tab or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right
                    or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down or System.Windows.Input.Key.Space
                    or System.Windows.Input.Key.Enter or System.Windows.Input.Key.Escape or System.Windows.Input.Key.Home
                    or System.Windows.Input.Key.End or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown)
                    Instance.Set(true);
            }), true);
    }
}

static class Ui
{
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(""));
    public static string GetIcon(DependencyObject o) => (string)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string v) => o.SetValue(IconProperty, v);
}

enum Tone { Info, Busy, Good, Warn, Bad }

/// <summary>One line of feedback under a form: spinner or icon, then the message. Collapses when empty.</summary>
sealed class StatusRow : Grid
{
    readonly Spinner spin = new() { Width = 13, Height = 13, Margin = new Thickness(0, 3, 10, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly Icon icon = new() { Size = 15, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20 };

    public StatusRow()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        text.SetResourceReference(TextBlock.FontFamilyProperty, "F.Body");
        SetColumn(text, 1);
        Children.Add(spin);
        Children.Add(icon);
        Children.Add(text);
        Set("");
    }

    public string Text => text.Text;
    public Tone Tone { get; private set; }

    public void Set(string message, Tone tone = Tone.Info)
    {
        Tone = tone;
        text.Text = message ?? "";
        Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        spin.Visibility = tone == Tone.Busy ? Visibility.Visible : Visibility.Collapsed;
        icon.Visibility = tone is Tone.Good or Tone.Warn or Tone.Bad ? Visibility.Visible : Visibility.Collapsed;
        icon.Kind = tone switch { Tone.Good => "circle-check", Tone.Warn => "triangle-alert", Tone.Bad => "circle-x", _ => "" };
        // monochrome: only errors are coloured
        icon.Foreground = tone == Tone.Bad ? Theme.Brush("C.Error") : Theme.Brush("C.Bone");
        text.Foreground = tone switch
        {
            Tone.Bad => Theme.Brush("C.Error"),
            Tone.Good or Tone.Warn => Theme.Brush("C.Bone"),
            _ => Theme.Brush("C.Bone70"),
        };
    }

    public void Clear() => Set("");
}

/// <summary>Theme lookups from code (the values live in Theme.xaml).</summary>
static class Theme
{
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key + "B"] ?? Brushes.Magenta;
    public static Color Color(string key) => (Color)Application.Current.Resources[key];
}
