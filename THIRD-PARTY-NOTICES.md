# Third-party notices

TarazedCad is MIT licensed (see [LICENSE](LICENSE)). Its desktop program uses no packages. A few parts of it
come from, or are ports of, other people's work and keep their own licences. They are listed here; the full
licence texts are in the files named.

## Code ported from reference implementations

These are C# ports written for TarazedCad from the reference code and its specifications. They read files; none
is needed to model.

| What | Where in this source | From | Licence | Notice |
|---|---|---|---|---|
| KTX2 / Basis Universal texture decoder | `src/TarazedCad.Foundation/Imaging/Ktx2/` | Basis Universal (Binomial LLC) | Apache-2.0 | `docs/notices/basis_universal.txt` |
| Draco mesh decoder | `src/TarazedCad.Foundation/Compression/Draco/` | Draco (Google) | Apache-2.0 | `docs/notices/draco.txt` |
| WebP image decoder | `src/TarazedCad.Foundation/Imaging/Webp/` | libwebp (Google) | BSD 3-Clause | `docs/notices/libwebp.txt` |
| Meshopt decoders | `src/TarazedCad.Foundation/Compression/MeshoptDecoder*.cs` | meshoptimizer (Arseny Kapoulkine) | MIT | `docs/notices/meshoptimizer.txt` |
| Zstandard decoder | `src/TarazedCad.Foundation/Compression/ZstdDecoder.cs` | Zstandard (Meta Platforms), RFC 8878 | BSD 3-Clause | `docs/notices/zstd.txt` |

## Fonts

| What | Where | Licence |
|---|---|---|
| DejaVu Sans, DejaVu Sans Mono | `web/TarazedCad.Web/fonts/` (the browser version only) | Bitstream Vera licence, DejaVu changes in the public domain: `web/TarazedCad.Web/fonts/LICENSE-DejaVu.txt` |

The desktop program uses the fonts already on the computer and ships none.

## Packages

The desktop program and its tests refer to no NuGet packages. Building the browser version downloads
Microsoft's WebAssembly build tools and runtime for .NET 8 (the `wasm-tools` workload, MIT licensed) from
nuget.org; they are not in this repository, and the .NET runtime is part of the page that build produces.

## Everything else

The icons, the pictures, the sample designs and the STEP files under `testdata/` and `samples/` were made for
TarazedCad, most of them by TarazedCad itself, and are under the same MIT licence as the code.
