# SeaClear Pocket

An offline photo and video reviewer for ARM64 phones running Android 11 or newer. This is a test build. Playback speed, camera orientation, audio sync and trash consent still need verification on a physical phone.

## Install the test APK

1. Open **GitHub Actions > Android test APK**, choose a successful run for the commit you want, and download `SeaClear-Pocket-arm64-<commit>` under **Artifacts**. Sign in to GitHub if it does not show the download.
2. Unzip the artifact. It contains `SeaClear-Pocket-arm64.apk` and its `.sha256` file. On Windows, `Get-FileHash .\SeaClear-Pocket-arm64.apk` should match the checksum.
3. Copy the APK to your phone and open it in Files. If prompted, allow this file manager to **install unknown apps**. You can turn that permission off after installation. No separate .NET runtime or FFmpeg is needed.

## Review a dive

Choose a folder in Android's picker. **All**, **Photos** and **Videos** filter the same list; subfolders are not scanned. **Review blurry** shows stills that may be soft. It does not flag them for removal. A burst strip groups adjacent photos in filename order with capture times no more than five seconds apart. A video or missing date breaks the group. Tap a thumbnail, swipe between shots, or pinch to inspect focus.

**Keep** leaves the original where it is. **Flag** marks it for later. In **Flagged**, review the filenames before tapping **Request trash**. Android asks for consent for eligible files; Pocket retains flags when it cannot confirm trash and has no permanent-delete fallback.

**Auto RGB** starts on. Turn it off to compare. The optional RGB parade follows the displayed image, including video fades. Clips have independent one-second **Fade in** and **Fade out** controls for picture and available audio. A clip uses one color fit from its first frame.

**Save edited copy** writes a new file under `Pictures/SeaClear` or `Movies/SeaClear`, not over the original. JPEG and PNG copies use the full oriented image size; a photo too large to process safely is rejected rather than downsized. Video export supports single-track SDR H.264 MP4 with silence or one mono/stereo AAC track. Output fits within 1080p in either orientation without upscaling. HEVC and HDR clips remain in the review list but cannot be edited. The phone's codecs may impose additional limits.

## Build locally

Use PowerShell 7, the .NET SDK pinned in `global.json`, JDK 17 and the Android SDK. Set `JAVA_HOME` and `ANDROID_HOME`. From `Mobile\Android`:

```powershell
dotnet workload install android --version (dotnet --version)
dotnet build .\App\SeaClear.Pocket.csproj -t:InstallAndroidDependencies -p:AcceptAndroidSdkLicenses=True "-p:AndroidSdkDirectory=$env:ANDROID_HOME" "-p:JavaSdkDirectory=$env:JAVA_HOME"
.\build.ps1
```

Use Android platform 36 and build tools 36.0.0. The script runs portable checks, publishes for ARM64, verifies the APK signature and metadata, and writes the APK and checksum to `artifacts\download`. It does not change the desktop version or install anything on your phone.

## Signing and updates

PRs and non-main branches build `org.seaclear.pocket.preview` without repository secrets. The hosted runner uses a disposable signer. For repeatable updates, configure a dedicated **test-only** keystore on `main`. Do not reuse a Play Store or production key.

Generate the keystore outside the repository; enter passwords at the prompts:

```powershell
keytool -genkeypair -storetype JKS -keystore pocket-test.jks -alias pocket-test -keyalg RSA -keysize 3072 -validity 3650
```

Set Actions secrets `POCKET_TEST_KEYSTORE_BASE64` (base64 of the keystore bytes), `POCKET_TEST_ALIAS` (`pocket-test`), `POCKET_TEST_STORE_PASSWORD` and `POCKET_TEST_KEY_PASSWORD`. Store the keystore and passwords privately. With these configured, trusted `main` builds use `org.seaclear.pocket.test` and the workflow run number as the version code. Without a keystore, `main` builds a disposable preview instead.

An in-place Android update needs the same package ID and signer and a nondecreasing version code. The test and preview apps can coexist but do not share flags. Replacing one preview with another signed by a different key requires uninstalling the old preview, which clears its local review state.

## Device checks

Use copies of representative dive media. Include a rotated JPEG, a transparent PNG, burst timestamps at and just past five seconds, a read-only folder, unsupported HEVC/HDR, and silent and audible MP4s. Restart after flagging; deny a trash request before testing an approved one. Reopen exported copies and cancel a save partway through.

`Tests\VideoDeviceChecks.ps1 -MakeFixtures <new-folder>` generates short color-bar videos on a host with FFmpeg. With Auto RGB off, save a copy on the phone, then run the script with `-Source <fixture> -Edited <returned-copy>` to check decoded colors, timing, rotation and audio ramps. Match the switches to the fades used. Use a moving 1080p clip as well: compare parade on/off, pause and seek, check A/V sync, and record the phone model, Android version and distinct parade updates per second (target: at least five). Host checks alone cannot establish phone performance.
