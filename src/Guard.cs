using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Swipe
{
    // Где работать. Для проверки весь «диск» подменяется пробной папкой.
    public sealed class Config
    {
        public string Root, Profile, Temp, DataDir, HoldDir;
        public string[] BuildsOnly;
        public string[] Cloud;
        public bool Test;
        public long BinCapacity = -1; // -1: спросить у Windows

        public static Config Real(string exeDir)
        {
            var c = new Config();
            c.Root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\');
            c.Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            c.Temp = Fs.Expand(Path.GetTempPath());
            string usual = Path.Combine(c.Profile, @"AppData\Local\Temp");
            if (!string.Equals(c.Temp, usual, StringComparison.OrdinalIgnoreCase)) c.Temp = usual;
            var cl = new List<string>();
            foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string p = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(p)) cl.Add(p.TrimEnd('\\'));
            }
            foreach (var e in Fs.List(c.Profile) ?? new List<Ent>())
                if (e.IsDir && CloudNames.Any(n => e.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase))) cl.Add(c.Profile + "\\" + e.Name);
            c.Cloud = cl.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            // Папка data рядом с программой: портативная версия. Нет её или в неё нельзя писать: память живёт в профиле.
            string near = Path.Combine(exeDir, "data"), local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Swipe");
            c.DataDir = Writable(near) ? near : local;
            // Страховочное имя файла возможно только на том же диске, поэтому с флешки оно хранится в профиле.
            c.HoldDir = Path.Combine(Guard.Same(Path.GetPathRoot(c.DataDir), c.Root + "\\") ? c.DataDir : local, "hold");

            c.BuildsOnly = WorkNames.Select(n => c.Root + "\\" + n).Concat(WorkNames.Select(n => c.Profile + "\\" + n)).Concat(ReadProtected(c.ProtectedFile)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return c;
        }

        static readonly string[] CloudNames = { "OneDrive", "iCloudDrive", "Dropbox", "Google Drive", "GoogleDrive", "Мой диск", "My Drive", "YandexDisk", "Yandex.Disk", "Яндекс.Диск", "MEGA", "Nextcloud", "ownCloud", "Облако Mail", "Cloud Mail" };
        // Обычные названия папок с работой. Свои добавляют в protected.txt.
        static readonly string[] WorkNames = { "Projects", "Проекты", "Dev", "Code", "Repos", "Git", "Source", "Src" };

        static bool Writable(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            string f = Path.Combine(dir, "write-" + Guid.NewGuid().ToString("N"));
            try { File.WriteAllText(f, ""); File.Delete(f); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // ---- папки, которые назвал сам человек ----

        public string ProtectedFile { get { return Path.Combine(DataDir, "protected.txt"); } }

        public const string ProtectedHelp = "# Папки, из которых Swipe предлагает только node_modules и сборки, а остальное не трогает.\r\n# По одной на строку, полный путь. Изменения действуют после перезапуска Swipe.\r\n";

        public void EnsureProtected()
        {
            try { if (!File.Exists(ProtectedFile)) File.WriteAllText(ProtectedFile, ProtectedHelp, new System.Text.UTF8Encoding(true)); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public static List<string> ReadProtected(string file)
        {
            var r = new List<string>();
            if (!File.Exists(file)) return r;
            foreach (var line in File.ReadAllLines(file))
            {
                string s = Environment.ExpandEnvironmentVariables(line.Trim().Trim('"').Trim());
                if (s.Length == 0 || s[0] == '#') continue;
                try { if (Path.IsPathRooted(s)) r.Add(Fs.Expand(Path.GetFullPath(s))); }
                catch (Exception ex) { Log.Write("protected: " + line + " | " + ex.Message); }
            }
            return r;
        }

        public static Config Probe(string root)
        {
            var c = new Config();
            c.Test = true;
            c.Root = Path.GetFullPath(root).TrimEnd('\\');
            c.Profile = c.Root + @"\Users\me";
            c.Temp = c.Profile + @"\AppData\Local\Temp";
            c.BuildsOnly = new[] { c.Root + @"\Projects", c.Profile + @"\Studio work", c.Profile + @"\Lab" };
            c.Cloud = new[] { c.Profile + @"\OneDrive" };
            c.DataDir = c.Root + "-data";
            c.HoldDir = c.DataDir + @"\hold";
            return c;
        }
    }

    public enum Zone { Denied, Content, Outer, Temp, Cache, BuildsOnly }

    // Все запреты в одном месте. Проверяются и при поиске, и ещё раз прямо перед корзиной.
    public sealed class Guard
    {
        public readonly Config C;
        readonly Dictionary<string, bool> git = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static string gitExe;

        public Guard(Config c) { C = c; }

        static HashSet<string> Set(params string[] a) { return new HashSet<string>(a, StringComparer.OrdinalIgnoreCase); }

        // Папки верхнего уровня диска: система, программы и наборы разработчика.
        static readonly HashSet<string> SystemTop = Set("Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin",
            "System Volume Information", "Recovery", "PerfLogs", "inetpub", "Documents and Settings", "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "$SysReset",
            "MSOCache", "Config.Msi", "Boot", "EFI", "Intel", "AMD", "NVIDIA", "Drivers", "OneDriveTemp", "DGLogs", "ESD", "OEM", "Windows10Upgrade", "WinREAgent", "Program Files (Arm)", "WindowsApps", "WpSystem",
            "Dell", "HP", "SWSetup", "Lenovo", "ASUS", "eSupport", "Acer", "MSI", "Samsung", "Huawei",
            "Android", "Unity", "tizen-studio", "tizen-studio-data", "platform-tools", "pinokio", "msys64", "msys32", "cygwin64", "cygwin", "mingw64", "xampp", "wamp", "wamp64", "laragon", "OSPanel", "OpenServer", "Qt", "Go", "tools", "texlive", "vcpkg",
            "Games", "Игры", "XboxGames", "SteamLibrary", "Steam", "Riot Games", "Epic Games", "GOG Games", "EA Games", "Origin Games", "Ubisoft", "Battle.net", "World_of_Tanks", "Wargaming.net", "VK Play", "VKPlay", "GamesMailRu");

        static readonly HashSet<string> ProfileDenied = Set("AppData", "Saved Games", "Searches", "Links", "Favorites", "Contacts", "SamsungCertificate",
            "Apple", "scoop", "Application Data", "Local Settings", "Cookies", "NetHood", "PrintHood", "Recent", "SendTo", "Templates");

        // Эти папки не открываются нигде.
        static readonly HashSet<string> DirDenied = Set(".git", ".svn", ".hg", ".jj", ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".password-store",
            "EBWebView", "$RECYCLE.BIN", "System Volume Information");

        static readonly HashSet<string> SecretExt = Set(".pem", ".key", ".pfx", ".p12", ".p8", ".ppk", ".jks", ".keystore", ".bks", ".kdbx", ".kdb", ".asc", ".gpg", ".pgp",
            ".ovpn", ".cer", ".crt", ".der", ".csr", ".snk", ".mobileprovision", ".keytab", ".age", ".psafe3", ".wallet", ".env", ".1pux", ".rdp");

        static readonly HashSet<string> SecretName = Set(".npmrc", ".netrc", "_netrc", ".pypirc", ".git-credentials", ".htpasswd", "wallet.dat", "credentials", "auth.json", "token", "local.properties");
        static readonly HashSet<string> PublicCerts = Set("cacert.pem", "roots.pem", "ca-bundle.crt", "ca-certificates.crt");

        static readonly Regex SecretWord = new Regex(
            @"passw(or)?d|парол|secret|секрет|credential|recovery[-_ ]?(code|key)|backup[-_ ]?code|резервн\w*[-_ ]код|seed[-_ ]?phrase|mnemonic|service[-_ ]?account|api[-_ ]?keys?|private[-_ ]?key|(^|[^a-z])tokens?([^a-z]|$)|(^|[^а-яё])ключи?([^а-яё]|$)|^id_(rsa|dsa|ecdsa|ed25519)|(^|[^a-z0-9])2fa([^a-z0-9]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly HashSet<string> TextExt = Set(".txt", ".md", ".json", ".csv", ".xls", ".xlsx", ".doc", ".docx", ".pdf", ".rtf", ".odt", ".yaml", ".yml", ".ini", ".cfg", ".conf", ".toml", ".html", ".png", ".jpg", ".jpeg");

        public static bool IsSecret(string name) { return IsSecret(name, false); }

        // generated: внутри сборок и кэша слово «token» в имени файла с кодом ничего не значит, смотрим только на документы.
        public static bool IsSecret(string name, bool generated)
        {
            if (PublicCerts.Contains(name)) return false;
            if (name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) && (name.Length == 4 || name[4] == '.' || name[4] == '-' || name[4] == '_')) return true;
            if (SecretName.Contains(name)) return true;
            int dot = name.LastIndexOf('.');
            if (dot >= 0 && SecretExt.Contains(name.Substring(dot))) return true;
            if (generated && dot > 0 && !TextExt.Contains(name.Substring(dot))) return false;
            return SecretWord.IsMatch(name);
        }

        public static bool DeniedDir(string name) { return DirDenied.Contains(name); }

        public static bool Under(string p, string parent)
        {
            return p.Length > parent.Length && p[parent.Length] == '\\' && p.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }
        public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public Zone ZoneOf(string p)
        {
            if (p.IndexOf('/') >= 0 || p.Contains(@"\..") || !Under(p, C.Root)) return Zone.Denied;
            string[] parts = p.Substring(C.Root.Length + 1).Split('\\');
            foreach (var x in parts) if (DirDenied.Contains(x)) return Zone.Denied;
            Zone z = Base(p, parts);
            // Названная папка только сужает права: закрытое она открыть не может, даже если в файле указан весь диск или профиль.
            foreach (var b in C.BuildsOnly)
                if (Under(p, b) ? z == Zone.Content || z == Zone.Outer : Same(p, b) && (z == Zone.Content || (parts.Length == 1 && !Same(parts[0], "Users") && !SystemTop.Contains(parts[0])))) return Zone.BuildsOnly;
            return z;
        }

        Zone Base(string p, string[] parts)
        {
            if (Under(p, C.Temp)) return Zone.Temp;
            if (Same(p, C.Profile)) return Zone.Content;
            if (Under(p, C.Profile))
            {
                string[] q = p.Substring(C.Profile.Length + 1).Split('\\');
                if (ProfileDenied.Contains(q[0])) return Zone.Denied;
                if (q[0].StartsWith(".")) return CacheUnit(q) ? Zone.Cache : Zone.Denied;
                return Zone.Content;
            }
            if (Same(parts[0], "Users") || SystemTop.Contains(parts[0])) return Zone.Denied;
            return parts.Length < 2 ? Zone.Denied : Zone.Outer; // файлы прямо в корне диска не трогаем
        }

        // Кэши вне AppData, которые программы скачивают или собирают заново.
        static bool CacheUnit(string[] q)
        {
            if (q.Length == 4 && Same(q[0], ".cache") && Same(q[1], "huggingface") && Same(q[2], "hub"))
                return q[3].StartsWith("models--") || q[3].StartsWith("datasets--") || q[3].StartsWith("spaces--");
            if (q.Length == 2 && Same(q[0], ".cache") && !Same(q[1], "huggingface")) return true;
            if (q.Length == 2 && Same(q[0], ".gradle") && Same(q[1], "caches")) return true;
            if (q.Length == 3 && Same(q[0], ".gradle") && Same(q[1], "wrapper") && Same(q[2], "dists")) return true;
            if (q.Length == 2 && Same(q[0], ".npm") && Same(q[1], "_cacache")) return true;
            if (q.Length == 2 && Same(q[0], ".nuget") && Same(q[1], "packages")) return true;
            return false;
        }

        public IEnumerable<string> CacheUnits()
        {
            foreach (var root in new[] { @".cache", @".cache\huggingface\hub", @".gradle", @".gradle\wrapper", ".npm", ".nuget" })
            {
                string d = C.Profile + "\\" + root;
                var l = Fs.List(d);
                if (l == null) continue;
                foreach (var e in l)
                    if (e.IsDir && !e.IsLink && ZoneOf(d + "\\" + e.Name) == Zone.Cache) yield return d + "\\" + e.Name;
            }
        }

        public bool InCloud(string p) { foreach (var c in C.Cloud) if (Under(p, c)) return true; return false; }

        // ---- git ----

        static string GitExe()
        {
            if (gitExe != null) return gitExe;
            var dirs = new List<string>();
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\cmd"));
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (var d in dirs)
            {
                try { string f = Path.Combine(d.Trim('"', ' '), "git.exe"); if (Path.IsPathRooted(f) && File.Exists(f)) return gitExe = f; }
                catch (ArgumentException) { }
            }
            return gitExe = "";
        }

        static int Git(string dir, string args, out string output)
        {
            output = "";
            if (GitExe() == "") return -1;
            var si = new ProcessStartInfo(GitExe(), "-c core.fsmonitor=false -c core.hooksPath=NUL -C \"" + dir + "\" " + args);
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true;
            si.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0"; // только читать, индекс не обновлять
            si.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            try
            {
                using (var p = Process.Start(si))
                {
                    p.ErrorDataReceived += delegate { };
                    p.BeginErrorReadLine();
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(20000)) { try { p.Kill(); } catch (Exception) { } return -2; }
                    output = read.Result;
                    return p.ExitCode;
                }
            }
            catch (Exception) { return -3; }
        }

        // Чисто только если git ответил и правок нет. Любая ошибка считается правками.
        public static bool HasGit { get { return GitExe() != ""; } }
        public bool RepoClean(string repo, bool fresh)
        {
            lock (git) { bool v; if (!fresh && git.TryGetValue(repo, out v)) return v; }
            string o;
            bool clean = Git(repo, "status --porcelain --untracked-files=normal", out o) == 0 && o.Trim().Length == 0;
            lock (git) git[repo] = clean;
            return clean;
        }

        // Папка целиком вне git: указана в .gitignore и ни один файл внутри не отслеживается.
        public bool GitIgnored(string repo, string dir)
        {
            string o;
            if (Git(repo, "check-ignore -q -- \"" + dir + "\"", out o) != 0) return false;
            return Git(repo, "ls-files -- \"" + dir + "\"", out o) == 0 && o.Trim().Length == 0;
        }
    }
}
