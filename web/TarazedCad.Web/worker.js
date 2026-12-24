// The worker: everything of TarazedCad that is .NET runs here, off the page's thread, so the page stays
// responsive while the kernel works: the core, the Tarazed kernel, and the desktop's own Workbench drawn with
// WebGL2. The page sends the canvas (an OffscreenCanvas), its size, and every input event; this sends back what
// to show while loading, the cursor and the title the interface asks for, and when the first frame is drawn.
//
// Messages from the page:  {type:'start', canvas, width, height, ratio, sample, test}     (device pixels; ratio = device pixels in a CSS pixel)
//                          {type:'resize', width, height, ratio}
//                          {type:'pointer', kind, x, y, dx, dy, button, mods}   kind 0 down, 1 move, 2 up; CSS pixels from the canvas's top left
//                          {type:'touch', kind, id, x, y}                       a finger: kind 0 down, 1 moved, 2 lifted, 3 taken away
//                          {type:'wheel', x, y, dx, dy, mods}                   notches; dy > 0 is away from the user
//                          {type:'key', down, code, mods, repeat}               code as KeyboardEvent.code
//                          {type:'char', codePoint, mods}                       text typed
//                          {type:'focus', on}
//                          {type:'stop'}                             stop after a fault the page saw
//                          {type:'picked', id, name, token, data}    the picker's answer (name '' = given up; data: a file to open)
//                          {type:'confirmed', id, yes}               the answer to a question
//                          {type:'drop', files:[{name, data}]}       files dropped on the page
//                          {type:'launch', name, token, data}        a file the installed app was started with (or handed while running)
//                          {type:'installable', state}               0 not offered, 1 can be installed now, 2 installed
//                          {type:'installed', accepted}              the visitor's answer to the browser's install question
//                          {type:'readback', name}                   (tests: what the canvas shows, after the next frame)
//                          {type:'ask', id, what}                    (tests: 'cost' or 'state')
// Messages to the page:    {type:'pick', id, save, title, name, types}  show the picker ("Label|.ext,.ext" a line)
//                          {type:'confirm', id, message}             ask yes or no
//                          {type:'deliver', token, name, data}       a saved file: write it through the handle, or download it
//                          {type:'dirty', dirty}                     whether there is unsaved work
//                          {type:'link', url}                        open this web address
//                          {type:'install'}                          show the browser's "install as an app?" question
//                          {type:'status', text}
//                          {type:'ready', timings:{runtime, build, firstFrame}, gl, built}
//                          {type:'cursor', css}   {type:'title', text}
//                          {type:'keyboard', on}                     a text field took or lost the keyboard
//                          {type:'pixels', name, width, height, data}  (RGBA, rows bottom-up)
//                          {type:'answer', id, text}
//                          {type:'error', text}
//                          {type:'progress', loaded, total, saying}  bytes of the program fetched so far, of how many; saying: from where
//                          {type:'lost', saved}                      the browser took the GL context away; saved: the design was written for recovery
//                          (an 'error' after the first frame also carries saved)
//
// The runtime and the GL module are fetched under this build's name (the "?v=<build>" this file was itself asked
// for with: see index.html), so they are always the ones that belong to this file.
const stamp = self.location.search;

let host = null, gl = null, canvas = null, runtime = null;
let stopped = false;                                 // the program has stopped (a fault, the graphics lost): no more frames
const heavy = { frames: 0, ms: 0, calls: 0 };        // tests: the frames that redrew the 3D view since last asked
let wideLines = () => 0;                             // tests: how many extra line passes since last asked
let shownYet = false;                                // the interface is up: input is no longer queued
let frameAsked = false, firstFrame = null, readbacks = [];
const queued = [];                                   // input that arrived before the runtime was up

