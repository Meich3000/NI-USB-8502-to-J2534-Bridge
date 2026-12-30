// SPDX-License-Identifier: GPL-3.0-only
// Prueft setup/Core.cs und setup/Driver.cs in einem Wegwerf-Ordner: mono SetupTest.exe <Ordner> [netz]. Mit "netz" laedt es 285 MB von NI. NICHT auf einem echten PC starten (schreibt in HKLM).
using System;
using System.IO;
using Ni8502Setup;
static class SetupTest
{
    static int bad;
    static void Ok(string w, bool c) { Console.WriteLine((c ? "ok   " : "FEHLER ") + w); if (!c) bad++; }
    static string Fail(Action a) { try { a(); return ""; } catch (CoreException e) { return e.Message; } }
    static int Main(string[] a)
    {
        string r = Path.GetFullPath(a[0]);
        if (Directory.Exists(r)) Directory.Delete(r, true);
        Core.ProgramFiles = r + "/PF"; Core.ProgramFilesX86 = r + "/PF86"; Core.ProgramData = r + "/PD"; Core.Windows = r + "/Win";
        Core.UriToPath = delegate(string u) { return Uri.UnescapeDataString(u.Substring(5)).Replace("//", "/"); };
        Core.German = true;
        foreach (string d in new[] { "/PF", "/PF86", "/PD/D-PDU API", "/Win/SysWOW64" }) Directory.CreateDirectory(r + d);
        foreach (string v in new[] { "VW_PDUAPI_OE", "VW_PDUAPI_OE_34", "VW_PDUAPI_OE_BK" })
        {
            Directory.CreateDirectory(r + "/PF/" + v);
            foreach (string f in new[] { "PDUAPI_VW.dll", "MDF_VW.xml", "CDF_VW.xml", "PduProtocolLayer.J2534.exe" }) File.WriteAllText(r + "/PF/" + v + "/" + f, "x");
        }
        string rdf = r + "/PD/D-PDU API/rdf64.xml";
        string orig = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<MVCI_PDU_API_ROOT>\r\n  <!-- Kommentar äöü -->\r\n  <MVCI_PDU_API>\r\n    <SHORT_NAME>ANDERE_API</SHORT_NAME>\r\n    <LIBRARY_FILE URI=\"file:/C:/x.dll\"/>\r\n  </MVCI_PDU_API>\r\n</MVCI_PDU_API_ROOT>";
        File.WriteAllText(rdf, orig);
        Action<string> log = delegate(string z) { Console.WriteLine("     | " + z); };

        Ok("ohne NI-Treiber abgelehnt", Fail(delegate { Core.Install(new Settings(), log); }).Contains("NI-XNET") && !Core.Registered);
        File.WriteAllText(r + "/Win/SysWOW64/nixnet.dll", "x");
        Ok("Eintrag fehlt anfangs", !Core.EntryOk());
        Core.Install(new Settings { Termination = true }, log);
        Ok("angemeldet", Core.Registered);
        Ok("DLL unveraendert ausgepackt", Convert.ToBase64String(File.ReadAllBytes(Core.DllPath)) == Convert.ToBase64String(File.ReadAllBytes("NI8502PT.dll")));
        string neu = File.ReadAllText(rdf).Replace(" />", "/>");
        Ok("ODIS-Eintrag da, neuester Ordner", Core.EntryOk() && neu.Contains("VW_PDUAPI_OE_34/PDUAPI_VW.dll") && !neu.Contains("_BK"));
        Ok("Rest der Liste unveraendert", neu.Contains(orig.Substring(orig.IndexOf("<MVCI_PDU_API_ROOT>")).Replace("</MVCI_PDU_API_ROOT>", "")));
        Ok("Sicherung", File.ReadAllText(rdf + ".vor-NI8502") == orig);
        Settings s = Core.Load();
        Ok("Einstellungen", s.Termination && s.Millivolt == 12500 && !s.LogFrames);

        string ini = Core.Data + "/NI8502PT.ini";
        File.WriteAllText(ini, File.ReadAllText(ini).Replace("VBatt_mV=12500", "VBatt_mV=0").Replace("Port=CAN1", "Port=CAN2"));
        s = Core.Load();
        Ok("0 mV aus 1.0.0 wird 12500", s.Millivolt == 12500);
        s.LogFrames = true; s.Termination = false; s.Millivolt = 13800;
        Core.Install(s, log);
        s = Core.Load();
        Ok("zweite Installation", !s.Termination && s.LogFrames && s.Millivolt == 13800 && File.ReadAllText(ini).Contains("Port=CAN2"));
        Ok("Eintrag nicht doppelt", File.ReadAllText(rdf).Replace(" />", "/>") == neu);

        Core.Uninstall(false, log);
        Ok("entfernt, Eintrag bleibt", !Core.Registered && !Directory.Exists(Core.Target) && !Directory.Exists(Core.Data) && Core.EntryOk());
        File.WriteAllText(rdf, orig);
        Core.Install(new Settings(), log);
        Core.Uninstall(true, log);
        Ok("entfernt samt Eintrag", !Core.EntryOk() && File.ReadAllText(rdf).Contains("ANDERE_API"));
        File.WriteAllText(rdf, orig.Replace("ANDERE_API", Core.ApiName));
        string vor = File.ReadAllText(rdf);
        Core.Install(new Settings(), log);
        Ok("fremder defekter Eintrag bleibt unangetastet", File.ReadAllText(rdf) == vor);
        File.Delete(rdf);
        Core.Install(new Settings(), log);
        Ok("ohne ODIS trotzdem installiert", Core.Registered);
        Core.Uninstall(false, log);
        if (a.Length > 1 && a[1] == "netz") DriverTest(r, log);
        Console.WriteLine(bad == 0 ? "ALLES OK" : bad + " FEHLER");
        return bad;
    }

