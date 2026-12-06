# BlueBerry Music for Windows 10 Mobile
Copy `WinPhone/` and `.github/workflows/windows-phone.yml` into the repo root, push to `main`, then Actions -> "Build Windows 10 Mobile" -> download `BlueBerryMusic-WinPhone-ARM`.
Install: phone Settings -> Update & security -> For developers -> Developer mode + Device discovery, then in the phone's Device Portal (browser, https://<phone-ip>) -> Apps -> Install: pick the `.appx`, tick "Allow me to select optional packages" and add the dependency `.appx` files from the same download.
Included: sign in / sign up, playlist sync (same Supabase RPCs as the iOS app), search / charts (Deezer), streaming (YouTube audio). Not included: Automix, lyrics, YouTube age sign-in, realtime push (it syncs on open / resume / opening a playlist).

## Automix on the phone

The C++ Automix engine (analysis, planner, renderer, madmom beat tracker, Rubber Band) is compiled for ARM by the `native` job of the workflow
(`WinPhone/Native/build.sh`, llvm-mingw) into `AutomixCore.dll`, which ships inside the app together with `Models/MadmomBeats.bin`.
If that job fails the app is still built; Automix then shows "Automix unavailable: ..." under Account.

How it plays: song 1 of a session streams as before. Its audio is downloaded and decoded to WAV in the background (a few seconds), then playback
moves onto 5-second WAV pieces in one gapless list. While a song plays, the next one is prepared (download, decode, beat analysis), the planner picks
a transition, the renderer builds it, and the end of the song is swapped for it. The status line under the song title (and Account) says what Automix is doing.
Switch it off under Account > Automix.
