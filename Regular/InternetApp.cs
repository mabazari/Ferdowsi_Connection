using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Work Internet 7")]
[assembly: AssemblyDescription("Internet-only work network companion")]
[assembly: AssemblyVersion("7.0.0.0")]
[assembly: AssemblyFileVersion("7.0.0.0")]

internal static class Program
{
    [STAThread] private static void Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--ui-test") { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); using(InternetForm form=new InternetForm(true)) { form.Show(); Application.DoEvents(); form.VerifyUI(args[1]); } return; }
        if (args.Length == 2 && args[0] == "--self-test") { V5Tests.Run(args[1]); return; }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        if (args.Length == 2 && (args[0] == "--render-preview" || args[0] == "--render-preview-fa"))
        {
            using (InternetForm form = new InternetForm(true))
            {
                form.Show();
                string size=Environment.GetEnvironmentVariable("WORKINTERNET_PREVIEW_SIZE");
                if(!String.IsNullOrEmpty(size)) { string[] parts=size.Split('x'); form.ClientSize=new Size(Int32.Parse(parts[0]),Int32.Parse(parts[1])); }
                Application.DoEvents();
                using (Bitmap bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png); }
            }
            return;
        }
        Application.Run(new InternetForm(args.Length > 0 && args[0] == "--preview"));
    }
    internal static string Apply(string operation, string domain = "SAD.UM.AC.IR", string dns = "", string adapterIds = "")
    {
        string script;
        using (StreamReader reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkProfile.ps1"))) script = reader.ReadToEnd();
        string file = Path.Combine(Path.GetTempPath(), "WorkInternetV3-" + Guid.NewGuid().ToString("N") + ".txt");
        string wrapper = "$ErrorActionPreference='Stop'; try { & {" + script + "\n} -Operation '" + operation + "' -ProfileDomain '" +
            domain.Replace("'", "''") + "' -Dns '" + dns.Replace("'", "''") + "' -AdapterIds '" + adapterIds.Replace("'", "''") + "' | Out-File -LiteralPath '" + file.Replace("'", "''") + "' -Encoding utf8; exit 0 } catch { $_.Exception.Message | Out-File -LiteralPath '" + file.Replace("'", "''") + "' -Encoding utf8; exit 1 }";
        string compressed;
        using (var buffer = new MemoryStream())
        {
            byte[] source = Encoding.UTF8.GetBytes(wrapper);
            using (var gzip = new GZipStream(buffer, CompressionMode.Compress, true))
                gzip.Write(source, 0, source.Length);
            compressed = Convert.ToBase64String(buffer.ToArray());
        }
        // Keep the elevated script inline and within Windows' command-line limit.
        string bootstrap = "$m=[IO.MemoryStream]::new([Convert]::FromBase64String('" + compressed +
            "'));$g=[IO.Compression.GZipStream]::new($m,[IO.Compression.CompressionMode]::Decompress);" +
            "$r=[IO.StreamReader]::new($g);& ([scriptblock]::Create($r.ReadToEnd()))";
        try
        {
            ProcessStartInfo info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + bootstrap);
            info.UseShellExecute = operation != "internet-detect";
            if(info.UseShellExecute) info.Verb = "runas";
            info.CreateNoWindow = !info.UseShellExecute;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process process = Process.Start(info))
            {
                process.WaitForExit();
                string output = File.Exists(file) ? File.ReadAllText(file).Trim() : "Windows did not return an operation result.";
                if (process.ExitCode != 0) throw new InvalidOperationException(output);
                return output;
            }
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }
    internal static string NetworkSettings(string fileName = "network-settings.txt")
    {
        StringBuilder details = new StringBuilder();
        using (var tcpip = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters"))
        {
            foreach (string name in new[] { "Domain", "NV Domain", "SearchList", "SyncDomainWithMembership" })
                details.AppendLine(name + ": " + (tcpip == null ? null : tcpip.GetValue(name)));
        }
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties ip = adapter.GetIPProperties();
            details.AppendLine(adapter.Name + " (" + adapter.OperationalStatus + ")");
            foreach (UnicastIPAddressInformation address in ip.UnicastAddresses)
                if (address.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) details.AppendLine("  IPv4: " + address.Address);
            foreach (GatewayIPAddressInformation gateway in ip.GatewayAddresses) details.AppendLine("  Gateway: " + gateway.Address);
            foreach (IPAddress dns in ip.DnsAddresses) details.AppendLine("  DNS: " + dns);
            details.AppendLine("  DNS suffix: " + ip.DnsSuffix);
            details.AppendLine();
        }
        string snapshot = details.ToString();
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkInternetV7");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), snapshot);
        return snapshot;
    }

    internal static ConnectionReport Check(CancellationToken token, string website = "https://speed.cloudflare.com/__down?bytes=0", int downloadMiB = 8, int uploadMiB = 2, int timeoutSeconds = 20, Action<bool,double> progress = null)
    {
        int downloadSize = downloadMiB * 1024 * 1024, uploadSize = uploadMiB * 1024 * 1024;
        var report = new ConnectionReport();
        var details = new StringBuilder();
        report.Delay = Measure("Latency", website, 0, 0, token, details, timeoutSeconds);
        report.Download = Measure("Download", "https://speed.cloudflare.com/__down?bytes=" + downloadSize, downloadSize, 0, token, details, timeoutSeconds, progress);
        report.Upload = Measure("Upload", "https://speed.cloudflare.com/__up", 0, uploadSize, token, details, timeoutSeconds, progress);
        report.TargetMs.Add(report.Delay);
        report.Online = report.Delay.HasValue || report.Download.HasValue || report.Upload.HasValue;
        report.Details = details.ToString();
        return report;
    }

    private static double? Measure(string label, string url, int download, int upload, CancellationToken token, StringBuilder details, int timeoutSeconds, Action<bool,double> progress = null)
    {
        token.ThrowIfCancellationRequested();
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = timeoutSeconds * 1000;
        request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (timeout.Token.Register(request.Abort))
        {
            timeout.CancelAfter(timeoutSeconds * 1000);
            try
            {
                var timer = Stopwatch.StartNew();
                var sample = Stopwatch.StartNew();
                int lastBytes=0;
                Action<int> report=bytes=> {
                    if(progress==null || sample.ElapsedMilliseconds<150) return;
                    progress(upload>0,(bytes-lastBytes)*8d/sample.Elapsed.TotalSeconds/1000000);
                    lastBytes=bytes; sample.Restart();
                };
                if(progress!=null && download+upload>0) progress(upload>0,0);
                if (upload > 0)
                {
                    request.Method = "POST";
                    request.ContentType = "application/octet-stream";
                    request.ContentLength = upload;
                    request.AllowWriteStreamBuffering=false;
                    using (Stream stream = request.GetRequestStream())
                    {
                        byte[] chunk=new byte[65536];
                        for(int sent=0;sent<upload;)
                        {
                            token.ThrowIfCancellationRequested();
                            int count=Math.Min(chunk.Length,upload-sent);
                            stream.Write(chunk,0,count);
                            sent+=count; report(sent);
                        }
                    }
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode >= 300) throw new IOException("Unexpected HTTP status " + response.StatusCode);
                    if (download > 0)
                    {
                        using (Stream stream = response.GetResponseStream())
                        {
                            byte[] buffer = new byte[65536];
                            int received = 0, read;
                            while (received < download && (read = stream.Read(buffer, 0, Math.Min(buffer.Length, download - received))) > 0)
                            {
                                received+=read; report(received);
                            }
                            if (received != download) throw new IOException("Incomplete test download.");
                        }
                    }
                }
                return download + upload == 0 ? timer.Elapsed.TotalMilliseconds : (download + upload) * 8d / Math.Max(.001, timer.Elapsed.TotalSeconds) / 1000000;
            }
            catch (Exception ex)
            {
                if (!(ex is WebException) && !(ex is IOException)) throw;
                token.ThrowIfCancellationRequested();
                details.AppendLine(label + ": " + ex.Message);
                return null;
            }
        }
    }
}

internal sealed class ConnectionReport
{
    internal string Details;
    internal bool Online;
    internal double? Delay, Download, Upload;
    internal readonly System.Collections.Generic.List<double?> TargetMs=new System.Collections.Generic.List<double?>();
}

