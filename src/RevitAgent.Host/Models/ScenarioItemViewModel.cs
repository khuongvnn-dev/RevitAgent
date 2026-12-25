using CommunityToolkit.Mvvm.ComponentModel;
using RevitAgent.Core.Scenario;

namespace RevitAgent.Host.Models;

/// <summary>A scenario of the library, as a line to tick.</summary>
public partial class ScenarioItemViewModel : ObservableObject
{
    public ScenarioItemViewModel(ScenarioLibraryItem item, string lastResult)
    {
        Item = item;
        LastResult = lastResult;
    }

    public ScenarioLibraryItem Item { get; }

    /// <summary>Ticked in "Run scenarios".</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Ticked in "Overnight schedule".</summary>
    [ObservableProperty]
    private bool _isScheduled;

    public string Name => string.IsNullOrWhiteSpace(Item.ScenarioName) ? Item.Name : Item.ScenarioName;

    public string Directory => Item.Directory;

    public string LastResult { get; }

    /// <summary>The name of the row for a screen reader.</summary>
    public override string ToString() => Name;
}
