using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AsobiGO;

// Panel de estudio: frase, detalle de palabra, vocabulario y preguntas a la IA.
sealed partial class MainWindow
{
    static readonly IBrush Selected = Look.Soft;
    static readonly IBrush Mine = Look.Dim;
    static readonly IBrush[] Levels = new[] { "#E57373", "#FFB74D", "#FFF176", "#81C784", "#64B5F6" }.Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    readonly Dictionary<(string, string), WordInfo> infos = [];
    Dictionary<string, string> names = []; // personajes del juego
    readonly List<Turn> turns = [];
    readonly List<CheckBox> romajiBoxes = [];
    readonly Button mic = new() { Content = new PathIcon { Width = 14, Height = 16, Data = Geometry.Parse("M12,14A3,3 0 0,0 15,11V5A3,3 0 0,0 9,5V11A3,3 0 0,0 12,14M17.3,11C17.3,14 14.76,16.1 12,16.1C9.24,16.1 6.7,14 6.7,11H5C5,14.41 7.72,17.23 11,17.72V21H13V17.72C16.28,17.23 19,14.41 19,11H17.3Z") }, Focusable = false, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(9, 6) };
    readonly Button camera = new() { Content = "📷", Focusable = false, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(9, 6) };
    Recorder? recorder;
    Border? voiceOffer;
    bool chatBusy, listening;

    record WordInfo(string Reading, string Es, string En, int Level);

    // N1 rojo … N5 azul.
    static IBrush LevelBrush(int n) => n is >= 1 and <= 5 ? Levels[n - 1] : Muted;

    void ShowPhrase(string text, bool record)
    {
        phrase = text;
        live.Text = "";
        translation.Text = "";
        ShowExplanation("");
        explain.IsEnabled = true;
        words.Children.Clear();
        detail.Children.Clear();
        var list = Japanese.Analyze(text);
        if (record && store != null)
        {
            store.SeePhrase(text);
            fresh = [];
            if (dict.Ready)
                foreach (var w in list.Where(w => w.IsVocab && !names.ContainsKey(w.Head.Base)))
                {
                    var i = Info(w.Head.Base, w.Head.Reading);
                    if (i.Es == "" && w.Head.Pos1 != "固有名詞") continue;
                    if (store.SeeWord(w.Head.Base, i.Reading, Japanese.Kind(w.Head), i.Es, text)) fresh.Add(w.Head.Base);
                }
        }
        foreach (var w in list) words.Children.Add(Chip(w));
        phraseCard.IsVisible = true;
        status.IsVisible = false;
        ShowGrammar(text, list);
        var first = list.FindIndex(w => w.IsContent);
        detailCard.IsVisible = first >= 0;
        if (first >= 0) ShowWord(list[first], words.Children[first]);
        if (tabs.SelectedIndex == 2) RefreshHistory();
        else if (tabs.SelectedIndex == 1 && record) RefreshVocab();
    }

    // Lectura de la forma de diccionario, significado en el idioma elegido (sin español, en inglés) y nivel.
    WordInfo Info(string lemma, string reading)
    {
        if (infos.TryGetValue((lemma, reading), out var hit)) return hit;
        if (names.TryGetValue(lemma, out var name)) return infos[(lemma, reading)] = new WordInfo(Japanese.ToHiragana(lemma), T("nombre de un personaje: {0}", name), "", 0);
        var e = dict.Find(lemma, reading);
        var basic = Dict.Basic(lemma);
        var kana = !lemma.Any(Japanese.IsKanji);
        return infos[(lemma, reading)] = new WordInfo(
            kana ? Japanese.ToHiragana(lemma) : e != null ? e.Readings.Split('、').FirstOrDefault(r => r == reading) ?? e.Readings.Split('、')[0] : reading,
            basic != "" ? basic : e == null ? "" : e.Es != "" && !En ? e.Es : e.En,
            basic != "" || e == null || e.Es == "" || En ? "" : e.En, dict.Level(lemma, e));
    }

