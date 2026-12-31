using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Swipe
{
    public sealed class MainWindow : Window
    {
        readonly Config cfg; readonly string disk; readonly Guard guard; readonly Bin bin; readonly Store store;
        public readonly Session S; readonly Scanner scan; readonly Previewer previews = new Previewer();
        readonly Grid root;
        readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        static readonly Brush Muted = Hex("#9FADB0"), Ink = Hex("#EEF2F1"), Coral = Hex("#FF6B57"), Teal = Hex("#22C3B0"), Amber = Hex("#EDB64F"), Line = Hex("#2C3539");
        static readonly FontFamily Num = new FontFamily("Bahnschrift"), Glyphs = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static Brush Hex(string s) { var b = (Brush)new BrushConverter().ConvertFromString(s); b.Freeze(); return b; }

        T F<T>(string n) where T : class { return (T)root.FindName(n); }
        TextBlock T(string n) { return F<TextBlock>(n); }
        Button B(string n) { return F<Button>(n); }

        readonly Grid card, stage, previewHost, deck, review, modal;
        readonly ScaleTransform zoom; readonly RotateTransform turn; readonly TranslateTransform move;
        readonly Border tint, behind; readonly TextBlock tintWord;
        List<Outcome> last = new List<Outcome>(); readonly List<Outcome> binned = new List<Outcome>();
        bool busy; MediaElement player; Card shown;

        public MainWindow(Config c)
        {
            cfg = c; disk = Bin.Drive(c.Root); guard = new Guard(c); bin = new Bin(c, guard); store = new Store(c.DataDir); c.EnsureProtected();
            Log.File = Path.Combine(c.DataDir, "log.txt");
            bin.Recover();
            S = new Session(store, () => bin.Capacity());
            scan = new Scanner(c, guard);

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml")) root = (Grid)XamlReader.Load(s);
            Title = c.Test ? "Swipe — пробная папка" : "Swipe"; Background = root.Background; Content = root;
            Width = 1120; Height = 780; MinWidth = 900; MinHeight = 620; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var wa = SystemParameters.WorkArea; if (Height > wa.Height) Height = wa.Height; if (Width > wa.Width) Width = wa.Width;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("swipe.ico")) if (s != null) Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            Application.Current.Resources[typeof(ToolTip)] = root.Resources["Tip"];
            Tip(T("CTitle")); card = F<Grid>("Card"); stage = F<Grid>("Stage"); previewHost = F<Grid>("PreviewHost"); deck = F<Grid>("Deck"); review = F<Grid>("Review"); modal = F<Grid>("Modal");
            tint = F<Border>("Tint"); behind = F<Border>("Behind"); tintWord = T("TintWord"); 
            var tg = (TransformGroup)card.RenderTransform; zoom = (ScaleTransform)tg.Children[0]; turn = (RotateTransform)tg.Children[1]; move = (TranslateTransform)tg.Children[2];

            B("BDel").Click += delegate { Key_(Move.Delete); }; B("BKeep").Click += delegate { Key_(Move.Keep); }; B("BLater").Click += delegate { Key_(Move.Later); };
            B("UndoBtn").Click += delegate { Undo(); }; B("ToList").Click += delegate { OpenReview(); }; B("RBack").Click += delegate { CloseReview(); };
            B("CWhere").Click += delegate { if (S.Current != null) Reveal(S.Current); };
            B("MNo").Click += delegate { CloseModal(); };
            foreach (var n in new[] { "BDel", "BKeep", "BLater", "UndoBtn", "ToList", "CWhere" }) B(n).Focusable = n == "ToList" || n == "CWhere";

            card.MouseLeftButtonDown += Down; card.MouseMove += Drag; card.MouseLeftButtonUp += Up; card.LostMouseCapture += delegate { if (dragging) Release(false); };
            PreviewKeyDown += Keys;
            SourceInitialized += delegate { DarkTitle(); HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Wheel); };

            scan.Found += x => Dispatcher.BeginInvoke(new Action(delegate { if (!opened) { early.Add(x); return; } S.Add(x); if (shown == null && S.Current != null) Show_(0); else Later_(); }));
            scan.Dup += x => Dispatcher.BeginInvoke(new Action(delegate { Open(); S.Add(x); Twins(); Later_(); }));
            scan.Finished += () => Dispatcher.BeginInvoke(new Action(delegate { Open(); Refresh(); if (S.Current == null) Show_(0); }));
            tick.Tick += delegate { ScanLine(); if (dirty) { dirty = false; Refresh(); } };
            Loaded += delegate
            {
                Refresh(); Show_(0); tick.Start(); scan.Start();
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) }; t.Tick += delegate { t.Stop(); Open(); }; t.Start();
            };
            Closing += delegate(object o, System.ComponentModel.CancelEventArgs e) { if (busy) { e.Cancel = true; return; } scan.Stop = true; StopPlayer(); };
        }

        bool dirty; void Later_() { dirty = true; }

        // Полторы секунды копим находки, чтобы первой показать самую крупную, а не первую попавшуюся.
        readonly List<Card> early = new List<Card>(); bool opened;
        void Open()
        {
            if (opened) return; opened = true;
            foreach (var c in early.OrderByDescending(x => x.Gain)) S.Add(c);
            early.Clear(); Refresh(); if (S.Current != null) Show_(0);
        }

        // Копии нашлись, пока файл уже на экране: карточку не подменяем, но говорим о них.
        void Twins()
        {
            var c = S.Current; if (c == null || c.Hash != null || c.Group) return;
            var d = S.TwinsOf(c); if (d == 0) return;
            T("CWarn").Text = "Есть ещё " + Say.Count(d, "точная копия", "точные копии", "точных копий") + ", покажу следом"; T("CWarn").Visibility = Visibility.Visible;
        }

        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        void DarkTitle()
        {
            var h = new WindowInteropHelper(this).Handle; int on = 1, col = 0x001A1814;
            DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref col, 4);
        }

        // ---- верхняя строка ----

        void ScanLine()
        {
            T("ScanText").Text = scan.Done ? "" : scan.Stage + " · проверено " + Say.FilesN(scan.Seen);
        }

        void Refresh()
        {
            long sel = S.Selected;
            string[] p = Say.Size(sel).Split(' ');
            T("SelNum").Text = p[0]; T("SelUnit").Text = sel == 0 ? "ГБ" : p[1];
            T("SelNum").Foreground = sel > 0 ? Coral : Ink;
            int n = S.ToBin.Sum(c => c.Items.Count);
            B("ToList").Content = n == 0 ? "Список" : "Список · " + n;
            B("UndoBtn").Visibility = S.CanUndo ? Visibility.Visible : Visibility.Hidden;
            T("Note").Text = S.Notice ?? "";

            try
            {
                var d = new DriveInfo(disk); long total = d.TotalSize, free = d.AvailableFreeSpace, bb, bc; Bin.Query(disk, out bb, out bc);
                var cols = F<Grid>("DiskBar").ColumnDefinitions;
                cols[0].Width = new GridLength(Math.Max(0, total - free - sel), GridUnitType.Star); cols[1].Width = new GridLength(sel, GridUnitType.Star); cols[2].Width = new GridLength(free, GridUnitType.Star);
                long fit = bin.FreeInBin();
                string t = "Свободно " + Say.Size(free) + " из " + Say.Size(total);
                if (sel > 0) t += ". После очистки корзины станет " + Say.Size(free + sel + bb);
                T("DiskText").Text = t; T("DiskText").Foreground = Muted;
                if (sel > fit && sel > 0) { T("DiskText").Text = "За один раз в корзину войдёт " + Say.Size(fit) + ". Остальное подождёт в списке, пока вы её не очистите."; T("DiskText").Foreground = Amber; }
            }
            catch (IOException) { }
            Filters();
        }

        static readonly string[] KindNames = { "Большие", "Копии", "Загрузки и установщики", "Временные", "Сборки", "Кэш" };

        void Filters()
        {
            var box = F<StackPanel>("Filters"); box.Children.Clear();
            var all = S.Queue.ToList(); if (S.Current != null) all.Add(S.Current);
            Action<string, Kind?, long> add = (name, k, sum) =>
            {
                bool on = S.Filter == k;
                var tb = new TextBlock { FontSize = 14 };
                tb.Inlines.Add(new Run(name) { Foreground = on ? Ink : Muted, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal });
                tb.Inlines.Add(new Run("  " + Say.Size(sum)) { Foreground = Muted, FontSize = 12.5 });
                var b = new Button { Style = (Style)root.Resources["LinkBtn"], Focusable = false, Margin = new Thickness(0, 0, 24, 0), Content = new Border { BorderBrush = on ? Ink : Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(0, 2, 0, 5), Child = tb } };
                System.Windows.Automation.AutomationProperties.SetName(b, "Показать: " + name);
                b.Click += delegate { if (busy) return; FinishFly(); S.SetFilter(k); Refresh(); Show_(0); };
                box.Children.Add(b);
            };
            if (all.Count == 0) return;
            add("Всё", null, all.Sum(c => c.Gain));
            foreach (Kind k in Enum.GetValues(typeof(Kind))) { var g = all.Where(c => c.Kind == k).ToList(); if (g.Count > 0) add(KindNames[(int)k], k, g.Sum(c => c.Gain)); }
        }

        // ---- карточка ----

        // from: откуда въезжает карточка. 0: проявляется на месте, -1 слева, 1 справа, 2 сверху.
        void Show_(int from)
        {
            StopPlayer();
            while (S.Current != null && !Fresh(S.Current)) { S.Next(); }
            var c = S.Current; shown = c;
            card.Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
            behind.Visibility = c != null && S.Peek() != null ? Visibility.Visible : Visibility.Collapsed;
            F<StackPanel>("Moves").Visibility = card.Visibility;
            Tint(0, 0);
            if (c == null) { ShowEmpty(); return; }
            F<StackPanel>("Empty").Visibility = Visibility.Collapsed;

            T("CTitle").Text = c.Title;
            T("CWhy").Text = c.Why;
            T("CWarn").Text = c.Warn ?? ""; T("CWarn").Visibility = c.Warn == null ? Visibility.Collapsed : Visibility.Visible;
            var where = new TextBlock { Text = c.Hash != null ? "Остаётся в " + c.Where : c.Where, TextTrimming = TextTrimming.CharacterEllipsis }; Tip(where);
            B("CWhere").Content = where; System.Windows.Automation.AutomationProperties.SetName(B("CWhere"), "Показать в Проводнике");
            T("CSize").Text = Say.Size(c.Gain); T("CDate").Text = "Изменён " + Say.Date(c.When);
            if (c.Kind == Kind.Builds) T("CDate").Text = "Проект: " + Say.Date(c.When);
            else if (c.Group && c.Hash == null) T("CDate").Text = "Изменено " + Say.Date(c.When);
            T("CFacts").Text = "";
            Twins(); Body(c);

            Stop(move, TranslateTransform.XProperty, from == -1 ? -stage.ActualWidth : from == 1 ? stage.ActualWidth : 0);
            Stop(move, TranslateTransform.YProperty, from == 2 ? -stage.ActualHeight : 0);
            Stop(turn, RotateTransform.AngleProperty, from == -1 ? -14 : from == 1 ? 14 : 0);
            if (from != 0) Home();
            else { Go(zoom, ScaleTransform.ScaleXProperty, 0.965, 1, 170, null); Go(zoom, ScaleTransform.ScaleYProperty, 0.965, 1, 170, null); }

            var next = S.Peek();
            if (next != null && !next.Group) previews.Get(next.Items[0], () => S.Peek() == next, delegate { });
        }

        // Снимок одиночного файла берём в момент показа: с ним и сверимся перед корзиной.
        bool Fresh(Card c)
        {
            if (c.Group) return c.Items.Any(i => Fs.Exists(i.Path));
            var now = Scanner.FileItem(c.Items[0].Path);
            if (now == null) return false;
            c.Items[0] = now; c.When = now.Mtime;
            return true;
        }

        void Body(Card c)
        {
            previewHost.Children.Clear();
            if (c.Group) { GroupBody(c); return; }
            var it = c.Items[0];
            var v = previews.Ready(it);
            if (v != null) { Paint(c, v); return; }
            previewHost.Children.Add(Center(new TextBlock { Text = "Открываю просмотр…", Foreground = Muted }));
            previews.Get(it, () => S.Current == c, x => Dispatcher.BeginInvoke(new Action(delegate { if (S.Current == c && shown == c) Paint(c, x); })));
        }

        static FrameworkElement Center(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; e.VerticalAlignment = VerticalAlignment.Center; return e; }

        void Paint(Card c, View v)
        {
            previewHost.Children.Clear();
            T("CFacts").Text = v.Facts ?? "";
            switch (v.Look)
            {
                case Look.Picture: previewHost.Children.Add(new Pic(v.Image, false)); break;
                case Look.Video:
                case Look.Sound:
                    previewHost.Children.Add(new Pic(v.Image, v.Look == Look.Video) { MaxHeight = v.Look == Look.Sound ? 180 : double.PositiveInfinity });
                    var play = new Border { Width = 76, Height = 76, CornerRadius = new CornerRadius(38), Background = Hex("#B0101416"), Cursor = Cursors.Hand, Tag = new Action(Play), ToolTip = "Воспроизвести (пробел)", Child = Center(new TextBlock { Text = "\uF5B0", FontFamily = Glyphs, FontSize = 28, Margin = new Thickness(4, 0, 0, 0) }) };
                    previewHost.Children.Add(Center(play));
                    break;
                case Look.Page:
                case Look.Code:
                    bool page = v.Look == Look.Page;
                    var text = new TextBlock { Text = string.Join(page ? "\n" : "\n", v.Lines), TextWrapping = page ? TextWrapping.Wrap : TextWrapping.NoWrap, Foreground = page ? Hex("#22292B") : Hex("#C9D3D4"), FontSize = page ? 14 : 13, LineHeight = page ? 21 : 18, FontFamily = page ? new FontFamily("Segoe UI") : new FontFamily("Consolas") };
                    if (page) previewHost.Children.Add(new Border { Background = Hex("#F4F6F5"), MaxWidth = 560, Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(38, 30, 38, 0), Child = text, ClipToBounds = true });
                    else previewHost.Children.Add(new Border { Padding = new Thickness(22, 18, 0, 0), Child = text, ClipToBounds = true });
                    break;
                case Look.List: previewHost.Children.Add(Rows(v.Parts.Select(p => Row(p.Name, p.Size, p.Files > 1 ? Say.FilesN(p.Files) : null, null, null)))); break;
                default:
                    var sp = new StackPanel();
                    if (v.Image != null) sp.Children.Add(new Image { Source = v.Image, Width = 128, Height = 128, Margin = new Thickness(0, 0, 0, 14) });
                    foreach (var l in v.Lines ?? new List<string>()) sp.Children.Add(new TextBlock { Text = l, TextAlignment = TextAlignment.Center, FontSize = 16, Foreground = sp.Children.Count == 1 ? Ink : Muted, Margin = new Thickness(0, 2, 0, 0) });
                    if (v.Lines == null || v.Lines.Count == 0) sp.Children.Add(new TextBlock { Text = "Просмотра для такого файла нет", Foreground = Muted, TextAlignment = TextAlignment.Center });
                    previewHost.Children.Add(Center(sp));
                    break;
            }
        }

        // Подсказка с полным текстом нужна, только когда он обрезан.
        static void Tip(TextBlock t)
        {
            t.ToolTip = "";
            t.ToolTipOpening += delegate(object o, ToolTipEventArgs e)
            {
                t.ToolTip = t.Text;
                var full = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); if (full.DesiredSize.Width <= t.ActualWidth + 1) e.Handled = true;
            };
        }

        static ScrollViewer Rows(IEnumerable<UIElement> rows)
        {
            var sp = new StackPanel { Margin = new Thickness(20, 12, 20, 12) };
            foreach (var r in rows) sp.Children.Add(r);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        static UIElement Row(string name, long size, string note, Brush mark, Action click)
        {
            var g = new Grid { Background = Brushes.Transparent, MinHeight = 34 };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            var a = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; Tip(a);
            var b = new TextBlock { Text = note ?? "", Foreground = mark ?? Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), FontSize = 13 };
            var s = new TextBlock { Text = Say.Size(size), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = Num, FontSize = 15 };
            Grid.SetColumn(b, 1); Grid.SetColumn(s, 2); g.Children.Add(a); g.Children.Add(b); g.Children.Add(s);
            var line = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
            if (click != null) { line.Tag = click; line.Cursor = Cursors.Hand; }
            return line;
        }

        // Что внутри группы. У копий щелчок меняет, какая останется. Во временных файлах щелчок исключает строку.
        void GroupBody(Card c)
        {
            var rows = new List<UIElement>();
            if (c.Hash != null)
            {
                rows.Add(Hint("Содержимое совпадает полностью. Щёлкните по файлу, который хотите оставить."));
                rows.Add(Row(c.Keep.Path, c.Keep.Size, "останется", Teal, null));
                foreach (var i in c.Items) { var it = i; rows.Add(Row(i.Path, i.Size, "удалить", Coral, delegate { S.ChooseKeep(c, it); T("CTitle").Text = c.Title; T("CDate").Text = "Изменён " + Say.Date(c.When); ((TextBlock)B("CWhere").Content).Text = "Остаётся в " + c.Where; Body(c); })); }
                T("CFacts").Text = Say.Count(c.Items.Count, "лишняя копия", "лишние копии", "лишних копий");
                if (!Scanner.Images.Contains(Path.GetExtension(c.Keep.Path))) { previewHost.Children.Add(Rows(rows)); return; }
                var g = new Grid(); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var img = new Pic(null, false) { Margin = new Thickness(0, 10, 0, 0) }; g.Children.Add(img);
                var list = Rows(rows); list.MaxHeight = 190; Grid.SetRow(list, 1); g.Children.Add(list); previewHost.Children.Add(g);
                previews.Get(c.Keep, () => S.Current == c, v => Dispatcher.BeginInvoke(new Action(delegate { if (S.Current == c) img.Set(v.Image); })));
                return;
            }
            T("CFacts").Text = Say.FilesN(c.Items.Sum(i => i.Files));
            if (c.Items.Count > 1)
            {
                rows.Add(Hint("Щёлкните по строке, чтобы убрать её из этой группы."));
                foreach (var p in c.Inside.Take(250))
                {
                    var part = p;
                    rows.Add(Row(p.Name, p.Size, p.Files > 1 ? Say.FilesN(p.Files) : null, null, delegate
                    {
                        if (c.Items.Count < 2) return;
                        c.Items.RemoveAll(i => i.Path == part.Path); c.Inside.Remove(part);
                        T("CSize").Text = Say.Size(c.Gain); Body(c); Refresh();
                    }));
                }
                if (c.Items.Count > 250) rows.Add(Hint("И ещё " + (c.Items.Count - 250) + " мелких, " + Say.Size(c.Inside.Skip(250).Sum(x => x.Size))));
            }
            else
            {
                foreach (var p in c.Inside) rows.Add(Row(p.Name, p.Size, p.Files > 1 ? Say.FilesN(p.Files) : null, null, null));
                long rest = c.Size - c.Inside.Sum(x => x.Size); if (rest > 1 << 20) rows.Add(Row("Остальное", rest, null, null, null));
            }
            previewHost.Children.Add(Rows(rows));
        }

        static UIElement Hint(string t) { return new TextBlock { Text = t, Foreground = Muted, Margin = new Thickness(0, 4, 0, 8), TextWrapping = TextWrapping.Wrap }; }

        void ShowEmpty()
        {
            F<StackPanel>("Empty").Visibility = Visibility.Visible;
            var bs = F<StackPanel>("EmptyBtns"); bs.Children.Clear();
            if (!scan.Done) { T("EmptyTitle").Text = "Ищу, что можно убрать"; T("EmptyText").Text = "Первые файлы появятся через пару секунд."; return; }
            int n = S.ToBin.Sum(c => c.Items.Count);
            if (S.Filter != null) { T("EmptyTitle").Text = "В этом разделе всё разобрано"; T("EmptyText").Text = ""; bs.Children.Add(Btn("Показать остальное", "#2A3236", delegate { S.SetFilter(null); Refresh(); Show_(0); })); return; }
            T("EmptyTitle").Text = n > 0 ? "Всё разобрано" : S.Later.Count > 0 ? "Остались только отложенные" : "Больше убирать нечего";
            T("EmptyText").Text = n > 0 ? "Отобрано " + Say.Size(S.Selected) + ". Пока ничего не удалено: проверьте список и отправьте его в корзину." : "Всё, что вы оставили, я запомнил и больше не покажу.";
            if (n > 0) bs.Children.Add(Btn("Посмотреть список", "#17403D", delegate { OpenReview(); }));
            if (S.Later.Count > 0) bs.Children.Add(Btn("Показать отложенные · " + S.Later.Count, "#2A3236", delegate { S.BringLater(); Refresh(); Show_(0); }));
            if (S.TooBig.Count > 0 && n == 0) bs.Children.Add(Btn("Не влезли в корзину · " + S.TooBig.Count, "#2A3236", delegate { OpenReview(); }));
        }

        Button Btn(string text, string color, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Style = (Style)root.Resources["Btn"], Background = Hex(color), Margin = new Thickness(6, 0, 6, 0) };
            b.Click += click; return b;
        }

        // ---- видео и звук ----

        void Play()
        {
            var c = S.Current; if (c == null || c.Group) return;
            string ext = Path.GetExtension(c.Items[0].Path);
            if (!Scanner.Videos.Contains(ext) && !Scanner.Audio.Contains(ext)) return;
            if (player != null) { StopPlayer(); Body(c); return; }
            player = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Source = new Uri(c.Items[0].Path), Stretch = Stretch.Uniform };
            var me = player;
            me.MediaFailed += delegate { if (player == me) { StopPlayer(); Body(c); T("CFacts").Text = "Windows не умеет играть этот формат"; } };
            me.MediaEnded += delegate { if (player == me) { StopPlayer(); Body(c); } };
            // Кадр остаётся под видео, пока оно не открылось. Не открылось за 8 секунд: говорим об этом.
            for (int i = previewHost.Children.Count - 1; i >= 0; i--) if (previewHost.Children[i] is Border) previewHost.Children.RemoveAt(i);
            bool ready = false; me.MediaOpened += delegate { ready = true; if (player == me && Scanner.Videos.Contains(ext)) foreach (var im in previewHost.Children.OfType<Pic>()) im.Visibility = Visibility.Hidden; };
            var late = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            late.Tick += delegate { late.Stop(); if (player == me && !ready) { StopPlayer(); Body(c); T("CFacts").Text = "Это видео не открылось"; } }; late.Start();
            previewHost.Children.Add(me); me.Play();
        }
        void StopPlayer() { if (player == null) return; var p = player; player = null; p.Stop(); p.Close(); previewHost.Children.Remove(p); }

        void Reveal(Card c) { Reveal(c.Hash != null ? c.Keep.Path : c.Items[0].Path); }
        static void Reveal(string path) { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception ex) { Log.Write("reveal: " + ex.Message); } }

        // ---- движение карточки ----

        Point start; bool dragging, moved; DateTime lastMove; double vx, vy; Point lastAt; UIElement pressed;
        double Limit { get { return Math.Min(190, Math.Max(120, card.ActualWidth * 0.22)); } }

        void Down(object o, MouseButtonEventArgs e)
        {
            if (busy || S.Current == null || flying != null) return;
            pressed = e.OriginalSource as UIElement;
            for (DependencyObject d = pressed; d != null && d != card; d = VisualTreeHelper.GetParent(d)) if (d is System.Windows.Controls.Primitives.ScrollBar) return;
            start = lastAt = e.GetPosition(stage); dragging = true; moved = false; vx = vy = 0; lastMove = DateTime.Now;
            card.CaptureMouse(); e.Handled = true;
        }

        void Drag(object o, MouseEventArgs e)
        {
            if (!dragging) return;
            var p = e.GetPosition(stage); double dx = p.X - start.X, dy = p.Y - start.Y;
            if (!moved && Math.Abs(dx) + Math.Abs(dy) < 6) return;
            moved = true;
            double ms = Math.Max(1, (DateTime.Now - lastMove).TotalMilliseconds);
            vx = vx * 0.6 + (p.X - lastAt.X) / ms * 0.4; vy = vy * 0.6 + (p.Y - lastAt.Y) / ms * 0.4; lastAt = p; lastMove = DateTime.Now;
            Pose(dx, dy);
        }

        void Up(object o, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            bool wasMoved = moved; var hit = pressed;
            Release(true);
            if (wasMoved) return;
            for (DependencyObject d = hit; d != null && d != card; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            { var fe = d as FrameworkElement; if (fe != null && fe.Tag is Action) { ((Action)fe.Tag)(); return; } }
        }

        void Release(bool judge)
        {
            if (!dragging) return;
            dragging = false; card.ReleaseMouseCapture();
            if (!moved) return;
            if ((DateTime.Now - lastMove).TotalMilliseconds > 120) vx = vy = 0;
            var m = judge ? Verdict(move.X, move.Y, vx, vy) : null;
            if (m == null) Home(); else Fly(m.Value);
        }

        Move? Verdict(double x, double y, double sx, double sy)
        {
            if (-y > Math.Abs(x)) return -y > Limit * 0.75 || (-y > 50 && sy < -0.9) ? Move.Later : (Move?)null;
            if (Math.Abs(x) > Limit || (Math.Abs(x) > 50 && Math.Abs(sx) > 0.9 && Math.Sign(sx) == Math.Sign(x))) return x < 0 ? Move.Delete : Move.Keep;
            return null;
        }

        void Pose(double dx, double dy)
        {
            if (dy > 0) dy *= 0.25;
            Stop(move, TranslateTransform.XProperty, dx); Stop(move, TranslateTransform.YProperty, dy);
            Stop(turn, RotateTransform.AngleProperty, Math.Max(-16, Math.Min(16, dx / 34)));
            Tint(dx, dy);
        }

        void Tint(double dx, double dy)
        {
            bool up = -dy > Math.Abs(dx);
            double k = Math.Min(1, (up ? -dy / 0.75 : Math.Abs(dx)) / Limit);
            // Прозрачность в самой кисти: полупрозрачный слой поверх карточки программная отрисовка тянет заметно хуже.
            tint.Background = Fade(up ? Muted : dx < 0 ? Coral : Teal, k * (up ? 0.45 : 0.66));
            tintWord.Text = up ? "Позже" : dx < 0 ? "Удалить" : "Оставить";
            tintWord.Foreground = Fade(Brushes.White, k >= 1 ? 1 : k * 0.55);
        }
        static Brush Fade(Brush b, double a) { var c = ((SolidColorBrush)b).Color; c.A = (byte)(255 * a); var f = new SolidColorBrush(c); f.Freeze(); return f; }

        static void Stop(Animatable a, DependencyProperty p, double v) { a.BeginAnimation(p, null); a.SetValue(p, v); }
        static void Go(Animatable a, DependencyProperty p, double from, double to, int ms, IEasingFunction ease)
        {
            a.SetValue(p, to);
            a.BeginAnimation(p, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 1)) { EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }

        void Home()
        {
            var e = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            Go(move, TranslateTransform.XProperty, move.X, 0, 280, e); Go(move, TranslateTransform.YProperty, move.Y, 0, 280, e); Go(turn, RotateTransform.AngleProperty, turn.Angle, 0, 280, e);
            tint.Background = tintWord.Foreground = Brushes.Transparent;
        }

        Move? flying; DispatcherTimer flight;

        void Fly(Move m)
        {
            if (S.Current == null) return;
            flying = m;
            double w = stage.ActualWidth, x = m == Move.Delete ? -w : m == Move.Keep ? w : move.X, y = m == Move.Later ? -stage.ActualHeight * 1.15 : move.Y + 30;
            var e = new CubicEase { EasingMode = EasingMode.EaseIn };
            double fx = move.X, fy = move.Y, fa = turn.Angle;
            Tint(m == Move.Delete ? -Limit : m == Move.Keep ? Limit : 0, m == Move.Later ? -Limit : 0);
            Go(move, TranslateTransform.XProperty, fx, x, 190, e); Go(move, TranslateTransform.YProperty, fy, y, 190, e);
            Go(turn, RotateTransform.AngleProperty, fa, m == Move.Delete ? -20 : m == Move.Keep ? 20 : 0, 190, e);
            flight = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 195 : 5) };
            flight.Tick += delegate { FinishFly(); }; flight.Start();
        }

        void FinishFly()
        {
            if (flying == null) return;
            var m = flying.Value; flying = null; flight.Stop();
            StopPlayer(); S.Notice = null; S.Decide(m); Refresh(); Show_(0);
        }

        void Key_(Move m) { if (busy) return; FinishFly(); if (S.Current != null) { Stop(move, TranslateTransform.XProperty, 0); Stop(move, TranslateTransform.YProperty, 0); Fly(m); } }

        void Undo()
        {
            if (busy) return; FinishFly();
            var m = S.Undo(); if (m == null) return;
            S.Notice = null; Refresh(); Show_(m == Move.Delete ? -1 : m == Move.Keep ? 1 : 2);
        }

        void Keys(object o, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (modal.Visibility == Visibility.Visible) { if (e.Key == Key.Escape && !busy && B("MNo").Visibility == Visibility.Visible) { CloseModal(); e.Handled = true; } return; }
            if (review.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { CloseReview(); e.Handled = true; } return; }
            if (e.IsRepeat && e.Key != Key.Z) { if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up) e.Handled = true; return; } // удержание клавиши не листает подряд
            e.Handled = true;
            if (e.Key == Key.Left) Key_(Move.Delete); else if (e.Key == Key.Right) Key_(Move.Keep); else if (e.Key == Key.Up) Key_(Move.Later);
            else if (e.Key == Key.Z && ctrl) Undo(); else if (e.Key == Key.Space) Play(); else if (e.Key == Key.Enter && !(Keyboard.FocusedElement is Button)) OpenReview();
            else e.Handled = false;
        }

        // ---- два пальца на тачпаде ----

        double wx, wy; bool wheeling, wheelLocked; DispatcherTimer quiet; int flip = 0;
        IntPtr Wheel(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != 0x020E && msg != 0x020A) return IntPtr.Zero;
            if (busy || deck.Visibility != Visibility.Visible || modal.Visibility == Visibility.Visible || review.Visibility == Visibility.Visible) return IntPtr.Zero;
            int d = (short)((w.ToInt64() >> 16) & 0xFFFF); bool side = msg == 0x020E;
            if (!side && !wheeling && !wheelLocked && (d % 120 == 0 || OverList(l))) return IntPtr.Zero; // обычное колесо и прокрутка списка
            handled = true;
            if (quiet == null) { quiet = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) }; quiet.Tick += delegate { quiet.Stop(); WheelEnd(); }; }
            quiet.Stop(); quiet.Start();
            if (wheelLocked || S.Current == null || dragging || flying != null) return IntPtr.Zero; // инерция после свайпа не задевает следующий файл
            if (!wheeling) { wheeling = true; wx = wy = 0; }
            if (flip == 0) flip = Follow();
            if (side) wx -= d * 0.9 * flip; else wy += d * 0.9 * flip;
            Pose(Math.Abs(wx) >= Math.Abs(wy) ? wx : 0, Math.Abs(wx) >= Math.Abs(wy) ? 0 : wy);
            var m = Verdict(move.X, move.Y, 0, 0);
            if (m != null && (Math.Abs(wx) > Limit * 1.25 || -wy > Limit)) { wheeling = false; wheelLocked = true; Fly(m.Value); }
            return IntPtr.Zero;
        }
        void WheelEnd()
        {
            if (wheelLocked) { wheelLocked = false; return; }
            if (!wheeling) return; wheeling = false;
            var m = Verdict(move.X, move.Y, 0, 0); if (m == null) Home(); else Fly(m.Value);
        }
        // Карточка едет за пальцами при любой настройке направления прокрутки.
        static int Follow()
        {
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad")) return k != null && Convert.ToInt64(k.GetValue("ScrollDirection", 0)) != 0 ? -1 : 1; }
            catch (Exception) { return 1; }
        }
        bool OverList(IntPtr l)
        {
            var p = root.PointFromScreen(new Point((short)(l.ToInt64() & 0xFFFF), (short)((l.ToInt64() >> 16) & 0xFFFF)));
            for (DependencyObject d = root.InputHitTest(p) as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) { var s = d as ScrollViewer; if (s != null && s.ScrollableHeight > 0) return true; }
            return false;
        }

        // ---- список ----

        void OpenReview()
        {
            if (busy) return; FinishFly(); StopPlayer();
            S.RescueAll();
            review.Visibility = Visibility.Visible; deck.IsEnabled = false;
            FillReview(); F<ScrollViewer>("RScroll").ScrollToTop();
        }
        void CloseReview() { if (busy) return; review.Visibility = Visibility.Collapsed; deck.IsEnabled = true; last = new List<Outcome>(); Refresh(); Show_(0); Focus(); }

        void Head(string t, string note)
        {
            var l = F<StackPanel>("RList");
            l.Children.Add(new TextBlock { Text = t, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, l.Children.Count == 0 ? 6 : 30, 0, 2) });
            if (note != null) l.Children.Add(new TextBlock { Text = note, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        }

        static readonly string[] KindGlyph = { "\uE7C3", "\uE8C8", "\uE896", "\uE823", "\uE74C", "\uE81E" };

        void Big(string glyph, string title, string sub, string size, Brush subBrush, string action, Action click, List<Part> inside)
        {
            var g = new Grid { MinHeight = 56, Background = Brushes.Transparent };
            foreach (var w in new[] { new GridLength(36), new GridLength(1, GridUnitType.Star), new GridLength(110), new GridLength(150) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var ic = new TextBlock { Text = glyph, FontFamily = Glyphs, FontSize = 17, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t1 = new TextBlock { Text = title, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis }; Tip(t1); sp.Children.Add(t1);
            var t2 = new TextBlock { Text = sub, FontSize = 13, Foreground = subBrush ?? Muted, TextTrimming = TextTrimming.CharacterEllipsis }; Tip(t2); sp.Children.Add(t2);
            var sz = new TextBlock { Text = size, FontFamily = Num, FontSize = 18, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(sp, 1); Grid.SetColumn(sz, 2); g.Children.Add(ic); g.Children.Add(sp); g.Children.Add(sz);
            if (action != null) { var b = new Button { Content = action, Style = (Style)root.Resources["Btn"], Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; System.Windows.Automation.AutomationProperties.SetName(b, action + ": " + title); b.Click += delegate { click(); }; Grid.SetColumn(b, 3); g.Children.Add(b); }
            var box = new StackPanel(); box.Children.Add(g);
            if (inside != null && inside.Count > 0)
            {
                var more = new StackPanel { Margin = new Thickness(36, 0, 0, 10), Visibility = Visibility.Collapsed };
                g.Cursor = Cursors.Hand; ic.Text = "\uE76C";
                g.MouseLeftButtonUp += delegate
                {
                    bool open = more.Visibility == Visibility.Visible;
                    if (!open && more.Children.Count == 0) { foreach (var p in inside.Take(300)) more.Children.Add(Row(p.Path ?? p.Name, p.Size, p.Files > 1 ? Say.FilesN(p.Files) : null, null, null)); if (inside.Count > 300) more.Children.Add(Hint("И ещё " + (inside.Count - 300))); }
                    more.Visibility = open ? Visibility.Collapsed : Visibility.Visible; ic.Text = open ? "\uE76C" : "\uE70D";
                };
                box.Children.Add(more);
            }
            F<StackPanel>("RList").Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = box });
        }

        void FillReview()
        {
            var l = F<StackPanel>("RList"); l.Children.Clear();
            var bs = F<StackPanel>("RBtns"); bs.Children.Clear();
            var gone = last.Where(o => o.State == State.Binned).ToList(); var not = last.Where(o => o.State != State.Binned).ToList();
            int n = S.ToBin.Sum(c => c.Items.Count); long sum = S.Selected;
            long bb, bc; Bin.Query(disk, out bb, out bc);

            if (last.Count > 0)
            {
                T("RTitle").Text = gone.Count == 0 ? "В корзину ничего не ушло" : "В корзине: " + Say.FilesN(gone.Sum(o => Math.Max(1, o.Item.Files))) + ", " + Say.Size(gone.Sum(o => o.Item.Gain));
                T("RSub").Text = gone.Count == 0 ? "Причины ниже." : "Место на диске ещё не освободилось. Оно вернётся только после очистки корзины.";
                if (gone.Count > 0) { Head("Отправлено в корзину", null); foreach (var o in gone.Take(200)) Big("\uE74D", Path.GetFileName(o.Item.Path), Path.GetDirectoryName(o.Item.Path), Say.Size(o.Item.Gain), null, null, null, null); if (gone.Count > 200) l.Children.Add(Hint("И ещё " + (gone.Count - 200))); }
                if (not.Count > 0) { Head("Не тронуто", "Эти файлы остались на своих местах."); foreach (var o in not.Take(200)) Big("\uE72E", Path.GetFileName(o.Item.Path), o.Why + " · " + Path.GetDirectoryName(o.Item.Path), Say.Size(o.Item.Gain), Amber, null, null, null); if (not.Count > 200) l.Children.Add(Hint("И ещё " + (not.Count - 200))); }
                T("RNote").Text = gone.Count > 0 ? "Передумали? Верните файлы на место сейчас или позже из корзины Windows." : "";
                if (gone.Count > 0) bs.Children.Add(Btn("Вернуть на место", "#3A454A", delegate { Restore(gone); }));
            }
            else
            {
                T("RTitle").Text = n == 0 ? "Список пуст" : "К удалению: " + Say.Size(sum);
                T("RSub").Text = n == 0 ? "Смахните файл влево, и он появится здесь." : Say.Count(n, "объект", "объекта", "объектов") + ". Пока ничего не удалено. Лишнее верните кнопкой справа.";
                foreach (var c in S.ToBin.OrderByDescending(x => x.Gain).ToList())
                {
                    var cc = c;
                    var inside = c.Hash != null ? c.Items.Select(i => new Part { Name = i.Path, Path = i.Path, Size = i.Size, Files = 1 }).ToList() : c.Items.Count > 1 ? c.Items.OrderByDescending(i => i.Size).Select(i => new Part { Path = i.Path, Name = i.Path, Size = i.Size, Files = i.Files }).ToList() : c.Items[0].IsDir ? c.Inside : null;
                    string sub = c.Hash != null ? Say.Count(c.Items.Count, "лишняя копия", "лишние копии", "лишних копий") + ", остаётся " + c.Keep.Path : c.Items.Count > 1 ? Say.Count(c.Items.Count, "объект", "объекта", "объектов") + " · " + c.Where : c.Where;
                    Big(KindGlyph[(int)c.Kind], c.Hash != null ? "Копии: " + c.Title : c.Title, sub, Say.Size(c.Gain), null, "Не удалять", delegate { S.Release(cc); FillReview(); }, inside);
                }
                T("RNote").Text = n == 0 ? "" : "Файлы уйдут в корзину Windows, оттуда их можно вернуть. Место освободится только после очистки корзины.";
                if (n > 0) bs.Children.Add(Btn("Отправить в корзину · " + Say.Size(sum), "#B23A2A", delegate { AskSend(); }));
            }

            if (S.TooBig.Count > 0)
            {
                Head("Не влезает в корзину, не трогаю", "Корзина вмещает " + Say.Size(bin.Capacity()) + ". Файл больше этого Windows стёрла бы сразу и навсегда, поэтому решайте сами в Проводнике.");
                foreach (var c in S.TooBig) { var cc = c; Big("\uE72E", c.Title, c.Where, Say.Size(c.Gain), null, "Показать", delegate { Reveal(cc); }, null); }
            }
            if (bc > 0)
            {
                bs.Children.Insert(0, Btn("Очистить корзину · " + Say.Size(bb), "#2A3236", delegate { AskEmpty(); }));
            }
            if (last.Count == 0)
            {
                List<HiddenThing> hid; lock (scan.Hidden) hid = scan.Hidden.OrderByDescending(h => h.Size).ToList();
                if (hid.Count > 0)
                {
                    Head("Нашёл, но не предлагаю", "Сборки и кэш на " + Say.Size(hid.Sum(h => h.Size)) + ". Их держат правила безопасности.");
                    foreach (var h in hid.GroupBy(x => x.Why).OrderByDescending(x => x.Sum(y => y.Size))) Big("\uE72E", char.ToUpper(h.Key[0]) + h.Key.Substring(1), Say.Count(h.Count(), "папка", "папки", "папок"), Say.Size(h.Sum(x => x.Size)), null, null, null, h.Select(x => new Part { Path = x.Path, Name = x.Path, Size = x.Size }).ToList());
                }
                var mine = cfg.BuildsOnly.Where(Directory.Exists).ToList();
                Head("Защищённые папки", "Отсюда предлагаю только node_modules и сборки, остальное не трогаю.");
                Big("\uE72E", mine.Count == 0 ? "Пока ни одной" : string.Join(", ", mine), "Свои папки можно вписать в файл, подействует после перезапуска.", "", null, "Изменить", delegate { try { Process.Start("notepad.exe", "\"" + cfg.ProtectedFile + "\""); } catch (Exception ex) { Log.Write("notepad: " + ex.Message); } }, null);
                if (store.KeptCount > 0) { Head("Оставлено раньше", null); Big("\uE73E", Say.Count(store.KeptCount, "решение запомнено", "решения запомнены", "решений запомнено"), "Эти файлы больше не показываю.", "", null, "Спросить снова", delegate { Ask("Спросить обо всём снова?", "Забуду все решения «Оставить». Файлы не изменятся, но при следующем запуске я покажу их опять.", "Забыть решения", "#3A454A", delegate { store.ForgetAll(); CloseModal(); FillReview(); }); }, null); }
            }
        }

        // ---- подтверждения ----

        Action yes; bool wired;
        void Ask(string title, string text, string ok, string color, Action act)
        {
            T("MTitle").Text = title; T("MText").Text = text; F<Border>("MBarBox").Visibility = Visibility.Collapsed;
            var y = B("MYes"); y.Content = ok; y.Background = Hex(color); y.Visibility = Visibility.Visible; yes = act;
            if (!wired) { wired = true; y.Click += delegate { var a = yes; yes = null; if (a != null) a(); }; }
            B("MNo").Content = "Отмена"; B("MNo").Visibility = Visibility.Visible; B("MNo").IsEnabled = true;
            modal.Visibility = Visibility.Visible; review.IsEnabled = false; B("MNo").Focus();
        }
        void CloseModal() { if (busy) { stop = true; B("MNo").IsEnabled = false; return; } modal.Visibility = Visibility.Collapsed; review.IsEnabled = true; yes = null; }

        volatile bool stop;
        void Working(string title)
        {
            busy = true; stop = false; T("MTitle").Text = title; T("MText").Text = ""; F<Border>("MBarBox").Visibility = Visibility.Visible; F<Border>("MBar").Width = 0;
            B("MYes").Visibility = Visibility.Collapsed; B("MNo").Content = "Остановить"; B("MNo").IsEnabled = true; B("MNo").Visibility = Visibility.Visible; modal.Visibility = Visibility.Visible; review.IsEnabled = false;
        }
        void Rest() { busy = false; modal.Visibility = Visibility.Collapsed; review.IsEnabled = true; }

        static void Sta(Action a) { var t = new Thread(() => a()); t.SetApartmentState(ApartmentState.STA); t.IsBackground = false; t.Start(); }

        void AskSend()
        {
            S.RescueAll();
            var cards = S.ToBin.OrderByDescending(c => c.Gain).ToList(); int n = cards.Sum(c => c.Items.Count);
            if (n == 0) { FillReview(); return; }
            long fit = bin.FreeInBin();
            Ask("Отправить в корзину?", Say.Count(n, "объект", "объекта", "объектов") + ", " + Say.Size(S.Selected) + ". Перед отправкой я ещё раз проверю каждый: изменившиеся и занятые останутся на месте." + (S.Selected > fit ? "\n\nВ корзину сейчас войдёт " + Say.Size(fit) + ", остальное останется в списке." : ""), "Отправить в корзину", "#B23A2A", delegate { Send(cards); });
        }

        void Send(List<Card> cards)
        {
            Working("Отправляю в корзину");
            var bar = F<Border>("MBar"); double full = 440;
            Sta(delegate
            {
                List<Outcome> r;
                try { r = bin.Send(cards, () => stop, (k, total, path) => Dispatcher.BeginInvoke(new Action(delegate { T("MText").Text = (k + 1) + " из " + total + " · " + Path.GetFileName(path); bar.Width = full * (k + 1) / Math.Max(1, total); }))); }
                catch (Exception ex) { Log.Write("send: " + ex); r = new List<Outcome>(); }
                Dispatcher.BeginInvoke(new Action(delegate { last = r; binned.AddRange(r.Where(o => o.State == State.Binned)); S.Applied(r); Rest(); Refresh(); FillReview(); F<ScrollViewer>("RScroll").ScrollToTop(); }));
            });
        }

        void Restore(List<Outcome> outs)
        {
            Working("Возвращаю на место"); B("MNo").Visibility = Visibility.Collapsed;
            Sta(delegate
            {
                int n = 0; try { n = Bin.Restore(outs); } catch (Exception ex) { Log.Write("restore: " + ex); }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    Rest(); S.Restored(outs); binned.RemoveAll(o => Fs.Exists(o.Item.Path));
                    S.Notice = "Вернулось на место: " + n + " из " + outs.Count; last = new List<Outcome>(); Refresh(); FillReview();
                    T("RSub").Text = S.Notice + (n < outs.Count ? ". Остальное ищите в корзине Windows." : ".");
                }));
            });
        }

        void AskEmpty()
        {
            long bb, bc; if (!Bin.Query(disk, out bb, out bc) || bc == 0) { FillReview(); return; }
            long mine = binned.Count(o => o.BinPath != null && Fs.Exists(o.BinPath)), other = Math.Max(0, bc - mine);
            Ask("Стереть содержимое корзины навсегда?", "Сейчас в ней " + Say.Count(bc, "объект", "объекта", "объектов") + ", " + Say.Size(bb) + ". Вернуть их после этого будет нельзя." + (other > 0 ? "\n\nВнимание: " + Say.Count(other, "объект лежал", "объекта лежали", "объектов лежали") + " там раньше или попали туда не в этот раз." : ""), "Стереть навсегда", "#B23A2A", delegate
            {
                if (cfg.Test) { CloseModal(); T("RSub").Text = "В пробном режиме корзина не очищается."; return; }
                long before = new DriveInfo(disk).AvailableFreeSpace;
                Working("Очищаю корзину"); B("MNo").Visibility = Visibility.Collapsed;
                var h = new WindowInteropHelper(this).Handle;
                Sta(delegate
                {
                    bool ok = bin.Empty(h);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        Rest(); if (ok) binned.Clear(); last = new List<Outcome>(); Refresh(); FillReview();
                        long now = new DriveInfo(disk).AvailableFreeSpace;
                        T("RSub").Text = ok ? "Корзина очищена. Освободилось " + Say.Size(Math.Max(0, now - before)) + ", теперь свободно " + Say.Size(now) + "." : "Windows не смогла очистить корзину. Попробуйте через её значок на рабочем столе.";
                    }));
                });
            });
        }
    }

    public static class App
    {
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32")] static extern bool IsIconic(IntPtr h);
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h, uint code);

        [STAThread]
        public static void Main(string[] a)
        {
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            bool probe = a.Length == 2 && a[0] == "--probe";
            bool mine; var one = new Mutex(true, "SwipeApp", out mine);
            if (!mine)
            {
                // Уже открыто: выводим вперёд. Процесс без окна дорабатывает своё, его ждём недолго и открываемся сами.
                for (int i = 0; i < 12; i++)
                {
                    foreach (var p in Process.GetProcessesByName("Swipe")) if (p.Id != Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero) { if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); return; }
                    Thread.Sleep(250);
                }
            }
            // На Intel UHD (драйвер 32.0.101.7088) аппаратная отрисовка WPF даёт белое окно. Программная рисует верно.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application();
            app.DispatcherUnhandledException += delegate(object o, DispatcherUnhandledExceptionEventArgs e) { Log.Write("ui: " + e.Exception); e.Handled = true; };
            MainWindow w;
            try { w = new MainWindow(probe ? Config.Probe(a[1]) : Config.Real(dir)); }
            catch (Exception ex) { MessageBox.Show("Swipe не смог запуститься.\n\n" + ex.Message, "Swipe", MessageBoxButton.OK, MessageBoxImage.Error); return; }
            app.Run(w);
            GC.KeepAlive(one);
            // После показа видео проигрыватель Windows (wmp.dll) может зависнуть при обычном выходе. Всё уже записано, поэтому выходим сразу.
            TerminateProcess(GetCurrentProcess(), 0);
        }
    }
}
