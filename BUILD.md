# PZA's WASD & Controller Support for Meitou: build

Author: PZA. Licence: GNU GPL version 3 or later (`LICENSE`).

This is the source of PZA's WASD & Controller Support for Meitou 0.16.0-mp.7 (beta, commit `9a0112e` of the development repository). Each release also carries a `-source.zip` with everything the DLL is built from, the shared code included.

You need:
- the .NET SDK (10 or newer)
- an unpacked Meitou release (0.33.0 or newer, win-x64; the shipped DLL is compiled against 0.33.0)
- PZA's Meitou UI and PZA's Motion beside this folder (`..\PZAMeitouUi`, `..\PZAMeitouMotion`; their code is compiled in): both are in the source zip

Build (PowerShell):

```
.\mod\build.ps1 -MeitouDir <the unpacked Meitou folder>
```

It stages the install folder in `mod\out\`. (`-Check` runs the developer's offline checker, which is not part of this repository.)
