using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;

namespace AsobiGO;

static class Native
{
    const string Lib = "asobicore";
    [DllImport(Lib)] public static extern int asobi_open([MarshalAs(UnmanagedType.LPUTF8Str)] string rom, [MarshalAs(UnmanagedType.LPUTF8Str)] string sav);
    [DllImport(Lib)] public static extern void asobi_close();
    [DllImport(Lib)] public static extern void asobi_set_font(uint b, uint s, uint c, uint lo, uint hi);
    [DllImport(Lib)] public static extern void asobi_run_frame(uint keys);
    [DllImport(Lib)] public static extern IntPtr asobi_video();
    [DllImport(Lib)] public static extern uint asobi_audio_rate();
    [DllImport(Lib)] public static extern void asobi_set_speed(int value);
    [DllImport(Lib)] public static extern int asobi_audio(short[] samples, int maxPairs);
    [DllImport(Lib)] public static extern void asobi_glyph_pcs([Out] uint[] pcs, int max);
    [DllImport(Lib)] public static extern void asobi_glyph_breaks([Out] byte[] breaks, int max);
    [DllImport(Lib)] public static extern void asobi_set_source(uint stackOffset);
    [DllImport(Lib)] public static extern int asobi_glyphs(uint[] frames, ushort[] codes, int max);
    [DllImport(Lib)] public static extern void asobi_set_runs(int on);
    [DllImport(Lib)] public static extern void asobi_peek(uint address, [Out] byte[] data, int length);
    [DllImport(Lib)] public static extern void asobi_log(uint regions);
    [DllImport(Lib)] public static extern int asobi_runs([Out] Run[] runs, int max);
    [DllImport(Lib)] public static extern int asobi_save_state([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Lib)] public static extern int asobi_load_state([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int savedata);
}

record GameProfile(string Name, uint FontBase, uint Stride, uint Count, uint ReaderLo, uint ReaderHi, string Table, uint Source = 0, Dictionary<string, string>? Names = null);

[Flags]
enum GbaKey : uint { A = 1, B = 2, Select = 4, Start = 8, Right = 16, Left = 32, Up = 64, Down = 128, R = 256, L = 512 }

/* Hilo de emulación a 59,73 fps. Copia el vídeo a un búfer propio,
 * manda el audio a NAudio y pasa los glifos leídos al rastreador de frases. */
sealed class Emulator : IDisposable
{
    public const int Width = 240, Height = 160;
    public readonly uint[] Frame = new uint[Width * Height];
    public volatile uint Keys;
    public volatile bool Paused;
    public bool Fast { get; private set; }
    public event Action? FrameReady;
    public event Action<Act>? Shortcut;
    public event Action? Learned;
    public bool CanRead { get; private set; }
    public uint Pressed { get; private set; }
    public readonly PhraseTracker Phrases;
    public readonly string Rom;

    readonly Thread thread;
    volatile bool running = true;
    readonly BufferedWaveProvider audio;
    readonly WaveOutEvent output = new() { DesiredLatency = 100, NumberOfBuffers = 4 };
    readonly Queue<Action> calls = new();
    readonly string resume = "";
    Learner? learner;

    /* Lineal en el deslizador, cuadrático en la señal: se percibe más uniforme. */
    public volatile float Volume;

    public Emulator(string rom, GameProfile? profile, Dictionary<int, string> table, bool fromStart, float volume)
    {
        Rom = rom;
        resume = Paths.Save(rom, ".resume");
        var sav = Paths.Save(rom, ".sav");
        if (!File.Exists(sav) && File.Exists(Path.ChangeExtension(rom, ".sav"))) File.Copy(Path.ChangeExtension(rom, ".sav"), sav);
        Volume = volume;
        if (Native.asobi_open(rom, sav) == 0)
            throw new InvalidOperationException(T("No se pudo abrir la ROM"));
        if (profile != null) Native.asobi_set_font(profile.FontBase, profile.Stride, profile.Count, profile.ReaderLo, profile.ReaderHi);
        else Native.asobi_set_font(0, 1, 0, 0, 0);
        Native.asobi_set_source(profile?.Source ?? 0);
        CanRead = profile != null;
        Phrases = new PhraseTracker(table);
        if (profile == null && LearnedFont.Load(rom) is { } font) Use(font);
        else if (profile == null)
        {
            learner = new Learner(rom, f => { f.Save(rom); Invoke(() => { learner = null; Use(f); Learned?.Invoke(); }); });
            learner.Start();
        }
        if (!fromStart && File.Exists(resume)) LoadState(resume, 0);
        audio = new BufferedWaveProvider(new WaveFormat((int)Native.asobi_audio_rate(), 16, 2))
        {
            BufferDuration = TimeSpan.FromMilliseconds(400),
            DiscardOnBufferOverflow = true,
        };
        output.Init(audio);
        output.Play();
        thread = new Thread(Loop) { IsBackground = true, Name = "emulador" };
        thread.Start();
    }

