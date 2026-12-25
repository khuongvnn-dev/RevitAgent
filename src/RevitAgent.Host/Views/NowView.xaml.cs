namespace RevitAgent.Host.Views;

using System;
using System.Windows;
using System.Windows.Controls;
using RevitAgent.Host.ViewModels;

/// <summary>The first page. The code-behind only fits the schematic to the width of the window.</summary>
public partial class NowView : UserControl
{
    private const double NarrowBelow = 1180;
    private const double AskWidth = 400;

    public static readonly DependencyProperty IsNarrowProperty = Register(nameof(IsNarrow), false);
    public static readonly DependencyProperty AskColumnsProperty = Register(nameof(AskColumns), 1);
    public static readonly DependencyProperty NodeWidthProperty = Register(nameof(NodeWidth), new GridLength(172));
    public static readonly DependencyProperty GateWidthProperty = Register(nameof(GateWidth), new GridLength(200));
    public static readonly DependencyProperty HubWidthProperty = Register(nameof(HubWidth), new GridLength(132));
    public static readonly DependencyProperty BranchPipeWidthProperty = Register(nameof(BranchPipeWidth), new GridLength(170));

    public NowView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Fit();
        Asks.ItemContainerGenerator.ItemsChanged += (_, _) => Fit();
    }

    /// <summary>The buttons of a branch go under its name.</summary>
    public bool IsNarrow { get => (bool)GetValue(IsNarrowProperty); private set => SetValue(IsNarrowProperty, value); }

    public int AskColumns { get => (int)GetValue(AskColumnsProperty); private set => SetValue(AskColumnsProperty, value); }

    public GridLength NodeWidth { get => (GridLength)GetValue(NodeWidthProperty); private set => SetValue(NodeWidthProperty, value); }

    public GridLength GateWidth { get => (GridLength)GetValue(GateWidthProperty); private set => SetValue(GateWidthProperty, value); }

    public GridLength HubWidth { get => (GridLength)GetValue(HubWidthProperty); private set => SetValue(HubWidthProperty, value); }

    public GridLength BranchPipeWidth { get => (GridLength)GetValue(BranchPipeWidthProperty); private set => SetValue(BranchPipeWidthProperty, value); }

    private static DependencyProperty Register(string name, object initial) =>
        DependencyProperty.Register(name, initial.GetType(), typeof(NowView), new PropertyMetadata(initial));

    private void Fit()
    {
        IsNarrow = ActualWidth < NarrowBelow;
        NodeWidth = new GridLength(IsNarrow ? 150 : 172);
        GateWidth = new GridLength(IsNarrow ? 140 : 200);
        HubWidth = new GridLength(IsNarrow ? 116 : 132);
        BranchPipeWidth = new GridLength(IsNarrow ? 112 : 170);
        AskColumns = Math.Max(1, Math.Min(Asks.Items.Count, (int)(ActualWidth / AskWidth)));
    }
}

/// <summary>A waiting item is either a request for permission or a Revit standing at a dialog.</summary>
public sealed class WaitingTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Approval { get; set; }

    public DataTemplate? Stuck { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item is ApprovalRow ? Approval : Stuck;
}
