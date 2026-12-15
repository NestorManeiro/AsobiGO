namespace AsobiGO;

/* Lo del usuario va junto al .exe; lo que trae la app va dentro de él y .NET lo
 * extrae a una carpeta temporal (AppContext.BaseDirectory). */
static class Paths
{
    public static readonly string Root = Path.GetDirectoryName(Environment.ProcessPath)!;
    public static readonly string Roms = Directory.CreateDirectory(Path.Combine(Root, "roms")).FullName;
    public static readonly string Saves = Directory.CreateDirectory(Path.Combine(Root, "saves")).FullName;
    public static readonly string Data = Directory.CreateDirectory(Path.Combine(Root, "datos")).FullName;

    public static string Save(string rom, string extension) => Path.Combine(Saves, Path.GetFileNameWithoutExtension(rom) + extension);
    public static string Asset(params string[] parts) => Path.Combine([AppContext.BaseDirectory, .. parts]);

    /* Las rutas dentro de la carpeta de la app se guardan relativas, para poder moverla. */
    public static string Relative(string path) => path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path[(Root.Length + 1)..] : path;
    public static string Absolute(string path) => Path.Combine(Root, path);
}