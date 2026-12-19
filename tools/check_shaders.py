#!/usr/bin/env python3
# Checks every shader the browser version compiles against the OpenGL ES 3.00 rules, the way a phone's compiler
# reads them. The desktop compiles the same sources as desktop GLSL 3.30, and the test browsers here (software
# GL) accept things a phone refuses, so a fault of that kind was first met on a real phone:
#     vec3 Ls[2] = vec3[2](uKeyDir, uFillDir);   ->   "no default precision defined for variable 'vec3[2]'"
# Three checks: glslangValidator on each shader with the page's first lines in place (the rules themselves); a
# short list of constructs that are legal but known to trip phone compilers; and that the page's GL module
# (web/TarazedCad.Web/gpu.js) asks only for what WebGL2 promises on every device.
#   python3 tools/check_shaders.py        (needs glslangValidator: apt install glslang-tools)
# Exit code 0 when everything passes.
import os, re, subprocess, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, '..')
ES = '#version 300 es\nprecision highp float;\nprecision highp int;'   # WebGlGpu.EsHeader

def verbatim_strings(path, name_pattern):
    """C# verbatim strings  const string <Name> = @"..." ;  as (name, text)."""
    s = open(path, encoding='utf-8').read()
    out = []
    for m in re.finditer(r'const string (' + name_pattern + r')\s*=\s*@"', s):
        i = m.end(); buf = []
        while True:
            j = s.index('"', i)
            if s[j:j + 2] == '""': buf.append(s[i:j] + '"'); i = j + 2; continue
            buf.append(s[i:j]); break
        out.append((m.group(1), ''.join(buf)))
    return out

shaders = []   # (label, stage, source as the page compiles it)
for name, text in verbatim_strings(os.path.join(ROOT, 'src/TarazedCad.UI/Viewport/ViewportRenderer.cs'), r'\w+(?:Vs|Fs)'):
    assert text.startswith('#version 330 core'), name
    shaders.append(('viewport ' + name, 'vert' if name.endswith('Vs') else 'frag', ES + text[len('#version 330 core'):]))
for name, text in verbatim_strings(os.path.join(ROOT, 'src/TarazedCad.UI/Host/GlPainter.cs'), r'VertexSource|FragmentSource'):
    shaders.append(('painter ' + name, 'vert' if name.startswith('Vertex') else 'frag', ES + text))
if len(shaders) < 10: sys.exit('too few shaders found (%d): the sources have moved' % len(shaders))

# Legal in ES 3.00, refused or miscompiled by some phone compilers (the browser first rewrites a shader for the
# device's own compiler, and it is the rewritten text that some compilers then refuse: arrays handled as a whole
# are what it rewrites most).
TYPE = r'(?:float|int|uint|bool|[iub]?vec[234]|mat[234](?:x[234])?)'
RISKY = [
    (TYPE + r'\s*\[\s*\w*\s*\]\s*\(', 'an array constructor: set the entries one by one'),
    (TYPE + r'\s+\w+\s*\[\s*\w*\s*\]\s*=', 'an array given its value where it is declared: declare it, then set the entries one by one'),
    (TYPE + r'\s*\[\s*\w*\s*\]\s+\w+\s*\(', 'a function that returns an array: return the entries some other way'),
    (r'\(\s*(?:[^()]*,\s*)?(?:in\s+|out\s+|inout\s+)?' + TYPE + r'\s+\w+\s*\[\s*\w*\s*\]\s*[,)]', 'an array as a function parameter: pass the entries, or use a global'),
    (r'\bstruct\b', 'a struct: the browser rewrites its constructors for some devices; keep to plain variables'),
    (r'\bswitch\s*\(', 'a switch: some phone compilers get it wrong; use if / else if'),
]
# Sampler kinds with no default precision in a fragment shader (sampler2D and samplerCube have one): each needs a
# "precision ... <kind>;" line of its own.
NEEDS_PRECISION = r'\b((?:[iu]?sampler(?:3D|2DArray|CubeArray)|[iu]sampler(?:2D|Cube)|sampler2DShadow|sampler2DArrayShadow|samplerCubeShadow))\b'

def pow_bases(body):
    """The first argument of each pow( ... ) call, with where it is."""
    for m in re.finditer(r'\bpow\s*\(', body):
        depth, i = 1, m.end()
        while i < len(body) and depth > 0:
            c = body[i]
            if c == '(': depth += 1
            elif c == ')': depth -= 1
            elif c == ',' and depth == 1: break
            i += 1
        yield m.start(), body[m.end():i].strip()

def top_level_minus(expr):
    depth = 0
    for i, c in enumerate(expr):
        if c == '(': depth += 1
        elif c == ')': depth -= 1
        elif c == '-' and depth == 0 and i > 0: return True
    return False

