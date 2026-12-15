namespace AsobiGO;

/* Hay juegos que copian cada letra a la memoria de vídeo una sola vez y la reutilizan: no basta con ver qué
 * leen de la ROM. Si las letras son sprites de 16×16, la frase se lee de los sprites que hay en pantalla. */
sealed class SpriteText
{
    readonly Dictionary<string, string> letters = [];
    readonly byte[] oam = new byte[1024], tiles = new byte[128], control = new byte[2];
    int seen;

    public bool Used { get; private set; }

    public static SpriteText? For(byte[] rom, LearnedFont f)
    {
        if (f.Format is not { Layout: GlyphLayout.Tiles, Bpp: 4, Width: 16, Height: 16 } || f.Stride != 128) return null;
        var s = new SpriteText();
        foreach (var (i, c) in f.Table)
        {
            long at = f.Base - 0x08000000L + i * 128L;
            if (c != "　" && at >= 0 && at + 128 <= rom.Length) s.letters.TryAdd(Convert.ToBase64String(rom, (int)at, 128), c);
        }
        return s;
    }

    public string Read()
    {
        Native.asobi_peek(0x04000000, control, 2);
        if ((control[0] & 0x40) == 0 || (control[1] & 0x10) == 0) return "";
        Native.asobi_peek(0x07000000, oam, oam.Length);
        var found = new List<(int X, int Y, string C)>();
        for (int o = 0; o < oam.Length; o += 8)
        {
            int a0 = oam[o] | oam[o + 1] << 8, a1 = oam[o + 2] | oam[o + 3] << 8, a2 = oam[o + 4] | oam[o + 5] << 8;
            int y = a0 & 255, x = a1 & 511;
            if ((a0 & 0xE300) != 0 || a1 >> 14 != 1 || y >= 160 || x >= 240) continue;
            Native.asobi_peek(0x06010000 + (uint)(a2 & 1023) * 32, tiles, tiles.Length);
            if (letters.TryGetValue(Convert.ToBase64String(tiles), out var c)) found.Add((x, y, c));
        }
        if (found.Count >= 5 && ++seen > 5) Used = true;
        var text = "";
        foreach (var row in found.GroupBy(l => l.Y).OrderBy(r => r.Key))
        {
            int last = -1;
            foreach (var (x, _, c) in row.OrderBy(l => l.X)) { text += last >= 0 && x - last > 20 ? "　" + c : c; last = x; }
        }
        return text;
    }
}
