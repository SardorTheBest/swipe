using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Swipe
{
    // Папка со всем содержимым: размер, свежесть, отпечаток и опасные находки.
    public sealed class Node
    {
        public string Path, Name;
        public long Size, Files, Newest;
        public ulong Print;
        public int MaxPath;
        public bool HasGit, HasSecret, HasCloud, Unread;
        public List<Node> Dirs = new List<Node>();
        public List<Part> Top = new List<Part>(); // самые крупные файлы этой папки

        public bool Blocked(int limit) { return HasGit || HasSecret || HasCloud || Unread || MaxPath >= limit; }
    }

    public sealed class HiddenThing { public string Path; public long Size; public string Why; }

    public sealed class Scanner
    {
        const long MB = 1L << 20, GB = 1L << 30;
        public const long BigFrom = 20 * MB;
        public const int BinPathLimit = 255; // длиннее корзина может не принять

        readonly Config c; readonly Guard g;
        public event Action<Card> Found;
        public event Action<DupSet> Dup;
        public event Action Finished;
        public volatile bool Stop;
        public volatile bool Done;
        public volatile string Stage = "Ищу первые файлы";
        long seen; public long Seen { get { return Interlocked.Read(ref seen); } }
        public readonly List<HiddenThing> Hidden = new List<HiddenThing>();
        public readonly double TempAgeHours = 24, ProjectIdleDays = 7;

        readonly Dictionary<long, List<Item>> bySize = new Dictionary<long, List<Item>>();
        readonly List<Card> held = new List<Card>();
        readonly Dictionary<string, long> idle = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public Scanner(Config cfg, Guard guard) { c = cfg; g = guard; }

        // ---- типы файлов ----

        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' ').Select(x => "." + x), StringComparer.OrdinalIgnoreCase); }
        public static readonly HashSet<string> Images = Set("jpg jpeg jfif png gif bmp webp heic heif avif tif tiff raw cr2 cr3 nef arw dng psd svg");
        public static readonly HashSet<string> Videos = Set("mp4 mkv mov avi wmv webm m4v mpg mpeg 3gp flv ts m2ts");
        public static readonly HashSet<string> Audio = Set("mp3 wav flac m4a aac ogg wma opus aiff");
        public static readonly HashSet<string> Docs = Set("pdf doc docx xls xlsx xlsm ppt pptx odt ods odp rtf txt csv md epub fb2 djvu html htm mht json xml log");
        public static readonly HashSet<string> Archives = Set("zip rar 7z tar gz tgz bz2 xz zst cab");
        public static readonly HashSet<string> Installers = Set("exe msi msix msixbundle appx appxbundle apk xapk aab dmg pkg deb rpm");
        static readonly HashSet<string> Discs = Set("iso img vhd vhdx vmdk vdi ova qcow2");
        static readonly HashSet<string> Models = Set("gguf safetensors ckpt pt pth onnx zim");
        static readonly HashSet<string> Never = Set("dll sys lnk url ini db sqlite sqlite3 mdb accdb ldb pst ost reg bat cmd ps1 vbs");

        static string TypeWord(string ext)
        {
            if (Images.Contains(ext)) return "изображение";
            if (Videos.Contains(ext)) return "видео";
            if (Audio.Contains(ext)) return "звук";
            if (Docs.Contains(ext)) return "документ";
            if (Archives.Contains(ext)) return "архив";
            if (ext.Equals(".iso", StringComparison.OrdinalIgnoreCase) || ext.Equals(".img", StringComparison.OrdinalIgnoreCase)) return "образ диска";
            if (Discs.Contains(ext)) return "диск виртуальной машины";
            if (ext.Equals(".zim", StringComparison.OrdinalIgnoreCase)) return "офлайн-библиотека Kiwix";
            if (Models.Contains(ext)) return "модель ИИ";
            return null;
        }

        // ---- запуск ----

        public void Start()
        {
            var t = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "scan" };
            t.Start();
        }

        public void Run()
        {
            var first = new List<Action>(); var second = new List<Action>();
            string[] front = { "Downloads", "Desktop", "Documents", "Videos", "Pictures", "Music" };
            foreach (var f in front) { string d = c.Profile + "\\" + f; first.Add(() => Walk(d, null, null, 0)); }
            first.Add(TempJob);
            var prof = Fs.List(c.Profile) ?? new List<Ent>();
            foreach (var e in prof)
            {
                string d = c.Profile + "\\" + e.Name;
                if (e.IsDir)
                {
                    if (e.IsLink || e.CloudOnly || front.Contains(e.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (g.ZoneOf(d) == Zone.Content) first.Add(() => Walk(d, null, null, 0));
                }
                else if (g.ZoneOf(c.Profile) == Zone.Content) { var ee = e; first.Add(() => Consider(c.Profile, ee, Zone.Content)); }
            }
            foreach (var e in Fs.List(c.Root + "\\") ?? new List<Ent>())
            {
                if (!e.IsDir || e.IsLink) continue;
                string d = c.Root + "\\" + e.Name;
                var probe = g.ZoneOf(d + "\\x");
                if (probe == Zone.Outer) first.Add(() => Walk(d, null, null, 0));
            }
            foreach (var u in g.CacheUnits()) { string d = u; second.Add(() => CacheJob(d)); }
            foreach (var b in c.BuildsOnly) { string d = b; second.Add(() => Walk(d, null, null, 0)); }

            Pool(first, 3);
            Stage = "Сравниваю одинаковые файлы";
            var dup = new Thread(DupStage) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "dups" };
            dup.Start();
            Pool(second, 2);
            dup.Join();
            Done = true; Stage = "";
            var fin = Finished; if (fin != null) fin();
        }

        void Pool(List<Action> jobs, int n)
        {
            int next = -1;
            var ts = new List<Thread>();
            for (int i = 0; i < n; i++)
            {
                var t = new Thread(delegate()
                {
                    int k;
                    while (!Stop && (k = Interlocked.Increment(ref next)) < jobs.Count)
                        try { jobs[k](); } catch (Exception ex) { Log.Write("scan job: " + ex); }
                });
                t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Start(); ts.Add(t);
            }
            foreach (var t in ts) t.Join();
        }

        void Emit(Card card)
        {
            if (Stop || card == null || card.Items.Count == 0) return;
            var f = Found; if (f != null) f(card);
        }

        // ---- обход папок ----

        static readonly HashSet<string> ProjectFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "package.json", "pyproject.toml", "requirements.txt", "setup.py", "Cargo.toml", "go.mod", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts",
            "pom.xml", "composer.json", "Gemfile", "CMakeLists.txt", "project.godot", "default.project.json", "pubspec.yaml", "CLAUDE.md", "AGENTS.md" };

        static bool IsProject(List<Ent> l)
        {
            bool assets = false, settings = false; // проект Unity, в том числе неполная резервная копия
            foreach (var e in l)
            {
                if (e.IsDir) { if (e.Name == "Assets") assets = true; else if (e.Name == "ProjectSettings" || e.Name == "Packages" || e.Name == "Builds" || e.Name == "UserSettings") settings = true; continue; }
                if (ProjectFiles.Contains(e.Name)) return true;
                string x = Path.GetExtension(e.Name).ToLowerInvariant();
                if (x == ".sln" || x == ".slnx" || x == ".csproj" || x == ".vcxproj" || x == ".uproject" || x == ".xcodeproj") return true;
            }
            return assets && settings;
        }

        static readonly Regex Unins = new Regex(@"^(unins\d*|uninstall.*)\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Установленная или распакованная программа: по отдельным файлам её не разбираем.
        static readonly HashSet<string> GameMarks = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "UnityPlayer.dll", "MicrosoftGame.config", "steam_api64.dll", "steam_api.dll", "steam_appid.txt", "libraryfolder.vdf" };
        static bool IsProgram(List<Ent> l)
        {
            int exe = 0, dll = 0;
            foreach (var e in l)
            {
                if (e.IsDir) { if (Guard.Same(e.Name, "steamapps") || e.Name == ".egstore" || e.Name == "platform-tools" || e.Name == "build-tools" || e.Name == "conda-meta" || e.Name == "EBWebView") return true; continue; }
                if (e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { exe++; if (Unins.IsMatch(e.Name)) return true; }
                else if (e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll++;
                else if (e.Name == "pyvenv.cfg" || e.Name == "sdk.info") return true;
                if (GameMarks.Contains(e.Name)) return true;
            }
            return (exe >= 1 && dll >= 2) || dll >= 5;
        }

        bool Container(string dir)
        {
            if (Guard.Same(dir, c.Profile) || Guard.Same(dir, c.Temp)) return true;
            foreach (var b in c.BuildsOnly) if (Guard.Same(dir, b)) return true;
            string parent = Path.GetDirectoryName(dir);
            if (parent == null) return false;
            string n = Path.GetFileName(dir).ToLowerInvariant();
            return Guard.Same(parent, c.Profile) && (n == "downloads" || n == "desktop" || n == "documents" || n == "videos" || n == "pictures" || n == "music" || n == "onedrive");
        }

        // repos: все git-проекты, внутри которых мы находимся; proj: корень проекта, с git или без.
        void Walk(string dir, string repos, string proj, int depth)
        {
            if (Stop || depth > 40) return;
            var l = Fs.List(dir);
            if (l == null) return;
            Interlocked.Add(ref seen, l.Count);
            Zone zone = g.ZoneOf(dir);
            if (zone == Zone.Denied && !(depth == 0 && Guard.Same((Path.GetDirectoryName(dir) ?? "").TrimEnd('\\'), c.Root))) return;
            if (depth == 0 && zone == Zone.Denied) zone = Zone.Outer;
            bool box = Container(dir);

            foreach (var e in l) if (Guard.Same(e.Name, ".git")) { repos = repos == null ? dir : repos + "|" + dir; if (proj == null) proj = dir; }
            if (!box && proj == null && IsProject(l)) proj = dir;
            if (!box && proj == null && zone != Zone.BuildsOnly && IsProgram(l)) return;

            foreach (var e in l)
            {
                if (Stop) return;
                if (e.IsLink || e.CloudOnly) continue;
                string p = dir + "\\" + e.Name;
                if (e.IsDir)
                {
                    if (Guard.DeniedDir(e.Name)) continue;
                    if (depth < 5 && g.ZoneOf(p) != zone) continue; // у вложенной зоны свой обход
                    if (Heavy.Contains(e.Name))
                    {
                        var card = Build(dir, l, e, zone, repos, proj);
                        if (card != null) Emit(card);
                        if (card != null || Guard.Same(e.Name, "node_modules") || e.Name.StartsWith(".")) continue;
                    }
                    Walk(p, repos, proj, depth + 1);
                }
                else if (proj == null && (zone == Zone.Content || zone == Zone.Outer)) Consider(dir, e, zone);
            }
        }

        // ---- отдельные файлы ----

        static readonly Regex SetupWord = new Regex(@"setup|install|инсталл|установ", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        void Consider(string dir, Ent e, Zone zone)
        {
            if (e.IsLink || e.CloudOnly || e.System || e.Hidden || e.Size < 512 * 1024) return;
            string ext = Path.GetExtension(e.Name);
            if (Never.Contains(ext) || Guard.IsSecret(e.Name)) return;
            string path = dir + "\\" + e.Name;
            string type = TypeWord(ext);
            bool inst = Installers.Contains(ext);
            bool known = type != null || inst;
            if (!known && (zone != Zone.Content || e.Size < 100 * MB)) return;

            string dl = c.Profile + @"\Downloads";
            bool inDl = Guard.Under(path, dl);
            double days = (DateTime.Now - DateTime.FromFileTime(e.Mtime)).TotalDays;

            Card card = null;
            string cloud = g.InCloud(path) ? "Лежит в облачной папке: пропадёт и на других устройствах." : null;
            if (inst && e.Size >= (inDl ? MB : 5 * MB))
            {
                bool setup = !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || SetupWord.IsMatch(e.Name) || inDl;
                card = new Card { Kind = Kind.Downloads, Why = (setup ? "Установщик" : "Программа одним файлом") + ", лежит " + Say.Ago(e.Mtime) };
            }
            else if (inDl && days >= 30 && e.Size >= MB)
                card = new Card { Kind = Kind.Downloads, Why = "Старая загрузка, лежит " + Say.Ago(e.Mtime) };
            else if (e.Size >= (zone == Zone.Outer ? 50 * MB : BigFrom))
                card = new Card { Kind = Kind.Big, Why = "Большой файл" + (type != null ? ", " + type : "") };

            var it = FileItem(path);
            if (it == null) return;
            if (card != null)
            {
                card.Title = e.Name; card.Where = dir; card.When = it.Mtime; card.Items.Add(it);
                card.Warn = cloud ?? (known ? null : "Тип файла незнаком. Если не узнаёте его, лучше оставить.");
            }
            bool hold = false;
            if (known && e.Size >= 512 * 1024)
                lock (bySize)
                {
                    List<Item> same;
                    if (!bySize.TryGetValue(it.Size, out same)) bySize[it.Size] = same = new List<Item>();
                    same.Add(it);
                    hold = same.Count > 1;
                    if (hold && card != null) held.Add(card);
                }
            if (card != null && !hold) Emit(card);
        }

        // Файл с одной жёсткой ссылкой. Если ссылок несколько, удаление места не даст.
        public static Item FileItem(string path)
        {
            var f = Fs.Facts(path);
            if (f == null || f.Links > 1 || (f.Attr & 0x10) != 0) return null;
            return new Item { Path = path, Size = f.Size, Gain = Fs.OnDisk(path, f.Size, f.Attr), Mtime = f.Mtime, Ctime = f.Ctime, Id = f.Id, MaxPath = path.Length, Files = 1 };
        }

        // ---- папки целиком ----

        static ulong Hash64(string s, long a, long b)
        {
            ulong h = 14695981039346656037UL;
            foreach (char ch in s) { h ^= char.ToUpperInvariant(ch); h *= 1099511628211UL; }
            for (int i = 0; i < 64; i += 8) { h ^= (byte)(a >> i); h *= 1099511628211UL; }
            for (int i = 0; i < 64; i += 8) { h ^= (byte)(b >> i); h *= 1099511628211UL; }
            h ^= h >> 32; h *= 0x9E3779B97F4A7C15UL; h ^= h >> 29;
            return h;
        }

        // Насколько строго искать внутри ключи и пароли.
        // Чужие пакеты содержат учебные сертификаты, а в сборках и кэше полно кода с именами вроде Tokens.class.
        public enum Sift { Strict, Generated, Packages }
        public static Sift SiftFor(Kind k, string name) { return Guard.Same(name, "node_modules") ? Sift.Packages : k == Kind.Builds || k == Kind.Cache ? Sift.Generated : Sift.Strict; }

        public Node Measure(string dir, Sift sift) { return Measure(dir, dir.Length, sift); }

        Node Measure(string dir, int rootLen, Sift sift)
        {
            var n = new Node { Path = dir, Name = Path.GetFileName(dir), MaxPath = dir.Length };
            if (Stop) { n.Unread = true; return n; }
            var l = Fs.List(dir);
            if (l == null) { n.Unread = true; return n; }
            Interlocked.Add(ref seen, l.Count);
            foreach (var e in l)
            {
                string p = dir + "\\" + e.Name;
                if (p.Length > n.MaxPath) n.MaxPath = p.Length;
                if (Guard.Same(e.Name, ".git")) n.HasGit = true;
                if (e.IsLink) { n.Print += Hash64(p.Substring(rootLen), -1, e.Tag); continue; } // по ссылкам не ходим
                if (e.CloudOnly) n.HasCloud = true;
                if (e.IsDir)
                {
                    if (Guard.DeniedDir(e.Name) && !Guard.Same(e.Name, ".git") && !Guard.Same(e.Name, "EBWebView") && sift != Sift.Packages) n.HasSecret = true;
                    var k = Measure(p, rootLen, Guard.Same(e.Name, "node_modules") || Guard.Same(e.Name, "site-packages") ? Sift.Packages : sift);
                    n.Dirs.Add(k);
                    n.Size += k.Size; n.Files += k.Files; n.Print += k.Print + Hash64(p.Substring(rootLen), -2, 0);
                    if (k.Newest > n.Newest) n.Newest = k.Newest;
                    if (k.MaxPath > n.MaxPath) n.MaxPath = k.MaxPath;
                    n.HasGit |= k.HasGit; n.HasSecret |= k.HasSecret; n.HasCloud |= k.HasCloud; n.Unread |= k.Unread;
                }
                else
                {
                    if (sift != Sift.Packages && Guard.IsSecret(e.Name, sift == Sift.Generated)) n.HasSecret = true;
                    n.Size += e.Size; n.Files++; n.Print += Hash64(p.Substring(rootLen), e.Size, e.Mtime);
                    if (e.Mtime > n.Newest) n.Newest = e.Mtime;
                    if (e.Size > 64 * 1024) n.Top.Add(new Part { Name = e.Name, Size = e.Size, Files = 1, Path = p });
                }
            }
            if (n.Top.Count > 40) n.Top = n.Top.OrderByDescending(x => x.Size).Take(40).ToList();
            return n;
        }

        public static Item DirItem(Node n)
        {
            var f = Fs.Facts(n.Path);
            if (f == null || (f.Attr & 0x10) == 0) return null;
            return new Item { Path = n.Path, IsDir = true, Size = n.Size, Gain = n.Size, Mtime = n.Newest, Ctime = f.Ctime, Id = f.Id, Files = n.Files, Print = n.Print.ToString("x16"), MaxPath = n.MaxPath };
        }

        static List<Part> InsideOf(Node n)
        {
            var r = n.Dirs.Select(d => new Part { Name = d.Name, Size = d.Size, Files = d.Files, Path = d.Path }).Concat(n.Top).OrderByDescending(x => x.Size).ToList();
            // Если внутри одна папка-обёртка, показываем её содержимое: так понятнее.
            if (r.Count == 1 && n.Dirs.Count == 1 && n.Top.Count == 0)
                return InsideOf(n.Dirs[0]).Select(x => new Part { Name = n.Dirs[0].Name + "\\" + x.Name, Size = x.Size, Files = x.Files, Path = x.Path }).ToList();
            return r.Take(60).ToList();
        }

        // ---- временные файлы ----

        // Одна карточка на папку: всё, что в ней можно убрать, решается одним свайпом.
        void TempJob()
        {
            if (Fs.List(c.Temp) == null) return;
            var rest = new List<Tuple<Item, Part>>();
            long fresh = DateTime.Now.AddHours(-TempAgeHours).ToFileTime();
            TempWalk(c.Temp, null, 0, fresh, rest);
            if (rest.Sum(x => x.Item1.Size) >= MB) Emit(TempCard(rest, "Временные файлы программ", c.Temp));
        }

        Card TempCard(List<Tuple<Item, Part>> list, string title, string where)
        {
            list = list.OrderByDescending(x => x.Item1.Size).ToList();
            var card = new Card { Kind = Kind.Temp, Title = title, Where = where, Items = list.Select(x => x.Item1).ToList(), Inside = list.Select(x => x.Item2).ToList() };
            card.When = card.Items.Max(x => x.Mtime);
            card.Why = Say.Count(card.Items.Count, "объект", "объекта", "объектов") + ", не менялись " + (card.Items.Count == 1 ? "" : "как минимум ") + Say.Ago(card.When);
            return card;
        }

        // Свежее, чужие git-проекты и папки с ключами обходим, вокруг них забираем остальное.
        void TempWalk(string dir, Node known, int depth, long fresh, List<Tuple<Item, Part>> rest)
        {
            var l = Fs.List(dir);
            if (l == null || Stop) return;
            var mine = new List<Tuple<Item, Part>>();
            foreach (var e in l)
            {
                if (Stop) return;
                if (e.IsLink || e.CloudOnly || Guard.Same(e.Name, ".git")) continue;
                string p = dir + "\\" + e.Name;
                if (!e.IsDir)
                {
                    if (e.Size < (depth == 0 ? 1 : MB) || e.Mtime > fresh || e.System || Guard.IsSecret(e.Name) || p.Length >= BinPathLimit) continue;
                    var it = FileItem(p);
                    if (it == null || it.Ctime > fresh) continue;
                    mine.Add(Tuple.Create(it, new Part { Name = p.Substring(c.Temp.Length + 1), Size = it.Size, Files = 1, Path = p }));
                    continue;
                }
                Node n = known == null ? null : known.Dirs.FirstOrDefault(x => x.Path == p);
                if (n == null) n = Measure(p, Sift.Strict);
                if (n.Size < (depth == 0 ? 1 : MB)) continue;
                bool isRepo = n.HasGit && (Fs.List(p) ?? new List<Ent>()).Any(x => Guard.Same(x.Name, ".git"));
                if (isRepo) { RepoInTemp(p); continue; } // сам проект не трогаем, только его сборки
                if (n.Newest > fresh || n.Blocked(BinPathLimit)) { if (depth < 7) TempWalk(p, n, depth + 1, fresh, rest); continue; }
                if (known != null) n = Measure(p, Sift.Strict); // отпечаток считаем от самой папки, как при проверке перед корзиной
                var di = DirItem(n);
                if (di == null || di.Ctime > fresh) continue;
                mine.Add(Tuple.Create(di, new Part { Name = p.Substring(c.Temp.Length + 1), Size = n.Size, Files = n.Files, Path = p }));
            }
            if (depth > 0 && mine.Sum(x => x.Item1.Size) >= 100 * MB)
            {
                string rel = dir.Substring(c.Temp.Length + 1);
                foreach (var m in mine) m.Item2.Name = m.Item2.Name.Substring(rel.Length + 1);
                Emit(TempCard(mine, (rel.StartsWith(@"claude\", StringComparison.OrdinalIgnoreCase) ? "Временные файлы Claude" : "Временные файлы") + " · " + rel, c.Temp));
            }
            else rest.AddRange(mine);
        }

        void RepoInTemp(string repo)
        {
            var l = Fs.List(repo);
            if (l != null) WalkBuilds(repo, l, repo, repo, 0);
        }

        void WalkBuilds(string dir, List<Ent> l, string repos, string proj, int depth)
        {
            if (Stop || depth > 12) return;
            foreach (var e in l)
            {
                if (!e.IsDir || e.IsLink || e.CloudOnly || Guard.DeniedDir(e.Name)) continue;
                if (Heavy.Contains(e.Name))
                {
                    var card = Build(dir, l, e, Zone.Temp, repos, proj);
                    if (card != null) Emit(card);
                    if (card != null || Guard.Same(e.Name, "node_modules") || e.Name.StartsWith(".")) continue;
                }
                string p = dir + "\\" + e.Name;
                var k = Fs.List(p);
                if (k == null) continue;
                bool nested = k.Any(x => Guard.Same(x.Name, ".git"));
                WalkBuilds(p, k, nested ? repos + "|" + p : repos, proj, depth + 1);
            }
        }

        // ---- кэш ----

        void CacheJob(string dir)
        {
            var n = Measure(dir, Sift.Generated);
            if (n.Size < 20 * MB) return;
            if (n.Blocked(BinPathLimit)) { Hide(dir, n.Size, n.HasSecret ? "внутри есть ключи или пароли" : n.HasGit ? "внутри есть git" : n.MaxPath >= BinPathLimit ? "слишком длинные пути, корзина не примет" : "папка читается не полностью"); return; }
            var di = DirItem(n);
            if (di == null) return;
            string name = n.Name, why = "Кэш программы, скачается заново, когда понадобится";
            if (name.StartsWith("models--") || name.StartsWith("datasets--") || name.StartsWith("spaces--"))
            {
                name = name.Substring(name.IndexOf("--") + 2).Replace("--", "/");
                why = "Скачанная модель ИИ. Понадобится снова: скачается заново через интернет";
            }
            else if (dir.IndexOf(@"\.gradle\", StringComparison.OrdinalIgnoreCase) >= 0) { name = "Gradle: " + n.Name; why = "Кэш сборки Android, скачается заново при следующей сборке"; }
            Emit(new Card { Kind = Kind.Cache, Title = name, Where = Path.GetDirectoryName(dir), When = n.Newest, Items = { di }, Inside = InsideOf(n), Why = why });
        }

        void Hide(string path, long size, string why) { lock (Hidden) Hidden.Add(new HiddenThing { Path = path, Size = size, Why = why }); }

        // ---- node_modules и сборки ----

        static readonly HashSet<string> Heavy = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "node_modules", ".next", ".nuxt", ".svelte-kit", ".turbo", ".parcel-cache", ".angular", ".output", "dist", "build", "out", "target", "obj", "bin", ".gradle", "Library" };

        static bool Has(List<Ent> l, string name) { foreach (var e in l) if (Guard.Same(e.Name, name)) return true; return false; }
        static bool HasExt(List<Ent> l, string ext) { foreach (var e in l) if (!e.IsDir && e.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true; return false; }

        static readonly string[] Locks = { "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "bun.lockb", "npm-shrinkwrap.json" };

        static string FindLock(string dir, string stop)
        {
            for (int i = 0; i < 5 && dir != null; i++)
            {
                foreach (var k in Locks) if (File.Exists(dir + "\\" + k)) return dir + "\\" + k;
                if (stop != null && Guard.Same(dir, stop)) break;
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        // Возвращает карточку, только если папку точно можно собрать заново.
        Card Build(string dir, List<Ent> l, Ent e, Zone zone, string repos, string proj)
        {
            string p = dir + "\\" + e.Name, n = e.Name.ToLowerInvariant();
            string why, proof = null, warn = null, title;
            string pname = Path.GetFileName(proj ?? dir), sub = proj != null && !Guard.Same(proj, dir) ? dir.Substring(proj.Length + 1) : null;
            string project = sub == null ? pname : pname + "\\" + sub;
            bool needIgnored = false;

            if (n == "node_modules")
            {
                if (!Has(l, "package.json")) return null;
                string lk = FindLock(dir, proj);
                if (lk == null && zone == Zone.BuildsOnly) return null;
                proof = lk ?? dir + "\\package.json";
                string tool = lk == null ? "npm install" : lk.EndsWith("yarn.lock") ? "yarn" : lk.EndsWith("pnpm-lock.yaml") ? "pnpm install" : lk.Contains("bun.lock") ? "bun install" : "npm install";
                if (lk == null) warn = "Нет lock-файла: версии библиотек могут поставиться другие.";
                title = "node_modules · " + project; why = "Библиотеки проекта. Вернуть: " + tool;
            }
            else if (n == ".next" || n == ".nuxt" || n == ".svelte-kit" || n == ".turbo" || n == ".parcel-cache" || n == ".angular" || n == ".output")
            {
                if (!Has(l, "package.json")) return null;
                proof = dir + "\\package.json"; title = e.Name + " · " + project; why = "Готовая сборка сайта. Вернуть: npm run build";
            }
            else if (n == "target")
            {
                var inside = Fs.List(p) ?? new List<Ent>();
                if (Has(l, "Cargo.toml") && Has(inside, "CACHEDIR.TAG")) { proof = dir + "\\Cargo.toml"; why = "Сборка Rust. Вернуть: cargo build"; }
                else if (Has(l, "pom.xml") && Has(inside, "classes")) { proof = dir + "\\pom.xml"; why = "Сборка Java. Вернуть: mvn package"; }
                else return null;
                title = "target · " + project;
            }
            else if (n == "obj" || n == "bin")
            {
                if (!HasExt(l, ".csproj")) return null;
                var inside = Fs.List(p) ?? new List<Ent>();
                if (!Has(inside, "Debug") && !Has(inside, "Release") && !Has(inside, "project.assets.json")) return null;
                if (inside.Any(x => !x.IsDir && !x.Name.StartsWith("project.") && x.Name.IndexOf(".csproj", StringComparison.OrdinalIgnoreCase) < 0)) return null;
                proof = dir + "\\" + l.First(x => x.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Name;
                title = e.Name + " · " + project; why = "Сборка .NET. Вернуть: собрать проект";
            }
            else if (n == ".gradle")
            {
                string gf = new[] { "settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts" }.FirstOrDefault(x => Has(l, x));
                if (gf == null) return null;
                proof = dir + "\\" + gf; title = ".gradle · " + project; why = "Кэш сборки Android, создастся заново";
            }
            else if (n == "library")
            {
                if (!Has(l, "Assets") || !Has(l, "ProjectSettings") || !Has(l, "Packages")) return null;
                proof = dir + @"\ProjectSettings\ProjectVersion.txt"; if (!File.Exists(proof)) return null;
                title = "Library · " + project; why = "Кэш Unity. Соберётся сам при открытии проекта, это может занять много времени";
            }
            else // dist, build, out
            {
                string gf = new[] { "build.gradle", "build.gradle.kts" }.FirstOrDefault(x => Has(l, x));
                if (n == "build" && gf != null)
                {
                    if (!Has(Fs.List(p) ?? new List<Ent>(), "intermediates")) return null;
                    proof = dir + "\\" + gf; why = "Сборка Android. Вернуть: собрать проект";
                }
                else
                {
                    // Имя обычное, внутри может быть что угодно: верим только git, где папка указана как ненужная.
                    if (repos == null || !Has(l, "package.json")) return null;
                    string pj; try { pj = File.ReadAllText(dir + "\\package.json"); } catch (Exception) { return null; }
                    if (!Regex.IsMatch(pj, "\"build[^\"]*\"\\s*:")) return null;
                    proof = dir + "\\package.json"; needIgnored = true; why = "Готовая сборка. Вернуть: npm run build";
                }
                title = e.Name + " · " + project;
            }

            var node = Measure(p, SiftFor(Kind.Builds, n));
            if (node.Size < 10 * MB) return null;
            if (node.Blocked(BinPathLimit))
            {
                Hide(p, node.Size, node.HasSecret ? "внутри есть ключи или пароли" : node.HasGit ? "внутри есть git" : node.MaxPath >= BinPathLimit ? "слишком длинные пути, корзина не примет" : "папка читается не полностью");
                return null;
            }
            string root = (repos != null ? repos.Split('|')[0] : proj) ?? dir;
            if (repos != null)
            {
                foreach (var r in repos.Split('|')) if (!g.RepoClean(r, false)) { Hide(p, node.Size, Guard.HasGit ? "в проекте есть правки, которых нет в git" : "git не установлен, не могу проверить правки в проекте"); return null; }
                if (needIgnored && !g.GitIgnored(repos.Split('|').Last(), p)) return null;
            }
            long last = LastWork(root);
            if ((DateTime.Now - DateTime.FromFileTime(last)).TotalDays < ProjectIdleDays) { Hide(p, node.Size, "проект меняли за последнюю неделю"); return null; }

            if (n == "build")
            {
                var apk = FindApk(node);
                if (apk != null) warn = "Внутри готовое приложение " + apk + ". Нужно? Сначала скопируйте его.";
            }
            else if (n != "node_modules" && n != "library" && HasMedia(node)) warn = "Внутри есть видео или архивы. Проверьте, не готовый ли это результат.";
            var it = DirItem(node);
            if (it == null) return null;
            return new Card { Kind = Kind.Builds, Title = title, Where = dir, When = last, Items = { it }, Inside = InsideOf(node), Why = why + ". Проект не меняли " + Say.Ago(last), Warn = warn, Repo = repos, Proof = proof };
        }

        static string FindApk(Node n)
        {
            foreach (var t in n.Top) if (t.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || t.Name.EndsWith(".aab", StringComparison.OrdinalIgnoreCase)) return t.Name;
            foreach (var d in n.Dirs) { var r = FindApk(d); if (r != null) return r; }
            return null;
        }
        static bool HasMedia(Node n)
        {
            foreach (var t in n.Top) { string x = Path.GetExtension(t.Name); if (Videos.Contains(x) || Archives.Contains(x) || Installers.Contains(x)) return true; }
            return n.Dirs.Any(HasMedia);
        }

        // Когда в проекте последний раз менялся свой, а не скачанный или собранный файл.
        long LastWork(string root)
        {
            lock (idle) { long v; if (idle.TryGetValue(root, out v)) return v; }
            long newest = 1; LastWork(root, 0, ref newest);
            lock (idle) idle[root] = newest;
            return newest;
        }
        void LastWork(string dir, int depth, ref long newest)
        {
            if (depth > 14 || Stop) return;
            foreach (var e in Fs.List(dir) ?? new List<Ent>())
            {
                if (e.IsLink) continue;
                if (e.IsDir) { if (!Heavy.Contains(e.Name) && !Guard.DeniedDir(e.Name) && e.Name != "venv" && e.Name != ".venv" && e.Name != "__pycache__") LastWork(dir + "\\" + e.Name, depth + 1, ref newest); }
                else if (e.Mtime > newest) newest = e.Mtime;
            }
        }

        // ---- одинаковые файлы ----

        void DupStage()
        {
            List<List<Item>> groups; List<Card> wait;
            lock (bySize)
            {
                groups = bySize.Values.Where(x => x.Count > 1).OrderByDescending(x => x[0].Size * (x.Count - 1)).ToList();
                wait = held.ToList();
            }
            var inDup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var grp in groups)
            {
                if (Stop) return;
                try
                {
                    var uniq = grp.GroupBy(x => x.Id).Select(x => x.First()).ToList();
                    foreach (var a in uniq.GroupBy(x => Sha(x.Path, true)).Where(x => x.Key != null && x.Count() > 1))
                        foreach (var b in a.GroupBy(x => x.Size <= 3 * 65536 ? a.Key : Sha(x.Path, false)).Where(x => x.Key != null && x.Count() > 1))
                        {
                            var ds = new DupSet { Hash = b.Key, Members = b.ToList() };
                            foreach (var m in ds.Members) inDup.Add(m.Path);
                            var h = Dup; if (h != null) h(ds);
                        }
                }
                catch (Exception ex) { Log.Write("dups: " + ex.Message); }
            }
            foreach (var w in wait) if (!inDup.Contains(w.Items[0].Path)) Emit(w);
        }

        // quick: только начало, середина и конец. Полный отпечаток считается, когда быстрые совпали.
        string Sha(string path, bool quick)
        {
            try
            {
                using (var s = Fs.OpenShared(path)) using (var sha = new SHA256Cng())
                {
                    var buf = new byte[quick ? 65536 : 1 << 20];
                    if (quick && s.Length > 3 * 65536)
                    {
                        foreach (long at in new[] { 0L, s.Length / 2, s.Length - 65536 })
                        {
                            s.Position = at; int got = 0, k;
                            while (got < buf.Length && (k = s.Read(buf, got, buf.Length - got)) > 0) got += k;
                            sha.TransformBlock(buf, 0, got, null, 0);
                        }
                    }
                    else { int k; while ((k = s.Read(buf, 0, buf.Length)) > 0) { if (Stop) return null; sha.TransformBlock(buf, 0, k, null, 0); } }
                    sha.TransformFinalBlock(buf, 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static readonly Regex CopyName = new Regex(@"\(\d+\)|копия|copy", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Какую копию оставить: не из загрузок, без «(1)» в имени, самую старую.
        public static Item BestKeep(IEnumerable<Item> items)
        {
            return items.OrderBy(x => x.Path.IndexOf(@"\Downloads\", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                .ThenBy(x => CopyName.IsMatch(Path.GetFileName(x.Path)) ? 1 : 0).ThenBy(x => Math.Min(x.Ctime, x.Mtime)).ThenBy(x => x.Path.Length).First();
        }
    }

    public static class Log
    {
        public static string File;
        static readonly object gate = new object();
        public static void Write(string s)
        {
            if (File == null) return;
            lock (gate) try
            {
                if (System.IO.File.Exists(File) && new FileInfo(File).Length > 512 * 1024) System.IO.File.Delete(File);
                System.IO.File.AppendAllText(File, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + "\r\n", Encoding.UTF8);
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
