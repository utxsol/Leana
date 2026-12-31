/* Hand-made `.kcert` buffers run through the C11 extraction: NIST SHA-256 vectors, expected
 * verdicts for the Stage 1-4 status codes, and dirty-scratch independence. The fixtures are
 * byte-identical to the F# driver's, so both backends must agree on every verdict.
 * Agent 2 owns the real corpus and the cross-backend parity harness. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "kernel.h"

#define MAX_BYTES 8192

/* A certificate under construction. Words are appended with put32; the digest is filled last. */
typedef struct { uint8_t b[MAX_BYTES]; size_t len; } cert;

static void put32(cert *c, uint32_t v) {
  size_t o = c->len;
  c->b[o] = (uint8_t)(v & 0xFF);
  c->b[o + 1] = (uint8_t)((v >> 8) & 0xFF);
  c->b[o + 2] = (uint8_t)((v >> 16) & 0xFF);
  c->b[o + 3] = (uint8_t)((v >> 24) & 0xFF);
  c->len = o + 4;
}

static void put_at(cert *c, size_t off, uint32_t v) {
  c->b[off] = (uint8_t)(v & 0xFF);
  c->b[off + 1] = (uint8_t)((v >> 8) & 0xFF);
  c->b[off + 2] = (uint8_t)((v >> 16) & 0xFF);
  c->b[off + 3] = (uint8_t)((v >> 24) & 0xFF);
}

static void put_byte_at(cert *c, size_t off, uint8_t v) { c->b[off] = v; }

static uint32_t get32(const uint8_t *b, size_t off) {
  return (uint32_t)b[off] | ((uint32_t)b[off + 1] << 8)
       | ((uint32_t)b[off + 2] << 16) | ((uint32_t)b[off + 3] << 24);
}

static uint32_t fnv_word(uint32_t h, uint32_t w) {
  uint8_t bs[4] = { (uint8_t)(w & 0xFF), (uint8_t)((w >> 8) & 0xFF),
                    (uint8_t)((w >> 16) & 0xFF), (uint8_t)(w >> 24) };
  for (int i = 0; i < 4; i++) h = (h ^ bs[i]) * 16777619u;
  return h;
}

/* FNV-1a over the twelve little-endian bytes of three words, as section 3 of `.kcert` fixes it. */
static uint32_t hash_node(uint32_t w0, uint32_t a, uint32_t b) {
  return fnv_word(fnv_word(fnv_word(2166136261u, w0), a), b);
}

static int failed = 0;

static void expect(const char *name, uint32_t got, uint32_t want) {
  if (got != want) { failed++; printf("FAIL %-26s got 0x%04x want 0x%04x\n", name, got, want); }
  else printf("pass %-26s 0x%04x\n", name, want);
}

/* Runs the kernel, sizing scratch from the header counts as the contract says a host must. */
static uint32_t run(cert *c, uint32_t fill) {
  uint32_t need = Leana_Entry_Pulse_required_scratch_words(
    get32(c->b, 16), get32(c->b, 20), get32(c->b, 24), get32(c->b, 28));
  uint32_t *scratch = malloc((size_t)need * sizeof(uint32_t));
  if (scratch == NULL) { fprintf(stderr, "out of memory\n"); exit(2); }
  for (uint32_t j = 0; j < need; j++) scratch[j] = fill;
  uint32_t r = Leana_Entry_Pulse_verify_kcert_buffer(c->b, c->len, scratch, need);
  free(scratch);
  return r;
}

static void same_all_fills(const char *name, cert *c, uint32_t want) {
  const uint32_t fills[3] = { 0x00000000u, 0xAAAAAAAAu, 0xFFFFFFFFu };
  for (int i = 0; i < 3; i++) {
    uint32_t got = run(c, fills[i]);
    if (got != want) {
      failed++;
      printf("FAIL %s (scratch fill %08x): got 0x%04x want 0x%04x\n", name, fills[i], got, want);
    }
  }
  printf("pass %-26s 0x%04x (3 scratch fills)\n", name, want);
}

