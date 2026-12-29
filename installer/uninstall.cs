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
    const string Title = "uninstall zip";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern int MsiEnumRelatedProducts(string upgradeCode, int reserved, int index, StringBuilder productCode);

    [STAThread]
    static int Main(string[] args)
    {
        bool quiet = Array.IndexOf(args, "--quiet") >= 0 || Array.IndexOf(args, "/quiet") >= 0;
        bool relaunched = Array.IndexOf(args, "--run") >= 0;
        string self = Process.GetCurrentProcess().MainModule.FileName;
        int at = Array.IndexOf(args, "--from");
        string folder = at >= 0 && at + 1 < args.Length ? args[at + 1] : Path.GetDirectoryName(self);

        // The installer runs this before it removes the app, however that was started.
        if (Array.IndexOf(args, "--clean") >= 0) { Close(folder); Clean(); return 0; }

        if (!relaunched)
        {
            if (!quiet && MessageBox.Show("remove zip and delete its settings and temporary files?\n\nffmpeg will not be removed.",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            string copy = Path.Combine(Path.GetTempPath(), "zipUninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(self, copy, true);
            Process.Start(new ProcessStartInfo(copy, "--run --from \"" + folder.TrimEnd('\\') + "\"" + (quiet ? " --quiet" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return 0;
        }

        Close(folder);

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
        // Already gone and needs a restart count as done.
        bool done = exit == 0 || exit == 1605 || exit == 3010;
        if (done)
        {
            Clean();
            TryDeleteDir(installDir);
            // Another folder could hold other things too, so it only goes if nothing is left in it.
            try { if (Directory.Exists(folder)) Directory.Delete(folder); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\zip", false); } catch { }
            string start = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            foreach (string n in new string[] { "zip.lnk", "uninstall zip.lnk" })
                try { File.Delete(Path.Combine(start, n)); } catch { }
        }

        if (!quiet)
        {
            if (done) MessageBox.Show("zip has been removed.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else MessageBox.Show("the uninstall finished with code " + exit + ". some files may remain.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        return done ? 0 : exit;
    }

    // Other programs are called zip too, so only the one in our folder.
    static void Close(string folder)
    {
        foreach (Process p in Process.GetProcessesByName("zip"))
        {
            try
            {
                if (!string.Equals(Path.GetDirectoryName(p.MainModule.FileName), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(3000)) p.Kill();
                p.WaitForExit(3000);
            }
            catch { }
        }
    }

    static void Clean()
    {
        TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "zip"));
        TryDeleteDir(Path.Combine(Path.GetTempPath(), "zip"));
        // Windows keeps its own note of what opens our project files.
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.zipproj", false); } catch { }
    }

    static void TryDeleteDir(string dir)
    {
        for (int i = 0; i < 5 && Directory.Exists(dir); i++)
        {
            try { Directory.Delete(dir, true); } catch { Thread.Sleep(500); }
        }
    }
}
