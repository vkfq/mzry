using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MzrySetup;

/// <summary>
/// mzry installer: per-user (no admin), installs to %LOCALAPPDATA%\Programs\mzry, creates Start menu /
/// desktop shortcuts, registers an uninstall entry, and installs the WebView2 Evergreen Runtime only if missing.
/// Installs NO services, scheduled tasks, autoruns or updaters.
/// Silent: mzry-setup.exe /silent
/// </summary>
public static class Program
{
    public const string WebView2ClientKey = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    public const string WebView2Bootstrapper = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "mzry");
    public static bool Pt => System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase);

    [STAThread]
    public static int Main(string[] args)
    {
        // Only one installer at a time: two concurrent extractions into the same folder corrupt files.
        using var mutex = new System.Threading.Mutex(true, @"Local\mzry-setup", out bool first);
        if (!first)
        {
            if (!args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase)))
                MessageBox.Show(Pt ? "O instalador do mzry já está aberto." : "The mzry installer is already running.", "mzry");
            return 2;
        }
        if (args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase)))
        {
            try { Installer.RunAsync(true, false, null).GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { Installer.Log("FAILED: " + ex); return 1; }
        }
        var app = new Application();
        return app.Run(new SetupWindow());
    }
}

public static class Installer
{
    public static async Task RunAsync(bool desktopShortcut, bool launch, IProgress<(double, string)>? progress)
    {
        void Report(double p, string pt, string en) => progress?.Report((p, Program.Pt ? pt : en));
        var dir = Program.InstallDir;

        Log($"install start -> {dir}");

        Report(0.02, "Fechando o mzry…", "Closing mzry…");
        await Task.Run(StopRunningCopies);

        // Extract into a staging folder, verify every file against the build manifest (size + SHA-256),
        // and only then swap it in. A failed or interrupted install never leaves a half-written app behind.
        var staging = dir + ".staging";
        Report(0.05, "Copiando arquivos…", "Copying files…");
        await Task.Run(() =>
        {
            DeleteDir(staging);
            Directory.CreateDirectory(staging);
            var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using var s = typeof(Program).Assembly.GetManifestResourceStream("payload.zip")!;
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            int total = zip.Entries.Count, i = 0;
            foreach (var e in zip.Entries)
            {
                var dest = Path.GetFullPath(Path.Combine(staging, e.FullName));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
                if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, true);
                if (++i % 8 == 0) Report(0.05 + 0.6 * i / total, "Copiando arquivos…", "Copying files…");
            }
        });

        Report(0.66, "Verificando arquivos…", "Verifying files…");
        await Task.Run(() => Verify(staging));

        Report(0.78, "Finalizando…", "Finishing…");
        await Task.Run(() =>
        {
            StopRunningCopies();
            var old = dir + ".old";
            DeleteDir(old);
            if (Directory.Exists(dir)) Retry(() => Directory.Move(dir, old));
            Retry(() => Directory.Move(staging, dir));
            try { DeleteDir(old); } catch (Exception ex) { Log("could not remove old copy: " + ex.Message); }
        });
        Log("files in place and verified");

        if (!WebView2Installed())
        {
            Report(0.82, "Instalando o Microsoft Edge WebView2 Runtime…", "Installing Microsoft Edge WebView2 Runtime…");
            await InstallWebView2();
        }

