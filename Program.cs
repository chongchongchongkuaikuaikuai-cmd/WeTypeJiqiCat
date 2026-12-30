using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using Microsoft.Win32;

namespace WeTypeJiqiCat;

internal static class Program
{
    private const string MutexName = "Global\\WeTypeJiqiCat_SingleInstance_v1";
    private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunAppName = "WeTypeJiqiCat";

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            return RunSelfTest();
        }

        using var mutex = new Mutex(true, MutexName, out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("「极其猫条·微信输入法伴侣」已经在后台运行啦，请看右下角系统托盘图标。",
                "极其猫条", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        Application.Run(new CompanionContext());
        return 0;
    }

    private static int RunSelfTest()
    {
        try
        {
            var cfg = AppConfig.Load();
            string ssfPath = ResolveSkinPath(cfg);
            Console.WriteLine($"SSF={ssfPath}");
            using var pack = SkinPack.LoadFromSsf(ssfPath);
            Console.WriteLine($"H_FRAMES={pack.HorizontalFrames.Count} ({pack.HorizontalFrames[0].Image.Width}x{pack.HorizontalFrames[0].Image.Height}, delay={pack.HorizontalFrames[0].DelayMs}ms)");
            Console.WriteLine($"V_FRAMES={pack.VerticalFrames.Count} ({pack.VerticalFrames[0].Image.Width}x{pack.VerticalFrames[0].Image.Height}, delay={pack.VerticalFrames[0].DelayMs}ms)");
            Console.WriteLine($"BAR_HEAD={(pack.StatusBarHead != null ? $"{pack.StatusBarHead.Width}x{pack.StatusBarHead.Height}" : "null")}");

            // Render test composites on simulated light & dark WeType candidate boxes
            string outDir = Path.Combine(AppContext.BaseDirectory, "selftest_out");
            Directory.CreateDirectory(outDir);

            void SavePreview(string name, bool vert, int cw, int ch, Color bg, Color fg)
            {
                var frame = vert ? pack.VerticalFrames[0].Image : pack.HorizontalFrames[0].Image;
                var cand = new Rectangle(240, 120, cw, ch);
                var res = SkinCompositor.RenderCandidateOverlay(frame, vert, cand, cfg);
                using var canvas = new Bitmap(res.Surface.Width + 60, res.Surface.Height + 60, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(canvas))
                {
                    g.Clear(Color.FromArgb(42, 45, 56));
                    int ox = 30;
                    int oy = 30;
                    int localCandX = ox + (cand.Left - res.ScreenX);
                    int localCandY = oy + (cand.Top - res.ScreenY);
                    using (var b = new SolidBrush(bg))
                        g.FillRectangle(b, localCandX, localCandY, cw, ch);
                    using (var font = new Font("Microsoft YaHei", 13))
                    using (var tb = new SolidBrush(fg))
                        g.DrawString(vert ? "jiqi\n1.极其\n2.机器\n3.集齐" : "jiqi  1.极其  2.机器  3.集齐  4.鸡器", font, tb, localCandX + 10, localCandY + 10);
                    g.DrawImage(res.Surface, ox, oy);
                }
                res.Surface.Dispose();
                canvas.Save(Path.Combine(outDir, name), ImageFormat.Png);
            }

            SavePreview("preview_h_single_light.png", false, 520, 46, Color.White, Color.FromArgb(40, 40, 40));
            SavePreview("preview_h_two_light.png", false, 460, 82, Color.White, Color.FromArgb(40, 40, 40));
            SavePreview("preview_h_single_dark.png", false, 520, 46, Color.FromArgb(32, 34, 42), Color.FromArgb(235, 238, 245));
            SavePreview("preview_v_light.png", true, 148, 220, Color.White, Color.FromArgb(40, 40, 40));
            Console.WriteLine($"SELFTEST_PASS OUT={outDir}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SELFTEST_FAIL: {ex}");
            return 1;
        }
    }

    public static string ResolveSkinPath(AppConfig cfg)
    {
        string p = Path.IsPathRooted(cfg.SkinFile)
            ? cfg.SkinFile
            : Path.Combine(AppContext.BaseDirectory, cfg.SkinFile);
        if (File.Exists(p)) return p;

        string skinsDir = Path.Combine(AppContext.BaseDirectory, "skins");
        if (Directory.Exists(skinsDir))
        {
            var first = Directory.GetFiles(skinsDir, "*.ssf").FirstOrDefault();
            if (first != null) return first;
        }
        throw new FileNotFoundException($"找不到皮肤文件: {p}");
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunRegKey, false);
            return k?.GetValue(RunAppName) != null;
        }
        catch { return false; }
    }

    public static void SetAutoStart(bool enabled)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunRegKey, true);
        if (k == null) return;
        if (enabled)
            k.SetValue(RunAppName, $"\"{Environment.ProcessPath}\"");
        else
            k.DeleteValue(RunAppName, false);
    }
}

