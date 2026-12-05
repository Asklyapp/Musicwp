# BlueBerry Music for Windows 10 Mobile
Copy `WinPhone/` and `.github/workflows/windows-phone.yml` into the repo root, push to `main`, then Actions -> "Build Windows 10 Mobile" -> download `BlueBerryMusic-WinPhone-ARM`.
Install: phone Settings -> Update & security -> For developers -> Developer mode + Device discovery, then in the phone's Device Portal (browser, https://<phone-ip>) -> Apps -> Install: pick the `.appx`, tick "Allow me to select optional packages" and add the dependency `.appx` files from the same download.
Included: sign in / sign up, playlist sync (same Supabase RPCs as the iOS app), search / charts (Deezer), streaming (YouTube audio). Not included: Automix, lyrics, YouTube age sign-in, realtime push (it syncs on open / resume / opening a playlist).
