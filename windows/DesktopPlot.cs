using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScottPlot.WPF;

namespace EONStudio;

internal static class DesktopPlot
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(WpfPlot),Control.PreviewMouseDoubleClickEvent,
            new MouseButtonEventHandler(Open),true);

    static void Open(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left||sender is not WpfPlot chart||
           Window.GetWindow(chart) is not Window owner||owner is NativeFigure)return;
        e.Handled=true;
        NativeFigure.Open(owner,chart);
    }
}