public sealed class CompanionContext : ApplicationContext
{
    private readonly AppConfig _cfg;
    private readonly SkinPack _skin;
    private readonly LayeredOverlayWindow _candOverlay;
    private readonly LayeredOverlayWindow _barOverlay;
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _tick;
    private readonly NativeMethods.WinEventDelegate _eventProc;
    private readonly IntPtr _winEventHook;

    private IntPtr _candHwnd = IntPtr.Zero;
    private IntPtr _barHwnd = IntPtr.Zero;
    private long _lastHwndScanMs;
    private long _lastFrameAdvanceMs;
    private int _frameIdx;
    private Rectangle _lastCandRect = Rectangle.Empty;
    private Rectangle _lastBarRect = Rectangle.Empty;
    private bool _candVisible;
    private bool _barVisible;
    private bool _forceRedraw = true;
    private SettingsForm? _settingsForm;
    private readonly Stopwatch _sw = Stopwatch.StartNew();

    private static readonly string[] CandClasses = { "WeType.NativeCandidate.Direct2D.v2", "WeType.NativeCandidate.Direct2D" };
    private static readonly string[] BarClasses = { "wetype.statusbar.window" };

    public CompanionContext()
    {
        _cfg = AppConfig.Load();
        _skin = SkinPack.LoadFromSsf(Program.ResolveSkinPath(_cfg));

        _candOverlay = new LayeredOverlayWindow();
        _barOverlay = new LayeredOverlayWindow();

        Icon trayIcon = CreateTrayIcon(_skin.StatusBarHead);
        _tray = new NotifyIcon
        {
            Icon = trayIcon,
            Text = "极其猫条 · 微信输入法动态皮肤",
            Visible = true,
            ContextMenuStrip = BuildMenu()
        };
        _tray.DoubleClick += (_, _) => OpenSettings();

        _eventProc = OnWinEvent;
        _winEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_SHOW,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero, _eventProc, 0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        RefreshTargets();

        _tick = new System.Windows.Forms.Timer { Interval = 16 };
        _tick.Tick += (_, _) => UpdateLoop();
        _tick.Start();

        _tray.ShowBalloonTip(2500, "极其猫条已就位", "现在用微信输入法打字，猫猫就会趴在候选框旁边摇尾巴啦！右键托盘图标可微调。", ToolTipIcon.Info);
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();

        var miEnable = new ToolStripMenuItem("启用猫猫动态皮肤") { Checked = _cfg.Enabled, CheckOnClick = true };
        miEnable.CheckedChanged += (_, _) =>
        {
            _cfg.Enabled = miEnable.Checked;
            _cfg.Save();
            if (!_cfg.Enabled)
            {
                _candOverlay.HideOverlay();
                _barOverlay.HideOverlay();
                _candVisible = _barVisible = false;
            }
            _forceRedraw = true;
        };

        var miBar = new ToolStripMenuItem("显示状态栏猫头") { Checked = _cfg.ShowStatusBarCat, CheckOnClick = true };
        miBar.CheckedChanged += (_, _) =>
        {
            _cfg.ShowStatusBarCat = miBar.Checked;
            _cfg.Save();
            if (!_cfg.ShowStatusBarCat) { _barOverlay.HideOverlay(); _barVisible = false; }
            _forceRedraw = true;
        };

        var miTune = new ToolStripMenuItem("外观与位置微调...");
        miTune.Click += (_, _) => OpenSettings();

        var miAuto = new ToolStripMenuItem("开机自启动") { Checked = Program.IsAutoStartEnabled(), CheckOnClick = true };
        miAuto.CheckedChanged += (_, _) =>
        {
            try { Program.SetAutoStart(miAuto.Checked); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "开机自启设置失败"); }
        };

