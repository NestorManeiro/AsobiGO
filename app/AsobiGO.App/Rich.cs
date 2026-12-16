using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AsobiGO;

using TextRun = Avalonia.Controls.Documents.Run;

/* Da formato a lo que escribe la IA: el japonés en color, su lectura atenuada y un bloque por cada punto. */
static class Rich
{
    static readonly FontFamily Font = new("Yu Gothic UI, Meiryo, MS Gothic");
    const string Kana = "ぁ-ゖァ-ヶー々一-鿿";
    static readonly Regex Japanese = new($@"(?!ー)[{Kana}〜～＋][{Kana}〜～＋、。！？…・]*");
    static readonly Regex Reading = new(@"\G\s*[(（]([^)）]+)[)）]");
    // «言い返す (iikaesu): significa…», con o sin viñeta, comillas y dos puntos.
    static readonly Regex Point = new($@"^\s*(?:[-•*]|\d+[.)])?\s*[""“'‘«「『]?(?<ja>[{Kana}〜～＋][{Kana}〜～＋、。！？…・ 　]*)[""”'’»」』]?\s*(?:[(（](?<read>[^)）]+)[)）])?[""”'’»」』]?\s*[:：]?\s*(?<rest>.+)$");

    // La IA da la lectura en romaji o en kana; cualquier otro paréntesis es parte de la explicación.
    static bool IsReading(string s) => Regex.Split(s, @"[\s\-'’.,!?、。！？…]+").Where(w => w != "").All(w => Regex.IsMatch(w, "^[ぁ-ゖァ-ヶー]+$") || Romaji.ToKana(w) != null);

    public static void Fill(TextBlock t, string text)
    {
        t.Text = null;
        t.Inlines = [];
        void Add(string s, IBrush? color = null, double size = 0)
        {
            if (s == "") return;
            var run = new TextRun(s);
            if (color != null) run.Foreground = color;
            if (size > 0) run.FontSize = size;
            t.Inlines!.Add(run);
        }
        int at = 0;
        foreach (Match m in Japanese.Matches(text))
        {
            if (m.Index < at) continue;
            Add(text[at..m.Index]);
            Add(m.Value, Look.Accent);
            at = m.Index + m.Length;
            if (Reading.Match(text, at) is not { Success: true } r || !IsReading(r.Groups[1].Value)) continue;
            Add(r.Value, Look.Muted, t.FontSize - 2);
            at += r.Length;
        }
        Add(text[at..]);
    }

    static TextBlock Block(string text, double size)
    {
        var t = new SelectableTextBlock { FontFamily = Font, FontSize = size, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        Fill(t, text);
        return t;
    }

    public static IEnumerable<Control> Points(string text)
    {
        foreach (var line in text.Replace("**", "").Split('\n').Select(l => l.Trim()).Where(l => l != ""))
        {
            var m = Point.Match(line);
            if (!m.Success) { yield return Block(line, 14); continue; }
            string ja = m.Groups["ja"].Value.Trim(), read = m.Groups["read"].Value, rest = m.Groups["rest"].Value;
            if (read != "" && !IsReading(read)) rest = $"({read}) {rest}";
            // La lectura la pone el analizador, que falla menos que los modelos pequeños.
            var words = AsobiGO.Japanese.Analyze(ja);
            var kana = ja.Any(AsobiGO.Japanese.IsKanji) ? string.Concat(words.Select(w => w.Reading)) : "";
            var latin = Settings.Current.Romaji ? Romaji.Of(ja) : "";
            var head = new SelectableTextBlock { FontFamily = Font, TextWrapping = TextWrapping.Wrap, Inlines = [new TextRun(ja) { FontSize = 18, Foreground = Look.Accent, FontWeight = FontWeight.SemiBold }] };
            var small = string.Join(" · ", new[] { kana, latin }.Where(s => s != ""));
            if (small != "") head.Inlines!.Add(new TextRun("   " + small) { FontSize = 12, Foreground = Look.Muted });
            yield return new Border
            {
                BorderBrush = Look.Accent, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 1, 0, 3), Margin = new Thickness(0, 4, 0, 4),
                Child = new StackPanel { Spacing = 2, Children = { head, Block(char.ToUpper(rest[0]) + rest[1..], 14) } },
            };
        }
    }
}