bad = 0
for label, stage, src in shaders:
    body = re.sub(r'//[^\n]*', '', src)
    line_of = lambda at: body.count('\n', 0, at) + 1
    for rx, why in RISKY:
        for m in re.finditer(rx, body):
            print('%s: line %d: %s' % (label, line_of(m.start()), why)); bad += 1
    # pow(x, y) is undefined for x < 0, and a difference such as 1.0 - dot(a, b) can come out a hair below 0:
    # desktop drivers answer near 0, some phones with no number at all (black or white specks).
    for at, base in pow_bases(body):
        if top_level_minus(base):
            print('%s: line %d: pow of "%s", which can go below 0: wrap it in max(..., 0.0)' % (label, line_of(at), base)); bad += 1
    for m in re.finditer(NEEDS_PRECISION, body):
        if not re.search(r'\bprecision\s+(?:lowp|mediump|highp)\s+' + m.group(1) + r'\s*;', body):
            print('%s: line %d: %s has no default precision: add "precision highp %s;"' % (label, line_of(m.start()), m.group(1), m.group(1))); bad += 1
    with tempfile.NamedTemporaryFile('w', suffix='.' + stage, delete=False) as f:
        f.write(src); path = f.name
    r = subprocess.run(['glslangValidator', '-S', stage, path], capture_output=True, text=True)
    os.unlink(path)
    if r.returncode != 0:
        bad += 1
        print('%s (%s): refused\n%s' % (label, stage, (r.stdout + r.stderr).replace(path, '').strip()))

# The page's GL module (web/TarazedCad.Web/gpu.js) must ask only for what WebGL2 itself promises: a phone may lack
# any extension. Anything outside the lists below is either an extension or something phones differ in.
gpu = re.sub(r'//[^\n]*', '', open(os.path.join(ROOT, 'web/TarazedCad.Web/gpu.js'), encoding='utf-8').read())
gline = lambda at: gpu.count('\n', 0, at) + 1
def gfault(at, why):
    global bad
    print('gpu.js: line %d: %s' % (gline(at), why)); bad += 1
for m in re.finditer(r"getExtension\(\s*'([^']+)'", gpu):
    if m.group(1) not in ('WEBGL_debug_renderer_info', 'WEBGL_lose_context'):
        gfault(m.start(), "asks for the extension %s: a phone may not have it; the page must work without" % m.group(1))
for m in re.finditer(r'\bgl\.(RGBA16F|RGBA32F|RGB16F|RGB32F|RG16F|RG32F|R16F|R32F|R11F_G11F_B10F|HALF_FLOAT|DEPTH_COMPONENT32F|DEPTH32F_STENCIL8)\b', gpu):
    gfault(m.start(), 'a float format (%s): drawing into one, and smoothing some, needs an extension phones may lack' % m.group(1))
for m in re.finditer(r'\bgl\.lineWidth\s*\(', gpu): gfault(m.start(), 'gl.lineWidth: devices draw lines one pixel wide whatever is asked; wide lines are drawn by the pen passes')
for m in re.finditer(r'\bgl\.drawBuffers\s*\(', gpu): gfault(m.start(), 'several colour targets at once: keep to one')
for m in re.finditer(r'\bgl\.POINTS\b', gpu): gfault(m.start(), 'points: their size must then be written in every vertex shader (gl_PointSize), and devices cap it differently')
ALLOWED_STORE = {'RGBA8', 'SRGB8_ALPHA8', 'R8', 'DEPTH24_STENCIL8'}
for m in re.finditer(r'\bgl\.(?:texImage2D|texStorage2D|renderbufferStorage(?:Multisample)?)\s*\(([^;]*);', gpu):
    kinds = set(re.findall(r'gl\.([A-Z][A-Z0-9_]*[0-9][A-Z0-9_]*)', m.group(1))) - {'TEXTURE_2D'}
    for k in sorted(kinds - ALLOWED_STORE):
        gfault(m.start(), 'a texture or renderbuffer of kind %s: only %s are known good everywhere here' % (k, ', '.join(sorted(ALLOWED_STORE))))
for m in re.finditer(r'\bgl\.readPixels\s*\(([^;]*);', gpu):
    if 'gl.RGBA' not in m.group(1) or 'gl.UNSIGNED_BYTE' not in m.group(1): gfault(m.start(), 'readPixels in a form other than RGBA bytes: only that one is promised')
if not re.search(r"getContext\('webgl2'", open(os.path.join(ROOT, 'web/TarazedCad.Web/worker.js'), encoding='utf-8').read()): sys.exit('worker.js no longer asks for a webgl2 context where expected')

print('%d shaders and gpu.js checked, %d faults' % (len(shaders), bad))
sys.exit(1 if bad else 0)
