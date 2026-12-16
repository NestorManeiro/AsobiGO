using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Input;

namespace AsobiGO;

/* Los diez primeros son los botones de la GBA, en el orden de Controls.Gba; el resto, atajos de la app. */
enum Act { A, B, L, R, Start, Select, Up, Down, Left, Right, Fast, Study, Pause, Explain, SaveState, LoadState, Talk }

sealed class Binding
{
    public Key Key { get; set; }
    public PadButton Pad { get; set; }
    public PadButton Pad2 { get; set; }
}

/* Asignación de teclado y mando, en datos/controles.json. */
static class Controls
{
    static readonly GbaKey[] Gba = [GbaKey.A, GbaKey.B, GbaKey.L, GbaKey.R, GbaKey.Start, GbaKey.Select, GbaKey.Up, GbaKey.Down, GbaKey.Left, GbaKey.Right];
    static readonly string file = Path.Combine(Paths.Data, "controles.json");
    static readonly JsonSerializerOptions options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Dictionary<Act, Binding> Map { get; private set; } = Load();

    /* Lo último que se ha usado para jugar, mando o teclado: decide qué tecla se enseña en los botones. */
    public static bool UsingPad { get; private set; }
    public static event Action? DeviceChanged;

    public static void Used(bool pad)
    {
        if (UsingPad == pad) return;
        UsingPad = pad;
        DeviceChanged?.Invoke();
    }

    /* La tecla o el botón de una acción, según lo último usado; si ahí no tiene, la del otro. */
    public static string Shown(Act act)
    {
        var b = Map[act];
        var button = b.Pad != PadButton.None ? b.Pad : b.Pad2;
        return button != PadButton.None && (UsingPad || b.Key == Key.None) ? Name(button) : b.Key == Key.None ? "" : Name(b.Key);
    }

    static Dictionary<Act, Binding> Defaults() => new()
    {
        [Act.A] = new() { Key = Key.Z, Pad = PadButton.A },
        [Act.B] = new() { Key = Key.X, Pad = PadButton.B },
        [Act.L] = new() { Key = Key.A, Pad = PadButton.LB },
        [Act.R] = new() { Key = Key.S, Pad = PadButton.RB },
        [Act.Start] = new() { Key = Key.Enter, Pad = PadButton.Menu },
        [Act.Select] = new() { Key = Key.Back, Pad = PadButton.View },
        [Act.Up] = new() { Key = Key.Up, Pad = PadButton.DpadUp, Pad2 = PadButton.StickUp },
        [Act.Down] = new() { Key = Key.Down, Pad = PadButton.DpadDown, Pad2 = PadButton.StickDown },
        [Act.Left] = new() { Key = Key.Left, Pad = PadButton.DpadLeft, Pad2 = PadButton.StickLeft },
        [Act.Right] = new() { Key = Key.Right, Pad = PadButton.DpadRight, Pad2 = PadButton.StickRight },
        [Act.Fast] = new() { Key = Key.Space, Pad = PadButton.Y },
        [Act.Study] = new() { Key = Key.Tab, Pad = PadButton.LT },
        [Act.Pause] = new() { Key = Key.P, Pad = PadButton.X },
        [Act.Explain] = new() { Key = Key.F2, Pad = PadButton.RT },
        [Act.SaveState] = new() { Key = Key.F5 },
        [Act.LoadState] = new() { Key = Key.F7 },
        [Act.Talk] = new() { Key = Key.F3, Pad = PadButton.RS },
    };

    static Dictionary<Act, Binding> Load()
    {
        var map = Defaults();
        if (!File.Exists(file)) return map;
        var saved = JsonSerializer.Deserialize<Dictionary<Act, Binding>>(File.ReadAllText(file), options)!;
        foreach (var (act, b) in saved) map[act] = b;
        // Un atajo añadido en esta versión no pisa lo que ya estuviera asignado.
        foreach (var (act, b) in map.Where(m => !saved.ContainsKey(m.Key)))
        {
            if (saved.Values.Any(s => s.Key == b.Key)) b.Key = Key.None;
            if (saved.Values.Any(s => ((s.Pad | s.Pad2) & b.Pad) != 0)) b.Pad = PadButton.None;
        }
        return map;
    }

    static void Save() => File.WriteAllText(file, JsonSerializer.Serialize(Map, options));

    public static void Reset() { Map = Defaults(); Save(); }

    /* Asigna y quita la tecla o el botón de donde estuviera. Devuelve la acción que lo ha perdido. */
    public static Act? SetKey(Act act, Key key)
    {
        Act? lost = null;
        foreach (var (a, b) in Map)
            if (key != Key.None && b.Key == key) { b.Key = Key.None; if (a != act) lost = a; }
        Map[act].Key = key;
        Save();
        return lost;
    }

    public static Act? SetPad(Act act, bool second, PadButton button)
    {
        Act? lost = null;
        foreach (var (a, b) in Map)
        {
            if (button == PadButton.None || b.Pad != button && b.Pad2 != button) continue;
            if (b.Pad == button) b.Pad = PadButton.None;
            if (b.Pad2 == button) b.Pad2 = PadButton.None;
            if (a != act) lost = a;
        }
        if (second) Map[act].Pad2 = button; else Map[act].Pad = button;
        Save();
        return lost;
    }

    public static Act? Find(Key key)
    {
        foreach (var (a, b) in Map) if (key != Key.None && b.Key == key) return a;
        return null;
    }

    public static bool IsGame(Act a) => (int)a < Gba.Length;
    public static uint Bit(Act a) => (uint)Gba[(int)a];

    public static string Name(Act a) => a switch
    {
        Act.L => "L", Act.R => "R", Act.Up => T("Arriba"), Act.Down => T("Abajo"), Act.Left => T("Izquierda"), Act.Right => T("Derecha"),
        Act.Fast => T("Velocidad x2"), Act.Study => T("Mostrar u ocultar estudio"), Act.Pause => T("Pausa"), Act.Explain => T("Explicar frase"),
        Act.SaveState => T("Guardar estado"), Act.LoadState => T("Cargar estado"), Act.Talk => T("Preguntar hablando"), _ => a.ToString(),
    };

    public static string Name(Key k) => k switch
    {
        Key.None => "—", Key.Enter => T("Intro"), Key.Back => T("Retroceso"), Key.Space => T("Espacio"), Key.Tab => "Tab",
        Key.Up => "↑", Key.Down => "↓", Key.Left => "←", Key.Right => "→",
        Key.LeftShift => T("Mayús izq."), Key.RightShift => T("Mayús der."), Key.LeftCtrl => T("Ctrl izq."), Key.RightCtrl => T("Ctrl der."),
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {(int)(k - Key.NumPad0)}",
        _ => k.ToString(),
    };

    public static string Name(PadButton p) => p switch
    {
        PadButton.None => "—", PadButton.Menu => T("Menú"), PadButton.View => T("Vista"), PadButton.LS => T("Pulsar stick izq."), PadButton.RS => T("Pulsar stick der."),
        PadButton.DpadUp => T("Cruceta ↑"), PadButton.DpadDown => T("Cruceta ↓"), PadButton.DpadLeft => T("Cruceta ←"), PadButton.DpadRight => T("Cruceta →"),
        PadButton.StickUp => "Stick ↑", PadButton.StickDown => "Stick ↓", PadButton.StickLeft => "Stick ←", PadButton.StickRight => "Stick →",
        _ => p.ToString(),
    };
}