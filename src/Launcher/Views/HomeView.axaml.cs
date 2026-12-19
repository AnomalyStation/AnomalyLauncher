using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Anomaly.Launcher.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        // Make the header row at least as wide as its bar so its free column takes the space between the pages and the account;
        // a Viewbox gives its content all the width it wants and would otherwise center the row in a wide window.
        HeaderBar.SizeChanged += (_, e) => HeaderRow.MinWidth = Math.Max(0, e.NewSize.Width - HeaderBar.Padding.Left - HeaderBar.Padding.Right);
        // Follow the newest line of the hosted server's log, as a console does. Scroll after layout; wrapped lines change the height
        // only then.
        HostLog.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                Dispatcher.UIThread.Post(() => HostLog.FindDescendantOfType<ScrollViewer>()?.ScrollToEnd(), DispatcherPriority.Background);
        };
    }
}