internal sealed class ThemeSwitch : CheckBox
{
    internal ThemeSwitch()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        Cursor=Cursors.Hand;
        CheckedChanged+=delegate { Invalidate(); };
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        bool rtl=RightToLeft==RightToLeft.Yes;
        var track=new Rectangle(rtl?4:Math.Max(0,Width-46),(Height-22)/2,42,22);
        using(var path=Card.Shape(track,11))
        using(var fill=new SolidBrush(Checked ? Color.FromArgb(37,115,146) : Color.FromArgb(90,103,120)))
            e.Graphics.FillPath(fill,path);
        e.Graphics.FillEllipse(Brushes.White,track.X+((Checked!=rtl)?22:4),track.Y+3,16,16);
        TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(rtl?54:0,0,Math.Max(0,Width-54),Height),
            ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|(rtl?TextFormatFlags.Right|TextFormatFlags.RightToLeft:TextFormatFlags.Left));
        if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,ClientRectangle);
    }
}

internal sealed class SpeedGauge : Label
{
    internal double? Speed;
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int width = Math.Min(Width - 24, 135), x = (Width - width) / 2;
        if (width > 0)
        {
            var arc = new Rectangle(x, 12, width, width / 2);
            using (var track = new Pen(Color.FromArgb(59, 67, 79), 7))
            using (var fill = new Pen(Color.FromArgb(108, 205, 189), 7))
            {
                e.Graphics.DrawArc(track, arc, 180, 180);
                if (Speed.GetValueOrDefault() > 0)
                    e.Graphics.DrawArc(fill, arc, 180, (float)(180 * Math.Min(1, Math.Log10(1 + Speed.Value) / 3)));
            }
        }
        TextRenderer.DrawText(e.Graphics, Text + "\n" + (Speed.HasValue ? Speed.Value.ToString("0.0") + " Mbps" : "—"),
            Font, new Rectangle(0, 48, Width, Height - 48), ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }
}

internal sealed class Card : Panel
{
    internal static GraphicsPath Shape(Rectangle r, int radius) { GraphicsPath p = new GraphicsPath(); int d=radius*2; p.AddArc(r.X,r.Y,d,d,180,90); p.AddArc(r.Right-d,r.Y,d,d,270,90); p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); p.AddArc(r.X,r.Bottom-d,d,d,90,90); p.CloseFigure(); return p; }
    internal Card() { DoubleBuffered=true; BackColor=Color.FromArgb(29,32,40); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if(Width>0 && Height>0) { Region previous=Region; using(GraphicsPath p=Shape(ClientRectangle,22)) Region=new Region(p); if(previous!=null) previous.Dispose(); } }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias; using(GraphicsPath p=Shape(new Rectangle(0,0,Width-1,Height-1),22)) using(Pen pen=new Pen(Color.FromArgb(57,62,74))) e.Graphics.DrawPath(pen,p); }
}
internal sealed class GlassButton : Button
{
    private bool hover;
    private float hoverAmount;
    private readonly Timer hoverTimer=new Timer();
    internal GlassButton() { SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); hoverTimer.Interval=16; hoverTimer.Tick+=delegate { float target=hover?1:0; hoverAmount+=(target-hoverAmount)*.35f; if(Math.Abs(target-hoverAmount)<.02f) { hoverAmount=target; hoverTimer.Stop(); } Invalidate(); }; }
    protected override void OnMouseEnter(EventArgs e) { hover=true; hoverTimer.Start(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover=false; hoverTimer.Start(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(Parent==null?SystemColors.Control:Parent.BackColor); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        Rectangle r=new Rectangle(0,0,Width-1,Height-1);
        using(GraphicsPath path=Card.Shape(r,12)) {
            Color bottom=BackColor;
            using(LinearGradientBrush brush=new LinearGradientBrush(r,Color.FromArgb(Math.Min(255,BackColor.R+(int)(hoverAmount*15)),Math.Min(255,BackColor.G+(int)(hoverAmount*15)),Math.Min(255,BackColor.B+(int)(hoverAmount*15))),bottom,90F)) e.Graphics.FillPath(brush,path);
            using(Pen pen=new Pen(Color.FromArgb(70,76,91))) e.Graphics.DrawPath(pen,path);
        }
        TextRenderer.DrawText(e.Graphics,Text,Font,r,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|(RightToLeft==RightToLeft.Yes?TextFormatFlags.RightToLeft:0));
        if(Focused) ControlPaint.DrawFocusRectangle(e.Graphics,new Rectangle(6,6,Width-12,Height-12));
    }

    protected override void Dispose(bool disposing) { if(disposing) hoverTimer.Dispose(); base.Dispose(disposing); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if(Width>0 && Height>0) { Region old=Region; using(GraphicsPath p=Card.Shape(ClientRectangle,12)) Region=new Region(p); if(old!=null) old.Dispose(); } }
}

internal static class DarkDialog
{
    internal static DialogResult Show(IWin32Window owner,string message,string title) { return Show(owner,message,title,MessageBoxButtons.OK,MessageBoxIcon.None); }
    internal static DialogResult Show(IWin32Window owner,string message,string title,MessageBoxButtons buttons,MessageBoxIcon icon) {
        using(Form dialog=new Form { Text=title,BackColor=Color.FromArgb(20,22,28),ForeColor=Color.FromArgb(232,234,240),Font=new Font("Segoe UI",10),ClientSize=new Size(520,230),MinimumSize=new Size(480,250),StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false }) {
            TableLayoutPanel content=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(24),ColumnCount=1,RowCount=2 };
            content.RowStyles.Add(new RowStyle(SizeType.Percent,100)); content.RowStyles.Add(new RowStyle(SizeType.Absolute,52)); dialog.Controls.Add(content);
            TextBox text=new TextBox { Multiline=true,ReadOnly=true,BorderStyle=BorderStyle.None,Dock=DockStyle.Fill,BackColor=dialog.BackColor,ForeColor=dialog.ForeColor,Text=message,ScrollBars=ScrollBars.Vertical }; content.Controls.Add(text);
            FlowLayoutPanel row=new FlowLayoutPanel { Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft }; content.Controls.Add(row);
            Button accept=new GlassButton { Text=buttons==MessageBoxButtons.YesNo?"Yes / بله":"OK / تأیید",DialogResult=buttons==MessageBoxButtons.YesNo?DialogResult.Yes:DialogResult.OK,Size=new Size(150,40),BackColor=Color.FromArgb(42,47,59),ForeColor=dialog.ForeColor,FlatStyle=FlatStyle.Flat }; row.Controls.Add(accept); dialog.AcceptButton=accept;
            if(buttons==MessageBoxButtons.YesNo) { Button cancel=new GlassButton { Text="No / خیر",DialogResult=DialogResult.No,Size=new Size(150,40),BackColor=accept.BackColor,ForeColor=accept.ForeColor,FlatStyle=FlatStyle.Flat }; row.Controls.Add(cancel); dialog.CancelButton=cancel; }
            return dialog.ShowDialog(owner);
        }
    }
}

internal sealed class InternetForm : Form
{
    private Color ink = Color.FromArgb(232, 234, 240);
    private Color muted { get { return ink; } }
    private bool light;
    private bool followWindowsLanguage;
    private bool manualPersian;
    private Panel settingsSidebar;
    private static string LanguageModeFile { get { return Path.Combine(SettingsDirectory,"language-mode.txt"); } }
    private int activePage;
    private readonly Label toast=new Label { AutoSize=true, Padding=new Padding(14,9,14,9), Visible=false };
    private readonly Timer toastTimer=new Timer { Interval=4800 };

    private void ShowToast(string message)
    {
        toast.Text=message;
        toast.MaximumSize=new Size(Math.Max(200,ClientSize.Width-48),0);
        toast.Location=new Point(fa?Math.Max(0,ClientSize.Width-toast.Width-24):24,Math.Max(0,ClientSize.Height-toast.Height-24));
        toast.Anchor=(fa?AnchorStyles.Right:AnchorStyles.Left)|AnchorStyles.Bottom;
        toast.Visible=true; toast.BringToFront();
        toastTimer.Stop(); toastTimer.Start();
    }

    private bool ActionBusy()
    {
        if(busy) ShowToast(T("Wait for the current operation or cancel the connection test.","منتظر پایان عملیات بمانید یا آزمایش اتصال را لغو کنید."));
        return busy;
    }
    private readonly Label status = new SmoothLabel(), subtitle = new SmoothLabel(), adapter = new SmoothLabel(), badge = new SmoothLabel();
    private readonly TextBox log = new TextBox();
    private readonly Button connect = new GlassButton(), check = new GlassButton(), restore = new GlassButton(), disconnect = new GlassButton(), browser = new GlassButton();
    private bool sariConnected;
    private NetworkCredential sariCredential;
    private CancellationTokenSource checkCancellation;
    private readonly Button cancel = new GlassButton();
    private readonly Label delay = new SmoothLabel();
    private readonly SpeedGauge downloadGauge = new SpeedGauge(), uploadGauge = new SpeedGauge();
    private readonly TextBox sariLog = new TextBox();
    private readonly Button internetConnect = new GlassButton(), internetDisconnect = new GlassButton();
    private bool internetSignedIn;
    private string verifiedInternetAdapters="";
    private string detectedInternetAdapters="";
    private readonly Label internetMessage=new SmoothLabel { AutoSize=true };
    private readonly Button clearInternetLogs=new GlassButton();

