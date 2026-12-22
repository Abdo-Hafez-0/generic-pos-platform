using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Client.Desktop.Themes;

namespace UI.Tests;

/// <summary>
/// A button's text stays readable while the mouse is over it and while it is pressed, in both themes (found 2026-12-22: the green buttons
/// got the plain buttons' light face behind their white text).
/// </summary>
public sealed class ButtonColoursTests
{
    private static DependencyPropertyKey Key(Type owner, string field)
        => (DependencyPropertyKey)owner.GetField(field, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(null)!;

    private static double Luminance(Color c)
    {
        static double Part(byte b) { var v = b / 255d; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    private static double Contrast(Brush a, Brush b)
    {
        var (x, y) = (Luminance(((SolidColorBrush)a).Color), Luminance(((SolidColorBrush)b).Color));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Button.Primary")]
    [InlineData("Button.Checkout")]
    public void The_text_is_readable_under_the_mouse_and_pressed(string? style) => WpfThread.Run(() =>
    {
        var app = Application.Current.Resources;
        var over = Key(typeof(UIElement), "IsMouseOverPropertyKey");
        var pressed = Key(typeof(ButtonBase), "IsPressedPropertyKey");
        try
        {
            foreach (var theme in new[] { ThemeKind.Light, ThemeKind.Dark })
            {
                ThemeManager.Apply(app, theme);
                var button = new Button { Content = "Save", Style = (Style)Application.Current.FindResource(style ?? (object)typeof(Button)) };
                var window = new Window { Content = button, Width = 200, Height = 100, Left = -20000, Top = -20000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
                window.Show();
                try
                {
                    var face = (Border)button.Template.FindName("Face", button);
                    var atRest = face.Background;
                    void Readable(string state) => Assert.True(Contrast(face.Background, button.Foreground) >= 4.5,
                        $"{style ?? "a plain button"}, {theme}, {state}: {button.Foreground} on {face.Background}");

                    Readable("at rest");
                    button.SetValue(over, true);
                    Assert.NotEqual(atRest.ToString(), face.Background.ToString());   // the state is really shown
                    Readable("under the mouse");
                    button.SetValue(pressed, true);
                    Readable("pressed");
                }
                finally { window.Close(); }
            }
        }
        finally { ThemeManager.Apply(app, ThemeKind.Light); }
    });
}
