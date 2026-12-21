"""Offline version of Harmony3StrictCompat's startup fingerprint check: run before launching the game.
usage: uv run --no-project --with dnfile python -I fpcheck.py [-v]
Reads the Fingerprints dictionary from Source/Harmony3StrictCompat.cs, hashes the same methods in the game
and active-mod DLLs, and prints every method whose IL changed or vanished. Exit code 1 when anything changed.
-v also lists the unchanged ones and the keys whose mod is not active.
First run parses every candidate DLL (about a minute); later runs only re-parse DLLs that changed (seconds).
Also prints a line (and exits 1) when GitHub has a newer GABS release than the installed gabs.exe.
Also keeps local edits to Waylith shader files (Tools/waylith/) in place; see waylith_shaders()."""
import glob, hashlib, json, os, re, shutil, struct, subprocess, sys, urllib.request
from functools import partial
from multiprocessing import Pool
import dnfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from patchscan import active_mods  # name -> folder of every active mod

GAME_DLL = r"M:\Steam\steamapps\common\RimWorld\Assembly-CSharp.dll"  # 1.7 keeps it in the game root
SOURCE = os.path.join(HERE, "..", "Source", "Harmony3StrictCompat.cs")
CACHE = os.path.join(HERE, ".fpcheck_cache.json")
GABS = r"C:\Tools\GABS\gabs.exe"  # standalone binary, no self-update; RimBridgeServer (its game side) updates through Steam
WAYLITH_SHADERS = r"M:\Steam\steamapps\common\RimWorld\Data\Core\Shaders"
# Our edited copy in Tools/waylith/ -> sha256 of the stock Waylith file it was made from.
# LightOverlay: per-pixel dither so the day/night fade doesn't step (unorm8 rounding of the uniform sky colour).
SHADER_EDITS = {
    r"Map\LightOverlay.frag.glsl": "8d8274ed2c5fa8dc5a86b7b56b7e9058f45875c4a7a4763aa5aefadd93e46c05",
}


def waylith_shaders():
    """Waylith compiles its GLSL at game start, so an update that restores a stock shader drops our edit. Re-copy the
    edit when the game file is the exact stock file it was made from; report when Waylith shipped a different one."""
    out = []
    for rel, stock in SHADER_EDITS.items():
        game, ours = os.path.join(WAYLITH_SHADERS, rel), os.path.join(HERE, "waylith", os.path.basename(rel))
        cur = open(game, "rb").read() if os.path.exists(game) else None
        if cur == open(ours, "rb").read():
            continue
        if cur is not None and hashlib.sha256(cur).hexdigest() == stock:
            shutil.copyfile(ours, game)
            continue
        out.append(f"Waylith shader {rel} changed (new stock version?): local edit not applied, compare with Tools/waylith/")
    return out



ACTIVE_IDS = None


def active_ids():
    global ACTIVE_IDS
    if ACTIVE_IDS is None:
        cfg = os.path.expandvars(r"%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config\ModsConfig.xml")
        txt = open(cfg, encoding="utf-8").read().split("<activeMods>")[1].split("</activeMods>")[0]
        ACTIVE_IDS = {x.lower() for x in re.findall(r"<li>([^<]+)</li>", txt)}
    return ACTIVE_IDS


def dll_dirs(mod):
    """DLLs the game loads for 1.7. Like the game, a LoadFolders.xml without a v1.7 block uses its newest older
    block, and IfModActive folders count only when one of their mods is active."""
    lf = os.path.join(mod, "LoadFolders.xml")
    dirs = []
    if os.path.exists(lf):
        blocks = {float(v): body for v, body in re.findall(r"<v(\d+\.\d+)>(.*?)</v\1>", open(lf, encoding="utf-8-sig", errors="replace").read(), re.S | re.I)
                  if float(v) <= 1.7}
        if blocks:
            for attrs, d in re.findall(r"<li([^>]*)>([^<]*)</li>", blocks[max(blocks)]):
                cond = re.search(r'IfModActive="([^"]*)"', attrs)
                if cond and not {x.strip().lower() for x in cond[1].split(",")} & active_ids():
                    continue
                dirs.append(os.path.join(mod, d.strip().strip("/\\")) if d.strip() not in ("/", "") else mod)
    if not dirs:
        vers = sorted((d for d in os.listdir(mod) if re.fullmatch(r"\d+\.\d+", d) and float(d) <= 1.7), key=float)
        dirs = [mod, os.path.join(mod, "Common")] + ([os.path.join(mod, vers[-1])] if vers else [])
    return [p for d in dirs for p in glob.glob(os.path.join(d, "Assemblies", "*.dll"))]


def recorded():
    src = open(SOURCE, encoding="utf-8-sig").read()
    block = src.split("Dictionary<string, ulong> Fingerprints", 1)[1].split("};", 1)[0]
    return {k: int(v, 16) for k, v in re.findall(r'\["([^"]+)"\]\s*=\s*0x([0-9A-Fa-f]+)', block)}


