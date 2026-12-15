global using static AsobiGO.Lang;
using System.Text.Json;

namespace AsobiGO;

/* Idioma de la app y de los significados. Los textos están en español en el código y sirven de clave;
 * data/<idioma>.json da su traducción. Si falta una, se ve en español. */
static class Lang
{
    static Dictionary<string, string> texts = Read();

    public static bool En => Settings.Current.Idioma == "en";

    static Dictionary<string, string> Read() =>
        En ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Paths.Asset("data", "en.json")))! : [];

    public static void Reload() => texts = Read();

    public static string T(string text, params object[] args)
    {
        var s = texts.GetValueOrDefault(text, text);
        return args.Length == 0 ? s : string.Format(s, args);
    }
}
