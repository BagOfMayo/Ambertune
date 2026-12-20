# Making a release

Run through this for every release, PC and phone together, so both always carry the same version.

## 1. The version

Pick the new version (`1.2.0`: the last number for fixes only, the middle one for new things).

- [ ] PC: `<Version>` in `desktop/Directory.Build.props`.
- [ ] Phone: `versionName` (the same text) **and** `versionCode` (one more than last time: 1, 2, 3...) in
      `android/app/build.gradle.kts`. Android won't install an update whose `versionCode` isn't higher than the
      installed one's.

The PC's Update now only offers a release whose version is higher than the installed one, so never reuse a number.

- [ ] A library added, removed or swapped since the last release? Update `notices/THIRD-PARTY-NOTICES.txt` (both apps
      show it under Open-source licences; the tests check every library the apps ship is in it).

## 2. Tests

- [ ] PC: `dotnet test desktop/Ambertune.sln`: all pass.
- [ ] Phone, from `android/`: `gradlew testDebugUnitTest`: all pass.

## 3. Build

- [ ] PC: `powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1` makes
      `desktop/installer/Output/Ambertune-Setup-<version>.exe`.
- [ ] Phone: `gradlew assembleRelease` makes `android/app/build/outputs/apk/release/app-release.apk`, signed with the
      release key. **If it says "unsigned", stop**: the key folder (`%USERPROFILE%\Ambertune-signing`) is missing.
      Never make a new key; restore the folder from its backup.
- [ ] Rename the .apk to `Ambertune-<version>.apk`.

## 4. Try them

- [ ] PC: install the setup over the last version; Ambertune opens, the library is still there, a song plays.
- [ ] Phone: install the .apk over the last version; it installs (no "App not installed"), the library is still there,
      a song plays.
- [ ] Pair or send something between them if this release changed anything about that.

## 5. Publish on GitHub

- [ ] Commit, and push `main`.
- [ ] github.com/BagOfMayo/Ambertune › **Releases** › **Draft a new release**:
  - Tag: **`v<version>`** (with the `v`), on `main`. Title: `Ambertune <version>`.
  - Notes: what's new and what's fixed, in plain words, PC and phone.
  - Attach `Ambertune-Setup-<version>.exe` and `Ambertune-<version>.apk`.
  - **Don't tick "Set as a pre-release"** (Ambertune's update check skips pre-releases and drafts), then
    **Publish release**.
- [ ] Check: an older Ambertune on the PC finds it (Settings › Updates › Check now) and Update now installs it.

## Keep safe

The phone's release key (`%USERPROFILE%\Ambertune-signing`, the `.jks` file and its password) must have copies in two
or three safe places. Without it, no phone update can ever be installed over the current app again.
