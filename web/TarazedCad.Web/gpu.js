// The browser's side of the viewport's drawing: the operations of the desktop's IGpu interface
// (src/TarazedCad.UI/Viewport/Gpu.cs), done with WebGL2 on the worker's OffscreenCanvas. WebGlGpu.cs calls
// these through [JSImport]; one call here is one call of the interface, so a frame is a few hundred calls
// across, not tens of thousands of raw GL calls.
//
// GL objects cannot cross to .NET, so each kind is kept in a table and .NET holds its number (0 is "none").
// Vertex and index data arrive as views straight into the runtime's memory (no copy on the way; GL copies
// them into its own buffers during the call).

export function makeGpu(gl, canvas, thinLines = false) {
    const programs = [null], meshes = [null], textures = [null], targets = [null];
    const uniforms = new Map();                         // program number -> (name -> location)
    let bound = 0;                                      // the target BindTarget bound (0 = the canvas)

    // Wide lines. WebGL draws every line one pixel wide, whatever width is asked for, and the desktop's viewport
    // asks for 3 pixels for a picked or pointed-at edge and 5 to 6 where edges are drawn to be picked (so an edge
    // can be clicked without hitting it to the pixel). The width is made up here without touching the shaders:
    // the same lines are drawn again and again, each time with the whole picture moved by a pixel or two, at
    // every place of a round pen as wide as the line should be. A line one pixel wide drawn at each of those
    // places comes out that wide whichever way it runs. pen(width) gives the places as x, y pairs in pixels (none
    // for a line of one pixel); an even width has no middle pixel, so its pen sits half a pixel off centre.
    let lineWidth = 1, widePasses = 0;
    const pens = new Map();
    function pen(width) {
        const n = Math.min(Math.max(1, Math.round(width)), 16);
        if (n < 2 || thinLines) return null;           // (thinLines: tests compare the cost with lines left one pixel wide)
        let places = pens.get(n);
        if (!places) {
            places = [];
            const low = -Math.floor((n - 1) / 2), high = Math.ceil((n - 1) / 2), middle = (low + high) / 2, reach = (n - 1) / 2 + 0.25;
            for (let y = low; y <= high; y++)
                for (let x = low; x <= high; x++)
                    if ((x - middle) * (x - middle) + (y - middle) * (y - middle) <= reach * reach) places.push(x, y);
            pens.set(n, places);
        }
        return places;
    }
    let paint = null;                                   // the 2D painter's program and buffers (paintInit)
    const crossings = { draws: 0 };                     // painter batches drawn, for the page's own count
    const add = (table, o) => { table.push(o); return table.length - 1; };
    const bytes = view => view._unsafe_create_view();   // a Uint8Array over the runtime's memory, good for this call
    const loc = (p, name) => {
        let m = uniforms.get(p); if (!m) uniforms.set(p, m = new Map());
        let l = m.get(name);
        if (l === undefined) m.set(name, l = gl.getUniformLocation(programs[p], name));   // null where the name is unknown or unused
        return l;
    };
    const drawFramebuffer = t => t ? (t.msaaFbo || t.fbo) : null;

    // What the page needs of the graphics is all in WebGL2 itself (no extension): textures RGBA8, SRGB8_ALPHA8 and
    // R8 with mipmaps, a colour texture with a DEPTH24_STENCIL8 renderbuffer to draw into, multisampled renderbuffers
    // of the same two kinds (up to MAX_SAMPLES, at least 4; left out if the device will not complete them), blits
    // between them, readPixels as RGBA bytes, 32-bit indices, vertex arrays. No float textures or targets, no wide
    // lines of GL's own, no points. tools/check_shaders.py checks that this stays so. What does differ between
    // devices is how large a texture may be, and how strict the shader compiler is: both are said plainly here when
    // they stop the program, with the device's name, so that a report says which device it was.
    const device = () => {
        try { const e = gl.getExtension('WEBGL_debug_renderer_info'); return String((e && gl.getParameter(e.UNMASKED_RENDERER_WEBGL)) || gl.getParameter(gl.RENDERER)); }
        catch { return 'unknown'; }
    };
    const maxSize = () => Math.min(gl.getParameter(gl.MAX_TEXTURE_SIZE), gl.getParameter(gl.MAX_RENDERBUFFER_SIZE));

    return {
        version: () => gl.getParameter(gl.VERSION) + ' | ' + gl.getParameter(gl.SHADING_LANGUAGE_VERSION),
        // The largest texture and target, in pixels a side (WebGL2 promises 2048; nearly every device gives 4096 or more).
        maxSize,

        createProgram(vertexSource, fragmentSource, name) {
            const compile = (type, src) => {
                const sh = gl.createShader(type);
                gl.shaderSource(sh, src); gl.compileShader(sh);
                if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS))
                    throw new Error(`This device's graphics refused one of TarazedCad's drawing programs, so it cannot draw here. Please report the lines below.\n`
                        + `Device: ${device()}\nShader '${name}' (${type === gl.VERTEX_SHADER ? 'vertex' : 'fragment'}) failed to compile:\n${gl.getShaderInfoLog(sh)}`);
                return sh;
            };
            const vs = compile(gl.VERTEX_SHADER, vertexSource), fs = compile(gl.FRAGMENT_SHADER, fragmentSource);
            const p = gl.createProgram();
            gl.attachShader(p, vs); gl.attachShader(p, fs); gl.linkProgram(p);
            if (!gl.getProgramParameter(p, gl.LINK_STATUS))
                throw new Error(`This device's graphics refused one of TarazedCad's drawing programs, so it cannot draw here. Please report the lines below.\n`
                    + `Device: ${device()}\nShader program '${name}' failed to link:\n${gl.getProgramInfoLog(p)}`);
            gl.deleteShader(vs); gl.deleteShader(fs);
            return add(programs, p);
        },
        useProgram: p => gl.useProgram(programs[p]),
        setMat4(p, name, sixteenFloats) { const l = loc(p, name); if (l) gl.uniformMatrix4fv(l, false, new Float32Array(sixteenFloats.slice().buffer)); },
        setVec3(p, name, x, y, z) { const l = loc(p, name); if (l) gl.uniform3f(l, x, y, z); },
        setVec4(p, name, x, y, z, w) { const l = loc(p, name); if (l) gl.uniform4f(l, x, y, z, w); },
        setFloat(p, name, v) { const l = loc(p, name); if (l) gl.uniform1f(l, v); },
        setInt(p, name, v) { const l = loc(p, name); if (l) gl.uniform1i(l, v); },

        // Interleaved floats; attribute i (shader location i) is sizes[i] floats. The vertex array object keeps
        // the layout and the index buffer, so a draw binds it and nothing else.
        createMesh(vertices, sizes, indices, dynamic) {
            const m = { vao: gl.createVertexArray(), vbo: gl.createBuffer(), ebo: gl.createBuffer() };
            const usage = dynamic ? gl.DYNAMIC_DRAW : gl.STATIC_DRAW;
            gl.bindVertexArray(m.vao);
            gl.bindBuffer(gl.ARRAY_BUFFER, m.vbo); gl.bufferData(gl.ARRAY_BUFFER, bytes(vertices), usage);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, m.ebo); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, bytes(indices), usage);
            const stride = sizes.reduce((a, b) => a + b, 0) * 4;
            let offset = 0;
            sizes.forEach((size, i) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, size, gl.FLOAT, false, stride, offset * 4); offset += size; });
            gl.bindVertexArray(null);
            return add(meshes, m);
        },
        updateMesh(id, vertices, indices) {
            const m = meshes[id];
            gl.bindVertexArray(m.vao);
            gl.bindBuffer(gl.ARRAY_BUFFER, m.vbo); gl.bufferData(gl.ARRAY_BUFFER, bytes(vertices), gl.DYNAMIC_DRAW);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, m.ebo); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, bytes(indices), gl.DYNAMIC_DRAW);
            gl.bindVertexArray(null);
        },
        updateIndices(id, indices) {
            const m = meshes[id];
            gl.bindVertexArray(m.vao);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, m.ebo); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, bytes(indices), gl.DYNAMIC_DRAW);
            gl.bindVertexArray(null);
        },
        deleteMesh(id) {
            const m = meshes[id]; if (!m) return;
            gl.deleteVertexArray(m.vao); gl.deleteBuffer(m.vbo); gl.deleteBuffer(m.ebo); meshes[id] = null;
        },
        // mode: 4 triangles, 1 lines, 0 points (GL's own numbers). first and count are in indices of 4 bytes.
        draw(mode, id, first, count) {
            const m = meshes[id]; if (!m) return;
            gl.bindVertexArray(m.vao);
            const offsets = mode === 1 ? pen(lineWidth) : null;
            if (!offsets) gl.drawElements(mode, count, gl.UNSIGNED_INT, first * 4);
            else {
                // A wide line (see pen, above the operations). The picture is moved a pixel at a time by moving the
                // viewport, and the lines drawn at each place. So that a line drawn with see-through colour does
                // not get darker where its own copies overlap, the stencil lets each pixel be drawn once per
                // call: this call's number is written where it draws and refused where it is found. (The
                // viewport's targets have a stencil; the canvas itself has none and is drawn without the guard.)
                const t = targets[bound], w = t ? t.width : canvas.width, h = t ? t.height : canvas.height;
                if (t) {
                    t.pen = (t.pen | 0) + 1;
                    if (t.pen > 255) { gl.clearStencil(0); gl.clear(gl.STENCIL_BUFFER_BIT); t.pen = 1; }
                    gl.enable(gl.STENCIL_TEST); gl.stencilMask(0xff);
                    gl.stencilFunc(gl.NOTEQUAL, t.pen, 0xff); gl.stencilOp(gl.KEEP, gl.KEEP, gl.REPLACE);
                }
                for (let i = 0; i < offsets.length; i += 2) {
                    gl.viewport(offsets[i], offsets[i + 1], w, h);
                    gl.drawElements(mode, count, gl.UNSIGNED_INT, first * 4);
                }
                gl.viewport(0, 0, w, h);
                if (t) gl.disable(gl.STENCIL_TEST);
                widePasses += offsets.length / 2;
            }
            gl.bindVertexArray(null);
        },
        // WebGL draws every line one pixel wide; draw (above) makes up the width asked for here.
        setLineWidth(width) { lineWidth = width; },
        widePasses() { const n = widePasses; widePasses = 0; return n; },

        // RGBA8 with mipmaps; sRGB textures are made linear by the GPU when sampled.
        createTexture(rgba, width, height, srgb, repeatU, repeatV) {
            const t = gl.createTexture();
            gl.activeTexture(gl.TEXTURE0 + 7);          // a scratch unit, so the material units keep their bindings
            gl.bindTexture(gl.TEXTURE_2D, t);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
            gl.texImage2D(gl.TEXTURE_2D, 0, srgb ? gl.SRGB8_ALPHA8 : gl.RGBA8, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, bytes(rgba));
            gl.generateMipmap(gl.TEXTURE_2D);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, repeatU ? gl.REPEAT : gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, repeatV ? gl.REPEAT : gl.CLAMP_TO_EDGE);
            gl.bindTexture(gl.TEXTURE_2D, null);
            gl.activeTexture(gl.TEXTURE0);
            return add(textures, t);
        },
        deleteTexture(id) { if (textures[id]) { gl.deleteTexture(textures[id]); textures[id] = null; } },
        bindTexture(unit, id) { gl.activeTexture(gl.TEXTURE0 + unit); gl.bindTexture(gl.TEXTURE_2D, textures[id]); gl.activeTexture(gl.TEXTURE0); },

        // A colour texture with a depth buffer to draw into, and a multisampled twin where it can be had
        // (drawing goes to the twin; resolve averages its samples into the texture).
        createTarget(width, height, samples) {
            // (Larger than the device can make: said in plain words, not left to fail as "incomplete".)
            if (width > maxSize() || height > maxSize())
                throw new Error(`The 3D view is ${width} x ${height} pixels, and this device's graphics can draw at most ${maxSize()} a side (${device()}). A smaller window, or the page zoomed out, brings it within reach.`);
            const t = { width, height, samples: 0, fbo: gl.createFramebuffer(), tex: gl.createTexture(), depth: gl.createRenderbuffer(), msaaFbo: null };
            gl.bindFramebuffer(gl.FRAMEBUFFER, t.fbo);
            gl.bindTexture(gl.TEXTURE_2D, t.tex);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t.tex, 0);
            gl.bindRenderbuffer(gl.RENDERBUFFER, t.depth);
            gl.renderbufferStorage(gl.RENDERBUFFER, gl.DEPTH24_STENCIL8, width, height);
            gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.DEPTH_STENCIL_ATTACHMENT, gl.RENDERBUFFER, t.depth);
            const st = gl.checkFramebufferStatus(gl.FRAMEBUFFER);
            if (st !== gl.FRAMEBUFFER_COMPLETE) throw new Error(`This device's graphics (${device()}) would not make the picture the 3D view is drawn into (${width} x ${height}, status 0x${st.toString(16)}).`);
            samples = Math.min(samples, gl.getParameter(gl.MAX_SAMPLES));
            if (samples > 1) {
                const m = gl.createFramebuffer(), c = gl.createRenderbuffer(), d = gl.createRenderbuffer();
                gl.bindFramebuffer(gl.FRAMEBUFFER, m);
                gl.bindRenderbuffer(gl.RENDERBUFFER, c);
                gl.renderbufferStorageMultisample(gl.RENDERBUFFER, samples, gl.RGBA8, width, height);
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, c);
                gl.bindRenderbuffer(gl.RENDERBUFFER, d);
                gl.renderbufferStorageMultisample(gl.RENDERBUFFER, samples, gl.DEPTH24_STENCIL8, width, height);
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.DEPTH_STENCIL_ATTACHMENT, gl.RENDERBUFFER, d);
                if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE) { t.msaaFbo = m; t.msaaColor = c; t.msaaDepth = d; t.samples = samples; }
                else { gl.deleteFramebuffer(m); gl.deleteRenderbuffer(c); gl.deleteRenderbuffer(d); }
            }
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.bindTexture(gl.TEXTURE_2D, null);
            t.texId = add(textures, t.tex);             // the UI samples it like any texture
            return add(targets, t);
        },
        targetTexture: id => targets[id].texId,
        targetSamples: id => targets[id].samples,
        deleteTarget(id) {
            const t = targets[id]; if (!t) return;
            gl.deleteFramebuffer(t.fbo); gl.deleteTexture(t.tex); gl.deleteRenderbuffer(t.depth); textures[t.texId] = null;
            if (t.msaaFbo) { gl.deleteFramebuffer(t.msaaFbo); gl.deleteRenderbuffer(t.msaaColor); gl.deleteRenderbuffer(t.msaaDepth); }
            targets[id] = null;
        },
        bindTarget(id) {
            bound = id;
            const t = targets[id];
            gl.bindFramebuffer(gl.FRAMEBUFFER, drawFramebuffer(t));
            if (t) { gl.viewport(0, 0, t.width, t.height); gl.disable(gl.SCISSOR_TEST); }
            else gl.viewport(0, 0, canvas.width, canvas.height);
        },
        resolve(id) {
            const t = targets[id]; if (!t || !t.msaaFbo) return;
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, t.msaaFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, t.fbo);
            gl.blitFramebuffer(0, 0, t.width, t.height, 0, 0, t.width, t.height, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            gl.bindFramebuffer(gl.FRAMEBUFFER, drawFramebuffer(targets[bound]));
        },
        // Rows bottom-up, as GL has them, written into the runtime's memory.
        readPixels(id, x, y, w, h, into) {
            const data = new Uint8Array(w * h * 4);
            gl.bindFramebuffer(gl.FRAMEBUFFER, targets[id].fbo);
            gl.pixelStorei(gl.PACK_ALIGNMENT, 1);
            gl.readPixels(x, y, w, h, gl.RGBA, gl.UNSIGNED_BYTE, data);
            into.set(data);
        },
        // Not in the desktop's interface: there the 2D painter draws the target's texture into the window. Until
        // the painter is here too, the finished picture is copied to the canvas as it is.
        present(id) {
            const t = targets[id]; if (!t) return;
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, t.fbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            gl.blitFramebuffer(0, 0, t.width, t.height, 0, 0, canvas.width, canvas.height, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
        },

        // ---------------------------------------------------------------- the 2D painter's device
        // What the desktop's painter (GlPainter, plain C#) asks of a graphics card: IPaintDevice in
        // src/TarazedCad.Platform/Graphics/PaintDevice.cs, called from WebPaintDevice.cs. The painter batches the
        // whole user interface in C#, so a frame is a few dozen paintDraw calls. Its textures live in the same
        // table as the viewport's, which is how the painter draws the viewport's finished picture as an image.

        // The painter's one program and vertex stream. A vertex is `stride` bytes: x,y at 0; u,v at 8; colour
        // (4 bytes, 0..1) at 16; four floats at 20; four at 36. Returns the number of a 1 x 1 white texture.
        paintInit(vertexSource, fragmentSource, stride) {
            const p = programs[this.createProgram(vertexSource, fragmentSource, 'ui2d')];
            const u = n => gl.getUniformLocation(p, n);
            paint = { program: p, vao: gl.createVertexArray(), vbo: gl.createBuffer(), ibo: gl.createBuffer(),
                      halfInv: u('uHalfInv'), atlasInv: u('uAtlasInv'), monoInv: u('uAtlasMonoInv'), gamma: u('uTextGamma') };
            gl.useProgram(p);
            gl.uniform1i(u('uAtlas'), 0); gl.uniform1i(u('uImage'), 1); gl.uniform1i(u('uAtlasMono'), 2);
            gl.bindVertexArray(paint.vao);
            gl.bindBuffer(gl.ARRAY_BUFFER, paint.vbo);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, paint.ibo);
            for (let i = 0; i < 5; i++) gl.enableVertexAttribArray(i);
            gl.vertexAttribPointer(0, 2, gl.FLOAT, false, stride, 0);
            gl.vertexAttribPointer(1, 2, gl.FLOAT, false, stride, 8);
            gl.vertexAttribPointer(2, 4, gl.UNSIGNED_BYTE, true, stride, 16);
            gl.vertexAttribPointer(3, 4, gl.FLOAT, false, stride, 20);
            gl.vertexAttribPointer(4, 4, gl.FLOAT, false, stride, 36);
            gl.bindVertexArray(null); gl.useProgram(null);
            const white = this.paintCreateTexture(1, 1, false, false);
            gl.bindTexture(gl.TEXTURE_2D, textures[white]);
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
            gl.bindTexture(gl.TEXTURE_2D, null);
            return white;
        },
        // One channel (a font atlas: coverage, read texel by texel) or RGBA (an image); no mipmaps, clamped.
        paintCreateTexture(width, height, oneChannel, smooth) {
            const t = gl.createTexture();
            gl.bindTexture(gl.TEXTURE_2D, t);
            const f = smooth ? gl.LINEAR : gl.NEAREST;
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, f); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, f);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            const id = add(textures, t);
            this.paintResizeTexture(id, width, height, oneChannel);
            return id;
        },
        paintResizeTexture(id, width, height, oneChannel) {
            gl.bindTexture(gl.TEXTURE_2D, textures[id]);
            if (oneChannel) gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, width, height, 0, gl.RED, gl.UNSIGNED_BYTE, null);
            else gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            gl.bindTexture(gl.TEXTURE_2D, null);
        },
        // Whole rows y0 .. y0+rows of a texture `width` wide (the whole texture when y0 is 0 and rows its height).
        paintSetRows(id, y0, width, rows, oneChannel, pixels) {
            gl.bindTexture(gl.TEXTURE_2D, textures[id]);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);            // one-channel rows are not padded to four bytes
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, y0, width, rows, oneChannel ? gl.RED : gl.RGBA, gl.UNSIGNED_BYTE, bytes(pixels));
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
            gl.bindTexture(gl.TEXTURE_2D, null);
        },
        // The state of a 2D frame: the canvas itself, no depth test, premultiplied blending, clipping on.
        paintFrameState(width, height) {
            gl.bindFramebuffer(gl.FRAMEBUFFER, null); bound = 0;
            gl.viewport(0, 0, width, height);
            gl.disable(gl.DEPTH_TEST); gl.disable(gl.CULL_FACE); gl.disable(gl.STENCIL_TEST); gl.disable(gl.POLYGON_OFFSET_FILL);
            gl.colorMask(true, true, true, true);
            gl.enable(gl.BLEND); gl.blendEquation(gl.FUNC_ADD);
            gl.blendFuncSeparate(gl.ONE, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
            gl.enable(gl.SCISSOR_TEST);
        },
        paintScissor: (x, y, w, h) => gl.scissor(x, y, w, h),
        // One batch. `n` is thirteen numbers: framebuffer w,h; clip x,y,w,h (from the bottom left); the UI atlas,
        // the image, the monospace atlas (texture numbers); the two atlases' sizes. One crossing a batch.
        paintDraw(n, gamma, vertices, indices, indexCount) {
            const v = n.slice();                                // thirteen numbers, copied out of the runtime's memory
            gl.scissor(v[2], v[3], v[4], v[5]);
            gl.useProgram(paint.program);
            gl.uniform2f(paint.halfInv, 2 / v[0], 2 / v[1]);
            gl.uniform2f(paint.atlasInv, 1 / v[9], 1 / v[10]);
            gl.uniform2f(paint.monoInv, 1 / v[11], 1 / v[12]);
            gl.uniform1f(paint.gamma, gamma);
            gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, textures[v[8]]);
            gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, textures[v[7]]);
            gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, textures[v[6]]);
            gl.bindVertexArray(paint.vao);
            gl.bindBuffer(gl.ARRAY_BUFFER, paint.vbo); gl.bufferData(gl.ARRAY_BUFFER, bytes(vertices), gl.STREAM_DRAW);
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, bytes(indices), gl.STREAM_DRAW);   // the index buffer belongs to the vertex array
            gl.drawElements(gl.TRIANGLES, indexCount, gl.UNSIGNED_INT, 0);
            crossings.draws++;
        },
        paintEnd() {
            gl.disable(gl.SCISSOR_TEST);
            gl.bindVertexArray(null); gl.useProgram(null);
            gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, null);
        },

        clear(r, g, b, a, depth) {
            if (depth && targets[bound]) targets[bound].pen = 0;   // the stencil is cleared with the depth: wide lines count afresh
            gl.clearColor(r, g, b, a); gl.clearDepth(1.0); gl.clearStencil(0); gl.stencilMask(0xff);
            gl.depthMask(true);                         // depth is only cleared while depth writes are on
            gl.clear(gl.COLOR_BUFFER_BIT | (depth ? gl.DEPTH_BUFFER_BIT | gl.STENCIL_BUFFER_BIT : 0));
        },
        setDepthTest(on, lessEqual) { if (on) { gl.enable(gl.DEPTH_TEST); gl.depthFunc(lessEqual ? gl.LEQUAL : gl.LESS); } else gl.disable(gl.DEPTH_TEST); },
        setDepthWrite: on => gl.depthMask(on),
        // Straight (not premultiplied) alpha.
        setBlend(on) { if (on) { gl.enable(gl.BLEND); gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA); } else gl.disable(gl.BLEND); },
        setCull(on) { if (on) gl.enable(gl.CULL_FACE); else gl.disable(gl.CULL_FACE); },
        setPolygonOffset(on, factor, units) { if (on) { gl.enable(gl.POLYGON_OFFSET_FILL); gl.polygonOffset(factor, units); } else gl.disable(gl.POLYGON_OFFSET_FILL); },
        resetState() {
            gl.activeTexture(gl.TEXTURE0);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null); bound = 0;
            gl.viewport(0, 0, canvas.width, canvas.height);
            gl.disable(gl.DEPTH_TEST); gl.disable(gl.CULL_FACE); gl.disable(gl.POLYGON_OFFSET_FILL); gl.disable(gl.STENCIL_TEST);
            gl.depthMask(true); lineWidth = 1;
            gl.enable(gl.BLEND); gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
            gl.bindVertexArray(null); gl.useProgram(null);
        },
    };
}
