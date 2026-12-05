# BlueBerry Music for Windows 10 Mobile
Copy `WinPhone/` and `.github/workflows/windows-phone.yml` into the repo root and push to `main` (or run the workflow manually). Each build creates a GitHub Release.
Install: GitHub -> Releases -> download BlueBerryMusic.appx (the only file). Phone: Settings -> Update & security -> For developers -> Developer mode + Device discovery, then Device Portal (https://<phone-ip>) -> Apps -> Install -> choose BlueBerryMusic.appx -> Go.
Included: sign in / sign up, playlist sync (same Supabase RPCs as the iOS app), search / charts (Deezer), streaming (YouTube audio). Not included: Automix, lyrics, YouTube age sign-in, realtime push (it syncs on open / resume / opening a playlist).
