namespace AsobiGO;

/* Junta los glifos que el juego va pintando en frases: una frase termina
 * cuando pasan GapFrames fotogramas sin glifos nuevos. */
sealed class PhraseTracker(Dictionary<int, string> table)
{
    const int GapFrames = 20;
    readonly List<string> pieces = []; // lo pintado en cada fotograma
    LearnedFont? font;
    SpriteText? sprites;
    int repeated, code = -1, redraw;   // redraw: 1 si repinta la línea entera con cada letra; -1 si además lo hace del final al principio
    bool done;
    uint frame, tick, last;
    string previous = "", shown = "";
    Proofreader? proof;                // solo con letras aprendidas
    Task checking = Task.CompletedTask;

    public event Action<string>? Typing;
    public event Action<string>? Completed;

    public Action? LettersChanged;
    readonly Dictionary<uint, HashSet<ushort>> others = [];

    public string Last => previous;

    public void Use(LearnedFont f, byte[] rom)
    {
        proof = new(f);
        font = f;
        table = proof.Table;
        sprites = SpriteText.For(rom, f with { Table = table });
    }

    string Clear(string text) => proof?.Resolve(text) ?? text;

    /* Espera a que salgan las frases que aún se están repasando. */
    public void Finish() => checking.Wait();

    // Para guardar con el estado del juego la frase que hay en pantalla, entera o a medias.
    public string Dump() => previous + "\n" + Clear(Text()).Replace('\n', '／');

    public void Load(string saved)
    {
        var parts = saved.Split('\n');
        previous = parts[0];
        pieces.Clear();
        if (parts.Length > 1 && parts[1] != "") pieces.Add(parts[1]);
        last = tick;
    }

    public void Feed(uint[] frames, ushort[] codes, uint[] pcs, byte[] breaks, int n)
    {
        ++tick;
        if (sprites != null && tick % 2 == 0)
        {
            var now = sprites.Read();
            if (sprites.Used) Show(now);
        }
        if (sprites is { Used: true }) return;
        if (font != null) n = Clean(frames, codes, pcs, n);
        if (n == 0)
        {
            if (pieces.Count > 0 && tick - last > GapFrames) Close();
            return;
        }
        pieces.Add(string.Concat(codes.Take(n).Select((c, i) => (font == null && breaks[i] != 0 ? "\n" : "") + (table.TryGetValue(c, out var s) ? s : "□"))));
        if (font != null && redraw == 0) redraw = Redraws(1) ? 1 : Redraws(-1) ? -1 : 0;
        last = tick;
        var typed = Text();
        if (redraw == 0 && proof is { Backwards: true }) typed = string.Concat(typed.Reverse());
        Typing?.Invoke(Clear(typed).Trim('\n').Replace('\n', '／'));
    }

    // Con letras aprendidas: quita las lecturas repetidas, lo que no es letra y los espacios de relleno.
    int Clean(uint[] frames, ushort[] codes, uint[] pcs, int n)
    {
        int kept = 0;
        for (int i = 0; i < n; ++i)
        {
            if (!table.TryGetValue(codes[i], out var c) || !Reads(pcs[i], codes[i])) continue;
            repeated = codes[i] == code && frames[i] == frame ? repeated + 1 : 0;
            (code, frame) = (codes[i], frames[i]);
            if (repeated % font!.Repeat != 0) continue;
            if (c == "　" && (kept > 0 ? table[codes[kept - 1]] == "　" : pieces.Count == 0 || pieces[^1][^1] == '　')) continue;
            codes[kept++] = codes[i];
        }
        return kept;
    }

    // La instrucción principal siempre vale; otra cercana, cuando ya ha leído varias letras distintas y casi todas kana.
    bool Reads(uint pc, ushort letter)
    {
        if (pc == font!.Reader || font.Others.Contains(pc)) return true;
        if (!others.TryGetValue(pc, out var seen)) others[pc] = seen = [];
        if (!seen.Add(letter) || seen.Count < 3 || seen.Count(x => Clear(table[x])[0] is >= 'ぁ' and <= 'ー') < .6 * seen.Count) return false;
        font.Others.Add(pc);
        LettersChanged?.Invoke();
        return true;
    }

    static bool Grows(string a, string b, int way) => way > 0 ? b.StartsWith(a, StringComparison.Ordinal) : b.EndsWith(a, StringComparison.Ordinal);

    // Cuatro fotogramas seguidos en los que se repite lo anterior y se le añade algo.
    bool Redraws(int way)
    {
        int n = pieces.Count;
        if (n < 5) return false;
        for (int i = n - 4; i < n; ++i) if (pieces[i].Length <= pieces[i - 1].Length || !Grows(pieces[i - 1], pieces[i], way)) return false;
        return true;
    }

    string Text()
    {
        if (redraw == 0) return string.Concat(pieces);
        static string Sorted(string s) => string.Concat(s.Order());
        var lines = new List<string>();
        foreach (var p in pieces)
        {
            // A veces cambia el orden en que repinta un par de letras: sigue siendo la misma línea.
            if (lines.Count > 0 && (Grows(lines[^1], p, redraw) || Sorted(lines[^1]) == Sorted(p))) lines[^1] = p; else lines.Add(p);
        }
        return string.Concat(lines.Select(l => redraw > 0 ? l : string.Concat(l.Reverse())));
    }

    void Show(string now)
    {
        if (now != shown)
        {
            if (!done && !now.StartsWith(shown, StringComparison.Ordinal)) Complete(shown);
            (shown, last, done) = (now, tick, false);
            if (now != "") Typing?.Invoke(Clear(now));
        }
        else if (!done && tick - last > GapFrames) { Complete(now); done = true; }
    }

    void Close()
    {
        var text = Text();
        pieces.Clear();
        Complete(text);
    }

    void Complete(string text)
    {
        if (proof == null) { Say(text); return; }
        // Repasar los kanji lleva unos milisegundos: no en el hilo del emulador.
        checking = checking.ContinueWith(_ =>
        {
            if (redraw == 0 && sprites is not { Used: true }) text = proof.Order(text);
            if (proof.Learn(text)) LettersChanged?.Invoke();
            Say(proof.Resolve(text));
        });
    }

    void Say(string text)
    {
        text = text.Replace('?', '？').Replace('!', '！').Trim('□', ' ', '　', '▼', '▽', '－');
        // Opciones de un menú: una lista, sin repetir el título que algunos pintan dos veces.
        if (text.Contains('\n')) text = string.Join('／', text.Split('\n').Select(t => t.Trim('□', ' ', '　', '－')).Where(t => t != "").Distinct());
        // En pequeño, っ y ッ son casi iguales: entre katakana solo puede ser ッ.
        if (font != null) text = System.Text.RegularExpressions.Regex.Replace(text, "(?<=[ァ-ヶ])っ(?=[ァ-ヶ])", "ッ");
        // Y una raya delante de un kanji es 一.
        if (font != null) text = System.Text.RegularExpressions.Regex.Replace(text, "―(?=[一-龥つ])", "一");
        if (text.Length < 2 || text == previous) return;
        previous = text;
        Completed?.Invoke(text);
    }
}