// One frame at the browser's next opportunity, however often it is asked for before then. The interface says
// what comes after it: nothing until something happens, another frame at once (input settling, an animation),
// or another one shortly (a caret to blink, a tooltip to show).
let softTimer = 0;
// A render is worked in slices (WebHost.Slice): one slice, then back to the browser so that input and frames get
// their turn, then the next. A timer and not the frame clock drives it, so that it also goes on while the tab is
// hidden (a browser stops a hidden page's frames; a long render should not stop with them). While the render waits
// for an answer the slices are asked for less often.
let slicing = false;
function startSlices() {
    if (slicing) return;
    slicing = true;
    const one = () => {
        if (stopped) { slicing = false; return; }
        let next;
        try { next = host.Slice(); }
        catch (err) { slicing = false; halt('error', err); return; }
        if (next === 2) requestFrame();
        if (next === 0) slicing = false;
        else setTimeout(one, next === 1 && host.RenderWaits() ? 200 : 0);
    };
    setTimeout(one, 0);
}
let calls = 0, frameCalls = 0, frames = 0;          // crossings from .NET into the GL module: now, in the last frame; frames drawn
function requestFrame() {
    if (frameAsked) return;
    frameAsked = true;
    requestAnimationFrame(() => {
        frameAsked = false;
        if (stopped) return;
        calls = 0;
        const began = performance.now();
        let next;
        try { next = host.Frame(); }
        catch (err) { halt('error', err); return; }
        frameCalls = calls; frames++;
        // (For the tests: frames that redraw the 3D view are the ones with many crossings; their time is added up.)
        if (calls > 100) { heavy.frames++; heavy.ms += performance.now() - began; heavy.calls += calls; }
        // (The page is told the program is ready once the model is in the picture: the third frame, see WebHost.Frame.)
        if (firstFrame && frames >= 3) { const done = firstFrame; firstFrame = null; done(); }
        // A test asked what the canvas shows: read it now, while this frame is still the drawing buffer.
        for (const name of readbacks.splice(0)) {
            const data = new Uint8Array(canvas.width * canvas.height * 4);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.readPixels(0, 0, canvas.width, canvas.height, gl.RGBA, gl.UNSIGNED_BYTE, data);
            postMessage({ type: 'pixels', name, width: canvas.width, height: canvas.height, data: data.buffer }, [data.buffer]);
        }
        if (next === 1) requestFrame();
        else if (next === 2 && !softTimer) softTimer = setTimeout(() => { softTimer = 0; requestFrame(); }, 50);
    });
}

// The program cannot go on (a fault in a frame, or the browser took the graphics away): nothing more is drawn, the
// design is written for recovery if the runtime still answers, and the page is told, to tell the visitor.
function halt(type, err) {
    if (stopped) return;
    stopped = true;
    let wrote = false;
    try { wrote = !!host.AutosaveNow(); } catch { }
    const text = err ? String(err && err.stack || err) : '';
    // (Told once the autosave has reached the browser's storage, or at once if there was nothing to write.)
    (wrote ? kept.chain : Promise.resolve()).then(() => postMessage({ type, text, saved: wrote }));
}

function handle(m) {
    if (stopped) return;
    switch (m.type) {
        case 'resize': canvas.width = m.width; canvas.height = m.height; host.Resize(m.width, m.height, m.ratio); break;
        case 'pointer': host.Pointer(m.kind, m.x, m.y, m.dx, m.dy, m.button, m.mods); break;
        case 'touch': { const held = host.Touch(m.kind, m.id, m.x, m.y); if (held) setTimeout(() => { host.TouchHeld(held); }, 500); break; }
        case 'wheel': host.Wheel(m.x, m.y, m.dx, m.dy, m.mods); break;
        case 'key': host.Key(m.down, m.code, m.mods, m.repeat); break;
        case 'char': host.Char(m.codePoint, m.mods); break;
        case 'focus': host.Focus(m.on); break;
        case 'paste': host.Paste(m.text); break;
        case 'storage': host.Storage(m.state, m.usage || 0, m.quota || 0); break;
        case 'readback': readbacks.push(m.name); requestFrame(); break;
        case 'picked': if (m.data) incoming(m.name, m.data); host.Picked(m.id, m.name || '', m.token || 0); break;
        case 'drop': host.Dropped(m.files.map(f => incoming(f.name, f.data)).join('\n')); break;
        case 'launch': host.Launched(incoming(m.name, m.data), m.token || 0); break;
        case 'installable': host.Installable(m.state); break;
        case 'installed': host.InstallAnswered(!!m.accepted); break;
        case 'ask': ask(m).then(text => postMessage({ type: 'answer', id: m.id, text })); break;
    }
}

