using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AsobiGO;

// Aspecto: barra que se esconde, filtro de imagen, temas e imágenes de cada juego.
sealed partial class MainWindow
{
    const double BarHeight = 54;
    static readonly string[] Filters = ["Suave", "Nítido", "Original"];
    static readonly HttpClient web = new() { Timeout = TimeSpan.FromSeconds(20), DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0" } } };

    readonly ConsoleFrame frame = new();
    readonly Button saveState = new() { Content = T("Guardar"), Focusable = false };
    readonly Button loadState = new() { Content = T("Cargar"), Focusable = false };
    readonly Button filter = new() { Content = T("Imagen"), Focusable = false };
    readonly Button full = new() { Content = "⛶", Focusable = false };
    readonly Button close = new() { Content = "✕", Focusable = false, IsVisible = false };
    readonly Button homeClose = new() { Content = T("✕  Cerrar"), Focusable = false, IsVisible = false };
    readonly TextBlock handleText = new() { Foreground = Brushes.Black, FontWeight = FontWeight.Bold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border handle = new()
    {
        Width = 84, Height = 20, CornerRadius = new CornerRadius(0, 0, 10, 10), Opacity = 0.55, Background = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Cursor = new Cursor(StandardCursorType.Hand),
    };
    readonly TextBlock toastText = new() { Foreground = Brushes.White, FontSize = 14 };
    readonly Border toast = new()
    {
        Background = new SolidColorBrush(Color.Parse("#D9000000")), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 9), Margin = new Thickness(0, 0, 0, 36),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false, IsHitTestVisible = false,
    };
    readonly DispatcherTimer warmTimer = new() { Interval = TimeSpan.FromMinutes(20) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly uint[] doubled = new uint[480 * 320], large = new uint[960 * 640];
    readonly WriteableBitmap sharp = new(new PixelSize(960, 640), new Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
    Grid game = null!;
    bool near;

    Control BuildPlay()
    {
        handle.Child = handleText;
        toast.Child = toastText;
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); toast.IsVisible = false; };
        bar.Height = BarHeight;
        bar.VerticalAlignment = VerticalAlignment.Top;
        bar.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }];
        game = new Grid { Children = { frame, screen } };
        game.PointerPressed += (_, _) => FocusManager?.ClearFocus();
        var play = new Grid { Background = Brushes.Transparent, ClipToBounds = true, Children = { game, handle, bar, toast } };
        handle.PointerPressed += (_, _) => { near = true; UpdateBar(); };
        play.PointerMoved += (_, e) =>
        {
            bool now = e.GetPosition(play).Y < (near ? BarHeight + 16 : 36);
            if (now == near) return;
            near = now;
            UpdateBar();
        };
        play.PointerExited += (_, _) => { near = false; UpdateBar(); };
        full.Click += (_, _) => SetFull(!Settings.Current.Completa);
        close.Click += (_, _) => Close();
        homeClose.Click += (_, _) => Close();
        ToolTip.SetTip(full, T("Pantalla completa (F11)"));
        ToolTip.SetTip(close, T("Cerrar AsobiGO. Guarda el punto para continuar."));
        saveState.Click += (_, _) => RunShortcut(Act.SaveState);
        loadState.Click += (_, _) => RunShortcut(Act.LoadState);
        filter.Click += (_, _) =>
        {
            var next = Filters[(Array.IndexOf(Filters, Settings.Current.Imagen) + 1) % Filters.Length];
            Settings.Save(Settings.Current with { Imagen = next });
            ApplyImage();
            Toast(T("Imagen: ") + T(next));
        };
        ApplyImage();
        return play;
    }

    // Con el estudio abierto la barra queda fija encima del juego; sin él, se esconde y deja una pestaña.
    void UpdateBar()
    {
        bool docked = panel.IsVisible, open = docked || near || emu is { Paused: true };
        game.Margin = new Thickness(0, docked ? BarHeight : 0, 0, 0);
        bar.Opacity = open ? 1 : 0;
        bar.IsHitTestVisible = open;
        handle.IsVisible = !open;
        handleText.Text = emu is { Fast: true } ? "x2  ▾" : "▾";
    }

    void ShowHints()
    {
        foreach (var (b, act) in new[] { (toggle, Act.Study), (pause, Act.Pause), (fast, Act.Fast), (saveState, Act.SaveState), (loadState, Act.LoadState) })
            ToolTip.SetTip(b, Controls.Name(act) + Hint(act));
        ToolTip.SetTip(filter, T("Cambiar el filtro de imagen"));
        explain.Content = T("Explicar frase") + Hint(Act.Explain);
        ToolTip.SetTip(mic, T("Preguntar hablando") + Hint(Act.Talk));
        ToolTip.SetTip(camera, T("Enviar también la pantalla del juego. Si preguntas «¿qué pone aquí?», se envía sola."));
    }

    // Sin la barra de título de Windows; hace falta un botón propio para cerrar.
    void SetFull(bool on)
    {
        if (Settings.Current.Completa != on) Settings.Save(Settings.Current with { Completa = on });
        WindowState = on ? WindowState.FullScreen : WindowState.Normal;
        close.IsVisible = homeClose.IsVisible = on;
        full.Classes.Set("on", on);
    }

    // Los textos se ponen al crear la ventana: para cambiar de idioma se abre otra en el mismo sitio.
    void SetLanguage(string code)
    {
        if (Settings.Current.Idioma == code) return;
        Settings.Save(Settings.Current with { Idioma = code });
        Reload();
        var next = new MainWindow(null) { WindowStartupLocation = WindowStartupLocation.Manual, Position = Position, Width = Width, Height = Height };
        if (Application.Current!.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.MainWindow = next;
        next.Show();
        Close();
    }

    void Toast(string text)
    {
        toastText.Text = text;
        toast.IsVisible = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void ApplyImage()
    {
        bool original = Settings.Current.Imagen == "Original";
        RenderOptions.SetBitmapInterpolationMode(screen, original ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality);
        screen.Margin = new Thickness(Settings.Current.Consola ? ConsoleFrame.Pad : 0);
        screen.Source = original ? bitmap : sharp;
        if (emu != null) DrawFrame(emu);
        frame.InvalidateVisual();
    }

    static void Fill(WriteableBitmap b, uint[] pixels)
    {
        using var fb = b.Lock();
        Marshal.Copy((int[])(object)pixels, 0, fb.Address, pixels.Length);
    }

    void DrawFrame(Emulator e)
    {
        if (Settings.Current.Imagen == "Original") Fill(bitmap, e.Frame);
        else
        {
            if (Settings.Current.Imagen == "Nítido") Scaler.Repeat(e.Frame, Emulator.Width, Emulator.Height, large, 4);
            else
            {
                Scaler.Smooth2x(e.Frame, Emulator.Width, Emulator.Height, doubled);
                Scaler.Repeat(doubled, Emulator.Width * 2, Emulator.Height * 2, large, 2);
            }
            Fill(sharp, large);
        }
        screen.InvalidateVisual();
    }

    void ShowLook()
    {
        var themes = new WrapPanel();
        foreach (var t in Look.Themes)
        {
            var b = new Button
            {
                Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(8),
                Content = new StackPanel { Spacing = 6, Children = { new ThemePreview(t) { Width = 190, Height = 92 }, new TextBlock { Text = T(t.Name), HorizontalAlignment = HorizontalAlignment.Center } } },
            };
            b.Classes.Set("on", t == Look.Theme);
            b.Click += (_, _) =>
            {
                Settings.Save(Settings.Current with { Tema = t.Name });
                Look.Apply(t.Name);
                home.Background = Look.Pattern();
                ShowLook();
            };
            themes.Children.Add(b);
        }
        Control Choice(string name, string about, bool on, Action pick)
        {
            var b = Link(T(name), () => { pick(); ApplyImage(); ShowLook(); });
            b.Width = 130;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Classes.Set("on", on);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { b, Center(Text(about, 13, Muted)) } };
        }
        Control Filter(string name, string about) => Choice(name, about, Settings.Current.Imagen == name, () => Settings.Save(Settings.Current with { Imagen = name }));
        Page(T("Aspecto"),
            Text("Idioma · Language", 15, Accent),
            Choice("Español", T("La app, los significados y la IA, en español."), !En, () => SetLanguage("es")),
            Choice("English", T("La app, los significados y la IA, en inglés."), En, () => SetLanguage("en")),
            Text(T("Tema"), 15, Accent), themes,
            Text(T("Ventana"), 15, Accent),
            Choice("Completa", T("Ocupa toda la pantalla, sin la barra de Windows. Se cambia también con F11."), Settings.Current.Completa, () => SetFull(true)),
            Choice("Ventana", T("Con su barra de título."), !Settings.Current.Completa, () => SetFull(false)),
            Text(T("Imagen del juego"), 15, Accent),
            Filter("Suave", T("Redondea los bordes de los dibujos y las letras.")),
            Filter("Nítido", T("Píxeles cuadrados y todos del mismo tamaño.")),
            Filter("Original", T("Sin filtro. Elígelo si un juego se ve raro.")),
            Text(T("Alrededor del juego"), 15, Accent),
            Choice("Consola", T("Carcasa del color del tema. Con el estudio cerrado se ven los botones."), Settings.Current.Consola, () => Settings.Save(Settings.Current with { Consola = true })),
            Choice("Liso", T("Solo un color de fondo, con el juego lo más grande posible."), !Settings.Current.Consola, () => Settings.Save(Settings.Current with { Consola = false })));
    }

    static string Picture(string rom, string kind) => Path.Combine(Directory.CreateDirectory(Path.Combine(Paths.Data, "imagenes")).FullName, Path.GetFileNameWithoutExtension(rom) + $".{kind}.png");

    static void SavePicture(Stream source, string path)
    {
        using var b = new Bitmap(source);
        if (b.PixelSize.Width <= 1600) { b.Save(path); return; }
        using var small = b.CreateScaledBitmap(new PixelSize(1600, 1600 * b.PixelSize.Height / b.PixelSize.Width));
        small.Save(path);
    }

    static Image Photo(string path, bool pixels)
    {
        var i = new Image { Source = new Bitmap(path), Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapInterpolationMode(i, pixels ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
        return i;
    }

    // Tarjeta del inicio: fondo a todo lo ancho, carátula y datos. Sin imágenes propias usa la última captura.
    Control GameCard(string rom, Control info)
    {
        string shot = Paths.Save(rom, ".png"), cover = Picture(rom, "caratula"), banner = Picture(rom, "fondo");
        var front = new Border { Width = 216, Height = 150, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 18, 0), Background = Brushes.Black };
        if (File.Exists(cover)) { front.Child = Photo(cover, false); ((Image)front.Child).Stretch = Stretch.Uniform; }
        else if (File.Exists(shot)) front.Child = Photo(shot, true);
        else front.Child = new Image { Source = new Bitmap(Avalonia.Platform.AssetLoader.Open(LogoUri)), Width = 56, Opacity = 0.5 };
        DockPanel.SetDock(front, Dock.Left);

        var layers = new Grid();
        var back = File.Exists(banner) ? banner : File.Exists(shot) ? shot : null;
        if (back != null)
        {
            var photo = Photo(back, back == shot);
            photo.Height = 186;
            layers.Children.Add(photo);
            Color card = Look.Card.Color, clear = Color.FromArgb(70, card.R, card.G, card.B), solid = Color.FromArgb(238, card.R, card.G, card.B);
            layers.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new(solid, 0), new(solid, 0.55), new(clear, 1) },
                },
            });
        }
        layers.Children.Add(new DockPanel { Margin = new Thickness(18), Children = { front, info } });
        return new Border { Background = Look.Card, CornerRadius = new CornerRadius(14), ClipToBounds = true, MinHeight = 186, Child = layers };
    }

    // Busca en libretro-thumbnails (GitHub) por título; si hay varias regiones, prefiere el mismo nombre y después Japón.
    static async Task<byte[]?> FindCover(string rom)
    {
        static string Title(string s) => string.Concat(s.Split(" (")[0].Split(" [")[0].Where(char.IsLetterOrDigit)).ToLowerInvariant();
        static Task<byte[]> Get(string file) => web.GetByteArrayAsync("https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Game_Boy_Advance/master/Named_Boxarts/" + Uri.EscapeDataString(file));
        using var index = JsonDocument.Parse(await web.GetStringAsync("https://api.github.com/repos/libretro-thumbnails/Nintendo_-_Game_Boy_Advance/git/trees/master:Named_Boxarts"));
        var file = index.RootElement.GetProperty("tree").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).Where(f => f.EndsWith(".png") && Title(f[..^4]) == Title(rom))
            .OrderByDescending(f => f == rom + ".png").ThenByDescending(f => f.Contains("(Japan)")).ThenBy(f => f.Length).FirstOrDefault();
        if (file == null) return null;
        var data = await Get(file);
        // Algunas entradas son enlaces: su contenido es el nombre del archivo bueno.
        return data.Length < 300 ? await Get(System.Text.Encoding.UTF8.GetString(data).Trim()) : data;
    }

    void ShowPictures(RecentRom r, string message = "")
    {
        async void Pick(string kind)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Elige una imagen"), FileTypeFilter = [FilePickerFileTypes.ImageAll] });
            if (files.Count == 0) return;
            try
            {
                using (var s = await files[0].OpenReadAsync()) SavePicture(s, Picture(r.Path, kind));
                ShowPictures(r, T("Guardado."));
            }
            catch (Exception) { ShowPictures(r, T("No he podido abrir esa imagen. Prueba con un PNG o un JPG.")); }
        }
        async void Search(Button b)
        {
            b.IsEnabled = false;
            b.Content = T("Buscando…");
            var name = Path.GetFileNameWithoutExtension(r.Path);
            try
            {
                if (await FindCover(name) is not { } data) { ShowPictures(r, T("No hay carátula para «{0}». El archivo de la ROM tiene que llevar el título completo del juego en inglés.", name)); return; }
                SavePicture(new MemoryStream(data), Picture(r.Path, "caratula"));
                ShowPictures(r, T("Carátula encontrada."));
            }
            catch (Exception) { ShowPictures(r, T("No he podido descargar la carátula. Comprueba la conexión y prueba otra vez.")); }
        }
        Control Row(string title, string about, string kind, params Button[] extra)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(Link(T("Elegir imagen…"), () => Pick(kind), true));
            row.Children.AddRange(extra);
            if (File.Exists(Picture(r.Path, kind))) row.Children.Add(Link(T("Quitar"), () => { File.Delete(Picture(r.Path, kind)); ShowPictures(r); }));
            return Box(Text(title, 16, Brushes.White), Text(about, 13, Muted), row);
        }
        var find = new Button { Content = T("Buscar en internet") };
        find.Click += (_, _) => Search(find);
        var letters = LearnedFont.File(r.Path);
        Page(T("Personalizar"),
            GameCard(r.Path, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Children = { Text(r.Game, 19, Brushes.White), Text(T("Así se verá en el inicio"), 13, Muted) } }),
            Text(message, 13, Accent),
            Row(T("Carátula"), T("La imagen de la izquierda. «Buscar en internet» la descarga de la colección de libretro en GitHub."), "caratula", find),
            Row(T("Fondo"), T("Ocupa toda la tarjeta. Van mejor las imágenes alargadas. Sin ninguna, se usa la última captura del juego."), "fondo"),
            File.Exists(letters)
                ? Box(Text(T("Letras del juego"), 16, Brushes.White), Text(T("La app las ha aprendido sola. Si lee mal casi todo, bórralas y las aprenderá otra vez al jugar."), 13, Muted),
                    Link(T("Volver a aprenderlas"), () => { File.Delete(letters); ShowPictures(r, T("Las aprenderá la próxima vez que juegues.")); }))
                : new StackPanel());
    }

    void ShowRestart(RecentRom r) => Page(T("Empezar de cero"),
        Box(Text(r.Game, 19, Brushes.White),
            Text(T("El juego se abrirá desde su pantalla de título, como al encender la consola."), 15, Brushes.White),
            Text(T("Al salir, el punto de «Continuar» que tienes ahora se sustituye por el nuevo y no se puede recuperar."), 15, Levels[1]),
            Text(T("No se borran las partidas guardadas dentro del juego, los estados guardados ni tu vocabulario."), 14, Muted),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { Link(T("Empezar desde el inicio"), () => Play(r.Path, true), true), Link(T("Cancelar"), ShowHome) } }));
}
