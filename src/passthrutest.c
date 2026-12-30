// SPDX-License-Identifier: GPL-3.0-only
/* PassThruTest.exe - prueft ein PassThru-Geraet so, wie die VW-D-PDU-API (ODIS) es benutzt.
 * Sendet nur Lesedienste (22, 19 02, 3E) an das Gateway. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include "j2534.h"
#define F(n, ...)                                                                                                                \
  typedef long(__stdcall * t_##n)(__VA_ARGS__);                                                                                  \
  static t_##n n
F(PassThruOpen, void *, ulong_t *);
F(PassThruClose, ulong_t);
F(PassThruConnect, ulong_t, ulong_t, ulong_t, ulong_t, ulong_t *);
F(PassThruDisconnect, ulong_t);
F(PassThruReadMsgs, ulong_t, PASSTHRU_MSG *, ulong_t *, ulong_t);
F(PassThruWriteMsgs, ulong_t, PASSTHRU_MSG *, ulong_t *, ulong_t);
F(PassThruStartMsgFilter, ulong_t, ulong_t, PASSTHRU_MSG *, PASSTHRU_MSG *, PASSTHRU_MSG *, ulong_t *);
F(PassThruReadVersion, ulong_t, char *, char *, char *);
F(PassThruGetLastError, char *);
F(PassThruIoctl, ulong_t, ulong_t, void *, void *);
static ulong_t dev, ch;
static int bad, echos;
static PASSTHRU_MSG m;
static struct {
  unsigned id, n;
  unsigned char d[8];
} ex[64];
static unsigned eh, et;
static FILE *lg;
static void P(const char *f, ...) {
  va_list a;
  char b[600];
  va_start(a, f);
  vsnprintf(b, sizeof b, f, a);
  va_end(a);
  fputs(b, stdout);
  fflush(stdout);
  if (lg) {
    fputs(b, lg);
    fflush(lg);
  }
}
static int ok(const char *w, long r) {
  char e[80] = "";
  if (!r) {
    P("[ OK ]    %s\n", w);
    return 1;
  }
  PassThruGetLastError(e);
  P("[FEHLER]  %s: 0x%02lX %s\n", w, r, e);
  bad++;
  return 0;
}
static int snd(const unsigned char *d, int n) {
  ulong_t k = 1;
  long r;
  memset(&m, 0, sizeof m);
  m.ProtocolID = 5;
  m.DataSize = 12;
  m.Data[2] = 7;
  m.Data[3] = 0x10;
  memset(m.Data + 4, 0x55, 8);
  memcpy(m.Data + 4, d, n);
  ex[et % 64].id = 0x710;
  ex[et % 64].n = 8;
  memcpy(ex[et % 64].d, m.Data + 4, 8);
  et++;
  r = PassThruWriteMsgs(ch, &m, &k, 0);
  if (r) ok("Senden", r);
  return !r;
}
/* ein Frame von 0x77A, Echos streng wie die VW-Schicht pruefen */
static int frm(unsigned char *d, DWORD ms) {
  DWORD t0 = GetTickCount();
  for (;;) {
    ulong_t k = 1;
    long r;
    memset(&m, 0, sizeof m);
    r = PassThruReadMsgs(ch, &m, &k, 0);
    if (r == 0) {
      unsigned id = m.Data[0] << 24 | m.Data[1] << 16 | m.Data[2] << 8 | m.Data[3];
      if (m.RxStatus & 1) {
        if (eh == et || ex[eh % 64].id != id || m.DataSize != ex[eh % 64].n + 4 ||
            memcmp(ex[eh % 64].d, m.Data + 4, ex[eh % 64].n)) {
          P("[FEHLER]  Sendebestaetigung passt nicht\n");
          bad++;
        } else echos++;
        eh++;
        continue;
      }
      if (id == 0x77A && !(m.RxStatus & 0x100)) {
        memcpy(d, m.Data + 4, 8);
        return 1;
      }
      continue;
    }
    if (r != 0x10) {
      ok("Lesen", r);
      return 0;
    }
    if (GetTickCount() - t0 > ms) return 0;
    Sleep(1);
  }
}
static int req(const unsigned char *q, int n, unsigned char *o, int mx) {
  unsigned char f[8], b[8];
  int len, pos, sn = 1;
  b[0] = n;
  memcpy(b + 1, q, n);
  if (!snd(b, n + 1)) return -1;
  for (;;) {
    if (!frm(f, 2000)) return 0;
    if ((f[0] >> 4) == 0) {
      len = f[0] & 15;
      if (len > 7) continue;
      memcpy(o, f + 1, len);
      if (len >= 3 && o[0] == 0x7F && o[2] == 0x78) continue;
      return len;
    }
    if ((f[0] >> 4) == 1) break;
  }
  len = (f[0] & 15) << 8 | f[1];
  if (len > mx) return 0;
  memcpy(o, f + 2, 6);
  pos = 6;
  {
    unsigned char fc[3] = {0x30, 0, 0};
    if (!snd(fc, 3)) return -1;
  }
  while (pos < len) {
    int k;
    if (!frm(f, 1500)) return 0;
    if ((f[0] >> 4) != 2) continue;
    if ((f[0] & 15) != (sn & 15)) {
      P("[FEHLER]  Reihenfolge\n");
      bad++;
      return 0;
    }
    k = len - pos > 7 ? 7 : len - pos;
    memcpy(o + pos, f + 1, k);
    pos += k;
    sn++;
  }
  return len;
}
static void did(int id, const char *n) {
  unsigned char q[3] = {0x22, id >> 8, id}, o[4096];
  int l = req(q, 3, o, 4096), i;
  if (l > 3 && o[0] == 0x62) {
    P("  %-16s ", n);
    for (i = 3; i < l; i++)
      if (o[i] >= 32 && o[i] < 127) P("%c", o[i]);
    P("\n");
  } else if (l >= 3 && o[0] == 0x7F) P("  %-16s (NRC %02X)\n", n, o[2]);
  else {
    P("[FEHLER]  %s: keine Antwort\n", n);
    bad++;
  }
}
int main(int c, char **v) {
  HKEY k, s;
  char lib[260] = "", fw[80], dl[80], ap[80], nm[260];
  DWORD i, n, rounds = 1;
  HMODULE h;
  SCONFIG cf[4] = {{1, 500000}, {0x17, 80}, {0x18, 15}, {3, 1}};
  SCONFIG_LIST cl = {4, cf};
  PASSTHRU_MSG *a = calloc(1, sizeof *a), *b = calloc(1, sizeof *b);
  ulong_t f, x = 0;
  long r;
  SPARAM sp = {0x4C, 9, 9};
  SPARAM_LIST sl = {1, &sp};
  int j, pause = 1;
  for (j = 1; j < c; j++) {
    if (!strcmp(v[j], "-dll") && j + 1 < c) strcpy(lib, v[++j]);
    else if (!strcmp(v[j], "-dauer") && j + 1 < c) rounds = atoi(v[++j]);
    else if (!strcmp(v[j], "-still")) pause = 0;
    else if (!strcmp(v[j], "-log") && j + 1 < c) lg = fopen(v[++j], "w");
  }
  P("=== PassThru-Test NI USB-8502 (Ablauf wie ODIS) ===\n");
  if (!lib[0]) {
    if (!RegOpenKeyExA(HKEY_LOCAL_MACHINE, "Software\\PassThruSupport.04.04", 0, KEY_READ | KEY_WOW64_32KEY, &k)) {
      for (i = 0; n = sizeof nm, !RegEnumKeyExA(k, i, nm, &n, 0, 0, 0, 0); i++) {
        char vn[80] = "", na[80] = "", l2[260] = "";
        if (RegOpenKeyExA(k, nm, 0, KEY_READ | KEY_WOW64_32KEY, &s)) continue;
        n = 79;
        RegQueryValueExA(s, "Vendor", 0, 0, (BYTE *)vn, &n);
        n = 79;
        RegQueryValueExA(s, "Name", 0, 0, (BYTE *)na, &n);
        n = 259;
        RegQueryValueExA(s, "FunctionLibrary", 0, 0, (BYTE *)l2, &n);
        RegCloseKey(s);
        P("  registriert: %s / %s\n", vn, na);
        if (strstr(l2, "NI8502PT.dll")) strcpy(lib, l2);
      }
      RegCloseKey(k);
    }
  }
  if (!lib[0]) {
    P("[FEHLER]  NI8502PT.dll ist nicht registriert\n");
    bad++;
    goto end;
  }
  h = LoadLibraryA(lib);
  if (!h) {
    P("[FEHLER]  %s laesst sich nicht laden (%lu)\n", lib, GetLastError());
    bad++;
    goto end;
  }
#define G(n)                                                                                                                     \
  if (!(n = (t_##n)(void *)GetProcAddress(h, #n))) {                                                                             \
    P("[FEHLER]  " #n " fehlt\n");                                                                                               \
    bad++;                                                                                                                       \
    goto end;                                                                                                                    \
  }
  G(PassThruOpen)
  G(PassThruClose) G(PassThruConnect) G(PassThruDisconnect) G(PassThruReadMsgs) G(PassThruWriteMsgs) G(PassThruStartMsgFilter)
      G(PassThruReadVersion) G(PassThruGetLastError) G(PassThruIoctl) P("[ OK ]    %s geladen\n", lib);
  if (!ok("Geraet oeffnen", PassThruOpen("", &dev))) goto end;
  ok("Version", PassThruReadVersion(dev, fw, dl, ap));
  P("  %s, DLL %s, API %s\n", fw, dl, ap);
  r = PassThruIoctl(dev, 3, 0, &x);
  if (r) P("  Bordspannung: nicht messbar\n");
  else P("  Bordspannung: %lu mV (fest eingetragen, nicht gemessen)\n", x);
  {
    ulong_t pin = 1, y = 0;
    r = PassThruIoctl(dev, 0x800E, &pin, &y);
    if (!r && y > 8000 && x > 8000) P("[ OK ]    ODIS sieht Klemme 30 und Klemme 15 (Zuendung ein)\n");
    else {
      P("[FEHLER]  ODIS bekommt keine Spannung und bricht den Diagnoseeinstieg ab: VBatt_mV in den Einstellungen setzen\n");
      bad++;
    }
  }
  r = PassThruIoctl(dev, 0x800C, 0, &sl);
  if (r || sp.Supported) {
    P("[FEHLER]  Geraeteinfo\n");
    bad++;
  }
  if (!ok("CAN 500 kbit/s verbinden", PassThruConnect(dev, 5, 0x800, 500000, &ch))) goto cl;
  a->ProtocolID = b->ProtocolID = 5;
  a->DataSize = b->DataSize = 4;
  ok("Filter 11 Bit", PassThruStartMsgFilter(ch, 1, a, b, 0, &f));
  a->TxFlags = b->TxFlags = 0x100;
  ok("Filter 29 Bit", PassThruStartMsgFilter(ch, 1, a, b, 0, &f));
  ok("CAN-Parameter", PassThruIoctl(ch, 2, &cl, 0));
  P("\nGateway:\n");
  did(0xF187, "Teilenummer");
  if (bad) goto di;
  did(0xF189, "Software-Stand");
  did(0xF197, "Systemname");
  did(0xF19E, "ASAM-Datensatz");
  {
    unsigned char q[3] = {0x19, 2, 0x0D}, o[4096];
    int l = req(q, 3, o, 4096);
    if (l >= 3 && o[0] == 0x59) P("  Fehlerspeicher   %d Eintraege\n", (l - 3) / 4);
    else P("  Fehlerspeicher   nicht lesbar\n");
  }
  if (rounds > 1) {
    DWORD t0 = GetTickCount();
    unsigned g = 0, w;
    for (w = 0; w < rounds; w++) {
      unsigned char q[3] = {0x22, 0xF1, 0x87}, o[600];
      int l = req(q, 3, o, 600);
      if (l > 3 && o[0] == 0x62) g++;
    }
    P("  Dauertest        %u von %lu Anfragen beantwortet, %lu ms\n", g, rounds, GetTickCount() - t0);
    if (g != rounds) bad++;
  }
  P("  Bestaetigungen   %d von %u Sendungen\n", echos, et);
  if ((unsigned)echos != et) bad++;
di:
  ok("Trennen", PassThruDisconnect(ch));
cl:
  ok("Schliessen", PassThruClose(dev));
end:
  P("\n%s\n", bad ? "ERGEBNIS: FEHLER" : "ERGEBNIS: ALLES OK");
  if (pause) {
    P("Enter zum Schliessen");
    getchar();
  }
  return bad;
}
