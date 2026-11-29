using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Tsume.App.Theme;
using Tsume.Core.Controller;

namespace Tsume.App.Controls;

/// <summary>
/// Lightweight vector renderer for embedded Kenney Input Prompts SVGs.
/// Preserves the SVG's native 64×64 optical coordinate space so square keys, wide modifiers,
/// round buttons, and mice stay proportionally balanced and crisp at any DPI or panel scale.
/// </summary>
public sealed class InputPromptIcon : FrameworkElement
{
    /// <summary>Opacity applied to inactive base geometry when an SVG also has an active highlight layer (e.g. D-pad direction or mouse button).</summary>
    private const double DimmedBaseOpacity = 0.42;

    public static readonly DependencyProperty KeyCodeProperty = DependencyProperty.Register(
        nameof(KeyCode), typeof(byte), typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(BackButtonKey.UnboundCode,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnGraphicSourceChanged));

    public static readonly DependencyProperty ResourceKeyProperty = DependencyProperty.Register(
        nameof(ResourceKey), typeof(string), typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnGraphicSourceChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(20.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CollapseWhenEmptyProperty = DependencyProperty.Register(
        nameof(CollapseWhenEmpty), typeof(bool), typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.Register(
        nameof(HighlightBrush), typeof(Brush), typeof(InputPromptIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyPropertyKey HasGraphicKey = DependencyProperty.RegisterReadOnly(
        nameof(HasGraphic), typeof(bool), typeof(InputPromptIcon), new PropertyMetadata(false));

    public static readonly DependencyProperty HasGraphicProperty = HasGraphicKey.DependencyProperty;

    private PromptGraphic? _graphic;

    public InputPromptIcon()
    {
        Focusable = false;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public byte KeyCode
    {
        get => (byte)GetValue(KeyCodeProperty);
        set => SetValue(KeyCodeProperty, value);
    }

    public string? ResourceKey
    {
        get => (string?)GetValue(ResourceKeyProperty);
        set => SetValue(ResourceKeyProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public bool CollapseWhenEmpty
    {
        get => (bool)GetValue(CollapseWhenEmptyProperty);
        set => SetValue(CollapseWhenEmptyProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public Brush? HighlightBrush
    {
        get => (Brush?)GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    public bool HasGraphic => (bool)GetValue(HasGraphicProperty);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Colours.Changed += OnColoursChanged;
        InputPrompts.ActiveOemPromptChanged += OnOemPromptChanged;
        ResolveGraphic();
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Colours.Changed -= OnColoursChanged;
        InputPrompts.ActiveOemPromptChanged -= OnOemPromptChanged;
    }

    private void OnColoursChanged() => InvalidateVisual();

    private void OnOemPromptChanged()
    {
        if (string.IsNullOrWhiteSpace(ResourceKey))
        {
            ResolveGraphic();
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private static void OnGraphicSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((InputPromptIcon)d).ResolveGraphic();

    private void ResolveGraphic()
    {
        _graphic = !string.IsNullOrWhiteSpace(ResourceKey)
            ? InputPrompts.Get(ResourceKey)
            : InputPrompts.GetForKey(KeyCode);

        SetValue(HasGraphicKey, _graphic is not null);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_graphic is null && CollapseWhenEmpty)
            return default;

        var side = Math.Max(0.0, Size);
        return new Size(
            Math.Min(side, double.IsInfinity(availableSize.Width) ? side : availableSize.Width),
            Math.Min(side, double.IsInfinity(availableSize.Height) ? side : availableSize.Height));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var graphic = _graphic;
        if (graphic is null || RenderSize.Width <= 0 || RenderSize.Height <= 0) return;

        var scale = Math.Min(RenderSize.Width / graphic.Width, RenderSize.Height / graphic.Height);
        if (scale <= 0) return;

        var dx = (RenderSize.Width - graphic.Width * scale) * 0.5;
        var dy = (RenderSize.Height - graphic.Height * scale) * 0.5;

        var transform = new MatrixTransform(scale, 0, 0, scale, dx, dy);
        transform.Freeze();

        var foreground = Foreground ?? Brushes.White;
        var highlight = HighlightBrush ?? Accent.Brush;

        drawingContext.PushTransform(transform);
        foreach (var layer in graphic.Layers)
        {
            switch (layer.Role)
            {
                case PromptLayerRole.Primary when graphic.HasHighlight:
                    drawingContext.PushOpacity(DimmedBaseOpacity);
                    drawingContext.DrawGeometry(foreground, null, layer.Geometry);
                    drawingContext.Pop();
                    break;

                case PromptLayerRole.Primary:
                    drawingContext.DrawGeometry(foreground, null, layer.Geometry);
                    break;

                case PromptLayerRole.Highlight:
                    drawingContext.DrawGeometry(highlight, null, layer.Geometry);
                    break;

                case PromptLayerRole.Fixed:
                    drawingContext.DrawGeometry(layer.FixedBrush ?? foreground, null, layer.Geometry);
                    break;
            }
        }
        drawingContext.Pop();
    }
}