// What the tests ask: a frame's cost, what the interface says of itself, the design's bodies and volume; "kept"
// answers once everything handed to the browser's storage so far is written there.
async function ask(m) {
    switch (m.what) {
        case 'cost': return host.FrameCost() + '|' + frameCalls + '|' + frames + '|' + wideLines();
        case 'heavy': { const said = `${heavy.frames} frames with the 3D view, ${(heavy.ms / Math.max(1, heavy.frames)).toFixed(2)} ms and ${Math.round(heavy.calls / Math.max(1, heavy.frames))} crossings each, ${wideLines()} extra line passes`; heavy.frames = 0; heavy.ms = 0; heavy.calls = 0; return said; }
        case 'totals': return host.Totals();
        case 'loading': return JSON.stringify({ kept: loading.kept, fetched: loading.fetched, saying: loading.saying });
        // (What a failing graphics driver does: the context is taken away. And a fault nothing catches.)
        case 'lose': gl.getExtension('WEBGL_lose_context').loseContext(); return 'lost';
        case 'throw': setTimeout(() => { throw new Error('a fault made for the test'); }); return 'thrown';
        case 'autosave': { const wrote = host.AutosaveNow(); await kept.chain; return String(wrote); }
        case 'kept': await kept.chain; return 'kept';
        default: return m.what.startsWith('sweep ') ? host.Sweep(m.what.slice(6)) : host.State();
    }
}

// ---------------------------------------------------------------- files
// The runtime's memory, to put a file's bytes where .NET can take them: .NET makes room (Room), the bytes are
// copied there, and .NET writes them into its file system (Incoming, Restore) and frees the room.
const heap = () => runtime.localHeapViewU8 ? runtime.localHeapViewU8() : runtime.Module.HEAPU8;
function give(buffer) { const at = host.Room(buffer.byteLength); heap().set(new Uint8Array(buffer), at); return at; }
const incoming = (name, buffer) => host.Incoming(name, give(buffer), buffer.byteLength);

// The program's own folder (preferences, autosaves) outlives the page in the browser's storage for this site: the
// Origin Private File System, a folder "TarazedCad" there. .NET says which file changed (store) or went (unstore);
// the writes are done one after another, behind the frame that asked. Where the browser gives no such storage
// (some private windows), nothing is kept and the program runs as before.
const kept = { dir: null, chain: Promise.resolve() };
async function keptDir() {
    if (kept.dir === null) {
        try { kept.dir = await (await navigator.storage.getDirectory()).getDirectoryHandle('TarazedCad', { create: true }); }
        catch { kept.dir = false; }
    }
    return kept.dir;
}
async function keptPlace(below, create) {
    let dir = await keptDir();
    if (!dir) return null;
    const parts = below.split('/');
    for (const part of parts.slice(0, -1)) dir = await dir.getDirectoryHandle(part, { create });
    return [dir, parts.at(-1)];
}
const later = work => { kept.chain = kept.chain.then(work).catch(e => console.warn('TarazedCad storage: ' + e)); };
function store(below, view) {
    const data = view.slice();                       // copied out of the runtime's memory: the write comes later
    later(async () => {
        const place = await keptPlace(below, true);
        if (!place) return;
        const file = await place[0].getFileHandle(place[1], { create: true });
        // (A second tab of this site keeps its files in the same folder, and only one may have a file open for
        // writing at a time: the other waits a moment and tries again. The file is whole either way: whoever
        // writes last, writes all of it.)
        let access;
        for (let tries = 0; !access; tries++) {
            try { access = await file.createSyncAccessHandle(); }
            catch (e) { if (tries >= 5 || e.name !== 'NoModificationAllowedError') throw e; await new Promise(r => setTimeout(r, 120)); }
        }
        try { access.truncate(0); access.write(data, { at: 0 }); access.flush(); } finally { access.close(); }
        postMessage({ type: 'stored', below });      // the page keeps count of what the storage holds
    });
}
function unstore(below) {
    later(async () => { const place = await keptPlace(below, false); if (place) await place[0].removeEntry(place[1]); });
}
// Before the interface starts: every kept file goes back into the program's folder. Returns how many.
async function restoreKept() {
    const dir = await keptDir();
    if (!dir) return 0;
    const files = [];
    const walk = async (d, prefix) => { for await (const [name, h] of d.entries()) { if (h.kind === 'directory') await walk(h, prefix + name + '/'); else files.push([prefix + name, h]); } };
    await walk(dir, '');
    for (const [below, h] of files) { const buffer = await (await h.getFile()).arrayBuffer(); host.Restore(below, give(buffer), buffer.byteLength); }
    return files.length;
}

