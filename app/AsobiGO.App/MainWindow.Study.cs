using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AsobiGO;

// Panel de estudio: frase, detalle de palabra, vocabulario y preguntas a la IA.
sealed partial class MainWindow
{
    static readonly IBrush Selected = Look.Soft;
    static readonly IBrush Mine = Look.Dim;
    static readonly IBrush[] Levels = new[] { "#E57373", "#FFB74D", "#FFF176", "#81C784", "#64B5F6" }.Select(c => (IBrush)new SolidColorBrush(Color.Parse(c))).ToArray();

    readonly Dictionary<(string, string), WordInfo> infos = [];
    readonly List<Turn> turns = [];
    bool chatBusy;

    record WordInfo(string Reading, string Es, string En, int Level);

    // N1 rojo … N5 azul.
    static IBrush LevelBrush(int n) => n is >= 1 and <= 5 ? Levels[n - 1] : Muted;

    void ShowPhrase(string text, bool record)
    {
        phrase = text;
        live.Text = "";
        translation.Text = explanation.Text = "";
        explain.IsEnabled = true;
        words.Children.Clear();
        detail.Children.Clear();
        var list = Japanese.Analyze(text);
        if (record && store != null)
        {
            store.SeePhrase(text);
            fresh = [];
            if (dict.Ready)
                foreach (var w in list.Where(w => w.IsVocab))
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
        var e = dict.Find(lemma, reading);
        var basic = Dict.Basic(lemma);
        var kana = !lemma.Any(Japanese.IsKanji);
        return infos[(lemma, reading)] = new WordInfo(
            kana ? Japanese.ToHiragana(lemma) : e != null ? e.Readings.Split('、').FirstOrDefault(r => r == reading) ?? e.Readings.Split('、')[0] : reading,
            basic != "" ? basic : e == null ? "" : e.Es != "" && !En ? e.Es : e.En,
            basic != "" || e == null || e.Es == "" || En ? "" : e.En, dict.Level(lemma, e));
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
        detail.Children.Add(Line($"{w.Surface}  ", 26, Brushes.White, $"{w.Reading}"));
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
            var again = new Button { Content = T("Nueva conversación"), Padding = new Thickness(8, 3), FontSize = 12 };
            again.Click += (_, _) => { if (!chatBusy) ResetChat(); };
            chat.Children.Add(again);
        }
        chatInput.Text = "";
        turns.Add(new Turn("user", question));
        Bubble(question, true);
        var answer = Bubble(T("Pensando…"), false);
        var asked = turns.TakeLast(9).ToList();
        var facts = Facts(question);
        try
        {
            var text = (await Task.Run(() => tutor.Chat(asked, phrase, facts))).Trim().Replace("**", "").Replace("\n*  ", "\n• ");
            answer.Text = text;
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

    SelectableTextBlock Bubble(string text, bool mine)
    {
        var t = new SelectableTextBlock { Text = text, FontFamily = JpFont, FontSize = 15, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
        chat.Children.Add(new Border
        {
            Child = t, Background = mine ? Mine : Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8),
            Margin = mine ? new Thickness(48, 0, 0, 0) : new Thickness(0, 0, 24, 0), HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        });
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
        return t;
    }
}
