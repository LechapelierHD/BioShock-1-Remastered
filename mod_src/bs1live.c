/*
 * bs1live - pont Archipelago pour BioShock Remastered (BS1), proxy dinput8.dll.
 * UE 2.5 "Vengeance", 32 bits.  Offsets valides en live sur BioshockHD.exe (voir HOOKS.md) :
 *   GNames slot RVA 0x13904EC  | GObjects slot RVA 0x139042C  | ProcessEvent RVA 0x736630
 *   UObject : Name +0x28 (Index) +0x2C (Number, suffixe _N = Number-1 si >=2) | Class +0x30 | Outer +0x1C
 *   Actor.Location +0x1D8 | bDeleteMe = dword +0xCC bit 0x200
 *   Container.LootSlots[3] +0x40 | NumTimesRolled +0x50 | flags +0x54 (0x2 = PlayerSearched)
 *   Pickup.LootSlot +0x564 | ShockMachine.NumTimesUsed +0x524 | SecurityCrate flags +0x5F8 (0x1 unlocked)
 *   ShockPlayer : Credits +0xAEC, MaxCredits +0xAF0, ADAM +0xAF4, EVE(float) +0xAF8, MaxEVE +0xAFC, Health +0x57C
 *   ShockGameInfo : NumSavedGatherersThisLevel +0x6F0, NumHarvestedGatherersThisLevel +0x6F4
 *
 * Tout ce qui ECRIT dans le jeu (grants, strip du loot vanilla, ProcessEvent) s'execute sur le thread du jeu,
 * via le hook DirectInput (GetDeviceState/GetDeviceData = 1x par frame).  Le thread "walker" ne fait que LIRE.
 *
 * Protocole pipe \\.\pipe\Bs2Live (JSON ligne par ligne, compatible RaptureMCP) :
 *   ping | poll | ack{map,path} | grant{kind,name,amount} | cfg{scope,strip} | claim{map,path} | where
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <string.h>
#include <stdio.h>
#include <math.h>
#include <stdlib.h>
#include "bs1_tables.h"

typedef HRESULT (WINAPI *CreateFn)(HINSTANCE, DWORD, const void *, void **, void *);

/* ------------------------------------------------------------------ constantes BS1 */
#define GNAMES_RVA   0x013904ECu
#define GOBJECTS_RVA 0x0139042Cu
#define PE_RVA       0x00736630u
#define OFF_FLAGS_D  0x0CC
#define BIT_DELETED  0x200u
/* BioshockHD est "large address aware" : le jeu alloue aussi au-dessus de 2 Go. */
#define ADDR_MAX     0xFFFEFFFFu
#define OFF_NAME     0x28
#define OFF_NUM      0x2C
#define OFF_CLASS    0x30
#define OFF_OUTER    0x1C
#define OFF_LOC      0x1D8
#define OFF_SUPER    0x40
#define OFF_CONT_SLOTS 0x40
#define OFF_CONT_ROLLED 0x50
#define OFF_CONT_FLAGS 0x54
#define BIT_SEARCHED 0x2u
#define BIT_TOOK 0x1u          /* au moins un objet pris dans le conteneur */
#define OFF_PICK_LOOT 0x564
#define OFF_MACH_USED 0x524
/* distributeurs : +0x524 reste a 0 ; ce compteur monte de 1 par achat (releve en jeu 2026-12-04) */
#define OFF_VEND_BOUGHT 0x3A4
#define OFF_ROT 0x1E4
#define OFF_CRATE_FLAGS 0x5F8
#define OFF_P_HEALTH 0x57C
#define OFF_PAWN_CONT 0xC3C    /* ShockAI : son Container de butin (outer = le niveau, pas le pawn) */
#define OFF_P_MAXHEALTH 0x774
#define OFF_P_CREDITS 0xAEC
#define OFF_P_MAXCREDITS 0xAF0
#define OFF_P_ADAM 0xAF4
#define OFF_P_EVE 0xAF8
#define OFF_P_MAXEVE 0xAFC
#define OFF_GI_SAVED 0x6F0
#define OFF_GI_HARV 0x6F4
#define PROTO 5

#define MAX_TRACK 7000
#define PATH_LEN 80
#define MAX_QUEUE 96
#define MAX_GRANT 64
#define MAX_CLAIMED 12000
#define NAME_CACHE 90000

enum { K_PICKUP, K_CONTAINER, K_ANIMATED, K_SAFE, K_MACHINE };

typedef struct Track {
    DWORD ptr, cls;
    unsigned char kind, tier, done, stripped, alive, enemy;
    int base;               /* baseline (NumTimesUsed) */
    float x, y, z;
    DWORD owner;            /* ennemi proprietaire du conteneur */
    unsigned char had;      /* ennemi : un objet a ete vu dans son inventaire */
    unsigned char corpse;   /* numero EnemyCorpse_N pris a la fouille */
    char map[20];
    char path[PATH_LEN];
    char parent[PATH_LEN];  /* chemin de l'acteur parent (container sous-objet d'un acteur suivi) */
    char cname[32];
} Track;

typedef struct Check { char map[20]; char path[PATH_LEN]; char kind[12]; } Check;
typedef struct Grant { int kind; DWORD cls; int amount; char name[40]; int ensure; } Grant;
enum { G_CLASS, G_CREDITS, G_ADAM, G_EVE, G_HEALTH_DRAIN, G_EVE_DRAIN, G_TAKE };

/* ------------------------------------------------------------------ etat */
static HINSTANCE self_module;
static HMODULE real_module;
static CreateFn real_create;
static BYTE *exe_base;
static DWORD gn_data, go_data;
static int gn_num, go_num;
static volatile long threads_on;
static CRITICAL_SECTION lock;
static volatile long tick_count, tick_busy;
static const char *scan_state = "attente";

static Track trk[2][MAX_TRACK];
static int trk_n[2];
static volatile int trk_cur;          /* tampon actif */

static Check queue[MAX_QUEUE];
static int queue_n;
static char (*claimed)[100];
static int claimed_n;

static Grant pend[MAX_GRANT];
static int pend_n;
static DWORD grant_next_tick;
static int give_ok, give_fail, grant_total;

static char live_map[20], prev_map[20];
static DWORD inv_ptr;                  /* InventoryManager of the current level (set by the walker) */
static DWORD player_ptr, ctrl_ptr, gi_ptr, atlas_ptr;
static float ppos[3];
#define px ppos[0]
#define py ppos[1]
#define pz ppos[2]
static int scope_mask = 0xFF;         /* paliers actifs (bit = tier) */
static int strip_on = 0;              /* active par le client (cfg) */
static int victory;
/* morts (puis retour) et sauvegardes rechargees : le client redonne alors les objets recus */
static volatile long reload_n;
static int was_dead;
static int atlas_seen_alive;
static int ls_base = -1, ls_last;
static DWORD pe_fn, f_give, player_since, player_seen;
static DWORD cls_cls_ptr;             /* pointeur de la classe "Class" */

static char (*ncache)[40];
/* Les cases de GNames sont liberees puis reutilisees aux changements de niveau : le cache est
   revalide une fois par passe du walker (name_gen). */
static unsigned nstamp[NAME_CACHE];
static volatile unsigned name_gen = 1;

/* ------------------------------------------------------------------ utilitaires */
static void log_line(const char *text)
{
    WCHAR path[MAX_PATH];
    HANDLE file;
    DWORD wrote, n;
    n = GetModuleFileNameW(self_module, path, MAX_PATH);
    while (n > 0 && path[n - 1] != L'\\')
        n--;
    path[n] = 0;
    lstrcatW(path, L"bs1live.log");
    file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS,
                       FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE)
        return;
    WriteFile(file, text, lstrlenA(text), &wrote, NULL);
    WriteFile(file, "\r\n", 2, &wrote, NULL);
    CloseHandle(file);
}

static int rd(DWORD addr, void *dst, SIZE_T n)
{
    SIZE_T got = 0;
    if (addr < 0x10000 || addr > ADDR_MAX)
        return 0;
    return ReadProcessMemory(GetCurrentProcess(), (LPCVOID)addr, dst, n, &got) && got == n;
}
static int rd32(DWORD addr, DWORD *out) { return rd(addr, out, 4); }
static int wr(DWORD addr, const void *src, SIZE_T n)
{
    SIZE_T got = 0;
    if (addr < 0x10000 || addr > ADDR_MAX)
        return 0;
    return WriteProcessMemory(GetCurrentProcess(), (LPVOID)addr, src, n, &got) && got == n;
}

static int starts(const char *t, const char *p)
{
    while (*p && *t == *p) { t++; p++; }
    return *p == 0;
}

static void ensure_exe(void)
{
    if (!exe_base)
        exe_base = (BYTE *)GetModuleHandleA(NULL);
}

/* GNames : entree (pointeur) -> nom UTF-16 a +16 */
static const char *gname(DWORD index)
{
    DWORD e;
    WCHAR w[40];
    int i;
    if ((int)index < 0 || (int)index >= gn_num || index >= NAME_CACHE || !gn_data)
        return NULL;
    {
        unsigned gen = name_gen;
        char fresh[40];
        if (ncache[index][0] && nstamp[index] == gen)
            return ncache[index];
        if (!rd32(gn_data + index * 4, &e) || !e || !rd(e + 16, w, sizeof w - 2)) {
            ncache[index][0] = 0;
            return NULL;
        }
        w[39] = 0;
        for (i = 0; i < 39 && w[i]; i++)
            fresh[i] = (w[i] < 127 && w[i] > 31) ? (char)w[i] : '?';
        fresh[i] = 0;
        /* on n'ecrit que si le nom a change : le thread du jeu lit le meme cache */
        if (lstrcmpA(ncache[index], fresh) != 0)
            memcpy(ncache[index], fresh, i + 1);
        nstamp[index] = gen;
    }
    return ncache[index][0] ? ncache[index] : NULL;
}

/* nom de l'objet avec suffixe d'instance (Number>=2 -> _(Number-1)) */
static int oname(DWORD obj, char *dst, int cap)
{
    DWORD idx, num;
    const char *s;
    if (!rd32(obj + OFF_NAME, &idx) || !rd32(obj + OFF_NUM, &num))
        return 0;
    s = gname(idx);
    if (!s)
        return 0;
    if ((int)num >= 2)
        {
        char full[80];
        wsprintfA(full, "%.60s_%d", s, (int)num - 1);
        lstrcpynA(dst, full, cap);
    }
    else
        lstrcpynA(dst, s, cap);
    return 1;
}
static DWORD oclass(DWORD obj) { DWORD c = 0; rd32(obj + OFF_CLASS, &c); return c; }
static DWORD oouter(DWORD obj) { DWORD c = 0; rd32(obj + OFF_OUTER, &c); return c; }

static int is_bs1_map(const char *m)
{
    int i;
    for (i = 0; BS1_MAPS[i]; i++)
        if (lstrcmpA(BS1_MAPS[i], m) == 0)
            return 1;
    return 0;
}

/* remonte la chaine d'outers : path = noms sous la map ; renvoie 0 si la racine n'est pas une map BS1 */
static int path_of(DWORD obj, char *map, int mapcap, char *path, int pathcap, char *parent, int parentcap)
{
    DWORD chain[8];
    int n = 0, i;
    DWORD o = obj;
    char nm[48];
    path[0] = 0;
    if (parent)
        parent[0] = 0;
    while (o && n < 8) {
        chain[n++] = o;
        o = oouter(o);
    }
    if (n < 2)
        return 0;
    if (!oname(chain[n - 1], nm, sizeof nm) || !is_bs1_map(nm))
        return 0;
    lstrcpynA(map, nm, mapcap);
    for (i = n - 2; i >= 0; i--) {
        if (!oname(chain[i], nm, sizeof nm))
            return 0;
        if (path[0])
            lstrcatA(path, ".");
        if (lstrlenA(path) + lstrlenA(nm) >= pathcap - 1)
            return 0;
        lstrcatA(path, nm);
    }
    if (parent) {
        /* parent = path moins le dernier segment */
        char *dot = strrchr(path, '.');
        if (dot) {
            int len = (int)(dot - path);
            if (len > parentcap - 1)
                len = parentcap - 1;
            memcpy(parent, path, len);
            parent[len] = 0;
        } else
            parent[0] = 0;
    }
    return 1;
}

/* ------------------------------------------------------------------ cache classe -> ligne de table */
typedef struct ClsCache { DWORD ptr, nidx; int tier, kind, ai; char name[32]; } ClsCache;
static ClsCache ccache[16384];

/* 1 = ennemi a butin (splicer, Big Daddy), 2 = camera/tourelle (butin jamais un check), 0 = autre */
static int is_enemy_class(DWORD c)
{
    char nm[64];
    int k;
    for (k = 0; c && k < 20; k++) {
        if (!oname(c, nm, sizeof nm))
            break;
        if (lstrcmpA(nm, "Aggressor") == 0 || strstr(nm, "Protector"))
            return 1;
        if (lstrcmpA(nm, "SecurityElement") == 0)
            return 2;
        if (!rd32(c + OFF_SUPER, &c))
            break;
    }
    return 0;
}

static DWORD mach_off(const char *cls)
{
    return starts(cls, "PlaceableVendingStation") ? OFF_VEND_BOUGHT : OFF_MACH_USED;
}

static ClsCache *cls_info(DWORD clsptr)
{
    unsigned h = (clsptr >> 4) & 16383u;
    int probe;
    for (probe = 0; probe < 16384; probe++, h = (h + 1) & 16383u) {
        ClsCache *c = &ccache[h];
        DWORD nidx = 0;
        if (c->ptr == clsptr) {
            /* apres un changement de niveau la meme adresse peut porter une autre classe */
            if (rd32(clsptr + OFF_NAME, &nidx) && nidx == c->nidx && c->name[0]) {
                const char *now = gname(nidx);
                if (now && strncmp(now, c->name, sizeof c->name - 1) == 0)
                    return c;
            }
            c->ptr = 0;
        }
        if (c->ptr == 0) {
            char nm[48];
            const ClsRow *r;
            c->ptr = clsptr;
            c->name[0] = 0;
            c->nidx = 0;
            rd32(clsptr + OFF_NAME, &c->nidx);
            c->tier = -1;
            c->kind = -1;
            c->ai = is_enemy_class(clsptr);
            if (oname(clsptr, nm, sizeof nm)) {
                lstrcpynA(c->name, nm, sizeof c->name);
                for (r = CLS_TABLE; r->name; r++)
                    if (lstrcmpA(r->name, nm) == 0) {
                        c->tier = r->tier;
                        c->kind = r->kind;
                        break;
                    }
            }
            return c;
        }
    }
    return NULL;
}

/* ------------------------------------------------------------------ scan GNames / GObjects */
static int try_scan(void)
{
    DWORD d, n, m;
    char nm[48];
    ensure_exe();
    if (!exe_base)
        return 0;
    if (!rd32((DWORD)exe_base + GNAMES_RVA, &d) || !rd32((DWORD)exe_base + GNAMES_RVA + 4, &n) || !d
        || (int)n < 20000 || (int)n > 500000) {
        scan_state = "gnames";
        return 0;
    }
    gn_data = d;
    gn_num = (int)n;
    if (!rd32((DWORD)exe_base + GOBJECTS_RVA, &d) || !rd32((DWORD)exe_base + GOBJECTS_RVA + 4, &m) || !d
        || (int)m < 20000 || (int)m > 1000000) {
        scan_state = "gobjects";
        return 0;
    }
    go_data = d;
    go_num = (int)m;
    /* validation : l'objet 1 est "ByteProperty" de classe "Class" */
    {
        DWORD o1;
        if (!rd32(go_data, &o1) || !oname(o1, nm, sizeof nm) || lstrcmpA(nm, "Core") != 0) {
            scan_state = "layout";
            return 0;
        }
        /* classe "Class" = classe de l'objet de classe "Actor" ; on la retrouve via la classe de ByteProperty->super */
    }
    scan_state = "ok";
    return 1;
}

