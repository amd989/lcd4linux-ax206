# Store builds of the theme editor

The desktop theme editor ships as **AX206 Theme Editor** in the Microsoft Store and the Mac App Store, next to the zip and tarballs on the GitHub release. Same process as Symlinker (Windows) and Readout / Widgets for OPNsense (Mac): a script builds each store's package, and the release workflow builds both on a `v*` tag and uploads them once approved.

| | Microsoft Store | Mac App Store |
| --- | --- | --- |
| Script | `pkg/store/windows/build-msix.ps1` | `pkg/store/macos/publish.sh` |
| Output | `ThemeEditor/bin/msix/AX206ThemeEditor-<version>.msixbundle` (x64 + arm64, unsigned; the Store signs it) | `ThemeEditor/bin/macos/AX206ThemeEditor-<version>.pkg` (Apple silicon, sandboxed, signed) |
| Identity | Partner Center Product identity, in `windows/AppxManifest.xml` | Bundle id `md.alejandro.ax206-theme-editor` |
| Approval environment | `microsoft-store` | `app-store` |

Both store builds bundle the repository's `fonts/` and themes from `themes/` as `Samples/` (Contents/Resources/Samples on the Mac), behind **New** in the toolbar: it copies a theme and the fonts into a folder the user picks and opens it. App Review needs something to open, and new users need a starting point. The Microsoft Store package has every theme; the Mac App Store build only the ones in `macos/samples.txt` (see Licensing below). Add a new theme there to offer it on the Mac.

