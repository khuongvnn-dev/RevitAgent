using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml.Linq;

namespace RevitAgent.Tests.Host;

/// <summary>A screen reader needs a name on the button that opens a line.</summary>
public class ButtonNameTests
{
    [Fact]
    public Task TheButtonOfAnExpander_TakesTheNameOfTheExpander() => UiThread.RunAsync(() =>
    {
        var styles = (ResourceDictionary)Application.LoadComponent(new Uri("/RevitAgent.Host;component/Resources/Themes/Controls.xaml", UriKind.Relative));
        var expander = new Expander { Style = (Style)styles[typeof(Expander)], Header = new Grid() };
        AutomationProperties.SetName(expander, "The AI opened a model");
        expander.Resources.MergedDictionaries.Add(styles);
        expander.Measure(new Size(400, 100));
        expander.Arrange(new Rect(expander.DesiredSize));
        expander.UpdateLayout();

        Assert.Equal("The AI opened a model", UIElementAutomationPeer.CreatePeerForElement(Button(expander)!).GetName());
        return Task.CompletedTask;
    });

    /// <summary>A header that is not plain text gives the button no name of its own.</summary>
    [Fact]
    public void EveryExpanderWithABuiltHeader_HasAName()
    {
        var views = Directory.EnumerateFiles(HostXamlResourceTests.HostFile("Views"), "*.xaml");
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var nameless = views.SelectMany(view => XDocument.Load(view).Descendants(ui + "Expander")
                .Where(e => e.Element(ui + "Expander.Header") is not null && e.Attribute("AutomationProperties.Name") is null)
                .Select(_ => Path.GetFileName(view)))
            .ToArray();

        Assert.Empty(nameless);
    }

    private static ToggleButton? Button(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ToggleButton button)
            {
                return button;
            }

            if (Button(child) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }
}
