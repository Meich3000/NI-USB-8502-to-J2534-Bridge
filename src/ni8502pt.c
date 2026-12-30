// SPDX-License-Identifier: GPL-3.0-only
/* NI8502PT.dll - SAE J2534 (04.04) PassThru-Schicht fuer NI USB-8502 ueber NI-XNET
 *
 * Unterstuetzt wird Protokoll CAN (5). ISO-TP und TP 2.0 rechnet die VW-D-PDU-API selbst.
 * nixnet.dll (32 Bit) exportiert cdecl, die PassThru-Funktionen sind stdcall. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>
#include "j2534.h"

#define API __declspec(dllexport) long __stdcall
#define DLL_VERSION "1.1.0"
#define DEV_ID 1UL
#define CH_ID 1UL

/* ---- NI-XNET ---- */
typedef unsigned long nxref; typedef int nxst;
#pragma pack(push, 1)
typedef struct { unsigned __int64 ts; unsigned id; unsigned char type, flags, info, len, data[8]; } nxframe;
#pragma pack(pop)
typedef nxst (__cdecl *f_create)(const char*, const char*, const char*, const char*, unsigned, nxref*);
typedef nxst (__cdecl *f_clear)(nxref);
typedef nxst (__cdecl *f_start)(nxref, unsigned);
typedef nxst (__cdecl *f_setprop)(nxref, unsigned, unsigned, void*);
typedef nxst (__cdecl *f_read)(nxref, void*, unsigned, double, unsigned*);
typedef nxst (__cdecl *f_write)(nxref, void*, unsigned, double);
typedef nxst (__cdecl *f_state)(nxref, unsigned, unsigned, void*, int*);
typedef void (__cdecl *f_str)(nxst, unsigned, char*);
static f_create p_create; static f_clear p_clear; static f_start p_start; static f_setprop p_setprop;
static f_read p_read; static f_write p_write; static f_state p_state; static f_str p_str;
#define NX_IN_STREAM 6
#define NX_OUT_STREAM 9
#define NX_BAUD64 0x09100016u
#define NX_TERM 0x00100025u
#define NX_ECHO_TX 0x02100010u
#define NX_STATE_CAN 0x00130010u
#define NX_EXT 0x20000000u
#define NX_FLAG_ECHO 0x80

/* ---- Zustand ---- */
#define RXN 4096
#define TXN 256
#define MAXF 10
typedef struct { unsigned id; int ext; unsigned len; unsigned char d[8]; ulong_t ts, rxs; } rxm;
typedef struct { unsigned id; int ext; unsigned len; unsigned char d[8]; } txm;
typedef struct { int used; ulong_t type, ext, n; unsigned char mask[12], pat[12]; } filt;
static CRITICAL_SECTION cs;
static int g_open, g_conn;
static nxref s_in, s_out; static int have_in, have_out;
static ulong_t c_flags, c_baud, c_sp, c_sjw, c_loop;
static filt flt[MAXF];
static rxm rx[RXN]; static unsigned rx_h, rx_t; static int rx_lost;
static txm tx[TXN]; static unsigned tx_h, tx_t; static DWORD tx_since;
static unsigned char rbuf[24 * 256];
static char g_err[80] = "kein Fehler";
static char o_port[32] = "CAN1", dir_data[MAX_PATH];
static int o_term, o_vbatt, o_txto = 1000, o_log = 1;
static FILE *lf;

