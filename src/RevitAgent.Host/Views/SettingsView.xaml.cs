namespace RevitAgent.Host.Views;

using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>Settings: the sections in one scrolling column, with an index that always shows the section being read.</summary>
public partial class SettingsView : UserControl
{
    /// <summary>A section counts as reached when its title is this far below the top edge.</summary>
    private const double ReadingLine = 90;
    private const double JumpMargin = 22;

    private const double JumpMilliseconds = 260;

    private readonly Stopwatch _jump = new();
    private RadioButton? _target;
    private bool _marking;
    private double _from;
    private double _to;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => MarkCurrent();
    }

    private RadioButton[] Entries => Toc.Children.OfType<RadioButton>().ToArray();

    private FrameworkElement[] Parts => Sections.Children.OfType<FrameworkElement>().ToArray();

    private double TopOf(FrameworkElement section) => section.TranslatePoint(default, Scroller).Y;

    /// <summary>Choosing an entry of the index (mouse, keyboard or a screen reader) scrolls there; it stays marked until the owner scrolls.</summary>
    private void Jump(object sender, RoutedEventArgs e)
    {
        if (_marking)
        {
            return;
        }

        _target = (RadioButton)sender;
        StopJump();
        _from = Scroller.VerticalOffset;
        _to = Math.Clamp(_from + TopOf(Parts[Array.IndexOf(Entries, _target)]) - JumpMargin, 0, Scroller.ScrollableHeight);
        if (!SystemParameters.ClientAreaAnimation)
        {
            Scroller.ScrollToVerticalOffset(_to);
            return;
        }

        _jump.Restart();
        CompositionTarget.Rendering += JumpFrame;
    }

    private void JumpFrame(object? sender, EventArgs e)
    {
        var rest = 1 - Math.Min(1, _jump.Elapsed.TotalMilliseconds / JumpMilliseconds);
        Scroller.ScrollToVerticalOffset(_to - ((_to - _from) * rest * rest));
        if (rest <= 0)
        {
            StopJump();
        }
    }

    private void StopJump() => CompositionTarget.Rendering -= JumpFrame;

    private void OwnerScrolls(object sender, InputEventArgs e)
    {
        StopJump();
        _target = null;
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e) => MarkCurrent();

    /// <summary>
    /// Marks the last section whose title is above the reading line. Near the end the line moves down just far enough for the
    /// last sections to be reached too, because the page cannot scroll them up to the top.
    /// </summary>
    private void MarkCurrent()
    {
        if (!IsLoaded || Parts.Length == 0 || Scroller.ViewportHeight <= 0)
        {
            return;
        }

        var left = Scroller.ScrollableHeight - Scroller.VerticalOffset;
        var end = Math.Max(ReadingLine, TopOf(Parts[^1]) - left + 12);
        var line = ReadingLine + ((end - ReadingLine) * Math.Max(0, 1 - (left / Scroller.ViewportHeight)));
        var current = Math.Max(0, Array.FindLastIndex(Parts, p => TopOf(p) <= line));
        _marking = true;
        (_target ?? Entries[current]).IsChecked = true;
        _marking = false;
    }
}
