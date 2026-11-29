using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Tsume.App.Theme;

namespace Tsume.App.Controls;

/// <summary>
/// Renders either a Segoe Fluent Icons character or a custom vector icon registered in <see cref="Glyphs"/>,
/// sized to match the surrounding icon font metrics.
/// </summary>
public sealed class GlyphIcon : Control
{
    /// <summary>
    /// Optical scale factor for solid filled vector icons inside the <see cref="Control.FontSize"/> em-box,
    /// keeping them visually balanced with thin-stroke Segoe Fluent Icons.
    /// </summary>
    internal const double VectorScale = 0.85;

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(GlyphIcon),
        new PropertyMetadata("", OnVisualPropertyChanged));

    static GlyphIcon()
    {
        FontSizeProperty.OverrideMetadata(
            typeof(GlyphIcon),
            new FrameworkPropertyMetadata(18.0, OnVisualPropertyChanged));
    }

    private TextBlock? _text;
    private FrameworkElement? _vectorHost;
    private Path? _vector;

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _text = GetTemplateChild("PART_Text") as TextBlock;
        _vectorHost = GetTemplateChild("PART_VectorHost") as FrameworkElement;
        _vector = GetTemplateChild("PART_Vector") as Path;
        SyncVisual();
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((GlyphIcon)d).SyncVisual();

    private void SyncVisual()
    {
        if (_text is null || _vectorHost is null || _vector is null) return;

        if (Glyphs.TryGetVector(Glyph, out var geometry))
        {
            var size = Math.Max(1.0, Math.Round(FontSize * VectorScale, 2));
            _text.Visibility = Visibility.Collapsed;
            _vector.Data = geometry;
            _vector.Width = size;
            _vector.Height = size;
            _vectorHost.Visibility = Visibility.Visible;
        }
        else
        {
            _vectorHost.Visibility = Visibility.Collapsed;
            _vector.Data = null;
            _text.Visibility = Visibility.Visible;
        }
    }
}
