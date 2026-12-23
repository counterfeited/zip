using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Uninstall
{
    const string UpgradeCode = "{6B1F5C7E-3A42-4D8E-9B0A-2F7D5E1C9A31}";
    const string Title = "Uninstall zip";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern int MsiEnumRelatedProducts(string upgradeCode, int reserved, int index, StringBuilder productCode);

    [STAThread]
    static int Main(string[] args)
    {
        bool quiet = Array.IndexOf(args, "--quiet") >= 0 || Array.IndexOf(args, "/quiet") >= 0;
        bool relaunched = Array.IndexOf(args, "--run") >= 0;
        string self = Process.GetCurrentProcess().MainModule.FileName;

        if (!relaunched)
        {
            if (!quiet && MessageBox.Show("Remove zip and delete its settings and temporary files?\n\nFFmpeg will not be removed.",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            string copy = Path.Combine(Path.GetTempPath(), "zipUninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(self, copy, true);
            Process.Start(new ProcessStartInfo(copy, "--run" + (quiet ? " --quiet" : "")) { UseShellExecute = false });
            return 0;
        }

        foreach (Process p in Process.GetProcessesByName("zip"))
        {
            try { p.CloseMainWindow(); if (!p.WaitForExit(3000)) p.Kill(); p.WaitForExit(3000); } catch { }
        }

        StringBuilder code = new StringBuilder(39);
        bool hadMsi = MsiEnumRelatedProducts(UpgradeCode, 0, 0, code) == 0;
        int exit = 0;
        if (hadMsi)
        {
            ProcessStartInfo psi = new ProcessStartInfo("msiexec.exe", "/x " + code + (quiet ? " /qn" : " /passive") + " /norestart");
            psi.UseShellExecute = false;
            using (Process m = Process.Start(psi)) { m.WaitForExit(); exit = m.ExitCode; }
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string installDir = Path.Combine(local, "Programs", "zip");
        string[] dirs = new string[] { Path.Combine(local, "zip"), Path.Combine(Path.GetTempPath(), "zip"), installDir };
        foreach (string d in dirs) TryDeleteDir(d);
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\zip", false); } catch { }
        string start = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        foreach (string n in new string[] { "zip.lnk", "Uninstall zip.lnk" })
            try { File.Delete(Path.Combine(start, n)); } catch { }

        if (!quiet)
        {
            if (exit == 0 || exit == 1605) MessageBox.Show("zip has been removed.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else MessageBox.Show("The uninstall finished with code " + exit + ". Some files may remain.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        return exit == 0 || exit == 1605 ? 0 : exit;
    }

    static void TryDeleteDir(string dir)
    {
        for (int i = 0; i < 5 && Directory.Exists(dir); i++)
        {
            try { Directory.Delete(dir, true); } catch { Thread.Sleep(500); }
        }
    }
}
