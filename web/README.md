# TarazedCad in the browser

The same program as the desktop one, compiled to WebAssembly. `TarazedCad.Web` is the page; it is not part of
`TarazedCad.sln` and is built by itself.

## Build

You need the .NET 8 SDK and its `wasm-tools` workload (downloaded once; this is the only part of TarazedCad
that takes anything from nuget.org):

```bash
dotnet workload install wasm-tools
cd web/TarazedCad.Web
dotnet build -c Release                                  # a quick check that it compiles
dotnet publish -c Release -p:RunAOTCompilation=true      # the page as it is served (takes a few minutes)
```

The published page is in `web/TarazedCad.Web/bin/Release/net8.0/browser-wasm/AppBundle`. When you change the
code, delete `bin` and `obj` here before publishing again: a publish on top of an old one can give a page that
does not start.

## Try it on your own computer

A page like this must be served, not opened as a file:

```bash
cd web/TarazedCad.Web/bin/Release/net8.0/browser-wasm/AppBundle
python3 -m http.server 8000
```

and open http://localhost:8000/ in Chrome or Edge.

## Pack it for hosting

```bash
python3 web/pack.py web/TarazedCad.Web/bin/Release/net8.0/browser-wasm/AppBundle
```

This makes the folder ready for static hosting such as GitHub Pages: no file is too big to upload, every file
is asked for by the build's name so a visitor never mixes two builds, and the About page, the picture a shared
link shows, `robots.txt` and `sitemap.xml` are put in. The site at [tarazedcad.com](https://tarazedcad.com/) is
that folder, kept in [KyBamboo/TarazedCad-Web](https://github.com/KyBamboo/TarazedCad-Web).

## What is where

| | |
|---|---|
| `TarazedCad.Web/index.html`, `page.js` | the page: the canvas, the loading bar, input, files |
| `TarazedCad.Web/worker.js` | starts the .NET runtime in a Web Worker, so the page never waits for the kernel |
| `TarazedCad.Web/gpu.js`, `WebGlGpu.cs` | WebGL2 behind the program's own drawing layer |
| `TarazedCad.Web/WebHost.cs` and the other `Web*.cs` | the program's host in the page |
| `TarazedCad.Web/fonts` | the two DejaVu fonts the page draws its text with |
| `TarazedCad.Web.Spike` | the first experiment, kept as a small example |
| `site-about`, `site-readme` | the About page and the front page of the site's repository |
| `pack.py`, `serve.py` | packing for hosting; a small server used by the page's own checks |
