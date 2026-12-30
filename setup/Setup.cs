// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("NI USB-8502 ODIS Bridge Setup")]
[assembly: AssemblyProduct("NI USB-8502 ODIS Bridge")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace Ni8502Setup
{
    public class MainForm : Form
    {
        static readonly Color Good = Color.FromArgb(16, 124, 16), Bad = Color.FromArgb(196, 43, 28), Accent = Color.FromArgb(20, 84, 140);
        readonly Label[] state = new Label[3];
        readonly RadioButton bench = new RadioButton(), car = new RadioButton();
        readonly NumericUpDown volt = new NumericUpDown();
        readonly CheckBox frames = new CheckBox();
        readonly Button install = new Button(), test = new Button(), remove = new Button();
        readonly TextBox log = new TextBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label step = new Label();
        bool busy;

        static string T(string de, string en) { return Core.T(de, en); }

        public MainForm()
        {
            Text = "NI USB-8502 ODIS Bridge " + Core.Version;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.White;
            ClientSize = new Size(640, 640);
            MinimumSize = new Size(600, 600);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(20, 14, 20, 16) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(grid);

            Add(grid, new Label { Text = "NI USB-8502 → ODIS", Font = new Font("Segoe UI Semibold", 17f), ForeColor = Accent, AutoSize = true });
            Add(grid, new Label { Text = T("J2534-Brücke über NI-XNET. Inoffizielles Projekt, kein NI- oder VW-Produkt.", "J2534 bridge on top of NI-XNET. Unofficial, not an NI or VW product."), ForeColor = Color.DimGray, AutoSize = true, Margin = new Padding(3, 0, 3, 10) });
            for (int i = 0; i < 3; i++) Add(grid, state[i] = new Label { AutoSize = true, Margin = new Padding(3, 2, 3, 2) });

            Add(grid, Head(T("Einstellungen", "Settings")));
            bench.Text = T("Tischaufbau: Abschlusswiderstand 120 Ω im USB-8502 ein", "Bench: 120 Ω termination inside the USB-8502 on");
            car.Text = T("Fahrzeug: Abschlusswiderstand aus", "Vehicle: termination off");
            bench.AutoSize = car.AutoSize = frames.AutoSize = true;
            Add(grid, bench);
            Add(grid, car);
            var v = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            volt.DecimalPlaces = 1; volt.Increment = 0.1m; volt.Minimum = 9; volt.Maximum = 16; volt.Width = 64;
            v.Controls.Add(volt);
            v.Controls.Add(new Label { Text = T("V an ODIS melden (fester Wert, wird NICHT gemessen)", "V reported to ODIS (fixed value, NOT measured)"), AutoSize = true, Margin = new Padding(3, 5, 3, 0) });
            Add(grid, v);
            frames.Text = T("Jede Botschaft protokollieren (nur zur Fehlersuche)", "Log every frame (troubleshooting only)");
            Add(grid, frames);

            var b = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 8) };
            Button(b, install, T("Installieren", "Install"), true);
            Button(b, test, T("Gateway testen", "Test gateway"), false);
            Button(b, remove, T("Entfernen", "Uninstall"), false);
            Add(grid, b);

            bar.Dock = DockStyle.Fill; bar.Height = 10; bar.Visible = false;
            step.AutoSize = true; step.Visible = false; step.ForeColor = Color.DimGray;
            Add(grid, step);
            Add(grid, bar);

            log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical; log.Dock = DockStyle.Fill;
            log.BackColor = Color.FromArgb(246, 248, 250); log.BorderStyle = BorderStyle.FixedSingle; log.Font = new Font("Consolas", 9f);
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.Controls.Add(log);

            install.Click += delegate { DoInstall(); };
            test.Click += delegate { DoTest(); };
            remove.Click += delegate { DoRemove(); };
            Activated += delegate { if (!busy) RefreshState(); };
            FormClosing += delegate(object s, FormClosingEventArgs e) { if (busy) e.Cancel = true; };

            Settings c = Core.Load();
            if (Core.HasIni) { bench.Checked = c.Termination; car.Checked = !c.Termination; }   // sonst muss der Benutzer waehlen
            volt.Value = Math.Max(volt.Minimum, Math.Min(volt.Maximum, c.Millivolt / 1000m));
            frames.Checked = c.LogFrames;
            RefreshState();
            ActiveControl = install;
        }

        static void Add(TableLayoutPanel g, Control c) { g.RowStyles.Add(new RowStyle(SizeType.AutoSize)); g.Controls.Add(c); }
        static Label Head(string t) { return new Label { Text = t, Font = new Font("Segoe UI Semibold", 10.5f), AutoSize = true, Margin = new Padding(3, 12, 3, 4) }; }
        static void Button(Control p, Button b, string t, bool main)
        {
            b.Text = t; b.AutoSize = true; b.MinimumSize = new Size(130, 34); b.FlatStyle = FlatStyle.Flat; b.Margin = new Padding(3, 3, 7, 3);
            b.BackColor = main ? Accent : Color.White; b.ForeColor = main ? Color.White : Color.Black; b.FlatAppearance.BorderColor = main ? Accent : Color.Silver;
            p.Controls.Add(b);
        }
        void SetState(int i, bool ok, string good, string bad) { state[i].Text = (ok ? "✔  " : "✖  ") + (ok ? good : bad); state[i].ForeColor = ok ? Good : Bad; }
        void RefreshState()
        {
            bool reg = Core.Registered;
            SetState(0, Core.DriverPresent, T("NI-XNET-Treiber vorhanden", "NI-XNET driver present"), T("NI-XNET-Treiber fehlt (wird beim Installieren von NI geholt)", "NI-XNET driver missing (fetched from NI during installation)"));
            SetState(1, reg, T("Brücke installiert", "Bridge installed"), T("Brücke nicht installiert", "Bridge not installed"));
            SetState(2, Core.EntryOk(), T("ODIS-E findet die VW-D-PDU-API", "ODIS-E can find the VW D-PDU API"), T("ODIS-Eintrag " + Core.ApiName + " fehlt (wird beim Installieren ergänzt)", "ODIS entry " + Core.ApiName + " missing (added during installation)"));
            install.Text = reg && Core.DriverPresent ? T("Übernehmen", "Apply") : T("Installieren", "Install");
            test.Enabled = reg && Core.DriverPresent;
            remove.Enabled = reg || Driver.InstalledByUs;
        }
        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), s); return; }
            log.AppendText(s + "\r\n");
        }
        void Progress(string what, int percent)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string, int>(Progress), what, percent); return; }
            step.Visible = bar.Visible = busy;
            step.Text = what + "  " + percent + " %";
            bar.Value = Math.Max(0, Math.Min(100, percent));
        }
        // Arbeit im Hintergrund, damit das Fenster bedienbar bleibt
        void Run(Action a)
        {
            log.Clear();
            busy = true;
            install.Enabled = test.Enabled = remove.Enabled = bench.Enabled = car.Enabled = volt.Enabled = frames.Enabled = false;
            var t = new Thread(delegate()
            {
                try { a(); }
                catch (Exception e) { Log(T("[FEHLER]  ", "[ERROR]   ") + e.Message); }
                BeginInvoke(new Action(delegate
                {
                    busy = false;
                    step.Visible = bar.Visible = false;
                    install.Enabled = bench.Enabled = car.Enabled = volt.Enabled = frames.Enabled = true;
                    RefreshState();
                }));
            });
            t.IsBackground = true;
            t.Start();
        }
        bool AcceptEula(byte[] rtf)
        {
            using (var f = new Form { Text = T("Lizenzvertrag von National Instruments", "National Instruments license agreement"), Font = Font, ClientSize = new Size(780, 640), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, ShowInTaskbar = false })
            {
                var box = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.White, BorderStyle = BorderStyle.None };
                using (var m = new MemoryStream(rtf)) box.LoadFile(m, RichTextBoxStreamType.RichText);
                var p = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
                Button no = new Button { DialogResult = DialogResult.Cancel }, yes = new Button { DialogResult = DialogResult.OK };
                Button(p, no, T("Ablehnen", "Decline"), false);
                Button(p, yes, T("Akzeptieren", "Accept"), true);
                f.Controls.Add(box);
                f.Controls.Add(p);
                f.CancelButton = no;
                return f.ShowDialog(this) == DialogResult.OK;
            }
        }
        void DoInstall()
        {
            if (!bench.Checked && !car.Checked) { MessageBox.Show(this, T("Bitte zuerst Tischaufbau oder Fahrzeug wählen.", "Please choose bench or vehicle first."), Text); return; }
            bool driver = !Core.DriverPresent;
            if (driver && MessageBox.Show(this, T(
                "Der NI-XNET-Treiber fehlt.\n\nDas Setup lädt ihn direkt von National Instruments (rund 245 MB, bei fehlender Visual-C++-Laufzeit 285 MB) und behält davon nur 49 MB. Es werden keine NI-Programme und keine NI-Dienste installiert.\n\nFortfahren?",
                "The NI-XNET driver is missing.\n\nThe setup downloads it directly from National Instruments (about 245 MB, or 285 MB if the Visual C++ runtime is missing) and keeps only 49 MB. No NI applications and no NI services are installed.\n\nContinue?"),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            var s = new Settings { Termination = bench.Checked, Millivolt = (int)(volt.Value * 1000), LogFrames = frames.Checked };
            Run(delegate
            {
                Core.CheckOdis();
                if (driver)
                {
                    byte[] rtf = Driver.Eula(Log, Progress);
                    if (!(bool)Invoke(new Func<bool>(delegate { return AcceptEula(rtf); }))) { Log(T("Lizenz abgelehnt. Es wurde nichts installiert.", "License declined. Nothing was installed.")); return; }
                    Driver.Install(Log, Progress);
                }
                Core.Install(s, Log);
                Log("");
                if (driver) Log(T("USB-8502 anstecken, falls noch nicht geschehen, und \"Gateway testen\" klicken.", "Plug in the USB-8502 if you have not done so yet and click \"Test gateway\"."));
                Log(T("Fertig. In ODIS als Interface \"J2534 PassThru-Interface\" und dann \"NI USB-8502\" wählen.", "Done. In ODIS choose \"J2534 PassThru\" as interface, then \"NI USB-8502\"."));
            });
        }
        void DoRemove()
        {
            if (MessageBox.Show(this, T("Brücke entfernen?", "Remove the bridge?"), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            bool entry = Core.EntryAddedByUs && MessageBox.Show(this, T("Auch den ergänzten ODIS-Eintrag " + Core.ApiName + " entfernen?\n\nAndere Interfaces in ODIS-E brauchen ihn. Im Zweifel: Nein.",
                "Also remove the added ODIS entry " + Core.ApiName + "?\n\nOther interfaces in ODIS-E need it. If in doubt: No."), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            bool driver = Driver.InstalledByUs && MessageBox.Show(this, T("Auch den NI-Treiber entfernen, den dieses Projekt installiert hat?", "Also remove the NI driver that this project installed?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            Run(delegate { Core.Uninstall(entry, Log); if (driver) Driver.Uninstall(Log); });
        }
        void DoTest()
        {
            Run(delegate
            {
                Core.CheckOdis();
                var i = new ProcessStartInfo(Core.TestPath, "-still -dauer 100") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (Process p = Process.Start(i))
                {
                    string l;
                    while ((l = p.StandardOutput.ReadLine()) != null) Log(l);
                    p.WaitForExit();
                }
            });
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!Environment.Is64BitOperatingSystem) { MessageBox.Show(T("Es wird ein 64-Bit-Windows benötigt.", "64-bit Windows is required.")); return; }
            Application.Run(new MainForm());
        }
    }
}