/* ------------------------------------------------------------------ nom AP par conteneur */
/* La classe CureForCancer est partagee par tous les conteneurs : son FriendlyName est reecrit avec le
   libelle "Joueur - Objet" du conteneur le plus proche.  La chaine est reecrite sur place (jamais
   reallouee) ; la longueur disponible vient du remplissage fait par tools/ap_names.py. */
#define MAX_LABELS 2048
#define LABEL_LEN 64
#define OFF_CLS_DEFAULTS 0x54C
#define OFF_FRIENDLY 0x50
typedef struct Label { char map[20]; char path[PATH_LEN]; char text[LABEL_LEN]; } Label;
static Label labels[MAX_LABELS];
static int label_n;
static DWORD cure_obj[8];
static volatile int cure_n;

static const char *label_find(const char *map, const char *path)
{
    int i;
    for (i = 0; i < label_n; i++)
        if (lstrcmpA(labels[i].path, path) == 0 && lstrcmpA(labels[i].map, map) == 0)
            return labels[i].text;
    return NULL;
}

static void label_set(const char *map, const char *path, const char *text)
{
    Label *l = NULL;
    int i;
    for (i = 0; i < label_n && !l; i++)
        if (lstrcmpA(labels[i].path, path) == 0 && lstrcmpA(labels[i].map, map) == 0)
            l = &labels[i];
    if (!l) {
        if (label_n >= MAX_LABELS)
            return;
        l = &labels[label_n++];
        lstrcpynA(l->map, map, sizeof l->map);
        lstrcpynA(l->path, path, PATH_LEN);
    }
    lstrcpynA(l->text, text, LABEL_LEN);
}

static void write_name(DWORD obj, const char *text)
{
    DWORD s[3];                          /* FString : donnees, longueur (zero compris), capacite */
    WCHAR now[LABEL_LEN + 1], want[LABEL_LEN + 1];
    int n;
    if (!obj || !rd(obj + OFF_FRIENDLY, s, sizeof s) || s[2] < 12 || s[2] > 256 || s[1] > s[2])
        return;                          /* fichier de langue non rempli : on ne touche a rien */
    for (n = 0; text[n] && n < LABEL_LEN - 1 && n < (int)s[2] - 1; n++)
        want[n] = (unsigned char)text[n];
    /* complete par des espaces : le jeu copie ce nom (taille exacte) quand il cree l'objet ;
       sans cela la copie serait trop courte pour recevoir les noms suivants */
    while (n < LABEL_LEN - 1 && n < (int)s[2] - 1)
        want[n++] = ' ';
    want[n++] = 0;
    if ((int)s[1] == n && rd(s[0], now, n * 2) && memcmp(now, want, n * 2) == 0)
        return;
    if (wr(s[0], want, n * 2))
        wr(obj + OFF_FRIENDLY + 4, &n, 4);
}

/* ------------------------------------------------------------------ scan monde (thread walker, lecture seule) */
static int in_scope(int tier) { return (scope_mask >> tier) & 1; }

/* vrai si le conteneur appartient a un Pawn autre que le joueur (corps d'un ennemi) */
static int owned_by_enemy(DWORD obj)
{
    int depth, k;
    char nm[48];
    DWORD o = oouter(obj);
    for (depth = 0; o && depth < 4; depth++, o = oouter(o)) {
        DWORD c = oclass(o);
        for (k = 0; c && k < 16; k++) {
            if (!oname(c, nm, sizeof nm) || lstrcmpA(nm, "ShockPlayer") == 0)
                break;
            if (lstrcmpA(nm, "Pawn") == 0)
                return 1;
            if (!rd32(c + OFF_SUPER, &c))
                break;
        }
    }
    return 0;
}

static int claimed_has(const char *map, const char *path);

/* Corps d'ennemi fouille : prochain EnemyCorpse_N libre du niveau (le serveur ignore ceux hors du seed). */
static int next_corpse(const char *map, char *path)
{
    int k;
    for (k = 1; k <= 10; k++) {
        wsprintfA(path, "EnemyCorpse_%d", k);
        if (!claimed_has(map, path))
            return 1;
    }
    return 0;
}

/* Sauvegardes faites avec les versions qui partageaient une spec entre slots : au rechargement, le slot
   pointe vers un objet quelconque (vu au plantage du 2026-12-04 : une porte, MedicalDoors_7) et ouvrir le
   conteneur plante le jeu.  Tout slot dont la "spec" n'en est pas une est remis a vide. */
static int slot_repaired;

static void repair_slot(DWORD slot)
{
    DWORD spec, cls = 0, idx = 0, back = 0, none = 0;
    char nm[48];
    int ok = 0;
    if (!rd32(slot + 0x40, &spec) || !spec)
        return;
    /* objet encore present dans GObjects (index a +4) ? */
    if (rd32(spec + 4, &idx) && idx < (DWORD)go_num && rd32(go_data + idx * 4, &back) && back == spec) {
        if (!rd32(spec + OFF_CLASS, &cls) || !oname(cls, nm, sizeof nm))
            return;                      /* illisible : on ne touche a rien */
        ok = strstr(nm, "Specification") != NULL;
    }
    if (!ok && wr(slot + 0x40, &none, 4))
        slot_repaired++;
}

/* ------------------------------------------------------------------ no drunk effect */
/* Alcohol shows a double-vision screen effect driven by a DoubleVisionFXSettings object
   (Engine.DoubleVisionEffect).  Both magnitudes are forced to 0; EVE loss and healing are untouched.
   Offsets read live while drunk (2026-12-04): constant 0.05, variable 0.05, spin speed 0.7. */
#define OFF_DV_CONSTANT 0x8C            /* DoubleVisionConstantMagnitude, then VariableMagnitude */

static void sober_up(DWORD effect)
{
    float mag[2], zero[2] = {0.0f, 0.0f};
    if (rd(effect + OFF_DV_CONSTANT, mag, sizeof mag)
        && mag[0] >= 0.0f && mag[0] < 10.0f && mag[1] >= 0.0f && mag[1] < 10.0f
        && (mag[0] > 0.0f || mag[1] > 0.0f)
        && wr(effect + OFF_DV_CONSTANT, zero, sizeof zero))
        log_line("ivresse : double vision coupee");
}

static void scan_world(void)
{
    int i, out = trk_cur ^ 1, n = 0;
    DWORD ptr;
    DWORD hdr[14];
    DWORD new_player = 0, new_ctrl = 0, new_gi = 0, new_atlas = 0;
    DWORD gi_c[8], at_c[8];
    char gi_m[8][20], at_m[8][20], pl_map[20];
    int gi_n = 0, at_n = 0;
    DWORD inv_c[8];
    char inv_m[8][20];
    int inv_n = 0;
    pl_map[0] = 0;
    int cnt_new = 0;
    DWORD found[8];
    int found_n = 0;
    static DWORD foes[512], loot[512];
    static unsigned char foe_ai[512];
    int foe_n = 0;

    memset(&trk[out][0], 0, sizeof(Track) * 0);
    for (i = 0; i < go_num; i++) {
        ClsCache *ci;
        Track *t;
        if (!rd32(go_data + (DWORD)i * 4, &ptr) || !ptr)
            continue;
        if (!rd(ptr, hdr, sizeof hdr))
            continue;
        if (hdr[OFF_CLASS / 4] < 0x10000)
            continue;
        ci = cls_info(hdr[OFF_CLASS / 4]);
        if (!ci)
            continue;
        if (ci->tier < 0) {
            DWORD box;
            if (ci->name[0] == 'L' && lstrcmpA(ci->name, "LootSlot") == 0)
                repair_slot(ptr);
            if (ci->name[0] == 'D' && (lstrcmpA(ci->name, "DoubleVisionFXSettings") == 0
                                       || lstrcmpA(ci->name, "DoubleVisionEffect") == 0))
                sober_up(ptr);
            if (ci->ai && foe_n < 512 && rd32(ptr + OFF_PAWN_CONT, &box) && box) {
                foes[foe_n] = ptr;
                foe_ai[foe_n] = (unsigned char)ci->ai;
                loot[foe_n++] = box;
            }
            /* classes speciales (une fois par nom, quelques centaines d'objets au plus) */
            const char *cn = ci->name;
            if (cn[0] == 'C' && lstrcmpA(cn, "CureForCancer") == 0 && found_n < 8)
                found[found_n++] = ptr;
            if (cn[0] == 'I' && inv_n < 8 && lstrcmpA(cn, "InventoryManager") == 0) {
                char nm[48], path[PATH_LEN];
                if (oname(ptr, nm, sizeof nm) && !starts(nm, "Default")
                    && path_of(ptr, inv_m[inv_n], 20, path, sizeof path, NULL, 0))
                    inv_c[inv_n++] = ptr;
            }
            if (cn[0] == 'S' && (lstrcmpA(cn, "ShockPlayer") == 0 || lstrcmpA(cn, "ShockPlayerController") == 0
                                 || lstrcmpA(cn, "ShockGameInfo") == 0 || lstrcmpA(cn, "SpawnedAtlas") == 0)) {
                char nm[48], map[20], path[PATH_LEN];
                if (!oname(ptr, nm, sizeof nm) || starts(nm, "Default"))
                    continue;
                if (!path_of(ptr, map, sizeof map, path, sizeof path, NULL, 0))
                    continue;
                if (cn[5] == 'P' && cn[6] == 'l' && cn[11] == 0) {
                    new_player = ptr;
                    lstrcpynA(pl_map, map, sizeof pl_map);
                } else if (cn[5] == 'P')
                    new_ctrl = ptr;
                else if (cn[5] == 'G') {
                    if (gi_n < 8) { gi_c[gi_n] = ptr; lstrcpynA(gi_m[gi_n], map, 20); gi_n++; }
                } else {
                    if (at_n < 8) { at_c[at_n] = ptr; lstrcpynA(at_m[at_n], map, 20); at_n++; }
                }
            }
            continue;
        }
        if (n >= MAX_TRACK)
            break;
        t = &trk[out][n];
        {
            char map[20], path[PATH_LEN], parent[PATH_LEN];
            if (!path_of(ptr, map, sizeof map, path, sizeof path, parent, sizeof parent))
                continue;
            memset(t, 0, sizeof *t);
            lstrcpynA(t->map, map, sizeof t->map);
            lstrcpynA(t->path, path, PATH_LEN);
            lstrcpynA(t->parent, parent, PATH_LEN);
        }
        t->ptr = ptr;
        t->cls = hdr[OFF_CLASS / 4];
        t->kind = (unsigned char)ci->kind;
        t->tier = (unsigned char)ci->tier;
        lstrcpynA(t->cname, ci->name, sizeof t->cname);
        if (t->kind == K_CONTAINER)
            t->enemy = (unsigned char)owned_by_enemy(ptr);
        if (t->kind != K_CONTAINER)
            rd(ptr + OFF_LOC, &t->x, 12);
        else if (t->parent[0])               /* sous-objet : position de l'acteur (corps, coffre) */
            rd(oouter(ptr) + OFF_LOC, &t->x, 12);
        if (t->kind == K_MACHINE) {
            DWORD u = 0;
            rd32(ptr + mach_off(ci->name), &u);
            t->base = (int)u;
        }
        cnt_new++;
        n++;
    }
    {
        int a, b;
        for (a = 0; a < n; a++) {
            Track *c = &trk[out][a];
            if (c->kind != K_CONTAINER)
                continue;
            for (b = 0; b < foe_n; b++)
                if (loot[b] == c->ptr) {
                    if (foe_ai[b] == 2) {
                        c->kind = K_ANIMATED;   /* ignore : ni icone ni check */
                        break;
                    }
                    c->enemy = 1;
                    c->owner = foes[b];
                    rd(foes[b] + OFF_LOC, &c->x, 12);
                    break;
                }
        }
    }
    EnterCriticalSection(&lock);
    /* conserve l'etat (done/stripped/base) des objets deja suivis (meme ptr) */
    {
        int a, b, old = trk_cur;
        for (a = 0; a < n; a++)
            for (b = 0; b < trk_n[old]; b++)
                if (trk[old][b].ptr == trk[out][a].ptr && trk[old][b].cls == trk[out][a].cls) {
                    trk[out][a].done = trk[old][b].done;
                    trk[out][a].stripped = trk[old][b].stripped;
                    trk[out][a].alive = trk[old][b].alive;
                    trk[out][a].base = trk[old][b].base;
                    trk[out][a].corpse = trk[old][b].corpse;
                    trk[out][a].had = trk[old][b].had;
                    if (trk[old][b].enemy) {  /* cadavre disparu : reste un butin d'ennemi */
                        trk[out][a].enemy = 1;
                        if (!trk[out][a].owner) {
                            trk[out][a].x = trk[old][b].x;
                            trk[out][a].y = trk[old][b].y;
                            trk[out][a].z = trk[old][b].z;
                        }
                    }
                    break;
                }
    }
    trk_n[out] = n;
    trk_cur = out;
    memcpy(cure_obj, found, sizeof(DWORD) * found_n);
    cure_n = found_n;
    {
        int q;
        for (q = 0; q < gi_n; q++)
            if (lstrcmpA(gi_m[q], pl_map) == 0)
                new_gi = gi_c[q];
        for (q = 0; q < at_n; q++)
            if (lstrcmpA(at_m[q], pl_map) == 0)
                new_atlas = at_c[q];
        inv_ptr = 0;
        for (q = 0; q < inv_n; q++)
            if (lstrcmpA(inv_m[q], pl_map) == 0)
                inv_ptr = inv_c[q];
    }
    if (new_player != player_seen) {
        player_seen = new_player;
        player_since = GetTickCount();
    }
    player_ptr = new_player;
    ctrl_ptr = new_ctrl;
    atlas_ptr = new_atlas;
    gi_ptr = new_gi;
    if (new_player) {
        char nm[48];
        char map[20], path[PATH_LEN];
        (void)nm; (void)path;
        if (path_of(new_player, map, sizeof map, path, sizeof path, NULL, 0))
            lstrcpynA(live_map, map, sizeof live_map);
        {
            /* nouveau pawn dans le MEME niveau = sauvegarde rechargee (un changement de niveau change la map) */
            static DWORD last_pawn;
            static char last_map[20];
            if (live_map[0]) {
                if (last_pawn && new_player != last_pawn && lstrcmpA(last_map, live_map) == 0) {
                    InterlockedIncrement(&reload_n);
                    was_dead = 0;
                    log_line("rechargement detecte");
                }
                last_pawn = new_player;
                lstrcpynA(last_map, live_map, sizeof last_map);
            }
        }
    }
    LeaveCriticalSection(&lock);
    (void)cnt_new;
}

/* ------------------------------------------------------------------ claimed (dedup) */
static int claimed_has(const char *map, const char *path)
{
    char key[100];
    int i;
    wsprintfA(key, "%s|%s", map, path);
    for (i = 0; i < claimed_n; i++)
        if (lstrcmpA(claimed[i], key) == 0)
            return 1;
    return 0;
}
static void claimed_add(const char *map, const char *path)
{
    if (claimed_n >= MAX_CLAIMED)
        return;
    wsprintfA(claimed[claimed_n++], "%.19s|%.78s", map, path);
}

