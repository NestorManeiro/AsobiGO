using System.Text.Encodings.Web;
using System.Text.Json;

namespace AsobiGO;

/* config.json, junto al .exe. Proveedor: "ollama", "openai" (cualquier servidor compatible) o "anthropic". */
record AiConfig(string Proveedor, string Url, string Modelo, string Clave)
{
    public static readonly AiConfig[] Presets =
    [
        new("ollama", "http://localhost:11434", "gemma3:12b", ""),
        new("openai", "http://localhost:1234/v1", "", ""),
        new("anthropic", "", "claude-opus-5-5", ""),
    ];

    static readonly string file = Path.Combine(Paths.Root, "config.json");
    static readonly JsonSerializerOptions options = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    record Root(AiConfig Ia);

    public static AiConfig Current { get; private set; } = Presets[0];
    public static string Error { get; private set; } = "";

    public static void Load()
    {
        if (!File.Exists(file)) { Save(Presets[0]); return; }
        try
        {
            var c = JsonSerializer.Deserialize<Root>(File.ReadAllText(file), options)?.Ia ?? throw new JsonException(T("falta la sección \"ia\""));
            var preset = Presets.FirstOrDefault(p => p.Proveedor == c.Proveedor) ?? throw new JsonException(T("proveedor desconocido: {0}", c.Proveedor));
            Current = new(c.Proveedor, c.Url ?? preset.Url, c.Modelo ?? preset.Modelo, c.Clave ?? "");
            Error = "";
        }
        catch (JsonException ex) { Error = T("config.json tiene un error y se usa la configuración por defecto: {0}", ex.Message); }
    }

    public static void Save(AiConfig c)
    {
        File.WriteAllText(file, JsonSerializer.Serialize(new Root(c), options));
        Current = c;
        Error = "";
    }
}