    // leerer PC: keine NI-Dateien, keine Visual-C++-Laufzeit
    static void DriverTest(string r, Action<string> log)
    {
        File.Delete(r + "/Win/SysWOW64/nixnet.dll");
        Directory.CreateDirectory(r + "/Win/System32"); Directory.CreateDirectory(r + "/Win/INF");
        var calls = new System.Collections.Generic.List<string>();
        bool runtime = false; int code = 0; string inf = null;
        Driver.FileVersion = delegate { return runtime ? new Version(14, 44) : null; };
        Driver.Run = delegate(string e, string p)
        {
            calls.Add(Path.GetFileName(e) + " " + p);
            if (p.StartsWith("/add-driver"))
            {
                string f = p.Split('"')[1], o = Path.GetDirectoryName(f);
                if (File.Exists(o + "/nixnetusb.sys") && File.Exists(o + "/nixnetusb.cat")) File.Copy(f, inf = r + "/Win/INF/oem7.inf", true);
            }
            else if (e.EndsWith(".exe") && p.StartsWith("/install") && new FileInfo(e).Length < 10000000) throw new Exception("redist");
            return code;
        };
        int max = 0;
        Action<string, int> prog = delegate(string w, int p) { max = Math.Max(max, p); };
        byte[] eula = Driver.Eula(log, prog);
        Ok("Lizenztext", System.Text.Encoding.ASCII.GetString(eula, 0, 5) == "{\\rtf" && max == 100);
        Driver.Install(log, prog);
        Ok("Laufzeit und Treiber angestossen", calls.Count == 3 && calls[0].StartsWith("vc_redist.x64") && calls[1].StartsWith("vc_redist.x86") && calls[2].StartsWith("pnputil") && inf != null);
        int n = 0;
        foreach (string l in File.ReadAllLines("../../driver/dateien.txt"))
        {
            string[] d = l.Split(new[] { ' ' }, 3), t = d.Length == 3 ? d[2].Split('\\') : null;
            if (t == null || t[0] == "Treiber") continue;
            string z = t[0] == "Runtime" ? r + "/Win/" + (t[1] == "x64" ? "System32/" : "SysWOW64/") + t[2] : r + "/PD/National Instruments/NI-XNET/" + (t[1].EndsWith(".enb") ? "firmware/" : "") + t[1];
            using (FileStream f = File.OpenRead(z)) if (NiPaket.Hash(f) == d[0]) n++;
        }
        Ok("42 Dateien am richtigen Ort", n == 42);
        Ok("Arbeitsordner aufgeraeumt", !Directory.Exists(Core.Target + "/download"));
        Core.Install(new Settings(), log);
        Ok("danach laeuft die Bridge-Installation", Core.Registered && Driver.InstalledByUs);

        File.WriteAllText(r + "/Win/System32/nixnet.dll", "fremd"); runtime = true; calls.Clear();
        Driver.Install(log, prog);
        Ok("fremde Datei bleibt, keine Laufzeit doppelt", File.ReadAllText(r + "/Win/System32/nixnet.dll") == "fremd" && calls.Count == 1);
        calls.Clear();
        Core.Uninstall(false, log); Driver.Uninstall(log);
        Ok("Treiber entfernt", !Driver.InstalledByUs && !Core.DriverPresent && !File.Exists(r + "/Win/System32/nixnthm.dll") && calls.Count == 1 && calls[0].Contains("oem7.inf"));
        code = 5;
        Ok("pnputil-Fehler wird gemeldet und aufgeraeumt", Fail(delegate { Driver.Install(log, prog); }).Contains("5") && !Core.DriverPresent && !Driver.InstalledByUs && !Directory.Exists(Core.Target + "/download"));
    }
}
