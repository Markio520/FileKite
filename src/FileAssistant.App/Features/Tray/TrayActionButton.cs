using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Tray;

public sealed class TrayActionButton : Button
{
    // Scale the vector geometry before stroking it so 15-DIP icons stay sharp at fractional DPI.
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(TrayActionButton),
        new PropertyMetadata(null, (_, args) =>
        {
            if (args.NewValue is Geometry glyph) glyph.Transform = new ScaleTransform { ScaleX = 15d / 24, ScaleY = 15d / 24 };
        }));
    public Geometry Glyph { get => (Geometry)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public static readonly DependencyProperty TrailingProperty = DependencyProperty.Register(nameof(Trailing), typeof(UIElement), typeof(TrayActionButton), new PropertyMetadata(null));
    public UIElement? Trailing { get => (UIElement?)GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }
}
