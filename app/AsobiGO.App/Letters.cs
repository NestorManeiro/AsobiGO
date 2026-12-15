using System.Text.Json;

namespace AsobiGO;

sealed record Doubt(string Chars, float[] Scores);

/* Letras de un juego aprendidas por la app, en datos/letras/<código>.json. El código de una letra es
 * (dirección − Base) / Stride; si una sale mal, se puede corregir a mano en Table. */
sealed record LearnedFont(uint Base, uint Stride, uint Count, uint Reader, int Repeat, GlyphFormat Format, Dictionary<int, string> Table)
{
    /* Otras instrucciones que también pintan letras: por ejemplo, solo las estrechas. */
    public List<uint> Others { get; init; } = [];

    /* Kanji que se parecen a otros: se deciden por las frases en las que salen (Proofreader). */
    public Dictionary<int, Doubt> Doubts { get; init; } = [];

    /* Las letras estrechas las puede pintar otra rutina, al lado de la principal. */
    public const uint Near = 0x200;
    static readonly JsonSerializerOptions options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string File(string rom) => Path.Combine(Directory.CreateDirectory(Path.Combine(Paths.Data, "letras")).FullName, Emulator.GameCode(rom) + ".json");
    public static LearnedFont? Load(string rom) => System.IO.File.Exists(File(rom)) ? JsonSerializer.Deserialize<LearnedFont>(System.IO.File.ReadAllText(File(rom))) : null;
    public void Save(string rom) { lock (options) System.IO.File.WriteAllText(File(rom), JsonSerializer.Serialize(this, options)); }

    const float Enough = 55; // lo que no es una fuente se queda por debajo de 30

    public static LearnedFont? Learn(byte[] rom, Run[] runs)
    {
        if (FontFinder.Find(rom, runs).FirstOrDefault() is not { } g || g.Score < Enough) return null;
        var (read, doubts) = FontReader.Read(rom, g);
        uint start = read.Keys.Min(i => FontFinder.Address(g.Base, g.Stride, g.Format, i)), end = read.Keys.Max(i => FontFinder.Address(g.Base, g.Stride, g.Format, i));
        int Code(int i) => (int)((FontFinder.Address(g.Base, g.Stride, g.Format, i) - start) / g.Stride);
        var table = read.OrderBy(x => x.Key).ToDictionary(x => Code(x.Key), x => x.Value.ToString());
        return new(start, g.Stride, (end - start) / g.Stride + 1, g.Pc, Repeats(runs, g), g.Format, table) { Doubts = doubts.ToDictionary(x => Code(x.Key), x => x.Value) };
    }

    /* Hay juegos que leen cada letra varias veces seguidas (una por azulejo que pintan). */
    static int Repeats(Run[] runs, FontGuess g)
    {
        var used = g.Used.ToHashSet();
        var groups = new List<int>();
        Run last = default;
        foreach (var r in runs)
        {
            if (r.Pc != g.Pc || !used.Contains(r.Start)) continue;
            if (groups.Count > 0 && r.Start == last.Start && r.Frame == last.Frame) ++groups[^1]; else groups.Add(1);
            last = r;
        }
        for (int n = 8; n > 1; --n) if (groups.Count(x => x % n == 0) > .9 * groups.Count) return n;
        return 1;
    }
}

/* Mientras se juega a algo desconocido, guarda lo que el juego lee de la ROM y de vez en cuando busca ahí sus letras. */
sealed class Learner(string path, Action<LearnedFont> found)
{
    const int Keep = 1_500_000;
    readonly List<Run> runs = [];
    readonly Run[] buffer = new Run[1 << 18];
    readonly byte[] rom = File.ReadAllBytes(path);
    int frames, next = 900;
    volatile bool busy, done;

    public bool Busy => busy;
    public void Start() => Native.asobi_log(0x3F00);

    // Se llama en cada fotograma, desde el hilo del emulador.
    public void Frame()
    {
        if (done) return;
        int n = Native.asobi_runs(buffer, buffer.Length);
        runs.AddRange(buffer.AsSpan(0, n));
        if (runs.Count > Keep) runs.RemoveRange(0, Keep / 3);
        if (++frames < next || busy) return;
        next = frames + Math.Min(3600, 600 + frames / 4);
        busy = true;
        var copy = runs.ToArray();
        new Thread(() =>
        {
            var font = LearnedFont.Learn(rom, copy);
            if (font != null) { done = true; GlyphBook.Release(); found(font); }
            busy = false;
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "letras" }.Start();
    }
}
