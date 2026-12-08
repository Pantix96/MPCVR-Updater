// MPCVR-Updater: hält MPCVR-Plus (Branch dlss5) in <MPC-HC>\MPCVR aktuell und startet danach MPC-HC.
// Modi: ohne Schalter = MPC-HC starten (vorher Update-Aufgabe), --update (läuft als geplante Aufgabe mit Admin-Rechten),
// --install [MPC-HC-Ordner], --uninstall, --selftest. --install-system und --uninstall-system sind die erhöhten Hälften.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

[assembly: AssemblyTitle("MPCVR-Updater")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

static class Program
{
    const string Title = "MPCVR-Updater";
    const string TaskName = "MPCVR-Plus Update";
    const string Api = "https://api.github.com/repos/HumbleUser33/MPCVR-Plus/releases/latest";
    const string Branch = "dlss5";
    // Nur diese Dateien werden ersetzt: nvngx_dlss.dll, nvngx_dlssnr.dll und nvidia-vfx\ sind nicht im Release und bleiben liegen.
    static readonly string[] Files = { "MpcVideoRenderer64.ax", @"dlss\nvngx.dll" };
    // Skripte der Vorgängerversion, die die Installation ersetzt
    static readonly string[] OldScripts = { "Update-MPCVR.ps1", "Run-Update.vbs", "Start-MPC-HC.vbs", "Uninstall.ps1" };
    const string OpenWithKey = @"Software\Classes\Applications\mpc-hc64.exe\shell\open";

    static readonly string Self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
    static readonly string Dir = Path.GetDirectoryName(Self);
    static string MpcDir { get { return Path.GetDirectoryName(Dir) ?? Dir; } }

    static string MpcExe(string mpcDir) { return Path.Combine(mpcDir, "mpc-hc64.exe"); }
    static string InstalledExe(string mpcDir) { return Path.Combine(mpcDir, "MPCVR-Updater", "MPCVR-Updater.exe"); }

    // Installiert heißt: die Exe liegt in <MPC-HC>\MPCVR-Updater, und daneben liegt mpc-hc64.exe.
    static bool IsInstalled
    {
        get { return string.Equals(Path.GetFileName(Dir), "MPCVR-Updater", StringComparison.OrdinalIgnoreCase) && File.Exists(MpcExe(MpcDir)); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "";
        try
        {
            switch (mode)
            {
                case "--update": return Update();
                case "--install": return Install(args.Length > 1 ? args[1] : null);
                case "--uninstall": return Uninstall();
                case "--install-system": return InstallSystem(args[1], args[2]);
                case "--uninstall-system": return UninstallSystem();
                case "--selftest": return SelfTest();
            }
            if (!IsInstalled)
            {
                // Doppelklick auf die heruntergeladene Exe: einrichten
                if (args.Length == 0) return Install(null);
                throw new Exception("Der Updater ist nicht eingerichtet: " + Self + "\nEinrichten mit: MPCVR-Updater.exe --install");
            }
            Launch(args);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // ---------- MPC-HC starten ----------

    static void Launch(string[] args)
    {
        try { RunUpdateTask(); }
        catch { }  // Der Player startet immer, auch wenn das Update nicht laufen kann.
        var psi = new ProcessStartInfo(MpcExe(MpcDir), string.Join(" ", args.Select(a => Quote(a))));
        psi.UseShellExecute = false;
        psi.WorkingDirectory = MpcDir;
        Process.Start(psi);
    }

    // Startet die Update-Aufgabe und wartet höchstens 30 s: bis zu 2 s, bis sie läuft, dann bis sie fertig ist.
    static void RunUpdateTask()
    {
        dynamic task = Scheduler().GetFolder("\\").GetTask(TaskName);
        task.Run(null);
        bool seen = false;
        for (int i = 0; i < 150; i++)
        {
            Thread.Sleep(200);
            int state = task.State;  // 2 = in der Warteschlange, 4 = läuft
            if (state == 2 || state == 4) seen = true;
            else if (seen || i >= 10) break;
        }
    }

    // Ein Argument so in Anführungszeichen setzen, dass CommandLineToArgvW es unverändert zurückgibt.
    static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in a)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') sb.Append('\\', slashes * 2 + 1);
            else sb.Append('\\', slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2);
        return sb.Append('"').ToString();
    }

    // ---------- Update (geplante Aufgabe, mit Admin-Rechten) ----------

    static int Update()
    {
        string target = Path.Combine(MpcDir, "MPCVR");
        string stateFile = Path.Combine(Dir, "version.txt");
        string work = Path.Combine(Dir, "work");
        string backup = Path.Combine(Dir, "backup");

        if (IsInstalled) RepairLinks();

        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var json = new JavaScriptSerializer();
            json.MaxJsonLength = int.MaxValue;
            var release = json.Deserialize<Dictionary<string, object>>(Get(Api));
            string tag = (string)release["tag_name"];
            string branch = release["target_commitish"] as string;
            if (branch != Branch) { Log(tag + " ignoriert: Branch " + branch); return 0; }

            string installed = File.Exists(stateFile) ? (File.ReadAllLines(stateFile).FirstOrDefault() ?? "").Trim() : "";
            // Fehlt eine Datei (z. B. vom Virenscanner entfernt), trotz gleicher Version neu installieren.
            string[] missing = Files.Where(f => !File.Exists(Path.Combine(target, f))).ToArray();
            if (installed == tag && missing.Length == 0) return 0;
            if (missing.Length > 0) Log(tag + " fehlende Dateien: " + string.Join(", ", missing));

            // Eine laufende Instanz sperrt den Renderer: beim nächsten Start erneut versuchen.
            if (Process.GetProcessesByName("mpc-hc64").Length > 0) { Log(tag + " verfuegbar, MPC-HC laeuft: verschoben"); return 0; }

            var asset = ((IEnumerable)release["assets"]).Cast<Dictionary<string, object>>()
                .FirstOrDefault(a => (a["name"] as string) == tag + ".zip");
            string digest = asset != null && asset.ContainsKey("digest") ? asset["digest"] as string : null;
            if (digest == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                throw new Exception(tag + " hat kein Zip mit SHA-256-Pruefsumme");

            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            string zip = Path.Combine(work, "release.zip");
            Download((string)asset["browser_download_url"], zip);

            string expected = digest.Substring("sha256:".Length);
            string actual = Sha256(zip);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new Exception(tag + " Pruefsumme falsch: " + actual + " statt " + expected);

            // Nur die benötigten Einträge auspacken, unter festen Namen
            string unpacked = Path.Combine(work, "x");
            using (var archive = ZipFile.OpenRead(zip))
                foreach (string f in Files)
                {
                    string name = f.Replace('\\', '/');
                    var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) throw new Exception(tag + " enthaelt " + f + " nicht");
                    string dest = Path.Combine(unpacked, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest);
                }

            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            foreach (string f in Files)
            {
                string old = Path.Combine(target, f);
                if (!File.Exists(old)) continue;
                string dest = Path.Combine(backup, f);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(old, dest);
            }

            try
            {
                foreach (string f in Files)
                {
                    string dest = Path.Combine(target, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(Path.Combine(unpacked, f), dest, true);
                }
            }
            catch
            {
                foreach (string f in Files)
                {
                    string saved = Path.Combine(backup, f);
                    try { if (File.Exists(saved)) File.Copy(saved, Path.Combine(target, f), true); }
                    catch { }  // der ursprüngliche Fehler zählt
                }
                throw;
            }

            File.WriteAllText(stateFile, tag + "\r\n");
            Directory.Delete(work, true);
            Log(tag + " installiert (vorher: " + installed + ")");
            return 0;
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
            return 1;
        }
    }

    // Ein Update von MPC-HC stellt Verknüpfungen wieder direkt auf mpc-hc64.exe: zurück auf den Updater.
    // Die Aufgabe läuft als der eingerichtete Benutzer, daher treffen Desktop und HKCU dessen Profil.
    static void RepairLinks()
    {
        try
        {
            string mpc = MpcExe(MpcDir);
            int n = Relink(UserLinks().Concat(CommonLinks()), mpc, Self, mpc);
            if (OpenWithPointsTo(mpc)) { SetOpenWith(Self, false); n++; }
            if (n > 0) Log("Verknuepfungen wieder auf den Updater gestellt: " + n);
        }
        catch (Exception ex) { Log("FEHLER Verknuepfungen: " + ex.Message); }
    }

    static HttpWebResponse Request(string url, int timeoutMs)
    {
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "MPCVR-Updater";
        r.Timeout = timeoutMs;
        r.ReadWriteTimeout = timeoutMs;
        return (HttpWebResponse)r.GetResponse();
    }

    static string Get(string url)
    {
        using (var resp = Request(url, 8000))
        using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            return reader.ReadToEnd();
    }

    static void Download(string url, string file)
    {
        using (var resp = Request(url, 120000))
        using (var src = resp.GetResponseStream())
        using (var dst = File.Create(file))
            src.CopyTo(dst);
    }

    static string Sha256(string file)
    {
        using (var sha = SHA256.Create())
        using (var f = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
    }

    // Wie Add-Content in der Vorgängerversion: ANSI, damit das bestehende Log einheitlich bleibt.
    static void Log(string msg)
    {
        try { File.AppendAllText(Path.Combine(Dir, "update.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n", Encoding.Default); }
        catch { }
    }

    // ---------- Einrichten und Entfernen ----------

    static int Install(string mpcDir)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        mpcDir = Path.GetFullPath(mpcDir ?? (IsInstalled ? MpcDir : Path.Combine(programFiles, "MPC-HC"))).TrimEnd('\\');
        if (!File.Exists(MpcExe(mpcDir)))
            throw new Exception("mpc-hc64.exe nicht gefunden in " + mpcDir + ".\nOrdner angeben: MPCVR-Updater.exe --install \"<MPC-HC-Ordner>\"");
        string ask = "MPCVR-Updater für " + mpcDir + " einrichten?\n\n" +
            "MPC-HC startet dann über den Updater: Er prüft vorher auf ein neues MPCVR-Plus-Release (Branch " + Branch + ") und installiert es.\n" +
            "Dafür fragt Windows einmal nach Administratorrechten.";
        if (MessageBox.Show(ask, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;

        // Erst der erhöhte Teil (Programmordner, Aufgabe, Verknüpfungen für alle), dann der des angemeldeten Benutzers.
        if (RunElevated("--install-system " + Quote(mpcDir) + " " + Quote(WindowsIdentity.GetCurrent().Name)) != 0) return 1;
        string exe = InstalledExe(mpcDir), mpc = MpcExe(mpcDir);
        Relink(UserLinks(), mpc, exe, mpc);
        SetOpenWith(exe, true);
        MessageBox.Show("Eingerichtet. Starte MPC-HC wie gewohnt.\n\nUpdater: " + exe + "\nLog: " + Path.Combine(Path.GetDirectoryName(exe), "update.log"),
            Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static int InstallSystem(string mpcDir, string user)
    {
        // Die Aufgabe startet die Exe mit Admin-Rechten: sie darf nur in einem Ordner liegen, den nur Admins ändern dürfen.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!mpcDir.StartsWith(programFiles + "\\", StringComparison.OrdinalIgnoreCase))
            throw new Exception("MPC-HC muss unter " + programFiles + " liegen, nicht in " + mpcDir + ".");
        if (!File.Exists(MpcExe(mpcDir))) throw new Exception("mpc-hc64.exe nicht gefunden in " + mpcDir);

        string exe = InstalledExe(mpcDir), dir = Path.GetDirectoryName(exe);
        Directory.CreateDirectory(dir);
        if (!string.Equals(Self, exe, StringComparison.OrdinalIgnoreCase)) File.Copy(Self, exe, true);
        foreach (string s in OldScripts)
        {
            string f = Path.Combine(dir, s);
            if (File.Exists(f)) File.Delete(f);
        }
        Scheduler().GetFolder("\\").RegisterTask(TaskName, TaskXml(exe, user, DateTime.Today), 6, null, null, 3, null);  // 6 = anlegen oder ersetzen, 3 = interaktiv
        Relink(CommonLinks(), MpcExe(mpcDir), exe, MpcExe(mpcDir));
        return 0;
    }

    static int Uninstall()
    {
        if (!IsInstalled) throw new Exception("Entfernen geht nur mit der eingerichteten Exe: " + InstalledExe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MPC-HC")));
        string ask = "MPCVR-Updater entfernen?\n\nMPC-HC startet danach wieder direkt. Der installierte Renderer bleibt, wird aber nicht mehr aktualisiert.";
        if (MessageBox.Show(ask, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;
        string mpc = MpcExe(MpcDir);
        if (RunElevated("--uninstall-system") != 0) return 1;
        Relink(UserLinks(), Self, mpc, mpc);
        if (OpenWithPointsTo(Self))
        {
            SetOpenWith(mpc, false);
            using (var k = Registry.CurrentUser.OpenSubKey(OpenWithKey, true))
                if (k != null) k.DeleteValue("FriendlyAppName", false);
        }
        MessageBox.Show("Entfernt. MPC-HC startet wieder direkt.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static int UninstallSystem()
    {
        if (!IsInstalled) throw new Exception("Nicht eingerichtet: " + Self);
        try { Scheduler().GetFolder("\\").DeleteTask(TaskName, 0); }
        catch (COMException) { }  // Aufgabe gibt es schon nicht mehr
        Relink(CommonLinks(), Self, MpcExe(MpcDir), MpcExe(MpcDir));
        // Der eigene Ordner lässt sich erst löschen, wenn beide Prozesse beendet sind: cmd versucht es bis zu 5 Minuten lang.
        string loop = "for /l %i in (1,1,300) do @(rmdir /s /q \"" + Dir + "\" 2>nul & if exist \"" + Dir + "\" ping -n 2 127.0.0.1 >nul)";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"" + loop + "\"");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WorkingDirectory = Path.GetTempPath();
        Process.Start(psi);
        return 0;
    }

    static int RunElevated(string args)
    {
        var psi = new ProcessStartInfo(Self, args);
        psi.Verb = "runas";
        psi.UseShellExecute = true;
        Process p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            if (ex.NativeErrorCode == 1223) return 1;  // Abfrage abgelehnt
            throw;
        }
        p.WaitForExit();
        return p.ExitCode;
    }

    static dynamic Scheduler()
    {
        dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        s.Connect();
        return s;
    }

    // Läuft beim Start von MPC-HC (über den Updater), bei der Anmeldung und täglich.
    static string TaskXml(string exe, string user, DateTime day)
    {
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>Aktualisiert MPCVR-Plus (Branch " + Branch + "). Eingerichtet von MPCVR-Updater.</Description></RegistrationInfo>\r\n" +
            "  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
            "  <Settings>\r\n" +
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
            "    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>\r\n" +
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
            "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
            "  </Settings>\r\n" +
            "  <Triggers>\r\n" +
            "    <LogonTrigger><Delay>PT2M</Delay><UserId>" + SecurityElement.Escape(user) + "</UserId></LogonTrigger>\r\n" +
            "    <CalendarTrigger><StartBoundary>" + day.ToString("yyyy-MM-dd") + "T12:00:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>\r\n" +
            "  </Triggers>\r\n" +
            "  <Actions Context=\"Author\"><Exec><Command>\"" + SecurityElement.Escape(exe) + "\"</Command><Arguments>--update</Arguments></Exec></Actions>\r\n" +
            "</Task>";
    }

    // ---------- Verknüpfungen und "Öffnen mit" ----------

    static IEnumerable<string> UserLinks() { return Links(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs); }
    static IEnumerable<string> CommonLinks() { return Links(Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonPrograms); }

    static List<string> Links(Environment.SpecialFolder desktop, Environment.SpecialFolder programs)
    {
        var list = new List<string>();
        string d = Environment.GetFolderPath(desktop), p = Environment.GetFolderPath(programs);
        if (Directory.Exists(d)) list.AddRange(Directory.GetFiles(d, "*.lnk"));
        if (Directory.Exists(p)) list.AddRange(Directory.GetFiles(p, "*.lnk", SearchOption.AllDirectories));
        return list;
    }

    // Stellt .lnk-Dateien, die auf from zeigen, auf to um; Argumente und Arbeitsordner bleiben. Gibt die Anzahl zurück.
    static int Relink(IEnumerable<string> links, string from, string to, string icon)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        int n = 0;
        foreach (string f in links)
        {
            dynamic lnk = shell.CreateShortcut(f);
            if (!SamePath((string)lnk.TargetPath, from)) continue;
            lnk.TargetPath = to;
            if (((string)lnk.IconLocation).StartsWith(",")) lnk.IconLocation = icon + ",0";  // kein eigenes Symbol: das von MPC-HC behalten
            lnk.Save();
            n++;
        }
        return n;
    }

    static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    // "Öffnen mit" und Dateitypen, die auf Applications\mpc-hc64.exe zeigen
    static void SetOpenWith(string exe, bool create)
    {
        using (var k = create ? Registry.CurrentUser.CreateSubKey(OpenWithKey + @"\command") : Registry.CurrentUser.OpenSubKey(OpenWithKey + @"\command", true))
            if (k != null) k.SetValue("", "\"" + exe + "\" \"%1\"");
        if (create)
            using (var k = Registry.CurrentUser.CreateSubKey(OpenWithKey))
                k.SetValue("FriendlyAppName", "MPC-HC x64");
    }

    static bool OpenWithPointsTo(string exe)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(OpenWithKey + @"\command"))
        {
            string v = k == null ? null : k.GetValue("") as string;
            return v != null && v.StartsWith("\"" + exe + "\"", StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- Selbsttest (ohne Netz, ohne Admin) ----------

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CommandLineToArgvW(string cmdLine, out int argc);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr mem);

    static string[] SplitArgs(string cmdLine)
    {
        int argc;
        IntPtr argv = CommandLineToArgvW(cmdLine, out argc);
        try { return Enumerable.Range(0, argc).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))).ToArray(); }
        finally { LocalFree(argv); }
    }

    static int SelfTest()
    {
        int failed = 0;
        Action<bool, string> check = (ok, what) => { if (!ok) { failed++; Console.Error.WriteLine("FEHLER: " + what); } };

        string[] samples = { @"C:\Filme\a b.mkv", "/play", "", @"C:\x y\", "a\"b", @"a\\""b c", @"\\server\share\f.mkv", "tab\there", @"C:\ä ö\ü.mp4", @"x\" };
        string[] parsed = SplitArgs("prog.exe " + string.Join(" ", samples.Select(a => Quote(a))));
        check(parsed.Skip(1).SequenceEqual(samples), "Quote: " + string.Join(" | ", parsed.Skip(1)));

        var doc = new XmlDocument();
        doc.LoadXml(TaskXml(@"C:\Program Files\MPC-HC\MPCVR-Updater\MPCVR-Updater.exe", "PC\\Nutzer & <Test>", new DateTime(2026, 12, 8)));
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
        check(doc.SelectSingleNode("//t:Principal/t:UserId", ns).InnerText == "PC\\Nutzer & <Test>", "TaskXml: Benutzer");
        check(doc.SelectSingleNode("//t:Exec/t:Command", ns).InnerText == "\"C:\\Program Files\\MPC-HC\\MPCVR-Updater\\MPCVR-Updater.exe\"", "TaskXml: Befehl");
        check(doc.SelectSingleNode("//t:CalendarTrigger/t:StartBoundary", ns).InnerText == "2026-12-08T12:00:00", "TaskXml: Startzeit");

        string tmp = Path.Combine(Path.GetTempPath(), "mpcvr-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            string mpc = Path.Combine(tmp, "mpc-hc64.exe"), upd = Path.Combine(tmp, "MPCVR-Updater.exe"), other = Path.Combine(tmp, "other.exe");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            Func<string, string, string, string> make = (name, target, args) =>
            {
                string f = Path.Combine(tmp, name);
                dynamic l = shell.CreateShortcut(f);
                l.TargetPath = target; l.Arguments = args; l.Save();
                return f;
            };
            string a = make("a.lnk", mpc, "/fullscreen"), b = make("b.lnk", other, "");
            check(Relink(new[] { a, b }, mpc, upd, mpc) == 1, "Relink: Anzahl");
            dynamic la = shell.CreateShortcut(a), lb = shell.CreateShortcut(b);
            check(SamePath((string)la.TargetPath, upd) && (string)la.Arguments == "/fullscreen", "Relink: Ziel und Argumente");
            check(((string)la.IconLocation).StartsWith(mpc, StringComparison.OrdinalIgnoreCase), "Relink: Symbol " + (string)la.IconLocation);
            check(SamePath((string)lb.TargetPath, other), "Relink: fremde Verknüpfung unverändert");
            check(Relink(new[] { a, b }, upd, mpc, mpc) == 1 && SamePath((string)shell.CreateShortcut(a).TargetPath, mpc), "Relink: zurück");
        }
        finally { Directory.Delete(tmp, true); }

        return failed;
    }
}
