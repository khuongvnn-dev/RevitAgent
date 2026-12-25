namespace RevitAgent.Host.Views;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RevitAgent.Host.ViewModels;

/// <summary>The boxes and drawers. The keyboard goes into the box when it opens and back to the button that opened it when it closes.</summary>
public partial class OverlayView : UserControl
{
    private IInputElement? _opener;

    public OverlayView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _opener = Keyboard.FocusedElement;
                Dispatcher.BeginInvoke(() => MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
            }
            else
            {
                (_opener as UIElement)?.Focus();
                _opener = null;
            }
        };
    }

    private void OnFilesOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DataContext is MainViewModel { Report.IsMade: false } ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && DataContext is MainViewModel { Report: { IsMade: false } report })
        {
            report.Add(files);
            e.Handled = true;
        }
    }
}
