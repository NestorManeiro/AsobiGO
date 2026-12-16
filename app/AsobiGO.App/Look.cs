using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AsobiGO;

// Los tres primeros colores son de la interfaz; Shell y Key, de la consola que rodea al juego.
sealed record Theme(string Name, string Bg, string Surface, string Card, string Soft, string Accent, string OnAccent, string ShellTop, string ShellBottom, string Key);

// Aspecto e idioma, en datos/ajustes.json. La primera vez, el idioma de Windows: español o, si es otro, inglés.
sealed record Settings(string Tema = "Uva", string Imagen = "Suave", bool Consola = true, bool Completa = false, string Idioma = "es", bool Romaji = false)
{
    static readonly string file = Path.Combine(Paths.Data, "ajustes.json");
    public static Settings Current { get; private set; } = File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file))! : new(Idioma: System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en");

    public static void Save(Settings s)
    {
        Current = s;
        File.WriteAllText(file, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
    }
}

// Pinceles compartidos por toda la interfaz: al cambiar de tema se cambia su color.
static class Look
{
    public static readonly Theme[] Themes =
    [
        new("Uva", "#17132B", "#1E1938", "#2A2350", "#3D3470", "#B9A5FF", "#1B1436", "#6D5BC4", "#43358C", "#221B45"),
        new("Menta", "#111316", "#181B1F", "#22262B", "#34393F", "#7FD4A8", "#10231A", "#4FA98A", "#2A6B58", "#14342B"),
        new("Frambuesa", "#231019", "#2C1521", "#3D1E2E", "#5A2D44", "#FF8FB1", "#3A0F20", "#C7406F", "#7E2145", "#3D0F22"),
        new("Ártico", "#0F1A24", "#142330", "#1D3142", "#2C475E", "#7CC7FF", "#0B2233", "#DCE6EE", "#9FB3C4", "#3A4C5C"),
        new("Atardecer", "#22140F", "#2B1A13", "#3B251B", "#573828", "#FFB066", "#3A1C08", "#E8743B", "#A43A2A", "#4A1712"),
    ];

    public static Theme Theme { get; private set; } = Themes[0];
    public static readonly SolidColorBrush Bg = new(), Surface = new(), Card = new(), Soft = new(), Accent = new(), OnAccent = new(), Dim = new(), Muted = new(Color.Parse("#A9AEB6"));
    public static readonly IBrush Edge = new SolidColorBrush(Color.Parse("#66000000"));

    public static void Apply(string name)
    {
        Theme = Themes.FirstOrDefault(t => t.Name == name) ?? Themes[0];
        Bg.Color = Color.Parse(Theme.Bg);
        Surface.Color = Color.Parse(Theme.Surface);
        Card.Color = Color.Parse(Theme.Card);
        Soft.Color = Color.Parse(Theme.Soft);
        Accent.Color = Color.Parse(Theme.Accent);
        OnAccent.Color = Color.Parse(Theme.OnAccent);
        var a = Accent.Color;
        Dim.Color = Color.FromArgb(70, a.R, a.G, a.B);
        foreach (var k in new[] { "", "Dark1", "Dark2", "Dark3", "Light1", "Light2", "Light3" }) Application.Current!.Resources["SystemAccentColor" + k] = a;
    }

    static readonly string[] tile =
    [
        "................", "...##...........", "...##...........", ".######.........", ".######.........", "...##...........", "...##...........", "................",
        "................", "...........##...", "..........####..", ".........######.", ".........######.", "..........####..", "...........##...", "................",
    ];

    // Fondo con dibujo de píxeles, del color del tema.
    public static IBrush Pattern()
    {
        const int dot = 3;
        int n = tile.Length * dot;
        Color bg = Bg.Color, on = Card.Color;
        uint Pack(Color c) => 0xFF000000u | (uint)c.B << 16 | (uint)c.G << 8 | c.R;
        uint mid = Pack(Color.FromRgb((byte)((bg.R * 3 + on.R * 2) / 5), (byte)((bg.G * 3 + on.G * 2) / 5), (byte)((bg.B * 3 + on.B * 2) / 5)));
        var px = new int[n * n];
        for (int y = 0; y < n; ++y)
            for (int x = 0; x < n; ++x) px[y * n + x] = (int)(tile[y / dot][x / dot] == '#' ? mid : Pack(bg));
        var b = new WriteableBitmap(new PixelSize(n, n), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using (var fb = b.Lock())
            for (int y = 0; y < n; ++y) Marshal.Copy(px, y * n, fb.Address + y * fb.RowBytes, n);
        return new ImageBrush(b) { TileMode = TileMode.Tile, Stretch = Stretch.Fill, DestinationRect = new RelativeRect(0, 0, n, n, RelativeUnit.Absolute) };
    }
}

// Títulos con letra de píxeles (5×7), sin depender de ninguna fuente instalada.
sealed class PixelText(string text, double dot, IBrush color) : Control
{
    static readonly Dictionary<char, string> font = new()
    {
        ['A'] = "7E1111117E", ['B'] = "7F49494936", ['C'] = "3E41414122", ['D'] = "7F4141221C", ['E'] = "7F49494941", ['F'] = "7F09090901", ['G'] = "3E4149497A",
        ['H'] = "7F0808087F", ['I'] = "417F41", ['J'] = "2040413F01", ['K'] = "7F08142241", ['L'] = "7F40404040", ['M'] = "7F020C027F", ['N'] = "7F0408107F",
        ['O'] = "3E4141413E", ['P'] = "7F09090906", ['Q'] = "3E4151215E", ['R'] = "7F09192946", ['S'] = "4649494931", ['T'] = "01017F0101", ['U'] = "3F4040403F",
        ['V'] = "1F2040201F", ['W'] = "3F4038403F", ['X'] = "6314081463", ['Y'] = "0708700807", ['Z'] = "6151494543", [' '] = "000000",
    };

    readonly byte[][] glyphs = text.ToUpperInvariant().Where(font.ContainsKey).Select(c => Convert.FromHexString(font[c])).ToArray();

    protected override Size MeasureOverride(Size _) => new((glyphs.Sum(g => g.Length + 1) - 1) * dot + dot, 8 * dot);

    public override void Render(DrawingContext c)
    {
        foreach (var (brush, shift) in new[] { (Look.Edge, dot), (color, 0.0) })
        {
            double x = shift;
            foreach (var g in glyphs)
            {
                foreach (var column in g)
                {
                    for (int y = 0; y < 7; ++y)
                        if ((column >> y & 1) != 0) c.FillRectangle(brush, new Rect(x, y * dot + shift, dot, dot));
                    x += dot;
                }
                x += dot;
            }
        }
    }
}

// La consola que rodea al juego. Si hay sitio a los lados, dibuja los botones, que se hunden al pulsarlos.
sealed class ConsoleFrame : Control
{
    public const double Pad = 16;
    uint keys;

    public void Press(uint now)
    {
        if (now == keys) return;
        keys = now;
        InvalidateVisual();
    }

    public override void Render(DrawingContext c)
    {
        var all = new Rect(Bounds.Size);
        if (!Settings.Current.Consola) { c.FillRectangle(Look.Bg, all); return; }
        Draw(c, all, Look.Theme, keys);
    }

    public static void Draw(DrawingContext c, Rect all, Theme t, uint keys, double pad = Pad)
    {
        Color top = Color.Parse(t.ShellTop), bottom = Color.Parse(t.ShellBottom);
        c.FillRectangle(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.35, 1, RelativeUnit.Relative),
            GradientStops = { new(top, 0), new(bottom, 1) },
        }, all);
        var key = new SolidColorBrush(Color.Parse(t.Key));
        var accent = new SolidColorBrush(Color.Parse(t.Accent));
        var light = new SolidColorBrush(Colors.White, 0.22);
        var dark = new SolidColorBrush(Colors.Black, 0.28);

        double k = Math.Min((all.Width - pad * 2) / 240, (all.Height - pad * 2) / 160);
        if (k <= 0) return;
        var game = all.CenterRect(new Rect(0, 0, 240 * k, 160 * k));
        c.DrawRectangle(new SolidColorBrush(Color.Parse("#0B0B10")), new Pen(dark, pad / 8), game.Inflate(pad * 0.6), pad * 0.6, pad * 0.6);

        double side = game.X - all.X - pad * 0.6, below = all.Bottom - game.Bottom - pad * 0.6;
        bool On(GbaKey b) => (keys & (uint)b) != 0;
        void Round(Point p, double r, IBrush fill, bool on)
        {
            c.DrawEllipse(dark, null, p + new Point(0, r * 0.16), r, r);
            c.DrawEllipse(fill, null, on ? p + new Point(0, r * 0.12) : p, r, r);
            if (!on) c.DrawEllipse(light, null, p - new Point(r * 0.28, r * 0.34), r * 0.3, r * 0.18);
        }
        if (side >= pad * 4)
        {
            double cx = all.X + side / 2, cy = all.Center.Y - all.Height * 0.08, a = Math.Min(side * 0.13, all.Height * 0.045);
            c.DrawRectangle(dark, null, new Rect(cx - a * 3, cy - a + a * 0.3, a * 6, a * 2), a * 0.4, a * 0.4);
            c.DrawRectangle(dark, null, new Rect(cx - a, cy - a * 3 + a * 0.3, a * 2, a * 6), a * 0.4, a * 0.4);
            c.DrawRectangle(key, null, new Rect(cx - a * 3, cy - a, a * 6, a * 2), a * 0.4, a * 0.4);
            c.DrawRectangle(key, null, new Rect(cx - a, cy - a * 3, a * 2, a * 6), a * 0.4, a * 0.4);
            foreach (var (b, dx, dy) in new[] { (GbaKey.Left, -1, 0), (GbaKey.Right, 1, 0), (GbaKey.Up, 0, -1), (GbaKey.Down, 0, 1) })
                c.DrawEllipse(On(b) ? accent : light, null, new Point(cx + dx * a * 2, cy + dy * a * 2), a * 0.42, a * 0.42);
            foreach (var (b, dy) in new[] { (GbaKey.Start, 5.6), (GbaKey.Select, 7.2) })
                c.DrawRectangle(On(b) ? accent : key, null, new Rect(cx - a * 1.3, cy + a * dy, a * 2.6, a * 0.8), a * 0.4, a * 0.4);

            double rx = all.Right - side / 2;
            Round(new Point(rx + a * 1.5, cy - a * 1.1), a * 1.35, accent, On(GbaKey.A));
            Round(new Point(rx - a * 1.5, cy + a * 1.1), a * 1.35, accent, On(GbaKey.B));
            for (int i = 0; i < 5; ++i) c.DrawRectangle(dark, null, new Rect(rx - a * 2.4 + i * a * 1.05, cy + a * 5.4, a * 0.5, a * 3), a * 0.25, a * 0.25);
        }
        else if (below >= 34)
            for (int i = 0; i < 7; ++i) c.DrawRectangle(dark, null, new Rect(all.Right - 130 + i * 14, game.Bottom + pad * 0.6 + below / 2 - 10, 6, 20), 3, 3);
    }
}

// Miniatura de un tema para elegirlo.
sealed class ThemePreview(Theme theme) : Control
{
    public override void Render(DrawingContext c)
    {
        var all = new Rect(Bounds.Size);
        using (c.PushClip(new RoundedRect(all, 10))) ConsoleFrame.Draw(c, all, theme, 0, 7);
        c.FillRectangle(new SolidColorBrush(Color.Parse(theme.Card)), all.CenterRect(new Rect(0, 0, (all.Height - 14) * 1.5, all.Height - 14)));
    }
}
