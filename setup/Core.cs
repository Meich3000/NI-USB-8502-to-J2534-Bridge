// SPDX-License-Identifier: GPL-3.0-only
// Installation der PassThru-Bruecke. Bewusst ohne Oberflaeche, damit test/SetupTest.cs sie pruefen kann.
// Sprachstand C# 5, damit auch der in Windows enthaltene csc.exe die Datei uebersetzt.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace Ni8502Setup
{
    public class Settings
    {
        public bool Termination;
        public int Millivolt = Core.DefaultMillivolt;
        public bool LogFrames;
    }

    public class CoreException : Exception { public CoreException(string m) : base(m) { } }

    public static class Core
    {
        public const string Version = "1.1.0";
        public const int DefaultMillivolt = 12500;
        public const string ApiName = "VW_D_PDU_API_OE";
        const string PtRoot = @"SOFTWARE\WOW6432Node\PassThruSupport.04.04";
        const string PtKey = PtRoot + @"\0_NI_USB-8502";   // "0_": steht in der Geraeteliste vorne

        // nur der Test biegt diese Pfade um
        public static string ProgramFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        public static string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        public static string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        public static string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        public static Func<string, string> UriToPath = DefaultUriToPath;

        public static bool German = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";
        public static string T(string de, string en) { return German ? de : en; }

        public static string Target { get { return Path.Combine(ProgramFilesX86, "NI8502-PassThru"); } }
        public static string DllPath { get { return Path.Combine(Target, "NI8502PT.dll"); } }
        public static string TestPath { get { return Path.Combine(Target, "PassThruTest.exe"); } }
        public static string Data { get { return Path.Combine(ProgramData, "NI8502-PassThru"); } }
        static string Ini { get { return Path.Combine(Data, "NI8502PT.ini"); } }
        static string Marker { get { return Path.Combine(Data, "odis-eintrag.txt"); } }

        // ---- Zustand ----
        public static bool DriverPresent { get { return File.Exists(Path.Combine(Windows, "SysWOW64", "nixnet.dll")); } }
        public static bool HasIni { get { return File.Exists(Ini); } }
        public static bool EntryAddedByUs { get { return File.Exists(Marker); } }
        public static bool Registered
        {
            get
            {
                using (RegistryKey k = Hklm().OpenSubKey(PtKey))
                    return k != null && File.Exists(DllPath) &&
                           string.Equals(k.GetValue("FunctionLibrary") as string, DllPath, StringComparison.OrdinalIgnoreCase);
            }
        }
        public static string RunningOdis()
        {
            var names = new SortedSet<string>();
            foreach (Process p in Process.GetProcesses())
            {
                string n;
                try { n = p.ProcessName; } catch (InvalidOperationException) { continue; } finally { p.Dispose(); }
                if (n.StartsWith("OffboardDiag", StringComparison.OrdinalIgnoreCase) || n.StartsWith("PduProtocolLayer", StringComparison.OrdinalIgnoreCase)) names.Add(n);
            }
            return string.Join(", ", names);
        }

        static RegistryKey Hklm() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }

        // ---- Einstellungen ----
        static string ReadIni(string key)
        {
            if (!File.Exists(Ini)) return null;
            foreach (string l in File.ReadAllLines(Ini))
                if (l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) return l.Substring(key.Length + 1).Trim();
            return null;
        }
        public static Settings Load()
        {
            var s = new Settings();
            int mv;
            s.Termination = ReadIni("Terminierung") == "1";
            // 0 stammt aus Version 1.0.0: damit bricht ODIS den Diagnoseeinstieg ab
            if (int.TryParse(ReadIni("VBatt_mV"), out mv) && mv > 0) s.Millivolt = mv;
            s.LogFrames = ReadIni("LogLevel") == "2";
            return s;
        }
        public static void Save(Settings s)
        {
            string port = ReadIni("Port"), timeout = ReadIni("SendeTimeout_ms");
            Directory.CreateDirectory(Data);
            File.WriteAllLines(Ini, new[] {
                "[NI8502]",
                "Port=" + (string.IsNullOrEmpty(port) ? "CAN1" : port),
                "; 1 = 120 Ohm im USB-8502 ein (nur Tischaufbau), 0 = aus (Fahrzeug)",
                "Terminierung=" + (s.Termination ? "1" : "0"),
                "; Fester Spannungswert fuer ODIS in mV (Klemme 30 und 15). Wird NICHT gemessen. 0 = ODIS bricht ab.",
                "VBatt_mV=" + s.Millivolt.ToString(CultureInfo.InvariantCulture),
                "SendeTimeout_ms=" + (string.IsNullOrEmpty(timeout) ? "1000" : timeout),
                "; 0 = aus, 1 = Ablauf, 2 = zusaetzlich jede Botschaft (gross, enthaelt Fahrgestellnummern)",
                "LogLevel=" + (s.LogFrames ? "2" : "1") }, Encoding.ASCII);
        }

        // ---- Installieren / Entfernen ----
        static void CheckOdis()
        {
            string p = RunningOdis();
            if (p.Length > 0) throw new CoreException(T("Bitte zuerst ODIS beenden. Es läuft noch: ", "Please close ODIS first. Still running: ") + p);
        }
        static void Extract(string resource, string file)
        {
            using (Stream i = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (i == null) throw new CoreException("Resource " + resource);
                using (FileStream o = File.Create(file)) i.CopyTo(o);
            }
        }
        public static void Install(Settings s, Action<string> log)
        {
            CheckOdis();
            if (!DriverPresent) throw new CoreException(T(
                "Der NI-XNET-Treiber fehlt (nixnet.dll, 32 Bit). Bitte zuerst NI-XNET von NI installieren.",
                "The NI-XNET driver is missing (32-bit nixnet.dll). Please install NI-XNET from NI first."));
            Directory.CreateDirectory(Target);
            Extract("NI8502PT.dll", DllPath);
            Extract("PassThruTest.exe", TestPath);
            log("[ OK ]    " + Target);

            Directory.CreateDirectory(Data);
            try
            {
                // ODIS laeuft ohne Adminrechte und schreibt hier das Protokoll
                DirectorySecurity a = Directory.GetAccessControl(Data);
                a.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(Data, a);
            }
            catch (Exception e) { log(T("[HINWEIS] Rechte auf ", "[NOTE]    Permissions on ") + Data + ": " + e.Message); }
            Save(s);

            using (RegistryKey k = Hklm().CreateSubKey(PtKey))
            {
                k.SetValue("Vendor", "NI-XNET Bridge");
                k.SetValue("Name", "NI USB-8502");
                k.SetValue("FunctionLibrary", DllPath);
                k.SetValue("ConfigApplication", "");
                k.SetValue("ProtocolsSupported", "CAN:1");
                k.SetValue("CAN", 1, RegistryValueKind.DWord);
                foreach (string n in new[] { "ISO15765", "ISO9141", "ISO14230", "J1850VPW", "J1850PWM", "SCI_A_ENGINE", "SCI_A_TRANS", "SCI_B_ENGINE", "SCI_B_TRANS" })
                    k.SetValue(n, 0, RegistryValueKind.DWord);
            }
            log(T("[ OK ]    J2534-Gerät \"NI USB-8502\" angemeldet", "[ OK ]    J2534 device \"NI USB-8502\" registered"));
            EnsureEntry(log);
        }
        public static void Uninstall(bool removeEntry, Action<string> log)
        {
            CheckOdis();
            if (removeEntry && File.Exists(Marker))
            {
                string rdf = File.ReadAllText(Marker).Trim();
                if (File.Exists(rdf))
                {
                    XmlDocument x = LoadRdf(rdf);
                    XmlNode n = FindEntry(x);
                    if (n != null)
                    {
                        n.ParentNode.RemoveChild(n);
                        SaveRdf(x, rdf, false);
                        log(T("[ OK ]    ODIS-Eintrag entfernt: ", "[ OK ]    ODIS entry removed: ") + ApiName);
                    }
                }
            }
            using (RegistryKey r = Hklm().OpenSubKey(PtRoot, true))
                if (r != null) r.DeleteSubKeyTree(PtKey.Substring(PtRoot.Length + 1), false);
            foreach (string d in new[] { Target, Data }) if (Directory.Exists(d)) Directory.Delete(d, true);
            log(T("[ OK ]    Brücke entfernt. Der NI-Treiber bleibt installiert.", "[ OK ]    Bridge removed. The NI driver stays installed."));
        }

        // ---- D-PDU-API-Liste (rdf64.xml) ----
        static string DefaultUriToPath(string uri)
        {
            return Uri.UnescapeDataString(Regex.Replace(uri, "^file:/+", "", RegexOptions.IgnoreCase)).Replace('/', '\\');
        }
        static string RdfPath()
        {
            string r = null;
            using (RegistryKey k = Hklm().OpenSubKey(@"SOFTWARE\D-PDU API")) if (k != null) r = k.GetValue("Root File") as string;
            return string.IsNullOrEmpty(r) ? Path.Combine(ProgramData, "D-PDU API", "rdf64.xml") : r;
        }
        static XmlDocument LoadRdf(string p)
        {
            var x = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            x.Load(p);
            return x;
        }
        static XmlNode FindEntry(XmlDocument x) { return x.SelectSingleNode("//MVCI_PDU_API[SHORT_NAME='" + ApiName + "']"); }
        static string EntryDll(XmlNode n)
        {
            var l = n.SelectSingleNode("LIBRARY_FILE") as XmlElement;
            return l == null ? "" : UriToPath(l.GetAttribute("URI"));
        }
        static void SaveRdf(XmlDocument x, string rdf, bool mustContain)
        {
            byte[] before = File.ReadAllBytes(rdf);
            try
            {
                using (XmlWriter w = XmlWriter.Create(rdf, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineChars = "\r\n" })) x.Save(w);
                if ((FindEntry(LoadRdf(rdf)) != null) != mustContain) throw new CoreException(rdf);
            }
            catch { File.WriteAllBytes(rdf, before); throw; }
        }
        // Eintrag vorhanden und Zieldatei da?
        public static bool EntryOk()
        {
            try
            {
                string rdf = RdfPath();
                if (!File.Exists(rdf)) return false;
                XmlNode n = FindEntry(LoadRdf(rdf));
                return n != null && File.Exists(EntryDll(n));
            }
            catch (Exception) { return false; }
        }
        // neuester vollstaendiger Ordner VW_PDUAPI_OE oder VW_PDUAPI_OE_<Nummer>
        static string FindPduApi()
        {
            string best = null;
            int bestNo = -1;
            foreach (string d in Directory.GetDirectories(ProgramFiles, "VW_PDUAPI_OE*"))
            {
                Match m = Regex.Match(Path.GetFileName(d), @"^VW_PDUAPI_OE(?:_(\d{1,6}))?$");
                if (!m.Success) continue;
                bool all = true;
                foreach (string f in new[] { "PDUAPI_VW.dll", "MDF_VW.xml", "CDF_VW.xml", "PduProtocolLayer.J2534.exe" }) all &= File.Exists(Path.Combine(d, f));
                int no = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
                if (all && no > bestNo) { best = d; bestNo = no; }
            }
            return best;
        }
        static void EnsureEntry(Action<string> log)
        {
            string rdf = RdfPath(), warn = T("[HINWEIS] ", "[NOTE]    ");
            if (!File.Exists(rdf)) { log(warn + T("ODIS-E ist hier nicht eingerichtet, es fehlt: ", "ODIS-E is not set up here, missing: ") + rdf); return; }
            XmlDocument x = LoadRdf(rdf);
            XmlNode old = FindEntry(x);
            if (old != null)
            {
                string dll = EntryDll(old);
                log(File.Exists(dll)
                    ? "[ OK ]    " + ApiName + T(" ist schon eingetragen", " is already listed")
                    : warn + ApiName + T(" zeigt auf eine fehlende Datei und bleibt unverändert: ", " points to a missing file and is left unchanged: ") + dll);
                return;
            }
            string dir = FindPduApi();
            if (dir == null) { log(warn + T("Kein vollständiger Ordner VW_PDUAPI_OE gefunden", "No complete VW_PDUAPI_OE folder found")); return; }
            string backup = rdf + ".vor-NI8502";
            if (!File.Exists(backup)) File.Copy(rdf, backup);
            string u = "file:/" + dir.Replace('\\', '/');
            XmlDocumentFragment f = x.CreateDocumentFragment();
            f.InnerXml = "  <MVCI_PDU_API>\r\n    <SHORT_NAME>" + ApiName + "</SHORT_NAME>\r\n" +
                "    <DESCRIPTION>D-PDU-API implementation used for MVCI of Volkswagen AG</DESCRIPTION>\r\n    <SUPPLIER_NAME>Volkswagen AG</SUPPLIER_NAME>\r\n" +
                "    <LIBRARY_FILE URI=\"" + u + "/PDUAPI_VW.dll\"/>\r\n    <MODULE_DESCRIPTION_FILE URI=\"" + u + "/MDF_VW.xml\"/>\r\n" +
                "    <CABLE_DESCRIPTION_FILE URI=\"" + u + "/CDF_VW.xml\"/>\r\n  </MVCI_PDU_API>\r\n";
            x.DocumentElement.AppendChild(f);
            SaveRdf(x, rdf, true);
            File.WriteAllText(Marker, rdf);
            log("[ OK ]    " + ApiName + T(" ergänzt -> ", " added -> ") + dir);
            log("          " + T("Sicherung: ", "Backup: ") + backup);
        }
    }
}
