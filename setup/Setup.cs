// Установщик Swipe. Ставит в профиль пользователя, права администратора не нужны, ничего не скачивает.
// Без окон: Swipe-Setup.exe /S [/nodesktop], удаление: Uninstall.exe /S [/keepdata]. Код 0: получилось.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Установка Swipe")]
[assembly: AssemblyProduct("Swipe")]
[assembly: AssemblyDescription("Установка Swipe")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace SwipeSetup
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int len, IntPtr data, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int len);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int len);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int len);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetHotkey(out short k);
        void SetHotkey(short k);
        void GetShowCmd(out int c);
        void SetShowCmd(int c);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int len, out int i);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r);
        void Resolve(IntPtr h, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
    }

    static class Work
    {
        static string Folder(Environment.SpecialFolder f) { return Environment.GetFolderPath(f); }
        static readonly string Local = Folder(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Dir = Path.Combine(Local, @"Programs\Swipe"), Exe = Path.Combine(Dir, "Swipe.exe"), Remover = Path.Combine(Dir, "Uninstall.exe"), Data = Path.Combine(Local, "Swipe");
        static readonly string Desk = Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "Swipe.lnk"), Menu = Path.Combine(Folder(Environment.SpecialFolder.Programs), "Swipe.lnk");
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Swipe";
        public static readonly string Self = Assembly.GetExecutingAssembly().Location;
        public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
        public static bool Installed { get { return File.Exists(Exe); } }
        public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static void Install(bool desktop)
        {
            CloseRunning();
            Directory.CreateDirectory(Dir);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Swipe.exe")) using (var m = new MemoryStream()) { s.CopyTo(m); Put(Exe, m.ToArray()); }
            if (!Same(Self, Remover)) Put(Remover, File.ReadAllBytes(Self));

            // Ярлык мог вести на портативную копию: переносим её решения и защищённые папки. Ярлык чужой программы не трогаем.
            string old = Target(Desk); bool ours = old == null || Same(Path.GetFileName(old), "Swipe.exe");
            if (old != null && ours && !Same(old, Exe)) Bring(Path.Combine(Path.GetDirectoryName(old), "data"));
            Link(Menu);
            if (desktop && ours) Link(Desk);

            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                k.SetValue("DisplayName", "Swipe"); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "SardorTheBest");
                k.SetValue("DisplayIcon", Exe); k.SetValue("InstallLocation", Dir); k.SetValue("URLInfoAbout", "https://github.com/SardorTheBest/swipe");
                k.SetValue("UninstallString", "\"" + Remover + "\""); k.SetValue("QuietUninstallString", "\"" + Remover + "\" /S");
                k.SetValue("EstimatedSize", (int)((new FileInfo(Exe).Length + new FileInfo(Remover).Length) / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public static void Remove(bool data)
        {
            CloseRunning();
            foreach (var l in new[] { Desk, Menu }) if (Same(Target(l) ?? "", Exe)) File.Delete(l);
            if (File.Exists(Exe)) File.Delete(Exe);
            if (data && Directory.Exists(Data))
            {
                // Только свои файлы по именам. В hold после сбоя может лежать единственное имя чужого файла, поэтому непустую папку не трогаем.
                foreach (var n in new[] { "kept.txt", "list.json", "log.txt", "protected.txt", "kept.txt.new", "list.json.new" }) File.Delete(Path.Combine(Data, n));
                foreach (var d in new[] { Path.Combine(Data, "hold"), Data }) if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        }

        // Программа не может стереть сама себя, пока работает: последний файл и пустую папку убирает cmd секундой позже.
        public static void RemoveSelf()
        {
            if (!Same(Self, Remover)) { try { File.Delete(Remover); Directory.Delete(Dir); } catch (IOException) { } catch (UnauthorizedAccessException) { } return; }
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & del /f /q \"" + Remover + "\" & rmdir \"" + Dir + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
        }

        static void Put(string path, byte[] body) { string t = path + ".new"; File.WriteAllBytes(t, body); if (File.Exists(path)) File.Delete(path); File.Move(t, path); }

        static void Bring(string from)
        {
            if (!Directory.Exists(from)) return;
            Directory.CreateDirectory(Data);
            foreach (var n in new[] { "kept.txt", "protected.txt" }) { string a = Path.Combine(from, n), b = Path.Combine(Data, n); if (File.Exists(a) && !File.Exists(b)) File.Copy(a, b); }
        }

        static void CloseRunning()
        {
            foreach (var p in Process.GetProcessesByName("Swipe"))
            {
                try { if (!Same(p.MainModule.FileName, Exe)) continue; } catch (Exception) { continue; }
                p.CloseMainWindow();
                if (!p.WaitForExit(6000)) throw new IOException("Swipe сейчас открыт. Закройте его и попробуйте ещё раз.");
            }
        }

        static void Link(string file)
        {
            var l = (IShellLinkW)new ShellLink();
            l.SetPath(Exe); l.SetWorkingDirectory(Dir); l.SetIconLocation(Exe, 0); l.SetDescription("Разбор файлов свайпами");
            ((IPersistFile)l).Save(file, true); Marshal.FinalReleaseComObject(l);
        }

        static string Target(string file)
        {
            if (!File.Exists(file)) return null;
            try
            {
                var l = (IShellLinkW)new ShellLink(); ((IPersistFile)l).Load(file, 0);
                var sb = new StringBuilder(1024); l.GetPath(sb, sb.Capacity, IntPtr.Zero, 4); Marshal.FinalReleaseComObject(l);
                return sb.Length == 0 ? "" : sb.ToString();
            }
            catch (Exception) { return ""; }
        }
    }

    sealed class SetupWindow : Window
    {
        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        readonly Grid root; readonly Button yes, no; readonly TextBlock title, text, path; readonly CheckBox opt; Action act; bool busy;
        static Brush Hex(string s) { return (Brush)new BrushConverter().ConvertFromString(s); }

        public SetupWindow(bool remove)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream("setup.xaml")) root = (Grid)XamlReader.Load(s);
            using (var s = asm.GetManifestResourceStream("swipe.ico")) { var d = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); Icon = d.Frames[0]; ((Image)root.FindName("Pic")).Source = d.Frames.OrderByDescending(f => f.PixelWidth).First(); }
            yes = (Button)root.FindName("Yes"); no = (Button)root.FindName("No"); title = (TextBlock)root.FindName("Title"); text = (TextBlock)root.FindName("Text"); path = (TextBlock)root.FindName("Path"); opt = (CheckBox)root.FindName("Opt");
            Content = root; Background = root.Background; Title = remove ? "Удаление Swipe" : "Установка Swipe"; Width = 540; Height = 350; ResizeMode = ResizeMode.CanMinimize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SourceInitialized += delegate { var h = new WindowInteropHelper(this).Handle; int on = 1, col = 0x001A1814; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref col, 4); };
            yes.Click += delegate { if (act != null) act(); }; no.Click += delegate { Close(); };
            Closing += delegate(object o, System.ComponentModel.CancelEventArgs e) { e.Cancel = busy; };
            Loaded += delegate { yes.Focus(); };

            if (remove)
            {
                Say("Удалить Swipe?", "Файлы, которые вы отправили в корзину, останутся в ней.", null, "Удалить", "#B23A2A");
                opt.Content = "Забыть и мои решения «Оставить»";
                act = () => Do("Удаляю…", () => Work.Remove(opt_), () => { Say("Swipe удалён", "", null, "Закрыть", "#2A3236"); no.Visibility = opt.Visibility = Visibility.Collapsed; Program.Clean = true; act = Close; });
            }
            else
            {
                bool again = Work.Installed;
                Say((again ? "Обновить Swipe" : "Установить Swipe") + " " + Work.Version, "Помогает освободить место на диске: показывает файлы по одному, вы решаете свайпом. Удалённое уходит в корзину Windows.", Work.Dir + "\nПрава администратора не нужны.", again ? "Обновить" : "Установить", "#1C6F66");
                opt.Content = "Ярлык на рабочем столе";
                act = () => Do("Устанавливаю…", () => Work.Install(opt_), () => { Say("Готово", "Swipe есть в меню «Пуск»" + (opt_ ? " и на рабочем столе." : "."), null, "Открыть Swipe", "#1C6F66"); opt.Visibility = Visibility.Collapsed; no.Content = "Закрыть"; act = () => { Process.Start(Work.Exe); Close(); }; });
            }
        }

        bool opt_;
        void Say(string t, string s, string p, string ok, string color) { title.Text = t; text.Text = s; path.Text = p ?? ""; path.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible; yes.Content = ok; yes.Background = Hex(color); }

        void Do(string label, Action job, Action done)
        {
            opt_ = opt.IsChecked == true; busy = true; yes.IsEnabled = no.IsEnabled = opt.IsEnabled = false; string was = title.Text; title.Text = label;
            var t = new Thread(() =>
            {
                string err = null; try { job(); } catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    busy = false; yes.IsEnabled = no.IsEnabled = opt.IsEnabled = true;
                    if (err == null) { done(); yes.Focus(); return; }
                    title.Text = was; path.Visibility = Visibility.Visible; path.Text = "Не получилось: " + err; path.Foreground = Hex("#EDB64F"); yes.Content = "Попробовать снова";
                }));
            });
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }
    }

    static class Program
    {
        public static bool Clean;

        [STAThread]
        static int Main(string[] a)
        {
            Func<string, bool> has = x => a.Any(y => Work.Same(y, x));
            bool remove = has("/uninstall") || Work.Same(Work.Self, Work.Remover), quiet = has("/S");
            try
            {
                if (quiet) { if (remove) { Work.Remove(!has("/keepdata")); Clean = true; } else Work.Install(!has("/nodesktop")); }
                else
                {
                    RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // на части видеокарт Intel аппаратная отрисовка даёт белое окно
                    new Application().Run(new SetupWindow(remove));
                }
                if (Clean) Work.RemoveSelf();
                return 0;
            }
            catch (Exception ex)
            {
                if (quiet) File.WriteAllText(Path.Combine(Path.GetTempPath(), "Swipe-Setup.log"), ex.ToString());
                else MessageBox.Show(ex.Message, "Swipe", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