`branding/make-icons.py` draws the icon and writes every size (the window icon, the Mac's 1024 px PNG, the MSIX tiles). Replace the drawing there and rerun it to change the icon.

## Microsoft Store: one-time setup

1. **Reserve the name.** Done: Store ID `9N6SXHJZ82TB`. The manifest's `DisplayName` must be one of the names reserved for it.
2. **Copy the identity.** Done: `windows/AppxManifest.xml` carries `Package/Identity/Name`, `Package/Identity/Publisher` and `PublisherDisplayName` from Product management > Product identity.
3. **First submission by hand.** `./pkg/store/windows/build-msix.ps1`, then upload the bundle in a new submission and fill in the listing (description, screenshots at 1920x1080, category Developer tools or Productivity, privacy policy URL below). The workflow copies later submissions from the last published one, so it needs this first one.
4. **Restricted capability.** `runFullTrust` needs a justification in the submission: "Desktop app built with .NET and Avalonia; it reads and writes the theme files the user opens."

For the workflow, in the repository's Settings:

5. **Variable** `MSSTORE_APP_ID`: the Store ID, `9N6SXHJZ82TB`.
6. **Environment** `microsoft-store`, with yourself as a required reviewer.
7. **Secrets** `STORE_TENANT_ID`, `STORE_SELLER_ID`, `STORE_CLIENT_ID`, `STORE_CLIENT_SECRET`: the Entra ID app registered in Partner Center > Account settings > User management > Microsoft Entra applications, with the Manager role. Symlinker's work here too.

A missing variable or secret skips the upload with a warning; the rest of the release still goes out.

## Mac App Store: one-time setup

1. **App ID.** developer.apple.com > Identifiers: `md.alejandro.ax206-theme-editor` (explicit, macOS), with no extra capabilities.
2. **Provisioning profile.** developer.apple.com > Profiles > Distribution > Mac App Store Connect, for that App ID and the Apple Distribution certificate, named **AX206 Theme Editor Mac App Store**. Download and double-click it. It expires after a year.
3. **App record.** App Store Connect > Apps > +: macOS, name AX206 Theme Editor, that bundle id, SKU `ax206-theme-editor`. Privacy: no data collected. Privacy policy URL below.
4. **Certificates.** "Apple Distribution" and "3rd Party Mac Developer Installer" in the keychain, the ones Readout uses.

For the workflow, in the repository's Settings:

5. **Environment** `app-store`, with yourself as a required reviewer.
6. **Repository secrets** (used by the build):
   - `APPLE_CERTIFICATES_P12`: both certificates with their private keys, exported from Keychain Access as one .p12, then `base64 -i certificates.p12`
   - `APPLE_CERTIFICATES_PASSWORD`: the .p12 password
   - `MAC_PROVISIONING_PROFILE`: `base64 -i` of the profile from step 2
7. **Environment secrets** (used by the upload): `APP_STORE_CONNECT_KEY_ID`, `APP_STORE_CONNECT_ISSUER_ID`, `APP_STORE_CONNECT_KEY` (the .p8 file's contents). A team key with the App Manager role; Readout's works here too.

Missing secrets skip the Mac package with a warning; the rest of the release still goes out.

## Each release

1. Windows: `./pkg/store/windows/build-msix.ps1 -Install` and try New, Open, Save and a font picker in the installed copy. `-Wack` runs the App Certification Kit (administrator shell).
2. Mac: `pkg/store/macos/publish.sh --sandbox-test`, open the app it prints, and try New (copy a sample into Documents), Open on a theme in another folder (grant the folder when asked, check fonts and images show), Save, quit and reopen the same theme (no second prompt), and turn on the AI agent (MCP) server from its button in the status bar to check it can listen.
3. Push the tag. CI builds both; approve `microsoft-store` (uploads and submits for certification) and `app-store` (uploads to TestFlight). Pre-release tags (with a `-`) build but don't upload.
4. In App Store Connect: install from TestFlight and check it, pick the build, check the listing and review notes, submit.

Review notes for Apple: "Click New in the toolbar, pick any theme, and choose a folder such as Documents: the theme is copied there with its fonts and opens in the editor. Drag widgets, change properties on the right, and Save."

The version comes from the tag (`v0.21.0` is 0.21.0, package 0.21.0.0 on Windows); the Mac build number is the date and time, as every upload needs a higher one.

## Notes

- **Apple silicon only on the Mac App Store.** .NET can't make one self-contained app for both architectures, so the store build is arm64. Intel Macs keep the `osx-x64` tarball from the GitHub release.
- **The sandbox.** The Mac App Store build can only touch files the user picked. A theme refers to `fonts/` and images relative to the folder holding `themes/`, and saving writes a temp file beside the theme, so after opening a theme whose folder it can't read, the editor asks for that folder once (`FolderAccess`) and keeps a security-scoped bookmark in its settings (`~/Library/Containers/md.alejandro.ax206-theme-editor/Data/Library/Application Support/lcd4linux-theme-editor/settings.json`). Declining still opens the theme, without what it can't reach, and saves in place. Other builds have no sandbox and never ask.
- **The AI agent (MCP) server** listens on 127.0.0.1 only, so the Mac build has `com.apple.security.network.server`. Tell App Review it is a local server for AI agents on the same Mac, off until the user turns it on. A data folder chosen in its dialog is kept with a bookmark like the others; one typed by hand outside the granted folders can't be read.
- A sandboxed app's container is tied to the first signature that used it, which is why `--sandbox-test` uses its own bundle id (`.sandbox-test`).
- **Licensing.** The editor lives in this GPL-2.0 repository. The Microsoft Store accepts GPL software. Apple's App Store terms have been held to conflict with the GPL when the copyright holders object (VLC, 2011), so the Mac App Store build only ships work that is this project's own:
  - The editor's code (ThemeEditor*) was written for this project, not taken from lcd4linux's C sources, so it can be licensed apart from them.
  - Most of `themes/` are GPL-3.0 designs from [turing-smart-screen-python](https://github.com/mathoudebine/turing-smart-screen-python) by other people (their `.conf` files credit them), and two use Freepik graphics (`Credits.md`). None of those go in the Mac build: `publish.sh` keeps only the themes in `macos/samples.txt`, and a test checks that each one listed has no such credits and uses only its own images.
  - The fonts are under the SIL Open Font License or Apache 2.0, which allow bundling; their license files ship with them. OPNSense's icons are from Lucide (ISC), whose license is beside them in `themes/OPNSense/lucide-LICENSE.txt`.
- The MSIX is self-contained and about 50 MB per architecture, mostly the .NET runtime and the bundled fonts.
