namespace RevitAgent.Host.Controls;

using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

/// <summary>What a pipe of the schematic says.</summary>
public enum PipeKind
{
    /// <summary>Dashed: not connected.</summary>
    Off,

    /// <summary>Thin: the AI may only read.</summary>
    Thin,

    /// <summary>Thick: the AI may act.</summary>
    Thick,

    /// <summary>Thick with moving marks: the AI is working.</summary>
    Flow,

    /// <summary>Amber: something blocks it.</summary>
    Blocked,
}

/// <summary>A horizontal pipe of the schematic, drawn in the middle of the element. The marks stand still when Windows animations are off.</summary>
public sealed class PipeView : FrameworkElement
{
    private const double MarkGap = 34;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(PipeKind), typeof(PipeView),
        new FrameworkPropertyMetadata(PipeKind.Off, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((PipeView)d).Animate()));

    public static readonly DependencyProperty FlowBrushProperty = Brush(nameof(FlowBrush));
    public static readonly DependencyProperty OffBrushProperty = Brush(nameof(OffBrush));
    public static readonly DependencyProperty BlockedBrushProperty = Brush(nameof(BlockedBrush));
    public static readonly DependencyProperty MarkBrushProperty = Brush(nameof(MarkBrush));

    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        "Offset", typeof(double), typeof(PipeView), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public PipeView()
    {
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => Animate();
    }

    public PipeKind Kind { get => (PipeKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public Brush? FlowBrush { get => (Brush?)GetValue(FlowBrushProperty); set => SetValue(FlowBrushProperty, value); }

    public Brush? OffBrush { get => (Brush?)GetValue(OffBrushProperty); set => SetValue(OffBrushProperty, value); }

    public Brush? BlockedBrush { get => (Brush?)GetValue(BlockedBrushProperty); set => SetValue(BlockedBrushProperty, value); }

    /// <summary>The gaps between the moving pieces: the colour behind the pipe.</summary>
    public Brush? MarkBrush { get => (Brush?)GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(PipeView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private void Animate()
    {
        if (Kind != PipeKind.Flow || !IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(OffsetProperty, null);
            return;
        }

        var run = new DoubleAnimation(0, MarkGap, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(run, 24);
        BeginAnimation(OffsetProperty, run);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var y = Math.Round(ActualHeight / 2);
        var width = ActualWidth;
        if (Kind == PipeKind.Off)
        {
            for (double x = 0; x < width; x += 16)
            {
                dc.DrawRectangle(OffBrush, null, new Rect(x, y - 1, Math.Min(9, width - x), 2));
            }

            return;
        }

        var thick = Kind == PipeKind.Thin ? 2 : 6;
        dc.DrawRectangle(Kind == PipeKind.Blocked ? BlockedBrush : FlowBrush, null, new Rect(0, y - thick / 2d, width, thick));
        if (Kind == PipeKind.Flow)
        {
            for (var x = (double)GetValue(OffsetProperty) - 5; x < width; x += MarkGap)
            {
                var from = Math.Max(0, x);
                var to = Math.Min(width, x + 5);
                if (to > from)
                {
                    dc.DrawRectangle(MarkBrush, null, new Rect(from, y - 3, to - from, 6));
                }
            }
        }
    }
}

/// <summary>A gate valve as in a piping schematic: hollow = open, filled = closed. A picture of the state, not a button.</summary>
public sealed class ValveView : FrameworkElement
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(ValveView), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OpenBrushProperty = Brush(nameof(OpenBrush));
    public static readonly DependencyProperty ClosedBrushProperty = Brush(nameof(ClosedBrush));
    public static readonly DependencyProperty BodyBrushProperty = Brush(nameof(BodyBrush));

    private static readonly Geometry Body = Geometry.Parse("M3,6 L3,28 L21,17 Z M39,6 L39,28 L21,17 Z");
    private static readonly Geometry Stem = Geometry.Parse("M21,17 L21,3 M13,3 L29,3");

    public ValveView()
    {
        Width = 46;
        Height = 34;
    }

    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    public Brush? OpenBrush { get => (Brush?)GetValue(OpenBrushProperty); set => SetValue(OpenBrushProperty, value); }

    public Brush? ClosedBrush { get => (Brush?)GetValue(ClosedBrushProperty); set => SetValue(ClosedBrushProperty, value); }

    /// <summary>The colour behind the valve; it interrupts the pipe and fills an open body.</summary>
    public Brush? BodyBrush { get => (Brush?)GetValue(BodyBrushProperty); set => SetValue(BodyBrushProperty, value); }

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ValveView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(BodyBrush, null, new Rect(0, 0, 46, 34));
        var line = IsOpen ? OpenBrush : ClosedBrush;
        var pen = new Pen(line, 2.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushTransform(new TranslateTransform(2, 0));
        dc.DrawGeometry(IsOpen ? BodyBrush : line, pen, Body);
        dc.DrawGeometry(null, pen, Stem);
        dc.Pop();
    }
}
