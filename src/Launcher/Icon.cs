using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Anomaly.Launcher;

/// <summary>
/// A line icon on Lucide's 24x24 grid (the <c>Icon.*</c> geometries in App.axaml), stroked with the inherited foreground.
/// <see cref="Fill"/> also fills it; <see cref="Solid"/> draws a filled shape without a stroke (Simple Icons logos).
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<Icon, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<bool> SolidProperty = AvaloniaProperty.Register<Icon, bool>(nameof(Solid));

    static Icon() => AffectsRender<Icon>(DataProperty, ForegroundProperty, FillProperty, SolidProperty);

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public bool Solid
    {
        get => GetValue(SolidProperty);
        set => SetValue(SolidProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Data == null)
            return;
        double scale = Math.Min(Bounds.Width, Bounds.Height) / 24;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            if (Solid)
                context.DrawGeometry(Foreground, null, Data);
            else
                context.DrawGeometry(Fill, new Pen(Foreground, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Data);
    }
}