// How the runtime's files are fetched on a packed site (web/pack.py; a site as built has no build.json, and the
// runtime fetches everything itself). The site's build.json says: the build's name; which files are kept gzipped
// (every one above a size, so that none is too big for GitHub's upload in a browser: the compiled code is one
// file of 32 MB, 11 MB gzipped); and how many bytes each file is as fetched, which is what the loading bar counts.
//   every file is asked for as <name>?v=<build>, so it belongs to this build whatever a cache holds;
//   a gzipped one is asked for as <name>.gz and unpacked on the way in by the browser's own DecompressionStream,
//   so the runtime is handed the same bytes, as a stream, with the type it expects;
//   the others are fetched with the checksum the runtime's own list gives for them, as the runtime would.
//
// Kept in this browser: every file the runtime is handed is also written to the browser's Cache Storage, in a
// cache named after the build ("tarazed-build-<build>"), so a later visit to the same build downloads none of
// them. The shell has already asked the site which build it holds (build.json, never taken from a cache), so:
//   the same build: every file comes from the copy kept here, and nothing is downloaded;
//   a new build: everything is downloaded once and kept as it arrives; the copies of other builds are thrown
//   away once the new one has started (not before, so a download cut short leaves the old copy in place);
//   a start from the kept copy that fails throws that copy away, so a reload downloads afresh.
// What is kept is the file as the runtime is handed it (the compiled code already unpacked). The scripts the
// runtime imports itself (dotnet*.js, 0.4 MB) are not kept here: the browser's ordinary cache keeps those. A
// browser that gives no Cache Storage (a private window may refuse it) fetches everything as before.
// Once a start has gone through, the names of the files it was handed are written beside them (".started"):
// the next visit starts "from the copy kept" only if every one of those is there.
const KEPT = 'tarazed-build-';
const loading = { kept: 0, fetched: 0, saying: '', names: [] };   // tests: how this start's files arrived
let keptNow = null;                                    // { name, cache, have, older, listed } of this start, or null
// A kept file is filed under its own name (in its build's cache, so the name alone is enough).
const keyOf = name => new URL('kept/' + encodeURIComponent(name), self.location).href;

async function keptCopy(build) {
    if (!build.build || typeof caches === 'undefined') return null;
    try {
        const name = KEPT + build.build, cache = await caches.open(name);
        const have = new Set((await cache.keys()).map(r => r.url));
        const older = (await caches.keys()).filter(n => n.startsWith(KEPT) && n !== name);
        const listed = await cache.match(keyOf('.started')).then(r => r ? r.json() : null).catch(() => null);
        return { name, cache, have, older, listed: Array.isArray(listed) ? listed : null };
    } catch (e) { return null; }
}