    void Use(LearnedFont f)
    {
        Native.asobi_log(0);
        Native.asobi_set_font(f.Base, f.Stride, f.Count, f.Reader - LearnedFont.Near, f.Reader + LearnedFont.Near);
        Native.asobi_set_runs(1);
        Phrases.LettersChanged = () => f.Save(Rom);
        Phrases.Use(f, File.ReadAllBytes(Rom));
        CanRead = true;
    }

    public bool SaveState(string path)
    {
        if (Native.asobi_save_state(path + ".tmp") == 0) return false;
        File.Move(path + ".tmp", path, true);
        File.WriteAllText(path + ".txt", Phrases.Dump());
        return true;
    }

    public bool LoadState(string path, int savedata)
    {
        if (Native.asobi_load_state(path, savedata) == 0) return false;
        Phrases.Load(File.Exists(path + ".txt") ? File.ReadAllText(path + ".txt") : "");
        return true;
    }

    public static string GameCode(string rom)
    {
        using var f = File.OpenRead(rom);
        var header = new byte[0xB0];
        f.ReadExactly(header);
        return System.Text.Encoding.ASCII.GetString(header, 0xAC, 4);
    }

    public static Dictionary<string, string> Names(string game) =>
        Directory.GetFiles(Paths.Asset("games", "."), "*.json").Select(f => JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(f), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!)
            .FirstOrDefault(p => p.Name == game)?.Names ?? [];

    public static GameProfile? LoadProfile(string rom, out Dictionary<int, string> table)
    {
        table = new();
        var code = GameCode(rom);
        var path = Paths.Asset("games", code + ".json");
        if (!File.Exists(path)) return null;
        var p = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (var line in File.ReadLines(Paths.Asset("games", p.Table)))
        {
            var i = line.IndexOf('=');
            if (i > 0) table[Convert.ToInt32(line[..i], 16)] = line[(i + 1)..];
        }
        return p;
    }

    public void SetFast(bool on)
    {
        Fast = on;
        Invoke(() => Native.asobi_set_speed(on ? 2 : 1));
    }

    public void Invoke(Action a) { lock (calls) calls.Enqueue(a); }

    PadButton pad = Gamepad.Pressed();

    /* Botones de la GBA pulsados en el mando; los atajos de la app se lanzan al pulsar. */
    uint PollPad()
    {
        var now = Gamepad.Pressed();
        uint keys = 0;
        if ((now & ~pad) != 0) Controls.Used(true);
        foreach (var (act, b) in Controls.Map)
        {
            var mine = b.Pad | b.Pad2;
            if ((now & mine) == 0) continue;
            if (Controls.IsGame(act)) keys |= Controls.Bit(act);
            else if ((pad & mine) == 0) Shortcut?.Invoke(act);
        }
        pad = now;
        return keys;
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    /* El ritmo lo marca el audio: se emula un fotograma solo cuando quedan menos
     * de TargetMs en el búfer de salida, así no hay huecos ni desbordes (chasquidos). */
    const double TargetMs = 80;

    void Loop()
    {
        timeBeginPeriod(1);
        var samples = new short[4096];
        var bytes = new byte[samples.Length * 2];
        var frames = new uint[8192];
        var codes = new ushort[8192];
        var pcs = new uint[8192];
        var breaks = new byte[8192];
        while (running)
        {
            lock (calls) while (calls.Count > 0) calls.Dequeue()();
            if (Paused) { PollPad(); Thread.Sleep(15); continue; }
            if (audio.BufferedDuration.TotalMilliseconds > TargetMs) { Thread.Sleep(1); continue; }

            Native.asobi_run_frame(Pressed = Keys | PollPad());
            Marshal.Copy(Native.asobi_video(), (int[])(object)Frame, 0, Frame.Length);
            int pairs = Native.asobi_audio(samples, samples.Length / 2);
            float gain = Volume * Volume;
            for (int i = 0; i < pairs * 2; ++i) samples[i] = (short)(samples[i] * gain);
            Buffer.BlockCopy(samples, 0, bytes, 0, pairs * 4);
            audio.AddSamples(bytes, 0, pairs * 4);
            Native.asobi_glyph_pcs(pcs, pcs.Length);
            Native.asobi_glyph_breaks(breaks, breaks.Length);
            int n = Native.asobi_glyphs(frames, codes, frames.Length);
            Phrases.Feed(frames, codes, pcs, breaks, n);
            learner?.Frame();
            FrameReady?.Invoke();
        }
    }

    public void Dispose()
    {
        running = false;
        thread.Join();
        output.Dispose();
        SaveState(resume);
        Native.asobi_close();
    }
}
