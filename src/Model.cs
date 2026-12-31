using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Swipe
{
    public enum Kind { Big, Copies, Downloads, Temp, Builds, Cache }

    // То, что уйдёт в корзину одним куском: файл или папка целиком.
    public sealed class Item
    {
        public string Path;
        public bool IsDir;
        public long Size;     // логический размер, по нему Windows считает корзину
        public long Gain;     // сколько вернётся на диск
        public long Mtime;    // для папки: самое свежее изменение внутри
        public long Ctime;
        public string Id;
        public long Files;    // для папки
        public string Print;  // отпечаток содержимого папки: имена, размеры, даты
        public int MaxPath;
    }

    public sealed class Part
    {
        public string Name;
        public long Size;
        public long Files;
        public string Path;
    }

    public sealed class Card
    {
        public Kind Kind;
        public string Title;
        public string Where;
        public string Why;
        public string Warn;
        public long When;
        public List<Item> Items = new List<Item>();
        public List<Part> Inside = new List<Part>();
        public Item Keep;       // для копий: файл, который остаётся
        public string Hash;     // для копий: общее содержимое
        public string Repo;     // для сборок: git-проекты, которые обязаны быть чистыми (через |)
        public string Proof;    // для сборок: файл, по которому всё восстанавливается

        [ScriptIgnore] public long Gain { get { long s = 0; foreach (var i in Items) s += i.Gain; return s; } }
        [ScriptIgnore] public long Size { get { long s = 0; foreach (var i in Items) s += i.Size; return s; } }
        [ScriptIgnore] public string Key { get { return Hash != null ? "h:" + Hash : Items.Count == 1 ? Items[0].Path.ToLowerInvariant() : "g:" + Title; } }
        [ScriptIgnore] public bool Group { get { return Hash != null || Items.Count > 1 || (Items.Count == 1 && Items[0].IsDir); } }
    }

    public sealed class DupSet
    {
        public string Hash;
        public List<Item> Members = new List<Item>();
    }

    // Память приложения: что оставить и что отложено на удаление. Лежит рядом с программой или в профиле.
    public sealed class Store
    {
        readonly string dir, keptFile, listFile;
        readonly HashSet<string> kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Store(string dataDir)
        {
            dir = dataDir; keptFile = Path.Combine(dir, "kept.txt"); listFile = Path.Combine(dir, "list.json");
            Directory.CreateDirectory(dir);
            if (File.Exists(keptFile)) foreach (var l in File.ReadAllLines(keptFile, Encoding.UTF8)) if (l.Length > 0) kept.Add(l);
        }

        public int KeptCount { get { lock (kept) return kept.Count; } }
        public bool IsKept(string key) { lock (kept) return kept.Contains(key); }

        public static IEnumerable<string> KeysOf(Card c)
        {
            if (c.Hash != null) { yield return "h:" + c.Hash; if (c.Keep != null) yield return c.Keep.Path; }
            foreach (var i in c.Items) yield return i.Path;
        }

        public List<string> Keep(IEnumerable<string> keys)
        {
            var added = new List<string>();
            lock (kept)
            {
                foreach (var k in keys) if (kept.Add(k)) added.Add(k);
                if (added.Count > 0) File.AppendAllLines(keptFile, added, new UTF8Encoding(false));
            }
            return added;
        }

        public void Forget(IEnumerable<string> keys)
        {
            lock (kept) { foreach (var k in keys) kept.Remove(k); WriteSafe(keptFile, string.Join("\r\n", kept) + (kept.Count > 0 ? "\r\n" : "")); }
        }

        public void ForgetAll() { lock (kept) { kept.Clear(); WriteSafe(keptFile, ""); } }

        static JavaScriptSerializer Js() { var j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; j.RecursionLimit = 50; return j; }

        public void SaveList(List<Card> list) { WriteSafe(listFile, Js().Serialize(list)); }

        public List<Card> LoadList()
        {
            try
            {
                if (!File.Exists(listFile)) return new List<Card>();
                return Js().Deserialize<List<Card>>(File.ReadAllText(listFile, Encoding.UTF8)) ?? new List<Card>();
            }
            catch (Exception) { return new List<Card>(); }
        }

        static void WriteSafe(string file, string text)
        {
            string tmp = file + ".new";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
    }

    public static class Say
    {
        static readonly string[] Months = { "января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря" };
        static readonly System.Globalization.CultureInfo Ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");

        public static string Size(long b)
        {
            double v = b;
            if (b >= 1L << 30) { v /= 1L << 30; return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", Ru) + " ГБ"; }
            if (b >= 1L << 20) { v /= 1L << 20; return v.ToString(v >= 10 ? "0" : "0.0", Ru) + " МБ"; }
            if (b >= 1024) return (v / 1024).ToString("0", Ru) + " КБ";
            return b + " Б";
        }

        public static string Count(long n, string one, string few, string many)
        {
            long a = n % 100, b = n % 10;
            string w = a >= 11 && a <= 14 ? many : b == 1 ? one : b >= 2 && b <= 4 ? few : many;
            return n.ToString("#,0", Ru).Replace('\u00a0', ' ') + " " + w;
        }
        public static string FilesN(long n) { return Count(n, "файл", "файла", "файлов"); }

        public static string Date(long ft)
        {
            if (ft <= 0) return "дата неизвестна";
            var d = DateTime.FromFileTime(ft);
            return d.Day + " " + Months[d.Month - 1] + " " + d.Year;
        }

        public static string Ago(long ft)
        {
            if (ft <= 0) return "";
            double days = (DateTime.Now - DateTime.FromFileTime(ft)).TotalDays;
            if (days < 1) return "меньше суток";
            if (days < 60) return Count((long)days, "день", "дня", "дней");
            if (days < 730) return Count((long)(days / 30.4), "месяц", "месяца", "месяцев");
            return Count((long)(days / 365), "год", "года", "лет");
        }
    }
}
