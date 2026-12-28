# Third-Party Notices

KHost itself is licensed under the PolyForm Shield License 1.0.0 (see `LICENSE`).
It incorporates and/or distributes the third-party components listed below, each
of which remains under its own license and copyright. The licenses below permit
inclusion in a source-available and/or commercial product; nothing here changes
the terms of the PolyForm Shield License covering KHost's own code.

> Full verbatim texts of the licenses that require inclusion in binary
> distributions are bundled under [`licenses/`](licenses): Apache-2.0, and the
> Skia/HarfBuzz native library notices. MIT and BSD-3-Clause are reproduced
> inline in [§4](#4-common-license-texts).

---

## 1. Components distributed with KHost

These ship inside a KHost build (host and/or screen app, or the browser assets).

### Permissive (MIT / BSD / Apache-2.0)

| Component | Version | Used in | License | Copyright / Author |
|---|---|---|---|---|
| FFMpegCore | 5.4.0 | host | MIT | Malte Rosenbjerg and contributors |
| Riftway (with CEF and Chromium in `Riftway.Runtime.<rid>`) | 1.0.0 | host, screen | MIT (CEF: BSD-3-Clause; Chromium: BSD-3-Clause and the licenses in its `credits.html`) | riddlemd / Marshall A. Greenblatt / The Chromium Authors |
| QRCoder | 1.6.0 | host | MIT | Raffael Herrmann |
| NAudio.Wasapi, NAudio.Core (with System.Numerics.Tensors, MIT, Microsoft) | 3.4.0 | screen (Windows: the idle visualization hears this computer's sound) | MIT | Mark Heath and contributors |
| SkiaSharp / HarfBuzzSharp (with their Win32, macOS and Linux native assets) | SkiaSharp 3.119.3-preview.1.1; HarfBuzzSharp 8.3.1.3 | host (burned-in words) | MIT (Skia: BSD-3-Clause; HarfBuzz: Old MIT) | Microsoft / Google / HarfBuzz contributors |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | host | MIT | Keef Aragon |
| Entity Framework Core + Microsoft.Data.Sqlite | 10.0.7 | host | MIT | Microsoft / .NET Foundation |
| Microsoft.Extensions.* (DI, Logging, Http, Options, Resilience) | 10.0.7 / 10.5.0 | host, screen | MIT | Microsoft / .NET Foundation |
| Microsoft.AspNetCore.SignalR.Client | 8.0.0 | screen | MIT | Microsoft / .NET Foundation |
| Polly (via Microsoft.Extensions.Http.Resilience) | 8.4.2 | host | BSD-3-Clause | App vNext |
| SQLitePCLRaw (native SQLite provider) | 2.1.12 | host | Apache-2.0 | Eric Sink / SourceGear |
| SQLite engine | bundled by SQLitePCLRaw.bundle_e_sqlite3 2.1.12 | host | Public Domain | D. Richard Hipp and contributors |
| Serilog, Serilog.AspNetCore, Serilog.Extensions.Logging, Serilog.Sinks.File | 4.3.0 / 10.0.0 / 10.0.0 / 7.0.0 | host, screen | Apache-2.0 | Serilog Contributors |
| OpenTelemetry .NET (SDK, exporters, instrumentation) | 1.15.1 – 1.15.3 | host | Apache-2.0 | The OpenTelemetry Authors |
| Bootstrap Icons (`wwwroot/css/bootstrap-icons.css`, `wwwroot/css/fonts/bootstrap-icons.woff*`) | 1.11.3 | host UI (browser) | MIT | The Bootstrap Authors |
| SortableJS (`wwwroot/js/Sortable.min.js`) | 1.15.7 | host UI (browser) | MIT | All contributors to SortableJS |
| hls.js (`screen-ui/hls.light.min.js`, embedded in the screen executable) | 1.7.1 | screen | Apache-2.0 | Dailymotion and contributors |
| butterchurn (`screen-ui/butterchurn.min.js`, embedded in the screen executable; copied unchanged to `wwwroot/js/visualizer/` for the Visualizations page's preview) | 2.6.7 | screen (visualizer); host UI (browser) | MIT | Jordan Berg |
| butterchurn-presets, ten presets (`screen-ui/visualizer-presets.js`, embedded; copied unchanged to `wwwroot/js/visualizer/`) | 2.4.7 | screen (visualizer); host UI (browser) | MIT (the pack); see `screen-ui/VISUALIZER-NOTICE.md` (copied beside the preview's copy) on the presets' own authors | Jordan Berg; presets by their named MilkDrop authors |

License texts:
- MIT and BSD-3-Clause are reproduced in [§4](#4-common-license-texts).
- Apache-2.0: [`licenses/Apache-2.0.txt`](licenses/Apache-2.0.txt)
  (https://www.apache.org/licenses/LICENSE-2.0) — retain each project's `NOTICE`
  file where provided.
- Skia / HarfBuzz native library notices, for the SkiaSharp / HarfBuzzSharp row
  above: [`licenses/SkiaSharp-native-THIRD-PARTY-NOTICES.txt`](licenses/SkiaSharp-native-THIRD-PARTY-NOTICES.txt)
  (the native asset packages' own bundled third-party notices, identical across
  the Win32, macOS and Linux packages, and covering Skia's BSD-3-Clause
  copyright along with the other third-party code Skia itself embeds) and
  [`licenses/Old-MIT-HarfBuzz.txt`](licenses/Old-MIT-HarfBuzz.txt) (HarfBuzz's
  own "Old MIT" text, identical across the same three packages).

**A note on transitive dependencies.** Direct dependencies are listed above;
notable transitive runtime dependencies with non-MIT licenses are listed too —
Polly is the existing example, pulled in via Microsoft.Extensions.Http.Resilience.
Google.Protobuf and Grpc.Net.Client, which the OpenTelemetry OTLP exporter can
pull in on other configurations, were checked (`dotnet list package
--include-transitive`, and the build output under `obj/_build`) and do not
appear in KHost's own dependency graph or published output at the pinned
OpenTelemetry version — the two `Google.Protobuf.dll` copies present in this
checkout belong to installed plugins, not the host.

---

## 1a. Source incorporated into KHost's own code

Unlike everything in §1, this is not a package KHost depends on — it is third-party
source copied into this repository and compiled as part of KHost. It is listed
separately because the obligation is different: the files themselves carry the notice,
and a reader needs to know which files are derived and from what.

| Files | Upstream | Commit | License | Copyright |
|---|---|---|---|---|
| `src/KHost.Secrets/Interop/**` | [git-ecosystem/git-credential-manager](https://github.com/git-ecosystem/git-credential-manager) (`src/Core/`) | `838e3496` | MIT — [`licenses/MIT-git-credential-manager.txt`](licenses/MIT-git-credential-manager.txt) | © GitHub, Inc. and contributors |

All three platform stores are upstream's: the macOS Keychain interop (CoreFoundation
and Security.framework marshaling, `SecItem` result-code handling), the Windows
Credential Manager interop (`Advapi32`, `Win32Error`), and the Linux Secret Service
interop (`libsecret`, GLib, GObject). KHost changed the namespace, disabled nullable
annotations (upstream is unannotated), inlined the one-line `PlatformUtils` and
`EnsureArgument` guards rather than porting their host files, removed GCM's `ITrace2`
tracing from `Win32Error` (optional there, and never passed by the credential manager),
and took only the two `TrimUntilIndexOf` members from `StringExtensions`. Each file
records what changed in its own header.

The code is kept close to upstream deliberately: taking a later fix means diffing
against that commit, which reformatting to KHost's house style would prevent. The
`.editorconfig` in `src/KHost.Secrets` turns off the rules that would rewrite it.

`src/KHost.Secrets/Interop/UPSTREAM` records what each file was ported from and two
hashes of it, and `build/check-secrets-drift.sh` checks both: whether upstream has
moved since the pinned commit (news — there may be a fix to take), and whether our
copy has been edited since it was ported (a build failure, because that is how a port
quietly stops being one).

Note that the upstream project publishes no official reusable library — the code is
vendored rather than referenced for that reason. A third-party NuGet repackaging of it
exists but adds a maintenance-fee EULA on top of the MIT source; KHost does not use it.

### Word filter's built-in list

The words `LyricWordFilter` (`src/KHost.Domain/Services/LyricWordFilter.cs`) offers a
venue that has never saved its own list were picked from the racial, religious and LGBTQ
entries of [dsojevic/profanity-list](https://github.com/dsojevic/profanity-list)
(`en.json`), MIT, © 2021 David Sojevic. KHost keeps only single words whose common use is
the slur, leaving out phrases and words with an everyday meaning; no other part of the list
is used.

---

## 1b. Sound board clips distributed with KHost

The built-in Sound Board pads play these clips, bundled in
`src/KHost.UserInterface/wwwroot/sounds/board/`. Each was trimmed where noted,
level-matched with one plain gain (their loudest moments, EBU R128 momentary, at
about -14.4 LUFS, short of clipping) and encoded as MP3 from the source's preview
file. They were then raised 6 dB, with a peak limiter at -1.3 dBFS where a clip had
no room for it, and re-encoded once more.

All but one are dedicated to the public domain under
[CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) by their authors on
Freesound; the license was confirmed on each clip's own page. No attribution is
required, but it is given here.

| File | Pad | Author / source | License | Changes |
|---|---|---|---|---|
| `airhorn.mp3` | Airhorn | [jacksonacademyashmore](https://freesound.org/people/jacksonacademyashmore/sounds/414208/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `boathorn.mp3` | Boathorn | [PearceWilsonKing](https://freesound.org/people/PearceWilsonKing/sounds/346108/) | CC0 1.0 | leading silence trimmed, level-matched, re-encoded MP3 |
| `cheer.mp3` | Cheer | [jayfrosting](https://freesound.org/people/jayfrosting/sounds/333404/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `crowd-roar.mp3` | Crowd roar | [benfree](https://freesound.org/people/benfree/sounds/130568/) | CC0 1.0 | trimmed to 6s, faded, level-matched, re-encoded MP3 |
| `applause.mp3` | Applause | [Bansemer](https://freesound.org/people/Bansemer/sounds/160493/) | CC0 1.0 | trimmed to 7s, faded, level-matched, re-encoded MP3 |
| `record-scratch.mp3` | Record scratch | [simkiott](https://freesound.org/people/simkiott/sounds/43404/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `rimshot.mp3` | Rimshot | [OverlookHotelRecords](https://freesound.org/people/OverlookHotelRecords/sounds/271208/) | CC0 1.0 | trimmed to 2.2s, faded, level-matched, re-encoded MP3 |
| `sad-trombone.mp3` | Sad trombone | [kirbydx](https://freesound.org/people/kirbydx/sounds/175409/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `crickets.mp3` | Crickets | [FreethinkerAnon](https://freesound.org/people/FreethinkerAnon/sounds/129678/) | CC0 1.0 | trimmed to 6s, faded, level-matched, re-encoded MP3 |
| `boo.mp3` | Boo | [dr_skitz](https://freesound.org/people/dr_skitz/sounds/353925/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `gong.mp3` | Gong | [BOSS MUSIC](https://freesound.org/people/BOSS%20MUSIC/sounds/121800/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `fanfare.mp3` | Fanfare | [FunWithSound](https://freesound.org/people/FunWithSound/sounds/456966/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `ta-da.mp3` | Ta-da | [plasterbrain](https://freesound.org/people/plasterbrain/sounds/397355/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `wolf-whistle.mp3` | Wolf whistle | [OwlStorm](https://freesound.org/people/OwlStorm/sounds/320150/) | CC0 1.0 | level-matched, re-encoded MP3 |
| `buzzer.mp3` | Wrong! | [KevinVG207](https://freesound.org/people/KevinVG207/sounds/331912/) | CC0 1.0 | level-matched, re-encoded MP3 |

**`fahh.mp3` (FAHH).** From [BigSoundBank](https://bigsoundbank.com/fah-scream-s3591.html), uploaded by an anonymous
author ("Anonyme"). That page states no license. It is included at the KHost
maintainer's decision; it is not CC0, and it is the one clip to remove if its
rights holder asks. Changes: level-matched, re-encoded MP3.

---

## 2. FFmpeg (NOT distributed with KHost)

KHost uses **FFmpeg** (and `ffprobe`) for media decoding and metadata, invoked as a
**separate process** over standard streams. FFmpeg is **not** bundled, mirrored, or
distributed as part of KHost. It is obtained by the end user:

- supplied by the user (on `PATH` or via the `FFmpegPath` App Setting), or
- downloaded by KHost **at the user's direction from the build's own publisher** (App Settings →
  Install FFmpeg, or the setup wizard) into the host's `bin/` folder; KHost does not host or
  redistribute the binary. The publishers and exact files are pinned, with checksums, in
  `src/KHost.Domain/Services/FFmpeg/ffmpeg-builds.json`: gyan.dev (Windows x64, GPL-3.0),
  Martin Riedl's build server, ffmpeg.martin-riedl.de (macOS Apple silicon, GPL-3.0) and
  evermeet.cx (macOS Intel, GPL-3.0).

FFmpeg is licensed under the **LGPL-2.1+** or, for many prebuilt distributions,
the **GPL-2.0+/GPL-3.0+**, depending on how the binary was compiled. Because KHost
calls FFmpeg only as an independent program at arm's length, FFmpeg's copyleft
terms do not extend to KHost's own code.

Guidance:
- Prefer an **LGPL** build of FFmpeg where available.
- Never use or steer users to a `--enable-nonfree` build (those are not
  redistributable).
- If KHost is ever changed to **bundle or self-host** an FFmpeg binary, that build's
  full license obligations (including, for a GPL build, providing the corresponding
  source) attach to the distributor — keep FFmpeg user-obtained to avoid this.

See https://ffmpeg.org/legal.html for details.

---

## 3. Build, test, and tooling dependencies (NOT distributed)

The following are used only to build, test, or develop KHost and are **not** shipped
in any KHost build, so they impose no distribution obligations: xUnit (Apache-2.0),
xunit.runner.visualstudio (Apache-2.0), NSubstitute (BSD-3-Clause),
coverlet.collector (MIT), Microsoft.NET.Test.Sdk (MIT), and the npm tooling
`sass` (MIT), `concurrently` (MIT), and `chokidar` (MIT).

---

## 4. Common license texts

### The MIT License

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### The 3-Clause BSD License

```
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

Full verbatim texts of Apache-2.0 and the Skia/HarfBuzz native library notices
are bundled under [`licenses/`](licenses) and are included with binary
distributions.

---

*This file is informational, reflects KHost's dependencies as of this revision,
and is not legal advice. Verify license identifiers for any revenue-bearing
release.*
