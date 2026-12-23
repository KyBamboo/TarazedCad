#!/usr/bin/env python3
"""Sets the release number of the source (Directory.Build.props, TarazedRelease), which About shows as "Version v<n>"
and which is tagged on GitHub as v<n>. Run it for each release, before the release build, and commit the change:

    python3 tools/release_version.py 195

With no number it prints the one there is."""
import pathlib, re, sys

props = pathlib.Path(__file__).resolve().parent.parent / "Directory.Build.props"
text = props.read_text(encoding="utf-8")
found = re.search(r"<TarazedRelease>(\d+)</TarazedRelease>", text)
if not found:
    sys.exit("Directory.Build.props has no <TarazedRelease>")
if len(sys.argv) < 2:
    print(f"v{found.group(1)}")
    sys.exit(0)
number = sys.argv[1].lstrip("vV")
if not number.isdigit():
    sys.exit(f"not a release number: {sys.argv[1]}")
props.write_text(text.replace(found.group(0), f"<TarazedRelease>{number}</TarazedRelease>"), encoding="utf-8")
print(f"v{found.group(1)} -> v{number}")