static int emit_check(const char *map, const char *path, const char *kind)
{
    char line[160];
    if (claimed_has(map, path))
        return 1;
    if (queue_n >= MAX_QUEUE)
        return 0;          /* file pleine : on re-essaiera (jamais de check perdu) */
    claimed_add(map, path);
    lstrcpynA(queue[queue_n].map, map, 20);
    lstrcpynA(queue[queue_n].path, path, PATH_LEN);
    lstrcpynA(queue[queue_n].kind, kind, 12);
    queue_n++;
    wsprintfA(line, "check %s %s (%s)", map, path, kind);
    log_line(line);
    return 1;
}

/* ------------------------------------------------------------------ ProcessEvent / grants */
typedef void (__attribute__((thiscall)) *PeFn)(DWORD self, DWORD func, void *parms, void *result);

static void call_pe(DWORD obj, DWORD function, void *parms)
{
    DWORD result = 0;
    if (!obj || !function || !pe_fn)
        return;
    /* UObject::ProcessEvent(UFunction*, void* Parms, void* Result) : thiscall, pile nettoyee par l'appele */
    ((PeFn)pe_fn)(obj, function, parms, &result);
}

/* cherche une classe (objet de classe "Class") par nom dans GObjects */
static DWORD find_class(const char *want)
{
    int i;
    DWORD ptr, cls;
    char nm[48], cn[16];
    for (i = 0; i < go_num; i++) {
        if (!rd32(go_data + (DWORD)i * 4, &ptr) || !ptr)
            continue;
        cls = oclass(ptr);
        if (!cls_cls_ptr) {
            if (oname(cls, cn, sizeof cn) && lstrcmpA(cn, "Class") == 0 && oname(ptr, nm, sizeof nm)
                && lstrcmpA(nm, "Actor") == 0) {
                cls_cls_ptr = cls;
            } else
                continue;
        }
        if (cls != cls_cls_ptr)
            continue;
        if (oname(ptr, nm, sizeof nm) && lstrcmpA(nm, want) == 0)
            return ptr;
    }
    return 0;
}

static struct { char name[40]; DWORD ptr; } clscache[192];
static int clscache_n;

static DWORD find_class_cached(const char *want)
{
    int i;
    DWORD p;
    for (i = 0; i < clscache_n; i++)
        if (lstrcmpA(clscache[i].name, want) == 0) {
            char nm[48];
            if (oname(clscache[i].ptr, nm, sizeof nm) && lstrcmpA(nm, want) == 0)
                return clscache[i].ptr;
            /* classe dechargee avec son niveau : on la recherche a nouveau */
            p = find_class(want);
            if (p)
                clscache[i].ptr = p;
            return p;
        }
    p = find_class(want);
    if (p && clscache_n < 192) {
        lstrcpynA(clscache[clscache_n].name, want, 40);
        clscache[clscache_n].ptr = p;
        clscache_n++;
    }
    return p;
}

static DWORD find_function(const char *fname, const char *owner)
{
    int i;
    DWORD ptr, outer;
    char nm[48], on[48], cn[16];
    for (i = 0; i < go_num; i++) {
        if (!rd32(go_data + (DWORD)i * 4, &ptr) || !ptr)
            continue;
        if (!oname(oclass(ptr), cn, sizeof cn) || lstrcmpA(cn, "Function") != 0)
            continue;
        if (!oname(ptr, nm, sizeof nm) || lstrcmpA(nm, fname) != 0)
            continue;
        outer = oouter(ptr);
        if (outer && oname(outer, on, sizeof on) && lstrcmpA(on, owner) == 0)
            return ptr;
    }
    return 0;
}

/* Do NOT call InventoryManager.GetNumberOfItems through ProcessEvent: it never answered and crashed the
   game after a reload (full dump 2026-12-04, exe+0x37514D). */

static int resolve_pe(void);

static void do_grant(const Grant *g)
{
    DWORD p = player_ptr;
    char line[120];
    if (!p) {
        give_fail++;
        return;
    }
    if (g->kind == G_TAKE) {
        /* retrait d'un objet porte en trop (Lot 192 impossible a ramasser, 2026-12-05) */
        static DWORD f_take;
        DWORD parms[2];
        if (!f_take)
            f_take = find_function("UseUpItem", "ShockPlayer");
        if (!f_take || !g->cls || !resolve_pe()) {
            give_fail++;
            return;
        }
        parms[0] = g->cls;
        parms[1] = (DWORD)g->amount;
        call_pe(p, f_take, parms);
        wsprintfA(line, "retrait %s x%d", g->name, g->amount);
        log_line(line);
        give_ok++;
        return;
    }
    if (g->kind == G_CLASS) {
        DWORD parms[2];
        if (!f_give)
            f_give = find_function("GiveItemClass", "ShockPlayer");
        if (!f_give || !g->cls) {
            wsprintfA(line, "give miss %s", g->name);
            log_line(line);
            give_fail++;
            return;
        }
        parms[0] = (DWORD)g->amount;
        parms[1] = g->cls;
        call_pe(p, f_give, parms);
    } else if (g->kind == G_CREDITS) {
        DWORD v = 0, mx = 99999;
        rd32(p + OFF_P_CREDITS, &v);
        rd32(p + OFF_P_MAXCREDITS, &mx);
        if (mx < 100 || mx > 9999999)
            mx = 99999;
        v += (DWORD)g->amount;
        if (v > mx)
            v = mx;
        wr(p + OFF_P_CREDITS, &v, 4);
    } else if (g->kind == G_ADAM) {
        DWORD v = 0;
        rd32(p + OFF_P_ADAM, &v);
        v += (DWORD)g->amount;
        wr(p + OFF_P_ADAM, &v, 4);
    } else if (g->kind == G_EVE) {
        float v = 0, mx = 200;
        rd(p + OFF_P_EVE, &v, 4);
        rd(p + OFF_P_MAXEVE, &mx, 4);
        v += (float)g->amount;
        if (v > mx)
            v = mx;
        wr(p + OFF_P_EVE, &v, 4);
    } else if (g->kind == G_HEALTH_DRAIN) {
        float hp = 0;
        rd(p + OFF_P_HEALTH, &hp, 4);
        hp = hp > 40 ? hp * 0.5f : 20.0f;
        wr(p + OFF_P_HEALTH, &hp, 4);
    } else if (g->kind == G_EVE_DRAIN) {
        float z = 0;
        wr(p + OFF_P_EVE, &z, 4);
    }
    give_ok++;
    wsprintfA(line, "give ok %s x%d", g->name, g->amount);
    log_line(line);
}

/* ProcessEvent via la vtable du joueur (slot 3), comme le moteur ; repli sur le RVA valide en live */
static int resolve_pe(void)
{
    DWORD vt = 0, slot = 0;
    if (!player_ptr)
        return 0;
    if (rd32(player_ptr, &vt) && vt && rd32(vt + 12, &slot) && slot >= (DWORD)exe_base
        && slot < (DWORD)exe_base + 0x02000000u) {
        pe_fn = slot;
        return 1;
    }
    ensure_exe();
    pe_fn = (DWORD)exe_base + PE_RVA;
    return 1;
}

/* ------------------------------------------------------------------ tick (thread du jeu) */
static float dist2(const Track *t)
{
    float dx = t->x - px, dy = t->y - py, dz = t->z - pz;
    return dx * dx + dy * dy + dz * dz;
}

/* Remplacement du loot d'un objet au sol : le modele reste, mais le ramassage ne donne
   que 1 dollar ; l'item de l'Archipelago arrive par grant.
   Pickup.LootSlot(+0x564) -> LootSlot.LootSpec(+0x40) -> LootItemSpecification.ItemClass(+0x4C).
   Seules les classes listees sont remplacees : jamais wrench, cles, plasmids, objets de quete. */
static const char *SWAPPABLE[] = {
    "PistolPickupItem", "MachineGunPickupItem", "ShotgunPickupItem", "ChemicalThrowerPickupItem",
    "CrossbowPickupItem", "GrenadeLauncherPickupItem",
    "Pistol_Bullet", "Pistol_AntiPersonnel", "Pistol_ArmorPiercing", "MachineGun_Bullet",
    "MachineGun_ArmorPiercingBullet", "MachineGun_FrozenBullet", "Shotgun_00Buck", "Shotgun_IonicBuck",
    "Shotgun_HighExplosiveBuck", "Crossbow_Bolt", "Crossbow_SuperHeatedBolt", "Crossbow_TrapBolt",
    "Crossbow_DiseaseBolt", "GrenadeLauncher_FragGrenade", "GrenadeLauncher_StickyGrenade",
    "GrenadeLauncher_RPG", "ChemicalThrower_Kerosene", "ChemicalThrower_LiquidNitrogen",
    "ChemicalThrower_IonicGel", "Film",
    "MedHypo", "BioAmmoHypo", "bandages", "AutoHack",
    "Beer", "Wine", "Vodka", "Whiskey", "Gin", "Absinthe", "brandy", "scotch", "chips", "Powerbar",
    "Twinkie", "cigarettes", "pipe", "Coffee", NULL
};

/* Armes completes et toniques poses au sol : ils viennent d'Archipelago, donc remplaces eux aussi quand
   l'emplacement est dans la seed.  Jamais les plasmides, la cle a molette, l'appareil photo ni les quetes. */
static const char *STRIP_GEAR[] = {
    "PistolAndStandardBullet", "MachineGunAndStandardBullet", "ShotgunAnd00Buck", "GrenadeLauncherAndFragGrenades",
    "ChemicalThrowerAndNapalm", "CrossbowAndStandardBolt", "AlarmExpert", "ArmorWeaknessFinder",
    "ArmoredBody", "AsbestosBody", "BioAmmoEfficiency", "BioAmmoPoolBoost",
    "BloodLust", "BoltRecoverySpecialist", "BoozeHound", "ChameleonBlood",
    "ChargedBursts", "ChargedBurstsTwo", "ChemicalThrowerAmmoSpecialist", "Chemosynthesis",
    "ColdResistance", "CriticalHitBonus", "CrossbowAmmoSpecialist", "Deconstructionist",
    "DeepResearcher", "DevastatingCriticalHits", "DiseaseImmunity", "DurableBees",
    "EfficientCrafter", "ElectricBody", "ElectronicsExpert", "ExtendedShutdown",
    "EyeForDetail", "EyeForDetailTwo", "FastEquipper", "FastReloader",
    "FastTwitch", "FastTwitchTwo", "FreezingNimbus", "GasVentRegeneration",
    "GathererMimic", "GeneticHacker", "GlowingBody", "GrenadeLauncherAmmoSpecialist",
    "HackingExpert", "HealthPoolBoost", "HealthyConsumer", "HealthyConsumerThree",
    "HeatSeekingRPGs", "HighExplosiveBuckshot", "HypoMetabolizer", "ImprovisationalGenius",
    "LargerHackingHand", "MachineBully", "MachineGunAmmoSpecialist", "MedHypoOmnisynthesis",
    "MedicineFriendly", "MeleeMaster", "MeleeMasterTwo", "NearSightedCameras",
    "OrganicPockets", "PhotosensitiveSecretions", "PistolAmmoSpecialist", "PlasmidHypoGuru",
    "PlasmidSynergy", "ProlificCrafter", "Rechargeable", "RecyclingExpert",
    "SecuritySystemsExpert", "SecuritySystemsExpertTwo", "ShorterAlarm", "ShotgunAmmoSpecialist",
    "ShowMeTheCones", "SlowFlow", "SneakAttack", "StationExpert",
    "SteadyHand", "SuperCooled", "SuperCooledFrozenBullets", "SuperHeated",
    "SuperHeatedBolts", "ThoroughScavenger", "TileRotation", "TwoRoundBurst",
    "VendingExpert", "VulnerabilityKnowledge", "AlarmExpertTwo", "ArmoredBodyTwo",
    "AsbestosBodyTwo", "BioAmmoPoolBoostTwo", "BioAmmoPoolBoostThree", "ChemosynthesisTwo",
    "DeepResearcherTwo", "ElectricBodyTwo", "ElectronicsExpertTwo", "ExtendedShutdownTwo",
    "FreezingNimbusTwo", "GeneticHackerTwo", "GeneticHackerThree", "HackingExpertTwo",
    "HealthPoolBoostTwo", "HealthPoolBoostThree", "HealthyConsumerTwo", "MachineBullyTwo",
    "MedHypoOmnisynthesisTwo", "MedicineFriendlyTwo", "MedicineFriendlyThree", "NearSightedCamerasTwo",
    "RechargeableTwo", "RecyclingExpertTwo", "ShorterAlarmTwo", "SlowFlowTwo",
    "SneakAttackTwo", "StationExpertTwo", "SuperHeatedTwo", "VendingExpertTwo",
    NULL
};

static int swap_pickup_loot(DWORD pickup, int gear)
{
    DWORD slot, spec, loot, cls, money;
    char nm[48];
    int i;
    if (!rd32(pickup + OFF_PICK_LOOT, &slot) || !slot)
        return 0;
    if (!rd32(slot + 0x40, &spec) || !spec || !rd32(slot + 0x44, &loot) || loot)
        return 0;                       /* deja tire : on n'y touche pas */
    if (!oname(oclass(spec), nm, sizeof nm) || lstrcmpA(nm, "LootItemSpecification") != 0)
        return 0;
    if (!rd32(spec + 0x4C, &cls) || !cls || !oname(cls, nm, sizeof nm))
        return 0;
    for (i = 0; SWAPPABLE[i]; i++)
        if (lstrcmpA(nm, SWAPPABLE[i]) == 0)
            break;
    if (!SWAPPABLE[i]) {
        if (!gear)
            return 0;
        for (i = 0; STRIP_GEAR[i]; i++)
            if (lstrcmpA(nm, STRIP_GEAR[i]) == 0)
                break;
        if (!STRIP_GEAR[i])
            return 0;
    }
    money = find_class_cached("Credits");
    if (!money)
        return 0;
    wr(spec + 0x4C, &money, 4);
    return 1;
}

/* Icone AP : dans un conteneur qui est un check actif et jamais fouille, UN objet devient
   CureForCancer (classe jamais placee par le jeu, presente dans chaque niveau ; son icone est remplacee
   par tools/build_icons.py).  Seul un LootItemSpecification appartenant a son propre LootSlot est modifie :
   les specs partagees et les tables de loot ne sont pas touchees. */
static DWORD ap_marker_class(const char *map)
{
    static DWORD ptr;
    static char for_map[20];
    int i;
    DWORD p, o;
    char nm[48];
    if (lstrcmpA(for_map, map) == 0
        && (!ptr || (oname(ptr, nm, sizeof nm) && lstrcmpA(nm, "CureForCancer") == 0)))
        return ptr;
    ptr = 0;
    lstrcpynA(for_map, map, sizeof for_map);
    for (i = 0; i < go_num; i++) {
        if (!rd32(go_data + (DWORD)i * 4, &p) || !p)
            continue;
        if (!oname(p, nm, sizeof nm) || lstrcmpA(nm, "CureForCancer") != 0)
            continue;
        if (!oname(oclass(p), nm, sizeof nm) || lstrcmpA(nm, "Class") != 0)
            continue;
        /* en memoire le paquet du niveau est "ShockDesignerClasses" (sans le nom de la map) */
        o = oouter(p);
        if (o && oname(o, nm, sizeof nm) && lstrcmpA(nm, "ShockDesignerClasses") == 0) {
            ptr = p;
            break;
        }
    }
    if (!ptr)
        log_line("icone AP : classe CureForCancer introuvable dans ce niveau");
    return ptr;
}