    private bool FerdowsiConnectionIsActive()
    {
        string[] verified=(verifiedInternetAdapters+","+detectedInternetAdapters).Split(',');
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            Guid id;
            if (adapter.OperationalStatus==OperationalStatus.Up && Guid.TryParse(adapter.Id,out id) &&
                Array.IndexOf(verified,id.ToString())>=0) return true;
        }
        return false;
    }
    private Action<int> selectPage;
    private string testWebsite="https://speed.cloudflare.com/__down?bytes=0", sariDomain="SAD.UM.AC.IR", sariDns="";
    private int downloadMiB=8, uploadMiB=2, testTimeout=20;
    private static readonly string SettingsDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WorkInternetV7");
    private readonly TextBox user = new TextBox(), password = new TextBox();
    private readonly Button nas = new GlassButton();
    private bool busy;
    private ConnectionReport lastReport;
    private readonly ConnectionArtwork artwork=new ConnectionArtwork();
    private readonly TimingChart chart=new TimingChart();
    private readonly Button detailsToggle=new GlassButton();
    private Control detailSurface;
    private int checksStarted;
    private readonly CheckBox remember = new SmoothCheckBox();
    private readonly Button forget = new GlassButton();
    private readonly Button updates = new GlassButton();
    private readonly bool preview;
    private bool fa;
    private readonly Button language = new GlassButton();
    private readonly System.Collections.Generic.Dictionary<Control,string[]> localized = new System.Collections.Generic.Dictionary<Control,string[]>();
    private static readonly string LanguageFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkInternetV6", "language.txt");
    private string T(string en,string persian) { return fa ? persian : en; }
    private void L(Control c,string en,string persian) { localized[c]=new string[]{en,persian}; c.Text=T(en,persian); }
    private Label Heading(Control p,string en,string persian,int x,int y,int w,int h,float size,bool bold) { Label l=AddLabel(p,"",x,y,w,h,size,ink,bold); L(l,en,persian); return l; }
    private static void LayoutTree(Control control,bool suspend) { if(suspend) control.SuspendLayout(); foreach(Control c in control.Controls) LayoutTree(c,suspend); if(!suspend) control.ResumeLayout(true); }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle,int message,IntPtr w,IntPtr l);
    private void SetLanguage(bool value)
    {
        bool live=IsHandleCreated;
        if(live) SendMessage(Handle,11,IntPtr.Zero,IntPtr.Zero);
        LayoutTree(this,true);
        try {
            fa=value; RightToLeft=fa?RightToLeft.Yes:RightToLeft.No; Text=T("Ferdowsi Connection System","سامانه جامع ارتباط فردوسی");
            foreach(var item in localized) {
                if(item.Key==log) continue;
                item.Key.Text=item.Value[fa?1:0];
                // Native edit handles are never recreated just to translate a label.
                if(item.Key is Label || item.Key==remember) item.Key.RightToLeft=fa?RightToLeft.Yes:RightToLeft.No;
            }
            status.RightToLeft=subtitle.RightToLeft=badge.RightToLeft=adapter.RightToLeft=fa?RightToLeft.Yes:RightToLeft.No;
            language.Text=fa?"English  /  EN":"فارسی  /  FA";
            artwork.Farsi=chart.Farsi=fa;
            RenderConnectionState();
            if(log.Text.Length==0 || log.Text==localized[log][0] || log.Text==localized[log][1]) log.Text=localized[log][fa?1:0];
        } finally {
            LayoutTree(this,false);
            if(live) { SendMessage(Handle,11,new IntPtr(1),IntPtr.Zero); Invalidate(true); }
        }
    }
    private void SetLanguagePreference(bool automatic, bool persian)
    {
        followWindowsLanguage=automatic;
        manualPersian=persian;
        SetLanguage(automatic ? System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName=="fa" : persian);
        if(preview) return;
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(LanguageFile));
            File.WriteAllText(LanguageFile,persian?"fa":"en");
            File.WriteAllText(LanguageModeFile,automatic?"windows":"manual");
        }
        catch(Exception ex) { ShowToast(ex.Message); }
    }
    private void RenderConnectionState() {
        if(busy) { status.Text=T("Checking your connection…","در حال بررسی اتصال…"); subtitle.Text=T("Testing access to secure websites.","در حال بررسی دسترسی به وب‌سایت‌های امن."); badge.Text=T("●  CHECKING","●  در حال بررسی"); return; }
        delay.Text=T("HTTPS latency", "تأخیر HTTPS") + "  " + (lastReport != null && lastReport.Delay.HasValue ? lastReport.Delay.Value.ToString("0") + " ms" : "—");
        if(lastReport==null) { status.Text=T("A clear view of\nyour connection.","نمایی روشن از\nاتصال شما."); subtitle.Text=T("Your work network, in one calm space.","شبکهٔ کاری شما، در فضایی ساده و آرام."); badge.Text=T("●  READY TO CONNECT","●  آمادهٔ اتصال"); adapter.Text=T("Ethernet & Wi-Fi · HTTPS diagnostics","اترنت و وای‌فای · بررسی HTTPS"); return; }
        status.Text=lastReport.Online?T("You're connected.","شما متصل هستید."):T("Let's check your network.","شبکه را بررسی کنید.");
        subtitle.Text=lastReport.Online?T("The test server is reachable.","سرور آزمایش در دسترس است."):T("The test server could not be reached.","دسترسی به سرور آزمایش برقرار نشد.");
        adapter.Text=T("Latency target: ","مقصد تأخیر: ")+new Uri(testWebsite).Host;
        badge.Text=lastReport.Online?T("●  CONNECTED","●  متصل"):T("●  ATTENTION NEEDED","●  نیاز به بررسی");
    }
    internal InternetForm(bool previewMode)
    {
        SuspendLayout();
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw,true);
        DoubleBuffered=true;
        preview=previewMode;
        try { fa=File.Exists(LanguageFile) && File.ReadAllText(LanguageFile)=="fa"; } catch { }
        manualPersian=fa;
        if(!preview) try { followWindowsLanguage=File.Exists(LanguageModeFile) && File.ReadAllText(LanguageModeFile)=="windows"; } catch(IOException) { }
        if(followWindowsLanguage) fa=System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName=="fa";
        if(Environment.GetCommandLineArgs().Length>1 && Environment.GetCommandLineArgs()[1]=="--render-preview-fa") fa=true;
        Text=T("Ferdowsi Connection System","سامانه جامع ارتباط فردوسی"); ClientSize=new Size(1000,940); MinimumSize=new Size(660,560); StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(20,22,28); ForeColor=ink; Font=new Font("Segoe UI",10); AutoScaleMode=AutoScaleMode.Dpi;
        using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Internet.ico")) using(Icon loaded=new Icon(stream)) Icon=(Icon)loaded.Clone();
        var navigation=Grid(3); navigation.Dock=DockStyle.Top; navigation.Padding=new Padding(20,8,10,0);
        var pageHost=new Panel { Dock=DockStyle.Fill };
        var content=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=2, RowCount=1, Margin=Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,0));
        content.Controls.Add(pageHost,0,0);
        Controls.Add(content); Controls.Add(navigation);
        Panel mainTab=new Panel(), internetTab=new Panel(), sariTab=new Panel(), settingsTab=new Panel();
        Panel[] pages={mainTab,internetTab,sariTab};
        settingsSidebar=settingsTab;
        settingsSidebar.Dock=DockStyle.Fill;
        settingsSidebar.Visible=false;
        content.Controls.Add(settingsSidebar,1,0);
        settingsSidebar.VisibleChanged+=delegate {
            content.ColumnStyles[1].Width=settingsSidebar.Visible ? 340 : 0;
        };
        string[] titles={"Main","Ferdowsi University\nInternet","SARI"};
        string[] translations={"اصلی","اینترنت دانشگاه فردوسی","ساری"};
        var tabButtons=new Button[titles.Length];
        selectPage=index=> {
            activePage=index;
            for(int i=0;i<pages.Length;i++)
            {
                pages[i].Visible=i==index;
                if(i<tabButtons.Length) tabButtons[i].BackColor=ButtonColor(i==index);
            }
        };
        for(int i=0;i<pages.Length;i++)
        {
            int index=i;
            pages[i].Dock=DockStyle.Fill; pageHost.Controls.Add(pages[i]);
            if(i>=tabButtons.Length) continue;
            var button=new GlassButton(); tabButtons[i]=button;
            StyleButton(button,"",0,0,140,false); navigation.Controls.Add(button,i,0);
            L(button,titles[i],translations[i]);
            button.Click+=delegate { selectPage(index); };
        }
        int previewPage;
        if(!preview || !Environment.GetCommandLineArgs()[1].StartsWith("--render-preview",StringComparison.Ordinal) ||
            !Int32.TryParse(Environment.GetEnvironmentVariable("WORKINTERNET_PREVIEW_PAGE"),out previewPage) ||
            previewPage<0 || previewPage>=pages.Length) previewPage=0;
        selectPage(previewPage);
        Panel scroll=new SmoothScroll { Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(20),BackColor=BackColor }; mainTab.Controls.Add(scroll);
        TableLayoutPanel body=new SmoothLayout { Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,RowCount=5,BackColor=BackColor,Margin=Padding.Empty,Padding=Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); scroll.Controls.Add(body);
        TableLayoutPanel header=Grid(3); header.Padding=new Padding(12,4,12,0); header.ColumnStyles.Clear(); header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,62)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,50)); Controls.Add(header);
        PictureBox mark=new PictureBox { Size=new Size(56,56),SizeMode=PictureBoxSizeMode.Zoom,Margin=new Padding(0,4,12,4) };
        using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Internet.png")) using(Bitmap loaded=new Bitmap(stream)) mark.Image=new Bitmap(loaded);
        header.Controls.Add(mark,0,0); Label title=TextLabel("Ferdowsi Connection System","سامانه جامع ارتباط فردوسی",18,true); title.Margin=new Padding(0,8,8,8); title.Dock=DockStyle.Fill; title.TextAlign=ContentAlignment.MiddleLeft; header.Controls.Add(title,1,0);
        var settings=new GlassButton { AccessibleName="Settings / تنظیمات" };
        StyleButton(settings,"⋯",0,0,38,false); settings.Font=new Font("Segoe UI",17); header.Controls.Add(settings,2,0);
        settings.Click+=delegate { settingsSidebar.Visible=!settingsSidebar.Visible; };
        TableLayoutPanel hero=Surface(); body.Controls.Add(hero);
        TableLayoutPanel heroColumns=Grid(2); heroColumns.ColumnStyles[0].Width=62; heroColumns.ColumnStyles[1].Width=38; hero.Controls.Add(heroColumns);
        TableLayoutPanel introduction=Grid(1); introduction.Margin=new Padding(6,4,16,0); heroColumns.Controls.Add(introduction,0,0);
        badge.AutoSize=true; badge.Font=new Font("Segoe UI",9,FontStyle.Bold); badge.Margin=new Padding(0,0,0,8); introduction.Controls.Add(badge);
        status.AutoSize=true; status.Dock=DockStyle.Top; status.Font=new Font("Segoe UI",21,FontStyle.Bold); status.Margin=new Padding(0,0,0,8); introduction.Controls.Add(status);
        subtitle.AutoSize=true; subtitle.Dock=DockStyle.Top; subtitle.Margin=new Padding(0,0,0,10); introduction.Controls.Add(subtitle);
        adapter.AutoSize=true; adapter.Dock=DockStyle.Top; introduction.Controls.Add(adapter);
        artwork.Dock=DockStyle.Fill; artwork.Height=156; artwork.MinimumSize=new Size(0,156); heroColumns.Controls.Add(artwork,1,0);
        introduction.SizeChanged+=delegate { int w=Math.Max(100,introduction.ClientSize.Width-24); status.MaximumSize=subtitle.MaximumSize=adapter.MaximumSize=new Size(w,0); };
        TableLayoutPanel insights=Surface(); body.Controls.Add(insights);
        insights.Controls.Add(TextLabel("CONNECTION INSIGHTS · HTTPS LATENCY HISTORY","نمودار اتصال · سابقهٔ تأخیر HTTPS",10,true));
        chart.Dock=DockStyle.Fill; chart.Height=88; chart.MinimumSize=new Size(0,88); insights.Controls.Add(chart);
        delay.AutoSize=true; insights.Controls.Add(delay);
        var gauges=Grid(2); insights.Controls.Add(gauges);
        downloadGauge.Dock=uploadGauge.Dock=DockStyle.Fill;
        downloadGauge.Height=uploadGauge.Height=110; downloadGauge.AutoSize=uploadGauge.AutoSize=false;
        gauges.Controls.Add(downloadGauge,0,0); gauges.Controls.Add(uploadGauge,1,0);
        L(downloadGauge,"Download","دریافت"); L(uploadGauge,"Upload","ارسال");
        TableLayoutPanel actions=Grid(3); insights.Controls.Add(actions);
        StyleButton(check,"",0,0,180,true); actions.Controls.Add(check,0,0); L(check,"Check connection","بررسی اتصال");
        StyleButton(restore,"",0,0,140,false); actions.Controls.Add(restore,1,0); L(restore,"Restore","بازگردانی");
        StyleButton(cancel,"",0,0,140,false); actions.Controls.Add(cancel,2,0); L(cancel,"Cancel","لغو"); 
        var sariScroll = new SmoothScroll { Dock=DockStyle.Fill, AutoScroll=true, Padding=new Padding(20), BackColor=BackColor };
        sariTab.Controls.Add(sariScroll);
        TableLayoutPanel account=Surface(); account.Dock=DockStyle.Top; sariScroll.Controls.Add(account);
        account.Controls.Add(TextLabel("SARI — SharePoint and NAS drives","ساری — شیرپوینت و درایوهای شبکه",16,true));
        TableLayoutPanel fields=Grid(2); account.Controls.Add(fields);
        fields.Controls.Add(TextLabel("Username","نام کاربری",10,false),0,0); fields.Controls.Add(TextLabel("Password","گذرواژه",10,false),1,0);
        user.Dock=password.Dock=DockStyle.Fill; user.Font=password.Font=new Font("Segoe UI",13); user.Margin=password.Margin=new Padding(0,6,12,12); password.UseSystemPasswordChar=true;
        fields.Controls.Add(new InputShell(user),0,1); fields.Controls.Add(new InputShell(password,true),1,1);
        TableLayoutPanel savedRow=Grid(2); account.Controls.Add(savedRow); remember.AutoSize=true; remember.Dock=DockStyle.Fill; remember.Checked=true; remember.Margin=new Padding(0,8,8,8); savedRow.Controls.Add(remember,0,0); L(remember,"Remember login on this device","ذخیرهٔ ورود روی این دستگاه");
        StyleButton(forget,"",0,0,200,false); savedRow.Controls.Add(forget,1,0); L(forget,"Forget saved login","حذف ورود ذخیره‌شده");
        TableLayoutPanel networkActions=Grid(2); account.Controls.Add(networkActions);
        StyleButton(connect,"",0,0,220,true); networkActions.Controls.Add(connect,0,0); L(connect,"Connect SARI","اتصال به ساری");
        StyleButton(disconnect,"",0,0,220,false); networkActions.Controls.Add(disconnect,1,0);
        L(disconnect,"Disconnect SARI","قطع اتصال ساری");
        StyleButton(nas,"",0,0,220,false); account.Controls.Add(nas);
        L(nas,"Create NAS drives (Z: and Y:)","ایجاد درایوهای شبکه (Z: و Y:)");
        sariLog.Dock=DockStyle.Fill; sariLog.Multiline=true; sariLog.ReadOnly=true; sariLog.Height=145;
        sariLog.ScrollBars=ScrollBars.Vertical; sariLog.BackColor=Color.FromArgb(22,25,32); account.Controls.Add(sariLog);
        BuildSettingsTab(settingsTab);
        if(preview && Environment.GetEnvironmentVariable("WORKINTERNET_PREVIEW_SETTINGS")=="1")
            Shown+=delegate { settingsSidebar.Show(); };
        BuildInternetTab(internetTab);
        TableLayoutPanel detail=Surface(); detailSurface=detail; detail.Visible=false; body.Controls.Add(detail); detail.Controls.Add(TextLabel("Connection details","جزئیات اتصال",14,true));
        log.Dock=DockStyle.Fill; log.Height=130; log.MinimumSize=new Size(0,130); log.Multiline=true; log.ReadOnly=true; log.ScrollBars=ScrollBars.Vertical; log.BorderStyle=BorderStyle.None; log.Font=new Font("Segoe UI",10); log.Margin=new Padding(0,12,0,0); detail.Controls.Add(log);
        L(log,"Ready. Checks do not change your network settings.","آماده. بررسی اتصال، تنظیمات شبکه را تغییر نمی‌دهد.");
        StyleButton(detailsToggle,"",0,0,180,false); body.Controls.Add(detailsToggle); L(detailsToggle,"Connection details  ⌄","جزئیات اتصال  ⌄");
        detailsToggle.Click+=delegate { detail.Visible=!detail.Visible; };
        TableLayoutPanel footer=Grid(2); body.Controls.Add(footer);
        StyleButton(browser,"",0,0,180,false); footer.Controls.Add(browser,0,0); L(browser,"Open browser ↗","باز کردن مرورگر ↗");
        StyleButton(updates,"",0,0,180,false); footer.Controls.Add(updates,1,0); L(updates,"Check for updates","بررسی به‌روزرسانی");
        Controls.Add(toast);
        toastTimer.Tick+=delegate { toastTimer.Stop(); toast.Hide(); };
        FormClosed+=delegate { toastTimer.Dispose(); };
        ApplyPalette();

        forget.Click+=delegate { if(preview || ActionBusy()) return; try { CredentialStore.Forget(); user.Clear(); password.Clear(); sariLog.Text=T("Saved login removed from this device.","ورود ذخیره‌شده حذف شد."); } catch(Exception ex) { sariLog.Text=ex.Message; ShowToast(ex.Message); } };
        remember.CheckedChanged+=delegate { if(!remember.Checked && !preview) try { CredentialStore.Forget(); } catch(Exception ex) { sariLog.Text=ex.Message; ShowToast(ex.Message); } };
        if(!preview) try {
            string[] saved=CredentialStore.Load(); if(saved!=null) user.Text=saved[0];
            string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"WorkInternetV3");
            sariConnected=File.Exists(Path.Combine(profile,"dns-backup.xml")) || File.Exists(Path.Combine(profile,"global-dns-backup.xml"));
            SetBusy(false);
        } catch(Exception ex) { sariLog.Text=ex.Message; ShowToast(ex.Message); }
        updates.Click+=async delegate { if(preview || ActionBusy()) return; SetBusy(true); try { await RegularUpdater.Run(this); } catch(Exception ex) { ShowToast(ex.Message); } finally { SetBusy(false); } };
        connect.Click+=async delegate { if(!preview) await ChangeProfile("connect"); };
        nas.Click+=async delegate { if(!preview && !ActionBusy()) await ConnectNas(); };
        restore.Click+=async delegate { if(!preview) await ChangeProfile("restore"); };
        disconnect.Click+=async delegate {
            if(preview || ActionBusy()) return;
            if(DarkDialog.Show(this,T("Close files on the NAS drives first. Disconnect removes the SARI drives and restores the previous DNS settings.",
                "ابتدا فایل‌های باز روی درایوهای شبکه را ببندید. با قطع اتصال، درایوهای ساری حذف می‌شوند و تنظیمات قبلی DNS بازگردانده می‌شود."),
                disconnect.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning)==DialogResult.Yes)
                await ChangeProfile("disconnect");
        };
        check.Click+=async delegate { if(!preview) await CheckConnection(); };
        cancel.Click+=delegate { if(checkCancellation!=null) checkCancellation.Cancel(); else ShowToast(T("No connection test is running.","آزمایش اتصالی در حال اجرا نیست.")); };
        browser.Click+=delegate { if(!preview) try { Process.Start(new ProcessStartInfo("https://www.microsoft.com/") { UseShellExecute=true }); } catch(Exception ex) { log.Text=ex.Message; ShowToast(ex.Message); } };
        FormClosing+=delegate(object sender,FormClosingEventArgs e) { if(busy) e.Cancel=true; };
        SetLanguage(fa);
        ResumeLayout(true);
        FormClosed+=delegate { artwork.Dispose(); chart.Dispose(); };
    }

    internal void VerifyUI(string file) {
        try {
            foreach(var item in localized) if(item.Key.ForeColor!=ink) throw new Exception("Initial text color mismatch");
            ConnectionReport sample=new ConnectionReport(); sample.TargetMs.Add(120); sample.TargetMs.Add(350); chart.Add(sample); artwork.SetReport(sample);
            ConnectionReport gap=new ConnectionReport(); gap.TargetMs.Add(null); gap.TargetMs.Add(null); chart.Add(gap); chart.Add(sample);
            using(Bitmap plot=new Bitmap(chart.Width,chart.Height)) chart.DrawToBitmap(plot,new Rectangle(0,0,chart.Width,chart.Height));
            SetLanguage(false);
            int before=checksStarted; string details=log.Text; Stopwatch timer=Stopwatch.StartNew();
            for(int i=0;i<40;i++) SetLanguage(i%2==0);
            timer.Stop();
            if(checksStarted!=before || log.Text!=details || busy) throw new Exception("Language switch changed connection state");
            SetBusy(true);
            if(!user.ReadOnly || !connect.Enabled || !disconnect.Enabled || !cancel.Enabled) throw new Exception("Busy actions cannot show feedback");
            ShowToast("Test feedback");
            if(!toast.Visible || toast.Text!="Test feedback") throw new Exception("Toast did not show");
            toastTimer.Stop(); toast.Hide();
            SetBusy(false);
            light=true; ApplyPalette();
            if(BackColor.GetBrightness()<.8f || user.ForeColor.GetBrightness()>.5f) throw new Exception("Light palette failed");
            light=false; ApplyPalette();
            using(var stopped=new CancellationTokenSource())
            {
                stopped.Cancel();
                try { Program.Check(stopped.Token); throw new Exception("Cancelled check continued"); }
                catch(OperationCanceledException) { }
            }
            artwork.Working=true;
            Stopwatch motion=Stopwatch.StartNew(); while(motion.ElapsedMilliseconds<160) { Application.DoEvents(); System.Threading.Thread.Sleep(2); }
            artwork.Working=false;
            if(artwork.MotionAllowed && artwork.Frames<2) throw new Exception("Animation did not advance");
            foreach(Size size in new Size[]{new Size(660,560),new Size(1000,940),new Size(1440,1000)})
            {
                ClientSize=size;
                selectPage(0); Application.DoEvents();
                if(!check.Visible || check.Width<100 || check.Parent.BackColor.GetBrightness()>.5f) throw new Exception("Main layout failed");
                selectPage(1); Application.DoEvents();
                if(!internetConnect.Visible || internetConnect.Width<100 || internetConnect.Parent.BackColor.GetBrightness()>.5f) throw new Exception("Internet layout failed");
                selectPage(2); Application.DoEvents();
                if(!user.Visible || user.Width<100 || connect.Width<100 || disconnect.Width<100) throw new Exception("SARI layout failed");
                settingsSidebar.Show(); Application.DoEvents();
                if(!settingsSidebar.Visible || settingsSidebar.Width<300 || !user.Visible) throw new Exception("Settings did not open alongside the active tab");
                settingsSidebar.Hide();
            }
            selectPage(0);
            settingsSidebar.Show();
            var networkButton=localized.First(item=>item.Value[0]=="Network Setting").Key as Button;
            var themeSwitch=localized.First(item=>item.Key is ThemeSwitch).Key as ThemeSwitch;
            networkButton.PerformClick();
            if(!localized.First(item=>item.Value[0]=="HTTPS test website").Key.Visible) throw new Exception("Network settings did not expand");
            themeSwitch.Checked=true;
            if(!light || BackColor.GetBrightness()<.8f) throw new Exception("Sidebar theme switch failed");
            themeSwitch.Checked=false;
            settingsSidebar.Hide();
            foreach(var entry in new[] { (TextBox)Controls.Find("InternetPassword",true)[0], password })
            {
                selectPage(entry==password ? 2 : 1);
                var eye=entry.Parent.Controls.OfType<PasswordEye>().Single();
                if(!entry.UseSystemPasswordChar || !eye.Visible) throw new Exception("Password field did not start masked");
                entry.Text="preview";
                eye.PerformClick();
                if(entry.UseSystemPasswordChar || entry.Text!="preview") throw new Exception("Password reveal failed");
                eye.PerformClick();
                if(!entry.UseSystemPasswordChar) throw new Exception("Password hide failed");
                eye.PerformClick();
                entry.Clear();
                if(!entry.UseSystemPasswordChar) throw new Exception("Cleared password stayed visible");
            }
            selectPage(0);
            File.WriteAllText(file,"PASS: 40 language switches, no network checks, state preserved, edit colors stable, animation advances, 3 resize sizes. Switch average: "+(timer.Elapsed.TotalMilliseconds/40).ToString("0.00")+" ms");
        } catch(Exception ex) { File.WriteAllText(file,"FAIL: "+ex); Environment.ExitCode=1; }
    }
    internal string Translate(string en,string persian) { return T(en,persian); }
    private void BuildSettingsTab(Panel tab)
    {
        var scroll=new SmoothScroll { Dock=DockStyle.Fill, AutoScroll=true, Padding=new Padding(20), BackColor=BackColor };
        tab.Controls.Add(scroll);
        var menu=Surface(); menu.Dock=DockStyle.Top; scroll.Controls.Add(menu);
        menu.Controls.Add(TextLabel("Settings","تنظیمات",17,true));
        var sections=Grid(1);
        menu.Controls.Add(sections);
        string[] names={"Network Setting","Language mode","Language","About this app"};
        string[] translated={"تنظیمات شبکه","حالت زبان","زبان","دربارهٔ برنامه"};
        var panels=new TableLayoutPanel[names.Length];
        for(int i=0;i<names.Length;i++)
        {
            int index=i;
            panels[i]=Grid(1);
            sections.Controls.Add(panels[i],0,i*2+1);
            panels[i].Hide();
            var item=new GlassButton();
            StyleButton(item,"",0,0,160,false);
            sections.Controls.Add(item,0,i*2);
            L(item,names[i],translated[i]);
            item.Click+=delegate {
                bool open=!panels[index].Visible;
                for(int j=0;j<panels.Length;j++) panels[j].Visible=open && j==index;
            };
        }
        var mode=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Dock=DockStyle.Top };
        mode.Items.AddRange(new object[]{"Manual / دستی","Follow Windows / پیروی از ویندوز"});
        mode.SelectedIndex=followWindowsLanguage ? 1 : 0;
        panels[1].Controls.Add(mode);
        StyleButton(language,"",0,0,100,false);
        panels[2].Controls.Add(language);
        mode.SelectionChangeCommitted+=delegate { SetLanguagePreference(mode.SelectedIndex==1,manualPersian); };
        language.Click+=delegate {
            mode.SelectedIndex=0;
            SetLanguagePreference(false,!fa);
        };
        panels[3].Controls.Add(TextLabel("Ferdowsi Connection System","سامانه جامع ارتباط فردوسی",11,true));
        string version=Assembly.GetExecutingAssembly().GetName().Version.ToString();
        panels[3].Controls.Add(TextLabel("Version "+version,"نسخهٔ "+version,10,false));
        panels[3].Controls.Add(TextLabel("Connection diagnostics, Ferdowsi internet and SARI network access.",
            "بررسی اتصال، اینترنت فردوسی و دسترسی به شبکهٔ ساری.",10,false));

        string themePath=Path.Combine(SettingsDirectory,"theme.txt");
        if(preview) light=Environment.GetEnvironmentVariable("WORKINTERNET_PREVIEW_THEME")=="light";
        else try { light=File.Exists(themePath) && File.ReadAllText(themePath)=="light"; } catch(IOException) { }
        var theme=new ThemeSwitch { Checked=light, Dock=DockStyle.Top, Height=38 };
        menu.Controls.Add(theme);
        L(theme,"Color mode · Light","حالت رنگ · روشن");
        theme.CheckedChanged+=delegate {
            light=theme.Checked;
            ApplyPalette();
            if(!preview) try { Directory.CreateDirectory(SettingsDirectory); File.WriteAllText(themePath,light?"light":"dark"); }
            catch(Exception ex) { ShowToast(ex.Message); }
        };
        BuildNetworkSettings(panels[0]);
    }
    private void BuildNetworkSettings(TableLayoutPanel panel)
    {
        string path=Path.Combine(SettingsDirectory,"settings.txt");
        string[] saved=null;
        if(!preview) try { if(File.Exists(path)) saved=File.ReadAllLines(path); } catch(IOException) { }
        if(saved!=null && saved.Length==6) SetNetworkPreferences(saved);
        string[] labels={"HTTPS test website","Download test (MiB)","Upload test (MiB)","Test timeout (seconds)","SARI DNS domain","SARI IPv4 DNS servers (optional, comma-separated)"};
        string[] persian={"وب‌سایت آزمایش HTTPS","آزمایش دریافت (مبی‌بایت)","آزمایش ارسال (مبی‌بایت)","مهلت آزمایش (ثانیه)","دامنهٔ DNS ساری","سرورهای IPv4 DNS ساری (اختیاری، جداشده با ویرگول)"};
        string[] values={testWebsite,downloadMiB.ToString(),uploadMiB.ToString(),testTimeout.ToString(),sariDomain,sariDns};
        var entries=new TextBox[values.Length];
        for(int i=0;i<values.Length;i++)
        {
            panel.Controls.Add(TextLabel(labels[i],persian[i],10,false));
            entries[i]=new TextBox { Text=values[i], Dock=DockStyle.Fill };
            panel.Controls.Add(new InputShell(entries[i]));
        }
        var save=new GlassButton(); StyleButton(save,"",0,0,160,false); panel.Controls.Add(save); L(save,"Save settings","ذخیرهٔ تنظیمات");
        var message=new SmoothLabel { AutoSize=true }; panel.Controls.Add(message);
        save.Click+=delegate {
            if(preview || ActionBusy()) return;
            var input=Array.ConvertAll(entries,entry=>entry.Text.Trim());
            if(!SetNetworkPreferences(input))
            {
                message.Text=T("Use an HTTPS URL, download 1–20 MiB, upload 1–10 MiB, timeout 3–90 seconds, a DNS domain and optional IPv4 addresses.",
                    "نشانی HTTPS، دریافت ۱ تا ۲۰ و ارسال ۱ تا ۱۰ مبی‌بایت، مهلت ۳ تا ۹۰ ثانیه، دامنه و نشانی IPv4 معتبر وارد کنید."); ShowToast(message.Text);
                return;
            }
            try
            {
                Directory.CreateDirectory(SettingsDirectory); File.WriteAllLines(path,input);
                message.Text=T("Saved. Used for the next check or SARI connection.","ذخیره شد. در بررسی یا اتصال بعدی ساری اعمال می‌شود.");
                RenderConnectionState();
            }
            catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
        };
    }
    private bool SetNetworkPreferences(string[] input)
    {
        Uri website;
        int down, up, timeout;
        if(!Uri.TryCreate(input[0],UriKind.Absolute,out website) || website.Scheme!="https" || website.UserInfo.Length!=0 ||
            !Int32.TryParse(input[1],out down) || down<1 || down>20 ||
            !Int32.TryParse(input[2],out up) || up<1 || up>10 ||
            !Int32.TryParse(input[3],out timeout) || timeout<3 || timeout>90 ||
            Uri.CheckHostName(input[4])!=UriHostNameType.Dns) return false;
        string dns="";
        if(input[5].Length!=0)
        {
            var addresses=new System.Collections.Generic.List<string>();
            foreach(string value in input[5].Split(','))
            {
                IPAddress address;
                if(!IPAddress.TryParse(value.Trim(),out address) || address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork) return false;
                addresses.Add(address.ToString());
            }
            dns=String.Join(",",addresses);
        }
        testWebsite=website.AbsoluteUri; downloadMiB=down; uploadMiB=up; testTimeout=timeout; sariDomain=input[4]; sariDns=dns;
        return true;
    }
    private void BuildInternetTab(Panel tab)
    {
        var panel = Surface();
        panel.Dock = DockStyle.Top;
        var scroll=new SmoothScroll { Dock=DockStyle.Fill, AutoScroll=true, Padding=new Padding(20), BackColor=BackColor };
        tab.Controls.Add(scroll); scroll.Controls.Add(panel);
        panel.Controls.Add(TextLabel("Ferdowsi University Internet","اینترنت دانشگاه فردوسی",16,true));
        var fields = Grid(2);
        panel.Controls.Add(fields);
        fields.Controls.Add(TextLabel("Username","نام کاربری",10,false),0,0);
        fields.Controls.Add(TextLabel("Password","گذرواژه",10,false),1,0);
        var internetUser = new TextBox { Dock=DockStyle.Fill };
        var internetPassword = new TextBox { Name="InternetPassword", Dock=DockStyle.Fill, UseSystemPasswordChar=true };
        fields.Controls.Add(new InputShell(internetUser),0,1);
        fields.Controls.Add(new InputShell(internetPassword,true),1,1);
        var rememberInternet = new CheckBox { AutoSize=true };
        panel.Controls.Add(rememberInternet); L(rememberInternet,"Remember me","مرا به خاطر بسپار");
        var actions = Grid(2);
        panel.Controls.Add(actions);
        StyleButton(internetConnect,"",0,0,180,true); actions.Controls.Add(internetConnect,0,0); L(internetConnect,"Connect","اتصال");
        StyleButton(internetDisconnect,"",0,0,180,false); actions.Controls.Add(internetDisconnect,1,0); L(internetDisconnect,"Disconnect","قطع اتصال");
        var message = internetMessage; panel.Controls.Add(message);
        L(message,"Signed out","خارج شده");
        var network = new TextBox { Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Both, WordWrap=false, Dock=DockStyle.Fill, Height=210, BorderStyle=BorderStyle.None, BackColor=Color.FromArgb(22,25,32) };
        panel.Controls.Add(network);
        StyleButton(clearInternetLogs,"",0,0,180,false); panel.Controls.Add(clearInternetLogs);
        L(clearInternetLogs,"Clear logs","پاک کردن گزارش‌ها");
        clearInternetLogs.Click+=delegate { network.Clear(); };
        Action<string> refreshNetwork=previous=> {
            try {
                network.Text=T("Previous network settings","تنظیمات قبلی شبکه")+Environment.NewLine+previous+Environment.NewLine+
                    T("Current network settings","تنظیمات فعلی شبکه")+Environment.NewLine+Program.NetworkSettings("internet-current-network.txt");
            } catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
        };
        Func<string> previousNetwork=()=> {
            string file=Path.Combine(SettingsDirectory,"internet-previous-network.txt");
            return File.Exists(file) ? File.ReadAllText(file) : T("No previous snapshot","تنظیمات قبلی ثبت نشده‌اند");
        };
        if(!preview)
        {
            try
            {
                string[] saved=CredentialStore.Load(true);
                if(saved!=null) { internetUser.Text=saved[0]; rememberInternet.Checked=true; }
                refreshNetwork(previousNetwork());
            }
            catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
        }
        rememberInternet.CheckedChanged+=delegate {
            if(preview || rememberInternet.Checked) return;
            try { CredentialStore.Forget(true); } catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
        };
        internetConnect.Click+=async delegate {
            if(preview || ActionBusy()) return;
            if(internetSignedIn) { ShowToast(T("Already connected to Ferdowsi.","اتصال فردوسی برقرار است.")); return; }
            string username=internetUser.Text.Trim(), secret=internetPassword.Text;
            SetBusy(true);
            internetUser.ReadOnly=internetPassword.ReadOnly=true;
            rememberInternet.Enabled=false;
            try
            {
                if(secret.Length==0 && rememberInternet.Checked)
                {
                    string[] saved=CredentialStore.Load(true);
                    if(saved!=null && saved[0]==username) secret=saved[1];
                }
                if(username.Length==0 || secret.Length==0)
                {
                    message.Text=T("Enter your internet username and password.","نام کاربری و گذرواژهٔ اینترنت را وارد کنید."); ShowToast(message.Text);
                    return;
                }
                message.Text=T("Approve the administrator prompt to enable Ethernet, then sign in.","برای فعال کردن اترنت، درخواست مدیر ویندوز را تأیید کنید.");
                string previous=await Task.Run(() => Program.NetworkSettings("internet-previous-network.txt"));
                verifiedInternetAdapters=await Task.Run(() => {
                    string adapters=Program.Apply("internet-on");
                    DomainLogin.Authenticate(username, secret);
                    return adapters;
                });
                internetSignedIn=true;
                message.Text=T("Ferdowsi domain login verified.","ورود به دامنهٔ فردوسی تأیید شد.");
                refreshNetwork(previous);
                if(rememberInternet.Checked) CredentialStore.Save(username,secret,true);
            }
            catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
            finally
            {
                internetPassword.Clear(); internetUser.ReadOnly=internetPassword.ReadOnly=false;
                rememberInternet.Enabled=true; SetBusy(false);
            }
        };
        internetDisconnect.Click+=async delegate {
            if(preview || ActionBusy()) return;
            if(!internetSignedIn)
            {
                SetBusy(true);
                try { detectedInternetAdapters=await Task.Run(() => Program.Apply("internet-detect")); }
                catch(Exception ex) { detectedInternetAdapters=""; message.Text=ex.Message; ShowToast(ex.Message); return; }
                finally { SetBusy(false); }
            }
            if(!FerdowsiConnectionIsActive())
            {
                internetSignedIn=false;
                verifiedInternetAdapters="";
                message.Text=T("You’re not connected to Ferdowsi. Use Connect to verify your domain login.",
                    "به فردوسی متصل نیستید. برای تأیید ورود به دامنه، اتصال را انتخاب کنید.");
                SetBusy(false);
                ShowToast(message.Text);
                return;
            }
            if(DarkDialog.Show(this,T("Turn off wired Ethernet? This also interrupts any SARI traffic using Ethernet.",
                "اترنت خاموش شود؟ ترافیک ساری روی اترنت نیز قطع خواهد شد."),internetDisconnect.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes) return;
            SetBusy(true);
            try
            {
                string previous=await Task.Run(() => Program.NetworkSettings("internet-previous-network.txt"));
                string adapters=internetSignedIn ? verifiedInternetAdapters : detectedInternetAdapters;
                await Task.Run(() => Program.Apply("internet-off",adapterIds:adapters));
                internetSignedIn=false;
                verifiedInternetAdapters="";
                detectedInternetAdapters="";
                internetPassword.Clear();
                message.Text=T("Wired Ethernet disconnected.","اتصال اترنت قطع شد.");
                refreshNetwork(previous);
            }
            catch(Exception ex) { message.Text=ex.Message; ShowToast(ex.Message); }
            finally { SetBusy(false); }
        };
    }
    private Label AddLabel(Control parent, string text, int x, int y, int w, int h, float size, Color color, bool bold)
    {
        Label label = new SmoothLabel { Text = text, Location = new Point(x, y), Size = new Size(w, h), ForeColor = color, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular) }; parent.Controls.Add(label); return label;
    }
    private static TableLayoutPanel Grid(int columns) {
        TableLayoutPanel panel=new SmoothLayout { AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Top,ColumnCount=columns,Margin=Padding.Empty,Padding=Padding.Empty };
        for(int i=0;i<columns;i++) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100F/columns)); return panel;
    }
    private TableLayoutPanel Surface() { TableLayoutPanel panel=Grid(1); ((SmoothLayout)panel).IsSurface=true; panel.BackColor=Color.FromArgb(29,32,40); panel.Padding=new Padding(16); panel.Margin=new Padding(0,0,0,16); return panel; }
    private Label TextLabel(string en,string persian,float size,bool bold) { Label label=new SmoothLabel { AutoSize=true,Dock=DockStyle.Top,Font=new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular),Margin=new Padding(0,0,0,8) }; L(label,en,persian); return label; }
    private Color ButtonColor(bool primary)
    {
        return light ? (primary ? Color.FromArgb(199,222,239) : Color.FromArgb(229,236,244))
            : (primary ? Color.FromArgb(54,69,83) : Color.FromArgb(34,38,47));
    }
    private void ApplyPalette()
    {
        ink=light ? Color.FromArgb(26,42,59) : Color.FromArgb(232,234,240);
        BackColor=light ? Color.FromArgb(240,245,250) : Color.FromArgb(20,22,28);
        ForeColor=ink;
        ColorControls(this);
        toast.BackColor=ButtonColor(true);
        selectPage(activePage);
        Invalidate(true);
    }
    private void ColorControls(Control parent)
    {
        foreach(Control control in parent.Controls)
        {
            control.ForeColor=ink;
            control.BackColor=parent.BackColor;
            var surface=control as SmoothLayout;
            if(surface!=null && surface.IsSurface) control.BackColor=light ? Color.White : Color.FromArgb(29,32,40);
            if(control is TextBox || control is ComboBox || control is InputShell) control.BackColor=light ? Color.FromArgb(245,248,252) : Color.FromArgb(22,25,32);
            if(control is Button && !(control is PasswordEye)) control.BackColor=ButtonColor(control.Tag is bool && (bool)control.Tag);
            ColorControls(control);
        }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr handle,string app,string id);
    private void ThemeNative(Control parent) { foreach(Control c in parent.Controls) { Control captured=c; if(c is TextBox || c is SmoothScroll) { c.HandleCreated+=delegate { try { SetWindowTheme(captured.Handle,"DarkMode_Explorer",null); } catch { } }; } ThemeNative(c); } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); TryDarkTitle(); }
    private void TryDarkTitle() { try { int enabled=1; DwmSetWindowAttribute(Handle,20,ref enabled,4); } catch { } }
    private void StyleButton(Button button,string text,int x,int y,int width,bool primary) {
        button.Text=text; button.Dock=DockStyle.Fill; button.Height=44; button.MinimumSize=new Size(0,44); button.Margin=new Padding(0,6,10,6); button.FlatStyle=FlatStyle.Flat; button.FlatAppearance.BorderSize=0;
        button.Tag=primary; button.BackColor=ButtonColor(primary); button.ForeColor=ink; button.Font=new Font("Segoe UI",10,FontStyle.Bold); button.Cursor=Cursors.Hand;
    }
    private void SetBusy(bool value)
    {
        busy=value;
        remember.Enabled=!value;
        // ReadOnly preserves the configured foreground. Disabled native edits use system colors.
        user.ReadOnly=password.ReadOnly=value;
        artwork.Working=value;
        Cursor=Cursors.Default;
    }
    private async Task ConnectNas()
    {
        if(sariCredential==null) { ShowToast(T("Connect to SARI before creating NAS drives.","ابتدا به ساری متصل شوید.")); return; }
        SetBusy(true);
        sariLog.Text = T("Connecting NAS drives…", "در حال اتصال به درایوهای شبکه…");
        try
        {
            await ConnectNasDrive("Z:", "Daily-Temp", sariCredential);
            await ConnectNasDrive("Y:", "Archive", sariCredential);
        }
        finally { SetBusy(false); }
    }

    private async Task ConnectNasDrive(string drive, string share, NetworkCredential credential)
    {
        string label = drive + "  " + share;
        sariLog.AppendText(Environment.NewLine + label + "  " + T("Connecting…", "در حال اتصال…"));
        try
        {
            await Task.Run(() => NasShares.Connect(drive, share, credential));
            sariLog.AppendText(Environment.NewLine + label + "  " + T("Connected and verified.", "متصل و تأیید شد."));
        }
        catch (Exception ex)
        {
            sariLog.AppendText(Environment.NewLine + label + "  " + T("Could not connect: ", "اتصال ناموفق: ") + ex.Message); ShowToast(label + " — " + ex.Message);
        }
    }

    private async Task ChangeProfile(string operation)
    {
        bool isConnect=operation=="connect", isDisconnect=operation=="disconnect";
        TextBox outputBox=isConnect || isDisconnect ? sariLog : log;
        string username = user.Text.Trim(), secret = password.Text;
        if(ActionBusy()) return;
        if(isConnect && sariCredential!=null) { ShowToast(T("Already connected to SARI.","اتصال ساری برقرار است.")); return; }
        if (isConnect && secret.Length == 0 && remember.Checked) { try { string[] saved = CredentialStore.Load(); if (saved != null && saved[0] == username) secret = saved[1]; } catch (Exception ex) { outputBox.Text = ex.Message; ShowToast(ex.Message); return; } }
        if (isConnect && (username.Length == 0 || secret.Length == 0)) { outputBox.Text = T("Enter your SARI username and password first.","ابتدا نام کاربری و گذرواژهٔ ساری را وارد کنید."); ShowToast(outputBox.Text); user.Focus(); return; }
        SetBusy(true);
        if(outputBox==log) detailSurface.Visible=true;
        outputBox.Text=T("Approve the Windows administrator prompt to continue.","برای ادامه، درخواست دسترسی مدیر ویندوز را تأیید کنید.");

        bool profileApplied=false;
        try
        {
            if (isDisconnect)
            {
                await Task.Run(() => {
                    NasShares.Disconnect("Z:", "Daily-Temp");
                    NasShares.Disconnect("Y:", "Archive");
                });
            }
            string profileOperation=isConnect ? "connect" : isDisconnect ? "disconnect-sari" : "restore";
            outputBox.Text=await Task.Run(() => Program.Apply(profileOperation,sariDomain,sariDns));
            profileApplied=true;
            if (isConnect)
            {
                await Task.Run(() => { DomainLogin.Authenticate(username, secret); DomainLogin.Save(username, secret); });
                sariCredential=DomainLogin.Parse(username, secret);
                sariConnected=true;
                outputBox.AppendText(Environment.NewLine + T("SARI login verified. Mapping network drives…","ورود به ساری تأیید شد. در حال اتصال درایوهای شبکه…"));
                if (remember.Checked) { try { CredentialStore.Save(username, secret); } catch (Exception ex) { outputBox.AppendText(Environment.NewLine + ex.Message); ShowToast(ex.Message); } }
                await ConnectNasDrive("Z:", "Daily-Temp", sariCredential);
                await ConnectNasDrive("Y:", "Archive", sariCredential);
            }
            else
            {
                await Task.Run(() => DomainLogin.Restore());
                sariConnected=false;
                sariCredential=null;
                string restored=T("Previous SARI settings restored.","تنظیمات قبلی ساری بازگردانده شد.");
                if(outputBox==log) sariLog.Text=restored;
                outputBox.AppendText(Environment.NewLine + restored);
            }
        }
        catch (Exception ex)
        {
            outputBox.AppendText(Environment.NewLine + ex.Message); ShowToast(ex.Message);
            if(isConnect && profileApplied && !sariConnected)
            {
                sariConnected=true;
                outputBox.AppendText(Environment.NewLine + T("DNS was applied. Retry Connect or use Disconnect SARI to restore DNS.","تنظیمات DNS اعمال شد. دوباره اتصال را امتحان کنید یا برای بازگردانی DNS، اتصال ساری را قطع کنید."));
            }
        }
        finally { password.Clear(); SetBusy(false); }
    }
    private async Task CheckConnection()
    {
        if(ActionBusy()) return;
        checksStarted++;
        SetBusy(true);
        checkCancellation=new CancellationTokenSource();
        var token=checkCancellation.Token;
        
        detailSurface.Visible=true;
        log.Text="";
        RenderConnectionState();
        string website=testWebsite;
        int download=downloadMiB, upload=uploadMiB, timeout=testTimeout;
        downloadGauge.Speed=uploadGauge.Speed=null;
        downloadGauge.Invalidate(); uploadGauge.Invalidate();
        var progress=new Progress<Tuple<bool,double>>(sample=> {
            if(checkCancellation==null || checkCancellation.Token!=token || token.IsCancellationRequested) return;
            var gauge=sample.Item1 ? uploadGauge : downloadGauge;
            gauge.Speed=sample.Item2; gauge.Invalidate();
        });
        var measurement=Task.Run(() => Program.Check(token,website,download,upload,timeout,
            (isUpload,speed)=>((IProgress<Tuple<bool,double>>)progress).Report(Tuple.Create(isUpload,speed))));
        var detection=Task.Run(() => Program.Apply("internet-detect"));
        try
        {
            try { log.Text=await Task.Run(() => Program.NetworkSettings()); }
            catch(Exception ex) { log.Text=ex.Message; ShowToast(ex.Message); }
            try
            {
                detectedInternetAdapters=await detection;
                internetMessage.Text=FerdowsiConnectionIsActive()
                    ? T("Ferdowsi connection detected.","اتصال فردوسی شناسایی شد.")
                    : T("No verified Ferdowsi connection detected.","اتصال تأییدشدهٔ فردوسی شناسایی نشد.");
            }
            catch(Exception ex)
            {
                detectedInternetAdapters="";
                internetMessage.Text=T("Could not check the Ferdowsi domain: ","بررسی دامنهٔ فردوسی ناموفق بود: ")+ex.Message;
            }
            log.AppendText(Environment.NewLine+internetMessage.Text);
            var report=await measurement;
            token.ThrowIfCancellationRequested();
            lastReport=report;
            chart.Add(report); artwork.SetReport(report);
            downloadGauge.Speed=report.Download; uploadGauge.Speed=report.Upload;
            downloadGauge.Invalidate(); uploadGauge.Invalidate();
            if(report.Details.Length>0) { log.AppendText(Environment.NewLine + report.Details); ShowToast(report.Details.Trim()); }
        }
        catch(OperationCanceledException) { downloadGauge.Speed=uploadGauge.Speed=null; downloadGauge.Invalidate(); uploadGauge.Invalidate(); log.AppendText(Environment.NewLine + T("Connection test cancelled.","آزمایش اتصال لغو شد.")); }
        catch(Exception ex) { log.AppendText(Environment.NewLine + ex.Message); ShowToast(ex.Message); }
        finally
        {
             checkCancellation.Dispose(); checkCancellation=null;
            SetBusy(false); RenderConnectionState();
        }
    }
}
