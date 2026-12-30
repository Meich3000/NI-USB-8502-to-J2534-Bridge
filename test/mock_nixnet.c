// SPDX-License-Identifier: GPL-3.0-only
/* simulierte nixnet.dll (32 Bit, cdecl) mit Gateway 0x710/0x77A; Verhalten ueber Umgebungsvariable MOCK */
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#pragma pack(push, 1)
typedef struct {
  unsigned __int64 ts;
  unsigned id;
  unsigned char type, flags, info, len, d[8];
} F;
#pragma pack(pop)
#define X __declspec(dllexport) __cdecl
static F q[65536];
static unsigned h, t;
static int in, out, echo, started, cleared;
static unsigned char mf[600];
static int ml, mp, sn, bs;
static unsigned __int64 baud;
static unsigned term;
static int M(const char *m) {
  const char *e = getenv("MOCK");
  return e && strstr(e, m);
}
static void put(F f) {
  FILETIME x;
  GetSystemTimeAsFileTime(&x);
  f.ts = ((unsigned __int64)x.dwHighDateTime << 32) | x.dwLowDateTime;
  q[t++ & 65535] = f;
}
static void push(unsigned id, const unsigned char *d, int n) {
  F f;
  memset(&f, 0, sizeof f);
  f.id = id;
  f.len = 8;
  memset(f.d, 0xAA, 8);
  memcpy(f.d, d, n);
  put(f);
}
static void rsp(const unsigned char *p, int n) {
  unsigned char b[8];
  if (n <= 7) {
    b[0] = n;
    memcpy(b + 1, p, n);
    push(0x77A, b, n + 1);
  } else {
    memcpy(mf, p, n);
    ml = n;
    mp = 6;
    sn = 1;
    b[0] = 0x10 | (n >> 8);
    b[1] = n;
    memcpy(b + 2, p, 6);
    push(0x77A, b, 8);
  }
}
int X nxCreateSession(const char *a, const char *b, const char *c, const char *i, unsigned m, unsigned long *s) {
  if (M("weg")) return 0xBFF63150;
  if (strcmp(a, ":memory:") || strcmp(i, "CAN1")) return 0xBFF63001;
  if (m == 6) {
    if (in) return 0xBFF63010;
    in = 1;
    h = t;
    started = 0;
  } else if (m == 9) {
    if (out) return 0xBFF63011;
    out = 1;
  } else return 0xBFF63012;
  *s = m;
  return 0;
}
int X nxClear(unsigned long s) {
  if (s == 6) in = 0;
  else if (s == 9) out = 0;
  else return 0xBFF63013;
  return 0;
}
int X nxStart(unsigned long s, unsigned k) {
  if (s != 6 || baud < 10000) return 0xBFF63002;
  started = 1;
  return 0;
}
int X nxSetProperty(unsigned long s, unsigned id, unsigned z, void *v) {
  if (started) return 0xBFF63014;
  if (id == 0x09100016 && z == 8) baud = *(unsigned __int64 *)v;
  else if (id == 0x00100025 && z == 4) term = *(unsigned *)v;
  else if (id == 0x02100010 && z == 1) echo = *(unsigned char *)v;
  else return 0xBFF63003;
  return 0;
}
int X nxReadState(unsigned long s, unsigned id, unsigned z, void *v, int *f) {
  *(unsigned *)v = M("noack") ? (1 | 3 << 8 | 128 << 16) : 0;
  *f = 0;
  return 0;
}
void X nxStatusToString(int s, unsigned n, char *b) { _snprintf(b, n, "Mockfehler\n%08X", s); }
int X nxReadFrame(unsigned long s, unsigned char *b, unsigned n, double to, unsigned *g) {
  static int k;
  *g = 0;
  if (s != 6 || !started || to != 0.0) return 0xBFF63004;
  if (M("last")) {
    static DWORD z;
    DWORD y = GetTickCount();
    int i, c;
    if (!z) z = y;
    c = (y - z) * 2;
    z = y;
    k++;
    if (c > 200) c = 200;
    for (i = 0; i < c; i++) {
      unsigned char d[8] = {i, k};
      push(0x300 + i % 99, d, 8);
      push(0x20000000 | (0x17330000 + i), d, 8);
    }
  }
  while (h != t && *g + 24 <= n) {
    memcpy(b + *g, &q[h++ & 65535], 24);
    *g += 24;
  }
  return 0;
}
int X nxWriteFrame(unsigned long s, F *f, unsigned n, double to) {
  unsigned char *p = f->d + 1;
  if (s != 9 || !out || !started || n != 24 || f->type || f->flags) return 0xBFF63006;
  if (M("noack")) return 0;
  if (M("spaet")) {
    static DWORD z;
    if (!z) z = GetTickCount();
    if (GetTickCount() - z < 1500) return 0;
  }
  if (echo) {
    F e = *f;
    e.flags = 0x80;
    put(e);
  }
  if (baud != 500000) return 0;
  if (f->id != 0x710) return 0;
  if ((f->d[0] >> 4) == 3) {
    while (mp < ml) {
      unsigned char b[8];
      int k = ml - mp > 7 ? 7 : ml - mp;
      b[0] = 0x20 | (sn++ & 15);
      memcpy(b + 1, mf + mp, k);
      mp += k;
      push(0x77A, b, k + 1);
    }
    return 0;
  }
  if (p[0] == 0x22) {
    int id = p[1] << 8 | p[2];
    const char *x = 0;
    unsigned char o[80] = {0x62, p[1], p[2]};
    if (id == 0xF187) x = "3Q0907530AA ";
    else if (id == 0xF189) x = "5366";
    else if (id == 0xF197) x = "GW MQB High   ";
    else if (id == 0xF19E) x = "EV_GatewNF";
    if (!x) {
      unsigned char r[3] = {0x7F, 0x22, 0x31};
      rsp(r, 3);
      return 0;
    }
    memcpy(o + 3, x, strlen(x));
    rsp(o, 3 + strlen(x));
    return 0;
  }
  if (p[0] == 0x19) {
    unsigned char o[203] = {0x59, 2, 0xFF};
    int i, k = 3;
    for (i = 0; i < 50; i++) {
      o[k++] = 0xC1;
      o[k++] = i;
      o[k++] = 0;
      o[k++] = 9;
    }
    rsp(o, k);
    return 0;
  }
  if (p[0] == 0x10) {
    unsigned char o[6] = {0x50, p[1], 0, 50, 1, 0xF4};
    rsp(o, 6);
    return 0;
  }
  if (p[0] == 0x3E) {
    unsigned char o[2] = {0x7E, 0};
    rsp(o, 2);
    return 0;
  }
  {
    unsigned char r[3] = {0x7F, p[0], 0x11};
    rsp(r, 3);
  }
  return 0;
}
BOOL WINAPI DllMain(HINSTANCE a, DWORD b, LPVOID c) { return TRUE; }