/* Lit le LootItemSpecification/LootTableSpecification d'un slot pas encore tire (spec 0 = slot vide). */
static int read_slot(DWORD cont, int s, DWORD *slot, DWORD *spec)
{
    DWORD loot;
    return rd32(cont + OFF_CONT_SLOTS + 4 * s, slot) && *slot
        && rd32(*slot + 0x40, spec) && rd32(*slot + 0x44, &loot) && !loot;
}

static int swappable(const char *nm)
{
    int i;
    for (i = 0; SWAPPABLE[i]; i++)
        if (lstrcmpA(nm, SWAPPABLE[i]) == 0)
            return 1;
    return 0;
}

static int quest_item(const char *nm)
{
    return starts(nm, "EnzymeSample") || starts(nm, "DistilledWater") || starts(nm, "Chlorophyll");
}

static int spare(const char *nm)
{
    int n = lstrlenA(nm);
    /* objets de quete : jamais remplaces (quete "Obtain 7 Enzyme Samples" bloquee, 2026-12-05) */
    if (starts(nm, "EnzymeSample") || starts(nm, "DistilledWater") || starts(nm, "Chlorophyll"))
        return 0;
    return lstrcmpA(nm, "Credits") == 0 || (n > 9 && lstrcmpA(nm + n - 9, "Component") == 0);
}

/* LootItemSpecification MinStackSize(+0x50) / MaxStackSize(+0x54) : un seul objet Archipelago */
static void set_single(DWORD spec)
{
    DWORD q[2], one[2] = {1, 1};
    if (rd(spec + 0x50, q, 8) && q[0] <= q[1] && q[1] > 1 && q[1] < 1000)
        wr(spec + 0x50, one, 8);
}

/* Spec propre au slot et remplacable : modifiee sur place.  Renvoie la spec, 0 si aucune. */
static DWORD mark_own_spec(const Track *t, DWORD marker)
{
    DWORD slot, spec, cls;
    char nm[48], line[200];
    int i;
    /* passe 0 : objet ordinaire ; passe 1 (a defaut) : argent ou composant de fabrication */
    for (i = 0; i < 9; i++) {
        int s = i % 3;
        if (!read_slot(t->ptr, s, &slot, &spec) || !spec || oouter(spec) != slot)
            continue;
        if (!oname(oclass(spec), nm, sizeof nm) || lstrcmpA(nm, "LootItemSpecification") != 0)
            continue;
        if (!rd32(spec + 0x4C, &cls) || !cls || !oname(cls, nm, sizeof nm)
            || !(i < 3 ? swappable(nm) : i < 6 ? spare(nm) : !quest_item(nm)))
            continue;
        if (!wr(spec + 0x4C, &marker, 4))
            continue;
        set_single(spec);
        wsprintfA(line, "icone AP %s %s (remplace %s)", t->map, t->path, nm);
        log_line(line);
        return spec;
    }
    return 0;
}

static int in_seed(const Track *t)
{
    return label_find(t->map, t->path) || (t->parent[0] && label_find(t->map, t->parent));
}

/* Les versions precedentes faisaient pointer plusieurs slots sur la meme spec "CureForCancer" : suspect
   des plantages a la destruction d'objets (2026-12-04).  On ne partage plus rien, et un emprunt restant
   (sauvegarde faite avec une ancienne version) est remis en slot vide tant que le butin n'est pas tire. */
static void drop_borrowed(const Track *t, DWORD marker)
{
    DWORD slot, spec, cls, none = 0;
    char line[200];
    int s;
    for (s = 0; s < 3; s++)
        if (read_slot(t->ptr, s, &slot, &spec) && spec && oouter(spec) != slot
            && rd32(spec + 0x4C, &cls) && cls == marker && wr(slot + 0x40, &none, 4)) {
            wsprintfA(line, "spec partagee retiree %s %s", t->map, t->path);
            log_line(line);
        }
}

/* Sauvegarde marquee par une ancienne version : ces conteneurs portaient un echantillon d'enzyme. */
static void restore_enzyme(const Track *t, DWORD marker)
{
    static const char *HIT[] = { "beehive_34.", "beehive_25.", "beehive_28.", "beehive_45.", "beehive_30.",
                                 "beehive_2.", "beehive_42.", "DeadBodyContainer_16.Container_32", NULL };
    DWORD slot, spec, cls, enzyme;
    char line[200];
    int i, s;
    if (lstrcmpA(t->map, "3-Market") != 0)
        return;
    for (i = 0; HIT[i] && !starts(t->path, HIT[i]); i++)
        ;
    if (!HIT[i] || !(enzyme = find_class_cached("EnzymeSampleComponent")))
        return;
    for (s = 0; s < 3; s++)
        if (read_slot(t->ptr, s, &slot, &spec) && spec && oouter(spec) == slot
            && rd32(spec + 0x4C, &cls) && cls == marker && wr(spec + 0x4C, &enzyme, 4)) {
            wsprintfA(line, "enzyme rendue %s %s", t->map, t->path);
            log_line(line);
        }
}

/* Les autres cases d'un conteneur marque donnaient encore leur butin d'origine, qui n'appartient pas au
   joueur : objet ordinaire, argent ou tonique devient 1 dollar.  Composants et objets de quete restent. */
static void strip_extras(const Track *t, DWORD marker)
{
    DWORD slot, spec, cls, money = 0;
    char nm[48], line[200];
    int s, i;
    if (!strip_on)
        return;
    for (s = 0; s < 3; s++) {
        if (!read_slot(t->ptr, s, &slot, &spec) || !spec || oouter(spec) != slot)
            continue;
        if (!oname(oclass(spec), nm, sizeof nm) || lstrcmpA(nm, "LootItemSpecification") != 0)
            continue;
        if (!rd32(spec + 0x4C, &cls) || !cls || cls == marker || !oname(cls, nm, sizeof nm)
            || lstrcmpA(nm, "Credits") == 0)
            continue;
        for (i = 0; STRIP_GEAR[i] && lstrcmpA(nm, STRIP_GEAR[i]) != 0; i++)
            ;
        if (!swappable(nm) && !STRIP_GEAR[i])
            continue;
        if (!money && !(money = find_class_cached("Credits")))
            return;
        if (!wr(spec + 0x4C, &money, 4))
            continue;
        set_single(spec);
        wsprintfA(line, "butin d'origine retire %s %s (%s)", t->map, t->path, nm);
        log_line(line);
    }
}

/* Check deja valide : le sous-objet lui-meme, ou le meuble quand lui seul est un emplacement de la seed.
   Sans ce second cas, une icone reapparaissait apres un rechargement la ou il n'y a plus rien. */
static int spot_done(const Track *t)
{
    return claimed_has(t->map, t->path)
        || (t->parent[0] && !label_find(t->map, t->path) && claimed_has(t->map, t->parent));
}

static void explain_unmarked(const Track *t)
{
    static char seen[256][PATH_LEN + 20];
    static int n;
    char key[PATH_LEN + 20], nm[48], line[400], why[3][24];
    DWORD slot, spec, loot, cls;
    int s, i, len;
    wsprintfA(key, "%s|%s", t->map, t->path);
    for (i = 0; i < n; i++)
        if (lstrcmpA(seen[i], key) == 0)
            return;
    if (n < 256)
        lstrcpynA(seen[n++], key, PATH_LEN + 20);
    for (s = 0; s < 3; s++) {
        lstrcpyA(why[s], "vide");
        if (!rd32(t->ptr + OFF_CONT_SLOTS + 4 * s, &slot) || !slot || !rd32(slot + 0x40, &spec) || !spec)
            continue;
        if (!rd32(slot + 0x44, &loot) || loot) { lstrcpyA(why[s], "deja tire"); continue; }
        if (oouter(spec) != slot) { lstrcpyA(why[s], "spec partagee"); continue; }
        if (!oname(oclass(spec), nm, sizeof nm) || lstrcmpA(nm, "LootItemSpecification") != 0) {
            lstrcpyA(why[s], "table de butin"); continue;
        }
        if (!rd32(spec + 0x4C, &cls) || !cls || !oname(cls, nm, sizeof nm)) { lstrcpyA(why[s], "sans objet"); continue; }
        lstrcpyA(why[s], quest_item(nm) ? "objet de quete" : "refuse");
    }
    len = wsprintfA(line, "sans icone %s %s : %s / %s / %s", t->map, t->path, why[0], why[1], why[2]);
    (void)len;
    log_line(line);
}

static int mark_container(const Track *t)
{
    DWORD rolled, slot, spec, cls, marker;
    int s;
    if (!rd32(t->ptr + OFF_CONT_ROLLED, &rolled))
        return 0;
    marker = ap_marker_class(t->map);
    if (!marker)
        return 0;
    if (rolled)
        return 0;
    drop_borrowed(t, marker);
    restore_enzyme(t, marker);
    /* deja marque (sauvegarde rechargee) */
    for (s = 0; s < 3; s++)
        if (read_slot(t->ptr, s, &slot, &spec) && spec && rd32(spec + 0x4C, &cls) && cls == marker) {
            strip_extras(t, marker);
            return 1;
        }
    /* seule une spec propre au slot est modifiee ; sinon pas d'icone, le check reste detecte */
    if (!mark_own_spec(t, marker)) {
        explain_unmarked(t);
        return 0;
    }
    strip_extras(t, marker);
    return 1;
}

/* ESSAI (pas une option joueur) : si bs1_hold_tk.txt est a cote de BioshockHD.exe, le pickup de
   Telekinesis de Medical Pavilion donne 1 dollar ; le plasmide doit alors venir d'Archipelago. */
static int hold_tk_on(void)
{
    static DWORD next;
    static int on;
    if ((int)(GetTickCount() - next) >= 0) {
        char path[MAX_PATH];
        DWORD n = GetModuleFileNameA(NULL, path, MAX_PATH);
        while (n && path[n - 1] != 92)
            n--;
        if (n && n + 20 < MAX_PATH) {
            lstrcpyA(path + n, "bs1_hold_tk.txt");
            on = GetFileAttributesA(path) != INVALID_FILE_ATTRIBUTES;
        }
        next = GetTickCount() + 2000;
    }
    return on;
}

static void hold_telekinesis(const Track *t)
{
    DWORD slot, spec, loot, cls, money;
    char nm[48];
    if (lstrcmpA(t->map, "1-Medical") != 0 || lstrcmpA(t->path, "ActivePlasmidPickup") != 0 || !hold_tk_on())
        return;
    if (!rd32(t->ptr + OFF_PICK_LOOT, &slot) || !slot || !rd32(slot + 0x40, &spec) || !spec
        || !rd32(slot + 0x44, &loot) || loot)
        return;
    if (!rd32(spec + 0x4C, &cls) || !cls || !oname(cls, nm, sizeof nm) || lstrcmpA(nm, "Telekinesis") != 0)
        return;
    money = find_class_cached("Credits");
    if (!money)
        return;
    wr(spec + 0x4C, &money, 4);
    log_line("essai : Telekinesis retenue (pickup de Medical remplace)");
}

static void log_owner(const Track *t)
{
    char line[300], nm[48];
    DWORD o = oouter(t->ptr);
    int depth, len = wsprintfA(line, "fouille %s %s ennemi=%d proprietaires=", t->map, t->path, t->enemy);
    for (depth = 0; o && depth < 4; depth++, o = oouter(o))
        if (oname(oclass(o), nm, sizeof nm))
            len += wsprintfA(line + len, "%s;", nm);
    log_line(line);
}

/* Inventaire d'ennemi non vide : un ItemStack tire (+0x44) ou un objet fixe dans un slot.  Une table
   de butin seule ne compte pas : elle peut ne rien donner. */
static int has_item(const Track *t)
{
    DWORD slot, spec, loot, cls;
    char nm[48];
    int s;
    for (s = 0; s < 3; s++) {
        if (!rd32(t->ptr + OFF_CONT_SLOTS + 4 * s, &slot) || !slot)
            continue;
        if (rd32(slot + 0x44, &loot) && loot)
            return 1;
        if (rd32(slot + 0x40, &spec) && spec && oname(oclass(spec), nm, sizeof nm)
            && lstrcmpA(nm, "LootItemSpecification") == 0 && rd32(spec + 0x4C, &cls) && cls)
            return 1;
    }
    return 0;
}

/* Le check part quand le joueur PREND l'objet, pas a l'ouverture.  Ouvert sans prendre : le slot garde
   son ItemStack (+0x44) ; pris : il repasse a 0.  Conteneur marque : seul l'objet Archipelago compte ;
   sans icone (ennemis surtout) : un objet pris suffit (drapeau 0x1), ou conteneur vide. */
static int loot_taken(const Track *t)
{
    DWORD rolled, slot, spec, loot, cls, marker, flags = 0;
    int s, left = 0;
    if (!rd32(t->ptr + OFF_CONT_ROLLED, &rolled) || !rolled)
        return 0;
    marker = ap_marker_class(t->map);
    for (s = 0; s < 3; s++) {
        if (!rd32(t->ptr + OFF_CONT_SLOTS + 4 * s, &slot) || !slot)
            continue;
        if (!rd32(slot + 0x44, &loot))
            return 0;
        if (marker && rd32(slot + 0x40, &spec) && spec && rd32(spec + 0x4C, &cls) && cls == marker)
            return loot == 0;
        if (loot)
            left = 1;
    }
    rd32(t->ptr + OFF_CONT_FLAGS, &flags);
    return !left || (flags & BIT_TOOK);    /* sans objet AP : le premier objet pris suffit */
}

/* L'objet Archipelago pris n'est qu'un porte-check : le serveur livre le vrai objet a son destinataire
   (nous ou un autre joueur).  On le retire donc de l'inventaire avec ShockPlayer.UseUpItem. */
static int ap_remove_n;
static DWORD ap_remove_at, f_useup;
static DWORD shop_strip_until;

static int holds_ap(const Track *t)
{
    DWORD slot, spec, cls, marker = ap_marker_class(t->map);
    int s;
    for (s = 0; marker && s < 3; s++)
        if (rd32(t->ptr + OFF_CONT_SLOTS + 4 * s, &slot) && slot && rd32(slot + 0x40, &spec) && spec
            && rd32(spec + 0x4C, &cls) && cls == marker)
            return 1;
    return 0;
}

static void queue_ap_removal(const Track *t)
{
    if (!holds_ap(t))
        return;
    ap_remove_n++;
    ap_remove_at = GetTickCount() + 500;
}

static void remove_ap_item(void)
{
    DWORD parms[2];
    if (!f_useup)
        f_useup = find_function("UseUpItem", "ShockPlayer");
    parms[0] = ap_marker_class(live_map);     /* ItemClass */
    parms[1] = 1;                             /* AmountUsed */
    ap_remove_n--;
    if (!f_useup || !parms[0]) {
        log_line("retrait objet AP impossible");
        return;
    }
    call_pe(player_ptr, f_useup, parms);
    log_line("objet AP retire de l'inventaire");
}

/* Distributeurs : station+0x554 = VendingLootTable, tableau d'articles a +0x4C (data) / +0x50 (nombre).
   Article de 32 octets : ItemClass, PickupClass, StackSize, CostAdjustment, drapeaux, SupplySize(+0x14,
   0 = illimite), AmountPurchased(+0x18), cost(+0x1C).  Un article devient l'objet Archipelago, en un
   seul exemplaire ; le pickup tombe dans le bac contient donc ce meme objet. */
