using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;

namespace Swipe
{
    public enum Look { Picture, Video, Sound, Page, Code, Icon, List }

    public sealed class View
    {
        public Look Look = Look.Icon;
        public BitmapSource Image;
        public List<string> Lines;   // текст документа или пояснения
        public List<Part> Parts;     // содержимое архива
        public string Facts;         // «1920×1080», «12:31», «34 страницы»
    }

    // Готовит просмотр в своём потоке. Файлы открываются только на чтение и сразу закрываются.
    public sealed class Previewer
    {
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        readonly Dictionary<string, View> cache = new Dictionary<string, View>(StringComparer.OrdinalIgnoreCase);

        public Previewer()
        {
            var t = new Thread(delegate() { foreach (var j in jobs.GetConsumingEnumerable()) try { j(); } catch (Exception ex) { Log.Write("preview: " + ex.Message); } });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Name = "preview"; t.Start();
        }

        static string KeyOf(Item i) { return i.Path + "|" + i.Mtime + "|" + i.Size; }

        public View Ready(Item i) { lock (cache) { View v; return cache.TryGetValue(KeyOf(i), out v) ? v : null; } }

        public void Get(Item i, Func<bool> wanted, Action<View> done)
        {
            var r = Ready(i);
            if (r != null) { done(r); return; }
            jobs.Add(delegate
            {
                if (!wanted()) return;
                var v = Ready(i);
                if (v == null)
                {
                    try { v = Make(i.Path); }
                    catch (Exception ex) { Log.Write("preview " + Path.GetExtension(i.Path) + ": " + ex.Message); v = null; }
                    if (v == null || (v.Image == null && v.Lines == null && v.Parts == null)) v = Fallback(i.Path);
                    lock (cache) { if (cache.Count > 12) cache.Clear(); cache[KeyOf(i)] = v; }
                }
                done(v);
            });
        }

        static View Fallback(string path)
        {
            var v = new View { Look = Look.Icon };
            try { v.Image = Shell(path, 256, true); } catch (Exception) { }
            return v;
        }

        static View Make(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".svg") return Text(path, true);
            if (Scanner.Images.Contains(ext)) return Picture(path);
            if (Scanner.Videos.Contains(ext))
            {
                var v = new View { Look = Look.Video, Facts = MediaFacts(path) };
                try { v.Image = Shell(path, 1024, false); } catch (Exception) { }
                if (v.Image == null) v.Image = Shell(path, 256, true);
                return v;
            }
            if (Scanner.Audio.Contains(ext)) { var v = new View { Look = Look.Sound, Facts = MediaFacts(path) }; v.Image = Shell(path, 256, true); return v; }
            if (ext == ".pdf") return Pdf(path);
            if (ext == ".docx" || ext == ".odt") return Zipped(path, ext == ".docx" ? "word/document.xml" : "content.xml", ext == ".docx" ? "p" : "p");
            if (ext == ".pptx") return Slides(path);
            if (ext == ".xlsx" || ext == ".xlsm") return Sheet(path);
            if (ext == ".zip" || ext == ".apk" || ext == ".xapk" || ext == ".aab" || ext == ".epub") return Zip(path);
            if (ext == ".exe" || ext == ".msi") return Program(path);
            if (Regex.IsMatch(ext, @"^\.(txt|md|csv|json|xml|log|html|htm|rtf)$")) return Text(path, ext != ".txt" && ext != ".md");
            return null;
        }

        // ---- картинки ----

        static View Picture(string path)
        {
            using (var s = Fs.OpenShared(path))
            {
                var dec = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                int w = dec.Frames[0].PixelWidth, h = dec.Frames[0].PixelHeight, turn = 0;
                try
                {
                    var m = dec.Frames[0].Metadata as BitmapMetadata;
                    object o = m == null ? null : m.GetQuery("System.Photo.Orientation");
                    if (o != null) { int k = Convert.ToInt32(o); turn = k == 6 ? 90 : k == 3 ? 180 : k == 8 ? 270 : 0; }
                }
                catch (Exception) { }
                s.Position = 0;
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; b.StreamSource = s;
                if (w >= h) { if (w > 1600) b.DecodePixelWidth = 1600; } else if (h > 1200) b.DecodePixelHeight = 1200;
                b.EndInit(); b.Freeze();
                BitmapSource r = b;
                if (turn != 0) { r = new TransformedBitmap(b, new RotateTransform(turn)); r.Freeze(); if (turn != 180) { int t = w; w = h; h = t; } }
                return new View { Look = Look.Picture, Image = r, Facts = w + " × " + h };
            }
        }

