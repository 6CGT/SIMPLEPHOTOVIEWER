// Simple Photo Viewer
// 画像の閲覧だけを目的とした、シンプル・プライベート・軽量なフォトビューア。
// ネットワーク通信・テレメトリ・共有・印刷・クラウド連携などは一切ありません。
// 書き込むのはウィンドウサイズの設定ファイル (%APPDATA%\SimplePhotoViewer\settings.ini) だけです。
//
// ビルド: build.bat を実行（Windows 標準の .NET Framework 4.x 付属 csc.exe を使用）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Simple Photo Viewer")]
[assembly: AssemblyDescription("Simple Photo Viewer")]
[assembly: AssemblyProduct("Simple Photo Viewer")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace SimplePhotoViewer
{
    static class AppInfo
    {
        public const string Name = "Simple Photo Viewer";
        public static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".gif", ".bmp" };

        public static bool IsSupported(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            foreach (string e in Extensions)
            {
                if (string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        // ゴミ箱への移動（32bit 版の構造体は 1 バイト詰め、64bit 版は通常の並び）
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        public struct SHFILEOPSTRUCT32
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT64
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        public static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 op);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        public static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 op);

        const uint FO_DELETE = 0x0003;
        const ushort FOF_SILENT = 0x0004;
        const ushort FOF_NOCONFIRMATION = 0x0010;
        const ushort FOF_ALLOWUNDO = 0x0040;
        const ushort FOF_WANTNUKEWARNING = 0x4000;

        // ゴミ箱へ送る。ゴミ箱に入らない（完全削除になる）場合は Windows が確認を出す。
        // 戻り値: true=移動した / false=キャンセルまたは失敗
        public static bool SendToRecycleBin(IntPtr owner, string path)
        {
            ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING;
            string from = path + "\0\0";
            int r;
            bool aborted;
            if (IntPtr.Size == 8)
            {
                SHFILEOPSTRUCT64 op = new SHFILEOPSTRUCT64();
                op.hwnd = owner; op.wFunc = FO_DELETE; op.pFrom = from; op.fFlags = flags;
                r = SHFileOperation64(ref op);
                aborted = op.fAnyOperationsAborted != 0;
            }
            else
            {
                SHFILEOPSTRUCT32 op = new SHFILEOPSTRUCT32();
                op.hwnd = owner; op.wFunc = FO_DELETE; op.pFrom = from; op.fFlags = flags;
                r = SHFileOperation32(ref op);
                aborted = op.fAnyOperationsAborted != 0;
            }
            return r == 0 && !aborted && !File.Exists(path);
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint period);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrRetToBufW(IntPtr pstr, IntPtr pidl, System.Text.StringBuilder pszBuf, uint cchBuf);
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // 起動直後の前面ウィンドウ＝画像をダブルクリックしたエクスプローラー
            try { ExplorerOrder.PreferredWindow = NativeMethods.GetForegroundWindow(); } catch { }
            try { NativeMethods.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length > 0)
            {
                string a = args[0].Trim().ToLowerInvariant();
                if (a == "--register" || a == "/register") return Registration.Register();
                if (a == "--unregister" || a == "/unregister") return Registration.Unregister();
            }

            // 予期しないエラーでもアプリを落とさず、内容を error.log に残す
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                ErrorLog.Report(e.Exception, true);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                ErrorLog.Report(e.ExceptionObject as Exception, false);
            };

            string file = args.Length > 0 ? args[0] : null;
            ViewerForm form;
            try
            {
                form = new ViewerForm(file);
            }
            catch (Exception ex)
            {
                // 設定ファイルが原因で起動できない場合に備え、退避して初期設定で起動し直す
                ErrorLog.Write(ex);
                ErrorLog.BackupSettings();
                try { form = new ViewerForm(file); }
                catch (Exception ex2)
                {
                    ErrorLog.Report(ex2, true);
                    return 1;
                }
                MessageBox.Show("起動時にエラーが発生したため、設定を初期状態に戻しました。\n" +
                                "元の設定は settings.ini.bak に退避しています。\n\n" + ErrorLog.FolderHint,
                                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Application.Run(form);
            return 0;
        }
    }

    // ------------------------------------------------------------------
    // 画像表示コントロール
    // ------------------------------------------------------------------
    class ImageCanvas : Control
    {
        public const float MinZoom = 0.1f;
        public const float MaxZoom = 10f;

        Image image;
        bool animated;
        bool broken;
        float zoom = 1f;
        bool fitMode = true;
        float offX, offY;

        // 縮小表示用の高品質キャッシュ（毎回大きな画像を縮小描画しないため）
        Bitmap cache;
        float cacheZoom = -1f;
        readonly Timer qualityTimer;

        readonly ImageAttributes wrapAttrs;

        // GIF アニメーション（ImageAnimator は 50ms 刻みで遅いため自前で再生）
        const long MaxFrameCacheBytes = 512L * 1024 * 1024;
        readonly Timer animTimer;
        readonly Stopwatch animClock = new Stopwatch();
        Bitmap[] frames;      // デコード済みフレーム（上限内のときだけ保持）
        int[] delays;         // 各フレームの表示時間 (ms)
        int frameIndex;
        long nextFrameDue;
        bool timerPeriodRaised;

        bool dragging;
        Point dragStart;
        float dragOffX, dragOffY;

        public string HintText;
        public event EventHandler ViewChanged;

        public ImageCanvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(32, 32, 32);
            ForeColor = Color.FromArgb(150, 150, 150);

            wrapAttrs = new ImageAttributes();
            wrapAttrs.SetWrapMode(WrapMode.TileFlipXY); // 拡大時の端のにじみ防止

            qualityTimer = new Timer();
            qualityTimer.Interval = 150;
            qualityTimer.Tick += QualityTimer_Tick;

            animTimer = new Timer();
            animTimer.Interval = 5;
            animTimer.Tick += AnimTimer_Tick;
        }

        public Image Image { get { return image; } }
        public float Zoom { get { return zoom; } }
        public bool IsFit { get { return fitMode; } }
        public PointF Center { get { return new PointF(ClientSize.Width / 2f, ClientSize.Height / 2f); } }

        // 画像を開いたときに実際のサイズ (100%) で表示するか
        public bool DefaultActualSize;

        public void SetImage(Image img)
        {
            StopAnimation();
            qualityTimer.Stop();
            DisposeCache();

            image = img;
            broken = false;
            dragging = false;
            animated = false;

            if (image != null)
            {
                animated = SetupAnimation();
                if (DefaultActualSize)
                {
                    fitMode = false;
                    zoom = 1f;
                    offX = (ClientSize.Width - image.Width) / 2f;  // 中央から表示
                    offY = (ClientSize.Height - image.Height) / 2f;
                    ClampOffset();
                }
                else
                {
                    fitMode = true;
                    ApplyFit();
                }
                if (animated) StartAnimation();
                else BuildCache();
            }
            Invalidate();
            RaiseViewChanged();
        }

        public void FitToWindow()
        {
            if (image == null) return;
            fitMode = true;
            ApplyFit();
            ZoomChanged();
        }

        public void SetZoom(float z, PointF anchor)
        {
            if (image == null) return;
            z = Math.Max(MinZoom, Math.Min(MaxZoom, z));
            float ix = (anchor.X - offX) / zoom;
            float iy = (anchor.Y - offY) / zoom;
            zoom = z;
            fitMode = false;
            offX = anchor.X - ix * zoom;
            offY = anchor.Y - iy * zoom;
            ClampOffset();
            ZoomChanged();
        }

        void ApplyFit()
        {
            if (image == null) return;
            float cw = ClientSize.Width, ch = ClientSize.Height;
            if (cw < 1f || ch < 1f) return;
            float z = Math.Min(cw / image.Width, ch / image.Height);
            zoom = Math.Max(MinZoom, Math.Min(MaxZoom, z));
            ClampOffset();
        }

        void ClampOffset()
        {
            if (image == null) return;
            float cw = ClientSize.Width, ch = ClientSize.Height;
            float sw = image.Width * zoom, sh = image.Height * zoom;
            if (sw <= cw) offX = (cw - sw) / 2f;
            else offX = Math.Max(cw - sw, Math.Min(0f, offX));
            if (sh <= ch) offY = (ch - sh) / 2f;
            else offY = Math.Max(ch - sh, Math.Min(0f, offY));
            offX = (float)Math.Round(offX);
            offY = (float)Math.Round(offY);
        }

        void ZoomChanged()
        {
            if (!animated && zoom < 1f && (cache == null || cacheZoom != zoom))
            {
                qualityTimer.Stop();
                qualityTimer.Start();
            }
            Invalidate();
            RaiseViewChanged();
        }

        void RaiseViewChanged()
        {
            EventHandler h = ViewChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        void QualityTimer_Tick(object sender, EventArgs e)
        {
            qualityTimer.Stop();
            if (BuildCache()) Invalidate();
        }

        bool BuildCache()
        {
            if (image == null || animated || broken || zoom >= 1f) return false;
            if (cache != null && cacheZoom == zoom) return false;

            int w = Math.Max(1, (int)Math.Round(image.Width * zoom));
            int h = Math.Max(1, (int)Math.Round(image.Height * zoom));
            Bitmap b = null;
            try
            {
                b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(image, new Rectangle(0, 0, w, h), 0, 0, image.Width, image.Height,
                                GraphicsUnit.Pixel, wrapAttrs);
                }
            }
            catch
            {
                if (b != null) b.Dispose();
                broken = true;
                return true;
            }
            DisposeCache();
            cache = b;
            cacheZoom = zoom;
            return true;
        }

        void DisposeCache()
        {
            if (cache != null) { cache.Dispose(); cache = null; }
            cacheZoom = -1f;
        }

        bool SetupAnimation()
        {
            try
            {
                if (image.RawFormat.Guid != ImageFormat.Gif.Guid) return false;
                int count = image.GetFrameCount(FrameDimension.Time);
                if (count <= 1) return false;

                byte[] raw = null;
                try { raw = image.GetPropertyItem(0x5100).Value; } catch { }
                delays = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int d = (raw != null && raw.Length >= (i + 1) * 4) ? BitConverter.ToInt32(raw, i * 4) * 10 : 100;
                    if (d <= 10) d = 100; // 0～10ms 指定はブラウザと同じく 100ms として扱う
                    delays[i] = d;
                }

                long bytes = (long)image.Width * image.Height * 4 * count;
                frames = bytes <= MaxFrameCacheBytes ? new Bitmap[count] : null;
                frameIndex = 0;
                image.SelectActiveFrame(FrameDimension.Time, 0);
                if (frames != null) frames[0] = ToPArgb(image);
                return true;
            }
            catch
            {
                DisposeFrames();
                delays = null;
                return false;
            }
        }

        void StartAnimation()
        {
            if (!timerPeriodRaised)
            {
                try { NativeMethods.timeBeginPeriod(1); timerPeriodRaised = true; } catch { }
            }
            animClock.Reset();
            animClock.Start();
            nextFrameDue = delays[0];
            animTimer.Start();
        }

        void StopAnimation()
        {
            animTimer.Stop();
            animClock.Stop();
            if (timerPeriodRaised)
            {
                try { NativeMethods.timeEndPeriod(1); } catch { }
                timerPeriodRaised = false;
            }
            DisposeFrames();
            delays = null;
        }

        void AnimTimer_Tick(object sender, EventArgs e)
        {
            if (image == null || delays == null) { animTimer.Stop(); return; }
            long now = animClock.ElapsedMilliseconds;
            if (now < nextFrameDue) return;

            // 経過時間から表示すべきフレームを決める（タイマーの揺れで遅くならない）
            int n = delays.Length;
            int guard = 0;
            while (now >= nextFrameDue && guard++ < n)
            {
                frameIndex = (frameIndex + 1) % n;
                nextFrameDue += delays[frameIndex];
            }
            if (now >= nextFrameDue) nextFrameDue = now + delays[frameIndex]; // 大きく遅れたら再同期

            try
            {
                if (frames == null || frames[frameIndex] == null)
                {
                    image.SelectActiveFrame(FrameDimension.Time, frameIndex);
                    if (frames != null) frames[frameIndex] = ToPArgb(image);
                }
            }
            catch { }
            Invalidate();
        }

        static Bitmap ToPArgb(Image src)
        {
            Bitmap b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            }
            return b;
        }

        void DisposeFrames()
        {
            if (frames == null) return;
            foreach (Bitmap b in frames) if (b != null) b.Dispose();
            frames = null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);

            if (image == null || broken)
            {
                string msg = broken ? "この画像は表示できません" : HintText;
                if (!string.IsNullOrEmpty(msg))
                {
                    TextRenderer.DrawText(g, msg, Font, ClientRectangle, ForeColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                return;
            }

            try
            {
                float sw = image.Width * zoom, sh = image.Height * zoom;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                // 縮小表示：キャッシュを使う（ズーム操作中は古いキャッシュを伸縮して高速表示）
                if (!animated && zoom < 1f && cache != null)
                {
                    if (cacheZoom == zoom)
                    {
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImage(cache, new Rectangle((int)offX, (int)offY, cache.Width, cache.Height));
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(cache, new RectangleF(offX, offY, sw, sh));
                    }
                    return;
                }

                Image srcImg = image;
                if (animated && frames != null && frames[frameIndex] != null) srcImg = frames[frameIndex];

                // 見えている部分だけを描画
                RectangleF dest = new RectangleF(offX, offY, sw, sh);
                RectangleF vis = RectangleF.Intersect(dest, new RectangleF(0f, 0f, ClientSize.Width, ClientSize.Height));
                if (vis.Width <= 0f || vis.Height <= 0f) return;
                RectangleF src = new RectangleF((vis.X - offX) / zoom, (vis.Y - offY) / zoom,
                                                vis.Width / zoom, vis.Height / zoom);

                if (zoom == 1f || zoom >= 4f) g.InterpolationMode = InterpolationMode.NearestNeighbor;
                else if (zoom > 1f || animated) g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                else g.InterpolationMode = InterpolationMode.Bilinear;

                PointF[] pts = {
                    new PointF(vis.Left, vis.Top),
                    new PointF(vis.Right, vis.Top),
                    new PointF(vis.Left, vis.Bottom)
                };
                g.DrawImage(srcImg, pts, src, GraphicsUnit.Pixel, wrapAttrs);
            }
            catch
            {
                broken = true;
                Invalidate();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (image == null || ClientSize.Width < 1 || ClientSize.Height < 1) return;
            if (fitMode)
            {
                ApplyFit();
                ZoomChanged();
            }
            else
            {
                ClampOffset();
                Invalidate();
            }
        }

        bool CanPan()
        {
            if (image == null) return false;
            return image.Width * zoom > ClientSize.Width || image.Height * zoom > ClientSize.Height;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Left && CanPan())
            {
                dragging = true;
                dragStart = e.Location;
                dragOffX = offX;
                dragOffY = offY;
                Cursor = Cursors.SizeAll;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            offX = dragOffX + (e.X - dragStart.X);
            offY = dragOffY + (e.Y - dragStart.Y);
            ClampOffset();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Cursor = Cursors.Default;
            }
        }

        // 実際のサイズ ⇔ ウィンドウに合わせる
        public void ToggleActualSize(PointF anchor)
        {
            if (image == null) return;
            if (fitMode || zoom != 1f) SetZoom(1f, anchor);  // 実際のサイズ（指定位置を中心に）
            else FitToWindow();                              // 元に戻す
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopAnimation();
                animTimer.Dispose();
                qualityTimer.Dispose();
                DisposeCache();
                wrapAttrs.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------
    // メインウィンドウ
    // ------------------------------------------------------------------
    class ViewerForm : Form
    {
        const string TextActualSize = "実際のサイズに拡大";
        const string TextFit = "ウィンドウに合わせてズーム";

        static readonly Color BarBack = Color.FromArgb(43, 43, 43);
        static readonly Color BarFore = Color.FromArgb(220, 220, 220);

        readonly ImageCanvas canvas;
        readonly Panel statusBar;
        readonly Label infoLabel;
        readonly Label zoomLabel;
        readonly Button fitButton;
        readonly Button trashButton;
        readonly Button settingsButton;
        readonly ToolTip toolTip;
        readonly Dictionary<string, string> ini;
        AppConfig config;
        readonly TrackBar zoomSlider;
        readonly float dpiScale;
        readonly string startupPath;

        readonly List<string> files = new List<string>();
        int index = -1;
        MemoryStream currentStream;
        string currentPath;
        long currentFileSize;
        int wheelAccum;
        bool updatingSlider;

        public ViewerForm(string path)
        {
            startupPath = path;
            using (Graphics g = CreateGraphics()) dpiScale = g.DpiX / 96f;
            ini = IniFile.Load();
            config = AppConfig.Load(ini);

            AutoScaleMode = AutoScaleMode.None;
            Font = SystemFonts.MessageBoxFont;
            Text = AppInfo.Name;
            BackColor = Color.FromArgb(32, 32, 32);
            MinimumSize = new Size(S(400), S(240));
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // 画像表示領域
            canvas = new ImageCanvas();
            canvas.Dock = DockStyle.Fill;
            canvas.HintText = "画像ファイルをここにドロップしてください";
            canvas.AllowDrop = true;
            canvas.ViewChanged += delegate { UpdateZoomUi(); };
            canvas.DefaultActualSize = config.DefaultActualSize;
            canvas.MouseWheel += Canvas_MouseWheel;
            canvas.MouseDown += Canvas_MouseDown;
            canvas.MouseDoubleClick += Canvas_MouseDoubleClick;
            canvas.DragEnter += OnDragEnterFiles;
            canvas.DragDrop += OnDragDropFiles;
            DragEnter += OnDragEnterFiles;
            DragDrop += OnDragDropFiles;

            // ステータスバー
            statusBar = new Panel();
            statusBar.Dock = DockStyle.Bottom;
            statusBar.Height = S(32);
            statusBar.BackColor = BarBack;

            infoLabel = new Label();
            infoLabel.TextAlign = ContentAlignment.MiddleLeft;
            infoLabel.ForeColor = BarFore;
            infoLabel.AutoEllipsis = true;
            infoLabel.UseMnemonic = false;

            fitButton = new Button();
            fitButton.FlatStyle = FlatStyle.Flat;
            fitButton.FlatAppearance.BorderSize = 0;
            fitButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 62, 62);
            fitButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(78, 78, 78);
            fitButton.BackColor = BarBack;
            fitButton.ForeColor = BarFore;
            fitButton.TabStop = false;
            fitButton.UseMnemonic = false;
            fitButton.Width = Math.Max(TextRenderer.MeasureText(TextFit, Font).Width,
                                       TextRenderer.MeasureText(TextActualSize, Font).Width) + S(24);
            fitButton.Click += FitButton_Click;

            zoomSlider = new TrackBar();
            zoomSlider.AutoSize = false;
            zoomSlider.Width = S(200);
            zoomSlider.Minimum = 0;
            zoomSlider.Maximum = 1000;
            zoomSlider.SmallChange = 10;
            zoomSlider.LargeChange = 100;
            zoomSlider.TickStyle = TickStyle.None;
            zoomSlider.TabStop = false;
            zoomSlider.BackColor = BarBack;
            zoomSlider.Value = 500;
            zoomSlider.ValueChanged += ZoomSlider_ValueChanged;
            zoomSlider.MouseUp += delegate { canvas.Focus(); };

            zoomLabel = new Label();
            zoomLabel.Width = S(56);
            zoomLabel.TextAlign = ContentAlignment.MiddleRight;
            zoomLabel.ForeColor = BarFore;

            // ゴミ箱ボタン（ステータスバーの中央）
            trashButton = new Button();
            trashButton.FlatStyle = FlatStyle.Flat;
            trashButton.FlatAppearance.BorderSize = 0;
            trashButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 62, 62);
            trashButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(78, 78, 78);
            trashButton.BackColor = BarBack;
            trashButton.TabStop = false;
            trashButton.Size = new Size(S(40), S(28));
            trashButton.Image = MakeTrashIcon(S(18), BarFore);
            trashButton.ImageAlign = ContentAlignment.MiddleCenter;
            trashButton.Click += delegate { DeleteCurrent(); };

            // 設定ボタン（ゴミ箱の左）
            settingsButton = new Button();
            DarkTheme.StyleButton(settingsButton, BarBack);
            settingsButton.TabStop = false;
            settingsButton.Size = trashButton.Size;
            settingsButton.Image = MakeGearIcon(S(18), BarFore);
            settingsButton.ImageAlign = ContentAlignment.MiddleCenter;
            settingsButton.Click += delegate { OpenSettings(); };

            toolTip = new ToolTip();
            toolTip.SetToolTip(trashButton, "ゴミ箱へ移動");
            toolTip.SetToolTip(settingsButton, "設定");
            statusBar.Resize += delegate { LayoutStatusBar(); };

            statusBar.Controls.Add(infoLabel);
            statusBar.Controls.Add(fitButton);
            statusBar.Controls.Add(zoomSlider);
            statusBar.Controls.Add(zoomLabel);
            statusBar.Controls.Add(settingsButton);
            statusBar.Controls.Add(trashButton);
            LayoutStatusBar();

            Controls.Add(canvas);
            Controls.Add(statusBar);

            LoadWindowSettings();
            UpdateZoomUi();
        }

        int S(int v) { return (int)Math.Round(v * dpiScale); }

        // ステータスバーの配置
        //   左: 画像の大きさとファイルサイズ / 中央: 設定・ゴミ箱 / 右: サイズボタン・スライダー・倍率
        //   幅が足りないときは サイズボタン → スライダー の順に隠す
        void LayoutStatusBar()
        {
            int w = statusBar.ClientSize.Width, h = statusBar.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            int padL = S(10), padR = S(8), iconGap = S(12), margin = S(12);

            int bw = trashButton.Width, bh = trashButton.Height;
            int groupW = bw * 2 + iconGap;
            int gx = (w - groupW) / 2, gy = (h - bh) / 2;
            settingsButton.Location = new Point(gx, gy);
            trashButton.Location = new Point(gx + bw + iconGap, gy);
            int groupRight = gx + groupW + margin;

            int right = w - padR;
            int zw = S(56);
            zoomLabel.Bounds = new Rectangle(right - zw, 0, zw, h);
            right -= zw + S(4);

            int fitW = Math.Max(TextRenderer.MeasureText(TextFit, Font).Width,
                                TextRenderer.MeasureText(TextActualSize, Font).Width) + S(24);
            int sliderMax = S(200), sliderMin = S(100);
            int avail = right - groupRight;  // 中央のアイコンと倍率の間の空き
            bool showFit = avail >= fitW + sliderMin;
            bool showSlider = avail >= sliderMin;
            if (showSlider)
            {
                int sliderW = Math.Min(sliderMax, showFit ? avail - fitW : avail);
                zoomSlider.Bounds = new Rectangle(right - sliderW, S(2), sliderW, h - S(4));
                right -= sliderW;
            }
            if (showFit) fitButton.Bounds = new Rectangle(right - fitW, S(2), fitW, h - S(4));

            zoomSlider.Visible = showSlider;
            fitButton.Visible = showFit;

            infoLabel.Bounds = new Rectangle(padL, 0, Math.Max(0, gx - margin - padL), h);
        }

        // 歯車アイコンを線画で描く
        static Bitmap MakeGearIcon(int size, Color color)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (Pen pen = new Pen(color, Math.Max(1.2f, size / 12f)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                pen.LineJoin = LineJoin.Round;
                float c = size / 2f, u = size / 18f;
                float rOuter = 7.6f * u, rInner = 5.6f * u;
                const int teeth = 8;
                List<PointF> pts = new List<PointF>();
                for (int i = 0; i < teeth; i++)
                {
                    double a = i * Math.PI * 2 / teeth;
                    double t = Math.PI / teeth;          // 歯 1 つ分の半分の角度
                    double[] angles = { a - t * 0.95, a - t * 0.45, a + t * 0.45, a + t * 0.95 };
                    float[] radii = { rInner, rOuter, rOuter, rInner };
                    for (int j = 0; j < 4; j++)
                        pts.Add(new PointF(c + (float)(Math.Cos(angles[j]) * radii[j]), c + (float)(Math.Sin(angles[j]) * radii[j])));
                }
                g.DrawPolygon(pen, pts.ToArray());
                float r = 2.4f * u;
                g.DrawEllipse(pen, c - r, c - r, r * 2, r * 2);
            }
            return b;
        }

        void OpenSettings()
        {
            using (SettingsForm f = new SettingsForm(config, dpiScale))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    bool sortChanged = f.Result.SortByName != config.SortByName;
                    config = f.Result;
                    canvas.DefaultActualSize = config.DefaultActualSize;
                    config.Save(ini);
                    IniFile.Save(ini);
                    if (sortChanged && !string.IsNullOrEmpty(currentPath))
                    {
                        BuildFileList(currentPath);  // 並び順を変えたら今のフォルダを並べ直す
                    }
                }
            }
            canvas.Focus();
        }

        // ゴミ箱アイコンを線画で描く（フォントに依存しない）
        static Bitmap MakeTrashIcon(int size, Color color)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (Pen pen = new Pen(color, Math.Max(1.2f, size / 12f)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float u = size / 18f;
                // ふた・取っ手
                g.DrawLine(pen, 2 * u, 4.5f * u, 16 * u, 4.5f * u);
                g.DrawLines(pen, new PointF[] {
                    new PointF(6.5f * u, 4.5f * u), new PointF(6.5f * u, 2 * u),
                    new PointF(11.5f * u, 2 * u), new PointF(11.5f * u, 4.5f * u) });
                // 本体
                g.DrawLines(pen, new PointF[] {
                    new PointF(3.8f * u, 4.5f * u), new PointF(4.8f * u, 16.2f * u),
                    new PointF(13.2f * u, 16.2f * u), new PointF(14.2f * u, 4.5f * u) });
                // 縦線
                g.DrawLine(pen, 7.3f * u, 7.5f * u, 7.6f * u, 13.3f * u);
                g.DrawLine(pen, 10.7f * u, 7.5f * u, 10.4f * u, 13.3f * u);
            }
            return b;
        }

        // 表示中の画像をゴミ箱へ送り、次の画像（末尾なら前の画像）を表示する
        void DeleteCurrent()
        {
            string path = currentPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            if (!NativeMethods.SendToRecycleBin(Handle, path))
            {
                if (File.Exists(path))
                    MessageBox.Show(this, "ゴミ箱へ移動できませんでした。\n" + Path.GetFileName(path),
                                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                canvas.Focus();
                return;
            }

            int removed = FindIndex(path);
            if (removed >= 0) files.RemoveAt(removed);
            else removed = index;

            // 残りの中から存在する画像を探す（後ろ優先、なければ前）
            int next = -1;
            for (int i = Math.Max(0, removed); i < files.Count; i++)
                if (File.Exists(files[i])) { next = i; break; }
            if (next < 0)
                for (int i = Math.Min(removed - 1, files.Count - 1); i >= 0; i--)
                    if (File.Exists(files[i])) { next = i; break; }

            if (next >= 0)
            {
                index = next;
                ShowImage(files[next]);
            }
            else
            {
                index = -1;
                ClearImage();
            }
            canvas.Focus();
        }

        void ClearImage()
        {
            Image oldImg = canvas.Image;
            MemoryStream oldMs = currentStream;
            canvas.HintText = "画像ファイルをここにドロップしてください";
            canvas.SetImage(null);
            if (oldImg != null) oldImg.Dispose();
            if (oldMs != null) oldMs.Dispose();
            currentStream = null;
            currentPath = null;
            currentFileSize = 0;
            Text = AppInfo.Name;
            UpdateInfo();
            UpdateZoomUi();
        }

        // タイトルバーを黒背景・白文字に
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTheme.ApplyTitleBar(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!string.IsNullOrEmpty(startupPath)) OpenFile(startupPath);
            canvas.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveWindowSettings();
            base.OnFormClosing(e);
        }

        // ---------------- 画像の読み込み ----------------

        void OpenFile(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { full = path; }
            BuildFileList(full);
            ShowImage(full);
        }

        void BuildFileList(string path)
        {
            files.Clear();
            index = -1;
            try
            {
                DirectoryInfo di = new DirectoryInfo(Path.GetDirectoryName(path));
                foreach (FileInfo fi in di.GetFiles())
                {
                    if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (AppInfo.IsSupported(fi.Name)) files.Add(fi.FullName);
                }
            }
            catch { }

            if (FindIndex(path) < 0) files.Add(path);
            if (config.SortByName) files.Sort(CompareNatural);
            else SortLikeExplorer(Path.GetDirectoryName(path));
            index = FindIndex(path);
        }

        int FindIndex(string path)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (string.Equals(files[i], path, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        // エクスプローラーで表示中の並び順（名前・サイズ・更新日時・グループ等）に合わせる。
        // 該当フォルダを開いたエクスプローラーが無いときは名前順（自然順）。
        void SortLikeExplorer(string dir)
        {
            List<string> order = null;
            try { order = ExplorerOrder.Get(dir); } catch { order = null; }
            if (order == null || order.Count == 0)
            {
                files.Sort(CompareNatural);
                return;
            }

            Dictionary<string, int> pos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++)
            {
                if (!pos.ContainsKey(order[i])) pos.Add(order[i], i);
            }
            files.Sort(delegate(string a, string b)
            {
                int pa, pb;
                bool ha = pos.TryGetValue(a, out pa);
                bool hb = pos.TryGetValue(b, out pb);
                if (ha && hb) return pa.CompareTo(pb);
                if (ha) return -1;
                if (hb) return 1;
                return CompareNatural(a, b);
            });
        }

        // 自然順ソート（エクスプローラーの名前順と同じ比較）
        static int CompareNatural(string a, string b)
        {
            try { return NativeMethods.StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b)); }
            catch { return string.Compare(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        void ShowImage(string path)
        {
            Image img = null;
            MemoryStream ms = null;
            long size = 0;
            try
            {
                // ファイルをロックしないようメモリに読み込んでから表示
                byte[] data = File.ReadAllBytes(path);
                size = data.LongLength;
                ms = new MemoryStream(data, false);
                img = Image.FromStream(ms, true, false);
                ApplyExifOrientation(img);
            }
            catch
            {
                if (img != null) { img.Dispose(); img = null; }
                if (ms != null) { ms.Dispose(); ms = null; }
            }

            // GDI+ で読めない画像（拡張子と中身が違う WebP など）は Windows 標準の WIC で読む
            if (img == null)
            {
                try { img = WicLoader.Load(path); } catch { img = null; }
            }

            Image oldImg = canvas.Image;
            MemoryStream oldMs = currentStream;

            canvas.HintText = img == null ? "画像を開けませんでした\n" + Path.GetFileName(path) : null;
            canvas.SetImage(img);

            if (oldImg != null) oldImg.Dispose();
            if (oldMs != null) oldMs.Dispose();

            currentStream = ms;
            currentFileSize = size;
            currentPath = path;
            Text = Path.GetFileName(path);
            UpdateInfo();
            UpdateZoomUi();
        }

        // スマホ写真などの EXIF 回転情報を反映
        static void ApplyExifOrientation(Image img)
        {
            try
            {
                if (ImageAnimator.CanAnimate(img)) return;
                if (Array.IndexOf(img.PropertyIdList, 0x0112) < 0) return;
                PropertyItem p = img.GetPropertyItem(0x0112);
                if (p.Value == null || p.Value.Length < 2) return;
                RotateFlipType t;
                switch (BitConverter.ToUInt16(p.Value, 0))
                {
                    case 2: t = RotateFlipType.RotateNoneFlipX; break;
                    case 3: t = RotateFlipType.Rotate180FlipNone; break;
                    case 4: t = RotateFlipType.Rotate180FlipX; break;
                    case 5: t = RotateFlipType.Rotate90FlipX; break;
                    case 6: t = RotateFlipType.Rotate90FlipNone; break;
                    case 7: t = RotateFlipType.Rotate270FlipX; break;
                    case 8: t = RotateFlipType.Rotate270FlipNone; break;
                    default: return;
                }
                img.RotateFlip(t);
            }
            catch { }
        }

        void Navigate(int step)
        {
            int count = files.Count;
            if (count == 0 || step == 0) return;
            int dir = step > 0 ? 1 : -1;
            // 先頭・末尾で止まる（ループしない）
            int i = Math.Max(0, Math.Min(count - 1, index + step));
            if (i == index) return;
            while (i >= 0 && i < count)
            {
                if (File.Exists(files[i]))
                {
                    index = i;
                    ShowImage(files[i]);
                    return;
                }
                i += dir;
            }
        }

        void GoTo(int i)
        {
            if (i < 0 || i >= files.Count || i == index) return;
            index = i;
            ShowImage(files[i]);
        }

        // ---------------- 操作 ----------------

        // 設定の割り当てに従って操作を実行する（dir: -1 = 前/拡大、+1 = 次/縮小）
        void RunAction(int action, int dir, PointF anchor)
        {
            switch ((ViewerAction)action)
            {
                case ViewerAction.Navigate:
                    Navigate(dir);
                    break;
                case ViewerAction.Zoom:
                    if (canvas.Image != null) canvas.SetZoom(canvas.Zoom * (dir < 0 ? 1.25f : 0.8f), anchor);
                    break;
                case ViewerAction.Toggle:
                    canvas.ToggleActualSize(anchor);
                    break;
                case ViewerAction.Delete:
                    DeleteCurrent();
                    break;
            }
        }

        // 一致する割り当てを探す。見つかれば操作番号を返し、dir に方向を入れる
        delegate int Matcher(string code);

        int FindAction(Matcher match, out int dir)
        {
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                if (!config.Enabled[a]) continue;
                foreach (string code in config.Slots[a])
                {
                    if (string.IsNullOrEmpty(code)) continue;
                    int d = match(code);
                    if (d != 0) { dir = d; return a; }
                }
            }
            dir = 0;
            return -1;
        }

        void Canvas_MouseWheel(object sender, MouseEventArgs e)
        {
            if (files.Count == 0 && canvas.Image == null) return; // 画像がないときは何もしない
            Keys mods = ModifierKeys & Keys.Modifiers;
            int delta = e.Delta;
            int dir;
            int a = FindAction(delegate(string c) { return Bindings.MatchWheel(c, mods, delta); }, out dir);
            if (a < 0) return;

            if (a == (int)ViewerAction.Navigate)
            {
                // タッチパッドの細かい入力も 1 ノッチ単位にまとめる
                if (wheelAccum != 0 && Math.Sign(e.Delta) != Math.Sign(wheelAccum)) wheelAccum = 0;
                wheelAccum += e.Delta;
                int steps = wheelAccum / 120;
                if (steps != 0)
                {
                    wheelAccum -= steps * 120;
                    Navigate(-steps);
                }
                return;
            }
            RunAction(a, dir, e.Location);
        }

        void Canvas_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) return; // 左はドラッグ・ダブルクリック用
            Keys mods = ModifierKeys & Keys.Modifiers;
            int dir;
            int a = FindAction(delegate(string c) { return Bindings.MatchMouse(c, e.Button, 1, mods); }, out dir);
            if (a >= 0) RunAction(a, dir, e.Location);
        }

        void Canvas_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Keys mods = ModifierKeys & Keys.Modifiers;
            int dir;
            int a = FindAction(delegate(string c) { return Bindings.MatchMouse(c, MouseButtons.Left, 2, mods); }, out dir);
            if (a >= 0) RunAction(a, dir, e.Location);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int dir;
            int a = FindAction(delegate(string c) { return Bindings.MatchKey(c, keyData); }, out dir);
            if (a >= 0)
            {
                RunAction(a, dir, canvas.Center);
                return true;
            }
            switch (keyData)
            {
                case Keys.Home:
                    GoTo(0);
                    return true;
                case Keys.End:
                    GoTo(files.Count - 1);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void FitButton_Click(object sender, EventArgs e)
        {
            if (canvas.Image == null) return;
            if (canvas.IsFit) canvas.SetZoom(1f, canvas.Center);
            else canvas.FitToWindow();
            canvas.Focus();
        }

        void ZoomSlider_ValueChanged(object sender, EventArgs e)
        {
            if (updatingSlider || canvas.Image == null) return;
            canvas.SetZoom(SliderToZoom(zoomSlider.Value), canvas.Center);
        }

        // スライダー 0～1000 ⇔ 10%～1000%（対数目盛り、中央が 100%）
        static float SliderToZoom(int v)
        {
            if (Math.Abs(v - 500) <= 6) return 1f; // 100% 付近に吸着
            return (float)(0.1 * Math.Pow(100.0, v / 1000.0));
        }

        static int ZoomToSlider(float z)
        {
            int v = (int)Math.Round(1000.0 * Math.Log(z / 0.1) / Math.Log(100.0));
            return Math.Max(0, Math.Min(1000, v));
        }

        void UpdateZoomUi()
        {
            bool has = canvas.Image != null;
            fitButton.Enabled = has;
            trashButton.Enabled = !string.IsNullOrEmpty(currentPath);
            zoomSlider.Enabled = has;
            fitButton.Text = canvas.IsFit ? TextActualSize : TextFit;
            zoomLabel.Text = has
                ? Math.Round(canvas.Zoom * 100f).ToString(CultureInfo.InvariantCulture) + "%"
                : "";
            updatingSlider = true;
            zoomSlider.Value = has ? ZoomToSlider(canvas.Zoom) : 500;
            updatingSlider = false;
        }

        void UpdateInfo()
        {
            Image img = canvas.Image;
            infoLabel.Text = img == null
                ? ""
                : string.Format(CultureInfo.InvariantCulture, "{0}x{1}  {2}", img.Width, img.Height, FormatSize(currentFileSize));
        }

        static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024L)
                return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + "MB";
            if (bytes >= 1024L)
                return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + "KB";
            return bytes.ToString(CultureInfo.InvariantCulture) + "B";
        }

        void OnDragEnterFiles(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDragDropFiles(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length > 0 && File.Exists(paths[0])) OpenFile(paths[0]);
        }

        // ---------------- ウィンドウサイズの保存・復元 ----------------

        void LoadWindowSettings()
        {
            Size = new Size(S(1000), S(700));
            StartPosition = FormStartPosition.CenterScreen;
            try
            {
                int w, h, x, y, m;
                if (IniFile.TryInt(ini, "Width", out w) && IniFile.TryInt(ini, "Height", out h) && w >= 100 && h >= 100)
                    Size = new Size(w, h);

                if (IniFile.TryInt(ini, "X", out x) && IniFile.TryInt(ini, "Y", out y))
                {
                    // 保存位置が画面外（モニター構成が変わった等）なら中央に表示
                    Point probe = new Point(x + Math.Min(S(80), Width / 2), y + S(12));
                    foreach (Screen s in Screen.AllScreens)
                    {
                        if (s.WorkingArea.Contains(probe))
                        {
                            StartPosition = FormStartPosition.Manual;
                            Location = new Point(x, y);
                            break;
                        }
                    }
                }

                if (IniFile.TryInt(ini, "Maximized", out m) && m == 1) WindowState = FormWindowState.Maximized;
            }
            catch { }
        }

        void SaveWindowSettings()
        {
            try
            {
                Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                ini["Width"] = b.Width.ToString(CultureInfo.InvariantCulture);
                ini["Height"] = b.Height.ToString(CultureInfo.InvariantCulture);
                ini["X"] = b.X.ToString(CultureInfo.InvariantCulture);
                ini["Y"] = b.Y.ToString(CultureInfo.InvariantCulture);
                ini["Maximized"] = WindowState == FormWindowState.Maximized ? "1" : "0";
                config.Save(ini);
                IniFile.Save(ini);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------
    // エラーの記録 (%APPDATA%\SimplePhotoViewer\error.log)
    // ------------------------------------------------------------------
    static class ErrorLog
    {
        static bool showing;

        public static string LogPath
        {
            get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(IniFile.Path), "error.log"); }
        }

        public static string FolderHint
        {
            get { return "詳細: " + LogPath; }
        }

        public static void Write(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath));
                string text = "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                              "  " + AppInfo.Name + " " + Assembly.GetExecutingAssembly().GetName().Version +
                              "  " + Environment.OSVersion + (Environment.Is64BitProcess ? " x64" : " x86") + "\r\n" +
                              (ex == null ? "(unknown)" : ex.ToString()) + "\r\n\r\n";
                File.AppendAllText(LogPath, text);
            }
            catch { }
        }

        // 記録して知らせる（アプリは続行）
        public static void Report(Exception ex, bool showDialog)
        {
            Write(ex);
            if (!showDialog || showing) return;
            showing = true;
            try
            {
                MessageBox.Show("エラーが発生しました。\n" + (ex == null ? "" : ex.GetType().Name + ": " + ex.Message) +
                                "\n\n" + FolderHint, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
            finally { showing = false; }
        }

        public static void BackupSettings()
        {
            try
            {
                if (!File.Exists(IniFile.Path)) return;
                string bak = IniFile.Path + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(IniFile.Path, bak);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------
    // 設定ファイル (%APPDATA%\SimplePhotoViewer\settings.ini)
    // ------------------------------------------------------------------
    static class IniFile
    {
        public static string Path
        {
            get
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SimplePhotoViewer");
                return System.IO.Path.Combine(dir, "settings.ini");
            }
        }

        public static Dictionary<string, string> Load()
        {
            Dictionary<string, string> v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(Path)) return v;
                foreach (string line in File.ReadAllLines(Path))
                {
                    int p = line.IndexOf('=');
                    if (p <= 0) continue;
                    v[line.Substring(0, p).Trim()] = line.Substring(p + 1).Trim();
                }
            }
            catch { }
            return v;
        }

        public static void Save(Dictionary<string, string> v)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                List<string> keys = new List<string>(v.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string k in keys) sb.Append(k).Append('=').Append(v[k]).Append("\r\n");
                File.WriteAllText(Path, sb.ToString());
            }
            catch { }
        }

        public static bool TryInt(Dictionary<string, string> v, string key, out int n)
        {
            n = 0;
            string s;
            return v.TryGetValue(key, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
        }
    }

    // ------------------------------------------------------------------
    // 操作の割り当て
    //   K:<Keys>                   … キー 1 つ（修飾キー込み）
    //   P:<組>:<修飾キー>          … 前/次・拡大/縮小のように 2 方向の組（ホイール、上下キーなど）
    //   M:<ボタン>:<修飾キー>      … マウス操作 1 つ（ダブルクリック、中クリックなど）
    // 組の方向は -1 = 上/前/拡大、+1 = 下/次/縮小
    // ------------------------------------------------------------------
    enum ViewerAction { Navigate = 0, Zoom = 1, Toggle = 2, Delete = 3 }

    static class Bindings
    {
        public const int ActionCount = 4;
        public const int SlotCount = 3;
        public static readonly string[] ActionKeys = { "Navigate", "Zoom", "Toggle", "Delete" };
        public static readonly string[] ActionNames = { "前/次の画像", "画像ズーム", "表示切り替え", "画像の削除" };

        // 2 方向の組として扱えるもの
        public static bool IsPairAction(int action)
        {
            return action == (int)ViewerAction.Navigate || action == (int)ViewerAction.Zoom;
        }

        struct PairKey
        {
            public Keys Key; public int Dir;
            public PairKey(Keys k, int d) { Key = k; Dir = d; }
        }

        static readonly string[] KeyGroups = { "UpDown", "LeftRight", "PageUpDown", "Num2468", "PlusMinus", "SpaceBack" };

        static PairKey[] GroupKeys(string group)
        {
            switch (group)
            {
                case "UpDown": return new PairKey[] { new PairKey(Keys.Up, -1), new PairKey(Keys.Down, 1) };
                case "LeftRight": return new PairKey[] { new PairKey(Keys.Left, -1), new PairKey(Keys.Right, 1) };
                case "PageUpDown": return new PairKey[] { new PairKey(Keys.PageUp, -1), new PairKey(Keys.PageDown, 1) };
                case "Num2468": return new PairKey[] { new PairKey(Keys.NumPad8, -1), new PairKey(Keys.NumPad4, -1),
                                                       new PairKey(Keys.NumPad6, 1), new PairKey(Keys.NumPad2, 1) };
                case "PlusMinus": return new PairKey[] { new PairKey(Keys.Oemplus, -1), new PairKey(Keys.Add, -1),
                                                         new PairKey(Keys.OemMinus, 1), new PairKey(Keys.Subtract, 1) };
                case "SpaceBack": return new PairKey[] { new PairKey(Keys.Back, -1), new PairKey(Keys.Space, 1) };
            }
            return null;
        }

        static string GroupName(string group)
        {
            switch (group)
            {
                case "UpDown": return "上下キー";
                case "LeftRight": return "左右キー";
                case "PageUpDown": return "PageUp/Down";
                case "Num2468": return "Num2468";
                case "PlusMinus": return "+/-キー";
                case "SpaceBack": return "Space/BackSpace";
                case "Wheel": return "マウスホイール";
                case "XButtons": return "マウス戻る/進む";
            }
            return null;
        }

        static string ButtonName(string b)
        {
            switch (b)
            {
                case "Double": return "ダブルクリック";
                case "Middle": return "中クリック";
                case "XButton1": return "マウス戻るボタン";
                case "XButton2": return "マウス進むボタン";
            }
            return null;
        }

        public static string[] DefaultSlots(int action)
        {
            switch ((ViewerAction)action)
            {
                case ViewerAction.Navigate: return new string[] { Pair("Wheel", Keys.None), Pair("UpDown", Keys.None), Pair("Num2468", Keys.None) };
                case ViewerAction.Zoom: return new string[] { Pair("Wheel", Keys.Control), "", "" };
                case ViewerAction.Toggle: return new string[] { Mouse("Double", Keys.None), "", "" };
                default: return new string[] { Key(Keys.Delete), "", "" };
            }
        }

        static string Key(Keys keyData) { return "K:" + ((int)keyData).ToString(CultureInfo.InvariantCulture); }
        static string Pair(string g, Keys mods) { return "P:" + g + ":" + ((int)mods).ToString(CultureInfo.InvariantCulture); }
        static string Mouse(string b, Keys mods) { return "M:" + b + ":" + ((int)mods).ToString(CultureInfo.InvariantCulture); }

        // 文字列を分解（不正なら false）
        static bool Parse(string code, out char kind, out string name, out Keys mods, out Keys key)
        {
            kind = '\0'; name = null; mods = Keys.None; key = Keys.None;
            if (string.IsNullOrEmpty(code) || code.Length < 3 || code[1] != ':') return false;
            kind = code[0];
            string[] parts = code.Split(new char[] { ':' });
            int n;
            if (kind == 'K')
            {
                if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return false;
                key = (Keys)n & Keys.KeyCode;
                mods = (Keys)n & Keys.Modifiers;
                return key != Keys.None;
            }
            if (kind == 'P' || kind == 'M')
            {
                if (parts.Length != 3 || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return false;
                name = parts[1];
                mods = (Keys)n & Keys.Modifiers;
                return kind == 'P' ? GroupName(name) != null : ButtonName(name) != null;
            }
            return false;
        }

        public static bool IsValid(string code, int action)
        {
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return false;
            return IsPairAction(action) ? kind == 'P' : kind != 'P';
        }

        public static string Display(string code)
        {
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return "";
            string body = kind == 'K' ? KeyName(key) : kind == 'P' ? GroupName(name) : ButtonName(name);
            return ModText(mods) + body;
        }

        public static string ModText(Keys mods)
        {
            string s = "";
            if ((mods & Keys.Control) != 0) s += "Ctrl+";
            if ((mods & Keys.Shift) != 0) s += "Shift+";
            if ((mods & Keys.Alt) != 0) s += "Alt+";
            return s;
        }

        public static string KeyName(Keys k)
        {
            if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString(CultureInfo.InvariantCulture);
            if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num" + ((int)(k - Keys.NumPad0)).ToString(CultureInfo.InvariantCulture);
            switch (k)
            {
                case Keys.PageUp: return "PageUp";
                case Keys.PageDown: return "PageDown";
                case Keys.Back: return "BackSpace";
                case Keys.Enter: return "Enter";
                case Keys.Up: return "↑";
                case Keys.Down: return "↓";
                case Keys.Left: return "←";
                case Keys.Right: return "→";
                case Keys.Oemplus: return ";";
                case Keys.OemMinus: return "-";
                case Keys.Oemcomma: return ",";
                case Keys.OemPeriod: return ".";
                case Keys.Add: return "Num+";
                case Keys.Subtract: return "Num-";
                case Keys.Multiply: return "Num*";
                case Keys.Divide: return "Num/";
                case Keys.Decimal: return "Num.";
            }
            return k.ToString();
        }

        // ---- 入力 → 割り当てコード（設定画面での取り込み） ----

        public static string FromKey(Keys keyData, bool pair, out string error)
        {
            error = null;
            Keys key = keyData & Keys.KeyCode, mods = keyData & Keys.Modifiers;
            if (!pair) return Key(keyData);
            foreach (string g in KeyGroups)
                foreach (PairKey pk in GroupKeys(g))
                    if (pk.Key == key) return Pair(g, mods);
            error = "「" + ModText(mods) + KeyName(key) + "」は前後の組にできません。上下・左右・PageUp/Down・テンキー(2468)・+/-・Space/BackSpace のどれかを押してください。";
            return null;
        }

        public static string FromWheel(Keys mods, bool pair, out string error)
        {
            error = null;
            if (pair) return Pair("Wheel", mods);
            error = "マウスホイールは「前/次の画像」「画像ズーム」にだけ割り当てられます。";
            return null;
        }

        public static string FromMouse(MouseButtons button, int clicks, Keys mods, bool pair, out string error)
        {
            error = null;
            if (button == MouseButtons.XButton1 || button == MouseButtons.XButton2)
            {
                if (pair) return Pair("XButtons", mods);
                return Mouse(button == MouseButtons.XButton1 ? "XButton1" : "XButton2", mods);
            }
            if (pair)
            {
                error = "この操作には前後の組になる入力（ホイール、上下キーなど）を割り当ててください。";
                return null;
            }
            if (button == MouseButtons.Left && clicks >= 2) return Mouse("Double", mods);
            if (button == MouseButtons.Middle) return Mouse("Middle", mods);
            return null;
        }

        // ---- 実際の入力との照合（0 = 一致しない、それ以外は方向。単発操作は 1） ----

        public static int MatchKey(string code, Keys keyData)
        {
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return 0;
            Keys inKey = keyData & Keys.KeyCode, inMods = keyData & Keys.Modifiers;
            if (inMods != mods) return 0;
            if (kind == 'K') return key == inKey ? 1 : 0;
            if (kind == 'P')
            {
                PairKey[] ks = GroupKeys(name);
                if (ks == null) return 0;
                foreach (PairKey pk in ks) if (pk.Key == inKey) return pk.Dir;
            }
            return 0;
        }

        public static int MatchWheel(string code, Keys inMods, int delta)
        {
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return 0;
            if (kind != 'P' || name != "Wheel" || mods != inMods || delta == 0) return 0;
            return delta > 0 ? -1 : 1;
        }

        public static int MatchMouse(string code, MouseButtons button, int clicks, Keys inMods)
        {
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return 0;
            if (mods != inMods) return 0;
            if (kind == 'P' && name == "XButtons")
            {
                if (button == MouseButtons.XButton1) return -1;
                if (button == MouseButtons.XButton2) return 1;
                return 0;
            }
            if (kind != 'M') return 0;
            switch (name)
            {
                case "Double": return button == MouseButtons.Left && clicks >= 2 ? 1 : 0;
                case "Middle": return button == MouseButtons.Middle ? 1 : 0;
                case "XButton1": return button == MouseButtons.XButton1 ? 1 : 0;
                case "XButton2": return button == MouseButtons.XButton2 ? 1 : 0;
            }
            return 0;
        }

        // 割り当てが実際に反応する入力の一覧（重複チェック用）
        static List<string> Inputs(string code)
        {
            List<string> r = new List<string>();
            char kind; string name; Keys mods, key;
            if (!Parse(code, out kind, out name, out mods, out key)) return r;
            string m = ((int)mods).ToString(CultureInfo.InvariantCulture);
            if (kind == 'K') r.Add("K:" + ((int)(key | mods)).ToString(CultureInfo.InvariantCulture));
            else if (kind == 'M') r.Add(name == "XButton1" || name == "XButton2" ? "B:" + name + ":" + m : "M:" + name + ":" + m);
            else if (name == "Wheel") r.Add("W:" + m);
            else if (name == "XButtons") { r.Add("B:XButton1:" + m); r.Add("B:XButton2:" + m); }
            else foreach (PairKey pk in GroupKeys(name)) r.Add("K:" + ((int)(pk.Key | mods)).ToString(CultureInfo.InvariantCulture));
            return r;
        }

        public static bool Overlaps(string a, string b)
        {
            List<string> ia = Inputs(a);
            foreach (string s in Inputs(b)) if (ia.Contains(s)) return true;
            return false;
        }
    }

    class AppConfig
    {
        public bool SortByName;          // false = エクスプローラーの表示順
        public bool DefaultActualSize;   // false = ウィンドウに合わせる
        public bool[] Enabled = new bool[Bindings.ActionCount];
        public string[][] Slots = new string[Bindings.ActionCount][];

        public static AppConfig Defaults()
        {
            AppConfig c = new AppConfig();
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                c.Enabled[a] = true;
                c.Slots[a] = Bindings.DefaultSlots(a);
            }
            return c;
        }

        public AppConfig Clone()
        {
            AppConfig c = new AppConfig();
            c.SortByName = SortByName;
            c.DefaultActualSize = DefaultActualSize;
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                c.Enabled[a] = Enabled[a];
                c.Slots[a] = (string[])Slots[a].Clone();
            }
            return c;
        }

        public static AppConfig Load(Dictionary<string, string> v)
        {
            AppConfig c = Defaults();
            string s;
            if (v.TryGetValue("SortOrder", out s)) c.SortByName = s == "Name";
            if (v.TryGetValue("DefaultView", out s)) c.DefaultActualSize = s == "Actual";
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                string k = Bindings.ActionKeys[a];
                if (v.TryGetValue(k + ".Enabled", out s)) c.Enabled[a] = s != "0";
                bool any = false;
                for (int i = 0; i < Bindings.SlotCount; i++) if (v.ContainsKey(k + "." + (i + 1))) any = true;
                if (!any) continue; // 未保存ならデフォルトのまま
                for (int i = 0; i < Bindings.SlotCount; i++)
                {
                    string code;
                    v.TryGetValue(k + "." + (i + 1), out code);
                    c.Slots[a][i] = Bindings.IsValid(code, a) ? code : "";
                }
            }
            return c;
        }

        public void Save(Dictionary<string, string> v)
        {
            v["SortOrder"] = SortByName ? "Name" : "Explorer";
            v["DefaultView"] = DefaultActualSize ? "Actual" : "Fit";
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                string k = Bindings.ActionKeys[a];
                v[k + ".Enabled"] = Enabled[a] ? "1" : "0";
                for (int i = 0; i < Bindings.SlotCount; i++) v[k + "." + (i + 1)] = Slots[a][i] ?? "";
            }
        }
    }

    static class DarkTheme
    {
        public static readonly Color Back = Color.FromArgb(32, 32, 32);
        public static readonly Color Panel = Color.FromArgb(43, 43, 43);
        public static readonly Color Field = Color.FromArgb(52, 52, 52);
        public static readonly Color Hover = Color.FromArgb(62, 62, 62);
        public static readonly Color Pressed = Color.FromArgb(78, 78, 78);
        public static readonly Color Fore = Color.FromArgb(225, 225, 225);
        public static readonly Color Dim = Color.FromArgb(140, 140, 140);
        public static readonly Color Accent = Color.FromArgb(76, 160, 255);

        // タイトルバーを黒背景・白文字に
        public static void ApplyTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0)   // DWMWA_USE_IMMERSIVE_DARK_MODE
                    NativeMethods.DwmSetWindowAttribute(hwnd, 19, ref on, 4);        // 旧 Windows 10 用
                int caption = 0x00202020;                                            // COLORREF (0x00BBGGRR)
                NativeMethods.DwmSetWindowAttribute(hwnd, 35, ref caption, 4);       // DWMWA_CAPTION_COLOR (Win11)
                int text = 0x00FFFFFF;
                NativeMethods.DwmSetWindowAttribute(hwnd, 36, ref text, 4);          // DWMWA_TEXT_COLOR (Win11)
            }
            catch { }
        }

        public static void StyleButton(Button b, Color back)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Hover;
            b.FlatAppearance.MouseDownBackColor = Pressed;
            b.BackColor = back;
            b.ForeColor = Fore;
            b.UseMnemonic = false;
        }
    }

    // ------------------------------------------------------------------
    // キー入力の枠（クリックして押したキー・マウス操作を取り込む。Esc で消去）
    // ------------------------------------------------------------------
    class BindingBox : Control
    {
        string code = "";
        bool capturing;

        public bool PairMode;
        public event EventHandler CodeChanged;
        public Action<string> ShowHint;

        public BindingBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
        }

        public string Code
        {
            get { return code; }
            set { code = value ?? ""; Invalidate(); }
        }

        void StartCapture()
        {
            capturing = true;
            Focus();
            if (ShowHint != null) ShowHint("割り当てるキーやマウス操作を入力してください（Esc で消去、右クリックで取り消し）");
            Invalidate();
        }

        void EndCapture()
        {
            if (!capturing) return;
            capturing = false;
            if (ShowHint != null) ShowHint("");
            Invalidate();
        }

        void Accept(string newCode, string error)
        {
            if (newCode == null)
            {
                if (error != null && ShowHint != null) ShowHint(error);
                return; // 取り込み待ちを続ける
            }
            capturing = false;
            if (ShowHint != null) ShowHint("");
            code = newCode;
            Invalidate();
            EventHandler h = CodeChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return capturing || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!capturing)
            {
                if (e.KeyCode == Keys.Space) { StartCapture(); e.Handled = true; }
                return;
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            Keys k = e.KeyCode;
            if (k == Keys.ShiftKey || k == Keys.ControlKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin)
            {
                Invalidate(); // 押している修飾キーを表示
                return;
            }
            if (k == Keys.Escape && e.Modifiers == Keys.None)
            {
                Accept("", null);
                return;
            }
            string err;
            Accept(Bindings.FromKey(e.KeyData, PairMode, out err), err);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (capturing) Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!capturing)
            {
                if (e.Button == MouseButtons.Left) StartCapture();
                return;
            }
            if (e.Button == MouseButtons.Right) { EndCapture(); return; }
            if (e.Button == MouseButtons.Left && e.Clicks < 2) return; // ダブルクリックの 2 回目を待つ
            string err;
            string c = Bindings.FromMouse(e.Button, e.Clicks, ModifierKeys & Keys.Modifiers, PairMode, out err);
            if (c != null || err != null) Accept(c, err);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
            base.OnMouseWheel(e);
            if (!capturing) return;
            string err;
            Accept(Bindings.FromWheel(ModifierKeys & Keys.Modifiers, PairMode, out err), err);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            EndCapture();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) EndCapture();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = !Enabled ? Color.FromArgb(38, 38, 38) : capturing ? Color.FromArgb(30, 52, 80) : DarkTheme.Field;
            g.Clear(back);
            Color border = capturing ? DarkTheme.Accent : Color.FromArgb(70, 70, 70);
            using (Pen p = new Pen(border, capturing ? 2f : 1f))
                g.DrawRectangle(p, capturing ? 1 : 0, capturing ? 1 : 0, Width - (capturing ? 2 : 1), Height - (capturing ? 2 : 1));

            string text;
            Color fore;
            if (capturing)
            {
                text = Bindings.ModText(ModifierKeys & Keys.Modifiers) + "…";
                fore = DarkTheme.Accent;
            }
            else
            {
                text = Bindings.Display(code);
                fore = Enabled ? DarkTheme.Fore : Color.FromArgb(95, 95, 95);
            }
            TextRenderer.DrawText(g, text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    // ------------------------------------------------------------------
    // 設定画面
    // ------------------------------------------------------------------
    class SettingsForm : Form
    {
        readonly float dpiScale;
        AppConfig cfg;
        readonly ComboBox sortCombo, viewCombo;
        readonly CheckBox[] checks = new CheckBox[Bindings.ActionCount];
        readonly BindingBox[,] boxes = new BindingBox[Bindings.ActionCount, Bindings.SlotCount];
        readonly Label hint;
        bool loading;

        public AppConfig Result { get { return cfg; } }

        int S(int v) { return (int)Math.Round(v * dpiScale); }

        public SettingsForm(AppConfig current, float dpi)
        {
            dpiScale = dpi;
            cfg = current.Clone();

            AutoScaleMode = AutoScaleMode.None;
            Font = SystemFonts.MessageBoxFont;
            Text = "設定";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = DarkTheme.Back;
            ForeColor = DarkTheme.Fore;

            int left = S(16), labelW = S(130), checkW = S(28), boxW = S(160), boxH = S(28), gap = S(8);
            int colCheck = left + labelW;
            int colBox = colCheck + checkW;
            int width = colBox + Bindings.SlotCount * boxW + (Bindings.SlotCount - 1) * gap + left;
            int y = S(18);

            sortCombo = AddCombo("画像の並び順", new string[] { "名前順", "エクスプローラーの表示順" }, left, colCheck, ref y);
            viewCombo = AddCombo("デフォルトの表示", new string[] { "ウィンドウに合わせる", "実際のサイズで表示" }, left, colCheck, ref y);

            y += S(10);
            Label head = new Label();
            head.AutoSize = true;
            head.Text = "操作の割り当て　（枠をクリックしてキーやマウス操作を入力 / Esc で消去）";
            head.ForeColor = DarkTheme.Dim;
            head.Location = new Point(left, y);
            Controls.Add(head);
            y += S(28);

            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                Label l = new Label();
                l.Text = Bindings.ActionNames[a];
                l.AutoSize = false;
                l.TextAlign = ContentAlignment.MiddleLeft;
                l.Bounds = new Rectangle(left, y, labelW, boxH);
                Controls.Add(l);

                CheckBox cb = new CheckBox();
                cb.Bounds = new Rectangle(colCheck, y, checkW, boxH);
                int action = a;
                cb.CheckedChanged += delegate { OnCheckChanged(action); };
                checks[a] = cb;
                Controls.Add(cb);

                for (int i = 0; i < Bindings.SlotCount; i++)
                {
                    BindingBox bb = new BindingBox();
                    bb.Bounds = new Rectangle(colBox + i * (boxW + gap), y, boxW, boxH);
                    bb.PairMode = Bindings.IsPairAction(a);
                    bb.ShowHint = SetHint;
                    int slot = i;
                    bb.CodeChanged += delegate { OnSlotChanged(action, slot); };
                    boxes[a, i] = bb;
                    Controls.Add(bb);
                }
                y += boxH + S(8);
            }

            hint = new Label();
            hint.AutoSize = false;
            hint.Bounds = new Rectangle(left, y + S(2), width - left * 2, S(40));
            hint.ForeColor = Color.FromArgb(240, 200, 110);
            hint.UseMnemonic = false;
            Controls.Add(hint);
            y += S(48);

            Button reset = MakeButton("デフォルトに戻す", left, y, S(150));
            reset.Click += delegate { cfg = AppConfig.Defaults(); RefreshUi(); SetHint("デフォルトに戻しました（OK で確定）"); };

            Button cancel = MakeButton("キャンセル", width - left - S(100), y, S(100));
            cancel.DialogResult = DialogResult.Cancel;
            Button ok = MakeButton("OK", width - left - S(100) * 2 - gap, y, S(100));
            ok.DialogResult = DialogResult.OK;
            ok.BackColor = Color.FromArgb(0, 95, 184);
            ok.FlatAppearance.MouseOverBackColor = Color.FromArgb(25, 115, 205);
            ok.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 80, 160);
            AcceptButton = ok;
            CancelButton = cancel;

            ClientSize = new Size(width, y + S(32) + S(16));
            RefreshUi();
        }

        ComboBox AddCombo(string label, string[] items, int left, int x, ref int y)
        {
            Label l = new Label();
            l.Text = label;
            l.AutoSize = false;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Bounds = new Rectangle(left, y, x - left, S(28));
            Controls.Add(l);

            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.Flat;
            c.BackColor = DarkTheme.Field;
            c.ForeColor = DarkTheme.Fore;
            c.Items.AddRange(items);
            c.Bounds = new Rectangle(x + S(4), y + S(2), S(260), S(24));
            c.SelectedIndexChanged += delegate { if (!loading) ReadCombos(); };
            Controls.Add(c);
            y += S(36);
            return c;
        }

        Button MakeButton(string text, int x, int y, int w)
        {
            Button b = new Button();
            DarkTheme.StyleButton(b, DarkTheme.Field);
            b.Text = text;
            b.Bounds = new Rectangle(x, y, w, S(32));
            Controls.Add(b);
            return b;
        }

        void ReadCombos()
        {
            cfg.SortByName = sortCombo.SelectedIndex == 0;
            cfg.DefaultActualSize = viewCombo.SelectedIndex == 1;
        }

        void RefreshUi()
        {
            loading = true;
            sortCombo.SelectedIndex = cfg.SortByName ? 0 : 1;
            viewCombo.SelectedIndex = cfg.DefaultActualSize ? 1 : 0;
            for (int a = 0; a < Bindings.ActionCount; a++)
            {
                checks[a].Checked = cfg.Enabled[a];
                for (int i = 0; i < Bindings.SlotCount; i++)
                {
                    boxes[a, i].Code = cfg.Slots[a][i];
                    boxes[a, i].Enabled = cfg.Enabled[a];
                }
            }
            loading = false;
        }

        void OnCheckChanged(int a)
        {
            if (loading) return;
            cfg.Enabled[a] = checks[a].Checked;
            for (int i = 0; i < Bindings.SlotCount; i++) boxes[a, i].Enabled = cfg.Enabled[a];
        }

        // 同じ入力が他の枠にあれば、そちらを外す
        void OnSlotChanged(int a, int i)
        {
            string c = boxes[a, i].Code;
            cfg.Slots[a][i] = c;
            if (c.Length == 0) return;
            List<string> moved = new List<string>();
            for (int a2 = 0; a2 < Bindings.ActionCount; a2++)
            {
                for (int i2 = 0; i2 < Bindings.SlotCount; i2++)
                {
                    if (a2 == a && i2 == i) continue;
                    string other = cfg.Slots[a2][i2];
                    if (string.IsNullOrEmpty(other) || !Bindings.Overlaps(c, other)) continue;
                    if (a2 != a) moved.Add("「" + Bindings.Display(other) + "」を「" + Bindings.ActionNames[a2] + "」から外しました");
                    cfg.Slots[a2][i2] = "";
                    boxes[a2, i2].Code = "";
                }
            }
            if (moved.Count > 0) SetHint(string.Join("\n", moved.ToArray()));
        }

        void SetHint(string text)
        {
            hint.Text = text;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTheme.ApplyTitleBar(Handle);
        }
    }

    // ------------------------------------------------------------------
    // エクスプローラーの表示順の取得
    // 開いているエクスプローラーのうち同じフォルダを表示しているものから、
    // 画面に並んでいる順番どおりのファイル一覧を読み取る（読み取りのみ・何も変更しない）
    // ------------------------------------------------------------------
    static class ExplorerOrder
    {
        public static IntPtr PreferredWindow = IntPtr.Zero;

        static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
        static readonly Guid IID_IEnumIDList = new Guid("000214F2-0000-0000-C000-000000000046");
        static readonly Guid IID_IShellFolder = new Guid("000214E6-0000-0000-C000-000000000046");
        const uint SVGIO_ALLVIEW = 0x2;
        const uint SVGIO_FLAG_VIEWORDER = 0x80000000;
        const uint SHGDN_INFOLDER_FORPARSING = 0x8001;

        public static List<string> Get(string dir)
        {
            Type t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return null;
            object shell = null, windows = null;
            try
            {
                shell = Activator.CreateInstance(t);
                windows = Call(shell, "Windows");
                int count = Convert.ToInt32(Prop(windows, "Count"));
                List<string> fallback = null;
                for (int i = 0; i < count; i++)
                {
                    object w = null;
                    try
                    {
                        w = Call(windows, "Item", i);
                        if (w == null) continue;
                        string path = FolderPathOf(w);
                        if (path == null || !SamePath(path, dir)) continue;

                        List<string> order = ViewOrder(w, dir);
                        if (order == null) continue;

                        long hwnd = 0;
                        try { hwnd = Convert.ToInt64(Prop(w, "HWND")); } catch { }
                        if (hwnd != 0 && hwnd == PreferredWindow.ToInt64()) return order;
                        if (fallback == null) fallback = order;
                    }
                    catch { }
                    finally { Release(w); }
                }
                return fallback;
            }
            catch { return null; }
            finally
            {
                Release(windows);
                Release(shell);
            }
        }

        static string FolderPathOf(object w)
        {
            object doc = null, folder = null, self = null;
            try
            {
                doc = Prop(w, "Document");
                folder = Prop(doc, "Folder");
                self = Prop(folder, "Self");
                return Prop(self, "Path") as string;
            }
            catch { return null; }
            finally
            {
                Release(self);
                Release(folder);
                Release(doc);
            }
        }

        static List<string> ViewOrder(object w, string dir)
        {
            IComServiceProvider sp = w as IComServiceProvider;
            if (sp == null) return null;

            IShellBrowser browser = null;
            IFolderView view = null;
            IEnumIDList en = null;
            IShellFolder folder = null;
            IntPtr strret = IntPtr.Zero;
            try
            {
                Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
                IntPtr p;
                sp.QueryService(ref sid, ref iid, out p);
                browser = (IShellBrowser)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);

                object v;
                browser.QueryActiveShellView(out v);
                view = (IFolderView)v;

                Guid iidFolder = IID_IShellFolder;
                view.GetFolder(ref iidFolder, out p);
                folder = (IShellFolder)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);

                Guid iidEnum = IID_IEnumIDList;
                view.Items(SVGIO_ALLVIEW | SVGIO_FLAG_VIEWORDER, ref iidEnum, out p);
                en = (IEnumIDList)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);

                List<string> list = new List<string>();
                strret = Marshal.AllocCoTaskMem(1024);
                System.Text.StringBuilder sb = new System.Text.StringBuilder(1024);
                IntPtr pidl;
                uint fetched;
                while (en.Next(1, out pidl, out fetched) == 0 && fetched == 1)
                {
                    try
                    {
                        folder.GetDisplayNameOf(pidl, SHGDN_INFOLDER_FORPARSING, strret);
                        sb.Length = 0;
                        if (NativeMethods.StrRetToBufW(strret, pidl, sb, (uint)sb.Capacity) == 0)
                            list.Add(Path.Combine(dir, sb.ToString()));
                    }
                    catch { }
                    finally { Marshal.FreeCoTaskMem(pidl); }
                }
                return list;
            }
            catch { return null; }
            finally
            {
                if (strret != IntPtr.Zero) Marshal.FreeCoTaskMem(strret);
                Release(en);
                Release(folder);
                Release(view);
                Release(browser);
            }
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd(new char[] { '\\' }), Path.GetFullPath(b).TrimEnd(new char[] { '\\' }),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static object Prop(object o, string name)
        {
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        }

        static object Call(object o, string name, params object[] args)
        {
            return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        }

        static void Release(object o)
        {
            if (o == null || !Marshal.IsComObject(o)) return;
            try { Marshal.ReleaseComObject(o); } catch { }
        }
    }

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IComServiceProvider
    {
        void QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object ppshv);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        void GetCurrentViewMode();
        void SetCurrentViewMode();
        void GetFolder(ref Guid riid, out IntPtr ppv);
        void Item();
        void ItemCount();
        void Items(uint uFlags, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumIDList
    {
        [PreserveSig]
        int Next(uint celt, out IntPtr rgelt, out uint pceltFetched);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        void GetUIObjectOf();
        void GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
    }

    // ------------------------------------------------------------------
    // WIC (Windows Imaging Component) による読み込み
    // Windows に入っているコーデック（WebP など）で、GDI+ が読めない画像を表示する
    // ------------------------------------------------------------------
    static class WicLoader
    {
        static readonly Guid CLSID_WICImagingFactory = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
        static readonly Guid GUID_WICPixelFormat32bppPBGRA = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
        const uint GENERIC_READ = 0x80000000;

        public static Bitmap Load(string path)
        {
            IWICImagingFactory factory = null;
            IWICBitmapDecoder decoder = null;
            IWICBitmapSource frame = null;
            IWICFormatConverter conv = null;
            try
            {
                factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_WICImagingFactory));
                factory.CreateDecoderFromFilename(path, IntPtr.Zero, GENERIC_READ, 0, out decoder);
                decoder.GetFrame(0, out frame);
                factory.CreateFormatConverter(out conv);
                Guid fmt = GUID_WICPixelFormat32bppPBGRA;
                conv.Initialize(frame, ref fmt, 0, IntPtr.Zero, 0.0, 0);

                uint w, h;
                conv.GetSize(out w, out h);
                Bitmap bmp = new Bitmap((int)w, (int)h, PixelFormat.Format32bppPArgb);
                bool ok = false;
                try
                {
                    BitmapData bd = bmp.LockBits(new Rectangle(0, 0, (int)w, (int)h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try { conv.CopyPixels(IntPtr.Zero, (uint)bd.Stride, (uint)((long)bd.Stride * h), bd.Scan0); }
                    finally { bmp.UnlockBits(bd); }
                    ok = true;
                    return bmp;
                }
                finally
                {
                    if (!ok) bmp.Dispose();
                }
            }
            finally
            {
                Release(conv);
                Release(frame);
                Release(decoder);
                Release(factory);
            }
        }

        static void Release(object o)
        {
            if (o == null) return;
            try { Marshal.ReleaseComObject(o); } catch { }
        }
    }

    // 使うメソッドまでの vtable 順に宣言（未使用メソッドは順番合わせのためのダミー）
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        void CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string wzFilename, IntPtr pguidVendor,
                                       uint dwDesiredAccess, int metadataOptions, out IWICBitmapDecoder ppIDecoder);
        void CreateDecoderFromStream();
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        void CreateFormatConverter(out IWICFormatConverter ppIFormatConverter);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount(out uint pCount);
        void GetFrame(uint index, out IWICBitmapSource ppIBitmapFrame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        void GetSize(out uint puiWidth, out uint puiHeight);
        void GetPixelFormat(out Guid pPixelFormat);
        void GetResolution(out double pDpiX, out double pDpiY);
        void CopyPalette(IntPtr pIPalette);
        void CopyPixels(IntPtr prc, uint cbStride, uint cbBufferSize, IntPtr pbBuffer);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICFormatConverter
    {
        void GetSize(out uint puiWidth, out uint puiHeight);
        void GetPixelFormat(out Guid pPixelFormat);
        void GetResolution(out double pDpiX, out double pDpiY);
        void CopyPalette(IntPtr pIPalette);
        void CopyPixels(IntPtr prc, uint cbStride, uint cbBufferSize, IntPtr pbBuffer);
        void Initialize(IWICBitmapSource pISource, [In] ref Guid dstFormat, int dither,
                        IntPtr pIPalette, double alphaThresholdPercent, int paletteTranslate);
        void CanConvert();
    }

    // ------------------------------------------------------------------
    // 「既定のアプリ」への登録（現在のユーザーのみ・管理者権限不要）
    // ------------------------------------------------------------------
    static class Registration
    {
        const string AppKey = @"Software\SimplePhotoViewer";
        const string CapabilitiesKey = AppKey + @"\Capabilities";
        // エクスプローラーのサムネイル: Windows 標準の Photo Thumbnail Provider を明示的に関連付け
        const string ThumbnailShellEx = @"ShellEx\{e357fccd-a995-4576-b01f-234630154e96}";
        const string PhotoThumbnailProvider = "{C7657C4A-9F68-40fa-A4DF-96BC08EB3551}";
        const int SHCNE_ASSOCCHANGED = 0x08000000;

        static string ProgId(string ext) { return "SimplePhotoViewer" + ext; }

        static string TypeName(string ext)
        {
            switch (ext)
            {
                case ".jpg":
                case ".jpeg": return "JPEG 画像";
                case ".png": return "PNG 画像";
                case ".gif": return "GIF 画像";
                default: return "BMP 画像";
            }
        }

        static string LegacyProgId(string ext)
        {
            switch (ext)
            {
                case ".jpg":
                case ".jpeg": return "jpegfile";
                case ".png": return "pngfile";
                case ".gif": return "giffile";
                default: return "Paint.Picture";
            }
        }

        // 一覧表示時のアイコンは Windows 標準の画像アイコンを流用
        static string FindIcon(string ext)
        {
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(LegacyProgId(ext) + @"\DefaultIcon"))
                {
                    if (k != null)
                    {
                        string v = k.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
            }
            catch { }
            return @"%SystemRoot%\System32\imageres.dll,-72";
        }

        public static int Register()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string exeName = Path.GetFileName(exe);
                string cmd = "\"" + exe + "\" \"%1\"";
                RegistryKey cu = Registry.CurrentUser;

                foreach (string ext in AppInfo.Extensions)
                {
                    string pid = ProgId(ext);
                    using (RegistryKey k = cu.CreateSubKey(@"Software\Classes\" + pid))
                    {
                        k.SetValue("", TypeName(ext));
                        using (RegistryKey ic = k.CreateSubKey("DefaultIcon"))
                            ic.SetValue("", FindIcon(ext), RegistryValueKind.ExpandString);
                        using (RegistryKey c = k.CreateSubKey(@"shell\open\command"))
                            c.SetValue("", cmd);
                        using (RegistryKey t = k.CreateSubKey(ThumbnailShellEx))
                            t.SetValue("", PhotoThumbnailProvider);
                    }
                    using (RegistryKey k = cu.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids"))
                        k.SetValue(pid, "");
                    using (RegistryKey k = cu.CreateSubKey(CapabilitiesKey + @"\FileAssociations"))
                        k.SetValue(ext, pid);
                }

                using (RegistryKey k = cu.CreateSubKey(CapabilitiesKey))
                {
                    k.SetValue("ApplicationName", AppInfo.Name);
                    k.SetValue("ApplicationDescription", "シンプルで軽量な画像ビューア");
                }
                using (RegistryKey k = cu.CreateSubKey(@"Software\RegisteredApplications"))
                    k.SetValue(AppInfo.Name, CapabilitiesKey);

                using (RegistryKey k = cu.CreateSubKey(@"Software\Classes\Applications\" + exeName))
                {
                    k.SetValue("FriendlyAppName", AppInfo.Name);
                    using (RegistryKey c = k.CreateSubKey(@"shell\open\command"))
                        c.SetValue("", cmd);
                    using (RegistryKey st = k.CreateSubKey("SupportedTypes"))
                        foreach (string ext in AppInfo.Extensions) st.SetValue(ext, "");
                }

                NativeMethods.SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);

                MessageBox.Show(
                    "登録しました。\n\n" +
                    "このあと開く「既定のアプリ」画面で、.jpg / .jpeg / .png / .gif / .bmp の既定を「" +
                    AppInfo.Name + "」に変更してください。\n\n" +
                    "※ exe を別の場所へ移動した場合は、もう一度登録してください。",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);

                try { Process.Start("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(AppInfo.Name)); }
                catch { try { Process.Start("ms-settings:defaultapps"); } catch { } }
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("登録に失敗しました。\n" + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        public static int Unregister()
        {
            try
            {
                RegistryKey cu = Registry.CurrentUser;
                foreach (string ext in AppInfo.Extensions)
                {
                    string pid = ProgId(ext);
                    cu.DeleteSubKeyTree(@"Software\Classes\" + pid, false);
                    using (RegistryKey k = cu.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids", true))
                        if (k != null) k.DeleteValue(pid, false);
                }
                using (RegistryKey k = cu.OpenSubKey(@"Software\RegisteredApplications", true))
                    if (k != null) k.DeleteValue(AppInfo.Name, false);
                cu.DeleteSubKeyTree(AppKey, false);
                cu.DeleteSubKeyTree(@"Software\Classes\Applications\" + Path.GetFileName(Application.ExecutablePath), false);

                NativeMethods.SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
                MessageBox.Show("登録を解除しました。", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("登録解除に失敗しました。\n" + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