async function loaderFor(build) {
    if (!build || !build.sizes) return null;
    const packed = build.packed || [], total = build.total || 0;
    const kept = keptNow = await keptCopy(build);
    const whole = kept && kept.listed && kept.listed.every(n => kept.have.has(keyOf(n)));
    loading.saying = !kept ? 'Loading TarazedCad...'
        : whole ? 'Starting TarazedCad from the copy kept in this browser...'
        : kept.older.length ? 'Downloading the new version of TarazedCad...'
        : kept.have.size ? 'Downloading the rest of TarazedCad...' : 'Downloading TarazedCad...';
    postMessage({ type: 'status', text: loading.saying });
    let loaded = 0, told = 0;
    const count = n => {
        loaded += n;
        const now = performance.now();
        if (now - told > 100 || loaded >= total) { told = now; postMessage({ type: 'progress', loaded: Math.min(loaded, total), total, saying: loading.saying }); }
    };
    // The bytes of a response counted as they arrive.
    const counted = body => body.pipeThrough(new TransformStream({ transform(chunk, c) { count(chunk.byteLength); c.enqueue(chunk); } }));
    // A copy of what the runtime is handed: the body is split in two, one half to the runtime and one written to the
    // cache. A copy that cannot be written (the browser's storage full) is simply not kept.
    const keep = (name, res) => {
        if (!kept) return res;
        const [mine, theirs] = res.body.tee();
        kept.cache.put(keyOf(name), new Response(mine, { headers: { 'Content-Type': res.headers.get('Content-Type') || 'application/octet-stream' } })).catch(() => { });
        return new Response(theirs, { status: 200, headers: res.headers });
    };
    return (type, name, defaultUri, integrity) => {
        const gz = packed.includes(name), url = defaultUri + (gz ? '.gz' : '') + stamp;
        if (type === 'dotnetjs') { count(build.sizes[name] || 0); return url; }    // a script: the runtime imports it itself
        loading.names.push(name);
        if (kept && kept.have.has(keyOf(name)))
            return kept.cache.match(keyOf(name)).then(r => {
                if (!r) return download(name, gz, url, integrity);
                loading.kept++; count(build.sizes[name] || 0);
                return r;
            });
        return download(name, gz, url, integrity);
    };
    function download(name, gz, url, integrity) {
        loading.fetched++;
        return fetch(url, gz || !integrity ? {} : { integrity }).then(async r => {
            if (!r.ok) throw new Error(`${name}: the site answered ${r.status}`);
            if (!gz) return keep(name, new Response(counted(r.body), { status: r.status, headers: r.headers }));
            // A server may already have unpacked it on the way (Content-Encoding: gzip). Look at the first two
            // bytes: 1f 8b is gzip still to unpack, anything else is the file itself.
            const reader = counted(r.body).getReader();
            const first = await reader.read();
            const rest = new ReadableStream({
                start(c) { if (!first.done) c.enqueue(first.value); },
                async pull(c) { const next = await reader.read(); if (next.done) c.close(); else c.enqueue(next.value); },
                cancel(why) { return reader.cancel(why); }
            });
            const zipped = !first.done && first.value.length >= 2 && first.value[0] === 0x1f && first.value[1] === 0x8b;
            const body = zipped ? rest.pipeThrough(new DecompressionStream('gzip')) : rest;
            return keep(name, new Response(body, { headers: { 'Content-Type': name.endsWith('.wasm') ? 'application/wasm' : 'application/octet-stream' } }));
        });
    }
}

// (The runtime's builder takes a loader or nothing at all: handing it "none" breaks its own loading.)
function withLoader(builder, loader) { return loader ? builder.withResourceLoader(loader) : builder; }

