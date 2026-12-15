using Microsoft.Data.Sqlite;

namespace AsobiGO;

record SeenWord(string Lemma, string Reading, string Kind, string Meaning, int Count, string Example, string Last);
record SeenPhrase(string Text, string Translation, string Last);

/* Diccionario del juego (palabras vistas) y caché de traducciones por frase. */
sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    readonly string game;

    public Store(string dir, string game)
    {
        this.game = game;
        db = new SqliteConnection($"Data Source={Path.Combine(dir, "asobigo.db")}");
        db.Open();
        Exec("CREATE TABLE IF NOT EXISTS word(game TEXT, lemma TEXT, reading TEXT, kind TEXT, meaning TEXT, count INTEGER, " +
             "example TEXT, first TEXT, last TEXT, PRIMARY KEY(game, lemma, reading));" +
             "CREATE TABLE IF NOT EXISTS phrase(game TEXT, text TEXT, translation TEXT, explanation TEXT, count INTEGER, last TEXT, PRIMARY KEY(game, text));" +
             "CREATE TABLE IF NOT EXISTS phrase_en(game TEXT, text TEXT, translation TEXT, explanation TEXT, PRIMARY KEY(game, text));" +
             "CREATE TABLE IF NOT EXISTS ai(key TEXT PRIMARY KEY, json TEXT);");
    }

    void Exec(string sql, params (string, object)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }

    static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm");

    /* Devuelve true si la palabra es nueva en este juego. */
    public bool SeeWord(string lemma, string reading, string kind, string meaning, string example)
    {
        using var q = db.CreateCommand();
        q.CommandText = "SELECT 1 FROM word WHERE game=$g AND lemma=$l";
        q.Parameters.AddWithValue("$g", game);
        q.Parameters.AddWithValue("$l", lemma);
        bool isNew = q.ExecuteScalar() == null;
        if (isNew)
            Exec("INSERT INTO word VALUES($g,$l,$r,$k,$m,1,$e,$t,$t)",
                 ("$g", game), ("$l", lemma), ("$r", reading), ("$k", kind), ("$m", meaning), ("$e", example), ("$t", Now));
        else
            Exec("UPDATE word SET count=count+1, last=$t WHERE rowid=(SELECT min(rowid) FROM word WHERE game=$g AND lemma=$l)",
                 ("$g", game), ("$l", lemma), ("$t", Now));
        return isNew;
    }

    public void SeePhrase(string text) =>
        Exec("INSERT INTO phrase VALUES($g,$x,'','',1,$t) ON CONFLICT DO UPDATE SET count=count+1, last=$t",
             ("$g", game), ("$x", text), ("$t", Now));

    public (string Translation, string Explanation)? Cached(string text)
    {
        using var q = db.CreateCommand();
        q.CommandText = $"SELECT translation, explanation FROM {(En ? "phrase_en" : "phrase")} WHERE game=$g AND text=$x AND translation<>''";
        q.Parameters.AddWithValue("$g", game);
        q.Parameters.AddWithValue("$x", text);
        using var r = q.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1)) : null;
    }

    public void Cache(string text, string translation, string explanation)
    {
        if (En) Exec("INSERT OR REPLACE INTO phrase_en VALUES($g,$x,$tr,$ex)", ("$g", game), ("$x", text), ("$tr", translation), ("$ex", explanation));
        else Exec("INSERT INTO phrase VALUES($g,$x,$tr,$ex,1,$t) ON CONFLICT DO UPDATE SET translation=$tr, explanation=$ex",
             ("$g", game), ("$x", text), ("$tr", translation), ("$ex", explanation), ("$t", Now));
    }

    // Una fila por palabra: las versiones anteriores guardaban aparte cada forma conjugada.
    public List<SeenWord> Words()
    {
        using var q = db.CreateCommand();
        q.CommandText = "SELECT lemma, reading, kind, meaning, sum(count), example, max(last) FROM word WHERE game=$g GROUP BY lemma";
        q.Parameters.AddWithValue("$g", game);
        using var r = q.ExecuteReader();
        var list = new List<SeenWord>();
        while (r.Read())
            list.Add(new SeenWord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetString(6)));
        return list;
    }

    public List<SeenPhrase> Phrases()
    {
        using var q = db.CreateCommand();
        q.CommandText = $"SELECT text, {(En ? "coalesce((SELECT e.translation FROM phrase_en e WHERE e.game=p.game AND e.text=p.text), '')" : "translation")}, last FROM phrase p WHERE game=$g ORDER BY last DESC, rowid DESC LIMIT 300";
        q.Parameters.AddWithValue("$g", game);
        using var r = q.ExecuteReader();
        var list = new List<SeenPhrase>();
        while (r.Read()) list.Add(new SeenPhrase(r.GetString(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    public string? AiCached(string key)
    {
        using var q = db.CreateCommand();
        q.CommandText = "SELECT json FROM ai WHERE key=$k";
        q.Parameters.AddWithValue("$k", key);
        return q.ExecuteScalar() as string;
    }

    public void AiCache(string key, string json) =>
        Exec("INSERT OR REPLACE INTO ai VALUES($k,$j)", ("$k", key), ("$j", json));

    public void Dispose() => db.Dispose();

    public int WordCount()
    {
        using var q = db.CreateCommand();
        q.CommandText = "SELECT count(DISTINCT lemma) FROM word WHERE game=$g";
        q.Parameters.AddWithValue("$g", game);
        return Convert.ToInt32(q.ExecuteScalar());
    }
}