        Report(0.92, "Criando atalhos…", "Creating shortcuts…");
        var exe = Path.Combine(dir, "mzry.exe");
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "mzry.lnk"), exe);
        var desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "mzry.lnk");
        if (desktopShortcut) Shortcut(desk, exe); else if (File.Exists(desk)) File.Delete(desk);

        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\mzry"))
        {
            k.SetValue("DisplayName", "mzry");
            k.SetValue("DisplayVersion", "1.0.0");
            k.SetValue("Publisher", "mzry");
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", "\"" + Path.Combine(dir, "mzry-uninstall.exe") + "\"");
            k.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, "mzry-uninstall.exe") + "\" /quiet");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(DirSize(dir) / 1024), RegistryValueKind.DWord);
        }

        RegisterBrowser(exe);
        Log("registered as a browser (Default apps)");

        Report(1, "Pronto.", "Done.");
        Log("install done");
        if (launch) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
    }

    /// <summary>
    /// Per-user browser registration, so Windows lists mzry under Settings > Default apps > Web browser.
    /// Windows 10 does not let an app make itself the default (the choice is hash-protected): the user picks it there.
    /// </summary>
    static void RegisterBrowser(string exe)
    {
        const string progId = "mzryHTML";
        string open = "\"" + exe + "\" \"%1\"";
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId))
        {
            k.SetValue("", "mzry HTML Document");
            k.SetValue("FriendlyTypeName", "mzry HTML Document");
            using (var app = k.CreateSubKey("Application"))
            {
                app.SetValue("ApplicationName", "mzry");
                app.SetValue("ApplicationIcon", exe + ",0");
                app.SetValue("ApplicationCompany", "mzry");
            }
            using (var ic = k.CreateSubKey("DefaultIcon")) ic.SetValue("", exe + ",0");
            using (var cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", open);
        }
        const string client = @"Software\Clients\StartMenuInternet\mzry";
        using (var k = Registry.CurrentUser.CreateSubKey(client))
        {
            k.SetValue("", "mzry");
            using (var ic = k.CreateSubKey("DefaultIcon")) ic.SetValue("", exe + ",0");
            using (var cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", "\"" + exe + "\"");
            using (var cap = k.CreateSubKey("Capabilities"))
            {
                cap.SetValue("ApplicationName", "mzry");
                cap.SetValue("ApplicationIcon", exe + ",0");
                cap.SetValue("ApplicationDescription", "mzry - navegador minimalista / minimalist browser");
                using (var sm = cap.CreateSubKey("StartMenu")) sm.SetValue("StartMenuInternet", "mzry");
                using (var url = cap.CreateSubKey("URLAssociations"))
                    foreach (var scheme in new[] { "http", "https" }) url.SetValue(scheme, progId);
                using (var fa = cap.CreateSubKey("FileAssociations"))
                    foreach (var ext in new[] { ".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".webp", ".pdf" }) fa.SetValue(ext, progId);
            }
        }
        using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            reg.SetValue("mzry", client + @"\Capabilities");
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED: Settings picks it up immediately
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    public static readonly string LogPath = Path.Combine(Path.GetTempPath(), "mzry-setup.log");
    public static void Log(string line)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } catch { }
    }

    /// <summary>Closes mzry (and a running uninstaller) from the install folder and waits until they are gone.</summary>
    private static void StopRunningCopies()
    {
        foreach (var name in new[] { "mzry", "mzry-uninstall" })
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (name == "mzry") p.CloseMainWindow();
                    if (!p.WaitForExit(name == "mzry" ? 5000 : 0)) { p.Kill(); p.WaitForExit(5000); }
                    Log($"stopped {name} pid={p.Id}");
                }
                catch (Exception ex) { Log($"stop {name}: {ex.Message}"); }
            }
        // WebView2 child processes of a killed mzry release their file handles shortly after.
        System.Threading.Thread.Sleep(500);
    }

    /// <summary>Checks each extracted file against manifest.txt (path, size, SHA-256) produced at build time.</summary>
    private static void Verify(string folder)
    {
        using var ms = typeof(Program).Assembly.GetManifestResourceStream("manifest.txt")!;
        using var r = new StreamReader(ms);
        int n = 0;
        string? line;
        using var sha = System.Security.Cryptography.SHA256.Create();
        while ((line = r.ReadLine()) != null)
        {
            var parts = line.Split('\t');
            if (parts.Length != 3) continue;
            var f = Path.Combine(folder, parts[0]);
            if (!File.Exists(f)) throw new IOException((Program.Pt ? "Arquivo ausente: " : "Missing file: ") + parts[0]);
            if (new FileInfo(f).Length != long.Parse(parts[1])) throw new IOException((Program.Pt ? "Arquivo corrompido: " : "Corrupted file: ") + parts[0]);
            using (var fs = File.OpenRead(f))
                if (!BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").Equals(parts[2], StringComparison.OrdinalIgnoreCase))
                    throw new IOException((Program.Pt ? "Arquivo corrompido: " : "Corrupted file: ") + parts[0]);
            n++;
        }
        if (n == 0) throw new IOException("empty manifest");
        Log($"verified {n} files");
    }

    private static void DeleteDir(string d) { if (Directory.Exists(d)) Retry(() => Directory.Delete(d, true)); }

    private static void Retry(Action a)
    {
        for (int i = 0; ; i++)
        {
            try { a(); return; }
            catch (Exception ex) when (i < 20 && (ex is IOException || ex is UnauthorizedAccessException)) { System.Threading.Thread.Sleep(250); }
        }
    }

    public static bool WebView2Installed()
    {
        string? V(RegistryKey root, string key) { using var k = root.OpenSubKey(key); return k?.GetValue("pv") as string; }
        foreach (var v in new[]
        {
            V(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"),
            V(Registry.LocalMachine, Program.WebView2ClientKey),
            V(Registry.CurrentUser, Program.WebView2ClientKey),
        })
            if (!string.IsNullOrEmpty(v) && v != "0.0.0.0") return true;
        return false;
    }

    /// <summary>Downloads Microsoft's official Evergreen bootstrapper and runs it (per-user if not elevated).</summary>
    private static async Task InstallWebView2()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "MicrosoftEdgeWebview2Setup.exe");
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
        using (var resp = await http.GetAsync(Program.WebView2Bootstrapper))
        {
            resp.EnsureSuccessStatusCode();
            using var f = File.Create(tmp);
            await resp.Content.CopyToAsync(f);
        }
        var p = Process.Start(new ProcessStartInfo(tmp, "/silent /install") { UseShellExecute = false, CreateNoWindow = true })!;
        await Task.Run(() => p.WaitForExit());
        try { File.Delete(tmp); } catch { }
        if (!WebView2Installed())
            throw new InvalidOperationException(Program.Pt ? "Não foi possível instalar o WebView2 Runtime." : "Could not install the WebView2 Runtime.");
    }

    private static void Shortcut(string lnk, string target)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(t)!;
        try
        {
            dynamic s = shell.CreateShortcut(lnk);
            s.TargetPath = target;
            s.WorkingDirectory = Path.GetDirectoryName(target);
            s.IconLocation = target + ",0";
            s.Description = "mzry";
            s.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    private static long DirSize(string d) => new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
}