#define OFF_VEND_TABLE 0x554
#define VEND_ENTRY 32

static int is_vending(const char *cls) { return starts(cls, "PlaceableVendingStation"); }
/* Le Jardin des Glaneuses (GrowthStation) derive de VendingStation : meme essai d'article Archipelago.  Si sa
   table n'est pas une VendingLootTable, vend_ap renvoie -1 et le compteur d'utilisations reste le detecteur. */
static int has_shop(const char *cls) { return is_vending(cls) || starts(cls, "PlaceableGrowthStation"); }

/* -1 = pas d'article AP, 0 = en vente, 1 = achete.  put != 0 : le met en vente s'il manque. */
static int vend_ap(const Track *t, DWORD marker, int put)
{
    DWORD table, data, num, i, cls, victim = 0, bought;
    char nm[48], tn[48], line[200];
    int found = -1;
    if (!marker || !rd32(t->ptr + OFF_VEND_TABLE, &table) || !table
        || !oname(oclass(table), tn, sizeof tn) || lstrcmpA(tn, "VendingLootTable") != 0
        || !rd32(table + 0x4C, &data) || !rd32(table + 0x50, &num) || !data || !num || num > 64)
        return -1;
    for (i = 0; i < num; i++) {
        DWORD e = data + i * VEND_ENTRY;
        if (!rd32(e, &cls) || cls != marker || !rd32(e + 0x18, &bought))
            continue;
        if (bought)
            return 1;
        found = 0;
    }
    if (found == 0 || !put)
        return found;
    /* le premier article de la liste (et sa variante piratee, de meme classe) est remplace */
    if (!rd32(data, &victim) || !victim || !oname(victim, nm, sizeof nm))
        return -1;
    for (i = 0; i < num; i++) {
        DWORD e = data + i * VEND_ENTRY, one = 1, zero = 0;
        if (!rd32(e, &cls) || cls != victim)
            continue;
        if (!wr(e, &marker, 4))
            continue;
        wr(e + 0x08, &one, 4);
        wr(e + 0x14, &one, 4);
        wr(e + 0x18, &zero, 4);
        found = 0;
    }
    if (found == 0) {
        wsprintfA(line, "boutique AP %s %s (remplace %s)", t->map, t->path, nm);
        log_line(line);
    }
    return found;
}

/* Article AP achete : on le remet en vente pour le check suivant de la meme station. */
static void vend_rearm(const Track *t, DWORD marker)
{
    DWORD table, data, num, i, cls, zero = 0;
    if (!marker || !rd32(t->ptr + OFF_VEND_TABLE, &table) || !table
        || !rd32(table + 0x4C, &data) || !rd32(table + 0x50, &num) || !data || !num || num > 64)
        return;
    for (i = 0; i < num; i++)
        if (rd32(data + i * VEND_ENTRY, &cls) && cls == marker)
            wr(data + i * VEND_ENTRY + 0x18, &zero, 4);
}

/* Prochain check de la station dans la seed ("station", "station#2", "station#3") : 1 = trouve,
   0 = tous pris, -1 = aucun check connu pour cette station. */
static int shop_next(const Track *t, char *path)
{
    int k, any = -1;
    for (k = 1; k <= 3; k++) {
        if (k == 1)
            lstrcpynA(path, t->path, PATH_LEN);
        else
            wsprintfA(path, "%.70s#%d", t->path, k);
        if (!label_find(t->map, path))
            continue;
        if (!claimed_has(t->map, path))
            return 1;
        any = 0;
    }
    return any;
}

#define MAX_PRICES 512
typedef struct Price { char map[20]; char path[PATH_LEN]; int cost; } Price;
static Price prices[MAX_PRICES];
static int price_n;

static void price_set(const char *map, const char *path, int cost)
{
    int i;
    for (i = 0; i < price_n; i++)
        if (lstrcmpA(prices[i].path, path) == 0 && lstrcmpA(prices[i].map, map) == 0) {
            prices[i].cost = cost;
            return;
        }
    if (price_n >= MAX_PRICES)
        return;
    lstrcpynA(prices[price_n].map, map, sizeof prices[0].map);
    lstrcpynA(prices[price_n].path, path, PATH_LEN);
    prices[price_n++].cost = cost;
}

static int price_find(const char *map, const char *path)
{
    int i;
    for (i = 0; i < price_n; i++)
        if (lstrcmpA(prices[i].path, path) == 0 && lstrcmpA(prices[i].map, map) == 0)
            return prices[i].cost;
    return -1;
}

static void vend_set_price(const Track *t, DWORD marker, const char *path)
{
    DWORD table, data, num, i, cls, cur;
    int want = price_find(t->map, path);
    if (want < 0 || !marker || !rd32(t->ptr + OFF_VEND_TABLE, &table) || !table
        || !rd32(table + 0x4C, &data) || !rd32(table + 0x50, &num) || !data || !num || num > 64)
        return;
    for (i = 0; i < num; i++) {
        DWORD e = data + i * VEND_ENTRY, w = (DWORD)want;
        if (rd32(e, &cls) && cls == marker && rd32(e + 0x1C, &cur) && cur != w) {
            char line[200];
            wr(e + 0x1C, &w, 4);
            wsprintfA(line, "prix AP %s %s = %d", t->map, path, want);
            log_line(line);
        }
    }
}

/* pickup (celui du bac) dont le contenu est l'objet Archipelago */
static int pickup_is_ap(const Track *t)
{
    DWORD slot, spec, cls, marker = ap_marker_class(t->map);
    return marker && rd32(t->ptr + OFF_PICK_LOOT, &slot) && slot && rd32(slot + 0x40, &spec) && spec
        && rd32(spec + 0x4C, &cls) && cls == marker;
}

/* Portefeuille plein : le jeu refuse de ramasser le dollar qui remplace un objet au sol, et son check
   reste bloque.  On releve MaxCredits (+0xAF0) d'un seul dollar, seulement pres d'un objet remplace. */
static void make_wallet_room(void)
{
    DWORD cur, max;
    if (!rd32(player_ptr + 0xAEC, &cur) || !rd32(player_ptr + 0xAF0, &max))
        return;
    if ((int)max <= 0 || (int)cur < (int)max || cur >= 99999)
        return;
    max = cur + 1;
    wr(player_ptr + 0xAF0, &max, 4);
}

/* State persistence: a check the server already knows (claimed) must not come back after a reload.
   Its Archipelago marker is turned back into 1 dollar, as long as the loot is not rolled yet. */
static void neutralize_container(const Track *t)
{
    DWORD slot, spec, cls, marker = ap_marker_class(t->map), money, rolled;
    char line[200];
    int s;
    if (!marker || !rd32(t->ptr + OFF_CONT_ROLLED, &rolled) || rolled)
        return;
    for (s = 0; s < 3; s++)
        if (read_slot(t->ptr, s, &slot, &spec) && spec && oouter(spec) == slot
            && rd32(spec + 0x4C, &cls) && cls == marker) {
            money = find_class_cached("Credits");
            if (money && wr(spec + 0x4C, &money, 4)) {
                wsprintfA(line, "check deja valide neutralise %s %s", t->map, t->path);
                log_line(line);
            }
        }
}

static void tick_scan_states(void)
{
    int i, cur = trk_cur, burst = 0;
    Track *list = trk[cur];
    int n = trk_n[cur];
    DWORD v;
    int same_map;
    static DWORD next_mark;
    int remark = (int)(GetTickCount() - next_mark) >= 0;

    if (remark)
        next_mark = GetTickCount() + 1000;
    if (player_ptr)
        rd(player_ptr + OFF_LOC, &px, 12);

    /* combien de pickups vus vivants viennent de disparaitre dans ce passage ?
       1 a 3 = ramassage (meme si une scene a deja deplace le joueur) ; plus = dechargement. */
    for (i = 0; i < n; i++) {
        Track *t = &list[i];
        DWORD c = 0;
        if (!t->done && t->kind == K_PICKUP && t->alive && rd32(t->ptr + OFF_CLASS, &c) && c == t->cls
            && rd32(t->ptr + OFF_FLAGS_D, &v) && (v & BIT_DELETED))
            burst++;
    }

    for (i = 0; i < n; i++) {
        Track *t = &list[i];
        DWORD hdr_cls = 0;
        if (t->done)
            continue;
        if (!rd32(t->ptr + OFF_CLASS, &hdr_cls) || hdr_cls != t->cls)
            continue;  /* objet libere (changement de niveau) : on n'emet RIEN */
        same_map = live_map[0] && lstrcmpA(t->map, live_map) == 0;
        switch (t->kind) {
        case K_PICKUP:
            if (rd32(t->ptr + OFF_FLAGS_D, &v) && (v & BIT_DELETED)) {
                float d = player_ptr ? dist2(t) : -1.0f;
                int take = same_map && player_ptr && (int)(GetTickCount() - player_since) > 10000
                           && (d < 160000.0f || (t->alive && burst <= 3));
                char line[200];
                if (take && pickup_is_ap(t)) {
                    ap_remove_n++;
                    ap_remove_at = GetTickCount() + 500;
                    t->done = 1;
                    break;
                }
                if (take && !emit_check(t->map, t->path, "pickup"))
                    break;
                if (!take) {
                    wsprintfA(line, "pickup ignore %s %s dist2=%d vu_vivant=%d groupe=%d", t->map, t->path,
                              (int)d, t->alive, burst);
                    log_line(line);
                }
                t->done = 1;
                break;
            }
            t->alive = 1;
            if (same_map)
                hold_telekinesis(t);
            if (same_map && !t->stripped && player_ptr && claimed_has(t->map, t->path)
                && dist2(t) < 640000.0f) {
                swap_pickup_loot(t->ptr, in_seed(t));       /* already validated: only worth 1 dollar now */
                t->stripped = 1;
            }
            if (strip_on && same_map && in_scope(t->tier) && !t->stripped && player_ptr
                       && dist2(t) < 640000.0f) {
                /* ne jamais mettre LootSlot a NULL : l'objet deviendrait impossible a ramasser */
                swap_pickup_loot(t->ptr, in_seed(t));
                t->stripped = 1;
            }
            if (strip_on && same_map && t->stripped && player_ptr && dist2(t) < 640000.0f)
                make_wallet_room();
            break;
        case K_CONTAINER:
            if (t->enemy) {
                char path[24];
                if (t->owner)
                    rd(t->owner + OFF_LOC, &t->x, 12);   /* l'ennemi se deplace */
                if (!rd32(t->ptr + OFF_CONT_FLAGS, &v) || !same_map)
                    break;
                if (!t->had && has_item(t))
                    t->had = 1;
                if (!(v & BIT_SEARCHED) || !loot_taken(t)) {
                    t->alive = 1;            /* vu pas encore pris : sa prise comptera */
                    /* marque seulement AVANT le tirage (mark_container refuse un butin deja tire) ;
                       ne jamais ecrire dans un ItemStack : suspect du plantage du 2026-12-04 */
                    if (t->enemy == 1 && t->had && !(v & BIT_SEARCHED) && remark && in_scope(8) && player_ptr
                        && next_corpse(t->map, path) && label_find(t->map, path))
                        mark_container(t);
                }
                else if (t->alive) {
                    int num = 0;
                    log_owner(t);
                    if (!t->had)
                        log_line("corps sans inventaire : pas de check");
                    else if (in_scope(8) && next_corpse(t->map, path)) {
                        num = atoi(path + 12);
                        if (!emit_check(t->map, path, "corpse"))
                            break;           /* file pleine : on re-essaiera */
                        queue_ap_removal(t);
                    }
                    t->corpse = (unsigned char)num;
                    t->done = 1;
                }
                break;
            }
            if (rd32(t->ptr + OFF_CONT_FLAGS, &v) && (v & BIT_SEARCHED) && same_map) {
                if (!loot_taken(t))
                    break;                   /* ouvert mais pas pris */
                int fresh = !claimed_has(t->map, t->path);
                log_owner(t);
                if (emit_check(t->map, t->path, "container")
                    && (!t->parent[0] || emit_check(t->map, t->parent, "container"))) {
                    if (fresh)
                        queue_ap_removal(t);
                    t->done = 1;
                }
            }
            else if (!t->enemy && same_map && in_scope(t->tier) && remark && player_ptr && dist2(t) < 640000.0f
                     && strncmp(t->path, "Script", 6) != 0 && strncmp(t->path, "SpawningManager", 15) != 0
                     && strncmp(t->path, "LevelInfo", 9) != 0
                     && !spot_done(t) && in_seed(t)) {
                /* revu chaque seconde : un rechargement de sauvegarde peut effacer l'icone alors que
                   l'objet garde la meme adresse ; mark_container ne fait rien s'il est deja marque */
                mark_container(t);
            }
            else if (same_map && remark && player_ptr && dist2(t) < 640000.0f
                     && (claimed_has(t->map, t->path) || (t->parent[0] && claimed_has(t->map, t->parent))))
                neutralize_container(t);
            /* Pas de strip : mettre les LootSlots a NULL est suspecte de faire planter le jeu (0.2.2). */
            break;
        case K_SAFE:
            if (same_map && rd32(t->ptr + OFF_CRATE_FLAGS, &v) && (v & 1)) {
                if (emit_check(t->map, t->path, "safe"))
                    t->done = 1;
            }
            break;
        case K_MACHINE:
            if (same_map && has_shop(t->cname) && in_scope(t->tier)) {
                char path[PATH_LEN];
                int more = shop_next(t, path);
                if (more == 0)
                    break;           /* tous les checks de la station sont pris */
                if (more == 1) {
                    DWORD marker = ap_marker_class(t->map);
                    int st = vend_ap(t, marker, remark);
                    if (st == 0) {
                        t->alive = 1;            /* vu en vente : son achat comptera */
                        vend_set_price(t, marker, path);
                    }
                    else if (st == 1) {
                        /* deja achete sans avoir ete vu en vente (sauvegarde rechargee) : pas de check */
                        if (t->alive && !emit_check(t->map, path, "machine"))
                            break;
                        t->alive = 0;
                        shop_strip_until = GetTickCount() + 120000;
                        vend_rearm(t, marker);
                    }
                    if (st >= 0)
                        break;       /* article AP : les autres achats ne comptent pas */
                }
            }
            /* distributeur : seul l'achat de l'article AP compte.  Le compteur global donnait de faux
               checks a l'arrivee dans un niveau (Arcadia, 2026-12-04). */
            if (is_vending(t->cname))
                break;
            /* autres machines : compteur de reference releve apres le chargement, pas pendant */
            if (same_map && !t->alive && rd32(t->ptr + mach_off(t->cname), &v)) {
                t->base = (int)v;
                t->alive = 1;
                break;
            }
            /* chaque utilisation prend le check suivant de la machine (path, path#2, path#3) */
            if (same_map && rd32(t->ptr + mach_off(t->cname), &v) && (int)v > t->base) {
                char path[PATH_LEN];
                int more = shop_next(t, path);
                if (more < 0)
                    lstrcpynA(path, t->path, PATH_LEN);   /* noms pas encore recus du client */
                if (more == 0)
                    t->done = 1;
                else if (emit_check(t->map, path, "machine")) {
                    t->base = (int)v;
                    if (more < 0 || shop_next(t, path) != 1)
                        t->done = 1;
                }
            }
            break;
        default:
            break;
        }
    }
    (void)burst;
}

