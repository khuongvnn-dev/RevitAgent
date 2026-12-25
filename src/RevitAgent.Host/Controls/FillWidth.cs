namespace RevitAgent.Host.Controls;

using System.Windows;
using System.Windows.Controls;

/// <summary>
/// Takes the width it is given and asks for none itself. A virtualizing list remembers how wide its rows once wanted to be: after the
/// window got smaller, one opened row with a long text kept every row at the old width, and the text ran out of the window.
/// </summary>
public sealed class FillWidth : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        return double.IsInfinity(constraint.Width) ? size : new Size(0, size.Height);
    }
}