    // Las partes de la frase que tiene que explicar la IA, sin signos ni repetidas.
    List<Piece> Pieces(List<Word> list)
    {
        var pieces = new List<Piece>();
        for (int i = 0; i < list.Count; ++i)
        {
            var w = list[i];
            if (w.Head.Pos == "記号") continue;
            if (Expression(list, i) is { } set)
            {
                pieces.Add(new Piece(string.Concat(list.Skip(i).Take(set.Count).Select(x => x.Surface)), set.Hint));
                i += set.Count - 1;
                continue;
            }
            // のさ, のよ, んだよ…: la explicación va junto con las partículas finales.
            if (w.Head is { Pos: "名詞", Pos1: "非自立", Base: "の" or "ん" } && (w.Tail.Count > 0 || i + 1 < list.Count && list[i + 1].Head is { Pos: "助詞", Base: "さ" or "よ" or "ね" or "か" or "な" }))
            {
                var (ja, hint) = (w.Surface, T("explica o pide una explicación: «es que…»"));
                for (; i + 1 < list.Count && list[i + 1].Head is { Pos: "助詞", Base: "さ" or "よ" or "ね" or "か" or "な" or "ぞ" or "ぜ" or "わ" }; ++i)
                {
                    ja += list[i + 1].Surface;
                    hint += $"; {list[i + 1].Surface}: {Japanese.Gloss(list[i + 1].Head)}";
                }
                pieces.Add(new Piece(ja, hint));
            }
            else if (w.Head.Base is "なに" or "何" or "だれ" or "誰" or "どこ" or "いつ" or "どれ" && i + 1 < list.Count && list[i + 1].Head is { Pos: "助詞", Base: "も" })
                pieces.Add(new Piece(w.Surface + list[++i].Surface, T("{0} ＋も: con negación, «nada», «nadie», «ningún…»; sin ella, «todo», «siempre»…", About(w))));
            else
            {
                // El diccionario en español se deja acepciones: 切れる no trae «cortarse».
                var more = En || w.IsParticle || names.ContainsKey(w.Head.Base) || Dict.Basic(w.Head.Base) != "" ? "" : Info(w.Head.Base, w.Head.Reading).En;
                pieces.Add(new Piece(w.Surface, About(w), more.Length > 160 ? more[..160] : more));
            }
        }
        return pieces.DistinctBy(p => p.Ja).ToList();
    }

    // Expresiones hechas de varias palabras (くせに, さっきから): se explican enteras.
    (int Count, string Hint)? Expression(List<Word> list, int i)
    {
        for (int n = Math.Min(4, list.Count - i); n > 1; --n)
        {
            var part = list.GetRange(i, n);
            if (part.Any(w => w.Head.Pos == "記号" || names.ContainsKey(w.Head.Base))) continue;
            var key = Japanese.ToHiragana(string.Concat(part.Select(w => w.Surface))).TrimEnd('っ');
            if (Dict.Basic(key) is { Length: > 0 } basic) return (n, basic);
            // En kana, solo lo que se suele escribir así: からな o ぼくが coinciden por azar con palabras raras. 今日は no es «hola».
            bool kana = !key.Any(Japanese.IsKanji);
            if (key.Length < (kana ? 4 : 3) || part[^1].Surface == "は") continue;
            if (dict.Candidates(key, key, 1, kana ? 2 : 0).FirstOrDefault() is { } e) return (n, e.Es != "" && !En ? e.Es : e.En);
        }
        return null;
    }

    string About(Word w)
    {
        var h = w.Head;
        if (names.ContainsKey(h.Base)) return Info(h.Base, h.Reading).Es;
        if (w.IsParticle) return Japanese.Gloss(h) is { Length: > 0 } g ? g : T(Japanese.Kind(h));
        if (h is { Pos: "名詞", Pos1: "非自立", Base: "の" or "ん" }) return T("convierte lo anterior en sustantivo: «el hecho de…», «lo que…»");
        var i = Info(h.Base, h.Reading);
        var means = i.Es;
        // En kana puede ser más de una palabra: la IA elige por el contexto.
        if (Dict.Basic(h.Base) == "" && !h.Base.Any(Japanese.IsKanji) && dict.Candidates(h.Base, h.Reading, 4) is { Count: > 1 } same)
            means = string.Join(" / ", same.Where(e => e.Kanji != "" || e.Es != "").Select(e => $"{(e.Kanji == "" ? h.Base : e.Kanji.Split('、')[0])} = {(e.Es != "" && !En ? e.Es : e.En)}"));
        if (i.Level == 0 && Dict.Basic(h.Base) == "" && dict.Candidates(h.Base, h.Reading, 1, 3).Count == 0 && h.Base.All(c => c is >= 'ァ' and <= 'ヺ' or 'ー')) means = T("puede ser un nombre propio") + (means == "" ? "" : "; " + means);
        var how = h is { Pos: "動詞" or "形容詞", Form: "基本形" } && w.Tail.Count == 0 ? T(" (en forma de diccionario: presente o futuro, informal)") : w.Tail.Count > 0 ? " (" + string.Join("; ", Japanese.Explain(w)) + ")" : "";
        return (means == "" ? T(Japanese.Kind(h)) : means) + how;
    }