static void logf_(int lvl, const char *fmt, ...) {
  SYSTEMTIME t; va_list a;
  if (!lf || lvl > o_log) return;
  GetLocalTime(&t);
  fprintf(lf, "%02d:%02d:%02d.%03d ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
  va_start(a, fmt); vfprintf(lf, fmt, a); va_end(a);
  fputc('\n', lf); fflush(lf);
}
static long fail(long code, const char *fmt, ...) {
  va_list a; va_start(a, fmt); _vsnprintf(g_err, sizeof g_err - 1, fmt, a); va_end(a);
  g_err[sizeof g_err - 1] = 0;
  { static char last[80]; static DWORD t; DWORD n = GetTickCount();   /* Wiederholungen hoechstens einmal pro Sekunde */
    if (strcmp(last, g_err) || n - t > 1000) { logf_(1, "  -> Fehler 0x%02lX: %s", code, g_err); strcpy(last, g_err); t = n; } }
  return code;
}
static const char *nxs(nxst s) {
  static char b[2048]; char *p;
  b[0] = 0; if (p_str) p_str(s, sizeof b, b);
  b[sizeof b - 1] = 0;
  for (p = b; *p; p++) if (*p == '\n' || *p == '\r') *p = ' ';
  return b;
}
static void hex(char *o, const unsigned char *d, unsigned n) { unsigned i; *o = 0; for (i = 0; i < n; i++) o += sprintf(o, "%02X ", d[i]); }
static void logframe(const char *w, unsigned id, int ext, unsigned len, const unsigned char *d) {
  char h[40]; if (o_log < 2 || !lf) return;
  hex(h, d, len); logf_(2, "%s %0*X [%u] %s", w, ext ? 8 : 3, id, len, h);
}

static void load_config(void) {
  char ini[MAX_PATH], b[MAX_PATH]; DWORD n = GetEnvironmentVariableA("ProgramData", b, sizeof b);
  WIN32_FILE_ATTRIBUTE_DATA fa;
  if (!n || n >= sizeof b - 40) strcpy(b, "C:\\ProgramData");
  sprintf(dir_data, "%s\\NI8502-PassThru", b);
  CreateDirectoryA(dir_data, NULL);
  _snprintf(ini, sizeof ini, "%s\\NI8502PT.ini", dir_data);
  GetPrivateProfileStringA("NI8502", "Port", "CAN1", o_port, sizeof o_port, ini);
  o_term  = GetPrivateProfileIntA("NI8502", "Terminierung", 0, ini) != 0;
  o_vbatt = GetPrivateProfileIntA("NI8502", "VBatt_mV", 12500, ini);
  o_txto  = GetPrivateProfileIntA("NI8502", "SendeTimeout_ms", 1000, ini);
  o_log   = GetPrivateProfileIntA("NI8502", "LogLevel", 1, ini);
  if (o_txto < 100 || o_txto > 10000) o_txto = 1000;
  if (o_log > 0 && !lf) {
    char p[MAX_PATH], q[MAX_PATH];
    _snprintf(p, sizeof p, "%s\\NI8502PT.log", dir_data); _snprintf(q, sizeof q, "%s\\NI8502PT.alt.log", dir_data);
    if (GetFileAttributesExA(p, GetFileExInfoStandard, &fa) && (fa.nFileSizeHigh || fa.nFileSizeLow > 5000000)) MoveFileExA(p, q, MOVEFILE_REPLACE_EXISTING);
    lf = fopen(p, "a");
  }
}

static int load_nx(void) {
  static HMODULE h;
  if (p_state) return 1;
  if (!h) h = LoadLibraryA("nixnet.dll");
  if (!h) return 0;
  p_create = (f_create)(void*)GetProcAddress(h, "nxCreateSession"); p_clear = (f_clear)(void*)GetProcAddress(h, "nxClear");
  p_start = (f_start)(void*)GetProcAddress(h, "nxStart"); p_setprop = (f_setprop)(void*)GetProcAddress(h, "nxSetProperty");
  p_read = (f_read)(void*)GetProcAddress(h, "nxReadFrame"); p_write = (f_write)(void*)GetProcAddress(h, "nxWriteFrame");
  p_str = (f_str)(void*)GetProcAddress(h, "nxStatusToString");
  if (!p_create || !p_clear || !p_start || !p_setprop || !p_read || !p_write || !p_str) return 0;
  p_state = (f_state)(void*)GetProcAddress(h, "nxReadState");
  return p_state != NULL;
}

/* ---- Bus ---- */
static void bus_stop(void) {
  if (have_out) { p_clear(s_out); have_out = 0; }
  if (have_in) { p_clear(s_in); have_in = 0; }
}
static nxst bus_start(void) {
  nxst r; unsigned __int64 b = c_baud; unsigned t = o_term ? 1 : 0; unsigned char on = 1;
  if ((r = p_create(":memory:", "", "", o_port, NX_IN_STREAM, &s_in)) < 0) return r;
  have_in = 1;
  if ((r = p_create(":memory:", "", "", o_port, NX_OUT_STREAM, &s_out)) < 0) goto bad;
  have_out = 1;
  if ((r = p_setprop(s_in, NX_BAUD64, 8, &b)) < 0 || (r = p_setprop(s_out, NX_BAUD64, 8, &b)) < 0) goto bad;
  if ((r = p_setprop(s_in, NX_TERM, 4, &t)) < 0 || (r = p_setprop(s_out, NX_TERM, 4, &t)) < 0) goto bad;
  if ((r = p_setprop(s_in, NX_ECHO_TX, 1, &on)) < 0) goto bad;
  if ((r = p_start(s_in, 0)) < 0) goto bad;
  return 0;
bad:
  bus_stop(); return r;
}
static void rx_push(unsigned id, int ext, unsigned len, const unsigned char *d, ulong_t ts, ulong_t rxs) {
  rxm *m;
  if (rx_t - rx_h >= RXN) {   /* Sendebestaetigungen haben Vorrang vor fremden Botschaften */
    if (!rx_lost) logf_(1, "Empfangspuffer uebergelaufen");
    rx_lost = 1;
    if (!(rxs & TX_MSG_TYPE)) return;
    rx_h++;
  }
  m = &rx[rx_t++ % RXN];
  m->id = id; m->ext = ext; m->len = len; memcpy(m->d, d, 8); m->ts = ts; m->rxs = rxs | (ext ? CAN_29BIT_ID : 0);
}
static int passes(unsigned id, int ext, unsigned len, const unsigned char *d) {
  unsigned char b[12]; int i, ok = 0; ulong_t k;
  b[0] = id >> 24; b[1] = id >> 16; b[2] = id >> 8; b[3] = id; memcpy(b + 4, d, 8);
  for (i = 0; i < MAXF; i++) {
    filt *f = &flt[i];
    if (!f->used || (f->ext != 0) != (ext != 0) || f->n > len + 4) continue;
    for (k = 0; k < f->n; k++) if ((b[k] & f->mask[k]) != (f->pat[k] & f->mask[k])) break;
    if (k < f->n) continue;
    if (f->type == BLOCK_FILTER) return 0;
    ok = 1;
  }
  return ok;
}
static ulong_t now_us(void) { FILETIME f; ULARGE_INTEGER u; GetSystemTimeAsFileTime(&f); u.LowPart = f.dwLowDateTime; u.HighPart = f.dwHighDateTime; return (ulong_t)(u.QuadPart / 10); }
/* Rueckmeldung zur vordersten Sendebotschaft in den Empfang stellen */
#define ABORTED 0x80000000UL   /* nur intern, fuer das Protokoll */
static void tx_done(ulong_t ts, ulong_t mark) {
  txm *m = &tx[tx_h++ % TXN];
  if (c_loop) rx_push(m->id, m->ext, m->len, m->d, ts, TX_MSG_TYPE | mark);
  tx_since = GetTickCount();
}
/* Offene Botschaften nicht spaeter ueberraschend senden, wenn wieder ein Teilnehmer da ist.
 * Die Rueckmeldung kommt trotzdem, weil die Anwendung sie in Sendereihenfolge erwartet;
 * die fehlende Antwort des Steuergeraets meldet sie dann als Timeout. */
static void tx_abort(void) { ulong_t t = now_us(); while (tx_h != tx_t) tx_done(t, ABORTED); }

static nxst pump(void) {
  unsigned got = 0, o; nxst r = 0; int rounds;
  for (rounds = 0; rounds < 8; rounds++) {
    r = p_read(s_in, rbuf, sizeof rbuf, 0.0, &got);
    if (r < 0) { logf_(1, "nxReadFrame 0x%08X %s", (unsigned)r, nxs(r)); break; }
    for (o = 0; o + 24 <= got; o += 24) {
      nxframe *f = (nxframe*)(rbuf + o); unsigned id = f->id & 0x1FFFFFFF; int ext = (f->id & NX_EXT) != 0;
      ulong_t ts = (ulong_t)(f->ts / 10); unsigned len = f->len > 8 ? 8 : f->len;
      if (f->type != 0x00 && f->type != 0x08) continue;
      if (f->flags & NX_FLAG_ECHO) {
        txm *m = &tx[tx_h % TXN];
        if (tx_h == tx_t) { logf_(1, "Echo ohne offene Sendung %X", id); continue; }
        if (m->id != id || m->ext != ext || m->len != len || memcmp(m->d, f->data, len)) logf_(1, "Echo passt nicht: %X statt %X", id, m->id);
        tx_done(ts, 0);
      } else {
        if (passes(id, ext, len, f->data)) rx_push(id, ext, len, f->data, ts, 0);
      }
    }
    if (got < sizeof rbuf) break;
  }
  if (tx_h != tx_t && GetTickCount() - tx_since > (DWORD)o_txto) {
    unsigned v = 0; int fl = 0; p_state(s_in, NX_STATE_CAN, 4, &v, &fl);
    logf_(1, "Keine Sendebestaetigung nach %d ms, %u Botschaft(en) verworfen (Buszustand %u, letzter Fehler %u, TEC %u, REC %u)",
      o_txto, tx_t - tx_h, v & 15, (v >> 8) & 15, (v >> 16) & 255, (v >> 24) & 255);
    tx_abort(); bus_stop(); r = bus_start();
    if (r < 0) logf_(1, "Neustart des Busses fehlgeschlagen 0x%08X %s", (unsigned)r, nxs(r));
  } else if (r < 0) {
    tx_abort(); bus_stop(); r = bus_start();
    logf_(1, "Bus neu gestartet: 0x%08X", (unsigned)r);
  }
  return r;
}
static long bus_ok(void) {
  if (have_in && have_out) return 0;
  if (bus_start() < 0) return fail(ERR_DEVICE_NOT_CONNECTED, "NI USB-8502 nicht erreichbar");
  return 0;
}
static void drop_all(void) { rx_h = rx_t = 0; rx_lost = 0; tx_h = tx_t = 0; memset(flt, 0, sizeof flt); }

#define ENTER EnterCriticalSection(&cs)
#define RET(x) do { long r_ = (x); LeaveCriticalSection(&cs); return r_; } while (0)
#define CHKCH if (!g_conn || ch != CH_ID) RET(fail(ERR_INVALID_CHANNEL_ID, "Kanal %lu ist nicht offen", ch))

/* ---- PassThru-Funktionen ---- */
API PassThruOpen(void *name, ulong_t *dev) {
  nxref t; nxst r;
  ENTER; load_config();
  logf_(1, "==== PassThruOpen, NI8502PT " DLL_VERSION ", Port %s, Terminierung %s, Spannung fest %d mV", o_port, o_term ? "ein" : "aus", o_vbatt);
  (void)name;
  if (!dev) RET(fail(ERR_NULL_PARAMETER, "pDeviceID fehlt"));
  if (g_open) RET(fail(ERR_DEVICE_IN_USE, "Geraet ist schon geoeffnet"));
  if (!load_nx()) RET(fail(ERR_DEVICE_NOT_CONNECTED, "nixnet.dll (32 Bit) fehlt oder ist unvollstaendig"));
  if ((r = p_create(":memory:", "", "", o_port, NX_IN_STREAM, &t)) < 0) {
    logf_(1, "nxCreateSession 0x%08X %s", (unsigned)r, nxs(r));
    RET(fail(ERR_DEVICE_NOT_CONNECTED, "NI USB-8502 (%s) nicht angesteckt oder belegt", o_port));
  }
  p_clear(t);
  g_open = 1; *dev = DEV_ID;
  RET(STATUS_NOERROR);
}
static void do_disconnect(void) { bus_stop(); drop_all(); g_conn = 0; }
API PassThruClose(ulong_t dev) {
  ENTER; logf_(1, "PassThruClose");
  if (!g_open || dev != DEV_ID) RET(fail(ERR_INVALID_DEVICE_ID, "Geraet ist nicht offen"));
  if (g_conn) do_disconnect();
  g_open = 0; RET(STATUS_NOERROR);
}
API PassThruConnect(ulong_t dev, ulong_t proto, ulong_t flags, ulong_t baud, ulong_t *ch) {
  nxst r;
  ENTER; logf_(1, "PassThruConnect Protokoll %lu Flags 0x%lX Baud %lu", proto, flags, baud);
  if (!g_open || dev != DEV_ID) RET(fail(ERR_INVALID_DEVICE_ID, "Geraet ist nicht offen"));
  if (!ch) RET(fail(ERR_NULL_PARAMETER, "pChannelID fehlt"));
  if (proto != PROTO_CAN) RET(fail(ERR_INVALID_PROTOCOL_ID, "Protokoll %lu nicht unterstuetzt, nur CAN", proto));
  if (flags & ~(ulong_t)(CAN_29BIT_ID | CAN_ID_BOTH)) RET(fail(ERR_INVALID_FLAGS, "Flags 0x%lX nicht unterstuetzt", flags));
  if (g_conn) RET(fail(ERR_CHANNEL_IN_USE, "CAN-Kanal ist schon offen"));
  if (baud < 10000 || baud > 1000000) RET(fail(ERR_INVALID_BAUDRATE, "Baudrate %lu ungueltig", baud));
  drop_all(); c_flags = flags; c_baud = baud; c_sp = 80; c_sjw = 15; c_loop = 0;
  if ((r = bus_start()) < 0) { logf_(1, "Busstart 0x%08X %s", (unsigned)r, nxs(r)); RET(fail(ERR_FAILED, "CAN-Start fehlgeschlagen (0x%08X)", (unsigned)r)); }
  g_conn = 1; *ch = CH_ID; RET(STATUS_NOERROR);
}
API PassThruDisconnect(ulong_t ch) { ENTER; logf_(1, "PassThruDisconnect"); CHKCH; do_disconnect(); RET(STATUS_NOERROR); }

API PassThruReadMsgs(ulong_t ch, PASSTHRU_MSG *m, ulong_t *num, ulong_t timeout) {
  ulong_t want, got = 0; DWORD t0 = GetTickCount(); long e;
  ENTER; CHKCH;
  if (!m || !num) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
  want = *num; *num = 0;
  for (;;) {
    if ((e = bus_ok())) RET(e);
    if (rx_h == rx_t) pump();   /* erst abholen, wenn der eigene Puffer leer ist: Rueckstau bleibt in NI-XNET */
    while (got < want && rx_h != rx_t) {
      rxm *q = &rx[rx_h++ % RXN]; PASSTHRU_MSG *p = &m[got++];
      p->ProtocolID = PROTO_CAN; p->RxStatus = q->rxs & ~ABORTED; p->TxFlags = 0; p->Timestamp = q->ts;
      p->DataSize = q->len + 4; p->ExtraDataIndex = q->len + 4;
      p->Data[0] = q->id >> 24; p->Data[1] = q->id >> 16; p->Data[2] = q->id >> 8; p->Data[3] = q->id;
      memcpy(p->Data + 4, q->d, 8);
      logframe(q->rxs & ABORTED ? "  verworfen" : q->rxs & TX_MSG_TYPE ? "  gesendet " : "  empfangen", q->id, q->ext, q->len, q->d);
    }
    if (got >= want || GetTickCount() - t0 >= timeout) break;
    LeaveCriticalSection(&cs); Sleep(1); EnterCriticalSection(&cs); CHKCH;
  }
  *num = got;
  if (rx_lost) { rx_lost = 0; RET(fail(ERR_BUFFER_OVERFLOW, "Empfangspuffer uebergelaufen")); }
  if (!got && want) { strcpy(g_err, "keine Botschaft"); RET(ERR_BUFFER_EMPTY); }
  if (got < want && timeout) { strcpy(g_err, "Zeit abgelaufen"); RET(ERR_TIMEOUT); }
  RET(STATUS_NOERROR);
}
API PassThruWriteMsgs(ulong_t ch, PASSTHRU_MSG *m, ulong_t *num, ulong_t timeout) {
  ulong_t want, i; long e; DWORD t0 = GetTickCount(); unsigned target;
  ENTER; CHKCH;
  if (!m || !num) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
  want = *num; *num = 0;
  if ((e = bus_ok())) RET(e);
  for (i = 0; i < want; i++) {
    PASSTHRU_MSG *p = &m[i]; nxframe f; txm *q; nxst r; unsigned id; int ext = (p->TxFlags & CAN_29BIT_ID) != 0;
    if (p->ProtocolID != PROTO_CAN) RET(fail(ERR_MSG_PROTOCOL_ID, "Protokoll %lu in Botschaft", p->ProtocolID));
    if (p->DataSize < 4 || p->DataSize > 12) RET(fail(ERR_INVALID_MSG, "Datenlaenge %lu ungueltig", p->DataSize));
    id = (unsigned)p->Data[0] << 24 | p->Data[1] << 16 | p->Data[2] << 8 | p->Data[3];
    if (id > (ext ? 0x1FFFFFFFu : 0x7FFu)) RET(fail(ERR_INVALID_MSG, "CAN-ID %X ungueltig", id));
    if (!(c_flags & CAN_ID_BOTH) && ext != ((c_flags & CAN_29BIT_ID) != 0)) RET(fail(ERR_INVALID_MSG, "ID-Laenge passt nicht zum Kanal"));
    if (tx_t - tx_h >= TXN) RET(fail(ERR_BUFFER_FULL, "Sendepuffer voll"));
    memset(&f, 0, sizeof f); f.id = id | (ext ? NX_EXT : 0); f.len = (unsigned char)(p->DataSize - 4); memcpy(f.data, p->Data + 4, f.len);
    if (tx_h == tx_t) tx_since = GetTickCount();
    q = &tx[tx_t % TXN]; q->id = id; q->ext = ext; q->len = f.len; memcpy(q->d, f.data, 8);
    if ((r = p_write(s_out, &f, 24, 0.0)) < 0) {
      logf_(1, "nxWriteFrame 0x%08X %s", (unsigned)r, nxs(r));
      RET(fail(ERR_FAILED, "Senden fehlgeschlagen (0x%08X)", (unsigned)r));
    }
    tx_t++; *num = i + 1;
    logframe("senden     ", id, ext, f.len, f.data);
  }
  target = tx_t;
  while (timeout && (int)(target - tx_h) > 0) {
    pump();
    if ((int)(target - tx_h) <= 0) break;
    if (GetTickCount() - t0 >= timeout) RET(fail(ERR_TIMEOUT, "Botschaft nicht rechtzeitig gesendet"));
    LeaveCriticalSection(&cs); Sleep(1); EnterCriticalSection(&cs); CHKCH;
  }
  RET(STATUS_NOERROR);
}
API PassThruStartPeriodicMsg(ulong_t ch, PASSTHRU_MSG *m, ulong_t *id, ulong_t iv) { ENTER; (void)m; (void)id; (void)iv; CHKCH; RET(fail(ERR_NOT_SUPPORTED, "Periodische Botschaften nicht unterstuetzt")); }
API PassThruStopPeriodicMsg(ulong_t ch, ulong_t id) { ENTER; (void)id; CHKCH; RET(fail(ERR_INVALID_MSG_ID, "Periodische Botschaft unbekannt")); }

API PassThruStartMsgFilter(ulong_t ch, ulong_t type, PASSTHRU_MSG *mask, PASSTHRU_MSG *pat, PASSTHRU_MSG *flow, ulong_t *id) {
  int i;
  ENTER; CHKCH; (void)flow;
  if (!mask || !pat || !id) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
  if (type != PASS_FILTER && type != BLOCK_FILTER) RET(fail(ERR_NOT_SUPPORTED, "Filtertyp %lu nicht unterstuetzt", type));
  if (mask->ProtocolID != PROTO_CAN || pat->ProtocolID != PROTO_CAN) RET(fail(ERR_MSG_PROTOCOL_ID, "Protokoll im Filter falsch"));
  if (mask->DataSize < 1 || mask->DataSize > 12 || mask->DataSize != pat->DataSize || ((mask->TxFlags ^ pat->TxFlags) & CAN_29BIT_ID)) RET(fail(ERR_INVALID_MSG, "Filter ungueltig"));
  for (i = 0; i < MAXF && flt[i].used; i++);
  if (i == MAXF) RET(fail(ERR_EXCEEDED_LIMIT, "Zu viele Filter"));
  flt[i].type = type; flt[i].n = mask->DataSize; flt[i].ext = mask->TxFlags & CAN_29BIT_ID;
  memcpy(flt[i].mask, mask->Data, 12); memcpy(flt[i].pat, pat->Data, 12); flt[i].used = 1; *id = i + 1;
  logf_(1, "Filter %d Typ %lu %s Laenge %lu", i + 1, type, flt[i].ext ? "29 Bit" : "11 Bit", flt[i].n);
  RET(STATUS_NOERROR);
}
API PassThruStopMsgFilter(ulong_t ch, ulong_t id) {
  ENTER; CHKCH;
  if (id < 1 || id > MAXF || !flt[id - 1].used) RET(fail(ERR_INVALID_FILTER_ID, "Filter %lu unbekannt", id));
  flt[id - 1].used = 0; RET(STATUS_NOERROR);
}
API PassThruSetProgrammingVoltage(ulong_t dev, ulong_t pin, ulong_t v) { ENTER; (void)dev; (void)pin; (void)v; RET(fail(ERR_NOT_SUPPORTED, "Programmierspannung nicht vorhanden")); }
API PassThruReadVersion(ulong_t dev, char *fw, char *dll, char *api) {
  ENTER;
  if (!g_open || dev != DEV_ID) RET(fail(ERR_INVALID_DEVICE_ID, "Geraet ist nicht offen"));
  if (!fw || !dll || !api) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
  strcpy(fw, "NI-XNET"); strcpy(dll, DLL_VERSION); strcpy(api, "04.04"); RET(STATUS_NOERROR);
}
API PassThruGetLastError(char *s) { ENTER; if (!s) RET(ERR_NULL_PARAMETER); strcpy(s, g_err); RET(STATUS_NOERROR); }

static long set_config(SCONFIG_LIST *l) {
  ulong_t i, baud = c_baud, sp = c_sp, sjw = c_sjw, loop = c_loop; nxst r;
  if (!l || (l->NumOfParams && !l->ConfigPtr)) return fail(ERR_NULL_PARAMETER, "Konfiguration fehlt");
  for (i = 0; i < l->NumOfParams; i++) {
    ulong_t p = l->ConfigPtr[i].Parameter, v = l->ConfigPtr[i].Value;
    logf_(1, "SET_CONFIG 0x%lX = %lu", p, v);
    switch (p) {
      case CFG_DATA_RATE: if (v < 10000 || v > 1000000) return fail(ERR_INVALID_IOCTL_VALUE, "Baudrate %lu ungueltig", v); baud = v; break;
      case CFG_LOOPBACK: if (v > 1) return fail(ERR_INVALID_IOCTL_VALUE, "LOOPBACK %lu ungueltig", v); loop = v; break;
      case CFG_BIT_SAMPLE_POINT: if (v > 100) return fail(ERR_INVALID_IOCTL_VALUE, "Abtastpunkt %lu ungueltig", v); sp = v; break;
      case CFG_SYNC_JUMP_WIDTH: if (v > 100) return fail(ERR_INVALID_IOCTL_VALUE, "SJW %lu ungueltig", v); sjw = v; break;
      default: return fail(ERR_NOT_SUPPORTED, "Parameter 0x%lX nicht unterstuetzt", p);
    }
  }
  c_sp = sp; c_sjw = sjw; c_loop = loop;   /* Abtastpunkt/SJW: NI-XNET nutzt seine Standardwerte */
  if (baud != c_baud) {
    ulong_t old = c_baud;
    tx_abort(); bus_stop(); c_baud = baud;
    if ((r = bus_start()) < 0) {
      logf_(1, "Busstart 0x%08X %s", (unsigned)r, nxs(r)); c_baud = old; bus_start();
      return fail(ERR_INVALID_IOCTL_VALUE, "Baudrate %lu nicht moeglich", baud);
    }
  }
  return STATUS_NOERROR;
}
static long get_config(SCONFIG_LIST *l) {
  ulong_t i;
  if (!l || (l->NumOfParams && !l->ConfigPtr)) return fail(ERR_NULL_PARAMETER, "Konfiguration fehlt");
  for (i = 0; i < l->NumOfParams; i++) switch (l->ConfigPtr[i].Parameter) {
    case CFG_DATA_RATE: l->ConfigPtr[i].Value = c_baud; break;
    case CFG_LOOPBACK: l->ConfigPtr[i].Value = c_loop; break;
    case CFG_BIT_SAMPLE_POINT: l->ConfigPtr[i].Value = c_sp; break;
    case CFG_SYNC_JUMP_WIDTH: l->ConfigPtr[i].Value = c_sjw; break;
    default: return fail(ERR_NOT_SUPPORTED, "Parameter 0x%lX nicht unterstuetzt", l->ConfigPtr[i].Parameter);
  }
  return STATUS_NOERROR;
}
/* Das USB-8502 kann nicht messen. ODIS bricht den Diagnoseeinstieg bei 0 V ab, deshalb
 * wird ein fester Wert aus der Konfiguration gemeldet (VBatt_mV, 0 = keine Angabe). */
static long fixed_voltage(ulong_t *mv) {
  if (g_conn && !have_in) return fail(ERR_DEVICE_NOT_CONNECTED, "NI USB-8502 nicht erreichbar");
  if (o_vbatt <= 0) { strcpy(g_err, "Spannungsmessung nicht vorhanden"); return ERR_NOT_SUPPORTED; }
  *mv = o_vbatt; return STATUS_NOERROR;
}
API PassThruIoctl(ulong_t ch, ulong_t id, void *in, void *out) {
  long e;
  ENTER;
  if (id == READ_VBATT || id == READ_PROG_VOLTAGE || id == GET_DEVICE_INFO || id == READ_J1962PIN_VOLTAGE) {   /* geraetebezogen */
    if (!g_open || ch != DEV_ID) RET(fail(ERR_INVALID_DEVICE_ID, "Geraet ist nicht offen"));
    if (id == READ_VBATT) {
      if (!out) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
      if ((e = fixed_voltage((ulong_t*)out))) RET(e);
      RET(STATUS_NOERROR);
    }
    if (id == GET_DEVICE_INFO) {
      SPARAM_LIST *l = (SPARAM_LIST*)out; ulong_t i;
      if (!l || (l->NumOfParams && !l->ParamPtr)) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
      for (i = 0; i < l->NumOfParams; i++) { l->ParamPtr[i].Value = 0; l->ParamPtr[i].Supported = 0; }
      RET(STATUS_NOERROR);
    }
    if (id == READ_J1962PIN_VOLTAGE) {   /* ODIS: Pin 1 > 8000 mV = Klemme 15 ein */
      if (!in || !out) RET(fail(ERR_NULL_PARAMETER, "Zeiger fehlt"));
      if (*(ulong_t*)in != 1 && *(ulong_t*)in != 16) RET(fail(ERR_PIN_INVALID, "Pin %lu nicht vorhanden", *(ulong_t*)in));
      if ((e = fixed_voltage((ulong_t*)out))) RET(e);
      RET(STATUS_NOERROR);
    }
    strcpy(g_err, "Programmierspannung nicht vorhanden"); RET(ERR_NOT_SUPPORTED);
  }
  CHKCH;
  switch (id) {
    case SET_CONFIG: RET(set_config((SCONFIG_LIST*)in));
    case GET_CONFIG: RET(get_config((SCONFIG_LIST*)in));
    case CLEAR_TX_BUFFER: if (tx_h != tx_t) { tx_h = tx_t; bus_stop(); } RET(bus_ok());
    case CLEAR_RX_BUFFER: { long e = bus_ok(); if (e) RET(e); pump(); rx_h = rx_t; rx_lost = 0; RET(STATUS_NOERROR); }
    case CLEAR_MSG_FILTERS: memset(flt, 0, sizeof flt); RET(STATUS_NOERROR);
    case CLEAR_PERIODIC_MSGS: RET(STATUS_NOERROR);
    case FIVE_BAUD_INIT: case FAST_INIT: RET(fail(ERR_NOT_SUPPORTED, "K-Line nicht vorhanden"));
    default: RET(fail(ERR_INVALID_IOCTL_ID, "Ioctl 0x%lX unbekannt", id));
  }
}
BOOL WINAPI DllMain(HINSTANCE h, DWORD why, LPVOID r) {
  (void)r;
  if (why == DLL_PROCESS_ATTACH) { InitializeCriticalSection(&cs); DisableThreadLibraryCalls(h); }
  return TRUE;
}