def fnv(b):
    h = 0xcbf29ce484222325
    for x in b:
        h = ((h ^ x) * 0x100000001b3) & 0xffffffffffffffff
    return h


def il(pe, rva):
    d, off = pe.__data__, pe.get_offset_from_rva(rva)
    if d[off] & 3 == 2:  # tiny header
        return d[off + 1:off + 1 + (d[off] >> 2)]
    return d[off + 12:off + 12 + struct.unpack_from("<I", d, off + 4)[0]]


def namespace(type_name):
    outer = type_name.split("+", 1)[0]
    return outer.rsplit(".", 1)[0] if "." in outer else None


def scan(dll, wanted_types, iter_outer):
    """{full type name: {method name: [hashes]}} for the wanted types this DLL defines, plus the
    compiler-generated classes ("Outer+<Method>d__N") nested in iter_outer types. The key "" lists the
    wanted types' namespaces this DLL defines, so a type that vanished from a still-active mod shows."""
    data = open(dll, "rb").read()
    # cheap pre-filter: a wanted namespace must appear in the #Strings heap
    if not any(ns.encode() in data for ns in {namespace(t) for t in wanted_types} if ns):
        return {}
    pe = dnfile.dnPE(data=data)
    tables = pe.net.mdtables
    types = list(tables.TypeDef)
    parent = {r.NestedClass.row_index: r.EnclosingClass.row_index for r in (tables.NestedClass or [])}

    def full(i):  # 1-based TypeDef row index -> "Namespace.Outer+Inner"
        t = types[i - 1]
        if i in parent:
            return f"{full(parent[i])}+{t.TypeName}"
        return f"{t.TypeNamespace}.{t.TypeName}" if str(t.TypeNamespace) else str(t.TypeName)

    out, wanted_ns, seen_ns = {}, {namespace(t) for t in wanted_types}, set()
    for i, t in enumerate(types, 1):
        name = full(i)
        if i not in parent and str(t.TypeNamespace) in wanted_ns:
            seen_ns.add(str(t.TypeNamespace))
        if name in wanted_types or name.split("+<", 1)[0] in iter_outer:
            methods = out.setdefault(name, {})
            for m in t.MethodList:
                if m.row.Rva:
                    methods.setdefault(str(m.row.Name), []).append(fnv(il(pe, m.row.Rva)))
    if seen_ns:
        out[""] = {"": sorted(seen_ns)}
    return out


def safe_scan(dll, wanted_types, iter_outer):
    try:
        return scan(dll, wanted_types, iter_outer)
    except Exception as e:
        print(f"?? {dll}: {e}")
        return None  # not cached, retried next run


def lookup(found, key):
    """Hashes for a dictionary key, or None when no active DLL defines its type (mod absent)."""
    tname, method = key.split(":", 1)
    if tname not in found:
        return None
    if "/" in method:  # "Type:Iterator/MoveNext" = MoveNext of the compiler-generated iterator class
        outer, inner = method.split("/", 1)
        return [h for t, ms in found.items() if t.startswith(f"{tname}+<{outer}>") for h in ms.get(inner, [])]
    return found[tname].get(method, [])


def lost(prev, mod_of):
    """True when a type's last known DLL [path, mod] belongs to an active mod but the type is gone with it: the mod
    renamed the DLL or namespace (WOWGAG 2026-12-21, GUIPerformancePatch -> WPP). A DLL that is still on disk but not
    loaded sits in an IfModActive folder whose other mod is off, which is normal."""
    return prev is not None and prev[1] in mod_of.values() and (prev[0] in mod_of or not os.path.exists(prev[0]))


def gabs_newer():
    """Line to print when a newer GABS release exists, else None. No gabs.exe, offline, GitHub rate limit or an odd
    version string all give None: this must never fail or hold up a launch beyond the two timeouts."""
    try:
        have = re.search(r"\d+(\.\d+)+", subprocess.run([GABS, "version"], capture_output=True, text=True, timeout=5).stdout)[0]
        req = urllib.request.Request("https://api.github.com/repos/pardeike/GABS/releases/latest", headers={"User-Agent": "fpcheck"})
        latest = json.load(urllib.request.urlopen(req, timeout=4))["tag_name"].lstrip("v")
        ver = lambda v: tuple(int(x) for x in v.split("."))
        if ver(latest) > ver(have):
            return f"GABS {latest} is out, installed {have}: https://github.com/pardeike/GABS/releases (replace {GABS})"
    except Exception:
        pass
    return None


