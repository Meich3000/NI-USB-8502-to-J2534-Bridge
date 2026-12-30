// SPDX-License-Identifier: GPL-3.0-only
// Holt den NI-XNET-Treiber fuer das USB-8502 direkt bei NI und installiert nur die gebrauchten Dateien.
// Das Programm enthaelt keine Dateien von NI, nur Adressen und Pruefsummen (driver/pakete.txt, driver/dateien.txt).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace Ni8502Setup
{
    public static class Driver
    {
        public const string Version = "26.8";
        const string RedistPackage = "ni-msvcrt-2015", EulaPackage = "eula-ni-standard";
        static readonly Version MinRuntime = new Version(14, 44);

        // nur der Test biegt diese Aufrufe um
        public static Func<string, string, int> Run = DefaultRun;
        public static Func<string, Version> FileVersion = DefaultFileVersion;

        static string Sys64 { get { return Path.Combine(Core.Windows, "System32"); } }
        static string Sys32 { get { return Path.Combine(Core.Windows, "SysWOW64"); } }
        static string NiData { get { return Path.Combine(Core.ProgramData, "National Instruments", "NI-XNET"); } }
        // dieselben Merker wie im Skriptpaket, damit beide den Treiber entfernen koennen
        static string State { get { return Path.Combine(Core.ProgramData, "NI-USB-8502-Minimal"); } }
        static string FileList { get { return Path.Combine(State, "installierte-dateien.txt"); } }
        static string KeyList { get { return Path.Combine(State, "importierte-schluessel.txt"); } }
        static string Work { get { return Path.Combine(Core.Target, "download"); } }   // unter Program Files: nur fuer Administratoren schreibbar

        public static bool InstalledByUs { get { return File.Exists(FileList); } }

        static List<string[]> Table(string resource, int columns)
        {
            var r = new List<string[]>();
            using (var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)))
            {
                string l;
                while ((l = s.ReadLine()) != null) if (l.Trim().Length > 0) r.Add(l.Split(new[] { ' ' }, columns));
            }
            return r;
        }
        static string[] Package(string name)
        {
            foreach (string[] p in Table("pakete.txt", 4)) if (p[0] == name) return p;
            throw new CoreException(name);
        }

        static string Fetch(string[] p, Action<string> log, Action<string, int> progress)
        {
            Directory.CreateDirectory(Work);
            string file = Path.Combine(Work, p[0] + ".nipkg");
            log(Core.T("Lade ", "Loading ") + p[0] + " (" + (long.Parse(p[1]) / 1000000.0).ToString("0.0") + " MB)");
            NiPaket.Download(p[3], file, delegate(int x) { progress(p[0], x); });
            string h;
            using (FileStream s = File.OpenRead(file)) h = NiPaket.Hash(s);
            if (h != p[2]) throw new CoreException(Core.T("Prüfsumme stimmt nicht: ", "Checksum mismatch: ") + p[0]);
            return file;
        }

        // Lizenztext von NI (RTF) in der Sprache der Oberflaeche
        public static byte[] Eula(Action<string> log, Action<string, int> progress)
        {
            byte[] r = null;
            string want = Core.German ? "German.rtf" : "English.rtf", f = Fetch(Package(EulaPackage), log, progress);
            NiPaket.Lesen(f, delegate(string n) { return n.EndsWith(want, StringComparison.Ordinal); }, delegate(string n, byte[] b) { r = b; });
            File.Delete(f);
            if (r == null) throw new CoreException(Core.T("Lizenztext nicht gefunden", "License text not found"));
            return r;
        }

        static bool RuntimeOk(string dir, params string[] files)
        {
            foreach (string f in files)
            {
                Version v = FileVersion(Path.Combine(dir, f));
                if (v == null || v < MinRuntime) return false;
            }
            return true;
        }
        static void EnsureRuntime(Action<string> log, Action<string, int> progress)
        {
            bool x64 = RuntimeOk(Sys64, "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"), x86 = RuntimeOk(Sys32, "msvcp140.dll", "vcruntime140.dll");
            if (x64 && x86) { log(Core.T("[ OK ]    Visual-C++-Laufzeit vorhanden", "[ OK ]    Visual C++ runtime present")); return; }
            string f = Fetch(Package(RedistPackage), log, progress);
            var need = new List<string>();
            if (!x64) need.Add("vc_redist.x64.exe");
            if (!x86) need.Add("vc_redist.x86.exe");
            NiPaket.Lesen(f, delegate(string n) { return need.Contains(Path.GetFileName(n)); }, delegate(string n, byte[] b)
            {
                string exe = Path.Combine(Work, Path.GetFileName(n));
                File.WriteAllBytes(exe, b);
                int c = Run(exe, "/install /quiet /norestart");
                if (c != 0 && c != 3010 && c != 1638) throw new CoreException(Path.GetFileName(n) + ": " + Core.T("Fehlercode ", "error code ") + c);
                log("[ OK ]    " + Path.GetFileName(n));
                need.Remove(Path.GetFileName(n));
            });
            if (need.Count > 0) throw new CoreException(string.Join(", ", need));
        }

        static string TargetPath(string rel)
        {
            string[] t = rel.Split('\\');
            if (t[0] == "Runtime") return Path.Combine(t[1] == "x64" ? Sys64 : Sys32, t[2]);
            if (t[0] == "Firmware") return t[1].EndsWith(".enb") ? Path.Combine(NiData, "firmware", t[1]) : Path.Combine(NiData, t[1]);
            return Path.Combine(Work, t[1]);   // Treiberpaket fuer pnputil
        }

        public static void Install(Action<string> log, Action<string, int> progress)
        {
            try
            {
                EnsureRuntime(log, progress);

                List<string[]> files = Table("dateien.txt", 3);
                var hashes = new Dictionary<string, bool>();
                var sizes = new Dictionary<long, bool>();
                var found = new Dictionary<string, byte[]>();
                foreach (string[] d in files) { hashes[d[0]] = true; sizes[long.Parse(d[1])] = true; }
                foreach (string[] p in Table("pakete.txt", 4))
                {
                    if (p[0] == EulaPackage || p[0] == RedistPackage) continue;
                    string f = Fetch(p, log, progress);
                    progress(Core.T("Entpacken", "Unpacking"), 100);
                    NiPaket.Lesen(f, delegate(string n) { return n.EndsWith(".cab") && !n.EndsWith("_mft.cab"); },
                        delegate(string n, byte[] b) { NiPaket.Cab(b, hashes, sizes, delegate(string h, byte[] x) { found[h] = x; }); });
                    File.Delete(f);
                }
                foreach (string[] d in files) if (!found.ContainsKey(d[0])) throw new CoreException(Core.T("Nicht im NI-Paket gefunden: ", "Not found in NI package: ") + d[2]);

                foreach (string o in new[] { "firmware", "dbCache", "locks" }) Directory.CreateDirectory(Path.Combine(NiData, o));
                Directory.CreateDirectory(State);
                int copied = 0, same = 0;
                foreach (string[] d in files)
                {
                    string z = TargetPath(d[2]);
                    if (!d[2].StartsWith("Treiber") && File.Exists(z))
                    {
                        string h;
                        using (FileStream s = File.OpenRead(z)) h = NiPaket.Hash(s);
                        if (h == d[0]) same++; else log(Core.T("[HINWEIS] Andere Version vorhanden, bleibt: ", "[NOTE]    Different version present, kept: ") + z);
                        continue;
                    }
                    if (!d[2].StartsWith("Treiber")) { File.AppendAllText(FileList, z + "\r\n", new UTF8Encoding(false)); copied++; }
                    File.WriteAllBytes(z, found[d[0]]);
                }
                log("[ OK ]    " + copied + Core.T(" Treiberdateien kopiert, ", " driver files copied, ") + same + Core.T(" schon vorhanden", " already present"));

                RegistryWrite();
                int c = Run(Path.Combine(Sys64, "pnputil.exe"), "/add-driver \"" + Path.Combine(Work, "nixnetusb.inf") + "\" /install");
                if (c == 3010) log(Core.T("[HINWEIS] Treiber installiert. Windows verlangt einen Neustart.", "[NOTE]    Driver installed. Windows requires a restart."));
                else if (c == 0 || c == 259) log(Core.T("[ OK ]    Gerätetreiber installiert", "[ OK ]    Device driver installed"));
                else
                {
                    // sonst hielte das Setup den Treiber beim naechsten Versuch fuer vorhanden
                    Uninstall(delegate { });
                    throw new CoreException("pnputil: " + Core.T("Fehlercode ", "error code ") + c + Core.T(". Die Treiberdateien wurden wieder entfernt.", ". The driver files were removed again."));
                }
            }
            finally { try { if (Directory.Exists(Work)) Directory.Delete(Work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        static RegistryKey Hklm() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }
        // Pfadangaben, die sonst der NI-Installer setzt
        static void RegistryWrite()
        {
            string pub = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", "Documents", "National Instruments", "NI-XNET") + "\\";
            var keys = new[] {
                new[] { @"SOFTWARE\National Instruments\NI-XNET\CurrentVersion", Core.ProgramFiles },
                new[] { @"SOFTWARE\WOW6432Node\National Instruments\NI-XNET\CurrentVersion", Core.ProgramFilesX86 } };
            foreach (string[] k in keys)
            {
                bool neu;
                using (RegistryKey r = Hklm().OpenSubKey(k[0])) neu = r == null;
                if (neu) File.AppendAllText(KeyList, @"HKLM\" + k[0] + "\r\n", new UTF8Encoding(false));
                using (RegistryKey r = Hklm().CreateSubKey(k[0]))
                {
                    var v = new Dictionary<string, string> {
                        { "Path", Path.Combine(k[1], "National Instruments", "NI-XNET") + "\\" }, { "AppDataPath", NiData + "\\" }, { "PublicPath", pub } };
                    foreach (var e in v) if (r.GetValue(e.Key) == null) r.SetValue(e.Key, e.Value);
                }
            }
        }

        public static void Uninstall(Action<string> log)
        {
            string inf = Path.Combine(Core.Windows, "INF");
            if (Directory.Exists(inf))
                foreach (string f in Directory.GetFiles(inf, "oem*.inf"))
                    if (File.ReadAllText(f).IndexOf("nixnetusb.cat", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int c = Run(Path.Combine(Sys64, "pnputil.exe"), "/delete-driver " + Path.GetFileName(f) + " /uninstall");
                        if (c != 0 && c != 3010) log(Core.T("[HINWEIS] pnputil meldet ", "[NOTE]    pnputil reports ") + c);
                    }
            var rest = new List<string>();
            if (File.Exists(FileList))
                foreach (string z in File.ReadAllLines(FileList, Encoding.UTF8))
                    if (z.Trim().Length > 0 && File.Exists(z))
                        try { File.Delete(z); } catch (IOException) { rest.Add(z); } catch (UnauthorizedAccessException) { rest.Add(z); }
            if (rest.Count > 0)
            {
                File.WriteAllLines(FileList, rest, new UTF8Encoding(false));
                throw new CoreException(Core.T("Treiberdateien sind noch in Benutzung. Bitte CAN-Programme schließen und noch einmal entfernen.",
                    "Driver files are still in use. Please close CAN applications and uninstall again."));
            }
            if (File.Exists(KeyList))
                foreach (string k in File.ReadAllLines(KeyList, Encoding.UTF8))
                    if (k.StartsWith(@"HKLM\SOFTWARE\", StringComparison.OrdinalIgnoreCase) && k.EndsWith(@"\NI-XNET\CurrentVersion", StringComparison.OrdinalIgnoreCase))
                        Hklm().DeleteSubKeyTree(k.Substring(5), false);
            if (Directory.Exists(State)) Directory.Delete(State, true);
            log(Core.T("[ OK ]    NI-Treiber entfernt", "[ OK ]    NI driver removed"));
        }

        static int DefaultRun(string exe, string args)
        {
            using (Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(); return p.ExitCode; }
        }
        static Version DefaultFileVersion(string f)
        {
            if (!File.Exists(f)) return null;
            FileVersionInfo i = FileVersionInfo.GetVersionInfo(f);
            return new Version(i.FileMajorPart, i.FileMinorPart);
        }
    }
}