        // Первая страница PDF средствами самой Windows.
        static View Pdf(string path)
        {
            byte[] raw;
            using (var fs = Fs.OpenShared(path))
            {
                if (fs.Length > 250L << 20) return null; // слишком тяжёлый для памяти, покажем значок
                raw = new byte[fs.Length]; int g = 0, k; while (g < raw.Length && (k = fs.Read(raw, g, raw.Length - g)) > 0) g += k;
            }
            using (var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream()) using (var pic = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                var w = new Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)); w.WriteBytes(raw); raw = null;
                var st = w.StoreAsync(); Wait(() => st.Status); st.GetResults(); w.Dispose();
                var op = Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(ms); Wait(() => op.Status);
                var doc = op.GetResults();
                var v = new View { Look = Look.Picture, Facts = Say.Count(doc.PageCount, "страница", "страницы", "страниц") };
                using (var page = doc.GetPage(0))
                {
                    var o = new Windows.Data.Pdf.PdfPageRenderOptions();
                    if (page.Size.Width >= page.Size.Height) o.DestinationWidth = 1400; else o.DestinationHeight = 1300;
                    var r = page.RenderToStreamAsync(pic, o); Wait(() => r.Status); r.GetResults();
                }
                var rd = new Windows.Storage.Streams.DataReader(pic.GetInputStreamAt(0));
                var ld = rd.LoadAsync((uint)pic.Size); Wait(() => ld.Status); ld.GetResults();
                var bytes = new byte[pic.Size]; rd.ReadBytes(bytes); rd.Dispose();
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(bytes); b.EndInit(); b.Freeze();
                v.Image = b; return v;
            }
        }

        static void Wait(Func<Windows.Foundation.AsyncStatus> st)
        {
            var until = DateTime.Now.AddSeconds(15);
            while (st() == Windows.Foundation.AsyncStatus.Started) { if (DateTime.Now > until) throw new TimeoutException("PDF"); Thread.Sleep(4); }
        }

        // ---- документы ----

        static string ReadEntry(ZipArchive z, string name, int max)
        {
            var e = z.GetEntry(name);
            if (e == null) return null;
            using (var r = new StreamReader(e.Open(), Encoding.UTF8)) { var buf = new char[max]; int n = r.ReadBlock(buf, 0, max); return new string(buf, 0, n); }
        }

        static View Zipped(string path, string entry, string para)
        {
            var lines = new List<string>();
            using (var s = Fs.OpenShared(path)) using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                string xml = ReadEntry(z, entry, 400000);
                if (xml == null) return null;
                foreach (Match m in Regex.Matches(xml, @"<(w|text):(p|h)[ >].*?</\1:\2>", RegexOptions.Singleline))
                {
                    string t = System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(m.Value, @"<w:(tab|br)[^>]*>", " "), "<[^>]+>", ""));
                    if (t.Trim().Length > 0) lines.Add(t.Trim());
                    if (lines.Count >= 40) break;
                }
            }
            return new View { Look = Look.Page, Lines = lines };
        }

        static View Slides(string path)
        {
            using (var s = Fs.OpenShared(path)) using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                int n = z.Entries.Count(e => Regex.IsMatch(e.FullName, @"^ppt/slides/slide\d+\.xml$"));
                string facts = Say.Count(n, "слайд", "слайда", "слайдов");
                var th = z.GetEntry("docProps/thumbnail.jpeg");
                if (th != null && th.Length > 20000)
                    using (var ms = new MemoryStream()) { using (var t = th.Open()) t.CopyTo(ms); ms.Position = 0; var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms; b.EndInit(); b.Freeze(); return new View { Look = Look.Picture, Image = b, Facts = facts }; }
                string xml = ReadEntry(z, "ppt/slides/slide1.xml", 200000) ?? "";
                var lines = new List<string>();
                foreach (Match m in Regex.Matches(xml, @"<a:p[ >].*?</a:p>", RegexOptions.Singleline)) { string t = System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Value, "<[^>]+>", "")).Trim(); if (t.Length > 0) lines.Add(t); }
                return new View { Look = Look.Page, Lines = lines, Facts = facts };
            }
        }

        static View Sheet(string path)
        {
            using (var s = Fs.OpenShared(path)) using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                var words = new List<string>();
                string ss = ReadEntry(z, "xl/sharedStrings.xml", 600000);
                if (ss != null) foreach (Match m in Regex.Matches(ss, @"<si>(.*?)</si>", RegexOptions.Singleline)) words.Add(System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")));
                string xml = ReadEntry(z, "xl/worksheets/sheet1.xml", 400000) ?? "";
                var lines = new List<string>();
                foreach (Match r in Regex.Matches(xml, @"<row[ >].*?</row>", RegexOptions.Singleline))
                {
                    var cells = new List<string>();
                    foreach (Match c in Regex.Matches(r.Value, @"<c ([^>]*?)(/>|>(.*?)</c>)", RegexOptions.Singleline))
                    {
                        var v = Regex.Match(c.Groups[3].Value, @"<v>(.*?)</v>"); string t = v.Groups[1].Value; int ix;
                        if (c.Groups[1].Value.Contains("t=\"s\"") && int.TryParse(t, out ix) && ix < words.Count) t = words[ix];
                        t = t.Replace('\n', ' '); cells.Add(t.Length > 22 ? t.Substring(0, 21) + "…" : t);
                    }
                    lines.Add(string.Join("   ", cells.Take(8)));
                    if (lines.Count >= 34) break;
                }
                return new View { Look = Look.Code, Lines = lines };
            }
        }

        static View Zip(string path)
        {
            using (var s = Fs.OpenShared(path)) using (var z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                var parts = z.Entries.Where(e => e.Name.Length > 0).GroupBy(e => { int i = e.FullName.IndexOf('/'); return i < 0 ? e.FullName : e.FullName.Substring(0, i); })
                    .Select(g => new Part { Name = g.Key, Size = g.Sum(e => e.Length), Files = g.Count() }).OrderByDescending(p => p.Size).Take(80).ToList();
                if (parts.Count == 1 && parts[0].Files > 1)
                {
                    string pre = parts[0].Name + "/";
                    parts = z.Entries.Where(e => e.Name.Length > 0).GroupBy(e => { string r = e.FullName.Substring(pre.Length); int i = r.IndexOf('/'); return i < 0 ? r : r.Substring(0, i); })
                        .Select(g => new Part { Name = pre + g.Key, Size = g.Sum(e => e.Length), Files = g.Count() }).OrderByDescending(p => p.Size).Take(80).ToList();
                }
                return new View { Look = Look.List, Parts = parts, Facts = "В архиве " + Say.FilesN(z.Entries.Count(e => e.Name.Length > 0)) };
            }
        }

        static View Program(string path)
        {
            var v = new View { Look = Look.Icon, Image = Shell(path, 256, true), Lines = new List<string>() };
            var i = FileVersionInfo.GetVersionInfo(path);
            foreach (var t in new[] { i.FileDescription ?? i.ProductName, i.CompanyName, string.IsNullOrWhiteSpace(i.ProductVersion) ? null : "Версия " + i.ProductVersion.Trim() })
                if (!string.IsNullOrWhiteSpace(t) && !v.Lines.Contains(t.Trim())) v.Lines.Add(t.Trim());
            return v;
        }

        static View Text(string path, bool code)
        {
            byte[] buf = new byte[24000]; int n;
            using (var s = Fs.OpenShared(path)) n = s.Read(buf, 0, buf.Length);
            string t;
            if (n >= 2 && buf[0] == 0xFF && buf[1] == 0xFE) t = Encoding.Unicode.GetString(buf, 2, n - 2);
            else
            {
                t = Encoding.UTF8.GetString(buf, 0, n).TrimStart('\ufeff');
                if (t.Take(Math.Max(0, t.Length - 4)).Count(ch => ch == '\ufffd') > 2) t = Encoding.GetEncoding(1251).GetString(buf, 0, n);
            }
            if (t.Count(ch => ch == '\0') > 4) return null;
            var lines = t.Replace("\r", "").Split('\n').Take(60).Select(x => x.Length > 220 ? x.Substring(0, 220) + "…" : x).ToList();
            return new View { Look = code ? Look.Code : Look.Page, Lines = lines };
        }

        // ---- сведения и эскизы из Windows ----

        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32")] static extern int GetObject(IntPtr h, int size, out Dib d);
        [DllImport("gdi32")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint first, uint lines, byte[] bits, ref Head head, uint usage);
        [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
        [StructLayout(LayoutKind.Sequential)] struct Head { public int Size, W, H; public ushort Planes, Bpp; public int Comp, Image, X, Y, Used, Important; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IImageFactory { [PreserveSig] int GetImage(Sz size, int flags, out IntPtr bmp); }
        [StructLayout(LayoutKind.Sequential)] struct Sz { public int W, H; }
        [StructLayout(LayoutKind.Sequential)]
        struct Dib
        {
            public int Type, Width, Height, Stride; public ushort Planes, Bpp; public IntPtr Bits;
            public uint HSize; public int HW, HH; public ushort HPlanes, HBpp; public uint Comp, SizeImage; public int Xp, Yp; public uint Used, Important;
            public uint M0, M1, M2; public IntPtr Section; public uint Offset;
        }

        public static BitmapSource Shell(string path, int size, bool icon)
        {
            Guid iid = typeof(IImageFactory).GUID; object o;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o);
            IntPtr h = IntPtr.Zero;
            try
            {
                int hr = ((IImageFactory)o).GetImage(new Sz { W = size, H = size }, icon ? 0x4 : 0x8 | 0x1, out h);
                if (hr != 0 || h == IntPtr.Zero) return null;
                Dib d;
                if (GetObject(h, Marshal.SizeOf(typeof(Dib)), out d) == 0 || d.Bits == IntPtr.Zero || d.Bpp != 32)
                {
                    var plain = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    plain.Freeze(); return plain;
                }
                // Эскизы лежат в памяти сверху вниз, значки снизу вверх, а biHeight у всех положительный. Верный порядок знает только GDI, у него и берём.
                int H = Math.Abs(d.Height), stride = d.Width * 4; var raw = new byte[stride * H];
                var head = new Head { Size = 40, W = d.Width, H = -H, Planes = 1, Bpp = 32 }; IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
                try { if (GetDIBits(dc, h, 0, (uint)H, raw, ref head, 0) != H) return null; } finally { DeleteDC(dc); }
                bool alpha = false; for (int i = 3; i < raw.Length; i += 4) if (raw[i] != 0) { alpha = true; break; }
                var b = BitmapSource.Create(d.Width, H, 96, 96, alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, raw, stride);
                b.Freeze(); return b;
            }
            finally { if (h != IntPtr.Zero) DeleteObject(h); Marshal.ReleaseComObject(o); }
        }

        static string MediaFacts(string path)
        {
            try
            {
                Guid iid = typeof(IShellItem2).GUID; object o;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o);
                try
                {
                    var i = (IShellItem2)o; ulong d; uint w, h; var r = new List<string>();
                    var kd = new PropKey("64440490-4C8B-11D1-8B70-080036B11A03", 3); var kw = new PropKey("64440491-4C8B-11D1-8B70-080036B11A03", 3); var kh = new PropKey("64440491-4C8B-11D1-8B70-080036B11A03", 4);
                    if (i.GetUInt64(ref kd, out d) == 0 && d > 0) { var t = TimeSpan.FromTicks((long)d); r.Add(t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss")); }
                    if (i.GetUInt32(ref kw, out w) == 0 && i.GetUInt32(ref kh, out h) == 0 && w > 0) r.Add(w + " × " + h);
                    return r.Count == 0 ? null : string.Join(", ", r);
                }
                finally { Marshal.ReleaseComObject(o); }
            }
            catch (Exception) { return null; }
        }
    }
}
