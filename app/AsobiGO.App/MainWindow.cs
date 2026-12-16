using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AsobiGO;

sealed partial class MainWindow : Window
{
    static readonly FontFamily JpFont = new("Yu Gothic UI, Meiryo, MS Gothic");
    static readonly IBrush Muted = Look.Muted;
    static readonly IBrush Accent = Look.Accent;
    static readonly IBrush Card = Look.Card;

    readonly string userDir = Paths.Data;
    readonly WriteableBitmap bitmap = new(new PixelSize(Emulator.Width, Emulator.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
    readonly Image screen = new() { Stretch = Stretch.Uniform };
    readonly Border panel = new() { Background = Look.Surface };
    readonly TabControl tabs = new();
    readonly TextBlock status = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock live = new() { FontFamily = JpFont, FontSize = 15, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    readonly WrapPanel words = new();
    readonly StackPanel grammar = new() { Spacing = 6 };
    readonly StackPanel detail = new() { Spacing = 4 };
    readonly TextBlock translation = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly Border translationBox = new() { Background = Look.Soft, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9) };
    readonly StackPanel explanation = new() { Spacing = 4 };
    string explained = "";
    readonly Button explain = new() { Classes = { "primary" } };
    readonly Button toggle = new() { Content = T("Estudio"), Focusable = false };
    readonly Button pause = new() { Content = T("Pausa"), Focusable = false };
    readonly TextBox search = new() { Watermark = T("Buscar palabra, lectura o significado") };
    readonly ListBox vocab = new();
    readonly ComboBox order = new() { ItemsSource = new[] { T("Orden alfabético"), T("Más repetidas"), T("Más recientes") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox level = new() { ItemsSource = new[] { T("Todos los niveles"), "N5", "N4", "N3", "N2", "N1", T("Sin nivel") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBlock vocabCount = new() { Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
    readonly StackPanel chat = new() { Spacing = 8 };
    readonly ScrollViewer chatScroll = new();
    readonly TextBox chatInput = new() { Watermark = T("Escribe tu pregunta…") };
    Border phraseCard = null!, detailCard = null!, grammarCard = null!;
    readonly ListBox history = new();
    readonly ScrollViewer home = new() { Background = Look.Pattern() };
    readonly Button homeButton = new() { Content = T("← Inicio"), Focusable = false };

    readonly Slider volume = new() { Minimum = 0, Maximum = 1, Width = 90, Margin = new Thickness(0, -10), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    readonly Border bar = new() { Background = Look.Surface, Padding = new Thickness(10, 7) };
    readonly TextBlock barTitle = new() { Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0) };

    readonly Dict dict;
    Emulator? emu;
    Store? store;
    Tutor? tutor;
    string phrase = "";
    bool framePending;
    Action<Key>? capture;
    readonly HashSet<Key> held = [];
    readonly Button fast = new() { Content = "x2", Focusable = false };
    HashSet<string> fresh = [];
    Script script = new("");

    public MainWindow(string? rom)
    {
        Title = "AsobiGO";
        Icon = new WindowIcon(AssetLoader.Open(IconUri));
        Width = 1280;
        Height = 720;
        MinWidth = 1000;
        MinHeight = 480;
        AiConfig.Load();
        dict = new Dict(userDir);
        Content = BuildLayout();
        ShowHints();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKey, RoutingStrategies.Tunnel);
        explain.Click += async (_, _) => await ExplainPhrase();
        search.TextChanged += (_, _) => RefreshVocab();
        order.SelectionChanged += (_, _) => RefreshVocab();
        level.SelectionChanged += (_, _) => RefreshVocab();
        static object? Row(TappedEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.Content is Control c ? c.Tag : null;
        history.Tapped += (_, e) => { if (Row(e) is string t) { ShowPhrase(t, false); tabs.SelectedIndex = 0; } };
        vocab.Tapped += (_, e) => { if (Row(e) is SeenWord w) OpenWord(w); };
        // Las listas y desplegables de dentro también lanzan este evento: refrescar entonces cerraba la app.
        tabs.SelectionChanged += (_, e) => { if (e.Source != tabs) return; if (tabs.SelectedIndex == 1) RefreshVocab(); else if (tabs.SelectedIndex == 2) RefreshHistory(); };
        if (Settings.Current.Completa) SetFull(true);
        Opened += async (_, _) => await Start(rom);
        warmTimer.Tick += (_, _) => { if (emu != null) Ai.Warm(AiConfig.Current); };
        warmTimer.Start();
        Deactivated += (_, _) => { held.Clear(); if (emu != null) emu.Keys = 0; };
        // El mando se lee en el hilo del emulador.
        Action hints = () => Dispatcher.UIThread.Post(ShowHints);
        Controls.DeviceChanged += hints;
        Closing += (_, _) => { Controls.DeviceChanged -= hints; LeaveGame(); };
    }

    async Task Start(string? rom)
    {
        if (rom != null) Play(rom);
        else
        {
            ShowHome();
            Ai.Warm(AiConfig.Current);
        }
        await Task.Run(() => dict.Open(m => Dispatcher.UIThread.Post(() => SetStatus(m + T(" (solo la primera vez)")))));
        Japanese.IsWord = w => dict.Lookup(w, w) != null;
        SetStatus(emu == null ? T("Elige un juego.") : emu.CanRead ? ReadyText : LearningText);
        if (phrase != "") ShowPhrase(phrase, false);
    }

    record RecentRom(string Path, string Game, string Last);

    string VolumeFile => Path.Combine(userDir, "volumen.txt");
    string RecentFile => Path.Combine(userDir, "recientes.json");

    List<RecentRom> Recents() =>
        File.Exists(RecentFile)
            ? JsonSerializer.Deserialize<List<RecentRom>>(File.ReadAllText(RecentFile))!.Select(r => r with { Path = Paths.Absolute(r.Path) }).ToList()
            : [];

    /* Las ya abiertas y, detrás, las que haya sin abrir en la carpeta roms. */
    List<RecentRom> Library()
    {
        var recents = Recents();
        var rest = Directory.GetFiles(Paths.Roms, "*.gba").Where(f => !recents.Any(r => r.Path.Equals(f, StringComparison.OrdinalIgnoreCase)));
        return [.. recents, .. rest.Select(f => new RecentRom(f, GameName(f), ""))];
    }

    static string GameName(string rom) => Emulator.LoadProfile(rom, out _)?.Name ?? Path.GetFileNameWithoutExtension(rom);

    void ShowAiSettings()
    {
        AiConfig.Load();
        var c = AiConfig.Current;
        string[] names = [T("Ollama (local y gratis)"), T("Compatible con OpenAI (LM Studio, OpenRouter, OpenAI…)"), "Anthropic (Claude)"];
        var provider = new ComboBox { ItemsSource = names, SelectedIndex = Array.FindIndex(AiConfig.Presets, p => p.Proveedor == c.Proveedor), HorizontalAlignment = HorizontalAlignment.Stretch };
        var url = new TextBox { Text = c.Url };
        var model = new TextBox { Text = c.Modelo };
        var key = new TextBox { Text = c.Clave, PasswordChar = '•' };
        var urlLabel = Text(T("Dirección del servidor"), 13, Muted);
        var models = new WrapPanel();
        var find = new Button { Content = T("Ver modelos disponibles") };
        var test = new Button { Content = T("Probar") };
        var save = new Button { Content = T("Guardar"), Classes = { "primary" } };
        var result = Text("", 13, Brushes.White);

        AiConfig Edited() => new(AiConfig.Presets[provider.SelectedIndex].Proveedor, url.Text?.Trim() ?? "", model.Text?.Trim() ?? "", key.Text?.Trim() ?? "");
        void ShowFields() => url.IsVisible = urlLabel.IsVisible = find.IsVisible = provider.SelectedIndex != 2;
        ShowFields();
        provider.SelectionChanged += (_, _) =>
        {
            var p = AiConfig.Presets[provider.SelectedIndex];
            (url.Text, model.Text, key.Text) = (p.Url, p.Modelo, p.Clave);
            models.Children.Clear();
            result.Text = "";
            ShowFields();
        };
        find.Click += async (_, _) =>
        {
            var edited = Edited();
            models.Children.Clear();
            result.Text = T("Buscando modelos…");
            try
            {
                var found = await Task.Run(() => Ai.Models(edited));
                result.Text = found.Count == 0 ? T("El servidor responde, pero no tiene modelos.") : "";
                foreach (var m in found)
                {
                    var b = new Button { Content = new TextBlock { Text = m }, FontSize = 12, Margin = new Thickness(0, 0, 6, 6) };
                    b.Click += (_, _) => model.Text = m;
                    models.Children.Add(b);
                }
            }
            catch (Exception ex) { result.Text = Ai.Describe(ex, edited); }
        };
        test.Click += async (_, _) =>
        {
            var edited = Edited();
            test.IsEnabled = false;
            result.Text = T("Preguntando…");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var answer = await Task.Run(() => Ai.Ask(edited, T("Responde solo con un objeto JSON."), T("Traduce al español 「猫が好きです」. Devuelve {\"traduccion\": \"...\"}.")));
                result.Text = T("Funciona ({0} s): {1}", watch.Elapsed.TotalSeconds.ToString("0.0"), answer.Trim());
            }
            catch (Exception ex) { result.Text = Ai.Describe(ex, edited); }
            test.IsEnabled = true;
        };
        save.Click += (_, _) => { AiConfig.Save(Edited()); result.Text = T("Guardado en config.json."); };

        Page(T("Ajustes de IA"),
                Text(T("La IA explica frases y gramática, inventa ejemplos y responde en «Preguntar». Sin ella, el resto de la app funciona igual."), 13, Muted),
                Text(T("Proveedor"), 13, Muted), provider,
                urlLabel, url,
                Text(T("Modelo"), 13, Muted), model, find, models,
                Text(T("Clave de API (solo si el servicio la pide; se guarda sin cifrar en config.json)"), 13, Muted), key,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { save, test } },
                result);
    }

    void Study(string game, int tab)
    {
        names = Emulator.Names(game);
        infos.Clear();
        store?.Dispose();
        store = new Store(userDir, game);
        tutor = new Tutor(store, game, names);
        Title = $"AsobiGO — {game}";
        panel.IsVisible = true;
        (phrase, phraseCard.IsVisible, detailCard.IsVisible, grammarCard.IsVisible, status.IsVisible) = ("", false, false, false, true);
        SetStatus(T("Pulsa una frase del historial para verla aquí."));
        if (!chatBusy) ResetChat();
        tabs.SelectedIndex = tab;
        RefreshVocab();
        RefreshHistory();
    }

    void Play(string rom, bool fromStart = false)
    {
        GameProfile? profile;
        Dictionary<int, string> table;
        try
        {
            profile = Emulator.LoadProfile(rom, out table);
            emu = new Emulator(rom, profile, table, fromStart, (float)volume.Value);
        }
        catch (Exception e)
        {
            Page(T("No se puede abrir"), Box(Text(Path.GetFileName(rom), 17, Brushes.White), Text(T("El archivo no parece una ROM de GBA válida o está dañado."), 14, Muted), Text(e.Message, 12, Muted)));
            home.IsVisible = true;
            return;
        }
        var game = profile?.Name ?? Path.GetFileNameWithoutExtension(rom);
        var recents = Recents().Where(r => r.Path != rom).Prepend(new RecentRom(rom, game, DateTime.Now.ToString("yyyy-MM-dd HH:mm")))
            .Select(r => r with { Path = Paths.Relative(r.Path) }).ToList();
        File.WriteAllText(RecentFile, JsonSerializer.Serialize(recents));

        Study(game, 0);
        script = new Script(Path.Combine(userDir, Emulator.GameCode(rom) + ".guion.txt"));
        Ai.Warm(AiConfig.Current);
        barTitle.Text = game;
        fast.Classes.Set("on", false);
        pause.Classes.Set("on", false);
        emu.FrameReady += OnFrame;
        emu.Learned += () => Dispatcher.UIThread.Post(() => { Toast(T("Ya sé leer este juego")); SetStatus(ReadyText); });
        emu.Shortcut += a => Dispatcher.UIThread.Post(() => RunShortcut(a));
        emu.Phrases.Typing += t => Dispatcher.UIThread.Post(() => { live.Text = t; phraseCard.IsVisible = true; });
        emu.Phrases.Completed += t => Dispatcher.UIThread.Post(() => ShowPhrase(t, true));
        home.IsVisible = false;
        SetStatus(!emu.CanRead ? LearningText : dict.Ready ? ReadyText : T("Cargando diccionario…"));
        // Los puntos guardados con versiones anteriores no llevan la frase: se usa la última vista.
        var resume = Paths.Save(rom, ".resume");
        var shown = fromStart || !File.Exists(resume) ? "" : File.Exists(resume + ".txt") ? emu.Phrases.Last : store!.Phrases().FirstOrDefault()?.Text ?? "";
        if (shown != "") ShowPhrase(shown, false);
        near = false;
        UpdateBar();
    }

    static string ReadyText => T("Juega: las frases del juego aparecerán aquí. Pulsa una palabra para ver su detalle.");
    static string LearningText => T("Estoy aprendiendo las letras de este juego. Juega hasta que salgan unos cuantos diálogos: cuando las reconozca, sus frases aparecerán aquí. Solo pasa la primera vez.");

    void SetStatus(string s) => status.Text = s;

    void OnFrame()
    {
        if (framePending) return;
        framePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            framePending = false;
            if (emu == null) return;
            DrawFrame(emu);
            frame.Press(emu.Pressed);
        }, DispatcherPriority.Render);
    }

    void ShowGrammar(string text, List<Word> list)
    {
        grammar.Children.Clear();
        var points = Grammar.Detect(text, list);
        grammarCard.IsVisible = points.Count > 0;
        if (points.Count == 0) return;
        grammar.Children.Add(Text(T("Gramática de la frase"), 13, Accent));
        foreach (var p in points)
        {
            var row = new StackPanel { Spacing = 2 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            head.Children.Add(Text(T(p.Name), 15, Brushes.White));
            head.Children.Add(Text($"N{p.N}", 12, LevelBrush(p.N)));
            var more = new Button { Content = T("Explicar"), Padding = new Thickness(6, 1), FontSize = 11 };
            head.Children.Add(more);
            row.Children.Add(head);
            row.Children.Add(Text(T(p.Es), 13, Muted));
            var answer = new StackPanel { Spacing = 2, Margin = new Thickness(8, 2, 0, 4) };
            row.Children.Add(answer);
            more.Click += async (_, _) =>
            {
                if (tutor == null) return;
                more.IsEnabled = false;
                answer.Children.Clear();
                answer.Children.Add(Text(T("Preguntando a la IA…"), 12, Muted));
                try
                {
                    var (ex, examples) = await Task.Run(() => tutor.GrammarPoint(T(p.Name), text));
                    answer.Children.Clear();
                    answer.Children.AddRange(Rich.Points(ex));
                    foreach (var e in examples) answer.Children.Add(ExampleView(e));
                }
                catch (Exception ex) { answer.Children.Clear(); answer.Children.Add(Text(Ai.Describe(ex, AiConfig.Current), 12, Muted)); }
                more.IsEnabled = true;
            };
            grammar.Children.Add(row);
        }
    }

    void ShowExamples(Word w, string meaning)
    {
        var (count, lines) = script.Find(w, phrase);
        if (script.Loaded)
        {
            detail.Children.Add(Text(count == 0 ? T("No aparece en otras frases del juego") : T(count == 1 ? T("En el juego aparece en {0} frase más") : T("En el juego aparece en {0} frases más"), count), 13, Accent));
            foreach (var l in lines) detail.Children.Add(Text(l, 14, Brushes.White));
        }
        var box = new StackPanel { Spacing = 2 };
        var ai = new Button { Content = T("Más ejemplos (IA)"), Padding = new Thickness(6, 1), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
        ai.Click += async (_, _) =>
        {
            if (tutor == null) return;
            ai.IsEnabled = false;
            box.Children.Clear();
            box.Children.Add(Text(T("Preguntando a la IA…"), 12, Muted));
            try
            {
                var examples = await Task.Run(() => tutor.WordExamples(w.Head.Base, w.Head.Reading, meaning));
                box.Children.Clear();
                foreach (var x in examples) box.Children.Add(ExampleView(x));
            }
            catch (Exception ex) { box.Children.Clear(); box.Children.Add(Text(Ai.Describe(ex, AiConfig.Current), 12, Muted)); }
            ai.IsEnabled = true;
        };
        detail.Children.Add(ai);
        detail.Children.Add(box);
    }

    static Control ExampleView(Example e)
    {
        var p = new StackPanel { Margin = new Thickness(0, 2) };
        p.Children.Add(Text(e.Ja, 15, Brushes.White));
        if (e.Reading != "") p.Children.Add(Text(e.Reading, 11, Muted));
        if (Settings.Current.Romaji) p.Children.Add(Text(Romaji.Of(e.Ja), 11, Accent));
        p.Children.Add(Text(e.Meaning, 12, Muted));
        return p;
    }

    static TextBlock Text(string s, double size, IBrush color) =>
        new() { Text = s, FontFamily = JpFont, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };

    static Control Line(string big, double size, IBrush color, string small)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        p.Children.Add(new TextBlock { Text = big, FontFamily = JpFont, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Top });
        p.Children.Add(new TextBlock { Text = small, FontFamily = JpFont, FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 340, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    void ShowExplanation(string text)
    {
        explained = text;
        explanation.Children.Clear();
        explanation.Children.AddRange(Rich.Points(text));
    }

    async Task ExplainPhrase()
    {
        if (tutor == null || phrase == "") return;
        var text = phrase;
        explain.IsEnabled = false;
        ShowExplanation("");
        translation.Text = T("Preguntando a la IA…");
        try
        {
            var list = Japanese.Analyze(text);
            var pieces = Pieces(list);
            var grammar = Grammar.Detect(text, list);
            var before = store!.Phrases().SkipWhile(p => p.Text != text).Skip(1).Take(3).Select(p => p.Text).Reverse().ToList();
            var (tr, ex) = await Task.Run(() => tutor.Explain(text, pieces, grammar, before));
            if (text != phrase) return;
            translation.Text = tr;
            ShowExplanation(ex);
        }
        catch (Exception ex)
        {
            translation.Text = "";
            explanation.Children.Add(Text(Ai.Describe(ex, AiConfig.Current), 14, Muted));
        }
        explain.IsEnabled = true;
    }

    void RefreshHistory()
    {
        if (store == null) return;
        history.ItemsSource = store.Phrases().Select(p =>
        {
            var s = new StackPanel { Tag = p.Text };
            s.Children.Add(Text(p.Text, 15, Brushes.White));
            if (Settings.Current.Romaji) s.Children.Add(Text(Romaji.Of(p.Text), 12, Accent));
            if (p.Translation != "") s.Children.Add(Text(p.Translation, 12, Muted));
            return s;
        }).ToList();
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        bool down = e.RoutedEvent == KeyDownEvent;
        if (down) Controls.Used(false);
        bool repeat = down ? !held.Add(e.Key) : !held.Remove(e.Key);
        if (capture != null)
        {
            if (down && !repeat) capture(e.Key);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11) { if (down && !repeat) SetFull(!Settings.Current.Completa); e.Handled = true; return; }
        if (emu == null || FocusManager?.GetFocusedElement() is TextBox || Controls.Find(e.Key) is not { } act) return;
        if (Controls.IsGame(act)) emu.Keys = down ? emu.Keys | Controls.Bit(act) : emu.Keys & ~Controls.Bit(act);
        else if (down && !repeat) RunShortcut(act);
        e.Handled = true;
    }

    void RunShortcut(Act act)
    {
        if (emu == null) return;
        var state = Paths.Save(emu.Rom, ".ss1");
        switch (act)
        {
            case Act.Fast:
                emu.SetFast(!emu.Fast);
                fast.Classes.Set("on", emu.Fast);
                UpdateBar();
                break;
            case Act.Study: panel.IsVisible = !panel.IsVisible; break;
            case Act.Pause:
                emu.Paused = !emu.Paused;
                pause.Classes.Set("on", emu.Paused);
                UpdateBar();
                break;
            case Act.Explain:
                panel.IsVisible = true;
                tabs.SelectedIndex = 0;
                _ = ExplainPhrase();
                break;
            case Act.Talk: _ = Talk(); break;
            case Act.SaveState:
                var saving = emu;
                saving.Invoke(() => { var ok = saving.SaveState(state); Dispatcher.UIThread.Post(() => Toast(ok ? T("Estado guardado") : T("No se ha podido guardar el estado"))); });
                break;
            case Act.LoadState:
                if (!File.Exists(state)) { Toast(T("Todavía no has guardado ningún estado")); break; }
                var loading = emu;
                loading.Invoke(() =>
                {
                    var ok = loading.LoadState(state, 1);
                    var text = loading.Phrases.Last;
                    Dispatcher.UIThread.Post(() => { Toast(ok ? T("Estado cargado") : T("No se ha podido cargar el estado")); if (ok && text != "") ShowPhrase(text, false); });
                });
                break;
        }
    }

    static string Hint(Act act) => Controls.Shown(act) is { Length: > 0 } s ? $" ({s})" : "";

    void ShowControls(string message = "")
    {
        var grid = new Grid { ColumnDefinitions = new("*,130,150,150") };
        void Put(Control c, int row, int col) { Grid.SetRow(c, row); Grid.SetColumn(c, col); grid.Children.Add(c); }
        void Head(string s, int col) => Put(Text(s, 13, Muted), 0, col);
        grid.RowDefinitions.Add(new(GridLength.Auto));
        Head(T("Teclado"), 1); Head(T("Mando"), 2); Head(T("Mando (alternativo)"), 3);
        var note = Text(message != "" ? message : T("Pulsa una casilla y después la tecla o el botón nuevo. Esc cancela y Supr la deja vacía."), 13, message != "" ? Accent : Muted);

        Button Cell(string text) => new()
        {
            Content = new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center }, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 6, 2),
        };
        void Done(string what, Act act, Act? lost)
        {
            capture = null;
            ShowControls(lost is { } l ? T("{0} es ahora {1}. {2} se ha quedado sin él.", what, Controls.Name(act), Controls.Name(l)) : T("Guardado."));
        }

        int row = 1;
        foreach (var act in Enum.GetValues<Act>())
        {
            var b = Controls.Map[act];
            grid.RowDefinitions.Add(new(GridLength.Auto));
            Put(new TextBlock { Text = Controls.Name(act), VerticalAlignment = VerticalAlignment.Center }, row, 0);

            var key = Cell(Controls.Name(b.Key));
            key.Click += (_, _) =>
            {
                if (capture != null) return;
                key.Content = T("Pulsa…");
                capture = k =>
                {
                    if (k == Key.Escape) { capture = null; ShowControls(); }
                    else if (k == Key.Delete) Done("", act, Controls.SetKey(act, Key.None));
                    else Done(Controls.Name(k), act, Controls.SetKey(act, k));
                };
            };
            Put(key, row, 1);

            foreach (var second in new[] { false, true })
            {
                var pad = Cell(Controls.Name(second ? b.Pad2 : b.Pad));
                pad.Click += (_, _) =>
                {
                    if (capture != null) return;
                    pad.Content = T("Pulsa…");
                    var before = Gamepad.Pressed();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                    timer.Tick += (_, _) =>
                    {
                        var now = Gamepad.Pressed();
                        var pressed = now & ~before;
                        before = now;
                        if (pressed == 0) return;
                        timer.Stop();
                        var button = pressed & (PadButton)(~(uint)pressed + 1);
                        Done(Controls.Name(button), act, Controls.SetPad(act, second, button));
                    };
                    capture = k =>
                    {
                        if (k is not (Key.Escape or Key.Delete)) return;
                        timer.Stop();
                        if (k == Key.Delete) Done("", act, Controls.SetPad(act, second, PadButton.None));
                        else { capture = null; ShowControls(); }
                    };
                    timer.Start();
                };
                Put(pad, row, second ? 3 : 2);
            }
            ++row;
        }

        var reset = new Button { Content = T("Restablecer") };
        reset.Click += (_, _) => { if (capture != null) return; Controls.Reset(); ShowControls(T("Controles de fábrica.")); };
        var offset = home.Offset;
        Page(T("Controles"), note, reset, grid);
        Dispatcher.UIThread.Post(() => home.Offset = offset, DispatcherPriority.Loaded);
        ShowHints();
    }
}