/// <summary>Compact dark installer window in mzry's visual language.</summary>
public sealed class SetupWindow : Window
{
    private readonly Button _install;
    private readonly CheckBox _desktop, _launch;
    private readonly Border _bar, _track;
    private readonly TextBlock _status;

    private static SolidColorBrush C(byte a, byte r, byte g, byte b) => new(Color.FromArgb(a, r, g, b));
    private static string T(string pt, string en) => Program.Pt ? pt : en;

    public SetupWindow()
    {
        Title = T("Instalar mzry", "Install mzry");
        Width = 440; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Icon = new BitmapImage(new Uri("pack://application:,,,/mzry-256.png"));

        var card = new Border
        {
            Background = C(0xFF, 0x0F, 0x10, 0x13), BorderBrush = C(0x24, 255, 255, 255), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(28, 26, 28, 24), Margin = new Thickness(12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.5 },
        };
        card.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var root = new StackPanel();

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/mzry-256.png")), Width = 44, Height = 44 });
        var titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "mzry", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titles.Children.Add(new TextBlock { Text = T("Navegador minimalista · 1.0.0", "Minimalist browser · 1.0.0"), FontSize = 12, Foreground = C(0xFF, 0x9A, 0x9C, 0xA3) });
        head.Children.Add(titles);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = T("Instalado só para você em ", "Installed just for you in ") + Program.InstallDir +
                   T(". Sem serviços em segundo plano nem atualizador.", ". No background services and no updater."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = C(0xFF, 0x62, 0x64, 0x6B), Margin = new Thickness(0, 18, 0, 14),
        });

        _desktop = Check(T("Criar atalho na área de trabalho", "Create desktop shortcut"));
        _launch = Check(T("Abrir o mzry ao concluir", "Open mzry when done"));
        root.Children.Add(_desktop);
        root.Children.Add(_launch);

        _track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = C(0x17, 255, 255, 255), Margin = new Thickness(0, 18, 0, 0), Visibility = Visibility.Collapsed };
        _bar = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = C(0xFF, 0x5E, 0x6A, 0xD2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _track.Child = _bar;
        root.Children.Add(_track);
        _status = new TextBlock { FontSize = 12, Foreground = C(0xFF, 0x9A, 0x9C, 0xA3), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        root.Children.Add(_status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = Btn(T("Cancelar", "Cancel"), false);
        cancel.Click += (_, _) => Close();
        _install = Btn(T("Instalar", "Install"), true);
        _install.Click += async (_, _) => await DoInstall(cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_install);
        root.Children.Add(buttons);

        card.Child = root;
        Content = card;
    }

    private async Task DoInstall(Button cancel)
    {
        _install.IsEnabled = false; cancel.IsEnabled = false; _desktop.IsEnabled = false; _launch.IsEnabled = false;
        _track.Visibility = Visibility.Visible;
        var prog = new Progress<(double p, string msg)>(v =>
        {
            _status.Text = v.msg;
            _bar.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(v.p * (_track.ActualWidth > 0 ? _track.ActualWidth : 360), TimeSpan.FromMilliseconds(220)));
        });
        try
        {
            await Installer.RunAsync(_desktop.IsChecked == true, _launch.IsChecked == true, prog);
            _install.Content = T("Concluir", "Finish");
            _install.IsEnabled = true;
            _install.Click += (_, _) => Close();
        }
        catch (Exception ex)
        {
            _status.Foreground = C(0xFF, 0xE0, 0x6C, 0x75);
            Installer.Log("FAILED: " + ex);
            _status.Text = ex.Message + Environment.NewLine + (Program.Pt ? "Detalhes: " : "Details: ") + Installer.LogPath;
            cancel.IsEnabled = true; cancel.Content = T("Fechar", "Close");
        }
    }

    private static CheckBox Check(string text) => new()
    {
        Content = new TextBlock { Text = text, FontSize = 13, Foreground = C(0xFF, 0xED, 0xEE, 0xF0) },
        IsChecked = true, Margin = new Thickness(0, 4, 0, 4), Foreground = Brushes.White,
    };

    private static Button Btn(string text, bool primary)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, FontSize = 13 };
        var bg = primary ? C(0xFF, 0x5E, 0x6A, 0xD2) : C(0x12, 255, 255, 255);
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, bg);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        bd.SetValue(Border.PaddingProperty, new Thickness(18, 7, 18, 7));
        bd.SetValue(Border.BorderBrushProperty, C(0x24, 255, 255, 255));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(primary ? 0 : 1));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, Brushes.White);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        var trig = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        trig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
        tpl.Triggers.Add(trig);
        b.Template = tpl;
        return b;
    }
}

