"""Checks that every native DLL/EXE in a Windows package folder can find the DLLs it imports.

    python tools/check_imports.py <folder> [--fill-from <dir>] [--system <dir>] [--require-icon <exe>]

An import is satisfied when the DLL is in <folder>, is an API set (api-ms-*, ext-ms-*), or is in the system folder
(default: %SystemRoot%\\System32) and is not part of the Microsoft Visual C++ runtime: CI runners have the VC++
redistributable installed, most PCs do not, so those DLLs must ship with the package. With --fill-from, missing DLLs
found in <dir> (e.g. Visual Studio's VC\\Redist\\MSVC\\<ver>\\x64\\Microsoft.VC143.CRT) are copied into <folder> first,
together with what they import in turn. Managed assemblies (whose only import is mscoree.dll) are skipped.
Prints the copied DLLs, then any import that is still missing (exit code 1). With --require-icon, the named
executable in <folder> must also carry an icon group resource (its Explorer/taskbar icon).
"""
import os
import shutil
import sys

import pefile

VC_RUNTIME_PREFIXES = ("msvcp140", "vcruntime140", "concrt140", "vcomp140", "vccorlib140", "vcamp140")


def is_vc_runtime(name: str) -> bool:
    return name.lower().startswith(VC_RUNTIME_PREFIXES)


def imports_of(path: str):
    pe = pefile.PE(path, fast_load=True)
    pe.parse_data_directories(directories=[
        pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_IMPORT"],
        pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT"],
        pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR"],
    ])
    if getattr(pe, "DIRECTORY_ENTRY_COM_DESCRIPTOR", None) is not None:
        return []  # managed assembly: loaded by the runtime, not through its import table
    names = []
    for attr in ("DIRECTORY_ENTRY_IMPORT", "DIRECTORY_ENTRY_DELAY_IMPORT"):
        for entry in getattr(pe, attr, []):
            names.append(entry.dll.decode("ascii", "replace"))
    return names


def main() -> int:
    args = sys.argv[1:]
    folder = args[0]
    fill = args[args.index("--fill-from") + 1] if "--fill-from" in args else None
    system = args[args.index("--system") + 1] if "--system" in args else os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32")
    system_names = {f.lower() for f in os.listdir(system)} if os.path.isdir(system) else set()
    fill_names = {f.lower(): f for f in os.listdir(fill)} if fill and os.path.isdir(fill) else {}

    copied, missing = [], {}
    while True:
        have = {f.lower() for f in os.listdir(folder)}
        missing.clear()
        for root, _, files in os.walk(folder):
            for f in files:
                if not f.lower().endswith((".dll", ".exe")):
                    continue
                try:
                    names = imports_of(os.path.join(root, f))
                except pefile.PEFormatError:
                    continue
                for n in names:
                    low = n.lower()
                    if low in have or low.startswith(("api-ms-", "ext-ms-")):
                        continue
                    if low in system_names and not is_vc_runtime(low):
                        continue
                    missing.setdefault(n, set()).add(os.path.relpath(os.path.join(root, f), folder))
        fillable = [n for n in missing if n.lower() in fill_names]
        if not fillable:
            break
        for n in fillable:
            shutil.copy2(os.path.join(fill, fill_names[n.lower()]), os.path.join(folder, fill_names[n.lower()]))
            copied.append(fill_names[n.lower()])

    icon_problem = None
    if "--require-icon" in args:
        exe = os.path.join(folder, args[args.index("--require-icon") + 1])
        try:
            pe = pefile.PE(exe, fast_load=True)
            pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_RESOURCE"]])
            res = getattr(pe, "DIRECTORY_ENTRY_RESOURCE", None)
            kinds = [e.id for e in res.entries] if res is not None else []
            if pefile.RESOURCE_TYPE["RT_GROUP_ICON"] not in kinds:
                icon_problem = f"NO ICON in {os.path.basename(exe)} (resource types {kinds})"
        except (OSError, pefile.PEFormatError) as e:
            icon_problem = f"NO ICON: cannot read {exe}: {e}"

    for c in sorted(copied):
        print(f"copied {c}")
    for n, users in sorted(missing.items(), key=lambda kv: kv[0].lower()):
        print(f"MISSING {n} (imported by {', '.join(sorted(users)[:5])}{' ...' if len(users) > 5 else ''})")
    if icon_problem:
        print(icon_problem)
    else:
        if "--require-icon" in args:
            print(f"icon ok in {args[args.index('--require-icon') + 1]}")
    return 1 if missing or icon_problem else 0


if __name__ == "__main__":
    sys.exit(main())
