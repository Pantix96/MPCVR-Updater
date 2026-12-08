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

    // Der Player startet immer, auch wenn Update oder Reparatur scheitern. Der Arbeitsordner bleibt der des Aufrufers,
    // damit relative Argumente einer Verknüpfung ("Ausführen in") weiter stimmen.
    static void Launch(string[] args)
    {
        dynamic task = null;
        try { task = Scheduler().GetFolder("\\").GetTask(TaskName); task.Run(null); }
        catch { task = null; }
        try { RepairUserLinks(); }  // ohne Admin-Rechte, während die Aufgabe läuft
        catch { }
        try { if (task != null) WaitForTask(task); }
        catch { }
        var psi = new ProcessStartInfo(MpcExe(MpcDir), MpcArgs(args));
        psi.UseShellExecute = false;
        Process.Start(psi);
    }

    static string MpcArgs(string[] args) { return string.Join(" ", args.Select(a => Quote(a))); }

    // Wartet höchstens 30 s auf die gestartete Aufgabe: bis zu 2 s, bis sie läuft, dann bis sie fertig ist.
    static void WaitForTask(dynamic task)
    {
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

        if (IsInstalled) RepairCommonLinks();

        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var json = new JavaScriptSerializer();
            json.MaxJsonLength = int.MaxValue;
            var release = json.Deserialize<Dictionary<string, object>>(Get(Api));
            string tag = (string)release["tag_name"];
            string branch = release["target_commitish"] as string;
            if (branch != Branch) { Log(tag + " ignoriert: Branch " + branch); return 0; }

            // version.txt: erste Zeile das Release, danach "<SHA-256> <Datei>" je installierter Datei
            string[] state = File.Exists(stateFile) ? File.ReadAllLines(stateFile) : new string[0];
            string installed = state.Length > 0 ? state[0].Trim() : "";
            // Fehlt eine Datei (z. B. vom Virenscanner entfernt), trotz gleicher Version neu installieren.
            string[] missing = Files.Where(f => !File.Exists(Path.Combine(target, f))).ToArray();
            // Ein Setup von MPC-HC legt seinen eigenen Renderer darüber: geänderte Dateien ebenfalls neu installieren.
            string[] changed = ChangedFiles(state, target).Except(missing).ToArray();
            if (installed == tag && missing.Length == 0 && changed.Length == 0) return 0;
            if (missing.Length > 0) Log(tag + " fehlende Dateien: " + string.Join(", ", missing));
            if (changed.Length > 0) Log(tag + " veraenderte Dateien: " + string.Join(", ", changed));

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

            // Schreibgeschützte Dateien wie Copy-Item -Force der Vorgängerversion behandeln
            if (Directory.Exists(backup))
            {
                foreach (string f in Directory.GetFiles(backup, "*", SearchOption.AllDirectories)) Unlock(f);
                Directory.Delete(backup, true);
            }
            foreach (string f in Files)
            {
                string old = Path.Combine(target, f);
                if (!File.Exists(old)) continue;
                string dest = Path.Combine(backup, f);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(old, dest);
                Unlock(dest);
            }

            try
            {
                foreach (string f in Files)
                {
                    string dest = Path.Combine(target, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    Unlock(dest);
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

            File.WriteAllLines(stateFile, new[] { tag }.Concat(Files.Select(f => Sha256(Path.Combine(target, f)) + " " + f)));
            Log(tag + " installiert (vorher: " + installed + ")");
            // Aufräumen nach der Installation: ein Virenscanner kann die frischen Dateien kurz sperren, der nächste Lauf löscht sie
            try { Directory.Delete(work, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }
        catch (Exception ex)
        {
            Log("FEHLER: " + ex.Message);
            return 1;
        }
    }

    // Dateien, deren Prüfsumme nicht mehr der in version.txt eingetragenen entspricht. Ohne Einträge (alte version.txt): keine.
    static IEnumerable<string> ChangedFiles(string[] state, string target)
    {
        foreach (string line in state.Skip(1))
        {
            string[] p = line.Split(new[] { ' ' }, 2);
            if (p.Length != 2 || !Files.Contains(p[1])) continue;
            string f = Path.Combine(target, p[1]);
            if (File.Exists(f) && !string.Equals(Sha256(f), p[0], StringComparison.OrdinalIgnoreCase)) yield return p[1];
        }
    }

    static void Unlock(string file)
    {
        if (File.Exists(file)) File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
    }

    // Ein Update von MPC-HC stellt Verknüpfungen wieder direkt auf mpc-hc64.exe: zurück auf den Updater.
    // Mit Admin-Rechten nur die Ordner für alle Benutzer, die nur Admins ändern können. Desktop, Startmenü und
    // "Öffnen mit" des Benutzers repariert der Start ohne Admin-Rechte (RepairUserLinks).
    static void RepairCommonLinks()
    {
        try
        {
            string mpc = MpcExe(MpcDir);
            int n = Relink(CommonLinks(), mpc, Self, mpc);
            if (n > 0) Log("Verknuepfungen wieder auf den Updater gestellt: " + n);
        }
        catch (Exception ex) { Log("FEHLER Verknuepfungen: " + ex.Message); }
    }

    static void RepairUserLinks()
    {
        string mpc = MpcExe(MpcDir);
        if (OpenWithPointsTo(mpc)) SetOpenWith(Self, false);
        Relink(UserLinks(), mpc, Self, mpc);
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
        if (!IsInstalled) return;  // kein update.log neben einer heruntergeladenen Exe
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
        // Die Aufgabe läuft als dieser Benutzer mit dessen höchsten Rechten. Ein Standardkonto bekommt keine Admin-Rechte,
        // dann könnte kein Update je in den Programmordner schreiben.
        if (!IsAdminAccount())
            throw new Exception("Dieses Windows-Konto ist kein Administrator. Der Updater braucht ein Administrator-Konto, " +
                "weil er den Renderer in " + mpcDir + " ersetzt.");
        string ask = "MPCVR-Updater für " + mpcDir + " einrichten?\n\n" +
            "MPC-HC startet dann über den Updater: Er prüft vorher auf ein neues MPCVR-Plus-Release (Branch " + Branch + ") und installiert es.\n" +
            "Dafür fragt Windows einmal nach Administratorrechten.";
        if (MessageBox.Show(ask, Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;

        // Erst der erhöhte Teil (Programmordner, Aufgabe, Verknüpfungen für alle), dann der des angemeldeten Benutzers.
        if (RunElevated("--install-system " + Quote(mpcDir) + " " + Quote(WindowsIdentity.GetCurrent().Name)) != 0) return 1;
        string exe = InstalledExe(mpcDir), mpc = MpcExe(mpcDir);
        SetOpenWith(exe, true);
        Relink(UserLinks(), mpc, exe, mpc);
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
        RegisterTask(TaskName, TaskXml(exe, user, DateTime.Today));
        Relink(CommonLinks(), MpcExe(mpcDir), exe, MpcExe(mpcDir));
        // Erst wenn die neue Aufgabe steht: die alten Skripte, auf die die alte Aufgabe zeigte, entfernen
        foreach (string s in OldScripts)
        {
            string f = Path.Combine(dir, s);
            if (File.Exists(f)) File.Delete(f);
        }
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

    static void RegisterTask(string name, string xml)
    {
        Scheduler().GetFolder("\\").RegisterTask(name, xml, 6, null, null, 3, null);  // 6 = anlegen oder ersetzen, 3 = interaktiv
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
            try  // eine Verknüpfung, die sich nicht speichern lässt, hält die anderen nicht auf
            {
                dynamic lnk = shell.CreateShortcut(f);
                if (!SamePath((string)lnk.TargetPath, from)) continue;
                lnk.TargetPath = to;
                if (((string)lnk.IconLocation).StartsWith(",")) lnk.IconLocation = icon + ",0";  // kein eigenes Symbol: das von MPC-HC behalten
                lnk.Save();
                n++;
            }
            catch (Exception ex) { Log("FEHLER Verknuepfung " + f + ": " + ex.Message); }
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

    // Administrator-Konto, auch wenn dieser Prozess wegen UAC ohne Admin-Rechte läuft (geteiltes Token)
    static bool IsAdminAccount()
    {
        var id = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)) return true;
        int type, size;
        return GetTokenInformation(id.Token, 18, out type, 4, out size) && type == 3;  // 18 = TokenElevationType, 3 = Limited
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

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
        string[] parsed = SplitArgs("prog.exe " + MpcArgs(samples));
        check(parsed.Skip(1).SequenceEqual(samples), "MpcArgs: " + string.Join(" | ", parsed.Skip(1)));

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
            string c = make("c.lnk", mpc, "");
            File.SetAttributes(a, FileAttributes.ReadOnly);
            check(Relink(new[] { a, c }, mpc, upd, mpc) == 1 && SamePath((string)shell.CreateShortcut(c).TargetPath, upd), "Relink: schreibgeschützte Verknüpfung übersprungen");
            File.SetAttributes(a, FileAttributes.Normal);

            string mpcvr = Path.Combine(tmp, "MPCVR");
            Directory.CreateDirectory(Path.Combine(mpcvr, "dlss"));
            File.WriteAllText(Path.Combine(mpcvr, Files[0]), "plus");
            File.WriteAllText(Path.Combine(mpcvr, Files[1]), "dll");
            string[] state = new[] { "MPCVR-Plus-9" }.Concat(Files.Select(f => Sha256(Path.Combine(mpcvr, f)) + " " + f)).ToArray();
            check(!ChangedFiles(state, mpcvr).Any(), "ChangedFiles: unverändert");
            check(!ChangedFiles(new[] { "MPCVR-Plus-9" }, mpcvr).Any(), "ChangedFiles: alte version.txt");
            File.WriteAllText(Path.Combine(mpcvr, Files[0]), "stock");
            check(ChangedFiles(state, mpcvr).SequenceEqual(new[] { Files[0] }), "ChangedFiles: Renderer ersetzt");
        }
        finally { Directory.Delete(tmp, true); }

        return failed;
    }
}
