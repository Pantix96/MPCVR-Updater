// MPCVR-Updater: hält MPCVR-Plus (Branch dlss5) in <MPC-HC>\MPCVR aktuell und startet danach MPC-HC.
// Modi: ohne Schalter = MPC-HC starten (vorher Update-Aufgabe), --update (läuft als geplante Aufgabe),
// --install [MPC-HC-Ordner], --uninstall, --selftest. --install-system und --uninstall-system sind die erhöhten Hälften.
// Die Aufgabe läuft nur dann mit Admin-Rechten, wenn ausschließlich Administratoren den MPC-HC-Ordner ändern dürfen
// (z. B. C:\Program Files). Liegt MPC-HC in einem Ordner, in den der Benutzer schreiben darf, läuft alles ohne Admin-Rechte.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

[assembly: AssemblyTitle("MPCVR-Updater")]
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]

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
    // Eintrag des MPC-HC-Setups (Inno Setup) unter ...\Uninstall
    const string MpcUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{2ACBF1FA-F5C3-4B19-A774-B22A31F231B9}_is1";

    static readonly string Self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
    static readonly string Dir = Path.GetDirectoryName(Self);
    static string MpcDir { get { return Path.GetDirectoryName(Dir) ?? Dir; } }

    // Sprache der Meldungen und des Logs: language.txt neben der Exe ("de" oder "en"), sonst die Windows-Anzeigesprache.
    static bool En = LoadEnglish();

    static bool LoadEnglish()
    {
        try
        {
            string f = Path.Combine(Dir, "language.txt");
            if (File.Exists(f)) return File.ReadAllText(f).Trim() == "en";
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName != "de";
    }

    static string L(string de, string en) { return En ? en : de; }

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
                case "--install-system": return InstallSystem(args[1], args.Length > 2 ? args[2] : "de");
                case "--uninstall-system": return UninstallSystem();
                case "--selftest": return SelfTest();
            }
            if (!IsInstalled)
            {
                // Doppelklick auf die heruntergeladene Exe: einrichten
                if (args.Length == 0) return Install(null);
                throw new Exception(L("Der Updater ist nicht eingerichtet: ", "The updater is not set up: ") + Self +
                    L("\nEinrichten mit: MPCVR-Updater.exe --install", "\nSet it up with: MPCVR-Updater.exe --install"));
            }
            Launch(args);
            return 0;
        }
        catch (Exception ex)
        {
            // Die Aufgabe läuft als SYSTEM ohne Bildschirm: ein Meldungsfenster bliebe dort bis zum Zeitlimit hängen.
            if (mode == "--update") Log(L("FEHLER: ", "ERROR: ") + ex.Message);
            else MessageBox.Show(ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // ---------- MPC-HC starten ----------

    // Der Player startet immer, auch wenn Update oder Reparatur scheitern. Der Arbeitsordner bleibt der des Aufrufers,
    // damit relative Argumente einer Verknüpfung ("Ausführen in") weiter stimmen.
    static void Launch(string[] args)
    {
        dynamic task = null;
        try
        {
            task = Scheduler().GetFolder("\\").GetTask(TaskName);
            // Nur die eigene Aufgabe anstoßen, keine gleichnamige, die jemand anderes angelegt hat
            if (SamePath(((string)task.Definition.Actions.Item(1).Path).Trim('"'), Self)) task.Run(null);
            else task = null;
        }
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

    // ---------- Update (geplante Aufgabe) ----------

    static int Update()
    {
        string target = Path.Combine(MpcDir, "MPCVR");
        string stateFile = Path.Combine(Dir, "version.txt");
        string work = Path.Combine(Dir, "work");
        string backup = Path.Combine(Dir, "backup");
        if (!IsInstalled) return 1;  // nur die eingerichtete Exe aktualisiert, nie eine heruntergeladene
        // Mit Admin-Rechten läuft nur die Aufgabe einer Einrichtung im Admin-Ordner, und zwar als SYSTEM.
        bool system = WindowsIdentity.GetCurrent().IsSystem;

        if (system) RepairCommonLinks();

        try
        {
            // Als SYSTEM nur dort schreiben, wo kein Nicht-Admin etwas umbiegen kann (z. B. per Verzeichnis-Junction).
            if (system)
                foreach (string p in new[] { Self, target, Path.Combine(target, "dlss") })
                    if ((p == Self || Directory.Exists(p)) && !AdminOnly(p, MpcDir))
                        throw new Exception(L("nicht nur für Administratoren beschreibbar, Update abgebrochen: ",
                            "writable by non-administrators, update stopped: ") + p);

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;  // 12288 = TLS 1.3
            ServicePointManager.CheckCertificateRevocationList = true;
            var json = new JavaScriptSerializer();
            json.MaxJsonLength = int.MaxValue;
            var release = json.Deserialize<Dictionary<string, object>>(Get(Api));
            string tag = (string)release["tag_name"];
            string branch = release["target_commitish"] as string;
            if (branch != Branch) { Log(tag + L(" ignoriert: Branch ", " ignored: branch ") + branch); return 0; }

            // version.txt: erste Zeile das Release, danach "<SHA-256> <Datei>" je installierter Datei
            string[] state = File.Exists(stateFile) ? File.ReadAllLines(stateFile) : new string[0];
            string installed = state.Length > 0 ? state[0].Trim() : "";
            // Fehlt eine Datei (z. B. vom Virenscanner entfernt), trotz gleicher Version neu installieren.
            string[] missing = Files.Where(f => !File.Exists(Path.Combine(target, f))).ToArray();
            // Ein Setup von MPC-HC legt seinen eigenen Renderer darüber: geänderte Dateien ebenfalls neu installieren.
            string[] changed = ChangedFiles(state, target).Except(missing).ToArray();
            // Als SYSTEM: Dateien, die ein Nicht-Admin ändern darf, einmal neu installieren, damit sie Admin-Rechte bekommen.
            string[] open = system ? Files.Except(missing).Where(f => !AdminOnly(Path.Combine(target, f), MpcDir)).ToArray() : new string[0];
            if (installed == tag && missing.Length == 0 && changed.Length == 0 && open.Length == 0) return 0;
            if (open.Length > 0) Log(tag + L(" Dateien, die Nicht-Admins ändern dürfen: ", " files non-administrators can change: ") + string.Join(", ", open));
            if (missing.Length > 0) Log(tag + L(" fehlende Dateien: ", " missing files: ") + string.Join(", ", missing));
            if (changed.Length > 0) Log(tag + L(" veränderte Dateien: ", " changed files: ") + string.Join(", ", changed));

            // Eine laufende Instanz sperrt den Renderer: beim nächsten Start erneut versuchen.
            if (MpcRunning())
            {
                Log(tag + L(" verfügbar, MPC-HC läuft: verschoben", " available, MPC-HC is running: postponed"));
                return 0;
            }

            var asset = ((IEnumerable)release["assets"]).Cast<Dictionary<string, object>>()
                .FirstOrDefault(a => (a["name"] as string) == tag + ".zip");
            string digest = asset != null && asset.ContainsKey("digest") ? asset["digest"] as string : null;
            if (digest == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                throw new Exception(tag + L(" hat kein Zip mit SHA-256-Prüfsumme", " has no zip with a SHA-256 checksum"));

            string url = asset["browser_download_url"] as string;
            if (url == null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new Exception(tag + L(" hat keine HTTPS-Adresse zum Herunterladen", " has no HTTPS download address"));
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            string zip = Path.Combine(work, "release.zip");
            Download(url, zip);

            // Prüfen und auspacken aus demselben offenen Datenstrom, den niemand zwischendurch ändern kann
            string expected = digest.Substring("sha256:".Length);
            string unpacked = Path.Combine(work, "x");
            using (var stream = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                string actual;
                using (var sha = SHA256.Create()) actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    throw new Exception(tag + L(" Prüfsumme falsch: ", " checksum mismatch: ") + actual + L(" statt ", " instead of ") + expected);
                stream.Position = 0;

                // Nur die benötigten Einträge auspacken, unter festen Namen
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                foreach (string f in Files)
                {
                    string name = f.Replace('\\', '/');
                    var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) throw new Exception(tag + L(" enthält " + f + " nicht", " does not contain " + f));
                    string dest = Path.Combine(unpacked, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest);
                }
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
                    Replace(Path.Combine(unpacked, f), dest, system);
                }
            }
            catch
            {
                foreach (string f in Files)
                {
                    string saved = Path.Combine(backup, f);
                    try { if (File.Exists(saved)) Replace(saved, Path.Combine(target, f), system); }
                    catch { }  // der ursprüngliche Fehler zählt
                }
                throw;
            }

            File.WriteAllLines(stateFile, new[] { tag }.Concat(Files.Select(f => Sha256(Path.Combine(target, f)) + " " + f)));
            Log(tag + L(" installiert (vorher: ", " installed (before: ") + installed + ")");
            // Aufräumen nach der Installation: ein Virenscanner kann die frischen Dateien kurz sperren, der nächste Lauf löscht sie
            try { Directory.Delete(work, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return 0;
        }
        catch (Exception ex)
        {
            Log(L("FEHLER: ", "ERROR: ") + ex.Message);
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

    // Läuft genau dieses MPC-HC? Nur dieses sperrt den Renderer; ein anderes (z. B. portables) MPC-HC verschiebt nichts.
    // Prozesse, deren Pfad sich nicht lesen lässt, zählen nicht: ist der Renderer doch gesperrt, spielt das Kopieren die Sicherung zurück.
    static bool MpcRunning()
    {
        foreach (var p in Process.GetProcessesByName("mpc-hc64"))
            try { if (SamePath(p.MainModule.FileName, MpcExe(MpcDir))) return true; }
            catch (Exception) { }
            finally { p.Dispose(); }
        return false;
    }

    // Kopiert über dest. Beim Überschreiben behält eine Datei Besitzer und Rechte: Darf ein Nicht-Admin sie ändern
    // (oder ist sie ein Link), löscht SYSTEM sie vorher, damit die neue die Rechte des Admin-Ordners erbt.
    static void Replace(string src, string dest, bool system)
    {
        Unlock(dest);
        if (system && File.Exists(dest) && !AdminOnly(dest, MpcDir)) File.Delete(dest);
        File.Copy(src, dest, true);
    }

    static void Unlock(string file)
    {
        if (File.Exists(file)) File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
    }

    // Ein Update von MPC-HC stellt Verknüpfungen wieder direkt auf mpc-hc64.exe: zurück auf den Updater.
    // Als SYSTEM nur die Ordner für alle Benutzer: Darin dürfen Nicht-Admins unter Windows nichts anlegen oder ändern,
    // höchstens löschen (Windows gibt dem Hauptkonto dort ein Löschrecht). Desktop, Startmenü und
    // "Öffnen mit" des Benutzers repariert der Start ohne Admin-Rechte (RepairUserLinks).
    static void RepairCommonLinks()
    {
        try
        {
            string mpc = MpcExe(MpcDir);
            int n = Relink(CommonLinks(), mpc, Self, mpc);
            if (n > 0) Log(L("Verknüpfungen wieder auf den Updater gestellt: ", "Shortcuts pointed back to the updater: ") + n);
        }
        catch (Exception ex) { Log(L("FEHLER Verknüpfungen: ", "ERROR shortcuts: ") + ex.Message); }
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

    // Wie Add-Content in der Vorgängerversion: ANSI (Windows-1252 kennt die Umlaute), damit das bestehende Log einheitlich bleibt.
    static void Log(string msg)
    {
        if (!IsInstalled) return;  // kein update.log neben einer heruntergeladenen Exe
        try { File.AppendAllText(Path.Combine(Dir, "update.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n", Encoding.Default); }
        catch { }
    }

    // ---------- MPC-HC finden ----------

    // Wo MPC-HC liegt, in dieser Reihenfolge: Eintrag des MPC-HC-Setups, zuletzt gestartete mpc-hc64.exe,
    // Verknüpfungen auf mpc-hc64.exe, Standardordner. Nur Ordner, in denen mpc-hc64.exe wirklich liegt, jeder einmal.
    static List<string> FindMpc()
    {
        var found = new List<string>();
        Action<string> add = d =>
        {
            if (string.IsNullOrEmpty(d)) return;
            try
            {
                d = Path.GetFullPath(d).TrimEnd('\\');
                if (File.Exists(MpcExe(d)) && !found.Contains(d, StringComparer.OrdinalIgnoreCase)) found.Add(d);
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
        };
        add(RegValue(Registry.LocalMachine, MpcUninstallKey, "InstallLocation"));
        add(RegValue(Registry.CurrentUser, MpcUninstallKey, "InstallLocation"));
        string last = RegValue(Registry.CurrentUser, @"Software\MPC-HC\MPC-HC", "ExePath");
        if (!string.IsNullOrEmpty(last)) add(SafeDirectoryName(last));
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (string f in UserLinks().Concat(CommonLinks()))
                try
                {
                    string t = (string)shell.CreateShortcut(f).TargetPath;
                    if (string.Equals(Path.GetFileName(t), "mpc-hc64.exe", StringComparison.OrdinalIgnoreCase)) add(SafeDirectoryName(t));
                }
                catch { }  // kaputte Verknüpfung
        }
        catch { }
        add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MPC-HC"));
        return found;
    }

    static string RegValue(RegistryKey hive, string key, string name)
    {
        using (var k = hive.OpenSubKey(key))
            return k == null ? null : k.GetValue(name) as string;
    }

    static string SafeDirectoryName(string path)
    {
        try { return Path.GetDirectoryName(path); }
        catch (ArgumentException) { return null; }
    }

    // Dateiauswahl, falls MPC-HC woanders liegt. Gibt den Ordner zurück oder null.
    static string PickMpc()
    {
        using (var d = new OpenFileDialog())
        {
            d.Title = L("mpc-hc64.exe auswählen", "Select mpc-hc64.exe");
            d.Filter = "mpc-hc64.exe|mpc-hc64.exe";
            d.CheckFileExists = true;
            return d.ShowDialog() == DialogResult.OK ? Path.GetDirectoryName(d.FileName) : null;
        }
    }

    // ---------- Rechte ----------

    static bool IsElevated() { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }

    // SYSTEM, Administratoren, TrustedInstaller
    static readonly string[] AdminSids = { "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" };
    // Datei anlegen/schreiben, Unterordner anlegen/anhängen, Inhalt löschen, löschen, Rechte ändern, Besitz übernehmen, GENERIC_ALL, GENERIC_WRITE
    const int WriteMask = 0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000;
    // Über dem MPC-HC-Ordner zählt nur, was den Ordner verschieben oder ersetzen kann: Inhalt löschen, löschen, Rechte, Besitz
    const int AncestorMask = 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000;

    // true, wenn nur Administratoren path verändern können: path und alle Ordner bis mpcDir gegen jedes Schreiben,
    // die Ordner darüber gegen Löschen, Umbenennen und Rechteänderung. Besitzer müssen Administratoren sein,
    // weil ein Besitzer die Rechte immer ändern darf. Innerhalb von mpcDir zählen auch vererbbare Einträge, weil
    // Update dort neue Ordner und Dateien anlegt; CREATOR OWNER erbt dabei nur der Ersteller (ein Admin oder SYSTEM).
    // false ohne Rechteliste (FAT, exFAT), bei Netzwerk- und Wechsellaufwerken, bei Junctions und Symlinks
    // (deren eigene Rechte sagen nichts über das Ziel) und bei Lesefehlern.
    // alsoTrusted: eine weitere SID, die schreiben darf (für die Einrichtung ohne Admin-Rechte: der Benutzer selbst).
    static bool AdminOnly(string path, string mpcDir, string alsoTrusted = null)
    {
        Func<SecurityIdentifier, bool> trusted = s => AdminSids.Contains(s.Value) || s.Value == alsoTrusted;
        try
        {
            mpcDir = Path.GetFullPath(mpcDir).TrimEnd('\\');
            string root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            FileSystemInfo item = File.Exists(path) ? (FileSystemInfo)new FileInfo(path) : new DirectoryInfo(path);
            while (item != null)
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                string full = item.FullName.TrimEnd('\\');
                bool inside = string.Equals(full, mpcDir, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(mpcDir + "\\", StringComparison.OrdinalIgnoreCase);
                FileSystemSecurity acl = item is FileInfo ? (FileSystemSecurity)((FileInfo)item).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                    : ((DirectoryInfo)item).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
                var sd = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
                if (sd.DiscretionaryAcl == null || sd.Owner == null || !trusted(sd.Owner)) return false;
                int bad = inside ? WriteMask : AncestorMask;
                foreach (GenericAce g in sd.DiscretionaryAcl)
                {
                    var ace = g as QualifiedAce;
                    if (ace == null) return false;  // unbekannte Art von Eintrag
                    if (ace.AceQualifier != AceQualifier.AccessAllowed) continue;
                    if ((ace.AceFlags & AceFlags.InheritOnly) != 0 && (!inside || ace.SecurityIdentifier.Value == "S-1-3-0")) continue;
                    if (!trusted(ace.SecurityIdentifier) && (ace.AccessMask & bad) != 0) return false;
                }
                item = item is FileInfo ? ((FileInfo)item).Directory : ((DirectoryInfo)item).Parent;
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    // Kann dieser Prozess eine Datei in dir anlegen?
    static bool CanWrite(string dir)
    {
        try
        {
            using (new FileStream(Path.Combine(dir, "mpcvr-write-test-" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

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

    // ---------- Einrichten und Entfernen ----------

    static int Install(string mpcDir)
    {
        int lang = Choose("Sprache für Meldungen und Log wählen.\nChoose the language for messages and the log.", MessageBoxIcon.Question, "Deutsch", "English");
        if (lang < 0) return 1;
        En = lang == 1;

        if (mpcDir == null && IsInstalled) mpcDir = MpcDir;
        if (mpcDir == null) mpcDir = FindMpc().FirstOrDefault();
        else if (!File.Exists(MpcExe(Path.GetFullPath(mpcDir))))
            throw new Exception(L("mpc-hc64.exe nicht gefunden in ", "mpc-hc64.exe not found in ") + mpcDir);

        bool admin;
        while (true)
        {
            if (mpcDir == null)
            {
                if (Choose(L("MPC-HC x64 (mpc-hc64.exe) wurde nicht gefunden. Bitte mpc-hc64.exe auswählen.",
                    "MPC-HC x64 (mpc-hc64.exe) was not found. Please select mpc-hc64.exe."), MessageBoxIcon.Warning,
                    L("Auswählen …", "Select …"), L("Abbrechen", "Cancel")) != 0) return 1;
                mpcDir = PickMpc();
                if (mpcDir == null) return 1;
            }
            mpcDir = Path.GetFullPath(mpcDir).TrimEnd('\\');

            // Admin-Rechte nur, wo nur Admins schreiben dürfen. Wo auch andere schreiben dürfen, wäre eine Aufgabe mit
            // Admin-Rechten ein Einfallstor: Wer die Exe dort austauscht, bekäme Admin-Rechte.
            admin = AdminOnly(mpcDir, mpcDir);
            string mpcvr = Path.Combine(mpcDir, "MPCVR");
            if (!admin && !(CanWrite(mpcDir) && (!Directory.Exists(mpcvr) || CanWrite(mpcvr))))
                throw new Exception(L("In " + mpcDir + " darfst du ohne Administratorrechte nicht schreiben, andere Konten aber schon. " +
                    "Ein Updater mit Administratorrechten wäre dort ein Sicherheitsrisiko.\n\nLege MPC-HC unter C:\\Program Files ab " +
                    "oder in einen Ordner, in den du schreiben darfst.",
                    "You cannot write to " + mpcDir + " without administrator rights, but other accounts can. " +
                    "An updater with administrator rights would be a security risk there.\n\nPut MPC-HC under C:\\Program Files " +
                    "or in a folder you can write to."));
            // Einrichten mit Admin-Rechten nur von einem Administrator-Konto aus: Mit fremden Admin-Zugangsdaten (Standardkonto)
            // gehörte das Token des erhöhten Teils einem anderen Benutzer, und Anmelde-Auslöser und Startrecht stimmten nicht.
            if (admin && !IsAdminAccount())
                throw new Exception(L("Dieses Windows-Konto ist kein Administrator. Der Updater braucht ein Administrator-Konto, " +
                    "weil in " + mpcDir + " nur Administratoren schreiben dürfen.",
                    "This Windows account is not an administrator. The updater needs an administrator account, " +
                    "because only administrators can write to " + mpcDir + "."));

            string ask = L("MPCVR-Updater für " + mpcDir + " einrichten?\n\n" +
                "MPC-HC startet dann über den Updater: Er prüft vorher auf ein neues MPCVR-Plus-Release (Branch " + Branch + ") und installiert es.\n",
                "Set up MPCVR-Updater for " + mpcDir + "?\n\n" +
                "MPC-HC then starts through the updater: it first checks for a new MPCVR-Plus release (branch " + Branch + ") and installs it.\n") +
                (admin ? L("Dafür fragt Windows einmal nach Administratorrechten.", "Windows asks once for administrator rights.")
                    : L("Administratorrechte braucht er nicht, weil du in diesen Ordner schreiben darfst.",
                        "It needs no administrator rights, because you can write to this folder."));
            int answer = Choose(ask, MessageBoxIcon.Question, L("Einrichten", "Set up"), L("Anderer Ordner …", "Other folder …"), L("Abbrechen", "Cancel"));
            if (answer == 0) break;
            if (answer != 1) return 1;
            mpcDir = PickMpc();
            if (mpcDir == null) return 1;
        }

        // Ohne Admin-Rechte läuft der Updater als dieser Benutzer. Dürfen auch andere Konten den Ordner ändern,
        // könnten sie MPC-HC oder den Updater austauschen: nur nach ausdrücklicher Bestätigung.
        if (!admin && !AdminOnly(mpcDir, mpcDir, WindowsIdentity.GetCurrent().User.Value) &&
            Choose(L("Auch andere Konten auf diesem PC dürfen " + mpcDir + " ändern. Sie könnten MPC-HC oder den Updater austauschen, " +
                "und der ausgetauschte Updater liefe dann automatisch unter deinem Konto.\n\nRichte ihn hier nur ein, wenn du allen Konten auf diesem PC vertraust.",
                "Other accounts on this PC can change " + mpcDir + ". They could replace MPC-HC or the updater, " +
                "and the replaced updater would then run automatically under your account.\n\nOnly set it up here if you trust every account on this PC."),
                MessageBoxIcon.Warning, L("Abbrechen", "Cancel"), L("Trotzdem einrichten", "Set up anyway")) != 1) return 1;

        string code = En ? "en" : "de";
        string exe = InstalledExe(mpcDir), mpc = MpcExe(mpcDir);
        // Erst der Teil mit Admin-Rechten (Programmordner, Aufgabe, Verknüpfungen für alle), dann der des angemeldeten Benutzers.
        if (admin)
        {
            if (RunElevated("--install-system " + Quote(mpcDir) + " " + code) != 0) return 1;
        }
        else SetUp(mpcDir, code, false);
        SetOpenWith(exe, true);
        Relink(UserLinks(), mpc, exe, mpc);
        MessageBox.Show(L("Eingerichtet. Starte MPC-HC wie gewohnt.", "Set up. Start MPC-HC as usual.") +
            "\n\nUpdater: " + exe + "\nLog: " + Path.Combine(Path.GetDirectoryName(exe), "update.log"),
            Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static int InstallSystem(string mpcDir, string lang)
    {
        En = lang == "en";
        mpcDir = Path.GetFullPath(mpcDir).TrimEnd('\\');
        // Die Aufgabe startet die Exe mit Admin-Rechten: sie darf nur in einem Ordner liegen, den nur Admins ändern dürfen.
        if (!AdminOnly(mpcDir, mpcDir))
            throw new Exception(L("Nicht nur Administratoren dürfen " + mpcDir + " oder einen Ordner darüber ändern.",
                "Not only administrators can change " + mpcDir + " or a folder above it."));
        SetUp(mpcDir, lang, true);
        return 0;
    }

    // Kopiert die Exe nach <MPC-HC>\MPCVR-Updater, merkt sich die Sprache und legt die Aufgabe an.
    // admin: Aufgabe als SYSTEM, Verknüpfungen für alle Benutzer; sonst alles nur für diesen Benutzer.
    // Der Benutzer kommt aus dem eigenen Token, nicht von der Befehlszeile: unter UAC ist es derselbe wie ohne Admin-Rechte.
    static void SetUp(string mpcDir, string lang, bool admin)
    {
        var id = WindowsIdentity.GetCurrent();
        if (!File.Exists(MpcExe(mpcDir))) throw new Exception(L("mpc-hc64.exe nicht gefunden in ", "mpc-hc64.exe not found in ") + mpcDir);
        string exe = InstalledExe(mpcDir), dir = Path.GetDirectoryName(exe);
        Directory.CreateDirectory(dir);
        if (!string.Equals(Self, exe, StringComparison.OrdinalIgnoreCase)) File.Copy(Self, exe, true);
        // Eine schon vorhandene Exe behält beim Überschreiben ihre Rechte: auch die prüfen.
        if (admin && !AdminOnly(exe, mpcDir))
            throw new Exception(L("Nicht nur Administratoren dürfen " + exe + " ändern.", "Not only administrators can change " + exe + "."));
        File.WriteAllText(Path.Combine(dir, "language.txt"), lang);
        try { RegisterTask(TaskName, TaskXml(exe, id.Name, DateTime.Today, admin), admin, id.User.Value); }
        catch (UnauthorizedAccessException)
        {
            throw new Exception(L("Die Aufgabe \"" + TaskName + "\" gehört zu einer Einrichtung mit Administratorrechten. " +
                "Entferne zuerst diese Einrichtung (MPCVR-Updater.exe --uninstall in ihrem Ordner).",
                "The task \"" + TaskName + "\" belongs to a setup with administrator rights. " +
                "Remove that setup first (MPCVR-Updater.exe --uninstall in its folder)."));
        }
        if (admin) Relink(CommonLinks(), MpcExe(mpcDir), exe, MpcExe(mpcDir));
        // Erst wenn die neue Aufgabe steht: die alten Skripte, auf die die alte Aufgabe zeigte, entfernen
        foreach (string s in OldScripts)
        {
            string f = Path.Combine(dir, s);
            if (File.Exists(f)) File.Delete(f);
        }
    }

    static int Uninstall()
    {
        if (!IsInstalled) throw new Exception(L("Entfernen geht nur mit der eingerichteten Exe in <MPC-HC>\\MPCVR-Updater, nicht mit ",
            "Removal only works with the installed exe in <MPC-HC>\\MPCVR-Updater, not with ") + Self);
        string ask = L("MPCVR-Updater entfernen?\n\nMPC-HC startet danach wieder direkt. Der installierte Renderer bleibt, wird aber nicht mehr aktualisiert.",
            "Remove MPCVR-Updater?\n\nMPC-HC then starts directly again. The installed renderer stays but is no longer updated.");
        if (Choose(ask, MessageBoxIcon.Question, L("Entfernen", "Remove"), L("Abbrechen", "Cancel")) != 0) return 1;
        string mpc = MpcExe(MpcDir);
        if (AdminOnly(Dir, MpcDir))
        {
            if (RunElevated("--uninstall-system") != 0) return 1;
        }
        else RemoveSetup(false);
        Relink(UserLinks(), Self, mpc, mpc);
        if (OpenWithPointsTo(Self))
        {
            SetOpenWith(mpc, false);
            using (var k = Registry.CurrentUser.OpenSubKey(OpenWithKey, true))
                if (k != null) k.DeleteValue("FriendlyAppName", false);
        }
        MessageBox.Show(L("Entfernt. MPC-HC startet wieder direkt.", "Removed. MPC-HC starts directly again."), Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static int UninstallSystem()
    {
        if (!IsInstalled) throw new Exception(L("Nicht eingerichtet: ", "Not set up: ") + Self);
        if (!AdminOnly(Dir, MpcDir))
            throw new Exception(L("Nicht nur Administratoren dürfen " + Dir + " ändern.", "Not only administrators can change " + Dir + "."));
        RemoveSetup(true);
        return 0;
    }

    // Löscht die Aufgabe und den eigenen Ordner; admin: auch die Verknüpfungen für alle Benutzer zurückstellen.
    static void RemoveSetup(bool admin)
    {
        try { Scheduler().GetFolder("\\").DeleteTask(TaskName, 0); }
        catch (COMException) { }  // Aufgabe gibt es schon nicht mehr
        catch (FileNotFoundException) { }
        if (admin) Relink(CommonLinks(), Self, MpcExe(MpcDir), MpcExe(MpcDir));
        // Der eigene Ordner lässt sich erst löschen, wenn beide Prozesse beendet sind: cmd versucht es bis zu 5 Minuten lang.
        // ping mit vollem Pfad und System32 als Arbeitsordner: cmd sucht Programme sonst zuerst im Arbeitsordner.
        string ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        string loop = "for /l %i in (1,1,300) do @(rmdir /s /q \"" + Dir + "\" 2>nul & if exist \"" + Dir + "\" \"" + ping + "\" -n 2 127.0.0.1 >nul)";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"" + loop + "\"");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WorkingDirectory = Environment.SystemDirectory;
        Process.Start(psi);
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

    // 6 = anlegen oder ersetzen. admin: als SYSTEM (5 = Dienstkonto), damit nichts aus dem Profil des Benutzers
    // (Umgebungsvariablen wie COR_PROFILER, Zertifikate, Proxy) in den Prozess mit Admin-Rechten gelangt.
    // Der Benutzer darf die Aufgabe nur lesen und starten (FRFX, wie bei Windows' eigenen Aufgaben), nicht ändern.
    // Sonst: als der Benutzer, interaktiv (3).
    static void RegisterTask(string name, string xml, bool admin, string userSid)
    {
        if (admin)
        {
            string sddl = "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;" + userSid + ")";
            dynamic task = Scheduler().GetFolder("\\").RegisterTask(name, xml, 6, "S-1-5-18", null, 5, sddl);
            // Beim Ändern einer bestehenden Aufgabe behält Windows deren alte Rechte; ohne FRFX könnte der Benutzer sie nicht starten
            task.SetSecurityDescriptor(sddl, 0);
        }
        else Scheduler().GetFolder("\\").RegisterTask(name, xml, 6, null, null, 3, null);
    }

    static dynamic Scheduler()
    {
        dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        s.Connect();
        return s;
    }

    // Läuft beim Start von MPC-HC (über den Updater), bei der Anmeldung des Benutzers und täglich. admin: als SYSTEM.
    static string TaskXml(string exe, string user, DateTime day, bool admin)
    {
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>" + L("Aktualisiert MPCVR-Plus (Branch " + Branch + "). Eingerichtet von MPCVR-Updater.",
                "Updates MPCVR-Plus (branch " + Branch + "). Set up by MPCVR-Updater.") + "</Description></RegistrationInfo>\r\n" +
            "  <Principals><Principal id=\"Author\">" + (admin ? "<UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel>"
                : "<UserId>" + SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel>") +
            "</Principal></Principals>\r\n" +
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

    // ---------- Dialog ----------

    // Frage mit eigenen Knöpfen, weil MessageBox die Knöpfe in der Sprache von Windows beschriftet.
    // Gibt den Index des gewählten Knopfs zurück, -1 bei Schließen oder Esc.
    static int Choose(string text, MessageBoxIcon icon, params string[] buttons)
    {
        using (var form = new Form())
        {
            form.Text = Title;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.AutoSize = true;
            form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            form.Font = SystemFonts.MessageBoxFont;
            form.KeyPreview = true;
            form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
            form.Tag = -1;

            var layout = new TableLayoutPanel();
            layout.AutoSize = true;
            layout.ColumnCount = 2;
            layout.Padding = new Padding(20, 20, 20, 12);
            var picture = new PictureBox();
            picture.Image = (icon == MessageBoxIcon.Warning ? SystemIcons.Warning : SystemIcons.Question).ToBitmap();
            picture.SizeMode = PictureBoxSizeMode.AutoSize;
            picture.Margin = new Padding(0, 0, 14, 0);
            var label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.MaximumSize = new Size(460, 0);
            var row = new FlowLayoutPanel();
            row.AutoSize = true;
            row.FlowDirection = FlowDirection.RightToLeft;
            row.Anchor = AnchorStyles.Right;
            row.Margin = new Padding(0, 18, 0, 0);
            for (int i = buttons.Length - 1; i >= 0; i--)  // von rechts nach links, damit der erste Knopf links steht
            {
                var b = new Button();
                b.Text = buttons[i];
                b.AutoSize = true;
                b.MinimumSize = new Size(96, 28);
                b.DialogResult = DialogResult.OK;
                b.TabIndex = i;  // Fokus und Tab-Reihenfolge von links nach rechts
                int index = i;
                b.Click += (s, e) => form.Tag = index;
                row.Controls.Add(b);
                if (i == 0) form.AcceptButton = b;
            }
            layout.Controls.Add(picture, 0, 0);
            layout.Controls.Add(label, 1, 0);
            layout.Controls.Add(row, 0, 1);
            layout.SetColumnSpan(row, 2);
            form.Controls.Add(layout);
            form.ShowDialog();
            return (int)form.Tag;
        }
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
            catch (Exception ex) { Log(L("FEHLER Verknüpfung ", "ERROR shortcut ") + f + ": " + ex.Message); }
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
        string[] parsed = SplitArgs("prog.exe " + MpcArgs(samples));
        check(parsed.Skip(1).SequenceEqual(samples), "MpcArgs: " + string.Join(" | ", parsed.Skip(1)));

        foreach (bool admin in new[] { true, false })
            foreach (bool en in new[] { false, true })
            {
                En = en;
                var doc = new XmlDocument();
                doc.LoadXml(TaskXml(@"C:\Program Files\MPC-HC\MPCVR-Updater\MPCVR-Updater.exe", "PC\\Nutzer & <Test>", new DateTime(2026, 12, 8), admin));
                var ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
                check(doc.SelectSingleNode("//t:Principal/t:UserId", ns).InnerText == (admin ? "S-1-5-18" : "PC\\Nutzer & <Test>"), "TaskXml: Benutzer");
                check(doc.SelectSingleNode("//t:LogonTrigger/t:UserId", ns).InnerText == "PC\\Nutzer & <Test>", "TaskXml: Anmeldung");
                check((doc.SelectSingleNode("//t:Principal/t:LogonType", ns) == null) == admin, "TaskXml: LogonType");
                check(doc.SelectSingleNode("//t:Exec/t:Command", ns).InnerText == "\"C:\\Program Files\\MPC-HC\\MPCVR-Updater\\MPCVR-Updater.exe\"", "TaskXml: Befehl");
                check(doc.SelectSingleNode("//t:CalendarTrigger/t:StartBoundary", ns).InnerText == "2026-12-08T12:00:00", "TaskXml: Startzeit");
                check(doc.SelectSingleNode("//t:Principal/t:RunLevel", ns).InnerText == (admin ? "HighestAvailable" : "LeastPrivilege"), "TaskXml: RunLevel");
                check(doc.SelectSingleNode("//t:Description", ns).InnerText.StartsWith(en ? "Updates" : "Aktualisiert"), "TaskXml: Sprache");
            }
        En = false;
        check(L("a", "b") == "a", "L: Deutsch");

        // Rechte: Windows-Ordner und Programmordner nur für Admins, der Temp-Ordner des Benutzers nicht
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        check(AdminOnly(programFiles, programFiles), "AdminOnly: " + programFiles);
        check(AdminOnly(notepad, Environment.SystemDirectory), "AdminOnly: " + notepad);
        check(!AdminOnly(Path.GetTempPath(), Path.GetTempPath()), "AdminOnly: Temp");
        if (!IsElevated()) check(!CanWrite(programFiles), "CanWrite: " + programFiles);

        string tmp = Path.Combine(Path.GetTempPath(), "mpcvr-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            check(CanWrite(tmp) && Directory.GetFiles(tmp).Length == 0, "CanWrite: Temp ohne Reste");

            // Nur Admins in der Rechteliste, aber der Benutzer ist Besitzer: Er könnte die Rechte zurückändern, also nicht sicher.
            string owned = Path.Combine(tmp, "owned");
            Directory.CreateDirectory(owned);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            foreach (string sid in AdminSids.Take(2))
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl, AccessControlType.Allow));
            Directory.SetAccessControl(owned, sec);
            check(!AdminOnly(owned, owned), "AdminOnly: Ordner im Besitz des Benutzers");
            sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl, AccessControlType.Allow));
            Directory.SetAccessControl(owned, sec);  // als Besitzer darf er das, damit der Ordner wieder gelöscht werden kann
            // Der Benutzer als weitere SID: sein Ordner zählt dann, sofern die Ordner darüber keine weiteren Schreiber haben
            string me = WindowsIdentity.GetCurrent().User.Value;
            check(AdminOnly(owned, owned, me) == AdminOnly(tmp, tmp, me), "AdminOnly: alsoTrusted");

            // Eine Junction auf den Programmordner sieht nach Admin-Ordner aus, ihr Ziel ist aber nicht geprüft: nicht sicher.
            string link = Path.Combine(tmp, "junction");
            var mk = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /J \"" + link + "\" \"" + programFiles + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            mk.WaitForExit();
            check(Directory.Exists(link) && !AdminOnly(link, link), "AdminOnly: Junction");
            if (Directory.Exists(link)) Directory.Delete(link);  // löscht nur die Junction, nicht das Ziel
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
        finally
        {
            string link = Path.Combine(tmp, "junction");
            if (Directory.Exists(link)) Directory.Delete(link);  // nie rekursiv durch die Junction löschen
            Directory.Delete(tmp, true);
        }

        return failed;
    }
}
