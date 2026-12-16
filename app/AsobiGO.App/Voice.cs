using NAudio.Wave;
using Whisper.net;

namespace AsobiGO;

/* Voz a texto en el PC, con Whisper. El modelo se descarga una vez a datos\voz; el audio no se guarda ni se envía. */
static class Voice
{
    const string Name = "ggml-small-q5_1.bin";
    public const int Megabytes = 190;
    static readonly string model = Path.Combine(Paths.Data, "voz", Name);
    static WhisperFactory? factory;

    public static bool Ready => File.Exists(model);

    public static async Task Download(Action<int> percent)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        using var http = new HttpClient();
        using var response = await http.GetAsync("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + Name, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? Megabytes * 1_000_000L, done = 0;
        using (var from = await response.Content.ReadAsStreamAsync())
        using (var to = File.Create(model + ".tmp"))
        {
            var part = new byte[1 << 17];
            for (int n; (n = await from.ReadAsync(part)) > 0; percent((int)(done * 100 / total)))
            {
                await to.WriteAsync(part.AsMemory(0, n));
                done += n;
            }
        }
        File.Move(model + ".tmp", model, true);
    }

    public static async Task<string> Text(float[] samples)
    {
        factory ??= WhisperFactory.FromPath(model);
        // El ejemplo le indica que va a oír una pregunta con palabras japonesas en medio.
        await using var whisper = factory.CreateBuilder().WithLanguage(En ? "en" : "es").WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
            .WithPrompt(En ? "What does it say here? What does 食べる mean? When do you use ありがとう?" : "¿Qué pone aquí? ¿Qué significa 食べる? ¿Cuándo se usa ありがとう?").Build();
        var text = "";
        await foreach (var s in whisper.ProcessAsync(samples)) text += s.Text;
        return text.Trim();
    }
}

/* Graba del micrófono predeterminado hasta que se deja de hablar. */
sealed class Recorder : IDisposable
{
    const int Rate = 16000;
    readonly WaveInEvent input = new() { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 };
    readonly List<float> samples = [];
    readonly TaskCompletionSource<float[]?> end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    double floor = 1, quiet;
    bool spoke;

    /* Las muestras, o null si no se ha oído nada. */
    public Task<float[]?> Record()
    {
        input.DataAvailable += (_, e) => Add(e.Buffer, e.BytesRecorded);
        input.RecordingStopped += (_, e) => { if (e.Exception != null) end.TrySetException(e.Exception); };
        input.StartRecording();
        return end.Task;
    }

    public void Finish() => end.TrySetResult(spoke ? samples.ToArray() : null);

    // Voz es lo que supera tres veces el ruido de fondo. Corta tras 1,5 s de silencio, 8 s sin hablar o 30 s en total.
    void Add(byte[] data, int bytes)
    {
        if (bytes == 0 || end.Task.IsCompleted) return;
        double sum = 0;
        for (int i = 0; i + 1 < bytes; i += 2)
        {
            float v = BitConverter.ToInt16(data, i) / 32768f;
            samples.Add(v);
            sum += v * v;
        }
        double level = Math.Sqrt(sum / (bytes / 2)), seconds = samples.Count / (double)Rate;
        // El primer cuarto de segundo puede llegar a cero mientras se enciende el micrófono.
        if (seconds > 0.25) floor = Math.Min(floor, level);
        if (level > Math.Max(0.008, Math.Min(floor * 3, 0.05))) { spoke |= seconds > 0.25; quiet = 0; }
        else quiet += bytes / 2 / (double)Rate;
        if (spoke && quiet > 1.5 || !spoke && seconds > 8 || seconds > 30) Finish();
    }

    public void Dispose() => input.Dispose();
}