async function start(m) {
    const t0 = performance.now(), seconds = () => (performance.now() - t0) / 1000;
    canvas = m.canvas; canvas.width = m.width; canvas.height = m.height;
    gl = canvas.getContext('webgl2', { antialias: false, alpha: false, depth: false, stencil: false });
    if (!gl) throw new Error('This browser gives no WebGL2 context to a worker (3D graphics may be turned off in its settings, or the graphics driver refused).');
    // The browser may take the context away at any time (its graphics process restarts, memory runs short). What
    // the program keeps there (the fonts' glyphs, every mesh, the shaders, the 3D picture) would all have to be
    // made again; it is not: the design is saved for recovery and the page asks for a reload.
    canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); if (host && shownYet) halt('lost'); else { stopped = true; postMessage({ type: 'error', text: 'The browser took the 3D graphics away while TarazedCad was starting.' }); } });
    // The runtime's folder: "_framework" as built; a packed site names its own in build.json (web/pack.py calls it
    // "framework", because GitHub Pages leaves out every folder whose name begins with an underscore unless a file
    // named .nojekyll is there, and that file is easily lost on the way up). The runtime finds its other files beside
    // dotnet.js, wherever that is.
    const framework = (m.build && m.build.framework) || '_framework';
    const [{ dotnet }, { makeGpu }] = await Promise.all([import('./' + framework + '/dotnet.js' + stamp), import('./gpu.js' + stamp)]);
    const loader = await loaderFor(m.build);
    // (A site as built, with no list of sizes: the runtime says how many of its files have arrived.)
    const config = loader ? {} : { onDownloadResourceProgress: (done, of) => postMessage({ type: 'status', text: `Loading TarazedCad... ${done} of ${of} files` }) };
    try {
        runtime = await withLoader(dotnet.withDiagnosticTracing(false).withModuleConfig(config), loader).create();
    } catch (e) {
        // Started from a kept copy and failed: that copy goes, so that a reload downloads the build afresh.
        if (keptNow && loading.kept > 0) await caches.delete(keptNow.name).catch(() => { });
        throw e;
    }
    // Started: the list of what it was handed is written beside the files, and the copies kept of other builds are
    // no longer wanted.
    if (keptNow) {
        keptNow.cache.put(keyOf('.started'), new Response(JSON.stringify(loading.names), { headers: { 'Content-Type': 'application/json' } })).catch(() => { });
        for (const old of keptNow.older) caches.delete(old).catch(() => { });
    }
    const { setModuleImports, getAssemblyExports, getConfig } = runtime;
    // Every call .NET makes into the GL module is counted, so that a frame's cost in crossings is known.
    const gpu = makeGpu(gl, canvas, !!m.thinLines), counted = {};
    wideLines = () => gpu.widePasses();
    for (const [name, f] of Object.entries(gpu)) counted[name] = (...args) => { calls++; return f.apply(gpu, args); };
    setModuleImports('tarazed-gpu', counted);
    setModuleImports('tarazed-host', {
        requestFrame,
        showCursor: css => postMessage({ type: 'cursor', css }),
        showTitle: text => postMessage({ type: 'title', text }),
        writeClipboard: text => postMessage({ type: 'clipboard', text }),
        pickFile: (id, save, title, name, types) => postMessage({ type: 'pick', id, save, title, name, types }),
        beat: done => postMessage({ type: 'opening', on: !done }),
        deliver: (token, name, view) => { const data = view.slice().buffer; postMessage({ type: 'deliver', token, name, data }, [data]); },
        store, unstore,
        showDirty: dirty => postMessage({ type: 'dirty', dirty }),
        showKeyboard: on => postMessage({ type: 'keyboard', on }),
        openLink: url => postMessage({ type: 'link', url }),
        askInstall: () => postMessage({ type: 'install' }),
        startSlices,
    });
    host = (await getAssemblyExports(getConfig().mainAssemblyName)).TarazedCad.Web.WebHost;
    const timings = { runtime: seconds() };
    postMessage({ type: 'status', text: 'Building the sample design...' });
    await new Promise(r => setTimeout(r));          // let that message out before the kernel takes the thread
    const restored = await restoreKept();              // the preferences and any autosave, before anything reads them
    const built = host.Build(m.sample);
    timings.build = seconds() - timings.runtime;
    // The design worked on last (WebLast.cs), worked out while the loading card is still up: when it comes out well it
    // is what is shown first. Each step tells the page the worker still answers; the page's own watch looks at that.
    if (m.patience !== undefined) host.OpeningPatience(m.patience);
    const last = host.OpeningBegin();
    if (last && last[0] !== '?') {
        await kept.chain;                              // the note that it is being tried is in the browser's storage first
        postMessage({ type: 'status', text: `Opening "${last}", your last design...` });
        for (let step = 1; step === 1;) { postMessage({ type: 'opening', on: true, name: last }); await new Promise(r => setTimeout(r)); step = host.OpeningStep(); }
        postMessage({ type: 'opening', on: false });
    }
    postMessage({ type: 'status', text: 'Setting up the interface...' });
    const shown = new Promise(r => firstFrame = r);
    host.Coarse(!!m.coarse);
    host.Source(m.source || '');
    const version = host.Show(canvas.width, canvas.height, m.ratio);
    await shown;
    timings.firstFrame = seconds() - timings.runtime - timings.build;
    const recovered = host.OpeningEnd();               // what became of the last design; asks, in the window, if it must
    // The Welcome dialog, over the start-up design (not when a test is driving, and not when the installed app was
    // started with a file: that file is waiting in the queue and is opened next, and the visitor came for it).
    if (m.welcome && !recovered && !queued.some(q => q.type === 'launch')) host.Welcome();
    postMessage({ type: 'ready', timings, gl: version, built, restored, recovered });
    shownYet = true;
    for (const q of queued.splice(0)) handle(q);
    // Once a second a frame is drawn whatever happens, as the desktop does (what the interface shows of time passing).
    setInterval(requestFrame, 1000);
}

onmessage = e => {
    const m = e.data;
    if (m.type === 'start') start(m).catch(err => { stopped = true; postMessage({ type: 'error', text: String(err && err.stack || err) }); });
    // The page saw a fault of this worker that nothing here caught, and has told the visitor the program stopped:
    // so it stops, with the design written for recovery if that still works.
    else if (m.type === 'stop') { if (!stopped) { stopped = true; try { host.AutosaveNow(); } catch { } } }
    else if (host && shownYet) { try { handle(m); } catch (err) { halt('error', err); } }
    else queued.push(m);
};