        var miOpenDir = new ToolStripMenuItem("打开程序目录");
        miOpenDir.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", AppContext.BaseDirectory) { UseShellExecute = true });

        var miExit = new ToolStripMenuItem("退出");
        miExit.Click += (_, _) => ExitThread();

        menu.Items.AddRange(new ToolStripItem[]
        {
            miEnable, miBar, new ToolStripSeparator(),
            miTune, miAuto, miOpenDir, new ToolStripSeparator(),
            miExit
        });
        return menu;
    }

    private void OpenSettings()
    {
        if (_settingsForm == null || _settingsForm.IsDisposed)
        {
            _settingsForm = new SettingsForm(_cfg, () =>
            {
                _cfg.Save();
                _forceRedraw = true;
                UpdateLoop();
            });
            _settingsForm.Show();
        }
        else
        {
            _settingsForm.Activate();
        }
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObj, int idChild, uint thread, uint time)
    {
        if (idObj != 0 || hwnd == IntPtr.Zero) return;
        if (hwnd == _candHwnd || hwnd == _barHwnd)
        {
            _forceRedraw = true;
            UpdateLoop();
        }
    }

    private void RefreshTargets()
    {
        _lastHwndScanMs = _sw.ElapsedMilliseconds;
        IntPtr foundCand = IntPtr.Zero;
        IntPtr foundBar = IntPtr.Zero;
        var sb = new StringBuilder(128);

        NativeMethods.EnumWindows((h, _) =>
        {
            sb.Clear();
            NativeMethods.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (foundCand == IntPtr.Zero && CandClasses.Any(c => cls.StartsWith(c, StringComparison.OrdinalIgnoreCase)))
                foundCand = h;
            else if (foundBar == IntPtr.Zero && BarClasses.Any(c => cls.Equals(c, StringComparison.OrdinalIgnoreCase)))
                foundBar = h;
            return foundCand == IntPtr.Zero || foundBar == IntPtr.Zero;
        }, IntPtr.Zero);

        _candHwnd = foundCand;
        _barHwnd = foundBar;
    }

    private void UpdateLoop()
    {
        if (!_cfg.Enabled) return;

        long now = _sw.ElapsedMilliseconds;
        if ((_candHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_candHwnd)) && now - _lastHwndScanMs > 1500)
            RefreshTargets();
        else if (now - _lastHwndScanMs > 5000)
            RefreshTargets();

        // 1. Candidate window tracking
        bool nowCandVis = TryGetVisibleRect(_candHwnd, out Rectangle candRect);
        if (!nowCandVis)
        {
            if (_candVisible)
            {
                _candOverlay.HideOverlay();
                _candVisible = false;
                _lastCandRect = Rectangle.Empty;
            }
        }
        else
        {
            bool isVert = candRect.Height > candRect.Width + 24 && _skin.VerticalFrames.Count > 0;
            var frames = isVert ? _skin.VerticalFrames : _skin.HorizontalFrames;
            int delay = frames[_frameIdx % frames.Count].DelayMs;
            bool frameChanged = false;

            if (now - _lastFrameAdvanceMs >= delay)
            {
                _frameIdx = (_frameIdx + 1) % frames.Count;
                _lastFrameAdvanceMs = now;
                frameChanged = true;
            }

            if (!_candVisible || candRect != _lastCandRect || frameChanged || _forceRedraw)
            {
                var frame = frames[_frameIdx % frames.Count].Image;
                var res = SkinCompositor.RenderCandidateOverlay(frame, isVert, candRect, _cfg);
                using (res.Surface)
                {
                    _candOverlay.Present(res.Surface, res.ScreenX, res.ScreenY, _cfg.Opacity);
                }
                _candVisible = true;
                _lastCandRect = candRect;
            }
        }

        // 2. Status bar cat head tracking
        if (_cfg.ShowStatusBarCat && _skin.StatusBarHead != null && TryGetVisibleRect(_barHwnd, out Rectangle barRect))
        {
            if (!_barVisible || barRect != _lastBarRect || _forceRedraw)
            {
                int headW = _skin.StatusBarHead.Width;
                int headH = _skin.StatusBarHead.Height;
                int x = barRect.Left - headW + 14;
                int y = barRect.Top + (barRect.Height - headH) / 2;
                _barOverlay.Present(_skin.StatusBarHead, x, y, _cfg.Opacity);
                _barVisible = true;
                _lastBarRect = barRect;
            }
        }
        else if (_barVisible)
        {
            _barOverlay.HideOverlay();
            _barVisible = false;
            _lastBarRect = Rectangle.Empty;
        }

        _forceRedraw = false;
        _tick.Interval = _candVisible ? 16 : 120;
    }

    private static bool TryGetVisibleRect(IntPtr hwnd, out Rectangle rect)
    {
        rect = Rectangle.Empty;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsCloaked(hwnd)) return false;
        if (!NativeMethods.GetWindowRect(hwnd, out var r)) return false;
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        if (w < 24 || h < 18) return false;
        rect = new Rectangle(r.Left, r.Top, w, h);
        return true;
    }

    private static Icon CreateTrayIcon(Bitmap? head)
    {
        if (head == null) return SystemIcons.Application;
        using var small = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawImage(head, 0, 2, 32, 26);
        }
        return Icon.FromHandle(small.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        _tick.Stop();
        _tick.Dispose();
        if (_winEventHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_winEventHook);
        _candOverlay.HideOverlay();
        _barOverlay.HideOverlay();
        _candOverlay.Dispose();
        _barOverlay.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _skin.Dispose();
        base.ExitThreadCore();
    }
}

