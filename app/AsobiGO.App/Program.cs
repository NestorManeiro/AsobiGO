using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AsobiGO;

class App : Application
{
    public override void Initialize()
    {
        Look.Apply(Settings.Current.Tema);
        static Style For<T>(Func<Selector, Selector> rest, params Setter[] setters) where T : StyledElement
        {
            var s = new Style(x => rest(x.OfType<T>()));
            foreach (var set in setters) s.Setters.Add(set);
            return s;
        }
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Avalonia.Media.Color.Parse("#4FB286"), RegionColor = Avalonia.Media.Color.Parse("#14171A") };
        Styles.Add(theme);
        // El fondo al pasar el ratón y al pulsar lo pone la plantilla del tema: hay que cambiarlo ahí.
        void States(string? name, IBrush fill, IBrush text)
        {
            foreach (var state in new[] { ":pointerover", ":pressed" })
            {
                var s = new Style(x => { var b = x.OfType<Button>(); return (name == null ? b : b.Class(name)).Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"); });
                s.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, fill));
                s.Setters.Add(new Setter(ContentPresenter.ForegroundProperty, text));
                s.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, Look.Edge));
                if (state == ":pressed") s.Setters.Add(new Setter(Visual.OpacityProperty, 0.75));
                Styles.Add(s);
            }
        }
        Styles.Add(For<Button>(x => x, new(Button.BackgroundProperty, Look.Soft), new(Button.BorderBrushProperty, Look.Edge), new(Button.BorderThicknessProperty, new Thickness(0, 0, 0, 3)),
            new(Button.CornerRadiusProperty, new CornerRadius(8)), new(Button.PaddingProperty, new Thickness(12, 6)), new(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand))));
        Styles.Add(For<Button>(x => x.Class("primary"), new(Button.BackgroundProperty, Look.Accent), new(Button.ForegroundProperty, Look.OnAccent), new(Button.FontWeightProperty, FontWeight.SemiBold)));
        Styles.Add(For<Button>(x => x.Class("on"), new(Button.BackgroundProperty, Look.Dim), new(Button.ForegroundProperty, Look.Accent)));
        States(null, Look.Dim, Brushes.White);
        States("primary", Look.Accent, Look.OnAccent);
        States("on", Look.Dim, Look.Accent);
        Styles.Add(For<TabItem>(x => x, new(TabItem.FontSizeProperty, 15.0), new(TabItem.PaddingProperty, new Thickness(10, 0)), new(TabItem.MinHeightProperty, 40.0)));
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
            d.MainWindow = new MainWindow(d.Args?.FirstOrDefault());
        base.OnFrameworkInitializationCompleted();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}
