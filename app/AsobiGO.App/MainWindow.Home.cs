using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace AsobiGO;

// Estructura de la ventana e inicio.
sealed partial class MainWindow
{
    static readonly Uri IconUri = new("avares://AsobiGO/icono/icono.ico"), LogoUri = new("avares://AsobiGO/icono/icono.png");

    Control BuildLayout()
    {
        toggle.Click += (_, _) => RunShortcut(Act.Study);
        homeButton.Click += (_, _) => ShowHome();
        fast.Click += (_, _) => RunShortcut(Act.Fast);
        pause.Click += (_, _) => RunShortcut(Act.Pause);
        volume.Value = File.Exists(VolumeFile) ? double.Parse(File.ReadAllText(VolumeFile), CultureInfo.InvariantCulture) : 0.8;
        volume.ValueChanged += (_, _) =>
        {
            if (emu != null) emu.Volume = (float)volume.Value;
            File.WriteAllText(VolumeFile, volume.Value.ToString(CultureInfo.InvariantCulture));
        };

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { homeButton, pause, fast, saveState, loadState } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { filter, volume, toggle, full, close } };
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        bar.Child = new DockPanel { Children = { left, right, barTitle } };

        ToolTip.SetTip(volume, T("Volumen"));
        var play = BuildPlay();

