using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Swipe
{
    public enum State { Binned, Changed, Missing, NoFit, Busy, Blocked, Skipped }

    public sealed class Outcome
    {
        public Card Card; public Item Item; public State State; public string Why; public string BinPath;
    }

    // Единственное место, которое двигает файлы. Умеет только отправлять в корзину Windows.
    public sealed class Bin
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BinInfo { public int Size; public long Bytes; public long Count; }
        [DllImport("shell32", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string root, ref BinInfo info);
        [DllImport("shell32", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);
        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeNameForVolumeMountPointW(string mount, System.Text.StringBuilder name, uint len);

        readonly Config c; readonly Guard g; readonly Scanner measure;
        public Bin(Config cfg, Guard guard) { c = cfg; g = guard; measure = new Scanner(cfg, guard); }

        public static string Drive(string p) { return p.Substring(0, 2) + "\\"; }

        public static bool Query(string drive, out long bytes, out long count)
        {
            var i = new BinInfo(); i.Size = Marshal.SizeOf(typeof(BinInfo));
            int hr = SHQueryRecycleBinW(drive, ref i);
            bytes = i.Bytes; count = i.Count;
            return hr == 0;
        }

        // Предел корзины с запасом 2%. 0: корзина выключена.
        public long Capacity() { long n = c.BinCapacity >= 0 ? c.BinCapacity : FromWindows(); return n - n / 50; }

        long FromWindows()
        {
            try
            {
                foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                    using (var k = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
                        if (k != null && Convert.ToInt32(k.GetValue("NoRecycleFiles", 0)) != 0) return 0;
                var sb = new System.Text.StringBuilder(100);
                if (!GetVolumeNameForVolumeMountPointW(Drive(c.Root), sb, 100)) return 0;
                string vol = sb.ToString(); int a = vol.IndexOf('{'), b = vol.IndexOf('}');
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + vol.Substring(a, b - a + 1)))
                {
                    if (k != null)
                    {
                        if (Convert.ToInt32(k.GetValue("NukeOnDelete", 0)) != 0) return 0;
                        object m = k.GetValue("MaxCapacity");
                        if (m != null) return (long)Convert.ToUInt32(m) << 20;
                    }
                }
                // Настройки ещё нет: берём осторожно 4% диска, Windows по умолчанию даёт около 5%.
                return new DriveInfo(Drive(c.Root)).TotalSize / 25;
            }
            catch (Exception ex) { Log.Write("capacity: " + ex.Message); return 0; }
        }

        public long FreeInBin()
        {
            long b, n;
            if (!Query(Drive(c.Root), out b, out n)) return 0;
            return Math.Max(0, Capacity() - b);
        }

        // ---- проверка перед самым удалением ----

        // null: можно. Иначе причина, почему объект не тронут.
        public Outcome Check(Card card, Item it, HashSet<string> alsoGoing)
        {
            Func<State, string, Outcome> no = (s, w) => new Outcome { Card = card, Item = it, State = s, Why = w };
            Zone z = g.ZoneOf(it.Path);
            bool zoneOk = card.Kind == Kind.Builds ? (z == Zone.BuildsOnly || z == Zone.Content || z == Zone.Outer || z == Zone.Temp)
                : card.Kind == Kind.Temp ? z == Zone.Temp : card.Kind == Kind.Cache ? z == Zone.Cache : (z == Zone.Content || z == Zone.Outer);
            if (!zoneOk) return no(State.Blocked, "папка под защитой");
            if (!it.IsDir && Guard.IsSecret(Path.GetFileName(it.Path))) return no(State.Blocked, "похоже на ключ или пароль");

            var f = Fs.Facts(it.Path);
            if (f == null) return no(State.Missing, "уже нет на месте");
            if (!Guard.Same(f.FinalPath, it.Path)) return no(State.Blocked, "путь ведёт по ссылке в другую папку");
            var asEnt = new Ent { Attr = f.Attr };
            if ((f.Attr & 0x400) != 0 && !g.InCloud(it.Path)) return no(State.Blocked, "это ссылка, а не файл");
            if (asEnt.CloudOnly) return no(State.Blocked, "файл лежит только в облаке");
            if (((f.Attr & 0x10) != 0) != it.IsDir || f.Id != it.Id || f.Ctime != it.Ctime) return no(State.Changed, "на этом месте уже другой файл");

            if (!it.IsDir)
            {
                if (f.Size != it.Size || f.Mtime != it.Mtime) return no(State.Changed, "изменился после показа");
                if (f.Links > 1) return no(State.Changed, "у файла появилась вторая ссылка");
            }
            else
            {
                var n = measure.Measure(it.Path, Scanner.SiftFor(card.Kind, Path.GetFileName(it.Path)));
                if (n.Print.ToString("x16") != it.Print || n.Size != it.Size || n.Files != it.Files) return no(State.Changed, "содержимое изменилось после показа");
                if (n.Blocked(Scanner.BinPathLimit)) return no(State.Blocked, "внутри есть то, что нельзя удалять");
            }

            if (card.Kind == Kind.Builds)
            {
                if (card.Proof == null || !File.Exists(card.Proof)) return no(State.Blocked, "пропал файл, по которому это восстанавливается");
                if (card.Repo != null) foreach (var r in card.Repo.Split('|')) if (!g.RepoClean(r, true)) return no(State.Blocked, "в проекте появились правки, которых нет в git");
            }

            if (card.Hash != null)
            {
                if (card.Keep == null || Guard.Same(card.Keep.Path, it.Path) || alsoGoing.Contains(card.Keep.Path)) return no(State.Blocked, "не осталось бы ни одной копии");
                var kf = Fs.Facts(card.Keep.Path);
                if (kf == null || kf.Id == f.Id) return no(State.Blocked, "вторая копия пропала, этот файл остаётся");
                if (new Ent { Attr = kf.Attr }.CloudOnly) return no(State.Blocked, "вторая копия лежит только в облаке");
                if (!SameBytes(it.Path, card.Keep.Path)) return no(State.Blocked, "копии больше не совпадают");
            }

            if (it.MaxPath >= Scanner.BinPathLimit) return no(State.NoFit, "слишком длинный путь, корзина его не примет");
            long cap = Capacity();
            if (cap == 0) return no(State.NoFit, "корзина выключена в настройках Windows");
            if (it.Size > cap) return no(State.NoFit, "больше всей корзины (" + Say.Size(cap) + ")");
            if (it.Size > FreeInBin()) return no(State.NoFit, "в корзине сейчас нет места, сначала очистите её");
            return null;
        }

        static bool SameBytes(string a, string b)
        {
            try
            {
                using (var x = Fs.OpenShared(a)) using (var y = Fs.OpenShared(b))
                {
                    if (x.Length != y.Length) return false;
                    var p = new byte[1 << 20]; var q = new byte[1 << 20];
                    while (true)
                    {
                        int n = Fill(x, p), m = Fill(y, q);
                        if (n != m) return false;
                        if (n == 0) return true;
                        for (int i = 0; i < n; i++) if (p[i] != q[i]) return false;
                    }
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        static int Fill(Stream s, byte[] b) { int g = 0, k; while (g < b.Length && (k = s.Read(b, g, b.Length - g)) > 0) g += k; return g; }

        // ---- корзина ----

        // Windows спрашивает нас перед каждым удалением. Если файл пошёл бы мимо корзины, отвечаем отказом.
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Watch : IFileOperationProgressSink
        {
            public bool Refused; public string BinPath; public int DeleteHr;
            const int Abort = unchecked((int)0x80004004);
            public int PreDeleteItem(uint f, IShellItem i) { if ((f & 0x80) == 0) { Refused = true; return Abort; } return 0; }
            public int PostDeleteItem(uint f, IShellItem i, int hr, IShellItem c)
            {
                DeleteHr = hr;
                if (c != null) try { string n; c.GetDisplayName(0x80058000, out n); BinPath = n; } catch (Exception) { }
                return 0;
            }
            public int StartOperations() { return 0; }
            public int FinishOperations(int hr) { return 0; }
            public int PreRenameItem(uint f, IShellItem i, string n) { return Abort; }
            public int PostRenameItem(uint f, IShellItem i, string n, int hr, IShellItem c) { return 0; }
            public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) { return Abort; }
            public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int hr, IShellItem c) { return 0; }
            public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) { return Abort; }
            public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int hr, IShellItem c) { return 0; }
            public int PreNewItem(uint f, IShellItem d, string n) { return 0; }
            public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int hr, IShellItem c) { return 0; }
            public int UpdateProgress(uint t, uint d) { return 0; }
            public int ResetTimer() { return 0; }
            public int PauseTimer() { return 0; }
            public int ResumeTimer() { return 0; }
        }

        string Hold { get { return c.HoldDir; } }

        // Отправляет один объект в корзину. Вызывать из STA-потока.
        // Папку страхует Watch: стирая её мимо корзины, Windows спросила бы про каждый файл и получила отказ.
        // Одиночный файл Windows может стереть молча, поэтому на время операции у него есть второе имя в папке hold.
        public bool Recycle(string path, out string binPath, out string why)
        {
            binPath = null; why = null;
            var f = Fs.Facts(path);
            if (f == null) { why = "уже нет на месте"; return false; }
            if ((f.Attr & 0x10) != 0) return ToShell(path, out binPath, out why);
            Directory.CreateDirectory(Hold);
            string spare = Path.Combine(Hold, Guid.NewGuid().ToString("N"));
            File.WriteAllText(spare + ".txt", path);
            if (!Fs.CreateHardLinkW(Fs.Long(spare), Fs.Long(path), IntPtr.Zero)) { File.Delete(spare + ".txt"); why = "нет доступа, не смог подстраховать файл"; return false; }
            bool ok = false;
            try { ok = ToShell(path, out binPath, out why); }
            finally
            {
                var there = binPath == null ? null : Fs.Facts(binPath);
                bool inBin = there != null && there.Id == f.Id;
                if (inBin || Fs.Exists(path)) { if (Fs.DropExtraLink(spare)) File.Delete(spare + ".txt"); }
                else { ok = false; binPath = null; why = "Windows стёрла бы это мимо корзины, файл возвращён на место"; if (Fs.MoveFileW(Fs.Long(spare), Fs.Long(path))) File.Delete(spare + ".txt"); }
            }
            return ok;
        }

        // Если работу оборвали посередине: единственное оставшееся имя возвращаем на место, лишнее снимаем.
        public int Recover()
        {
            int n = 0;
            if (!Directory.Exists(Hold)) return 0;
            foreach (var note in Directory.GetFiles(Hold, "*.txt"))
                try
                {
                    string spare = note.Substring(0, note.Length - 4), path = File.ReadAllText(note); var f = Fs.Facts(spare);
                    if (f == null || Fs.DropExtraLink(spare)) { File.Delete(note); continue; }
                    if (f.Links == 1 && Fs.MoveFileW(Fs.Long(spare), Fs.Long(path))) { File.Delete(note); n++; Log.Write("вернул на место после сбоя: " + path); }
                }
                catch (IOException ex) { Log.Write("recover: " + ex.Message); }
            return n;
        }

        static bool ToShell(string path, out string binPath, out string why)
        {
            binPath = null; why = null;
            Guid iid = typeof(IShellItem).GUID; IShellItem item;
            try { SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item); }
            catch (Exception ex) { why = "Windows не открыла путь: " + ex.Message; return false; }
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09")));
            var w = new Watch();
            try
            {
                // ALLOWUNDO, без окон, только в корзину, стоп при первой ошибке, без «связанных» файлов (страница.html и страница_files).
                op.SetOperationFlags(0x40 | 0x10 | 0x400 | 0x4 | 0x2000 | 0x00080000 | 0x00100000);
                op.DeleteItem(item, w);
                int hr = op.PerformOperations();
                bool aborted; op.GetAnyOperationsAborted(out aborted);
                bool gone = !Fs.Exists(path);
                if (w.Refused) { why = "Windows стёрла бы это мимо корзины"; return false; }
                if (gone && w.BinPath != null) { binPath = w.BinPath; return true; }
                if (gone) { why = "файл исчез, но в корзине не найден"; Log.Write("NOT IN BIN: " + path); return false; }
                why = "занят другой программой или нет доступа (0x" + (w.DeleteHr != 0 ? w.DeleteHr : hr).ToString("x8") + ")";
                return false;
            }
            finally { Marshal.FinalReleaseComObject(op); Marshal.FinalReleaseComObject(item); }
        }

        public List<Outcome> Send(List<Card> cards, Func<bool> cancelled, Action<int, int, string> progress)
        {
            var res = new List<Outcome>();
            int total = cards.Sum(x => x.Items.Count), k = 0;
            var going = new HashSet<string>(cards.SelectMany(x => x.Items).Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var card in cards)
                foreach (var it in card.Items.ToList())
                {
                    if (progress != null) progress(k, total, it.Path);
                    k++;
                    if (cancelled != null && cancelled()) { res.Add(new Outcome { Card = card, Item = it, State = State.Skipped, Why = "остановлено" }); continue; }
                    Outcome o;
                    try { o = Check(card, it, going); }
                    catch (Exception ex) { o = new Outcome { Card = card, Item = it, State = State.Blocked, Why = "не удалось проверить: " + ex.Message }; }
                    if (o == null)
                    {
                        string bin, why;
                        bool ok = Recycle(it.Path, out bin, out why);
                        o = new Outcome { Card = card, Item = it, BinPath = bin, Why = why, State = ok ? State.Binned : why.Contains("мимо") ? State.NoFit : State.Busy };
                    }
                    if (o.State != State.Binned) Log.Write("не тронут: " + it.Path + " | " + o.Why);
                    res.Add(o);
                }
            return res;
        }

        // Возврат из корзины на прежнее место той же командой, что и в Проводнике.
        public static int Restore(List<Outcome> outs)
        {
            var want = outs.Where(o => o.State == State.Binned && o.BinPath != null && !Fs.Exists(o.Item.Path)).ToDictionary(o => o.BinPath, o => o, StringComparer.OrdinalIgnoreCase);
            if (want.Count == 0) return 0;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            var hits = new List<object>();
            foreach (dynamic x in shell.Namespace(10).Items()) { string p = x.Path; if (want.ContainsKey(p)) hits.Add(x); }
            foreach (dynamic x in hits) x.InvokeVerb("undelete");
            for (int i = 0; i < 50 && want.Values.Any(o => !Fs.Exists(o.Item.Path)); i++) Thread.Sleep(100);
            return want.Values.Count(o => Fs.Exists(o.Item.Path));
        }

        // Стереть корзину этого диска насовсем. Только по отдельному подтверждению на экране.
        public bool Empty(IntPtr hwnd)
        {
            if (c.Test) return false;
            int hr = SHEmptyRecycleBinW(hwnd, Drive(c.Root), 1 | 2 | 4);
            Log.Write("корзина очищена, код 0x" + hr.ToString("x8"));
            return hr == 0;
        }
    }
}
