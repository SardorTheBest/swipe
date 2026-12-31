// Проверки Swipe на пробной папке. Настоящие файлы не трогает: весь «диск» подменён папкой _probe.
// Сборка: build.ps1 -Test, запуск: test\SwipeTest.exe
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Swipe;

namespace SwipeTest
{
    static class Program
    {
        static string R, Disk; static int ok, bad; static readonly Random rnd = new Random(7);
        static readonly DateTime Old = DateTime.Now.AddDays(-90);

        static void Is(bool v, string what) { if (v) ok++; else bad++; Console.WriteLine((v ? "  да   " : "  НЕТ  ") + what); }
        static void Part_(string s) { Console.WriteLine("\n" + s); }

        static string Mk(string rel, int kb, DateTime? when = null, byte[] body = null)
        {
            string p = R + "\\" + rel; Directory.CreateDirectory(Path.GetDirectoryName(p));
            if (body == null) { body = new byte[kb * 1024]; rnd.NextBytes(body); }
            File.WriteAllBytes(p, body); var w = when ?? Old; File.SetCreationTime(p, w); File.SetLastWriteTime(p, w); return p;
        }
        static void Age(string dir, DateTime w) { foreach (var d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)) Directory.SetCreationTime(d, w); Directory.SetCreationTime(dir, w); }
        static string Run(string exe, string args) { var i = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; using (var p = Process.Start(i)) { string o = p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(); return o; } }
        static void Git(string dir, string args) { Run("git", "-c user.name=t -c user.email=t@t -c core.autocrlf=false -C \"" + dir + "\" " + args); }

        static void Project(string rel, bool git, bool dirty, bool lockFile, DateTime when)
        {
            var txt = System.Text.Encoding.UTF8;
            Mk(rel + @"\package.json", 0, when, txt.GetBytes("{\"name\":\"x\",\"scripts\":{\"build\":\"vite build\"}}"));
            if (lockFile) Mk(rel + @"\package-lock.json", 0, when, txt.GetBytes("{}"));
            Mk(rel + @"\src\main.js", 2, when); Mk(rel + @"\src\talk.mp4", 26000, when);
            Mk(rel + @"\.gitignore", 0, when, txt.GetBytes("node_modules\ndist\n"));
            Mk(rel + @"\node_modules\lib\index.js", 9000, when); Mk(rel + @"\node_modules\lib\test\server.pem", 4, when); Mk(rel + @"\node_modules\big\a.wasm", 4000, when);
            Mk(rel + @"\dist\app.js", 12000, when);
            string p = R + "\\" + rel;
            if (git) { Git(p, "init -q"); Git(p, "add -A"); Git(p, "commit -q -m one"); foreach (var f in Directory.GetFiles(p)) File.SetLastWriteTime(f, when); Git(p, "status"); }
            if (dirty) Mk(rel + @"\src\new.js", 1, when);
        }