def main():
    verbose = "-v" in sys.argv
    want = recorded()
    wanted_types = {k.split(":", 1)[0] for k in want}
    iter_outer = {k.split(":", 1)[0] for k in want if "/" in k}
    mod_of = {GAME_DLL: "RimWorld (game update)", os.path.join(os.path.dirname(GAME_DLL), "RimWorld.dll"): "RimWorld (game update)"}
    cfg = os.path.expandvars(r"%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config\ModsConfig.xml")
    order = [x.lower() for x in re.findall(r"<li>([^<]+)</li>", open(cfg, encoding="utf-8").read().split("<activeMods>")[1].split("</activeMods>")[0])]
    rank = {}  # dll -> load-order index of its mod (game DLLs sort first)
    for name, folder in active_mods().items():
        about = open(os.path.join(folder, "About", "About.xml"), encoding="utf-8-sig", errors="replace").read()
        about = re.sub(r"<(modDependencies\w*|loadAfter\w*|loadBefore\w*|incompatibleWith\w*)>.*?</\1>", "", about, flags=re.S | re.I)
        pid = re.search(r"<packageId>\s*([^<]+?)\s*</packageId>", about, re.I)[1].lower()
        for d in dll_dirs(folder):
            mod_of[d] = name
            rank[d] = order.index(pid) if pid in order else len(order)
    dlls = list(mod_of)
    # dnfile parsing is slow (game DLL ~10 s), so results are cached per DLL until its size or mtime changes
    stamp = {d: f"{os.path.getsize(d)}:{os.path.getmtime(d)}" for d in dlls}
    try:
        cache = json.load(open(CACHE, encoding="utf-8"))
    except (OSError, ValueError):
        cache = {}
    if cache.get("types") != sorted(wanted_types) or cache.get("v") != 2:  # new type list or cache format: rescan all
        cache = {"v": 2, "types": sorted(wanted_types), "dlls": {}, "owners": cache.get("owners", {})}
    stale = [d for d in dlls if cache["dlls"].get(d, {}).get("stamp") != stamp[d]]
    if stale:
        with Pool() as pool:
            results = pool.map(partial(safe_scan, wanted_types=wanted_types, iter_outer=iter_outer), stale, chunksize=1)
        for d, scanned in zip(stale, results):
            if scanned is not None:
                cache["dlls"][d] = {"stamp": stamp[d], "types": scanned}
    cache["dlls"] = {d: cache["dlls"][d] for d in dlls if d in cache["dlls"]}  # drop inactive mods
    owners = cache.setdefault("owners", {})  # type -> [dll, mod] it was last seen in
    found, owner, ns_owner, owner_mod = {}, {}, {}, {}
    for d, entry in sorted(cache["dlls"].items(), key=lambda kv: rank.get(kv[0], -1)):
        for ns in entry["types"].get("", {}).get("", []):
            ns_owner[ns] = mod_of[d]
        for t, ms in entry["types"].items():
            if t == "": continue
            # an assembly shipped by several mods (VEF's 0ModSettingsFramework.dll, also in ReGrowth 2): the game
            # loads the copy of the first mod in load order, so later mods' copies don't count. Copies inside one
            # mod (1.6 and 1.7 folders) all count, as before
            if owner_mod.setdefault(t, mod_of[d]) != mod_of[d]: continue
            owner[t] = mod_of[d]
            owners[t] = [d, mod_of[d]]
            for m, hs in ms.items():
                found.setdefault(t, {}).setdefault(m, []).extend(hs)

    json.dump(cache, open(CACHE, "w", encoding="utf-8"))
    bad, by_mod = 0, {}
    for key, expected in want.items():
        hashes = lookup(found, key)
        lines = by_mod.setdefault(owner.get(key.split(":", 1)[0], "(mod not active)"), [])
        if hashes is None and namespace(key.split(":", 1)[0]) in ns_owner:
            # mod active (its namespace loads) but the type is gone: the fix silently never attaches
            bad += 1
            by_mod.setdefault(ns_owner[namespace(key.split(":", 1)[0])], []).append(f"GONE     {key}: type no longer exists")
        elif hashes is None and lost(prev := owners.get(key.split(":", 1)[0]), mod_of):
            bad += 1
            by_mod.setdefault(prev[1], []).append(f"GONE     {key}: type and its whole namespace no longer exist (renamed?)")
        elif hashes is None:
            if verbose: lines.append(f"absent   {key}")
        elif not hashes:
            bad += 1
            lines.append(f"MISSING  {key}: method no longer exists")
        # overloads share one key; the game checks the overload the fix targets, so any match counts
        elif expected not in hashes:
            bad += 1
            lines.append(f"CHANGED  {key}: IL {', '.join(f'0x{h:016X}' for h in sorted(set(hashes)))}, recorded 0x{expected:016X}")
        elif verbose:
            lines.append(f"ok       {key}")
    for mod, lines in by_mod.items():
        if lines:
            print(mod)
            for line in lines: print("  " + line)
    print(f"{len(want)} fingerprints, {bad} changed" if bad else f"{len(want)} fingerprints, none changed")
    newer = gabs_newer()
    if newer: print(newer)
    shaders = waylith_shaders()
    for line in shaders: print(line)
    return 1 if bad or newer or shaders else 0


if __name__ == "__main__":
    sys.exit(main())