/* Item.MaximumStackSize vaut 1 par defaut : une fois un objet Archipelago en poche, le jeu refusait
   tous les suivants.  Releve sur la classe et sur les objets deja crees (y compris d'une sauvegarde). */
#define OFF_MAX_STACK 0x40
#define AP_MAX_STACK 9999
static void raise_stack(DWORD obj)
{
    DWORD v, big = AP_MAX_STACK;
    if (obj && rd32(obj + OFF_MAX_STACK, &v) && v >= 1 && v < AP_MAX_STACK)
        wr(obj + OFF_MAX_STACK, &big, 4);
}

/* Item.PickedUpEffectEventName (+0x74) declenche le son de ramassage : mis a None sur l'objet AP seul. */
#define OFF_PICKUP_EVENT 0x74
static void mute_pickup(DWORD obj)
{
    DWORD ev = 0, none[2] = {0, 0};
    const char *nm;
    if (obj && rd32(obj + OFF_PICKUP_EVENT, &ev) && ev && (nm = gname(ev)) != NULL
        && lstrcmpA(nm, "PickedUpItem") == 0)
        wr(obj + OFF_PICKUP_EVENT, none, 8);
}

static void tick_stack(void)
{
    DWORD marker, def = 0;
    int i;
    if (!player_ptr || !live_map[0])
        return;
    marker = ap_marker_class(live_map);
    if (!marker)
        return;
    if (rd32(marker + OFF_CLS_DEFAULTS, &def) && def && oclass(def) == marker)
        raise_stack(def), mute_pickup(def);
    for (i = 0; i < cure_n; i++)
        if (oclass(cure_obj[i]) == marker)
            raise_stack(cure_obj[i]), mute_pickup(cure_obj[i]);
}

static void tick_label(void)
{
    const Track *list = trk[trk_cur];
    const char *best = NULL;
    float bd = 0;
    DWORD marker, def = 0;
    int i, n = trk_n[trk_cur];
    DWORD rot[2] = {0, 0};
    float yaw, fx, fy;
    if (!player_ptr || !live_map[0] || !label_n)
        return;
    if (!ctrl_ptr || !rd(ctrl_ptr + OFF_ROT, rot, 8))
        rd(player_ptr + OFF_ROT, rot, 8);
    yaw = (float)(rot[1] & 0xFFFF) * (6.2831853f / 65536.0f);
    fx = cosf(yaw);
    fy = sinf(yaw);
    for (i = 0; i < n; i++) {
        const Track *t = &list[i];
        const char *text;
        DWORD c = 0;
        float d;
        if ((t->kind != K_CONTAINER && !(t->kind == K_MACHINE && has_shop(t->cname)))
            || lstrcmpA(t->map, live_map) != 0)
            continue;
        d = dist2(t);
        if (d >= 640000.0f || (t->x == 0 && t->y == 0))
            continue;
        {
            /* le conteneur vise passe devant un voisin plus proche mais hors du regard */
            float dx = t->x - px, dy = t->y - py, len = sqrtf(dx * dx + dy * dy);
            float facing = len > 1.0f ? (dx * fx + dy * fy) / len : 1.0f;
            d *= 1.0f + (1.0f - facing) * 12.0f;
        }
        if ((best && d >= bd) || !rd32(t->ptr + OFF_CLASS, &c) || c != t->cls)
            continue;
        if (t->enemy) {
            char path[24];
            if (t->done && t->corpse)
                wsprintfA(path, "EnemyCorpse_%d", t->corpse);
            else if (t->done || !t->had || !next_corpse(t->map, path))
                continue;
            text = label_find(t->map, path);
        } else if (t->kind == K_MACHINE) {
            char path[PATH_LEN];
            text = shop_next(t, path) == 1 ? label_find(t->map, path) : NULL;
        } else
            text = label_find(t->map, t->path);
        if (!text && !t->enemy && t->parent[0])
            text = label_find(t->map, t->parent);
        if (text) {
            best = text;
            bd = d;
        }
    }
    if (!best)
        return;
    marker = ap_marker_class(live_map);
    if (marker && rd32(marker + OFF_CLS_DEFAULTS, &def) && def && oclass(def) == marker)
        write_name(def, best);
    for (i = 0; i < cure_n; i++)
        if (marker && oclass(cure_obj[i]) == marker)
            write_name(cure_obj[i], best);
}

static void tick_specials(void)
{
    /* Little Sisters : sauvees + recoltees dans le niveau courant */
    if (gi_ptr && live_map[0]) {
        DWORD s = 0, h = 0;
        if (rd32(gi_ptr + OFF_GI_SAVED, &s) && rd32(gi_ptr + OFF_GI_HARV, &h) && s < 50 && h < 50) {
            int total = (int)(s + h);
            if (lstrcmpA(live_map, prev_map) != 0) {
                lstrcpynA(prev_map, live_map, sizeof prev_map);
                ls_base = total;   /* compteur "ce niveau" : repart a 0 au chargement */
                ls_last = total;
            } else if (total > ls_last) {
                int k;
                for (k = ls_last + 1; k <= total; k++) {
                    char path[24];
                    wsprintfA(path, "LittleSister_%d", k);
                    emit_check(live_map, path, "sister");
                }
                ls_last = total;
            }
        }
    }
    /* Victoire : Atlas/Fontaine de 7-BossFight a 0 PV */
    if (!victory && atlas_ptr && lstrcmpA(live_map, "7-BossFight") == 0) {
        float hp = 0;
        if (rd(atlas_ptr + OFF_P_HEALTH, &hp, 4)) {
            if (hp > 1.0f)
                atlas_seen_alive = 1;
            else if (atlas_seen_alive && hp <= 0.0f) {
                victory = 1;
                log_line("victory: Atlas/Fontaine vaincu");
            }
        }
    }
}

/* Retour dans un niveau deja visite, comme la bathysphere du jeu : LevelInfo.ServerTravel("Map#Depart?TRAVEL").
   Medical et Fisheries : point d'arrivee de l'histoire (debut du niveau) ; autres : Bathysphere.ini. */
static const char *WARPS[][2] = {
    {"1-Medical", "MedicalStart"}, {"2-Fisheries", "FromMedicalSwitch"}, {"3-Arcadia", "ArcBathyEndPS"},
    {"4-Recreation", "PlayerStart0"}, {"5-Hephaestus", "EngBathyStartPS"},
    {"6-Slums", "PlayerStart_FromDeck7Bathy"}, {"7-Science", "FromResidential"},
    {"2-SubBay", "PlayerStart"}, {"3-Market", "PlayerStart_2"}, {"6-Resi", "PlayerStart_4"},
};
#define WARP_N ((int)(sizeof WARPS / sizeof WARPS[0]))
static int warp_to = -1;
static DWORD warp_until;

/* Menu de la bathysphere du jeu : on y debloque les niveaux deja visites (envoyes par le client).
   GetBathysphereManager('BioshockBathyspheres') puis BathysphereManager.UnlockDestination(MapName). */
static volatile long bathy_mask;

static int name_index(const char *want)
{
    int i;
    const char *s;
    for (i = 1; i < gn_num && i < NAME_CACHE; i++)
        if ((s = gname((DWORD)i)) != NULL && lstrcmpA(s, want) == 0)
            return i;
    return 0;
}

static void unlock_bathyspheres(void)
{
    static DWORD get_fn, unlock_fn, done_for;
    static long done_mask;
    static int idx[WARP_N], set_idx;
    DWORD parms[16] = {0}, manager;
    char line[120];
    int i;
    long mask = bathy_mask;
    if (!mask || (done_for == player_ptr && done_mask == mask))
        return;
    if (!get_fn)
        get_fn = find_function("GetBathysphereManager", "ShockPlayer");
    if (!unlock_fn)
        unlock_fn = find_function("UnlockDestination", "BathysphereManager");
    if (!set_idx)
        set_idx = name_index("BioshockBathyspheres");
    done_for = player_ptr;
    done_mask = mask;
    if (!get_fn || !unlock_fn || !set_idx) {
        log_line("bathysphere : menu introuvable");
        return;
    }
    parms[0] = (DWORD)set_idx;                 /* FName {index, numero} puis valeur de retour */
    call_pe(player_ptr, get_fn, parms);
    manager = parms[2];
    if (!manager || !oname(oclass(manager), line, 48) || lstrcmpA(line, "BathysphereManager") != 0) {
        log_line("bathysphere : gestionnaire introuvable");
        return;
    }
    for (i = 0; i < WARP_N; i++) {
        DWORD p[16] = {0};
        if (!(mask & (1L << i)))
            continue;
        if (!idx[i])
            idx[i] = name_index(WARPS[i][0]);
        if (!idx[i])
            continue;
        p[0] = (DWORD)idx[i];
        call_pe(manager, unlock_fn, p);
        wsprintfA(line, "bathysphere : %s debloque", WARPS[i][0]);
        log_line(line);
    }
}

static void do_warp(void)
{
    static DWORD fn;
    static WCHAR url[96];
    char text[96], nm[48], line[160];
    DWORD p, level = 0, parms[8] = {0};
    int i, n, dest = warp_to;
    warp_to = -1;
    if (lstrcmpA(WARPS[dest][0], live_map) == 0)
        return;
    if (!fn)
        fn = find_function("ServerTravel", "LevelInfo");
    for (i = 0; i < go_num && !level; i++) {
        if (!rd32(go_data + (DWORD)i * 4, &p) || !p || !oname(oclass(p), nm, sizeof nm)
            || lstrcmpA(nm, "LevelInfo") != 0)
            continue;
        if (oouter(p) && oname(oouter(p), nm, sizeof nm) && lstrcmpA(nm, live_map) == 0)
            level = p;
    }
    if (!fn || !level) {
        log_line("tp impossible : LevelInfo ou ServerTravel introuvable");
        return;
    }
    n = wsprintfA(text, "%s#%s?TRAVEL", WARPS[dest][0], WARPS[dest][1]);
    for (i = 0; i <= n; i++)
        url[i] = (unsigned char)text[i];
    parms[0] = (DWORD)url;
    parms[1] = parms[2] = (DWORD)n + 1;
    wsprintfA(line, "tp %s -> %s", live_map, text);
    log_line(line);
    call_pe(level, fn, parms);
}

/* Sauvegarde automatique apres un check (demandee par le client, op "autosave") : on appuie sur la touche
   de sauvegarde rapide du jeu (F8 dans User.ini), comme le joueur.  Pas d'appel direct : "savegame autosave"
   par ProcessEvent faisait planter le jeu.  Attend les objets en file, joueur vivant, 20 s entre deux. */
static int save_wanted;
static DWORD save_after, save_last, key_up_at;

static void quick_save_key(int up)
{
    INPUT in;
    memset(&in, 0, sizeof in);
    in.type = INPUT_KEYBOARD;
    in.ki.wVk = VK_F8;
    in.ki.wScan = (WORD)MapVirtualKeyA(VK_F8, 0);
    in.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
    SendInput(1, &in, sizeof in);
}

/* jamais de touche envoyee a une autre fenetre que le jeu */
static int game_in_front(void)
{
    DWORD pid = 0;
    HWND w = GetForegroundWindow();
    if (w)
        GetWindowThreadProcessId(w, &pid);
    return pid == GetCurrentProcessId();
}

static void do_autosave(void)
{
    save_wanted = 0;
    save_last = GetTickCount();
    key_up_at = save_last + 150;
    log_line("sauvegarde auto (F8)");
    quick_save_key(0);
}

static int autosave_ready(DWORD now)
{
    float hp = 0;
    return save_wanted && (int)(now - save_after) >= 0 && (!save_last || now - save_last > 20000)
        && game_in_front() && !pend_n && !ap_remove_n && warp_to < 0 && player_ptr && (int)(now - player_since) > 10000
        && rd(player_ptr + OFF_P_HEALTH, &hp, 4) && hp > 0;
}

static void game_tick(void)
{
    DWORD now;
    static DWORD next_state;
    if (!threads_on || lstrcmpA(scan_state, "ok") != 0)
        return;
    if (!GetActiveWindow())
        return;
    if (InterlockedCompareExchange(&tick_busy, 1, 0) != 0)
        return;
    tick_count++;
    now = GetTickCount();
    if (TryEnterCriticalSection(&lock)) {
        if (player_ptr && (int)(now - player_since) > 3000 && (int)(now - next_state) >= 0) {
            tick_scan_states();
            tick_specials();
            {
                float hp = 0;
                if (rd(player_ptr + OFF_P_HEALTH, &hp, 4)) {
                    if (hp <= 0.0f)
                        was_dead = 1;
                    else if (was_dead) {
                        was_dead = 0;
                        InterlockedIncrement(&reload_n);
                        log_line("retour apres une mort detecte");
                    }
                }
            }
            tick_stack();
            tick_label();
            next_state = now + 100;
        }
        if (warp_to >= 0 && (int)(now - warp_until) >= 0)
            warp_to = -1;                /* demande perimee : jamais de tp surprise */
        /* deblocage du menu bathysphere coupe : suspect du plantage au chargement du 2026-12-04 */
        if (0 && bathy_mask && player_ptr && (int)(now - player_since) > 3000 && resolve_pe())
            unlock_bathyspheres();
        if (warp_to >= 0 && player_ptr && (int)(now - player_since) > 3000 && resolve_pe())
            do_warp();
        if (key_up_at && (int)(now - key_up_at) >= 0) {
            key_up_at = 0;
            quick_save_key(1);
        } else if (0 && !key_up_at && autosave_ready(now))   /* coupe : le jeu plante pendant la sauvegarde */
            do_autosave();
        if (shop_strip_until && (int)(now - shop_strip_until) >= 0)
            shop_strip_until = 0;
        else if (shop_strip_until && ap_remove_n <= 0 && (int)(now - ap_remove_at) >= 0) {
            ap_remove_n = 1;
            ap_remove_at = now + 1000;
        }
        if (ap_remove_n > 0 && (int)(now - ap_remove_at) >= 0 && player_ptr
            && (int)(now - player_since) > 3000 && resolve_pe()) {
            remove_ap_item();
            ap_remove_at = now + 300;
        }
        if (pend_n > 0 && (int)(now - grant_next_tick) >= 0 && player_ptr
            && (int)(now - player_since) > 3000 && resolve_pe()) {
            Grant g = pend[0];
            memmove(&pend[0], &pend[1], sizeof(Grant) * (pend_n - 1));
            pend_n--;
            do_grant(&g);
            grant_next_tick = GetTickCount() + 100;
        }
        LeaveCriticalSection(&lock);
    }
    InterlockedExchange(&tick_busy, 0);
}

/* ------------------------------------------------------------------ pipe */
static int answer(HANDLE pipe, const char *json)
{
    DWORD wrote = 0;
    char nl = '\n';
    int n = lstrlenA(json);
    if (!WriteFile(pipe, json, (DWORD)n, &wrote, NULL) || (int)wrote != n)
        return 0;
    if (!WriteFile(pipe, &nl, 1, &wrote, NULL) || wrote != 1)
        return 0;
    FlushFileBuffers(pipe);
    return 1;
}

static int json_string(const char *req, const char *key, char *dst, int cap)
{
    char pat[40];
    const char *p;
    int i = 0;
    wsprintfA(pat, "\"%s\"", key);
    p = strstr(req, pat);
    if (!p)
        return 0;
    p = strchr(p + lstrlenA(pat), '"');
    if (!p)
        return 0;
    p++;
    while (*p && *p != '"' && i < cap - 1) {
        if (*p == '\\' && p[1])
            p++;
        dst[i++] = *p++;
    }
    dst[i] = 0;
    return 1;
}