public sealed class SettingsForm : Form
{
    public SettingsForm(AppConfig cfg, Action onChanged)
    {
        Text = "极其猫条 · 外观微调";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(370, 265);
        Font = new Font("Microsoft YaHei", 9.5f);

        int y = 16;
        TrackBar AddSlider(string label, int min, int max, int val, Func<int, string> fmt, Action<int> apply)
        {
            var lbl = new Label { Text = label, Left = 16, Top = y + 4, Width = 105 };
            var valLbl = new Label { Text = fmt(val), Left = 300, Top = y + 4, Width = 58, TextAlign = ContentAlignment.TopRight };
            var tb = new TrackBar { Left = 122, Top = y, Width = 174, Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), TickStyle = TickStyle.None };
            tb.Scroll += (_, _) =>
            {
                valLbl.Text = fmt(tb.Value);
                apply(tb.Value);
                onChanged();
            };
            Controls.AddRange(new Control[] { lbl, tb, valLbl });
            y += 38;
            return tb;
        }

        var sScale = AddSlider("整体缩放", 70, 145, (int)Math.Round(cfg.Scale * 100), v => $"{v}%", v => cfg.Scale = v / 100.0);
        var sOx = AddSlider("水平微调 X", -40, 40, cfg.OffsetX, v => $"{v}px", v => cfg.OffsetX = v);
        var sOy = AddSlider("垂直微调 Y", -40, 40, cfg.OffsetY, v => $"{v}px", v => cfg.OffsetY = v);
        var sInset = AddSlider("内框透明留白", 0, 12, cfg.CutoutInset, v => $"{v}px", v => cfg.CutoutInset = v);
        var sAlpha = AddSlider("不透明度", 100, 255, cfg.Opacity, v => $"{(int)Math.Round(v * 100.0 / 255)}%", v => cfg.Opacity = (byte)v);

        var btnReset = new Button { Text = "恢复默认", Left = 16, Top = y + 8, Width = 96, Height = 30 };
        btnReset.Click += (_, _) =>
        {
            cfg.Scale = 1.0; cfg.OffsetX = 0; cfg.OffsetY = 0; cfg.CutoutInset = 2; cfg.Opacity = 255;
            sScale.Value = 100; sOx.Value = 0; sOy.Value = 0; sInset.Value = 2; sAlpha.Value = 255;
            onChanged();
        };

        var btnClose = new Button { Text = "完成", Left = 260, Top = y + 8, Width = 94, Height = 30 };
        btnClose.Click += (_, _) => Close();

        Controls.AddRange(new Control[] { btnReset, btnClose });
    }
}
