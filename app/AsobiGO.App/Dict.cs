using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using Microsoft.Data.Sqlite;

namespace AsobiGO;

record DictEntry(string Kanji, string Readings, string Es, string En);
record KanjiInfo(string Char, string On, string Kun, string Es, string En, int Strokes, int Jlpt);

/* JMdict y KANJIDIC2 (EDRDG, CC BY-SA 4.0) y niveles JLPT de J. Waller (CC BY, vía elzup/jlpt-word-list
 * y davidluzgouveia/kanji-data) convertidos una vez a SQLite. */
sealed class Dict
{
    readonly string path;
    SqliteConnection? db;

    public Dict(string dir) => path = Path.Combine(dir, "dict.v3.db");

    public bool Ready => db != null;

    public void Open(Action<string> progress)
    {
        if (!File.Exists(path))
        {
            var tmp = path + ".tmp";
            File.Delete(tmp);
            using (var c = new SqliteConnection($"Data Source={tmp};Pooling=False"))
            {
                c.Open();
                Exec(c, "PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF;" +
                        "CREATE TABLE entry(id INTEGER PRIMARY KEY, kanji TEXT, readings TEXT, es TEXT, en TEXT);" +
                        "CREATE TABLE lookup(key TEXT, id INTEGER, prio INTEGER);" +
                        "CREATE TABLE kanji(ch TEXT PRIMARY KEY, onr TEXT, kun TEXT, es TEXT, en TEXT, strokes INTEGER, jlpt INTEGER);" +
                        "CREATE TABLE jlpt(word TEXT, reading TEXT, level INTEGER);");
                progress(T("Preparando diccionario (JMdict)…"));
                LoadJmdict(c);
                progress(T("Preparando kanji (KANJIDIC2)…"));
                LoadKanjidic(c);
                progress(T("Preparando niveles JLPT…"));
                LoadJlpt(c);
                Exec(c, "CREATE INDEX lookup_key ON lookup(key); CREATE INDEX jlpt_word ON jlpt(word); CREATE INDEX jlpt_reading ON jlpt(reading);");
            }
            File.Move(tmp, path);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "dict.v2.db"));
        }
        db = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        db.Open();
    }

    static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    static XmlReader Xml(string file) => XmlReader.Create(
        new GZipStream(File.OpenRead(Paths.Asset("data", file)), CompressionMode.Decompress),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, MaxCharactersFromEntities = 0, IgnoreWhitespace = true });

    static void LoadJmdict(SqliteConnection c)
    {
        using var tx = c.BeginTransaction();
        using var addEntry = c.CreateCommand();
        addEntry.CommandText = "INSERT INTO entry VALUES($id,$k,$r,$es,$en)";
        foreach (var p in new[] { "$id", "$k", "$r", "$es", "$en" }) addEntry.Parameters.Add(new SqliteParameter(p, ""));
        using var addKey = c.CreateCommand();
        addKey.CommandText = "INSERT INTO lookup VALUES($key,$id,$prio)";
        foreach (var p in new[] { "$key", "$id", "$prio" }) addKey.Parameters.Add(new SqliteParameter(p, ""));

        using var x = Xml("JMdict.gz");
        int id = 0;
        List<string> kanji = [], readings = [], es = [], en = [], senseEs = [], senseEn = [];
        bool common = false, kana = false;
        x.Read();
        while (!x.EOF)
        {
            if (x.NodeType == XmlNodeType.EndElement && x.Name == "sense")
            {
                if (senseEs.Count > 0) es.Add(string.Join(", ", senseEs));
                if (senseEn.Count > 0) en.Add(string.Join(", ", senseEn));
                senseEs.Clear(); senseEn.Clear();
            }
            else if (x.NodeType == XmlNodeType.EndElement && x.Name == "entry")
            {
                ++id;
                addEntry.Parameters["$id"].Value = id;
                addEntry.Parameters["$k"].Value = string.Join("、", kanji);
                addEntry.Parameters["$r"].Value = string.Join("、", readings);
                addEntry.Parameters["$es"].Value = string.Join("; ", es.Take(6));
                addEntry.Parameters["$en"].Value = string.Join("; ", en.Take(6));
                addEntry.ExecuteNonQuery();
                /* Escrita en kana, la palabra suele ser la que no tiene kanji o la que JMdict marca como «usually kana». */
                bool usuallyKana = kana || kanji.Count == 0;
                foreach (var key in kanji.Concat(readings).Distinct())
                {
                    addKey.Parameters["$key"].Value = key;
                    addKey.Parameters["$id"].Value = id;
                    addKey.Parameters["$prio"].Value = (common ? 1 : 0) + (usuallyKana && readings.Contains(key) ? 2 : 0);
                    addKey.ExecuteNonQuery();
                }
                kanji.Clear(); readings.Clear(); es.Clear(); en.Clear();
                common = kana = false;
            }
            else if (x.NodeType == XmlNodeType.Element)
            {
                switch (x.Name)
                {
                    case "keb": kanji.Add(x.ReadElementContentAsString()); continue;
                    case "reb": readings.Add(x.ReadElementContentAsString()); continue;
                    case "ke_pri" or "re_pri": common = true; break;
                    case "misc": kana |= x.ReadElementContentAsString().Contains("kana alone") && en.Count == 0; continue;
                    case "gloss":
                        var lang = x.GetAttribute("xml:lang") ?? "eng";
                        var text = x.ReadElementContentAsString();
                        if (lang == "spa") senseEs.Add(text);
                        else if (lang == "eng") senseEn.Add(text);
                        continue;
                }
            }
            x.Read();
        }
        tx.Commit();
    }

    static void LoadKanjidic(SqliteConnection c)
    {
        using var tx = c.BeginTransaction();
        using var add = c.CreateCommand();
        add.CommandText = "INSERT OR REPLACE INTO kanji VALUES($c,$on,$kun,$es,$en,$s,$j)";
        foreach (var p in new[] { "$c", "$on", "$kun", "$es", "$en", "$s", "$j" }) add.Parameters.Add(new SqliteParameter(p, ""));
        using var x = Xml("kanjidic2.xml.gz");
        string ch = "";
        int strokes = 0, jlpt = 0;
        List<string> on = [], kun = [], es = [], en = [];
        x.Read();
        while (!x.EOF)
        {
            if (x.NodeType == XmlNodeType.EndElement && x.Name == "character")
            {
                add.Parameters["$c"].Value = ch;
                add.Parameters["$on"].Value = string.Join("、", on);
                add.Parameters["$kun"].Value = string.Join("、", kun);
                add.Parameters["$es"].Value = string.Join(", ", es);
                add.Parameters["$en"].Value = string.Join(", ", en);
                add.Parameters["$s"].Value = strokes;
                add.Parameters["$j"].Value = jlpt;
                add.ExecuteNonQuery();
                on.Clear(); kun.Clear(); es.Clear(); en.Clear();
                strokes = jlpt = 0;
            }
            else if (x.NodeType == XmlNodeType.Element)
            {
                switch (x.Name)
                {
                    case "literal": ch = x.ReadElementContentAsString(); continue;
                    case "stroke_count" when strokes == 0: strokes = x.ReadElementContentAsInt(); continue;
                    case "jlpt": jlpt = x.ReadElementContentAsInt(); continue;
                    case "reading":
                        var t = x.GetAttribute("r_type");
                        var r = x.ReadElementContentAsString();
                        if (t == "ja_on") on.Add(r);
                        else if (t == "ja_kun") kun.Add(r);
                        continue;
                    case "meaning":
                        var lang = x.GetAttribute("m_lang");
                        var m = x.ReadElementContentAsString();
                        if (lang == null) en.Add(m);
                        else if (lang == "es") es.Add(m);
                        continue;
                }
            }
            x.Read();
        }
        tx.Commit();
    }

    static void LoadJlpt(SqliteConnection c)
    {
        using var tx = c.BeginTransaction();
        using var add = c.CreateCommand();
        add.CommandText = "INSERT INTO jlpt VALUES($w,$r,$n)";
        foreach (var p in new[] { "$w", "$r", "$n" }) add.Parameters.Add(new SqliteParameter(p, ""));
        for (int n = 5; n >= 1; --n)
            foreach (var line in File.ReadLines(Paths.Asset("data", $"jlpt_n{n}.csv")).Skip(1))
            {
                var cols = line.Split(',');
                add.Parameters["$w"].Value = cols[0];
                add.Parameters["$r"].Value = cols[1];
                add.Parameters["$n"].Value = n;
                add.ExecuteNonQuery();
            }
        using var reset = c.CreateCommand();
        reset.CommandText = "UPDATE kanji SET jlpt=0";
        reset.ExecuteNonQuery();
        using var upd = c.CreateCommand();
        upd.CommandText = "UPDATE kanji SET jlpt=$n WHERE ch=$c";
        upd.Parameters.Add(new SqliteParameter("$n", 0));
        upd.Parameters.Add(new SqliteParameter("$c", ""));
        foreach (var line in File.ReadLines(Paths.Asset("data", "jlpt_kanji.csv")).Skip(1))
        {
            var cols = line.Split(',');
            upd.Parameters["$c"].Value = cols[0];
            upd.Parameters["$n"].Value = int.Parse(cols[1]);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    static readonly Dictionary<string, JsonElement[]> basics =
        JsonSerializer.Deserialize<Dictionary<string, JsonElement[]>>(File.ReadAllText(Paths.Asset("data", "basics.json")))!;

    /* Palabras muy comunes en kana, donde el diccionario elegiría otra que suena igual. */
    public static string Basic(string word) => basics.TryGetValue(word, out var b) ? T(b[1].GetString()!) : "";

    /* Nivel JLPT (5 = N5 … 1 = N1, 0 = sin nivel). Si sale en varias listas, el más fácil.
     * Una palabra en kana solo toma el nivel de la entrada elegida, no el de otra que suene igual. */
    public int Level(string word, DictEntry? e)
    {
        if (basics.TryGetValue(word, out var b)) return b[0].GetInt32();
        if (db == null) return 0;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT max(level) FROM jlpt WHERE word=$w OR reading=$r AND instr('、' || $k || '、', '、' || word || '、') > 0";
        cmd.Parameters.AddWithValue("$w", word);
        cmd.Parameters.AddWithValue("$r", Japanese.ToHiragana(word));
        cmd.Parameters.AddWithValue("$k", e == null ? "" : e.Kanji + "、" + e.Readings);
        return cmd.ExecuteScalar() is long n ? (int)n : 0;
    }

    /* Como está escrita, en hiragana o con las vocales pequeñas alargadas (うわぁ → うわあ). */
    public DictEntry? Find(string word, string reading)
    {
        var hira = Japanese.ToHiragana(word);
        return Lookup(word, reading) ?? Lookup(hira, reading) ?? Lookup(hira.Replace('ぁ', 'あ').Replace('ぃ', 'い').Replace('ぅ', 'う').Replace('ぇ', 'え').Replace('ぉ', 'お'), reading);
    }

    /* Entrada para la forma de diccionario; prefiere la que coincide en lectura, es de uso común y tiene el nivel más fácil. */
    public DictEntry? Lookup(string word, string reading) => Candidates(word, reading, 1).FirstOrDefault();

    /* Las palabras que se escriben igual: あやまる es 謝る (disculparse) y 誤る (equivocarse). */
    public List<DictEntry> Candidates(string word, string reading, int max, int prio = 0)
    {
        if (db == null) return [];
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT e.kanji, e.readings, e.es, e.en FROM lookup l JOIN entry e ON e.id = l.id " +
                          "WHERE l.key = $w AND l.prio >= $p ORDER BY (instr('、' || e.readings || '、', '、' || $r || '、') > 0) DESC, l.prio DESC, " +
                          "(SELECT max(j.level) FROM jlpt j WHERE j.reading = $r AND instr('、' || e.kanji || '、', '、' || j.word || '、') > 0) DESC, e.id LIMIT $n";
        cmd.Parameters.AddWithValue("$n", max);
        cmd.Parameters.AddWithValue("$p", prio);
        cmd.Parameters.AddWithValue("$w", word);
        cmd.Parameters.AddWithValue("$r", reading);
        using var r = cmd.ExecuteReader();
        var list = new List<DictEntry>();
        while (r.Read()) list.Add(new DictEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    public KanjiInfo? Kanji(char c)
    {
        if (db == null) return null;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT ch, onr, kun, es, en, strokes, jlpt FROM kanji WHERE ch = $c";
        cmd.Parameters.AddWithValue("$c", c.ToString());
        using var r = cmd.ExecuteReader();
        return r.Read() ? new KanjiInfo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6)) : null;
    }
}
