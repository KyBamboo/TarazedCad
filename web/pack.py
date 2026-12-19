# Packs a built site (an app bundle) for GitHub Pages:
#   - no file may be too big to upload to GitHub in a browser (25 MB a file): every file of _framework above the
#     limit is gzipped in place (<name>.gz, the original removed);
#   - build.json is written at the top, which the page reads first, never from a cache (index.html):
#       "build":  this build's name, a checksum of every file of the site. The page asks for every other file as
#                 <file>?v=<build>, so a visitor never runs one build's page or worker against another's runtime,
#                 whatever the browser or GitHub Pages (which keeps files for ten minutes) still holds;
#       "packed": the names of the gzipped files, which worker.js unpacks on the way in;
#       "sizes":  the bytes of each file of the runtime as fetched, and "total", their sum over the files the
#                 runtime's own list (blazor.boot.json) names: what the loading bar counts;
#   - the runtime's folder "_framework" is renamed "framework" (build.json says so, and worker.js asks there): GitHub
#     Pages leaves out every file and folder whose name starts with an underscore unless a file named .nojekyll is
#     at the top, and that file is lost when the site is uploaded through GitHub's web page (it drops dot files).
#     The packed site therefore needs nothing whose name starts with "_" or "."; .nojekyll is still written, harmless;
#   - what makes the site findable and presentable: about/index.html (web/site-about: the page in plain text and
#     pictures, for people and for search engines), social.png (the picture a shared link shows, assets/social),
#     robots.txt and sitemap.xml;
# Packing a packed site again changes nothing but, if its files changed, the build's name.
#   python3 pack.py <bundle folder> [limit in MB, default 20]
import datetime, gzip, hashlib, json, os, shutil, sys
SITE = 'https://tarazedcad.com'                      # where the site is served: the addresses in robots.txt and sitemap.xml
here = os.path.dirname(os.path.abspath(__file__))
bundle = sys.argv[1]; limit = float(sys.argv[2]) * 1e6 if len(sys.argv) > 2 else 20e6
built = os.path.join(bundle, '_framework'); fw = os.path.join(bundle, 'framework'); listed = os.path.join(bundle, 'build.json')
if os.path.isdir(built):                             # (a site packed before has only "framework")
    shutil.rmtree(fw, ignore_errors=True); os.rename(built, fw)
packed = json.load(open(listed)).get('packed', []) if os.path.exists(listed) else []
for name in sorted(os.listdir(fw)):
    path = os.path.join(fw, name)
    if not os.path.isfile(path) or name.endswith('.gz') or os.path.getsize(path) <= limit: continue
    before = os.path.getsize(path)
    with open(path, 'rb') as f, gzip.GzipFile(path + '.gz', 'wb', compresslevel=9, mtime=0) as g: shutil.copyfileobj(f, g)
    os.remove(path); packed.append(name)
    print(f'{name}: {before / 1e6:.1f} MB -> {os.path.getsize(path + ".gz") / 1e6:.1f} MB')
packed = sorted(set(packed))
old = os.path.join(fw, 'packed.json')                 # (the list's place before build.json)
if os.path.exists(old): os.remove(old)

# The bytes of each file as it is fetched, and the files the runtime will ask for: every name in its own list.
sizes = {n[:-3] if n.endswith('.gz') and n[:-3] in packed else n: os.path.getsize(os.path.join(fw, n)) for n in sorted(os.listdir(fw)) if os.path.isfile(os.path.join(fw, n))}
def names(node):
    if isinstance(node, dict):
        for key, value in node.items():
            if key in sizes: yield key
            yield from names(value)
wanted = set(names(json.load(open(os.path.join(fw, 'blazor.boot.json')))['resources'])) | {'blazor.boot.json'}
total = sum(sizes[n] for n in wanted)

# (Still written, though the site no longer needs it. One line in it, not an empty file: GitHub's upload page refuses
# a file of no bytes.)
with open(os.path.join(bundle, '.nojekyll'), 'w') as f: f.write('GitHub Pages: serve this folder as it is (no Jekyll).\n')

# The public repository's front page: README.md and its pictures (web/site-readme) go into the site's folder, so one
# upload of the folder carries the page and what a visitor to the repository reads. (With .nojekyll, GitHub Pages
# serves README.md as a plain file and index.html stays the page.)
readme = os.path.join(here, 'site-readme')
if os.path.isdir(readme):
    shutil.copyfile(os.path.join(readme, 'README.md'), os.path.join(bundle, 'README.md'))
    shutil.rmtree(os.path.join(bundle, 'pictures'), ignore_errors=True)
    shutil.copytree(os.path.join(readme, 'pictures'), os.path.join(bundle, 'pictures'))

# The page about the program (plain text and the same pictures: what a person or a search engine can read without
# running the program), the picture a shared link shows, and the two files search engines ask a site for.
about = os.path.join(here, 'site-about', 'index.html')
pages = ['/']
if os.path.exists(about):
    os.makedirs(os.path.join(bundle, 'about'), exist_ok=True)
    shutil.copyfile(about, os.path.join(bundle, 'about', 'index.html')); pages.append('/about/')
social = os.path.join(here, '..', 'assets', 'social', 'tarazedcad-social.png')
if os.path.exists(social): shutil.copyfile(social, os.path.join(bundle, 'social.png'))
today = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%d')
with open(os.path.join(bundle, 'robots.txt'), 'w') as f: f.write(f'User-agent: *\nAllow: /\n\nSitemap: {SITE}/sitemap.xml\n')
with open(os.path.join(bundle, 'sitemap.xml'), 'w') as f:
    f.write('<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n'
            + ''.join(f'  <url><loc>{SITE}{p}</loc><lastmod>{today}</lastmod></url>\n' for p in pages) + '</urlset>\n')

# Nothing the site needs may have a name GitHub Pages leaves out or an upload drops (a leading "_" or ".").
stamp_file = os.path.join(bundle, '.stamp')           # (left by the build; not part of the site)
for folder, dirs, files in os.walk(bundle):
    for n in dirs + files:
        if (n.startswith('_') or n.startswith('.')) and os.path.join(folder, n) not in (os.path.join(bundle, '.nojekyll'), stamp_file):
            sys.exit(f'pack.py: {os.path.relpath(os.path.join(folder, n), bundle)} would be left out by GitHub Pages or lost in an upload (its name starts with "_" or ".")')

# The build's name: a checksum of every file of the site, by name and contents (build.json itself aside).
mark = hashlib.sha256()
for folder, _, files in sorted(os.walk(bundle)):
    for f in sorted(files):
        path = os.path.join(folder, f)
        if path in (listed, stamp_file): continue
        mark.update(os.path.relpath(path, bundle).replace(os.sep, '/').encode() + b'\0')
        with open(path, 'rb') as data:
            for block in iter(lambda: data.read(1 << 20), b''): mark.update(block)
build = mark.hexdigest()[:12]
json.dump({'build': build, 'framework': 'framework', 'packed': packed, 'total': total, 'sizes': sizes}, open(listed, 'w'), indent=0)
biggest = max((os.path.getsize(os.path.join(d, f)), f) for d, _, fs in os.walk(bundle) for f in fs)
print(f'build {build}: packed {len(packed)} file(s); {total / 1e6:.1f} MB to fetch; the biggest file is now {biggest[1]}, {biggest[0] / 1e6:.1f} MB')
