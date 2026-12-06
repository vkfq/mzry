using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace MzryUninstall;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool pt = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        bool quiet = Array.Exists(args, a => a == "/quiet");
        string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

        if (!quiet && MessageBox.Show(pt ? "Remover o mzry deste computador?" : "Remove mzry from this computer?", "mzry",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;

        foreach (var p in Process.GetProcessesByName("mzry"))
        {
            try { if (p.MainModule?.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true) { p.CloseMainWindow(); if (!p.WaitForExit(4000)) p.Kill(); } } catch { }
        }

        Try(() => File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "mzry.lnk")));
        Try(() => File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "mzry.lnk")));
        Try(() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\mzry", false));
        // Browser registration (Default apps).
        Try(() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\Clients\StartMenuInternet\mzry", false));
        Try(() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\mzryHTML", false));
        Try(() => { using var r = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true); r?.DeleteValue("mzry", false); });

        bool removeData = !quiet && MessageBox.Show(
            pt ? "Apagar também os dados de navegação (cookies, logins, cache e ajustes)?" : "Also delete browsing data (cookies, logins, cache and settings)?",
            "mzry", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        if (removeData)
            Try(() => Directory.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mzry"), true));

        // The running uninstaller cannot delete its own folder: hand that to a short-lived cmd after we exit.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{dir}\"")
        { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (!quiet) MessageBox.Show(pt ? "O mzry foi removido." : "mzry has been removed.", "mzry", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    private static void Try(Action a) { try { a(); } catch { } }
}