    Control Chip(Word w)
    {
        var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(new TextBlock
        {
            Text = w.HasKanji ? w.Reading : " ", FontFamily = JpFont, FontSize = 11, Foreground = Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        box.Children.Add(new TextBlock
        {
            Text = w.Surface, FontFamily = JpFont, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = fresh.Contains(w.Head.Base) && w.IsVocab ? Accent : Brushes.White,
        });
        if (Settings.Current.Romaji)
            box.Children.Add(new TextBlock { Text = w.Head.Pos == "記号" ? " " : Romaji.Of(w), FontSize = 12, Foreground = Brushes.White, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center });
        if (w.Head.Pos == "記号") return new Border { Child = box, Padding = new Thickness(1, 4) };
        var n = !w.IsParticle && dict.Ready ? Info(w.Head.Base, w.Head.Reading).Level : 0;
        box.Children.Add(new TextBlock
        {
            Text = n > 0 ? $"N{n}" : w.IsParticle ? T("part.") : "·", FontSize = 10, Foreground = LevelBrush(n), HorizontalAlignment = HorizontalAlignment.Center,
        });
        var b = new Button { Content = box, Padding = new Thickness(3, 2), Margin = new Thickness(1), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false };
        b.Click += (_, _) => ShowWord(w, b);
        return b;
    }

    void ShowWord(Word w, Control chip)
    {
        foreach (var c in words.Children.OfType<Button>()) c.Background = c == chip ? Selected : Brushes.Transparent;
        detailCard.IsVisible = true;
        detail.Children.Clear();
        var h = w.Head;
        detail.Children.Add(Line($"{w.Surface}  ", 26, Brushes.White, w.Reading + (Settings.Current.Romaji ? $" · {Romaji.Of(w)}" : "")));
        var i = dict.Ready && !w.IsParticle ? Info(h.Base, h.Reading) : null;
        var es = w.IsParticle ? Japanese.Gloss(h) : i?.Es ?? "";
        if (es == "" && w.IsParticle && dict.Ready) es = Info(h.Base, h.Reading).Es;
        if (i is { Level: > 0 }) detail.Children.Add(Text($"JLPT N{i.Level}", 13, LevelBrush(i.Level)));
        detail.Children.Add(Text(T(Japanese.Kind(h)) + (w.IsParticle ? "" : " · " + T("forma de diccionario: {0}", h.Base) + (i != null && i.Reading != h.Base ? $" ({i.Reading})" : "")), 13, Muted));
        if (w.IsVocab && fresh.Contains(h.Base)) detail.Children.Add(Text(T("Palabra nueva en este juego"), 12, Accent));
        if (es != "") detail.Children.Add(Text(es, 15, Brushes.White));
        else if (dict.Ready) detail.Children.Add(Text(T("No está en el diccionario."), 13, Muted));
        if (i != null && i.En != "") detail.Children.Add(Text(T("En inglés: ") + i.En, 13, Muted));
        var ask = new Button { Content = T("Preguntar a la IA"), Padding = new Thickness(8, 3), FontSize = 12 };
        ask.Click += (_, _) => { tabs.SelectedIndex = 3; _ = Chat(T("¿Qué significa 「{0}」 en la frase 「{1}」?", w.Surface, phrase)); };
        detail.Children.Add(ask);

        var how = Japanese.Explain(w);
        if (how.Count > 1)
        {
            detail.Children.Add(Text(T("Cómo se forma"), 13, Accent));
            foreach (var l in how) detail.Children.Add(Text(l, 14, Brushes.White));
        }

        foreach (var c in w.Surface.Where(Japanese.IsKanji).Distinct())
        {
            var k = dict.Ready ? dict.Kanji(c) : null;
            if (k == null) continue;
            detail.Children.Add(Line($"{c}  ", 22, Brushes.White,
                $"{(k.Es != "" && !En ? k.Es : k.En)}\non: {k.On}   kun: {k.Kun}\n" + T("{0} trazos", k.Strokes) + (k.Jlpt > 0 ? $" · JLPT N{k.Jlpt}" : " · " + T("fuera del JLPT"))));
        }
        if (w.IsContent) ShowExamples(w, es);
    }

    // Casilla de rōmaji: hay una en cada pestaña y todas cambian el mismo ajuste.
    CheckBox RomajiBox()
    {
        var box = new CheckBox { Content = T("Mostrar rōmaji"), IsChecked = Settings.Current.Romaji, Focusable = false, FontSize = 13, MinHeight = 0 };
        ToolTip.SetTip(box, T("La lectura en letras latinas, para quien todavía no lee kana."));
        romajiBoxes.Add(box);
        box.IsCheckedChanged += (_, _) =>
        {
            bool on = box.IsChecked == true;
            if (Settings.Current.Romaji == on) return;
            Settings.Save(Settings.Current with { Romaji = on });
            foreach (var b in romajiBoxes) b.IsChecked = on;
            RefreshVocab();
            RefreshHistory();
            if (phrase == "") return;
            // Se redibuja la frase sin perder la palabra elegida ni lo que haya dicho la IA.
            var (tr, ex, ready) = (translation.Text, explained, explain.IsEnabled);
            int chosen = words.Children.ToList().FindIndex(c => c is Button { Background: var b } && b == Selected);
            ShowPhrase(phrase, false);
            if (chosen >= 0) ShowWord(Japanese.Analyze(phrase)[chosen], words.Children[chosen]);
            (translation.Text, explain.IsEnabled) = (tr, ready);
            ShowExplanation(ex);
        };
        return box;
    }

    // Abre una palabra del vocabulario dentro de la frase donde salió.
    void OpenWord(SeenWord seen)
    {
        ShowPhrase(seen.Example, false);
        tabs.SelectedIndex = 0;
        var list = Japanese.Analyze(seen.Example);
        var i = list.FindIndex(w => w.Head.Base == seen.Lemma);
        if (i >= 0) ShowWord(list[i], words.Children[i]);
    }

    void RefreshVocab()
    {
        if (store == null) return;
        var find = (search.Text ?? "").Trim();
        var all = store.Words().Select(w => (Word: w, Info: dict.Ready ? Info(w.Lemma, w.Reading) : new WordInfo(w.Reading, w.Meaning, "", 0))).ToList();
        var shown = all.Where(x => level.SelectedIndex switch { 0 => true, 6 => x.Info.Level == 0, var i => x.Info.Level == 6 - i })
            .Where(x => find == "" || x.Word.Lemma.Contains(find) || x.Info.Reading.Contains(Japanese.ToHiragana(find)) || x.Info.Es.Contains(find, StringComparison.CurrentCultureIgnoreCase));
        shown = order.SelectedIndex switch
        {
            0 => shown.OrderBy(x => Japanese.ToHiragana(x.Info.Reading), StringComparer.Ordinal),
            1 => shown.OrderByDescending(x => x.Word.Count).ThenBy(x => x.Info.Reading, StringComparer.Ordinal),
            _ => shown.OrderByDescending(x => x.Word.Last),
        };
        var rows = shown.ToList();
        vocab.ItemsSource = rows.Select(x =>
        {
            var times = Text($"×{x.Word.Count}", 15, Accent);
            ToolTip.SetTip(times, T(x.Word.Count == 1 ? T("Ha salido {0} vez") : T("Ha salido {0} veces"), x.Word.Count));
            DockPanel.SetDock(times, Dock.Right);
            var p = new StackPanel { Spacing = 2 };
            p.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Text(x.Word.Lemma, 20, Brushes.White), Center(Text(x.Info.Reading == x.Word.Lemma ? "" : x.Info.Reading, 13, Muted)),
                    Center(Text(x.Info.Level > 0 ? $"N{x.Info.Level}" : "", 12, LevelBrush(x.Info.Level))), Center(Text(T(x.Word.Kind), 12, Muted)),
                },
            });
            if (Settings.Current.Romaji) p.Children.Add(Text(Romaji.OfLemma(x.Info.Reading, x.Word.Kind), 13, Accent));
            var meaning = x.Info.Es != "" ? x.Info.Es : x.Word.Meaning;
            if (meaning != "") p.Children.Add(Text(meaning, 13, Brushes.White));
            p.Children.Add(Text(x.Word.Example, 12, Muted));
            return new DockPanel { Tag = x.Word, Children = { times, p } };
        }).ToList();
        vocabCount.Text = rows.Count == all.Count ? T("{0} palabras", all.Count) : T("{0} de {1} palabras", rows.Count, all.Count);
    }

    static Control Center(Control c) { c.VerticalAlignment = VerticalAlignment.Center; return c; }

    void ResetChat()
    {
        turns.Clear();
        chat.Children.Clear();
        voiceOffer = null;
        chat.Children.Add(Text(T("Pregunta lo que quieras sobre japonés, en español, romaji o kana."), 13, Muted));
        foreach (var s in new[] { T("hajimemashite ¿qué es?"), T("¿Qué diferencia hay entre は y が?"), T("Explícame la última frase del juego") })
        {
            var b = new Button { Content = s, FontSize = 13 };
            b.Click += (_, _) => _ = Chat(s);
            chat.Children.Add(b);
        }
    }

    // Lo que dice el diccionario de las palabras en japonés o romaji de la pregunta.
    string Facts(string question)
    {
        if (!dict.Ready) return "";
        var lines = new List<string>();
        void Add(string shown, string lemma, string reading, bool known)
        {
            var i = Info(lemma, reading);
            if (i.Es != "" && (!known || i.Level > 0 || Dict.Basic(lemma) != "")) lines.Add($"{shown} = {lemma} ({i.Reading}): {i.Es}");
        }
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(question, "[ぁ-んァ-ヶー々一-鿿]+"))
            foreach (var w in Japanese.Analyze(m.Value))
                if (w.IsParticle && Japanese.Gloss(w.Head) is { Length: > 0 } g) lines.Add(T("{0} = partícula: {1}", w.Surface, g));
                else Add(w.Surface, w.Head.Base, w.Head.Reading, false);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(question, "[A-Za-zāūō]{3,}"))
            if (Romaji.ToKana(m.Value) is { } k)
                foreach (var w in Japanese.Analyze(k).Where(w => w.IsVocab)) Add(m.Value, w.Head.Base, w.Head.Reading, true);
        return string.Join("\n", lines.Distinct().Take(12));
    }

    async Task Chat(string question)
    {
        question = question.Trim();
        if (tutor == null || question == "" || chatBusy) return;
        chatBusy = true;
        if (turns.Count == 0)
        {
            chat.Children.Clear();
            voiceOffer = null;
            var again = new Button { Content = T("Nueva conversación"), Padding = new Thickness(8, 3), FontSize = 12 };
            again.Click += (_, _) => { if (!chatBusy) ResetChat(); };
            chat.Children.Add(again);
        }
        chatInput.Text = "";
        var shot = emu != null && (camera.Classes.Contains("on") || AsksScreen.IsMatch(question)) ? Screenshot(emu) : null;
        camera.Classes.Set("on", false);
        turns.Add(new Turn("user", question, shot == null ? null : Convert.ToBase64String(shot)));
        Bubble(question, true, shot);
        var answer = Bubble(T("Pensando…"), false);
        var asked = turns.TakeLast(9).ToList();
        var facts = Facts(question);
        try
        {
            var text = (await Task.Run(() => tutor.Chat(asked, phrase, facts))).Trim().Replace("**", "").Replace("\n*  ", "\n• ");
            Rich.Fill(answer, text);
            turns.Add(new Turn("assistant", text));
        }
        catch (Exception ex)
        {
            answer.Text = Ai.Describe(ex, AiConfig.Current);
            turns.RemoveAt(turns.Count - 1);
        }
        chatBusy = false;
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    // «¿Qué pone aquí?», «qué dice en la pantalla», «¿qué estoy viendo?», «saca una captura», «what does this say»…
    static readonly Regex AsksScreen = new(@"\b(qu[eé]\s+(me\s+)?(pone|dice|hay|ves|sale|est[aá]\s+escrito)\b.*\b(aqu[ií]|ah[ií]|pantalla|imagen)|(la|esta) (pantalla|captura)\b|(what|read)\b.*\b(say|says|see|written|read|this)\b.*\bhere\b|what\s+does\s+(this|it|that)\s+say|screen(shot)?\b)|\b(lee|l[eé]eme|traduce|trad[uú]ceme)\s+(esto|lo que (pone|dice))\b|\b(read|translate)\s+this\b|^\W*qu[eé]\s+(pone|dice)\W*$|\bqu[eé]\s+((estoy|estamos)\s+(viendo|mirando)|veo|ves|se\s+ve|es\s+esto|(est[aá]\s+)?pasa(ndo)?)\b|\bd[oó]nde\s+estoy\b|\b(mira|analiza)\s+(esto|el\s+juego|la\s+(escena|imagen))\b|\b(saca|haz|toma|mira|analiza)\b.*\b(captura|foto|pantalla)\b|\bwhat\s+(am\s+i|are\s+we)\s+(seeing|looking)|\bwhat\s+(do|can)\s+you\s+see\b|\bwhat('s|\s+is)\s+(this|happening|going\s+on)\b|\bwhere\s+am\s+i\b|\blook\s+at\s+(this|the)\b",
        RegexOptions.IgnoreCase);

    // La imagen del juego sin filtros y cuatro veces más grande, que la IA lee mejor.
    static byte[] Screenshot(Emulator e)
    {
        var big = new uint[960 * 640];
        Scaler.Repeat(e.Frame, Emulator.Width, Emulator.Height, big, 4);
        using var b = new WriteableBitmap(new PixelSize(960, 640), new Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
        Fill(b, big);
        using var s = new MemoryStream();
        b.Save(s);
        return s.ToArray();
    }

    // Pulsar otra vez mientras escucha envía lo dicho sin esperar al silencio.
    async Task Talk()
    {
        if (recorder != null) { recorder.Finish(); return; }
        panel.IsVisible = true;
        tabs.SelectedIndex = 3;
        if (tutor == null || chatBusy || listening) return;
        if (!Voice.Ready) { OfferVoice(); return; }
        listening = true;
        var playing = emu is { Paused: false } ? emu : null;
        var hint = chatInput.Watermark;
        try
        {
            float[]? samples;
            using (recorder = new Recorder())
            {
                // Con el juego en pausa, su música no se cuela en el micrófono.
                if (playing != null) playing.Paused = true;
                mic.Classes.Set("on", true);
                chatInput.Watermark = T("Te escucho…");
                samples = await recorder.Record();
            }
            recorder = null;
            if (playing != null) playing.Paused = false;
            mic.Classes.Set("on", false);
            chatInput.Watermark = T("Entendiendo…");
            var text = samples == null ? "" : await Task.Run(() => Voice.Text(samples));
            if (text == "") Toast(T("No te he oído"));
            else _ = Chat(text);
        }
        catch (NAudio.MmException) { Toast(T("No puedo usar el micrófono. Comprueba que está conectado y permitido en Windows.")); }
        catch (Exception ex) { Toast(T("No he podido entender el audio: {0}", ex.Message)); }
        recorder = null;
        if (playing != null) playing.Paused = false;
        mic.Classes.Set("on", false);
        chatInput.Watermark = hint;
        listening = false;
    }

    void OfferVoice()
    {
        if (voiceOffer != null) { voiceOffer.BringIntoView(); return; }
        var about = Text(T("Para preguntar hablando hay que descargar una vez Whisper ({0} MB, de huggingface.co). Es gratis y funciona en tu PC: tu voz no sale de él.", Voice.Megabytes), 14, Brushes.White);
        var get = new Button { Content = T("Descargar"), Classes = { "primary" } };
        voiceOffer = Box(about, get);
        chat.Children.Add(voiceOffer);
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
        get.Click += async (_, _) =>
        {
            get.IsEnabled = false;
            try
            {
                await Task.Run(() => Voice.Download(p => Dispatcher.UIThread.Post(() => get.Content = T("Descargando… {0} %", p))));
                about.Text = T("Listo. Pulsa el micrófono y pregunta: cuando te calles, se envía solo.");
                get.IsVisible = false;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                about.Text = T("No he podido descargarlo. Comprueba la conexión y prueba otra vez.");
                Dispatcher.UIThread.Post(() => get.Content = T("Descargar"));
                get.IsEnabled = true;
            }
        };
    }

    SelectableTextBlock Bubble(string text, bool mine, byte[]? shot = null)
    {
        var t = new SelectableTextBlock { Text = text, FontFamily = JpFont, FontSize = 15, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
        chat.Children.Add(new Border
        {
            Child = shot == null ? t : new StackPanel { Spacing = 6, Children = { new Image { Source = new Bitmap(new MemoryStream(shot)), Width = 180, HorizontalAlignment = HorizontalAlignment.Right }, t } },
            Background = mine ? Mine : Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8),
            Margin = mine ? new Thickness(48, 0, 0, 0) : new Thickness(0, 0, 24, 0), HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        });
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
        return t;
    }
}