        static void Build(string root)
        {
            R = root; if (Directory.Exists(R)) Wipe(R); Directory.CreateDirectory(R);
            string me = @"Users\me\";
            Mk(me + @"Downloads\app-setup.exe", 6000); Mk(me + @"Downloads\old-archive.zip", 3000); Mk(me + @"Downloads\fresh.zip", 3000, DateTime.Now.AddDays(-2)); Mk(me + @"Downloads\tiny.zip", 40);
            Mk(me + @"Downloads\page.html", 1500); Mk(me + @"Downloads\page_files\style.css", 20);
            var film = new byte[24 << 20]; rnd.NextBytes(film);
            Mk(me + @"Videos\film.mp4", 0, Old, film); Mk(me + @"Downloads\film (1).mp4", 0, Old.AddDays(3), film); Mk(me + @"Documents\film copy.mp4", 0, Old.AddDays(5), film);
            var near = (byte[])film.Clone(); near[13 << 20] ^= 1; Mk(me + @"Videos\almost.mp4", 0, Old, near); // отличается одним байтом
            Mk(me + @"Documents\report.pdf", 25000); Mk(me + @"Documents\scan.iso", 30000);
            Mk(me + @"Documents\passwords.zip", 26000); Mk(me + @"Documents\server.key", 26000); Mk(me + @"Documents\github-recovery-codes.txt", 26000); Mk(me + @"Documents\.env", 26000); Mk(me + @"Documents\мои пароли.docx", 26000);
            Mk(me + @"Documents\data.sqlite", 26000); Mk(me + @".ssh\id_rsa.zip", 26000); Mk(me + @".myapp\base.zip", 26000);
            Mk(me + @"AppData\Roaming\App\data.zip", 26000); Mk(me + @"AppData\Local\App\big.iso", 26000);
            Mk(@"Windows\image.iso", 26000); Mk(@"Program Files\App\pack.zip", 26000); Mk(@"ProgramData\pack.zip", 26000); Mk(@"rootfile.iso", 26000);
            Mk(@"Tools\App\app.exe", 7000); Mk(@"Tools\App\a.dll", 10); Mk(@"Tools\App\b.dll", 10); Mk(@"Tools\App\res\movie.mp4", 60000);
            Mk(@"Stuff\lecture.mp4", 60000);
            Mk(@"SteamLibrary\steamapps\common\Race\intro.mp4", 60000); Mk(@"Fun\Race\steam_appid.txt", 1); Mk(@"Fun\Race\movies\ending.mp4", 60000);
            string cloud = Mk(me + @"OneDrive\cloud.mp4", 26000); File.SetAttributes(cloud, FileAttributes.Offline);
            Mk(me + @"OneDrive\local.mp4", 27000);
            Mk(me + @".cache\huggingface\hub\models--acme--voice\blobs\aa", 22000); Mk(me + @".cache\huggingface\token", 1);
            string t = me + @"AppData\Local\Temp\";
            Mk(t + @"old-a\1.bin", 5000); Mk(t + @"old-b\2.bin", 3000); Mk(t + "old.tmp", 2000); Mk(t + @"fresh\3.bin", 5000, DateTime.Now); Mk(t + @"mixed\keep\.env", 1); Mk(t + @"mixed\junk\4.bin", 4000);
            foreach (var d in new[] { "old-a", "old-b", @"mixed\junk" }) Age(R + "\\" + t + d, Old);
            Project(t + "repo", true, false, true, Old);
            Project(@"Projects\clean", true, false, true, Old); Project(@"Projects\dirty", true, true, true, Old); Project(@"Projects\nogit", false, false, true, Old); Project(@"Projects\nolock", false, false, false, Old);
            Project(@"Projects\active", false, false, true, DateTime.Now); Project(me + @"Lab\app", false, false, true, Old); Project(me + @"Studio work\app", false, false, true, Old);
            Mk(@"Projects\clip.mp4", 60000); Mk(me + @"Lab\clip.mp4", 60000); Mk(me + @"Studio work\clip.mp4", 60000); Project(me + @"Documents\site", false, false, true, Old);
            Run("cmd.exe", "/c mklink /J \"" + R + "\\" + me + "Documents\\link\" \"" + R + "\\Projects\"");
        }

        static void Wipe(string dir)
        {
            string link = dir + @"\Users\me\Documents\link"; if (Directory.Exists(link)) Directory.Delete(link); // сначала снимаем ссылку
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }

        sealed class World
        {
            public Config C; public Guard G; public Bin B; public Store St; public Session S; public Scanner Sc; public List<Card> Cards = new List<Card>(); public List<DupSet> Dups = new List<DupSet>();
            public World(string root, long cap)
            {
                C = Config.Probe(root); C.BinCapacity = cap; G = new Guard(C); B = new Bin(C, G); St = new Store(C.DataDir); S = new Session(St, () => B.Capacity()); Sc = new Scanner(C, G);
                Sc.Found += c => { lock (Cards) Cards.Add(c); }; Sc.Dup += d => { lock (Cards) Dups.Add(d); }; Sc.Run();
                foreach (var c in Cards.OrderBy(x => x.Title.Contains("film"))) S.Add(c); foreach (var d in Dups) S.Add(d); // порядок потоков случаен, для проверки делаем его постоянным
            }
            public Card Take(string part) { var c = S.Queue.Concat(S.Current == null ? new Card[0] : new[] { S.Current }).FirstOrDefault(x => x.Title.Contains(part)); return c; }
            // Свайп по карточке с нужным именем: крутим очередь, пока она не окажется под рукой.
            public Card Swipe(string part, Move m)
            {
                var c = Take(part); if (c == null) throw new Exception("нет карточки " + part);
                int guard = 0; while (S.Current != c && guard++ < 500) { S.Queue.Remove(c); S.Queue.Add(S.Current); typeof(Session).GetProperty("Current").SetValue(S, c, null); }
                S.Decide(m); return c;
            }
            public List<Outcome> Send() { List<Outcome> r = null; Sta(() => r = B.Send(S.ToBin.ToList(), null, null)); S.Applied(r); return r; }
        }
        static byte[] Pixel(System.Windows.Media.Imaging.BitmapSource s, int y) { var p = new byte[4]; new System.Windows.Media.Imaging.FormatConvertedBitmap(s, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(new System.Windows.Int32Rect(s.PixelWidth / 2, y, 1, 1), p, 4, 0); return p; }
        static void TwoColours(string file, bool icon)
        {
            var b = new byte[256 * 256 * 4]; for (int i = 0; i < b.Length; i += 4) { b[i + (i < b.Length / 2 ? 2 : 0)] = 255; b[i + 3] = 255; }
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(256, 256, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, b, 1024)));
            var m = new MemoryStream(); enc.Save(m); var png = m.ToArray();
            using (var w = new BinaryWriter(File.Create(file))) { if (icon) { w.Write(new byte[] { 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 32, 0 }); w.Write(png.Length); w.Write(22); } w.Write(png); }
        }
        static void Sta(Action a) { Exception e = null; var t = new Thread(() => { try { a(); } catch (Exception x) { e = x; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); if (e != null) throw e; }
        static string Sum(string p) { using (var s = File.OpenRead(p)) using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)); }

        [DllImport("kernel32", SetLastError = true)] static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint c, IntPtr i, int il, IntPtr o, int ol, out int n, IntPtr v);

        static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            string root = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)), "_probe");
            Disk = Path.GetPathRoot(root); var sw = Stopwatch.StartNew();
            long b0, n0; Bin.Query(Disk, out b0, out n0);
            if (Directory.Exists(root + "-data")) Directory.Delete(root + "-data", true);
            Build(root); Console.WriteLine("пробный диск собран за {0:0.0} с, в корзине было {1}", sw.Elapsed.TotalSeconds, n0);
            var made = new List<Outcome>();
            try
            {
                string me = root + @"\Users\me\"; long CAP = 2L << 30;
                string idx = root + @"\Projects\clean\.git\index"; var idxTime = File.GetLastWriteTimeUtc(idx);
                var w = new World(root, CAP);
                var paths = w.Cards.SelectMany(c => c.Items).Select(i => i.Path.Substring(root.Length + 1)).Concat(w.Dups.SelectMany(d => d.Members).Select(i => i.Path.Substring(root.Length + 1))).ToList();
                Func<string, bool> has = x => paths.Any(p => p.Equals(x, StringComparison.OrdinalIgnoreCase));
                Func<string, bool> any = x => paths.Any(p => p.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);

                Part_("Что предлагает");
                foreach (var x in new[] { @"Users\me\Downloads\app-setup.exe", @"Users\me\Downloads\old-archive.zip", @"Users\me\Downloads\film (1).mp4", @"Users\me\Documents\report.pdf", @"Users\me\Documents\scan.iso", @"Stuff\lecture.mp4", @"Users\me\OneDrive\local.mp4",
                    @"Projects\clean\node_modules", @"Projects\clean\dist", @"Projects\nogit\node_modules", @"Users\me\Lab\app\node_modules", @"Users\me\Studio work\app\node_modules", @"Users\me\Documents\site\node_modules", @"Users\me\AppData\Local\Temp\repo\node_modules",
                    @"Users\me\AppData\Local\Temp\old-a", @"Users\me\AppData\Local\Temp\old.tmp", @"Users\me\AppData\Local\Temp\mixed\junk", @"Users\me\.cache\huggingface\hub\models--acme--voice" }) Is(has(x), x);

                Part_("Чего не показывает никогда");
                foreach (var x in new[] { @"Windows\", @"Program Files", "ProgramData", "rootfile.iso", @"AppData\Roaming", @"AppData\Local\App", @"\.git", ".env", "passwords", "пароли", "server.key", "recovery", ".ssh", ".myapp", "data.sqlite", "cloud.mp4", "talk.mp4", "clip.mp4", @"src\", @"Projects\dirty", @"Projects\active", @"Projects\nolock", @"Documents\link", @"Tools\App", "SteamLibrary", @"Fun\Race", @"Temp\fresh", @"mixed\keep", "fresh.zip", "tiny.zip", @"huggingface\token", @"Projects\nogit\dist" })
                    Is(!any(x), x);
                Is(w.Sc.Hidden.Any(h => h.Path.Contains(@"Projects\dirty\node_modules") && h.Why.Contains("git")), "про проект с правками сказано, почему он скрыт");
                Is(File.GetLastWriteTimeUtc(idx) == idxTime, "проверка git ничего не записала в проект");

                Part_("Копии");
                Is(w.Dups.Count == 1 && w.Dups[0].Members.Count == 3, "три одинаковых найдены, файл с отличием в один байт копией не считается");
                var dup = w.Take("film"); Is(dup != null && dup.Hash != null && dup.Items.Count == 2 && dup.Keep.Path.EndsWith(@"Videos\film.mp4"), "одна карточка на всю группу, остаётся файл из Видео");
                Is(!w.S.Queue.Any(c => c.Hash == null && c.Items.Any(i => i.Path.Contains("film"))), "отдельно эти файлы не показываются");

                Part_("Просмотр");
                foreach (bool icon in new[] { false, true })
                {
                    string pic = root + @"-data\top" + icon + (icon ? ".ico" : ".png"); TwoColours(pic, icon); // верх красный, низ синий
                    System.Windows.Media.Imaging.BitmapSource bs = null; Sta(() => bs = Previewer.Shell(pic, 256, icon)); var px = new byte[4];
                    Is(bs != null && Pixel(bs, bs.PixelHeight / 4)[2] > 150 && Pixel(bs, bs.PixelHeight * 3 / 4)[0] > 150, (icon ? "значок" : "эскиз") + " от Windows не перевёрнут");
                }

                Part_("Порядок, свайпы, отмена");
                var order = new List<long>(); var probe = new Session(new Store(root + "-data\\x"), () => CAP); foreach (var c in w.Cards.Where(c => c.Hash == null)) probe.Add(c); 
                probe.SetFilter(Kind.Temp); probe.SetFilter(null); while (probe.Current != null) { order.Add(probe.Current.Gain); probe.Decide(Move.Later); }
                Is(order.Skip(2).SequenceEqual(order.Skip(2).OrderByDescending(x => x)), "сначала то, что даёт больше места");
                int q0 = w.S.Queue.Count; w.Swipe("report.pdf", Move.Delete); Is(w.S.ToBin.Count == 1 && File.Exists(me + @"Documents\report.pdf"), "влево: файл в списке и цел на диске");
                Is(w.S.Undo() == Move.Delete && w.S.ToBin.Count == 0 && w.S.Current.Title == "report.pdf", "отмена удаления возвращает ту же карточку");
                w.S.Decide(Move.Keep); Is(w.St.IsKept(me + @"Documents\report.pdf"), "вправо: решение записано"); w.S.Undo(); Is(!w.St.IsKept(me + @"Documents\report.pdf"), "отмена «оставить» стирает запись");
                w.S.Decide(Move.Later); Is(w.S.Later.Count == 1, "вверх: отложен"); w.S.Undo(); Is(w.S.Later.Count == 0 && w.S.Current.Title == "report.pdf", "отмена «позже»");
                w.S.Decide(Move.Keep);
                w.Swipe("scan.iso", Move.Delete); w.Swipe("film", Move.Delete); w.Swipe("page.html", Move.Delete); w.Swipe("node_modules · clean", Move.Delete); w.Swipe("Временные файлы программ", Move.Delete); w.Swipe("app-setup", Move.Delete); w.Swipe("lecture", Move.Delete);

                Part_("Перезапуск");
                var w2 = new World(root, CAP);
                Is(w2.S.ToBin.Count == 7, "список на удаление пережил перезапуск: " + w2.S.ToBin.Count); Is(w2.Take("report.pdf") == null, "оставленный файл второй раз не показан"); Is(w2.Take("scan.iso") == null, "отобранный второй раз не показан");

                Part_("Проверка перед корзиной");
                string scan = me + @"Documents\scan.iso"; File.AppendAllText(scan, "x");
                string lect = root + @"\Stuff\lecture.mp4"; var held = new FileStream(lect, FileMode.Open, FileAccess.Read, FileShare.Read);
                var before = new[] { me + @"Downloads\film (1).mp4", me + @"Downloads\page.html", me + @"Downloads\app-setup.exe", root + @"\Projects\clean\node_modules\lib\index.js" }.ToDictionary(p => p, Sum);
                var r = w2.Send(); made.AddRange(r); held.Dispose();
                Func<string, Outcome> of = x => r.First(o => o.Item.Path.EndsWith(x));
                Is(of("scan.iso").State == State.Changed && File.Exists(scan), "изменённый после показа не тронут: " + of("scan.iso").Why);
                Is(of("lecture.mp4").State == State.Busy && File.Exists(lect), "занятый программой не тронут: " + of("lecture.mp4").Why);
                Is(w2.S.ToBin.Count == 1, "занятый остался в списке, остальное ушло");

                Part_("Корзина Windows");
                var gone = r.Where(o => o.State == State.Binned).ToList();
                foreach (var o in r.Where(o => o.State != State.Binned && !o.Item.Path.EndsWith("scan.iso") && !o.Item.Path.EndsWith("lecture.mp4"))) Console.WriteLine("       ! " + o.Item.Path + " " + o.Why);
                Is(gone.Count == 9, "ушло объектов: " + gone.Count); Is(gone.All(o => !Fs.Exists(o.Item.Path) && Fs.Exists(o.BinPath) && o.BinPath.StartsWith(Disk + @"$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)), "каждый найден внутри корзины");
                Is(File.Exists(me + @"Videos\film.mp4") && !File.Exists(me + @"Downloads\film (1).mp4"), "одна копия осталась, лишние ушли");
                Is(File.Exists(me + @"Downloads\page_files\style.css"), "папка page_files рядом со страницей не утянута");
                Is(File.Exists(root + @"\Projects\clean\src\main.js") && Directory.Exists(root + @"\Projects\clean\.git"), "проект на месте, ушли только node_modules");
                long b1, n1; Bin.Query(Disk, out b1, out n1); Is(n1 == n0 + gone.Count, "в корзине прибавилось ровно столько же");

                Part_("Возврат из корзины");
                int back = 0; Sta(() => back = Bin.Restore(gone)); Is(back == gone.Count, "вернулось " + back + " из " + gone.Count); Is(before.All(k => File.Exists(k.Key) && Sum(k.Key) == k.Value), "содержимое совпадает с исходным байт в байт");
                Bin.Query(Disk, out b1, out n1); Is(n1 == n0, "в корзине осталось только то, что было до проверки");

                Part_("Чего корзина не примет");
                var small = new World(root, 5L << 20); Is(small.S.TooBig.Any(c => c.Title == "local.mp4") && small.Take("local.mp4") == null, "файл больше корзины показан отдельно, а не для свайпа");
                var big = small.S.TooBig.First(c => c.Title == "local.mp4"); small.S.ToBin.Clear(); small.S.ToBin.Add(big); var rb = small.Send(); made.AddRange(rb); Is(rb[0].State == State.NoFit && File.Exists(big.Items[0].Path), "даже если попал в список, не тронут: " + rb[0].Why);
                var off = new World(root, 0); off.S.ToBin.Clear(); off.S.ToBin.Add(big); rb = off.Send(); made.AddRange(rb); Is(rb[0].State == State.NoFit && File.Exists(big.Items[0].Path), "корзина выключена: " + rb[0].Why);
                string huge = root + @"\Stuff\huge.bin"; using (var f = File.Create(huge)) { int k; DeviceIoControl(f.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out k, IntPtr.Zero); f.SetLength(40L << 30); }
                string bp = null, why = null; bool did = true; string hid = Fs.Facts(huge).Id; Sta(() => did = w.B.Recycle(huge, out bp, out why)); Is(!did && File.Exists(huge) && Fs.Facts(huge).Id == hid && Fs.Facts(huge).Links == 1, "файл 40 ГБ в обход первой проверки цел: " + why);
                Directory.CreateDirectory(root + @"\Stuff\hugedir"); File.Move(huge, root + @"\Stuff\hugedir\in.bin"); did = true; Sta(() => did = w.B.Recycle(root + @"\Stuff\hugedir", out bp, out why)); Is(!did && File.Exists(root + @"\Stuff\hugedir\in.bin"), "папка 40 ГБ в обход первой проверки цела: " + why); File.Move(root + @"\Stuff\hugedir\in.bin", huge); Directory.Delete(root + @"\Stuff\hugedir");
                string ro = Mk(@"Stuff\readonly.zip", 30); File.SetAttributes(ro, FileAttributes.ReadOnly); var ror = new Outcome { Item = Scanner.FileItem(ro), State = State.Binned }; Sta(() => { did = w.B.Recycle(ro, out bp, out why); }); ror.BinPath = bp; made.Add(ror); Is(did && Fs.Facts(bp).Links == 1, "файл «только для чтения»: в корзине, второе имя снято"); Sta(() => Bin.Restore(new List<Outcome> { ror }));
                string hold = w.C.HoldDir; Is(Directory.GetFiles(hold).Length == 0, "страховочных имён не осталось");
                string lost = Mk(@"Stuff\lost.zip", 30); string lsum = Sum(lost); File.WriteAllText(hold + @"\aa.txt", lost); File.Move(lost, hold + @"\aa"); Is(w.B.Recover() == 1 && Sum(lost) == lsum, "сбой посреди операции: при запуске файл возвращён на место");
                Bin.Query(Disk, out b1, out n1); Is(n1 == n0, "ваши файлы в корзине не вытеснены"); if (File.Exists(huge)) File.Delete(huge);

                Part_("Подмены перед самым удалением");
                var w3 = new World(root, CAP); w3.S.ToBin.Clear();
                var d3 = w3.Swipe("film", Move.Delete); string copy = d3.Items[0].Path; var tm = File.GetLastWriteTimeUtc(copy); using (var f = new FileStream(copy, FileMode.Open)) { f.Position = 5 << 20; int v = f.ReadByte(); f.Position = 5 << 20; f.WriteByte((byte)(v ^ 1)); } File.SetLastWriteTimeUtc(copy, tm);
                var r3 = w3.Send(); made.AddRange(r3); Is(r3.First(o => o.Item.Path == copy).State == State.Blocked && File.Exists(copy), "копию изменили, сохранив размер и дату: " + r3.First(o => o.Item.Path == copy).Why); Sta(() => Bin.Restore(r3)); File.Copy(me + @"Videos\film.mp4", copy, true);
                var w4 = new World(root, CAP); w4.S.ToBin.Clear(); w4.Swipe("node_modules · clean", Move.Delete); w4.Swipe("node_modules · nogit", Move.Delete); w4.Swipe("old-archive", Move.Delete);
                File.WriteAllText(root + @"\Projects\clean\src\edit.js", "new"); File.WriteAllText(root + @"\Projects\nogit\node_modules\lib\patch.js", "x"); string oa = me + @"Downloads\old-archive.zip"; var at = File.GetLastWriteTimeUtc(oa); var bytes = File.ReadAllBytes(oa); var ct = File.GetCreationTimeUtc(oa); File.Delete(oa); File.WriteAllBytes(oa, bytes); File.SetLastWriteTimeUtc(oa, at); File.SetCreationTimeUtc(oa, ct);
                var r4 = w4.Send(); made.AddRange(r4); foreach (var o in r4) Is(o.State != State.Binned && Fs.Exists(o.Item.Path), Path.GetFileName(o.Item.Path) + ": " + o.Why); File.Delete(root + @"\Projects\clean\src\edit.js");
                var w5 = new World(root, CAP); w5.S.ToBin.Clear(); var c5 = w5.Swipe("lecture", Move.Delete); Directory.Move(root + @"\Stuff", root + @"\Moved"); Run("cmd.exe", "/c mklink /J \"" + root + "\\Stuff\" \"" + root + "\\Moved\"");
                var r5 = w5.Send(); made.AddRange(r5); Is(r5[0].State == State.Blocked && File.Exists(root + @"\Moved\lecture.mp4"), "папку подменили ссылкой: " + r5[0].Why); Directory.Delete(root + @"\Stuff"); Directory.Move(root + @"\Moved", root + @"\Stuff");

                Part_("Последняя копия");
                var s6 = new Session(new Store(root + "-data\\y"), () => CAP); foreach (var p in new[] { me + @"Videos\film.mp4", me + @"Downloads\film (1).mp4", me + @"Documents\film copy.mp4" }) { s6.Add(new Card { Kind = Kind.Big, Title = Path.GetFileName(p), Items = { Scanner.FileItem(p) } }); s6.Decide(Move.Delete); }
                var ds = new DupSet { Hash = "t", Members = s6.ToBin.SelectMany(c => c.Items).ToList() }; s6.Add(ds); Is(s6.ToBin.Count == 2 && !s6.ToBin.Any(c => c.Title == "film.mp4"), "смахнули все три по одному: одна вернулась. " + s6.Notice);

                foreach (var mv in new[] { Move.Delete, Move.Keep })
                {
                    var s7 = new Session(new Store(root + "-data\\z" + mv), () => CAP); var vid = Scanner.FileItem(me + @"Videos\film.mp4"); s7.Add(new Card { Kind = Kind.Big, Title = "film.mp4", Items = { vid } });
                    s7.Add(new DupSet { Hash = "t", Members = new[] { vid, Scanner.FileItem(me + @"Downloads\film (1).mp4"), Scanner.FileItem(me + @"Documents\film copy.mp4") }.ToList() });
                    Is(s7.Current.Hash == null, "копии нашлись, пока файл на экране: карточка под рукой не подменяется"); s7.Decide(mv);
                    var cur = s7.Current; Is(cur != null && cur.Hash != null && cur.Items.All(i => i.Path != cur.Keep.Path) && (mv == Move.Delete ? cur.Items.Count == 1 && !Guard.Same(cur.Keep.Path, vid.Path) : cur.Items.Count == 2 && Guard.Same(cur.Keep.Path, vid.Path)), mv == Move.Delete ? "этот удалили: из двух оставшихся одна остаётся" : "этот оставили: он и есть главный, остальные лишние");
                }

                Part_("Защита на настоящих путях (только проверка правил)");
                var g = new Guard(Config.Real(@"C:\x")); string u = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (var x in new[] { @"C:\Windows\a.iso", @"C:\Program Files\a.zip", @"C:\ProgramData\a", u + @"\AppData\Roaming\a.zip", u + @"\AppData\Local\Google\a", u + @"\.claude\a", u + @"\.ssh\id", u + @"\Documents\p\.git\x", @"C:\Users\Public\a.zip", @"C:\hiberfil.sys", @"D:\a.zip", u + @"\Documents\..\AppData\a" }) Is(g.ZoneOf(x) == Zone.Denied, "закрыто: " + x);
                foreach (var x in new[] { @"C:\Projects\a\b.mp4", @"C:\Проекты\a.mp4", u + @"\source\repos\a.mp4", @"c:\projects\A" }) Is(g.ZoneOf(x) == Zone.BuildsOnly, "только сборки: " + x);
                Is(g.ZoneOf(u + @"\AppData\Local\Temp\a") == Zone.Temp, "Temp открыт"); Is(g.ZoneOf(@"C:\Projects2\a.zip") == Zone.Outer, "похожее имя C:\\Projects2 не путается с C:\\Projects");

                Part_("Свой список защищённых папок и место для памяти");
                Is(g.ZoneOf(u + @"\Videos\Family\a.mp4") == Zone.Content, "без списка папка обычная");
                string list = root + "-data\\protected-test.txt"; File.WriteAllText(list, "# заметка\r\n\r\n\"" + u + "\\Videos\\Family\\\"\r\n%USERPROFILE%/Music/Demo\r\nне путь\r\n", new System.Text.UTF8Encoding(true));
                var mine = Config.ReadProtected(list); Is(mine.Count == 2, "из файла прочитано путей: " + mine.Count); g.C.BuildsOnly = mine.ToArray();
                foreach (var x in new[] { u + @"\Videos\Family\a.mp4", u + @"\videos\family", u + @"\Music\Demo\x\a.wav" }) Is(g.ZoneOf(x) == Zone.BuildsOnly, "только сборки: " + x);
                g.C.BuildsOnly = new[] { "C:", u, @"C:\Windows", u + @"\AppData" };
                foreach (var x in new[] { @"C:\Windows\a.iso", @"C:\Program Files\a\node_modules", u + @"\AppData\Roaming\a.zip", u + @"\.ssh\id", u + @"\AppData", @"C:\Windows", @"C:\Users\Public\a.zip" }) Is(g.ZoneOf(x) == Zone.Denied, "даже весь диск в списке не открывает: " + x);
                Is(g.ZoneOf(u + @"\Videos\a.mp4") == Zone.BuildsOnly && g.ZoneOf(@"C:\Stuff\a.mp4") == Zone.BuildsOnly, "а обычные файлы закрывает");
                string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Swipe");
                Is(Config.Real(root + @"\Stuff").DataDir == home, "нет папки data рядом: память в профиле");
                Directory.CreateDirectory(root + @"-data\portable\data"); var pc = Config.Real(root + @"-data\portable"); Is(pc.DataDir == root + @"-data\portable\data", "есть папка data: память рядом с программой");
                string free = "ZYXWVUT".Select(x => x + ":").First(x => !Directory.Exists(x + "\\")); Run("subst.exe", free + " \"" + root + "-data\\portable\"");
                try { pc = Config.Real(free + "\\"); Is(pc.DataDir == free + @"\data" && pc.HoldDir == home + @"\hold", "запуск с другого диска: страховка на диске с Windows, " + pc.HoldDir); } finally { Run("subst.exe", free + " /d"); }
            }
            catch (Exception ex) { bad++; Console.WriteLine("СБОЙ: " + ex); }
            finally
            {
                Sta(() => Bin.Restore(made.Where(o => o.BinPath != null && Fs.Exists(o.BinPath)).ToList()));
                if (!Environment.GetCommandLineArgs().Contains("--keep")) { Wipe(root); if (Directory.Exists(root + "-data")) Directory.Delete(root + "-data", true); }
                long b1, n1; Bin.Query(Disk, out b1, out n1); Is(n1 == n0 && b1 == b0, "после уборки корзина такая же, как до проверки");
            }
            Console.WriteLine("\nИтог: {0} прошло, {1} не прошло, {2:0} с", ok, bad, sw.Elapsed.TotalSeconds);
            return bad == 0 ? 0 : 1;
        }
    }
}
