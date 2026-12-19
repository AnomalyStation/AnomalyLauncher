using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Anomaly.Launcher.Views;

public partial class MainWindow : Window
{
    /// <summary>
    /// Pages are laid out for 1280x800 and drawn at this scale in a 1024x640 window. Popups (drawn inside the window, OverlayPopups in
    /// Program.cs) are placed in the window's units and shrunk in place (App.axaml's OverlayPopupHost style).
    /// </summary>
    public const double Scale = 0.8;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        FitDecorations();
        // A small screen or a large Windows scale can leave less room than the window needs: start within the screen's work area.
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is not { } screen)
                return;
            double width = screen.WorkingArea.Width / screen.Scaling, height = screen.WorkingArea.Height / screen.Scaling;
            if (Width <= width && Height <= height)
                return;
            (MinWidth, MinHeight) = (Math.Min(MinWidth, width), Math.Min(MinHeight, height));
            (Width, Height) = (Math.Min(Width, width), Math.Min(Height, height));
            Position = screen.WorkingArea.Position;
        };
    }

    /// <summary>
    /// Space taken by window decorations (the title bar; on Linux also the frame the app draws around the window). The title row
    /// takes the top; the page keeps clear of the rest.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowDecorationMarginProperty)
            FitDecorations();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<VisualLayerManager>("PART_VisualLayerManager") is { Child: { } pages } layers)
        {
            layers.Child = null;
            layers.Child = new LayoutTransformControl { LayoutTransform = new ScaleTransform(Scale, Scale), Child = pages };
        }
    }

    void FitDecorations()
    {
        if (TitleRow == null) // changed while the base window is being built, before this one's parts exist
            return;
        Thickness margin = WindowDecorationMargin * (1 / Scale); // the platform's space, in the scaled pages' units
        TitleRow.Height = margin.Top;
        TitleRow.Margin = new Thickness(margin.Left, 0, margin.Right, 0);
        Page.Margin = new Thickness(margin.Left, 0, margin.Right, margin.Bottom);
    }
}