/* NIST FIPS 180-4 vectors, cross-checked against sha256sum. */
static void check_nist(void) {
  static const struct { const char *msg, *want; } v[] = {
    { "", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" },
    { "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" },
    { "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq",
      "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1" },
  };
  uint32_t scratch[128];
  for (size_t k = 0; k < sizeof(v) / sizeof(v[0]); k++) {
    Leana_Spec_SHA256_state st =
      Leana_SHA256_Pulse_digest((uint8_t *)v[k].msg, 0, (uint32_t)strlen(v[k].msg), scratch);
    uint32_t ws[8] = { st.a, st.b, st.c, st.d, st.e, st.f, st.g, st.h };
    char got[65];
    for (int i = 0; i < 8; i++) sprintf(got + 8 * i, "%08x", ws[i]);
    if (strcmp(got, v[k].want) != 0) {
      failed++;
      printf("FAIL sha-256 vector \"%s\": got %s want %s\n", v[k].msg, got, v[k].want);
    }
  }
}

/* The digest field holds the 32 digest bytes in standard SHA-256 output order. */
static void fill_digest(cert *c) {
  uint32_t scratch[128];
  Leana_Spec_SHA256_state st =
    Leana_SHA256_Pulse_digest(c->b + 64, 0, (uint32_t)(c->len - 64), scratch);
  uint32_t ws[8] = { st.a, st.b, st.c, st.d, st.e, st.f, st.g, st.h };
  for (int i = 0; i < 8; i++) {
    c->b[32 + 4 * i] = (uint8_t)(ws[i] >> 24);
    c->b[33 + 4 * i] = (uint8_t)(ws[i] >> 16);
    c->b[34 + 4 * i] = (uint8_t)(ws[i] >> 8);
    c->b[35 + 4 * i] = (uint8_t)ws[i];
  }
}

static void emit(cert *c, const uint32_t *ws, size_t n) {
  for (size_t i = 0; i < n; i++) put32(c, ws[i]);
}

/* A header, an Arena of `n_nodes` four-word nodes, and the three sections. */
static cert build(uint32_t flags, uint32_t root, const uint32_t *arena, size_t n_nodes,
                  const uint32_t *aux, size_t n_aux,
                  const uint32_t *lrat, size_t n_lrat,
                  const uint32_t *sbpf, size_t n_sbpf) {
  cert c;
  memset(&c, 0, sizeof(c));
  put32(&c, 0x43414E4Cu); put32(&c, 1); put32(&c, flags); put32(&c, root);
  put32(&c, (uint32_t)n_nodes); put32(&c, (uint32_t)n_aux);
  put32(&c, (uint32_t)n_lrat); put32(&c, (uint32_t)n_sbpf);
  c.len = 64;
  emit(&c, arena, 4 * n_nodes);
  emit(&c, aux, n_aux);
  emit(&c, lrat, n_lrat);
  emit(&c, sbpf, n_sbpf);
  fill_digest(&c);
  return c;
}

static void node4(uint32_t w0, uint32_t a, uint32_t b, uint32_t out[4]) {
  out[0] = w0; out[1] = a; out[2] = b; out[3] = hash_node(w0, a, b);
}

int main(void) {
  check_nist();
  printf("sha-256: NIST vectors pass\n");

  uint32_t uni[4]; node4(0x01u, 0, 0, uni);
  cert ok = build(0, 0, uni, 1, NULL, 0, NULL, 0, NULL, 0);
  same_all_fills("ok-universe", &ok, 0x0000);

  { cert t; memset(&t, 0, sizeof(t)); memcpy(t.b, ok.b, 63); t.len = 63;
    uint32_t s[128] = { 0 };
    expect("truncated", Leana_Entry_Pulse_verify_kcert_buffer(t.b, t.len, s, 128), 0x0101); }

  { cert t = ok; put_at(&t, 0, 0x44414E4Cu); fill_digest(&t);
    expect("magic", run(&t, 0), 0x0102); }
  { cert t = ok; put_at(&t, 4, 2u); fill_digest(&t);
    expect("version", run(&t, 0), 0x0103); }
  { cert t = ok; put_at(&t, 8, 16u); fill_digest(&t);
    expect("reserved-flag-bits", run(&t, 0), 0x0104); }
  { cert t = ok; put_at(&t, 16, 1048577u); fill_digest(&t);
    expect("node-ceiling", run(&t, 0), 0x0106); }
  { cert t = ok; put_at(&t, 20, 2097153u); fill_digest(&t);
    expect("aux-ceiling", run(&t, 0), 0x0106); }
  { cert t = ok; put_at(&t, 24, 4194305u); fill_digest(&t);
    expect("lrat-ceiling", run(&t, 0), 0x0106); }
  { cert t = ok; put_at(&t, 28, 262145u); fill_digest(&t);
    expect("sbpf-ceiling", run(&t, 0), 0x0106); }
  { uint32_t s[127] = { 0 };
    expect("scratch-too-small",
           Leana_Entry_Pulse_verify_kcert_buffer(ok.b, ok.len, s, 127), 0x0106); }
  { uint32_t s[128]; for (int i = 0; i < 128; i++) s[i] = 0xAAAAAAAAu;
    expect("scratch-dirty-ok",
           Leana_Entry_Pulse_verify_kcert_buffer(ok.b, ok.len, s, 128), 0x0000); }
  { cert t = ok; put_byte_at(&t, ok.len, 0); t.len = ok.len + 1; /* recompute not needed */
    expect("length-mismatch", run(&t, 0), 0x0105); }
  { cert t = ok; t.b[64] ^= 1;
    expect("sha-mismatch", run(&t, 0), 0x0108); }
  { cert t = build(1, 0, uni, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("flag-conflict-lrat", run(&t, 0), 0x0107); }
  { cert t = build(2, 0, uni, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("flag-conflict-sbpf", run(&t, 0), 0x0107); }
  { uint32_t sbpf4[4] = { 0, 0, 0, 0 };
    cert t = build(6, 0, uni, 1, NULL, 0, NULL, 0, sbpf4, 4);
    expect("sbpf-section-too-short", run(&t, 0), 0x0107); }
  { uint32_t sbpf8[8] = { 0, 0, 0, 0, 0, 0, 0, 0 };
    cert t = build(6, 0, uni, 1, NULL, 0, NULL, 0, sbpf8, 8);
    same_all_fills("ok-with-sbpf-section", &t, 0x0000); }

  /* Arena and the aux pool. */
  { cert t = build(0, 0, NULL, 0, NULL, 0, NULL, 0, NULL, 0);
    expect("arena-empty", run(&t, 0), 0x0201); }
  { cert t = build(0, 1, uni, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("arena-bad-root", run(&t, 0), 0x0201); }
  { uint32_t n[4]; node4(0x0Eu, 0, 0, n);
    cert t = build(0, 0, n, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("arena-unknown-tag", run(&t, 0), 0x0202); }
  { uint32_t n[4]; node4(0x0301u, 0, 0, n);
    cert t = build(0, 0, n, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("arena-reserved-bits", run(&t, 0), 0x0203); }
  { uint32_t n[4]; node4(0x05u, 0, 0, n);
    cert t = build(0, 0, n, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("arena-acyclicity", run(&t, 0), 0x0204); }
  { cert t = ok; put_at(&t, 76, hash_node(0x01u, 0, 0) + 1); fill_digest(&t);
    expect("arena-hash", run(&t, 0), 0x0205); }
  { uint32_t n[4]; node4(0x50008u, 0, 0, n); /* width 5 literal, no aux pool to point at */
    cert t = build(0, 0, n, 1, NULL, 0, NULL, 0, NULL, 0);
    expect("aux-bad-offset", run(&t, 0), 0x0207); }
  { uint32_t n[4]; node4(0x50008u, 0, 0, n);
    uint32_t aux[3] = { 0x00020001u, 0x1FFu, 0 };
    cert t = build(0, 0, n, 1, aux, 3, NULL, 0, NULL, 0);
    expect("aux-noncanonical-literal", run(&t, 0), 0x0208); }
  { uint32_t n[4]; node4(0x50008u, 0, 0, n);
    uint32_t aux[3] = { 0x00020001u, 5u, 0 };
    cert t = build(0, 0, n, 1, aux, 3, NULL, 0, NULL, 0);
    same_all_fills("ok-canonical-literal", &t, 0x0000); }
  { uint32_t aux[4] = { 0x00030001u, 0, 0, 0 };
    cert t = build(0, 0, uni, 1, aux, 4, NULL, 0, NULL, 0);
    expect("aux-record-length", run(&t, 0), 0x0206); }
  { uint32_t aux[1] = { 0x00020001u };
    cert t = build(0, 0, uni, 1, aux, 1, NULL, 0, NULL, 0);
    expect("aux-record-overrun", run(&t, 0), 0x0206); }
  { uint32_t aux[5] = { 0x00040006u, 0, 0, 0, 0 };
    cert t = build(0, 0, uni, 1, aux, 5, NULL, 0, NULL, 0);
    expect("aux-disabled-kind", run(&t, 0), 0x0206); }
  { uint32_t aux[5] = { 0x00040005u, 0, 0, 0, 0 };
    cert t = build(8, 0, uni, 1, aux, 5, NULL, 0, NULL, 0);
    same_all_fills("ok-x64-record", &t, 0x0000); }

  /* Stage 4. Obligation 0 refutes {a, ~a} by adding the empty clause on RUP hints 1, 2. */
  uint32_t discharge[4]; node4(0x0Cu, 0, 0, discharge);
  uint32_t arena2[8]; memcpy(arena2, uni, 16); memcpy(arena2 + 4, discharge, 16);
  #define OBLIGATION0(close) \
    (uint32_t[]){ 0u, 1u, 2u, (uint32_t)(close), 1u, 2u, 1u, 3u }
  const uint32_t add_empty[6] = { 1u, 3u, 0u, 2u, 1u, 2u };
  const uint32_t delete_one[3] = { 2u, 1u, 1u };

  { uint32_t lrat[14]; memcpy(lrat, OBLIGATION0(1), 32); memcpy(lrat + 8, add_empty, 24);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 14, NULL, 0);
    same_all_fills("ok-lrat", &t, 0x0000); }
  { uint32_t lrat[17]; memcpy(lrat, OBLIGATION0(2), 32);
    memcpy(lrat + 8, add_empty, 24); memcpy(lrat + 14, delete_one, 12);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 17, NULL, 0);
    expect("ok-delete-after-close", run(&t, 0), 0x0000); }
  { const uint32_t lrat[6] = { 0u, 1u, 2u, 1u, 1u, 2u };
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 6, NULL, 0);
    expect("lrat-truncated", run(&t, 0), 0x0401); }
  { const uint32_t lrat[4] = { 1u, 1u, 0u, 0u };
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 4, NULL, 0);
    expect("lrat-bad-obligation-id", run(&t, 0), 0x0402); }
  { const uint32_t lrat[4] = { 0u, 0u, 0u, 0u };
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 4, NULL, 0);
    expect("lrat-bad-max-var", run(&t, 0), 0x0403); }
  { const uint32_t lrat[6] = { 0u, 1u, 1u, 0u, 1u, 1u };
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 6, NULL, 0);
    expect("lrat-bad-literal", run(&t, 0), 0x0403); }
  { uint32_t lrat[14]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[6] = { 1u, 2u, 0u, 2u, 1u, 2u };
    memcpy(lrat + 8, bad, 24);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 14, NULL, 0);
    expect("lrat-clause-id-order", run(&t, 0), 0x0404); }
  { uint32_t lrat[13]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[5] = { 1u, 3u, 0u, 1u, 99u };
    memcpy(lrat + 8, bad, 20);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 13, NULL, 0);
    expect("lrat-hint-inactive", run(&t, 0), 0x0404); }
  { uint32_t lrat[17]; memcpy(lrat, OBLIGATION0(2), 32);
    memcpy(lrat + 8, add_empty, 24);
    const uint32_t bad[3] = { 2u, 1u, 99u };
    memcpy(lrat + 14, bad, 12);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 17, NULL, 0);
    expect("lrat-delete-unknown", run(&t, 0), 0x0404); }
  { uint32_t lrat[13]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[5] = { 1u, 3u, 0u, 1u, 1u };
    memcpy(lrat + 8, bad, 20);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 13, NULL, 0);
    expect("lrat-rup-failed", run(&t, 0), 0x0405); }
  { uint32_t lrat[14]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[6] = { 1u, 3u, 1u, 1u, 2u, 0x80000002u };
    memcpy(lrat + 8, bad, 24);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 14, NULL, 0);
    expect("lrat-rat-failed", run(&t, 0), 0x0406); }
  { uint32_t lrat[15]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[7] = { 1u, 3u, 1u, 2u, 2u, 1u, 2u };
    memcpy(lrat + 8, bad, 28);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 15, NULL, 0);
    expect("lrat-no-empty-clause", run(&t, 0), 0x0407); }
  { uint32_t lrat[12]; memcpy(lrat, OBLIGATION0(1), 32);
    const uint32_t bad[4] = { 9u, 3u, 0u, 0u };
    memcpy(lrat + 8, bad, 16);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 12, NULL, 0);
    expect("lrat-bad-op", run(&t, 0), 0x0403); }
  { uint32_t named[4]; node4(0x0Cu, 0, 5, named);
    uint32_t arena_hi[8]; memcpy(arena_hi, uni, 16); memcpy(arena_hi + 4, named, 16);
    uint32_t lrat[14]; memcpy(lrat, OBLIGATION0(1), 32); memcpy(lrat + 8, add_empty, 24);
    cert t = build(1, 0, arena_hi, 2, NULL, 0, lrat, 14, NULL, 0);
    expect("lrat-discharge-name-high", run(&t, 0), 0x0402); }
  { uint32_t lrat[18]; memcpy(lrat, OBLIGATION0(1), 32); memcpy(lrat + 8, add_empty, 24);
    const uint32_t bad[4] = { 2u, 1u, 0u, 0u };
    memcpy(lrat + 14, bad, 16);
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 18, NULL, 0);
    expect("lrat-obligation-sequence-broken", run(&t, 0), 0x0402); }
  { uint32_t lrat[28]; memcpy(lrat, OBLIGATION0(1), 32); memcpy(lrat + 8, add_empty, 24);
    const uint32_t second[8] = { 1u, 1u, 2u, 1u, 1u, 2u, 1u, 3u }; /* obligation 1 header + clauses */
    memcpy(lrat + 14, second, 32); memcpy(lrat + 22, add_empty, 24); // 22 + 6 = 28
    cert t = build(1, 0, arena2, 2, NULL, 0, lrat, 28, NULL, 0);
    same_all_fills("ok-two-obligations", &t, 0x0000); }

  same_all_fills("ok-no-lrat-section", &ok, 0x0000);

  if (failed == 0) printf("SELF-CHECK PASS\n");
  else printf("SELF-CHECK FAIL: %d\n", failed);
  return failed == 0 ? 0 : 1;
}
