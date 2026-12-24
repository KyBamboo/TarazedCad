// The page: it owns the canvas element and the input, and nothing else. The canvas's drawing is handed to the
// worker (transferControlToOffscreen); every pointer, finger, wheel, key and size change is sent on to it; the
// cursor and the title are set as the worker asks. The card in the middle (index.html's shell) says what is
// happening until the first frame is drawn, and what went wrong if the program stops. With ?sample=fillets
// another sample is built; with ?test=1 the page reports to the server it came from (see the end of this file).
const params = new URLSearchParams(location.search);
const canvas = document.getElementById('view');
// The shell of index.html (or, under a page that has none, its bare bones: a line of text).
const shell = window.tarazedShell || {
    say: text => { const s = document.getElementById('status'); if (s) s.textContent = text; }, progress() { }, done() { const s = document.getElementById('status'); if (s) s.hidden = true; },
    fail(what, detail) { const s = document.getElementById('status'); if (s) { s.hidden = false; s.textContent = what + (detail ? '\n' + detail : ''); } },
};
// Every file of this build is asked for under the build's own name (?v=<build>), as this file was: see index.html.
const build = shell.build || null, version = new URL(import.meta.url).search;
const worker = new Worker('./worker.js' + version, { type: 'module' });
const ratio = () => window.devicePixelRatio || 1;
// The canvas is drawn in device pixels; places go to the worker in CSS pixels from the canvas's top left.
const size = () => ({ width: Math.max(1, Math.round(canvas.clientWidth * ratio())), height: Math.max(1, Math.round(canvas.clientHeight * ratio())), ratio: ratio() });
const place = e => { const r = canvas.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
// The modifier keys: 1 Shift, 2 Control, 4 Alt, 8 Meta. On Apple's machines Command does what Control does
// elsewhere (Cmd+S saves, Cmd+Z undoes), so it is sent as Control.
const apple = /Mac|iPhone|iPad/.test(navigator.platform || '');
const mods = e => (e.shiftKey ? 1 : 0) | (e.ctrlKey || (apple && e.metaKey) ? 2 : 0) | (e.altKey ? 4 : 0) | (e.metaKey && !apple ? 8 : 0);

// A screen too small to show the whole Workbench (it is laid out for 1000 points across; below 480 across or 320
// down it is also drawn smaller, see WebHost.Scale): said once, plainly, and the visitor can carry on.
function smallScreen() {
    const note = document.getElementById('small');
    if (!note) return;
    let seen = false;
    try { seen = sessionStorage.getItem('tarazedcad.small') === '1'; } catch { }
    if (seen || (canvas.clientWidth >= 700 && canvas.clientHeight >= 420)) return;
    note.hidden = false;
    note.querySelector('button').onclick = () => { note.hidden = true; try { sessionStorage.setItem('tarazedcad.small', '1'); } catch { } };
}

let ready = null;                                    // what the worker said when the first frame was drawn
// The page's own thread is never held up by the kernel: a timer every 50 ms keeps the longest wait between two
// of its ticks, which a test reports (it stays near 50 ms while the worker builds the design).
let lastTick = performance.now(), longestGap = 0;
setInterval(() => { const now = performance.now(); longestGap = Math.max(longestGap, now - lastTick); lastTick = now; }, 50);
const waiting = new Map();                           // readbacks and questions asked of the worker, by name
let asked = 0;
// The program stopping is said on the page, with the error's own words, not only in the browser's console.
//   before the first frame: it could not start (a file did not arrive, the browser ran out of memory, a fault);
//   after it: it stopped while running; the worker has by then saved the design for recovery if it could.
function failed(text, saved) {
    const memory = /out of memory|memory access out of bounds|Aborted\(OOM\)|allocation failed|RangeError/i.test(text);
    const what = !ready ? 'TarazedCad could not start' + (memory ? ': the browser did not give it enough memory. Closing other tabs may help.' : '.')
        : 'TarazedCad has stopped' + (memory ? ': the browser ran out of memory for it.' : ' because of a fault.') + recoveryLine(saved);
    if (ready && !stopped) worker.postMessage({ type: 'stop' });
    stopped = true;
    shell.fail(what, text);
    report({ error: text });
}
const recoveryLine = saved => saved === true ? '\nYour design was saved for recovery just now: reload the page and it opens again.'
    : unsaved ? '\nThe last autosave of your design (made every two minutes) opens again when the page is reloaded.' : '';
// The watch over opening the last design. The worker says so before every step of it; one step is one feature, and a
// feature that never ends leaves the worker answering nothing, not even its own question of whether to go on. So the
// page looks: no word for this long while a design is being opened, and the card says so and offers to stop. Stopping
// starts the page afresh; the note the worker left in the browser's storage has it ask before trying that design again.
const SILENCE = params.has('silence') ? +params.get('silence') * 1000 : 25000;
let watch = 0, openingName = '';
function opening(m) {
    clearTimeout(watch); watch = 0;
    if (m.name) openingName = m.name;
    shell.asking(null);
    if (m.on) watch = setTimeout(() => shell.asking(`${openingName ? `"${openingName}"` : 'Your last design'} is taking very long to open. You can go on waiting, or start without it (the design is kept).`,
        () => { stopped = true; unsaved = false; worker.terminate(); location.reload(); }), SILENCE);
}
let stopped = false;                                 // the program is not running any more: leaving the page needs no question
// The reload button must not be stopped by the "unsaved work" question: what could be saved has been.
shell.beforeReload = () => { if (stopped) unsaved = false; };
worker.onerror = e => { failed(String(e.message || 'The worker could not be loaded (a file did not arrive).')); e.preventDefault(); };
worker.onmessage = e => {
    const m = e.data;
    if (m.type === 'status') shell.say(m.text);
    else if (m.type === 'progress') { shell.progress(m.loaded, m.total); if (m.total) shell.say(`${m.saying || 'Loading TarazedCad...'} ${(m.loaded / 1e6).toFixed(1)} of ${(m.total / 1e6).toFixed(1)} MB`); }
    else if (m.type === 'error') failed(m.text, m.saved);
    // The browser took the 3D graphics away (its graphics process restarted, or memory ran short). The pictures,
    // fonts and meshes the program had there are gone with them; it does not rebuild them: it saves the design
    // for recovery and asks for a reload.
    else if (m.type === 'lost') { stopped = true; shell.fail('The browser took the graphics away from this page (it does that when its graphics restart or memory runs short), and TarazedCad cannot go on drawing.' + recoveryLine(m.saved), '', true); report({ lost: true, saved: m.saved }); }
    else if (m.type === 'ready') { ready = m; shell.done(); smallScreen(); storageSaid(); if (params.has('test')) test(); }
    else if (m.type === 'cursor') canvas.style.cursor = m.css;
    else if (m.type === 'title') document.title = m.text;
    else if (m.type === 'keyboard') { typing = m.on; typeHere(typing); }
    else if (m.type === 'clipboard') copied(m.text);
    else if (m.type === 'stored') storageSaid();     // something was written: the figures in Help > About follow
    else if (m.type === 'pick') pick(m);
    else if (m.type === 'opening') opening(m);
    else if (m.type === 'deliver') deliver(m);
    else if (m.type === 'link') openLink(m.url);
    else if (m.type === 'install') install();
    else if (m.type === 'dirty') unsaved = m.dirty;
    else if (m.type === 'pixels') { const done = waiting.get(m.name); waiting.delete(m.name); if (done) done(m); }
    else if (m.type === 'answer') { const done = waiting.get(m.id); waiting.delete(m.id); if (done) done(m.text); }
};

const offscreen = canvas.transferControlToOffscreen();
worker.postMessage({ type: 'start', canvas: offscreen, ...size(), build, source: shell.source || '', sample: params.get('sample') || 'rocket', welcome: !params.has('test') || params.has('welcome'), coarse: matchMedia('(pointer: coarse)').matches, thinLines: params.get('lines') === 'thin', patience: params.has('patience') ? +params.get('patience') : undefined }, [offscreen]);
new ResizeObserver(() => worker.postMessage({ type: 'resize', ...size() })).observe(canvas);

// The mouse. Every move is sent (the interface lights up what the pointer is over), with how far it moved.
let last = null;
const pointer = (kind, e) => {
    const p = place(e), d = last ? { dx: p.x - last.x, dy: p.y - last.y } : { dx: 0, dy: 0 };
    last = p;
    worker.postMessage({ type: 'pointer', kind, ...p, ...d, button: e.button, mods: mods(e) });
};
// Fingers go to the worker one by one, each under the browser's number for it; what they mean together (a tap, a
// hold, a drag, two fingers sliding and zooming the view) is worked out there, where it is known what is under
// them (WebTouch.cs). A pen is a mouse.
const finger = (kind, e) => worker.postMessage({ type: 'touch', kind, id: e.pointerId, ...place(e) });
const isFinger = e => e.pointerType === 'touch';
canvas.addEventListener('pointerdown', e => {
    canvas.setPointerCapture(e.pointerId);
    if (isFinger(e)) { fingers = true; finger(0, e); } else { fingers = false; typeHere(false); canvas.focus(); pointer(0, e); }
    e.preventDefault();
});
canvas.addEventListener('pointermove', e => { if (isFinger(e)) finger(1, e); else pointer(1, e); });
// (A finger lifting is the one moment a browser lets a page take the keyboard for a field with no keys under it:
// see "the keyboard on the screen" below.)
canvas.addEventListener('pointerup', e => { if (isFinger(e)) { finger(2, e); typeHere(typing); } else pointer(2, e); });
canvas.addEventListener('pointercancel', e => { if (isFinger(e)) finger(3, e); else pointer(2, e); });
// Nothing of the browser's own answers a finger on the page: no zooming of the page with two fingers or a double
// tap, no pull to reload, no menu or magnifier at a long press. (The canvas has touch-action: none; Safari also
// wants its own gesture events refused.)
for (const kind of ['gesturestart', 'gesturechange', 'gestureend']) document.addEventListener(kind, e => e.preventDefault());
document.addEventListener('touchmove', e => { if (e.target === canvas) e.preventDefault(); }, { passive: false });
document.addEventListener('selectstart', e => { if (e.target !== keys) e.preventDefault(); });
// The wheel in notches: a browser counts pixels (about 100 a notch) or lines (3 a notch), downwards positive.
canvas.addEventListener('wheel', e => {
    const per = e.deltaMode === 1 ? 3 : e.deltaMode === 2 ? 1 : 100;
    worker.postMessage({ type: 'wheel', ...place(e), dx: -e.deltaX / per, dy: -e.deltaY / per, mods: mods(e) });
    e.preventDefault();
}, { passive: false });
// The browser's own menu never shows over the program (a right click and the menu key are the program's).
document.addEventListener('contextmenu', e => { if (!e.target.closest || !e.target.closest('#shell')) e.preventDefault(); });

// The keyboard. Keys go by their place on the keyboard (code); what they type goes separately, a character at a
// time. Who gets a key, the program or the browser, is one or the other, never both:
//   the program's: everything the browser will give up, with the browser's own answer refused (preventDefault):
//     Ctrl+S, Ctrl+O, Ctrl+Z, Ctrl+Y, Ctrl+A, Ctrl+P, Ctrl+F, F1..F4, F6..F10, Backspace, Tab, Escape, Delete, the
//     arrows, the menu key, and the rest;
//   the browser's, left alone here: F5 and Ctrl+R (reload: the page asks first if there is unsaved work), F11
//     (full screen), F12 and Ctrl+Shift+I/J, Cmd+Alt+I/J (its developer tools);
//   the browser's, because it never hands them to a page at all: Ctrl+N, Ctrl+T, Ctrl+W and their Shift forms,
//     Ctrl+Tab, Alt+F4, Cmd+Q. New Design is therefore in the File menu only; Ctrl+N opens a browser window.
const browsers = e => e.code === 'F5' || e.code === 'F11' || e.code === 'F12' || ((e.ctrlKey || e.metaKey) && (e.code === 'KeyR' || ((e.shiftKey || e.altKey) && (e.code === 'KeyI' || e.code === 'KeyJ'))));
// The system's clipboard. The interface lives in the worker, which cannot reach it; the page can, on the user's
// own action:
//   Paste: Ctrl+V (Cmd+V) is left to the browser, whose paste event carries the clipboard's text with no
//          question asked. The text goes to the worker, which keeps it and then gives the interface the Ctrl+V.
//   Copy, cut: the key goes to the worker as any other; what the interface copies comes back in a 'clipboard'
//          message and is written to the system's clipboard. A browser lets a page write only close to a key or
//          a click. Where it can be done, the write is started in the key's own turn with the text promised
//          (Safari wants it so); otherwise it is written when the text arrives, a moment later, which Chrome,
//          Edge and Firefox accept. A copy from a menu (by mouse) is written the second way.
const clipKey = e => (e.ctrlKey || e.metaKey) && !e.altKey ? ({ KeyC: 'copy', KeyX: 'copy', KeyV: 'paste' })[e.code] : undefined;
let promised = null;                                 // a write begun at Ctrl+C/X, waiting for the worker's text
function promise() {
    if (!navigator.clipboard || !window.ClipboardItem || !navigator.clipboard.write) return;
    if (params.get('clip') === 'late') return;       // tests: take the second way, as a browser with no promised text does
    const mine = {};
    const text = new Promise((keep, drop) => { mine.keep = keep; mine.drop = drop; });
    // Nothing was selected, so nothing comes: the write is given up and the clipboard stays as it was.
    mine.timer = setTimeout(() => { if (promised === mine) promised = null; mine.drop(new DOMException('nothing was copied', 'AbortError')); }, 1500);
    try {
        navigator.clipboard.write([new ClipboardItem({ 'text/plain': text.then(t => new Blob([t], { type: 'text/plain' })) })])
            .then(() => { clipboardSaid = 'written with the key'; }, err => { if (mine.text !== undefined) later(mine.text, err); });
        promised = mine;
    } catch { clearTimeout(mine.timer); mine.drop(); text.catch(() => { }); }   // this browser takes no promised text
}
let clipboardSaid = '';                              // for the tests: how the last copy reached the clipboard
function later(text, why) {
    if (!navigator.clipboard || !navigator.clipboard.writeText) { console.warn('TarazedCad: this browser gives a page no way to write the clipboard; the copy stays inside TarazedCad.'); return; }
    navigator.clipboard.writeText(text).then(() => { clipboardSaid = 'written on arrival'; },
        err => console.warn('TarazedCad: the browser did not let the page write the clipboard (' + (err && err.message || why && why.message || err) + '); the copy stays inside TarazedCad.'));
}
function copied(text) {
    if (promised) { const mine = promised; promised = null; clearTimeout(mine.timer); mine.text = text; mine.keep(text); }
    else later(text);
}
window.addEventListener('paste', e => {
    const text = e.clipboardData ? e.clipboardData.getData('text/plain') : '';
    worker.postMessage({ type: 'paste', text });
    e.preventDefault();
});
// (Cmd on a Mac stands for Ctrl in these three, so the interface's text fields see the Ctrl+C/X they know.)
const clipMods = e => (mods(e) | 2) & ~8;

// ---------------------------------------------------------------- the keyboard on the screen
// A phone or a tablet shows its keyboard only for a real text field of the page that has the focus, and the
// interface's text fields are drawn on the canvas. So the page has one real field, out of sight (#keys). The
// worker says when a text field of the interface takes the keyboard ('keyboard' message); if the visitor is
// using fingers, the hidden field is given the focus and told to ask for a keyboard (inputmode "text"), and what
// is typed into it goes to the interface as text, Backspace and Enter as keys. When the interface's field loses
// the keyboard, the hidden field asks for none (inputmode "none") and the keyboard goes away.
//   The focus is taken as a finger lifts, because some browsers (Safari) bring the keyboard up only for a focus
//   taken in the visitor's own touch; the worker's word comes a moment after it. Where that is still not enough,
//   the small keyboard button that shows while a field is being typed in does it: a tap on it is a touch of the
//   page itself.
const keys = document.getElementById('keys'), keysButton = document.getElementById('keys-button');
const KEEP = ' ';                                    // the hidden field is never empty, so Backspace always has something to delete
let fingers = matchMedia('(pointer: coarse)').matches;   // the visitor is using fingers (no mouse seen since)
let typing = false;                                  // a text field of the interface has the keyboard
function typeHere(on) {
    if (!keys) return;
    keys.inputMode = on ? 'text' : 'none';
    if (keysButton) keysButton.hidden = !(on && fingers);
    if (!fingers) return;
    keys.value = KEEP;
    if (document.activeElement !== keys) keys.focus({ preventScroll: true });
}
if (keys) {
    // What the keyboard on the screen types arrives as the field's new contents (its keys have no codes).
    const typed = () => {
        const now = keys.value;
        if (now.length < KEEP.length) press('Backspace');
        else for (const c of (now.startsWith(KEEP) ? now.slice(KEEP.length) : now)) {
            if (c === '\n') press('Enter'); else worker.postMessage({ type: 'char', codePoint: c.codePointAt(0), mods: 0 });
        }
        keys.value = KEEP;
    };
    keys.addEventListener('input', e => { if (!e.isComposing) typed(); });
    keys.addEventListener('compositionend', typed);
    keysButton?.addEventListener('click', () => { keys.blur(); keys.inputMode = 'text'; keys.value = KEEP; keys.focus({ preventScroll: true }); });
}
const press = code => { for (const down of [true, false]) worker.postMessage({ type: 'key', down, code, mods: 0, repeat: false }); };
// With the keyboard up, the page is as tall as what is left above it, so the field being typed in (the Console's
// line is at the very bottom) is not under the keyboard.
if (window.visualViewport) visualViewport.addEventListener('resize', () => {
    const covered = window.innerHeight - visualViewport.height > 120;
    canvas.style.height = covered ? visualViewport.height + 'px' : '';
    if (covered) window.scrollTo(0, 0);
});

// A key of the keyboard on the screen has no place on a keyboard (no code): the few that matter are known by name.
const named = { Backspace: 'Backspace', Enter: 'Enter', Tab: 'Tab', Escape: 'Escape', Delete: 'Delete', ArrowLeft: 'ArrowLeft', ArrowRight: 'ArrowRight', ArrowUp: 'ArrowUp', ArrowDown: 'ArrowDown', ' ': 'Space' };
const codeOf = e => e.code || named[e.key] || '';
// (Keys the keyboard on the screen sends without saying which: the hidden field's contents tell, above.)
const unsaid = e => e.target === keys && (e.isComposing || e.keyCode === 229 || e.key === 'Unidentified');

// Redo is Ctrl+Y in the program. An Apple keyboard's redo is Cmd+Shift+Z, and many programs elsewhere take
// Ctrl+Shift+Z too: either is passed on as Ctrl+Y.
const redo = e => (e.ctrlKey || e.metaKey) && e.shiftKey && !e.altKey && e.code === 'KeyZ';

window.addEventListener('keydown', e => {
    if (browsers(e) || unsaid(e)) return;
    if (redo(e)) { worker.postMessage({ type: 'key', down: true, code: 'KeyY', mods: 2, repeat: e.repeat }); e.preventDefault(); return; }
    const clip = clipKey(e);
    if (clip === 'paste') return;                    // the browser's paste event does it (above)
    if (clip === 'copy' && !e.repeat) promise();
    worker.postMessage({ type: 'key', down: true, code: codeOf(e), mods: clip ? clipMods(e) : mods(e), repeat: e.repeat });
    if (e.key.length === 1 || (e.key.length === 2 && e.key.codePointAt(0) > 0xffff)) {
        if (!e.ctrlKey && !e.metaKey) worker.postMessage({ type: 'char', codePoint: e.key.codePointAt(0), mods: mods(e) });
    }
    e.preventDefault();
});
window.addEventListener('keyup', e => {
    if (browsers(e) || unsaid(e) || clipKey(e) === 'paste') return;
    if (redo(e)) { worker.postMessage({ type: 'key', down: false, code: 'KeyY', mods: 2, repeat: false }); return; }
    worker.postMessage({ type: 'key', down: false, code: codeOf(e), mods: clipKey(e) ? clipMods(e) : mods(e), repeat: false });
});
window.addEventListener('blur', () => worker.postMessage({ type: 'focus', on: false }));
window.addEventListener('focus', () => worker.postMessage({ type: 'focus', on: true }));

// ---------------------------------------------------------------- files
// The program in the worker works on its own in-memory folders; the user's files come and go through here.
//   to open: the browser's picker, and the chosen file's bytes go to the worker. Chrome and Edge have a picker
//            that also leaves a handle to the file, through which a later Save writes straight back to it; the
//            others have the plain file input, and what is saved is downloaded.
//   to save: Chrome and Edge ask where (and Save afterwards goes to the same place without asking); the others
//            are not asked anything, and the file arrives as a download under the design's name.
// ?picker=0 uses the plain routes everywhere (the tests do: a headless browser shows no native "save as").
// (?picker=opfs, for the tests only: a "save as" picker that answers by itself with a file in the browser's own
// storage for this site, whose handle is written through exactly as a picked file's is.
// Both test pickers also keep what they were asked (window.tarazedPickers), and the "open" one then gives up as a
// person pressing Cancel does.)
// They also put each question to the browser's REAL picker first and keep its verdict: a real picker checks what
// it is asked before it shows anything, and answers TypeError when it will not take the options at all (as Chrome
// does for a file ending with "_" in it), SecurityError when the options are fine and only the visitor's click is
// missing, which is what a test gets. `refused` is the TypeError's text, or '' when the options were taken.
if (params.get('picker') === 'opfs') {
    const asked = window.tarazedPickers = [];
    const realSave = window.showSaveFilePicker && window.showSaveFilePicker.bind(window), realOpen = window.showOpenFilePicker && window.showOpenFilePicker.bind(window);
    const verdict = async (real, o) => { if (!real) return ''; try { await real(o); return ''; } catch (e) { return e.name === 'TypeError' ? String(e.message) : ''; } };
    window.showSaveFilePicker = async o => { asked.push({ save: true, options: o, refused: await verdict(realSave, o) }); return (await navigator.storage.getDirectory()).getFileHandle('picked-' + (o.suggestedName || 'file'), { create: true }); };
    window.showOpenFilePicker = async o => { asked.push({ save: false, options: o, refused: await verdict(realOpen, o) }); throw new DOMException('cancelled by the test', 'AbortError'); };
}
const handles = new Map();                           // the files the browser has given a handle to, by token
let tokens = 0, unsaved = false;
const delivered = [];                                // what was saved, for the tests: {name, bytes, how}
const handlePickers = params.get('picker') !== '0' && 'showOpenFilePicker' in window && 'showSaveFilePicker' in window;
// The kind of a file by its ending, for the browser's own "open" and "save as". Never "application/octet-stream":
// for that kind Chrome adds the endings it knows itself (.com, .exe, .bin) to every entry of the list, and the
// list read "STEP (*.step;*.com;*.exe;*.bin)". Each ending has its own kind here (a registered one where there is
// one that brings no other endings with it, a private "application/x-..." otherwise), so a list entry shows its
// own endings and nothing else.
const KINDS = {
    step: 'model/step', stp: 'model/step', stl: 'model/stl', obj: 'model/obj', '3mf': 'model/3mf', dxf: 'image/vnd.dxf',
    gltf: 'model/gltf+json', glb: 'model/gltf-binary', pdf: 'application/pdf', png: 'image/png', svg: 'image/svg+xml',
    apx: 'application/x-tarazedcad', apxs: 'application/x-tarazedcad-script', kicad_pcb: 'application/x-kicad-pcb'
};
const kindOf = name => { const e = (/\.([^.]+)$/.exec(name) || [, ''])[1].toLowerCase(); return KINDS[e] || 'application/x-' + (e.replace(/[^a-z0-9]+/g, '-') || 'file'); };
// A picker takes a file ending only if it is a dot followed by letters, digits, "+" or "." (at most 16 characters):
// asked for ".kicad_pcb" (the "_"), Chrome refuses the WHOLE question with a TypeError and no picker opens at all,
// which made Open, Insert File and Insert KiCad Board do nothing. Such an ending is left out of the list (a kind
// left with no ending goes too); the picker's own "All files" entry, which is always there, still shows those
// files. `pickerOptions` leaves `types` out altogether when nothing is left to list.
const pickable = ending => /^\.[A-Za-z0-9+.]{1,15}$/.test(ending);
const types = lines => lines.split('\n').map(l => l.split('|')).filter(t => t[1]).map(t => {
    const accept = {};
    for (const ending of t[1].split(',').map(x => x.trim()).filter(pickable)) (accept[kindOf(ending)] ||= []).push(ending);
    return { description: t[0], accept };
}).filter(t => Object.keys(t.accept).length > 0);
const pickerOptions = (lines, more) => { const list = types(lines); return list.length ? { ...more, types: list } : { ...more }; };
// The plain file input, for the browsers without a picker and for when the picker itself fails.
function pickWithInput(m) {
    const input = document.createElement('input');
    input.type = 'file'; input.hidden = true;
    input.accept = m.types.split('\n').map(l => l.split('|')[1] || '').filter(x => x).join(',');
    input.addEventListener('change', async () => { const file = input.files[0]; input.remove(); if (file) picked(m.id, file.name, 0, await file.arrayBuffer()); else picked(m.id, '', 0); });
    input.addEventListener('cancel', () => { input.remove(); picked(m.id, '', 0); });
    document.body.appendChild(input);
    input.click();
}
const keep = handle => { handles.set(++tokens, handle); return tokens; };
const picked = (id, name, token, data) => worker.postMessage({ type: 'picked', id, name, token, data }, data ? [data] : []);

// Which kind of file, asked on a card of the page's own with a button for each kind. Answers with the name under
// that kind's extension, or '' if the visitor gives up (Cancel, or Escape).
// A web address the program wants opened (the Welcome dialog's "Buy me a coffee"). The click that asked for it was
// forwarded to the worker and has come back, so the browser may no longer count this as the visitor's own doing and
// refuse the new tab; then the address is shown as a link for the visitor to press. Only http(s) addresses.
function openLink(url) {
    if (!/^https?:\/\//i.test(url)) return;
    let tab = null;
    try { tab = window.open(url, '_blank'); } catch { }
    if (tab) { try { tab.opener = null; } catch { } return; }
    const card = document.createElement('div'), a = document.createElement('a'), no = document.createElement('button');
    const gone = () => { window.removeEventListener('keydown', escape, true); card.remove(); canvas.focus(); };
    const escape = e => { if (e.key === 'Escape') { e.stopPropagation(); e.preventDefault(); gone(); } };
    card.id = 'format'; card.setAttribute('role', 'dialog');
    a.href = url; a.target = '_blank'; a.rel = 'noopener'; a.textContent = url; a.onclick = () => setTimeout(gone, 0);
    no.type = 'button'; no.className = 'quiet'; no.textContent = 'Close'; no.onclick = gone;
    card.append('Open this page: ', a, ' ', no);
    window.addEventListener('keydown', escape, true);
    document.body.appendChild(card);
    a.focus();
}

function withFormat(name, title, lines) {
    const kinds = lines.split('\n').map(l => l.split('|')).filter(t => t[1]).map(t => ({ label: t[0], ext: t[1].split(',')[0] }));
    if (kinds.length < 2) return Promise.resolve(name);
    return new Promise(done => {
        const card = document.createElement('div'), base = name.replace(/\.[^.]*$/, '');
        card.id = 'format'; card.setAttribute('role', 'dialog');
        card.append((title || 'Save') + ': which kind of file?', document.createElement('br'));
        const answer = said => { window.removeEventListener('keydown', escape, true); card.remove(); canvas.focus(); done(said); };
        const escape = e => { if (e.key === 'Escape') { e.stopPropagation(); e.preventDefault(); answer(''); } };
        for (const k of kinds) {
            const b = document.createElement('button');
            b.type = 'button'; b.textContent = k.label + ' (' + k.ext + ')'; b.onclick = () => answer(base + k.ext);
            card.append(b, ' ');
        }
        const no = document.createElement('button');
        no.type = 'button'; no.className = 'quiet'; no.textContent = 'Cancel'; no.onclick = () => answer('');
        card.append(no);
        window.addEventListener('keydown', escape, true);
        document.body.appendChild(card);
        card.querySelector('button').focus();
    });
}

async function pick(m) {
    try {
        if (m.save) {
            // No "save as" in this browser: the file will be a download under the design's name. Only the kind
            // of file is asked, where there is a choice (Export: STEP, STL, OBJ, 3MF, DXF).
            if (!handlePickers) return picked(m.id, await withFormat(m.name || 'design.apx', m.title, m.types), 0);
            const handle = await window.showSaveFilePicker(pickerOptions(m.types, { suggestedName: m.name || undefined }));
            return picked(m.id, handle.name, keep(handle));
        }
        if (handlePickers) {
            const [handle] = await window.showOpenFilePicker(pickerOptions(m.types));
            const file = await handle.getFile();
            return picked(m.id, file.name, keep(handle), await file.arrayBuffer());
        }
        pickWithInput(m);
    } catch (e) {
        // Given up (AbortError): nothing was picked. The picker would not take the question at all (TypeError: it
        // should not happen now that the endings are checked, but a browser may have rules of its own): the plain
        // file input still opens a file, so the command does not just do nothing. Anything else (the browser wants
        // a click or key just before): nothing was picked, and the console says why.
        if (e.name === 'TypeError' && !m.save) { console.warn('TarazedCad: the file picker refused the question (' + e.message + '); using the plain one'); try { return pickWithInput(m); } catch { } }
        else if (e.name !== 'AbortError') console.warn('TarazedCad: no file picker: ' + e);
        picked(m.id, '', 0);
    }
}

// A file the program has written: through its handle back to where it was picked, or as a download.
async function deliver(m) {
    const handle = handles.get(m.token);
    let how = 'download';
    if (handle) {
        try {
            const out = await handle.createWritable();
            await out.write(m.data);
            await out.close();
            how = 'handle';
        } catch (e) { console.warn('TarazedCad: could not write ' + m.name + ' in place (' + e + '): downloading it instead.'); }
    }
    if (how === 'download') {
        const link = document.createElement('a');
        link.href = URL.createObjectURL(new Blob([m.data], { type: kindOf(m.name) }));
        link.download = m.name;
        document.body.appendChild(link); link.click(); link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 60000);
    }
    delivered.push({ name: m.name, bytes: m.data.byteLength, how });
    keepStorage();                                   // a design was saved: the moment to ask the browser to keep the storage
    if (params.has('test')) await fetch('/save/out-' + encodeURIComponent(m.name), { method: 'POST', body: m.data });
}

// The storage that outlives the page (the program's folder: preferences, autosaves; kept by the worker in the
// site's private file system). A browser may clear a site's storage when the computer runs short of room unless
// it has agreed to keep it. It is asked once, by the page (a worker may not ask), and not at load: at the first
// design saved, which is when the user has shown that the work matters and, for browsers that put the question
// to the user, a moment when it makes sense. (Not at a changed preference: the panels' layout is a preference,
// so that would be the first click on a tab.)
// If the answer is no it is not asked again for a month. What the browser said, and how much is stored, goes to
// the worker, which shows it in Help > About and says it once in the status line.
let touched = false, keepAsked = false, keepState = null;
for (const kind of ['pointerdown', 'keydown']) window.addEventListener(kind, () => { touched = true; }, { capture: true, passive: true });
const MONTH = 30 * 24 * 3600 * 1000;
const refusedAt = () => { try { return Number(localStorage.getItem('tarazedcad.storage.refused') || 0); } catch { return 0; } };
async function storageSaid(state) {
    if (!navigator.storage || !navigator.storage.estimate) { worker.postMessage({ type: 'storage', state: 'none' }); return; }
    try {
        if (state) keepState = state;
        else if (await navigator.storage.persisted()) keepState = 'kept';
        else if (!keepState || keepState === 'kept') keepState = Date.now() - refusedAt() < MONTH ? 'refused-before' : 'not-asked';
        const { usage, quota } = await navigator.storage.estimate();
        worker.postMessage({ type: 'storage', state: keepState, usage, quota });
    } catch { worker.postMessage({ type: 'storage', state: 'none' }); }
}
async function keepStorage() {
    if (keepAsked || !touched || !navigator.storage || !navigator.storage.persist) { storageSaid(); return; }
    keepAsked = true;
    try {
        if (await navigator.storage.persisted()) { storageSaid('kept'); return; }
        if (Date.now() - refusedAt() < MONTH) { storageSaid('refused-before'); return; }
        const agreed = await navigator.storage.persist();
        try { if (agreed) localStorage.removeItem('tarazedcad.storage.refused'); else localStorage.setItem('tarazedcad.storage.refused', String(Date.now())); } catch { }
        await new Promise(done => setTimeout(done, 4000));      // after the line that says the design was saved
        storageSaid(agreed ? 'kept-now' : 'refused');
    } catch { storageSaid(); }
}

// Files dropped on the page: a design is opened, anything else is inserted, as on the desktop.
window.addEventListener('dragover', e => e.preventDefault());
window.addEventListener('drop', async e => {
    e.preventDefault();
    const files = [];
    for (const file of e.dataTransfer?.files ?? []) files.push({ name: file.name, data: await file.arrayBuffer() });
    if (files.length) worker.postMessage({ type: 'drop', files }, files.map(f => f.data));
});
// Leaving the page with unsaved work: the browser asks first, in its own words.
window.addEventListener('beforeunload', e => { if (unsaved) { e.preventDefault(); e.returnValue = ''; } });

// ---------------------------------------------------------------- installed as an app
// Chrome and Edge can install the page as an app of its own (its own window, an icon among the system's apps): the
// manifest is all they need. When they are ready to, they say so with a 'beforeinstallprompt' event, whose prompt()
// shows the browser's own "Install app?" question. The page keeps that event and tells the program, which then shows
// "Install TarazedCad..." in its Help menu and "Install as an app" in the Welcome dialog; asked from there, the
// question is shown and the answer goes back. Browsers that never say so (Firefox, Safari) show nothing of this.
//   state: 0 not offered, 1 can be installed now, 2 installed (this window is the app, or it has just been installed)
let installOffer = null, installState = -1;
const standalone = () => navigator.standalone === true || ['standalone', 'window-controls-overlay', 'minimal-ui'].some(d => matchMedia('(display-mode: ' + d + ')').matches);
function sayInstall(state) { if (state !== installState) { installState = state; worker.postMessage({ type: 'installable', state }); } }
window.addEventListener('beforeinstallprompt', e => { e.preventDefault(); installOffer = e; sayInstall(standalone() ? 2 : 1); });
window.addEventListener('appinstalled', () => { installOffer = null; sayInstall(2); });
sayInstall(standalone() ? 2 : 0);
// The program asks for the browser's question. The browser shows it only as the visitor's own doing; the click that
// asked went to the worker and came back, which most of the time still counts. Where it does not, a small card with
// a real button is shown, and that button's click asks again.
async function install() {
    const offer = installOffer;
    if (!offer) { sayInstall(standalone() ? 2 : 0); return; }
    const answered = async () => {
        // (An offer can be used once. After a "no" the browser makes a new one at the next visit, not before.)
        installOffer = null;
        let accepted = false;
        try { accepted = (await offer.userChoice).outcome === 'accepted'; } catch { }
        sayInstall(accepted ? 2 : 0);
        worker.postMessage({ type: 'installed', accepted });
    };
    try { await offer.prompt(); await answered(); return; }
    catch (e) { if (e && e.name !== 'NotAllowedError') { console.warn('TarazedCad: the browser did not show its install question: ' + e); installOffer = null; sayInstall(0); return; } }
    const card = document.createElement('div'), yes = document.createElement('button'), no = document.createElement('button');
    const gone = () => { window.removeEventListener('keydown', escape, true); card.remove(); canvas.focus(); };
    const escape = e => { if (e.key === 'Escape') { e.stopPropagation(); e.preventDefault(); gone(); } };
    card.id = 'format'; card.setAttribute('role', 'dialog');
    yes.type = 'button'; yes.textContent = 'Install TarazedCad';
    yes.onclick = async () => { gone(); try { await offer.prompt(); await answered(); } catch (e) { console.warn('TarazedCad: the browser did not show its install question: ' + e); installOffer = null; sayInstall(0); } };
    no.type = 'button'; no.className = 'quiet'; no.textContent = 'Not now'; no.onclick = gone;
    card.append('Install TarazedCad as an app of its own? ', yes, ' ', no);
    window.addEventListener('keydown', escape, true);
    document.body.appendChild(card);
    yes.focus();
}

// The installed app started with a file: a double click on a design (.apx) in the system's file manager (the
// manifest's file_handlers), or a design handed to the app while it runs. The browser gives a handle to each file;
// it goes the way of a file opened through the picker: its bytes to the worker, the handle kept here, so that a
// later Save writes back to the same file where the browser allows. If the program is still loading, the worker
// keeps the file until it is up, opens it then, and shows no Welcome dialog over it.
async function launched(launch) {
    for (const handle of (launch && launch.files) || []) {
        try {
            if (handle.kind && handle.kind !== 'file') continue;
            const file = await handle.getFile(), data = await file.arrayBuffer();
            worker.postMessage({ type: 'launch', name: file.name, token: keep(handle), data }, [data]);
        } catch (e) { console.warn('TarazedCad: could not read the file the app was started with: ' + e); }
    }
}
if ('launchQueue' in window) window.launchQueue.setConsumer(launched);

// ---------------------------------------------------------------- tests (?test=1)
// The page tells the server what happened (POST /report) and can hand over what the canvas shows (POST
// /save/<name>.rgba?w=&h=, raw RGBA with the rows bottom-up). window.tarazedTest lets a test driver ask the
// worker what a frame costs and what the interface says of itself.
function report(o) { if (params.has('test')) return fetch('/report', { method: 'POST', body: JSON.stringify(o) }); }
function readback(name) {
    return new Promise(done => { waiting.set(name, done); worker.postMessage({ type: 'readback', name }); })
        .then(m => fetch(`/save/${name}.rgba?w=${m.width}&h=${m.height}`, { method: 'POST', body: m.data }).then(() => ({ name, width: m.width, height: m.height })));
}
function ask(what) { return new Promise(done => { const id = 'q' + (++asked); waiting.set(id, done); worker.postMessage({ type: 'ask', id, what }); }); }
async function test() {
    const gapWhileBuilding = Math.round(longestGap);
    await new Promise(r => setTimeout(r, 400));          // the frames after the first settle
    await report({ ...ready, cost: await ask('cost'), state: await ask('state'), ratio: ratio(), longestPageGapMs: gapWhileBuilding });
}
// drop(name, base64) stands in for a file dropped on the page (a test driver cannot drag one in from outside).
function drop(name, base64) {
    const data = Uint8Array.from(atob(base64), c => c.charCodeAt(0)).buffer;
    worker.postMessage({ type: 'drop', files: [{ name, data }] }, [data]);
}
// stored(name) posts a file of the site's own storage to the server (out-<name>) and answers with its size.
async function stored(name) {
    const file = await (await (await navigator.storage.getDirectory()).getFileHandle(name)).getFile();
    await fetch('/save/out-' + encodeURIComponent(name), { method: 'POST', body: await file.arrayBuffer() });
    return file.size;
}
// launch(name) stands in for the system starting the app with a file: the file is one in the site's own storage
// (written there by a test's "save as", ?picker=opfs), and its real handle goes to the page's launch consumer, as a
// browser's would. launchNext(name) does the same at the very start of the next load of this page, while the
// program is still loading. installing() is the state last told to the program.
async function launch(name) {
    const handle = await (await navigator.storage.getDirectory()).getFileHandle(name);
    await launched({ files: [handle] });
    return handle.name;
}
function launchNext(name) { sessionStorage.setItem('tarazedcad.test.launch', name); }
if (params.has('test')) {
    let early = null;
    try { early = sessionStorage.getItem('tarazedcad.test.launch'); sessionStorage.removeItem('tarazedcad.test.launch'); } catch { }
    if (early) launch(early).then(() => { window.tarazedLaunchedWhile = ready ? 'running' : 'loading'; });
}
window.tarazedTest = { readback, ask, state: () => ready, delivered: () => delivered, unsaved: () => unsaved, drop, stored, clipboard: () => clipboardSaid, storage: () => keepState, launch, launchNext, installing: () => installState };
