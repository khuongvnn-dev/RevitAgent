using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RevitAgent.Tests.Host;

public class ControlStyleTests
{
    /// <summary>Seen live on 2026-12-24: the time limit read "GrantDurationOption { Label = 1 hour, ... }" and pushed the rest away.</summary>
    [Fact]
    public Task AClosedList_ShowsTheDisplayMember_NotTheWholeItem() => UiThread.RunAsync(() =>
    {
        var styles = (ResourceDictionary)Application.LoadComponent(new Uri("/RevitAgent.Host;component/Resources/Themes/Controls.xaml", UriKind.Relative));
        var list = new ComboBox
        {
            Style = (Style)styles[typeof(ComboBox)],
            ItemsSource = new[] { new { Label = "15 minutes", Minutes = 15 }, new { Label = "1 hour", Minutes = 60 } },
            DisplayMemberPath = "Label",
            SelectedIndex = 1,
        };
        list.Resources.MergedDictionaries.Add(styles);
        list.Measure(new Size(400, 100));
        list.Arrange(new Rect(list.DesiredSize));
        list.UpdateLayout();

        Assert.Equal("1 hour", Assert.Single(Texts(list)));
        return Task.CompletedTask;
    });

    /// <summary>Seen live on 2026-12-25: made smaller, the window showed rows of the old width, and the text of an opened log line ran out of it.</summary>
    [Fact]
    public Task Rows_AreAsWideAsTheList_AlsoAfterItGotSmaller() => UiThread.RunAsync(async () =>
    {
        var styles = (ResourceDictionary)Application.LoadComponent(new Uri("/RevitAgent.Host;component/Resources/Themes/Controls.xaml", UriKind.Relative));
        var line = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Expander IsExpanded="{Binding Open, Mode=OneWay}">
                    <Expander.Header><TextBlock Text="{Binding Text}" TextWrapping="Wrap"/></Expander.Header>
                    <TextBox Text="{Binding Text, Mode=OneWay}" IsReadOnly="True" TextWrapping="Wrap" Margin="91,0,0,8" MaxHeight="260" VerticalScrollBarVisibility="Auto"/>
                </Expander>
            </DataTemplate>
            """);
        var list = new ListBox
        {
            Style = (Style)styles["Rows"],
            Padding = new Thickness(28, 0, 16, 24),
            ItemTemplate = line,
            ItemsSource = Enumerable.Range(0, 200).Select(i => new { Text = i is 3 or 6 or 9 or 16 ? string.Join(' ', Enumerable.Repeat("word", 300)) : "line " + i, Open = i is 3 or 6 or 9 or 16 }).ToArray(),
        };
        list.Resources.MergedDictionaries.Add(styles);

        var page = new UserControl { Content = list };
        var host = new Grid { Children = { page } };

        // the window is made larger, another page is opened, the window is made smaller, this page is opened again
        foreach (var (width, height, seen) in new[] { (1200.0, 700.0, true), (1236, 900, true), (1236, 900, false), (1200, 700, false), (916, 480, false), (916, 480, true), (1100, 480, true) })
        {
            page.Visibility = seen ? Visibility.Visible : Visibility.Collapsed;
            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
            for (var i = 0; seen && i < 5; i++)
            {
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(i));
                Assert.InRange(row.ActualWidth, width - 80, width - 44); // 44: the padding; the rest is the scroll bar
                foreach (var text in Parts<TextBox>(row))
                {
                    Assert.InRange(text.TranslatePoint(new Point(text.ActualWidth, 0), row).X, 200, row.ActualWidth + 0.5);
                    Assert.InRange(text.GetRectFromCharacterIndex(text.GetCharacterIndexFromLineIndex(1) - 2).Right, 200, text.ActualWidth); // the text is broken for the new width too
                }
            }
        }
    });

    private static IEnumerable<T> Parts<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            foreach (var found in child is T part ? [part] : Parts<T>(child))
            {
                yield return found;
            }
        }
    }

    private static IEnumerable<string> Texts(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock text)
            {
                yield return text.Text;
            }

            foreach (var inner in Texts(child))
            {
                yield return inner;
            }
        }
    }
}