static int json_int(const char *req, const char *key, int *out)
{
    char pat[40];
    const char *p;
    int neg = 0;
    wsprintfA(pat, "\"%s\"", key);
    p = strstr(req, pat);
    if (!p)
        return 0;
    p += lstrlenA(pat);
    while (*p == ' ' || *p == ':' || *p == '"')
        p++;
    if (*p == 't') { *out = 1; return 1; }
    if (*p == 'f') { *out = 0; return 1; }
    if (*p == '-') { neg = 1; p++; }
    if (*p < '0' || *p > '9')
        return 0;
    *out = 0;
    while (*p >= '0' && *p <= '9')
        *out = *out * 10 + (*p++ - '0');
    if (neg)
        *out = -*out;
    return 1;
}

static void fmt_f(char *dst, float v)
{
    int whole, frac;
    if (!(v > -1.0e7f && v < 1.0e7f))
        v = 0.0f;       /* position illisible (NaN, geante) : un JSON invalide bloquait tout le client */
    whole = (int)v;
    frac = (int)((v - (float)whole) * 10.0f);
    if (frac < 0)
        frac = -frac;
    wsprintfA(dst, "%s%d.%d", v < 0 && whole == 0 ? "-" : "", whole, frac);
}

/* ------------------------------------------------------------------ marqueurs (overlay du client) */
#define MARK_MAX 24
#define MARK_RANGE2 (2000.0f * 2000.0f)

/* pose camera : position du joueur + rotation du controleur (UE : 65536 = 360 deg). */
static void read_pose(char *dst)
{
    float pos[3] = {0, 0, 0};
    DWORD rot[2] = {0, 0}, p = player_ptr, c = ctrl_ptr;
    char fx[24], fy[24], fz[24], fyaw[24], fpitch[24];
    int yaw, pitch;
    if (p)
        rd(p + OFF_LOC, pos, 12);
    if (c ? !rd(c + OFF_ROT, rot, 8) : (p && !rd(p + OFF_ROT, rot, 8)))
        rot[0] = rot[1] = 0;
    pitch = (int)(rot[0] & 0xFFFF);
    yaw = (int)(rot[1] & 0xFFFF);
    if (pitch > 32767)
        pitch -= 65536;
    fmt_f(fx, pos[0]);
    fmt_f(fy, pos[1]);
    fmt_f(fz, pos[2]);
    fmt_f(fyaw, yaw * (360.0f / 65536.0f));
    fmt_f(fpitch, pitch * (360.0f / 65536.0f));
    wsprintfA(dst, "\"px\":%s,\"py\":%s,\"pz\":%s,\"pyaw\":%s,\"ppitch\":%s", fx, fy, fz, fyaw, fpitch);
}

/* les emplacements actifs non faits les plus proches ; appeler sous lock */
static void append_markers(char *body, int cap)
{
    static const char *KN[] = { "pickup", "container", "animated", "safe", "machine" };
    int best[MARK_MAX], n = 0, i, j;
    float bd[MARK_MAX], pos[3];
    Track *list = trk[trk_cur];
    static Check prev[MARK_MAX];           /* marqueurs envoyes au tour precedent : evite le clignotement a la limite des 24 */
    static int prev_n;
    lstrcatA(body, ",\"markers\":[");
    if (player_ptr && rd(player_ptr + OFF_LOC, pos, 12)) {
        for (i = 0; i < trk_n[trk_cur]; i++) {
            Track *t = &list[i];
            DWORD v = 0;
            float dx, dy, dz, d;
            if (t->done || t->kind == K_ANIMATED || !in_scope(t->tier) || lstrcmpA(t->map, live_map) != 0)
                continue;
            if (t->x == 0 && t->y == 0 && t->z == 0)
                continue;
            if (t->enemy) {                    /* seulement un cadavre qui a encore un check */
                char path[24];
                if (!t->owner || !rd32(t->owner + OFF_P_HEALTH, &v) || v != 0
                    || !next_corpse(t->map, path) || !label_find(t->map, path))
                    continue;
            }
            if (t->kind == K_PICKUP && rd32(t->ptr + OFF_FLAGS_D, &v) && (v & BIT_DELETED))
                continue;
            if (!t->enemy) {                   /* pas de marqueur hors seed : le client n'envoie un nom qu'aux checks reels */
                char sp[PATH_LEN];
                const char *tx = label_find(t->map, t->path);
                if (!tx && t->parent[0])
                    tx = label_find(t->map, t->parent);
                if (!tx && t->kind == K_MACHINE && shop_next(t, sp) == 1)
                    tx = label_find(t->map, sp);
                if (!tx)
                    continue;
            }
            dx = t->x - pos[0];
            dy = t->y - pos[1];
            dz = t->z - pos[2];
            d = dx * dx + dy * dy + dz * dz;
            {
                /* check vise par un indice (nom envoye par le client) : toujours transmis, en tete */
                char path[24];
                const char *text = t->enemy ? (next_corpse(t->map, path) ? label_find(t->map, path) : NULL)
                                            : label_find(t->map, t->path);
                if (!(text && starts(text, "INDICE!")) && !t->enemy && t->parent[0])
                    text = label_find(t->map, t->parent);
                if (text && starts(text, "INDICE!"))
                    d -= 1.0e12f;
            }
            {
                int k;                         /* deja affiche : garde sa place un peu plus loin (hysteresis) */
                for (k = 0; k < prev_n; k++)
                    if (lstrcmpA(prev[k].path, t->path) == 0 && lstrcmpA(prev[k].map, t->map) == 0) {
                        if (d > 0)
                            d *= 0.64f;
                        break;
                    }
            }
            if (!(d <= MARK_RANGE2 * 1.3f) || (n == MARK_MAX && d >= bd[n - 1]))
                continue;
            if (n < MARK_MAX)
                n++;
            for (j = n - 1; j > 0 && bd[j - 1] > d; j--) {
                bd[j] = bd[j - 1];
                best[j] = best[j - 1];
            }
            bd[j] = d;
            best[j] = i;
        }
    }
    prev_n = n;
    for (i = 0; i < n; i++) {
        lstrcpynA(prev[i].map, list[best[i]].map, sizeof prev[i].map);
        lstrcpynA(prev[i].path, list[best[i]].path, PATH_LEN);
    }
    for (i = 0; i < n; i++) {
        Track *t = &list[best[i]];
        char chunk[320], fx[24], fy[24], fz[24];
        fmt_f(fx, t->x);
        fmt_f(fy, t->y);
        fmt_f(fz, t->z);
        char corpse[24];
        const char *shown = t->path;
        if (t->enemy && next_corpse(t->map, corpse))
            shown = corpse;
        wsprintfA(chunk, "%s{\"map\":\"%s\",\"path\":\"%s\",\"kind\":\"%s\",\"x\":%s,\"y\":%s,\"z\":%s}",
                  i ? "," : "", t->map, shown, KN[t->kind], fx, fy, fz);
        if (lstrlenA(body) + lstrlenA(chunk) < cap - 8)
            lstrcatA(body, chunk);
    }
    lstrcatA(body, "]");
}

static void answer_poll(HANDLE pipe)
{
    static char body[40000];
    char chunk[400], pose[200];
    int i, emit;
    Check sent[24];
    EnterCriticalSection(&lock);
    read_pose(pose);
    wsprintfA(body,
        "{\"ok\":true,\"proto\":%d,\"mod\":\"bs1live\",\"connected\":true,\"scan\":\"%s\",\"map\":\"%s\","
        "\"player\":%d,%s,\"tracked\":%d,\"names\":%d,\"objects\":%d,"
        "\"pending\":%d,\"give_ok\":%d,\"give_fail\":%d,\"ticks\":%ld,\"victory\":%d,\"reload\":%ld,\"claimed\":%d,\"checks\":[",
        PROTO, scan_state, live_map, player_ptr != 0, pose, trk_n[trk_cur], gn_num, go_num,
        pend_n, give_ok, give_fail, tick_count, victory, reload_n, claimed_n);
    emit = queue_n > 24 ? 24 : queue_n;
    for (i = 0; i < emit; i++) {
        sent[i] = queue[i];
        wsprintfA(chunk, "%s{\"map\":\"%s\",\"path\":\"%s\",\"kind\":\"%s\"}", i ? "," : "", queue[i].map,
                  queue[i].path, queue[i].kind);
        if (lstrlenA(body) + lstrlenA(chunk) < (int)sizeof body - 8)
            lstrcatA(body, chunk);
    }
    lstrcatA(body, "]");
    append_markers(body, (int)sizeof body - 2);
    lstrcatA(body, "}");
    LeaveCriticalSection(&lock);
    answer(pipe, body);
}

static void handle_ack(const char *req)
{
    char map[20], path[PATH_LEN];
    int i;
    if (!json_string(req, "map", map, sizeof map) || !json_string(req, "path", path, sizeof path))
        return;
    EnterCriticalSection(&lock);
    for (i = 0; i < queue_n; i++)
        if (lstrcmpA(queue[i].map, map) == 0 && lstrcmpA(queue[i].path, path) == 0) {
            memmove(&queue[i], &queue[i + 1], sizeof(Check) * (queue_n - i - 1));
            queue_n--;
            break;
        }
    LeaveCriticalSection(&lock);
}

static void handle_grant(HANDLE pipe, const char *req)
{
    char kind[16], name[40], json[200];
    int amount = 1;
    Grant g;
    memset(&g, 0, sizeof g);
    json_string(req, "kind", kind, sizeof kind);
    json_string(req, "name", name, sizeof name);
    json_int(req, "amount", &amount);
    lstrcpynA(g.name, name, sizeof g.name);
    g.amount = amount;
    g.ensure = lstrcmpA(kind, "ensure") == 0;     /* class grant, skipped if already owned */
    if (lstrcmpA(kind, "credits") == 0) g.kind = G_CREDITS;
    else if (lstrcmpA(kind, "adam") == 0) g.kind = G_ADAM;
    else if (lstrcmpA(kind, "eve") == 0) g.kind = G_EVE;
    else if (lstrcmpA(kind, "health_drain") == 0) g.kind = G_HEALTH_DRAIN;
    else if (lstrcmpA(kind, "eve_drain") == 0) g.kind = G_EVE_DRAIN;
    else if (lstrcmpA(kind, "none") == 0) { answer(pipe, "{\"ok\":true,\"proto\":5,\"skipped\":true}"); return; }
    else {
        g.kind = lstrcmpA(kind, "take") == 0 ? G_TAKE : G_CLASS;
        if (!name[0]) { answer(pipe, "{\"ok\":false,\"proto\":5,\"error\":\"name\"}"); return; }
        if (lstrcmpA(scan_state, "ok") != 0) { answer(pipe, "{\"ok\":false,\"proto\":5,\"error\":\"scan\"}"); return; }
        if (!f_give)
            f_give = find_function("GiveItemClass", "ShockPlayer");
        g.cls = find_class_cached(name);   /* resolu ici (lecture seule) */
        if (!g.cls) {
            wsprintfA(json, "{\"ok\":false,\"proto\":5,\"error\":\"class\",\"name\":\"%s\"}", name);
            answer(pipe, json);
            return;
        }
    }
    EnterCriticalSection(&lock);
    if (pend_n >= MAX_GRANT) {
        LeaveCriticalSection(&lock);
        answer(pipe, "{\"ok\":false,\"proto\":5,\"error\":\"full\"}");
        return;
    }
    pend[pend_n++] = g;
    grant_total++;
    LeaveCriticalSection(&lock);
    wsprintfA(json, "{\"ok\":true,\"proto\":5,\"queued\":true,\"name\":\"%s\",\"pending\":%d}", name, pend_n);
    answer(pipe, json);
}

static void serve(HANDLE pipe)
{
    char req[1024], op[24];
    DWORD got = 0, n;
    while (got < sizeof req - 1) {
        if (!ReadFile(pipe, req + got, 1, &n, NULL) || n == 0)
            return;
        if (req[got] == '\n')
            break;
        got += n;
    }
    req[got] = 0;
    op[0] = 0;
    json_string(req, "op", op, sizeof op);
    if (lstrcmpA(op, "ping") == 0) {
        char json[200];
        wsprintfA(json, "{\"ok\":true,\"proto\":5,\"connected\":true,\"pid\":%lu,\"bits\":32,\"mod\":\"bs1live\"}",
                  GetCurrentProcessId());
        answer(pipe, json);
    } else if (lstrcmpA(op, "poll") == 0 || lstrcmpA(op, "where") == 0) {
        answer_poll(pipe);
    } else if (lstrcmpA(op, "pose") == 0) {
        char pose[200], json[300];
        read_pose(pose);
        wsprintfA(json, "{\"ok\":true,\"proto\":5,%s}", pose);
        answer(pipe, json);
    } else if (lstrcmpA(op, "ack") == 0) {
        handle_ack(req);
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "grant") == 0) {
        handle_grant(pipe, req);
    } else if (lstrcmpA(op, "cfg") == 0) {
        int v;
        if (json_int(req, "scope", &v))
            scope_mask = v;
        if (json_int(req, "strip", &v))
            strip_on = v ? 1 : 0;
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "claim") == 0) {
        char map[20], path[PATH_LEN];
        if (json_string(req, "map", map, sizeof map) && json_string(req, "path", path, sizeof path)) {
            EnterCriticalSection(&lock);
            claimed_add(map, path);
            LeaveCriticalSection(&lock);
        }
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "price") == 0) {
        char map[20], path[PATH_LEN];
        int cost;
        if (json_string(req, "map", map, sizeof map) && json_string(req, "path", path, sizeof path)
            && json_int(req, "cost", &cost) && cost >= 0) {
            EnterCriticalSection(&lock);
            price_set(map, path, cost);
            LeaveCriticalSection(&lock);
        }
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "label") == 0) {
        char map[20], path[PATH_LEN], text[LABEL_LEN];
        if (json_string(req, "map", map, sizeof map) && json_string(req, "path", path, sizeof path)
            && json_string(req, "text", text, sizeof text)) {
            EnterCriticalSection(&lock);
            label_set(map, path, text);
            LeaveCriticalSection(&lock);
        }
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "warp") == 0) {
        char map[20];
        int i, found = -1;
        if (json_string(req, "map", map, sizeof map))
            for (i = 0; i < WARP_N; i++)
                if (lstrcmpA(WARPS[i][0], map) == 0)
                    found = i;
        if (found >= 0) {
            EnterCriticalSection(&lock);
            warp_to = found;
            warp_until = GetTickCount() + 60000;
            LeaveCriticalSection(&lock);
            answer(pipe, "{\"ok\":true,\"proto\":5}");
        } else
            answer(pipe, "{\"ok\":false,\"proto\":5,\"error\":\"map\"}");
    } else if (lstrcmpA(op, "unlock") == 0) {
        char map[20];
        int i;
        if (json_string(req, "map", map, sizeof map))
            for (i = 0; i < WARP_N; i++)
                if (lstrcmpA(WARPS[i][0], map) == 0)
                    InterlockedExchange(&bathy_mask, bathy_mask | (1L << i));
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "autosave") == 0) {
        EnterCriticalSection(&lock);
        save_wanted = 1;
        save_after = GetTickCount() + 3000;
        LeaveCriticalSection(&lock);
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else if (lstrcmpA(op, "reset") == 0) {
        bathy_mask = 0;
        EnterCriticalSection(&lock);
        label_n = 0;
        claimed_n = 0; queue_n = 0; pend_n = 0; victory = 0; atlas_seen_alive = 0;
        trk_n[0] = trk_n[1] = 0;        /* forget per-object state (done/seen): rebuilt by the walker */
        ap_remove_n = 0;
        LeaveCriticalSection(&lock);
        answer(pipe, "{\"ok\":true,\"proto\":5}");
    } else
        answer(pipe, "{\"ok\":false,\"proto\":5,\"error\":\"op\"}");
}