        var phraseTab = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        phraseTab.Children.Add(RomajiBox());
        phraseTab.Children.Add(status);
        translationBox.Child = translation;
        foreach (var (t, box) in new (TextBlock, Control)[] { (live, live), (translation, translationBox) })
        {
            box.IsVisible = false;
            t.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) box.IsVisible = !string.IsNullOrEmpty(t.Text); };
        }
        vocab.Background = history.Background = Brushes.Transparent;
        phraseCard = Box(live, words, explain, translationBox, explanation);
        detailCard = Box(detail);
        grammarCard = Box(grammar);
        foreach (var c in new[] { phraseCard, detailCard, grammarCard }) { c.IsVisible = false; phraseTab.Children.Add(c); }

        search.Margin = new Thickness(0, 0, 0, 8);
        var filters = new Grid { ColumnDefinitions = new("*,8,*"), Margin = new Thickness(0, 0, 0, 8), Children = { order, level } };
        Grid.SetColumn(level, 2);
        var vocabRomaji = RomajiBox();
        foreach (var c in new Control[] { search, filters, vocabRomaji, vocabCount }) DockPanel.SetDock(c, Dock.Top);
        var vocabTab = new DockPanel { Margin = new Thickness(12), Children = { search, filters, vocabRomaji, vocabCount, vocab } };

        var send = new Button { Content = T("Enviar"), Margin = new Thickness(8, 0, 0, 0), Classes = { "primary" } };
        send.Click += (_, _) => _ = Chat(chatInput.Text ?? "");
        chatInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Chat(chatInput.Text ?? ""); } };
        DockPanel.SetDock(send, Dock.Right);
        mic.Click += (_, _) => _ = Talk();
        camera.Click += (_, _) => camera.Classes.Set("on", !camera.Classes.Contains("on"));
        foreach (var b in new[] { mic, camera }) DockPanel.SetDock(b, Dock.Left);
        var input = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { mic, camera, send, chatInput } };
        DockPanel.SetDock(input, Dock.Bottom);
        chatScroll.Content = chat;
        ResetChat();

        var historyRomaji = RomajiBox();
        historyRomaji.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(historyRomaji, Dock.Top);

        tabs.ItemsSource = new[]
        {
            new TabItem { Header = T("Frase"), Content = new ScrollViewer { Content = phraseTab } },
            new TabItem { Header = T("Vocabulario"), Content = vocabTab },
            new TabItem { Header = T("Historial"), Content = new DockPanel { Margin = new Thickness(12), Children = { historyRomaji, history } } },
            new TabItem { Header = T("Preguntar"), Content = new DockPanel { Margin = new Thickness(12), Children = { input, chatScroll } } },
        };
        panel.Child = tabs;

        // El panel se ensancha arrastrando su borde.
        var root = new Grid { ColumnDefinitions = new("*,Auto,460") };
        root.ColumnDefinitions[0].MinWidth = 640;
        var splitter = new GridSplitter { Width = 4, Background = Card, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(panel, 2);
        root.Children.Add(new Grid { Children = { play, home } });
        root.Children.Add(splitter);
        root.Children.Add(panel);
        var wide = new GridLength(460);
        panel.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            var column = root.ColumnDefinitions[2];
            if (!panel.IsVisible) wide = column.Width;
            column.MinWidth = panel.IsVisible ? 340 : 0;
            column.Width = panel.IsVisible ? wide : new GridLength(0);
            splitter.IsVisible = panel.IsVisible;
            toggle.Classes.Set("on", panel.IsVisible);
            UpdateBar();
        };
        toggle.Classes.Set("on", true);
        UpdateBar();
        return root;
    }

    static Border Box(params Control[] children)
    {
        var p = new StackPanel { Spacing = 8 };
        p.Children.AddRange(children);
        return new Border { Background = Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Child = p };
    }

    // Pantallas fuera del juego: cabecera con «Volver» y contenido centrado.
    void Page(string title, params Control[] children)
    {
        var back = new Button { Content = T("← Volver"), Focusable = false };
        back.Click += (_, _) => { if (capture == null) ShowHome(); };
        var body = new StackPanel { Spacing = 8, Margin = new Thickness(32, 24), MaxWidth = 720 };
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 0, 0, 10), Children = { back, Center(new PixelText(title, 3, Accent)) } });
        body.Children.AddRange(children);
        home.Content = body;
    }

    // La última imagen queda como carátula del juego en el inicio.
    void LeaveGame()
    {
        if (emu == null) return;
        Fill(bitmap, emu.Frame);
        bitmap.Save(Paths.Save(emu.Rom, ".png"));
        emu.Dispose();
        emu = null;
    }

    static Button Link(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Classes.Add("primary");
        b.Click += (_, _) => click();
        return b;
    }

    async void OpenRom()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Elige una ROM de GBA"),
            FileTypeFilter = [new FilePickerFileType(T("ROM de GBA")) { Patterns = ["*.gba"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Play(path);
    }

    void ShowHome()
    {
        LeaveGame();
        Title = "AsobiGO";
        panel.IsVisible = false;
        var list = new StackPanel { Spacing = 14, Margin = new Thickness(32, 24), MaxWidth = 860 };

        var logo = new Image { Source = new Bitmap(AssetLoader.Open(LogoUri)), Width = 52, Height = 52 };
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Spacing = 4, Children = { new PixelText("AsobiGO", 4, Accent), Text(T("Aprende japonés jugando"), 13, Muted) } };
        (homeClose.Parent as Panel)?.Children.Remove(homeClose);
        var menu = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { Link(T("Aspecto"), ShowLook), Link(T("Controles"), () => ShowControls()), Link(T("Ajustes de IA"), ShowAiSettings), homeClose } };
        DockPanel.SetDock(logo, Dock.Left);
        DockPanel.SetDock(menu, Dock.Right);
        list.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { logo, menu, name } });

        var open = Link(T("Abrir una ROM…"), OpenRom);
        DockPanel.SetDock(open, Dock.Right);
        list.Children.Add(new DockPanel { Children = { open, Center(new PixelText(T("Tus juegos"), 2, Brushes.White)) } });
        if (AiConfig.Error != "") list.Children.Add(Text(AiConfig.Error, 13, Levels[0]));

        var library = Library();
        if (library.Count == 0) list.Children.Add(Box(Text(T("Todavía no hay juegos. Abre una ROM o cópiala en la carpeta roms, junto a AsobiGO.exe."), 14, Muted)));
        foreach (var r in library)
        {
            int count;
            using (var s = new Store(userDir, r.Game)) count = s.WordCount();
            bool exists = File.Exists(r.Path), resumable = File.Exists(Paths.Save(r.Path, ".resume"));

            var info = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Text(r.Game, 19, Brushes.White));
            info.Children.Add(Text(r.Last == "" ? T("Sin empezar") : T(count == 1 ? T("{0} palabra vista · última vez {1}") : T("{0} palabras vistas · última vez {1}"), count, r.Last), 13, Muted));
            if (!exists) info.Children.Add(Text(T("No encuentro la ROM en {0}", r.Path), 12, Levels[1]));
            var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), IsVisible = exists };
            first.Children.Add(Link(resumable ? T("Continuar") : T("Jugar"), () => Play(r.Path), true));
            if (resumable) first.Children.Add(Link(T("Empezar desde el inicio"), () => ShowRestart(r)));
            info.Children.Add(first);
            info.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Link(T("Vocabulario"), () => Study(r.Game, 1)), Link(T("Historial"), () => Study(r.Game, 2)), Link(T("Personalizar"), () => ShowPictures(r)) } });
            list.Children.Add(GameCard(r.Path, info));
        }
        list.Children.Add(Text(T("Las ROMs que copies en la carpeta roms, junto a AsobiGO.exe, aparecen aquí solas."), 12, Muted));
        list.Children.Add(Text(T("Diccionarios: JMdict y KANJIDIC2, de EDRDG (CC BY-SA 4.0). Niveles JLPT: Jonathan Waller (CC BY). Emulación: mGBA (MPL 2.0). Más detalles en LICENCIAS.txt."), 11, Muted));
        home.Content = list;
        home.IsVisible = true;
    }
}
