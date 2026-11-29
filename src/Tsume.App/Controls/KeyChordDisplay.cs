using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Tsume.App.Input;
using Tsume.App.Theme;
using Tsume.Core.Controller;

namespace Tsume.App.Controls;

/// <summary>
/// Displays a compact horizontal strip of Kenney SVG input prompts for a bound key chord
/// (e.g. [Ctrl] + [C] or [Mouse Left]), falling back to muted text when unbound or when a key has no SVG.
/// </summary>
public sealed class KeyChordDisplay : StackPanel
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(
        nameof(Keys), typeof(IReadOnlyList<byte>), typeof(KeyChordDisplay),
        new PropertyMetadata(null, OnVisualInputChanged));

    public static readonly DependencyProperty FallbackTextProperty = DependencyProperty.Register(
        nameof(FallbackText), typeof(string), typeof(KeyChordDisplay),
        new PropertyMetadata("", OnVisualInputChanged));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(KeyChordDisplay),
        new PropertyMetadata(24.0, OnVisualInputChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(KeyChordDisplay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, OnVisualInputChanged));

    public KeyChordDisplay()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        IsHitTestVisible = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InputPrompts.ActiveOemPromptChanged += Rebuild;
        Rebuild();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        InputPrompts.ActiveOemPromptChanged -= Rebuild;

    public IReadOnlyList<byte>? Keys
    {
        get => (IReadOnlyList<byte>?)GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    public string FallbackText
    {
        get => (string)GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private static void OnVisualInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((KeyChordDisplay)d).Rebuild();

    private void Rebuild()
    {
        Children.Clear();

        var keys = Keys;
        var activeCount = 0;
        if (keys is not null)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                var code = keys[i];
                if (code is 0 or BackButtonKey.UnboundCode) continue;

                if (activeCount > 0)
                    Children.Add(CreateSeparator());

                AddKeyToken(code);
                activeCount++;
            }
        }

        if (activeCount == 0 && !string.IsNullOrEmpty(FallbackText))
        {
            Children.Add(CreateCaption(FallbackText, fontSize: 11, FontWeights.Normal, useFaintFallback: true));
        }
    }

    private void AddKeyToken(byte code)
    {
        if (InputPrompts.TryGetSpec(code, out var spec) && spec.ResourceKey is { } resourceKey
            && InputPrompts.Get(resourceKey) is not null)
        {
            if (!string.IsNullOrEmpty(spec.SummaryPrefix))
            {
                var prefix = CreateCaption(spec.SummaryPrefix, fontSize: 10.5, FontWeights.SemiBold, useFaintFallback: false);
                prefix.Margin = new Thickness(0, 0, 2, 0);
                Children.Add(prefix);
            }

            var icon = new InputPromptIcon
            {
                ResourceKey = resourceKey,
                Size = IconSize,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (Foreground is { } fg) icon.Foreground = fg;
            Children.Add(icon);

            if (!string.IsNullOrEmpty(spec.SummarySuffix))
            {
                var suffix = CreateCaption(spec.SummarySuffix, fontSize: 10.5, FontWeights.SemiBold, useFaintFallback: false);
                suffix.Margin = new Thickness(2, 0, 0, 0);
                Children.Add(suffix);
            }

            return;
        }

        var name = DedicatedActionKeys.FromCode(code).Name;
        Children.Add(CreateCaption(name, fontSize: 11, FontWeights.Medium, useFaintFallback: false));
    }

    private TextBlock CreateSeparator()
    {
        var sep = new TextBlock
        {
            Text = "+",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 3, 0),
            Opacity = 0.6,
        };
        if (TryFindResource("Text.Caption") is Style caption) sep.Style = caption;
        if (Foreground is { } fg) sep.Foreground = fg;
        return sep;
    }

    private TextBlock CreateCaption(string text, double fontSize, FontWeight weight, bool useFaintFallback)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (TryFindResource("Text.Caption") is Style caption) tb.Style = caption;
        if (useFaintFallback)
        {
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Text.Faint");
        }
        else if (Foreground is { } fg)
        {
            tb.Foreground = fg;
        }
        return tb;
    }
}