static DWORD WINAPI bridge_thread(void *unused)
{
    HANDLE pipe;
    (void)unused;
    log_line("bs1live attached 1.0.2");
    for (;;) {
        pipe = CreateNamedPipeA("\\\\.\\pipe\\Bs2Live", PIPE_ACCESS_DUPLEX,
                                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 4, 65536, 65536, 0, NULL);
        if (pipe == INVALID_HANDLE_VALUE) {
            Sleep(1000);
            continue;
        }
        if (ConnectNamedPipe(pipe, NULL) || GetLastError() == ERROR_PIPE_CONNECTED)
            serve(pipe);
        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
    }
    return 0;
}

static DWORD WINAPI walker_thread(void *unused)
{
    (void)unused;
    for (;;) {
        if (lstrcmpA(scan_state, "ok") != 0) {
            try_scan();
            Sleep(800);
            continue;
        }
        /* GNames / GObjects grandissent pendant le chargement : relire les compteurs */
        {
            DWORD n = 0, m = 0, d = 0;
            if (rd32((DWORD)exe_base + GNAMES_RVA, &d) && rd32((DWORD)exe_base + GNAMES_RVA + 4, &n) && d) {
                gn_data = d;
                gn_num = (int)n;
            }
            if (rd32((DWORD)exe_base + GOBJECTS_RVA, &d) && rd32((DWORD)exe_base + GOBJECTS_RVA + 4, &m) && d) {
                go_data = d;
                go_num = (int)m;
            }
        }
        name_gen++;
        slot_repaired = 0;
        scan_world();
        if (slot_repaired) {
            char line[80];
            wsprintfA(line, "reparation : %d slots de butin invalides vides", slot_repaired);
            log_line(line);
        }
        {
            static int last = -1;
            int q, np = 0, nc = 0, tot = trk_n[trk_cur];
            static DWORD beat;
            if (tot != last || GetTickCount() - beat > 30000) {
                beat = GetTickCount();
                char line[160];
                for (q = 0; q < tot; q++) {
                    if (trk[trk_cur][q].kind == K_PICKUP) np++;
                    if (trk[trk_cur][q].kind == K_CONTAINER) nc++;
                }
                wsprintfA(line, "walk %s suivis=%d pickups=%d conteneurs=%d objets=%d joueur=%d ticks=%ld scope=%d",
                          live_map, tot, np, nc, go_num, player_ptr != 0, tick_count, scope_mask);
                log_line(line);
                last = tot;
            }
        }
        Sleep(1500);
    }
    return 0;
}

/* ------------------------------------------------------------------ hook DirectInput (tick sur le thread du jeu) */
typedef struct DevHook { void **vt; void *state; void *data; } DevHook;
static DevHook dev_hooks[8];
static volatile int dev_hook_n;
static void *orig_create_device;

static void patch_slot(void **vt, int idx, void *hook, void **orig)
{
    DWORD old;
    if (!VirtualProtect(&vt[idx], sizeof(void *), PAGE_READWRITE, &old))
        return;
    *orig = vt[idx];
    vt[idx] = hook;
    VirtualProtect(&vt[idx], sizeof(void *), old, &old);
}

static DevHook *find_dev_hook(void *self)
{
    void **vt;
    int i, n = dev_hook_n;
    if (!self)
        return NULL;
    vt = *(void ***)self;
    for (i = 0; i < n; i++)
        if (dev_hooks[i].vt == vt)
            return &dev_hooks[i];
    return NULL;
}

static HRESULT WINAPI hk_get_state(void *self, DWORD cb, void *data)
{
    typedef HRESULT (WINAPI *Fn)(void *, DWORD, void *);
    DevHook *h = find_dev_hook(self);
    HRESULT r;
    if (!h || !h->state)
        return (HRESULT)0x80004005;
    r = ((Fn)h->state)(self, cb, data);
    game_tick();
    return r;
}

static HRESULT WINAPI hk_get_data(void *self, DWORD cb, void *data, DWORD *n, DWORD flags)
{
    typedef HRESULT (WINAPI *Fn)(void *, DWORD, void *, DWORD *, DWORD);
    DevHook *h = find_dev_hook(self);
    HRESULT r;
    if (!h || !h->data)
        return (HRESULT)0x80004005;
    r = ((Fn)h->data)(self, cb, data, n, flags);
    game_tick();
    return r;
}

static void hook_device(void **vt)
{
    DevHook *e;
    int i;
    if (!vt || dev_hook_n >= 8)
        return;
    for (i = 0; i < dev_hook_n; i++)
        if (dev_hooks[i].vt == vt)
            return;
    e = &dev_hooks[dev_hook_n];
    patch_slot(vt, 9, (void *)hk_get_state, &e->state);   /* IDirectInputDevice8::GetDeviceState */
    patch_slot(vt, 10, (void *)hk_get_data, &e->data);    /* ::GetDeviceData */
    e->vt = vt;
    dev_hook_n++;
    log_line("tick: device hooked");
}

static HRESULT WINAPI hk_create_device(void *self, const void *guid, void **dev, void *outer)
{
    typedef HRESULT (WINAPI *Fn)(void *, const void *, void **, void *);
    HRESULT r = ((Fn)orig_create_device)(self, guid, dev, outer);
    if (r >= 0 && dev && *dev)
        hook_device(**(void ****)dev);
    return r;
}

static void hook_dinput(void *iface)
{
    void **vt;
    if (!iface || orig_create_device)
        return;
    vt = *(void ***)iface;
    patch_slot(vt, 3, (void *)hk_create_device, &orig_create_device);  /* IDirectInput8::CreateDevice */
    log_line("tick: IDirectInput8 hooked");
}

/* ------------------------------------------------------------------ F10 : passer la video Bink en cours */
#define SKIP_KEY VK_F10
typedef int (WINAPI *BinkDoFn)(DWORD *bink);
typedef void (WINAPI *BinkGotoFn)(DWORD *bink, DWORD frame, int flags);
static void *orig_bink_do;
static BinkGotoFn bink_goto;
static DWORD skip_until;
static int skip_was_down;

static int WINAPI hk_bink_do(DWORD *bink)
{
    DWORD pid = 0, now = GetTickCount();
    int down;
    GetWindowThreadProcessId(GetForegroundWindow(), &pid);
    down = pid == GetCurrentProcessId() && (GetAsyncKeyState(SKIP_KEY) & 0x8000) != 0;
    if (down && !skip_was_down)
        skip_until = now + 250;
    skip_was_down = down;
    /* HBINK : +0x08 Frames, +0x0C FrameNum */
    if (bink && bink_goto && (LONG)(skip_until - now) > 0 && bink[2] > 2 && bink[3] < bink[2] - 1) {
        char line[96];
        snprintf(line, sizeof line, "skip: video %lux%lu image %lu/%lu", bink[0], bink[1], bink[3], bink[2]);
        log_line(line);
        bink_goto(bink, bink[2], 1);
    }
    return ((BinkDoFn)orig_bink_do)(bink);
}

/* Les videos de fin (SavedGatherers.bik, HarvestedGatherers.bik) ne sont jouees qu'apres la mort de
   Fontaine, dont les PV ne tombent pas toujours a 0 : leur ouverture vaut victoire. */
typedef DWORD *(WINAPI *BinkOpenFn)(const char *name, DWORD flags);
static void *orig_bink_open;

static DWORD *WINAPI hk_bink_open(const char *name, DWORD flags)
{
    char low[260], line[320];
    int i = 0;
    if (name && !(flags & 0x00800000u)) {         /* BINKFILEHANDLE : name n'est pas un texte */
        while (i < (int)sizeof low - 1 && name[i]) {
            low[i] = name[i] >= 'A' && name[i] <= 'Z' ? (char)(name[i] + 32) : name[i];
            i++;
        }
    }
    low[i] = 0;
    if (i) {
        snprintf(line, sizeof line, "video: %s", low);
        log_line(line);
        if (!victory && (strstr(low, "savedgatherers") || strstr(low, "harvestedgatherers"))) {
            victory = 1;
            log_line("victory: video de fin");
        }
    }
    return ((BinkOpenFn)orig_bink_open)(name, flags);
}

static void hook_bink(void)
{
    BYTE *base = (BYTE *)GetModuleHandleW(NULL);
    HMODULE bink = GetModuleHandleW(L"bink2w32.dll");
    IMAGE_NT_HEADERS *nt;
    IMAGE_IMPORT_DESCRIPTOR *d;
    DWORD rva;
    if (!base || !bink || orig_bink_do)
        return;
    bink_goto = (BinkGotoFn)GetProcAddress(bink, "_BinkGoto@12");
    if (!bink_goto) {
        log_line("skip: BinkGoto introuvable");
        return;
    }
    nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    rva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (!rva)
        return;
    for (d = (IMAGE_IMPORT_DESCRIPTOR *)(base + rva); d->Name; d++) {
        IMAGE_THUNK_DATA *names, *iat;
        if (lstrcmpiA((char *)(base + d->Name), "bink2w32.dll") || !d->OriginalFirstThunk)
            continue;
        names = (IMAGE_THUNK_DATA *)(base + d->OriginalFirstThunk);
        iat = (IMAGE_THUNK_DATA *)(base + d->FirstThunk);
        for (; names->u1.AddressOfData; names++, iat++) {
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal))
                continue;
            {
                const char *fn = (char *)((IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData))->Name;
                if (!strcmp(fn, "_BinkDoFrame@4")) {
                    patch_slot((void **)&iat->u1.Function, 0, (void *)hk_bink_do, &orig_bink_do);
                    log_line("skip: F10 actif (videos)");
                } else if (!strcmp(fn, "_BinkOpen@8")) {
                    patch_slot((void **)&iat->u1.Function, 0, (void *)hk_bink_open, &orig_bink_open);
                    log_line("victoire : videos de fin surveillees");
                }
            }
        }
    }
    if (!orig_bink_open)
        log_line("victoire : import BinkOpen introuvable");
    if (orig_bink_do)
        return;
    log_line("skip: import BinkDoFrame introuvable");
}

static void load_real(void)
{
    WCHAR path[MAX_PATH];
    UINT n;
    if (real_module)
        return;
    n = GetSystemDirectoryW(path, MAX_PATH);
    if (!n || n + 16 >= MAX_PATH)
        return;
    lstrcatW(path, L"\\dinput8.dll");
    real_module = LoadLibraryW(path);
    if (real_module)
        real_create = (CreateFn)GetProcAddress(real_module, "DirectInput8Create");
}

/* ------------------------------------------------------------------ enregistreur de plantage */
/* Sur une violation d'acces : adresse fautive, registres et retours trouves sur la pile dans bs1live.log,
   et un minidump bs1crash_N.dmp (3 max par lancement).  Ne corrige rien : l'exception suit son cours. */
typedef BOOL (WINAPI *DumpFn)(HANDLE, DWORD, HANDLE, int, void *, void *, void *);
static DumpFn dump_fn;
static volatile LONG crash_count;

static LONG WINAPI crash_log(EXCEPTION_POINTERS *x)
{
    EXCEPTION_RECORD *r = x->ExceptionRecord;
    CONTEXT *c = x->ContextRecord;
    DWORD base = (DWORD)GetModuleHandleW(NULL), self = (DWORD)self_module, v;
    char line[400];
    WCHAR path[MAX_PATH], name[32];
    HANDLE file;
    LONG k;
    int i, len, found = 0;
    if (r->ExceptionCode != EXCEPTION_ACCESS_VIOLATION)
        return EXCEPTION_CONTINUE_SEARCH;
    k = InterlockedIncrement(&crash_count);
    if (k > 3)
        return EXCEPTION_CONTINUE_SEARCH;
    wsprintfA(line, "CRASH %d eip=%08lX exe+%lX mod=%08lX %s adresse=%08lX tid=%lu map=%s", (int)k, c->Eip,
              c->Eip - base, self, r->ExceptionInformation[0] ? "ecriture" : "lecture",
              (DWORD)r->ExceptionInformation[1], GetCurrentThreadId(), live_map);
    log_line(line);
    wsprintfA(line, "CRASH regs eax=%08lX ebx=%08lX ecx=%08lX edx=%08lX esi=%08lX edi=%08lX ebp=%08lX esp=%08lX",
              c->Eax, c->Ebx, c->Ecx, c->Edx, c->Esi, c->Edi, c->Ebp, c->Esp);
    log_line(line);
    len = wsprintfA(line, "CRASH pile");
    for (i = 0; i < 1024 && found < 24; i++) {
        if (!rd32(c->Esp + (DWORD)i * 4, &v))
            break;
        if (v > base + 0x1000 && v < base + 0x02000000u)
            len += wsprintfA(line + len, " exe+%lX", v - base), found++;
        else if (v > self + 0x1000 && v < self + 0x00080000u)
            len += wsprintfA(line + len, " mod+%lX", v - self), found++;
    }
    log_line(line);
    if (dump_fn) {
        struct { DWORD tid; EXCEPTION_POINTERS *p; BOOL client; } info = {GetCurrentThreadId(), x, FALSE};
        DWORD n = GetModuleFileNameW(self_module, path, MAX_PATH);
        while (n > 0 && path[n - 1] != 92)
            n--;
        path[n] = 0;
        wsprintfW(name, L"bs1crash_%d.dmp", (int)k);
        lstrcatW(path, name);
        file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
        if (file != INVALID_HANDLE_VALUE) {
            /* premier plantage : memoire complete (gros fichier) pour nommer les objets */
            dump_fn(GetCurrentProcess(), GetCurrentProcessId(), file, k == 1 ? 0x2 : 0x41, &info, NULL, NULL);
            CloseHandle(file);
        }
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

static void start_crash_log(void)
{
    HMODULE h = LoadLibraryW(L"dbghelp.dll");
    if (h)
        dump_fn = (DumpFn)GetProcAddress(h, "MiniDumpWriteDump");
    AddVectoredExceptionHandler(0, crash_log);
    log_line("enregistreur de plantage actif");
}

static void start_threads(void)
{
    if (InterlockedCompareExchange(&threads_on, 1, 0) != 0)
        return;
    ncache = (char (*)[40])VirtualAlloc(NULL, (SIZE_T)NAME_CACHE * 40, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    claimed = (char (*)[100])VirtualAlloc(NULL, (SIZE_T)MAX_CLAIMED * 100, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!ncache || !claimed) {
        threads_on = 0;
        return;
    }
    start_crash_log();
    CreateThread(NULL, 0, walker_thread, NULL, 0, NULL);
    CreateThread(NULL, 0, bridge_thread, NULL, 0, NULL);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void *reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        self_module = module;
        DisableThreadLibraryCalls(module);
        InitializeCriticalSection(&lock);
    }
    return TRUE;
}

__declspec(dllexport) HRESULT WINAPI DirectInput8Create(HINSTANCE instance, DWORD version, const void *iid,
                                                        void **out, void *outer)
{
    HRESULT r;
    start_threads();
    hook_bink();
    load_real();
    if (!real_create)
        return (HRESULT)0x8007007E;
    r = real_create(instance, version, iid, out, outer);
    if (r >= 0 && out && *out)
        hook_dinput(*out);
    return r;
}
