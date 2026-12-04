using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PetitPlanetFps
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MODULEINFO
        {
            public IntPtr lpBaseOfDll;
            public uint SizeOfImage;
            public IntPtr EntryPoint;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit,
            uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr h, out uint code);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, IntPtr buf, IntPtr size, out IntPtr read);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);

        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool EnumProcessModulesEx(IntPtr h, IntPtr[] mods, int cb, out int needed, uint filter);

        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        static extern uint GetModuleBaseName(IntPtr h, IntPtr mod, StringBuilder name, int size);

        [DllImport("psapi.dll")]
        static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODULEINFO mi, int cb);

        public static IntPtr StartGame(string path, out int pid, out int err)
        {
            string dir = Path.GetDirectoryName(path);
            STARTUPINFO si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            if (!CreateProcess(path, "\"" + path + "\"", IntPtr.Zero, IntPtr.Zero, false, 0,
                    IntPtr.Zero, dir, ref si, out pi))
            {
                pid = 0; err = Marshal.GetLastWin32Error(); return IntPtr.Zero;
            }
            CloseHandle(pi.hThread);
            pid = pi.dwProcessId; err = 0;
            return pi.hProcess;
        }

        public static IntPtr Open(int pid, out int err)
        {
            IntPtr h = OpenProcess(0x0438, false, pid);
            if (h == IntPtr.Zero) h = OpenProcess(0x1F0FFF, false, pid);
            err = (h == IntPtr.Zero) ? Marshal.GetLastWin32Error() : 0;
            return h;
        }

        public static long[] FindModule(IntPtr h, string name)
        {
            IntPtr[] mods = new IntPtr[2048];
            int needed;
            if (!EnumProcessModulesEx(h, mods, mods.Length * IntPtr.Size, out needed, 3)) return null;
            int count = needed / IntPtr.Size;
            for (int i = 0; i < count; i++)
            {
                StringBuilder sb = new StringBuilder(260);
                GetModuleBaseName(h, mods[i], sb, 260);
                if (string.Equals(sb.ToString(), name, StringComparison.OrdinalIgnoreCase))
                {
                    MODULEINFO mi;
                    if (GetModuleInformation(h, mods[i], out mi, Marshal.SizeOf(typeof(MODULEINFO))))
                        return new long[] { mi.lpBaseOfDll.ToInt64(), mi.SizeOfImage };
                }
            }
            return null;
        }

        public static int[] WritableSections(IntPtr h, long baseAddr, int size)
        {
            byte[] img = new byte[size];
            IntPtr tmp = Marshal.AllocHGlobal(1 << 20);
            try
            {
                for (int off = 0; off < size; off += (1 << 20))
                {
                    int n = Math.Min(1 << 20, size - off);
                    IntPtr read;
                    if (ReadProcessMemory(h, new IntPtr(baseAddr + off), tmp, new IntPtr(n), out read))
                        Marshal.Copy(tmp, img, off, n);
                }
            }
            finally { Marshal.FreeHGlobal(tmp); }

            System.Collections.Generic.List<int> list = new System.Collections.Generic.List<int>();
            int lfanew = BitConverter.ToInt32(img, 0x3C);
            int numSections = BitConverter.ToInt16(img, lfanew + 6);
            int optSize = BitConverter.ToInt16(img, lfanew + 20);
            int secOff = lfanew + 24 + optSize;
            for (int i = 0; i < numSections; i++)
            {
                int o = secOff + i * 40;
                int vsize = BitConverter.ToInt32(img, o + 8);
                int vaddr = BitConverter.ToInt32(img, o + 12);
                int rawSize = BitConverter.ToInt32(img, o + 16);
                int chars = BitConverter.ToInt32(img, o + 36);
                if ((chars & unchecked((int)0x80000000)) != 0)
                {
                    int sz = Math.Max(vsize, rawSize);
                    if (sz > 0) { list.Add(vaddr); list.Add(sz); }
                }
            }
            return list.ToArray();
        }

        public static int ReadInt(IntPtr h, long addr, out int err)
        {
            IntPtr tmp = Marshal.AllocHGlobal(4);
            try
            {
                IntPtr read;
                if (!ReadProcessMemory(h, new IntPtr(addr), tmp, new IntPtr(4), out read))
                {
                    err = Marshal.GetLastWin32Error();
                    return int.MinValue;
                }
                err = 0;
                return Marshal.ReadInt32(tmp);
            }
            finally { Marshal.FreeHGlobal(tmp); }
        }

        public static bool WriteInt(IntPtr h, long addr, int value, out int err)
        {
            byte[] b = BitConverter.GetBytes(value);
            IntPtr written;
            bool ok = WriteProcessMemory(h, new IntPtr(addr), b, new IntPtr(4), out written);
            err = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }
    }

    class Settings
    {
        public string GamePath = @"D:\PetitPlanet Game\PetitPlanet.exe";
        public long Offset = 0x01E01E60;
        public int Target = 120;
        public bool AutoStartGame = true;
        public bool StartMinimized = false;
        public bool MinimizeToTray = true;
        public bool ExitWithGame = true;

        public static string ConfigPath
        {
            get
            {
                return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "PetitPlanetFpsUnlocker.ini");
            }
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(ConfigPath)) return s;
                foreach (string line in File.ReadAllLines(ConfigPath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim().ToLower();
                    string v = line.Substring(i + 1).Trim();
                    if (k == "path") s.GamePath = v;
                    else if (k == "offset")
                    {
                        try
                        {
                            s.Offset = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                                ? Convert.ToInt64(v.Substring(2), 16) : Convert.ToInt64(v, 16);
                        }
                        catch { }
                    }
                    else if (k == "target")
                    {
                        int t;
                        if (int.TryParse(v, out t) && t >= 1 && t <= 360) s.Target = t;
                    }
                    else if (k == "autostartgame") s.AutoStartGame = (v == "1");
                    else if (k == "startminimized") s.StartMinimized = (v == "1");
                    else if (k == "minimizetotray") s.MinimizeToTray = (v == "1");
                    else if (k == "exitwithgame") s.ExitWithGame = (v == "1");
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("path=" + GamePath);
                sb.AppendLine("offset=0x" + Offset.ToString("X8"));
                sb.AppendLine("target=" + Target);
                sb.AppendLine("autostartgame=" + (AutoStartGame ? "1" : "0"));
                sb.AppendLine("startminimized=" + (StartMinimized ? "1" : "0"));
                sb.AppendLine("minimizetotray=" + (MinimizeToTray ? "1" : "0"));
                sb.AppendLine("exitwithgame=" + (ExitWithGame ? "1" : "0"));
                File.WriteAllText(ConfigPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }
    }

    class MainForm : Form
    {
        const int STILL_ACTIVE = 259;
        public const string AppVersion = "1.0.0";
        public const string RepoUrl = "https://github.com/VanDark2001/petit-planet-fps-unlocker";
        const string LatestApi = "https://api.github.com/repos/VanDark2001/petit-planet-fps-unlocker/releases/latest";

        Settings cfg;
        NumericUpDown inputFPS;
        TrackBar tbFPS;
        CheckBox chkAutoStart;
        Button btnStart;
        Label lblStatus;
        NotifyIcon tray;
        bool reallyExit = false;

        System.Windows.Forms.Timer timer;

        IntPtr hProcess = IntPtr.Zero;
        int pid = 0;
        long modBase = 0;
        int modSize = 0;
        int[] sections = new int[0];
        bool waitingModule = false;

        bool forceTray;

        public MainForm(bool startInTray)
        {
            forceTray = startInTray;
            cfg = Settings.Load();

            Text = "Petit Planet FPS Unlocker";
            AutoScaleMode = AutoScaleMode.Font;
            AutoScaleDimensions = new SizeF(7F, 17F);
            ClientSize = new Size(300, 168);
            MinimumSize = new Size(300, 168);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem opt = new ToolStripMenuItem("选项");
            ToolStripMenuItem miSettings = new ToolStripMenuItem("设置...");
            ToolStripMenuItem miUpdate = new ToolStripMenuItem("检查更新");
            ToolStripMenuItem miAbout = new ToolStripMenuItem("关于");
            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miSettings.Click += delegate { OpenSettings(); };
            miUpdate.Click += delegate { CheckUpdate(true); };
            miAbout.Click += delegate { using (AboutForm f = new AboutForm(cfg.Offset)) f.ShowDialog(this); };
            miExit.Click += delegate { reallyExit = true; Close(); };
            opt.DropDownItems.Add(miSettings);
            opt.DropDownItems.Add(miUpdate);
            opt.DropDownItems.Add(miAbout);
            opt.DropDownItems.Add(new ToolStripSeparator());
            opt.DropDownItems.Add(miExit);
            menu.Items.Add(opt);
            MainMenuStrip = menu;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.Padding = new Padding(10, 6, 10, 6);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            FlowLayoutPanel rowFps = new FlowLayoutPanel();
            rowFps.Dock = DockStyle.Fill;
            rowFps.WrapContents = false;
            rowFps.AutoScroll = false;
            rowFps.Margin = new Padding(0);

            Label lblFps = new Label();
            lblFps.Text = "FPS:";
            lblFps.AutoSize = true;
            lblFps.Margin = new Padding(0, 7, 6, 0);

            inputFPS = new NumericUpDown();
            inputFPS.Minimum = 1;
            inputFPS.Maximum = 360;
            inputFPS.Value = cfg.Target;
            inputFPS.Width = 70;
            inputFPS.Margin = new Padding(0, 4, 10, 0);

            rowFps.Controls.Add(lblFps);
            rowFps.Controls.Add(inputFPS);

            tbFPS = new TrackBar();
            tbFPS.Dock = DockStyle.Fill;
            tbFPS.Minimum = 1;
            tbFPS.Maximum = 360;
            tbFPS.TickStyle = TickStyle.None;
            tbFPS.Cursor = Cursors.Hand;
            tbFPS.SmallChange = 1;
            tbFPS.LargeChange = 10;
            tbFPS.Value = cfg.Target;
            tbFPS.Margin = new Padding(0);

            TableLayoutPanel rowBottom = new TableLayoutPanel();
            rowBottom.Dock = DockStyle.Fill;
            rowBottom.ColumnCount = 2;
            rowBottom.RowCount = 1;
            rowBottom.Margin = new Padding(0);
            rowBottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            rowBottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));

            chkAutoStart = new CheckBox();
            chkAutoStart.Text = "启动时自动运行游戏";
            chkAutoStart.Checked = cfg.AutoStartGame;
            chkAutoStart.AutoSize = true;
            chkAutoStart.Anchor = AnchorStyles.Left;
            chkAutoStart.Margin = new Padding(0, 5, 0, 0);

            btnStart = new Button();
            btnStart.Text = "启动游戏";
            btnStart.Dock = DockStyle.Fill;
            btnStart.Margin = new Padding(6, 3, 0, 3);
            btnStart.Click += delegate { StartOrAttach(true); };

            rowBottom.Controls.Add(chkAutoStart, 0, 0);
            rowBottom.Controls.Add(btnStart, 1, 0);

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.AutoEllipsis = true;
            lblStatus.ForeColor = Color.DimGray;
            lblStatus.Text = "就绪";
            lblStatus.Margin = new Padding(0);

            root.Controls.Add(rowFps, 0, 0);
            root.Controls.Add(tbFPS, 0, 1);
            root.Controls.Add(rowBottom, 0, 2);
            root.Controls.Add(lblStatus, 0, 3);

            Controls.Add(root);
            Controls.Add(menu);

            inputFPS.ValueChanged += delegate
            {
                if (tbFPS.Value != (int)inputFPS.Value) tbFPS.Value = (int)inputFPS.Value;
                OnTargetChanged((int)inputFPS.Value);
            };
            tbFPS.ValueChanged += delegate
            {
                if ((int)inputFPS.Value != tbFPS.Value) inputFPS.Value = tbFPS.Value;
                OnTargetChanged(tbFPS.Value);
            };

            tray = new NotifyIcon();
            tray.Text = "Petit Planet FPS Unlocker";
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { tray.Icon = SystemIcons.Application; }
            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("显示主界面", null, delegate { RestoreFromTray(); });
            trayMenu.Items.Add("退出", null, delegate { reallyExit = true; Close(); });
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate { RestoreFromTray(); };

            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized && cfg.MinimizeToTray) HideToTray();
            };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!reallyExit && cfg.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                cfg.Target = (int)inputFPS.Value;
                cfg.AutoStartGame = chkAutoStart.Checked;
                cfg.Save();
                if (hProcess != IntPtr.Zero) Native.CloseHandle(hProcess);
                tray.Visible = false;
            };

            Shown += delegate
            {
                if (cfg.AutoStartGame) StartOrAttach(false);
                if (cfg.StartMinimized || forceTray) HideToTray();
                CheckUpdate(false);
            };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { OnTick(); };
            timer.Start();
        }

        string newTag = null;
        string newUrl = null;

        void CheckUpdate(bool interactive)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string tag = null, url = null;
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(LatestApi);
                    req.UserAgent = "PetitPlanetFPSUnlocker/" + AppVersion;
                    req.Timeout = 6000;
                    using (WebResponse resp = req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                    {
                        string json = sr.ReadToEnd();
                        Match m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                        Match u = Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"");
                        if (m.Success) tag = m.Groups[1].Value;
                        if (u.Success) url = u.Groups[1].Value;
                    }
                }
                catch { }

                this.BeginInvoke((MethodInvoker)delegate
                {
                    if (tag == null)
                    {
                        if (interactive) MessageBox.Show(this, "检查更新失败（网络或仓库不可达）。\r\n\r\n仓库地址：" + RepoUrl, "检查更新");
                        return;
                    }
                    string latest = tag.TrimStart('v', 'V');
                    newTag = tag; newUrl = url;
                    if (string.Compare(latest, AppVersion, StringComparison.OrdinalIgnoreCase) > 0)
                    {
                        lblStatus.Text = "发现新版本 " + tag + "，可从 GitHub 下载";
                        lblStatus.ForeColor = Color.RoyalBlue;
                        if (interactive)
                        {
                            if (MessageBox.Show(this, "发现新版本 " + tag + "\r\n当前版本 v" + AppVersion + "\r\n\r\n是否打开下载页面？",
                                    "检查更新", MessageBoxButtons.YesNo) == DialogResult.Yes && url != null)
                                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                        }
                    }
                    else if (interactive)
                    {
                        MessageBox.Show(this, "已是最新版本 v" + AppVersion + "。", "检查更新");
                    }
                });
            });
        }
        void OnTargetChanged(int fps)
        {
            cfg.Target = fps;
            lblStatus.Text = "目标 " + fps + " FPS";
            lblStatus.ForeColor = Color.DimGray;
            Apply(fps);
        }

        void HideToTray()
        {
            tray.Visible = true;
            ShowInTaskbar = false;
            Hide();
        }

        void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
        }

        void OpenSettings()
        {
            using (SettingsForm f = new SettingsForm(cfg))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    cfg.Save();
                    inputFPS.Value = cfg.Target;
                    tbFPS.Value = cfg.Target;
                    chkAutoStart.Checked = cfg.AutoStartGame;
                    lblStatus.Text = "设置已保存";
                    lblStatus.ForeColor = Color.DimGray;
                }
            }
        }

        void StartOrAttach(bool userAction)
        {
            if (hProcess != IntPtr.Zero)
            {
                if (userAction) lblStatus.Text = "已经在接管中";
                return;
            }

            Process[] ps = Process.GetProcessesByName("PetitPlanet");
            if (ps.Length > 0)
            {
                int err;
                IntPtr h = Native.Open(ps[0].Id, out err);
                if (h == IntPtr.Zero)
                {
                    lblStatus.Text = "无法接管已运行的游戏，请退出后重开本工具";
                    lblStatus.ForeColor = Color.Firebrick;
                    return;
                }
                hProcess = h;
                pid = ps[0].Id;
                waitingModule = true;
                lblStatus.Text = "已接管进程，等待 UnityPlayer.dll ...";
                lblStatus.ForeColor = Color.DarkOrange;
                return;
            }

            if (!File.Exists(cfg.GamePath))
            {
                lblStatus.Text = "找不到游戏：" + cfg.GamePath;
                lblStatus.ForeColor = Color.Firebrick;
                return;
            }

            int p, e;
            IntPtr hp = Native.StartGame(cfg.GamePath, out p, out e);
            if (hp == IntPtr.Zero)
            {
                lblStatus.Text = "启动失败，错误 " + e;
                lblStatus.ForeColor = Color.Firebrick;
                return;
            }
            hProcess = hp;
            pid = p;
            waitingModule = true;
            lblStatus.Text = "正在启动游戏...";
            lblStatus.ForeColor = Color.DarkOrange;
        }

        void OnTick()
        {
            if (hProcess == IntPtr.Zero) return;

            uint code;
            if (!Native.GetExitCodeProcess(hProcess, out code) || code != STILL_ACTIVE)
            {
                Native.CloseHandle(hProcess);
                hProcess = IntPtr.Zero;
                waitingModule = false;
                modBase = 0;
                lblStatus.Text = "游戏已退出";
                lblStatus.ForeColor = Color.DimGray;
                if (cfg.ExitWithGame)
                {
                    reallyExit = true;
                    Close();
                }
                return;
            }

            if (waitingModule)
            {
                long[] mod = Native.FindModule(hProcess, "UnityPlayer.dll");
                if (mod == null) return;
                modBase = mod[0];
                modSize = (int)mod[1];
                sections = Native.WritableSections(hProcess, modBase, modSize);
                waitingModule = false;
                Apply(cfg.Target);
                return;
            }

            if (modBase == 0) return;
            Apply(cfg.Target);
        }

        bool OffsetOk()
        {
            if (cfg.Offset <= 0 || cfg.Offset + 4 > modSize) return false;
            for (int i = 0; i < sections.Length; i += 2)
                if (cfg.Offset >= sections[i] && cfg.Offset + 4 <= sections[i] + sections[i + 1]) return true;
            return false;
        }

        void Apply(int fps)
        {
            if (hProcess == IntPtr.Zero || modBase == 0) return;
            if (!OffsetOk())
            {
                lblStatus.Text = "偏移失效，请用 pp-fps-mem.cmd 重新校准";
                lblStatus.ForeColor = Color.Firebrick;
                return;
            }
            long addr = modBase + cfg.Offset;
            int err;
            int cur = Native.ReadInt(hProcess, addr, out err);
            if (cur == int.MinValue || cur < -1 || cur > 1000)
            {
                lblStatus.Text = "读取异常，偏移可能已失效";
                lblStatus.ForeColor = Color.Firebrick;
                return;
            }
            if (cur != fps && !Native.WriteInt(hProcess, addr, fps, out err))
            {
                lblStatus.Text = "写入失败，错误 " + err;
                lblStatus.ForeColor = Color.Firebrick;
                return;
            }
            lblStatus.Text = string.Format("已解锁 {0} FPS（游戏内当前 {1}）", fps, cur == fps ? fps : cur);
            lblStatus.ForeColor = Color.SeaGreen;
        }
    }

    class SettingsForm : Form
    {
        Settings cfg;
        TextBox txtPath;
        CheckBox chkAutoStartGame;
        CheckBox chkStartMin;
        CheckBox chkTray;
        CheckBox chkExitWithGame;

        public SettingsForm(Settings settings)
        {
            cfg = settings;
            Text = "设置";
            ClientSize = new Size(400, 216);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            Label lblPath = new Label();
            lblPath.Text = "游戏路径:";
            lblPath.SetBounds(12, 15, 80, 20);

            txtPath = new TextBox();
            txtPath.SetBounds(88, 12, 252, 24);
            txtPath.Text = cfg.GamePath;

            Button btnBrowse = new Button();
            btnBrowse.Text = "...";
            btnBrowse.SetBounds(346, 11, 42, 26);
            btnBrowse.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "PetitPlanet.exe|PetitPlanet.exe|*.exe|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) txtPath.Text = d.FileName;
            };

            chkAutoStartGame = new CheckBox();
            chkAutoStartGame.Text = "启动本工具时自动运行游戏";
            chkAutoStartGame.Checked = cfg.AutoStartGame;
            chkAutoStartGame.SetBounds(12, 56, 340, 22);

            chkStartMin = new CheckBox();
            chkStartMin.Text = "启动后最小化到托盘（不显示主窗口）";
            chkStartMin.Checked = cfg.StartMinimized;
            chkStartMin.SetBounds(12, 82, 360, 22);

            chkTray = new CheckBox();
            chkTray.Text = "点关闭/最小化时收进托盘，继续锁帧";
            chkTray.Checked = cfg.MinimizeToTray;
            chkTray.SetBounds(12, 108, 360, 22);

            chkExitWithGame = new CheckBox();
            chkExitWithGame.Text = "游戏退出时自动退出本工具";
            chkExitWithGame.Checked = cfg.ExitWithGame;
            chkExitWithGame.SetBounds(12, 134, 340, 22);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(204, 170, 84, 28);
            ok.DialogResult = DialogResult.OK;
            ok.Click += delegate { SaveToCfg(); };

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(300, 170, 84, 28);
            cancel.DialogResult = DialogResult.Cancel;

            Controls.Add(lblPath);
            Controls.Add(txtPath);
            Controls.Add(btnBrowse);
            Controls.Add(chkAutoStartGame);
            Controls.Add(chkStartMin);
            Controls.Add(chkTray);
            Controls.Add(chkExitWithGame);
            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        void SaveToCfg()
        {
            cfg.GamePath = txtPath.Text.Trim();
            cfg.AutoStartGame = chkAutoStartGame.Checked;
            cfg.StartMinimized = chkStartMin.Checked;
            cfg.MinimizeToTray = chkTray.Checked;
            cfg.ExitWithGame = chkExitWithGame.Checked;
        }
    }

    class AboutForm : Form
    {
        public AboutForm(long offset)
        {
            Text = "关于";
            ClientSize = new Size(360, 220);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            Label title = new Label();
            title.Text = "Petit Planet FPS Unlocker";
            title.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            title.SetBounds(16, 14, 320, 26);

            Label info = new Label();
            info.Text = "偏移: UnityPlayer.dll + 0x" + offset.ToString("X8") + "\r\n" +
                        "适用: Unity 2022.3.43 / 客户端 1.0.0\r\n版本: v" + MainForm.AppVersion;
            info.SetBounds(16, 48, 330, 40);

            Label linkLabel = new Label();
            linkLabel.Text = "GitHub:";
            linkLabel.SetBounds(16, 100, 50, 20);

            LinkLabel link = new LinkLabel();
            link.Text = MainForm.RepoUrl;
            link.SetBounds(66, 100, 290, 20);
            link.LinkClicked += delegate
            {
                try { Process.Start(new ProcessStartInfo(MainForm.RepoUrl) { UseShellExecute = true }); }
                catch { }
            };

            Label warn = new Label();
            warn.Text = "修改进程内存违反 ToS，存在封号风险。";
            warn.ForeColor = Color.Firebrick;
            warn.SetBounds(16, 130, 330, 20);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(254, 176, 90, 28);
            ok.DialogResult = DialogResult.OK;

            Controls.Add(title);
            Controls.Add(info);
            Controls.Add(linkLabel);
            Controls.Add(link);
            Controls.Add(warn);
            Controls.Add(ok);
            AcceptButton = ok;
        }
    }

    static class Program
    {
        [STAThread]
        static bool IsAdmin()
        {
            System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent();
            System.Security.Principal.WindowsPrincipal p = new System.Security.Principal.WindowsPrincipal(id);
            return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        static void Main(string[] args)
        {
            if (!IsAdmin())
            {
                // 优先用计划任务提权：任务计划程序直接 CreateProcess，
                // 不经过资源管理器/Shell，不会触发 SmartScreen。
                string taskName = "PetitPlanetFPSUnlocker";
                bool hasTask = false;
                try
                {
                    ProcessStartInfo q = new ProcessStartInfo("schtasks", "/Query /TN \"" + taskName + "\"");
                    q.UseShellExecute = false;
                    q.CreateNoWindow = true;
                    q.RedirectStandardOutput = true;
                    q.RedirectStandardError = true;
                    using (Process proc = Process.Start(q))
                    {
                        proc.WaitForExit(4000);
                        hasTask = (proc.ExitCode == 0);
                    }
                }
                catch { }

                if (hasTask)
                {
                    try
                    {
                        ProcessStartInfo r = new ProcessStartInfo("schtasks", "/Run /TN \"" + taskName + "\"");
                        r.UseShellExecute = false;
                        r.CreateNoWindow = true;
                        Process.Start(r);
                    }
                    catch { }
                    return;
                }

                // 没有任务时退回 runas（可能触发 SmartScreen，建议先运行 初始化.cmd 安装任务）
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    StringBuilder q = new StringBuilder();
                    foreach (string a in args)
                    {
                        if (q.Length > 0) q.Append(' ');
                        q.Append(a);
                    }
                    psi.Arguments = q.ToString();
                    Process.Start(psi);
                }
                catch
                {
                    MessageBox.Show("需要管理员权限。请先运行一次「初始化.cmd」安装计划任务。");
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool tray = false;
            foreach (string a in args)
                if (string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase)) tray = true;
            Application.Run(new MainForm(tray));
        }
    }
}
