#!/usr/bin/env bash
# TabForge for macOS (Apple Silicon): publish osx-arm64 self-contained and wrap it as TabForge.app (+ a zip, and a dmg when hdiutil exists).
# Experimental package. Run from a checkout on Apple Silicon with the SDK from global.json.
#
# macOS 14 or newer: ONNX Runtime 1.32 (the "Audio to drum tab" engine) asks for it.
# Run on a Mac (needs the .NET 10 SDK, the Xcode command line tools; python3, sips-free: the icon comes from icon-from-ico.py). Usage:
#   Source/tools/package-mac.sh [--out <folder>] [--tfportable <folder holding libtfportable.dylib>] [--tfvst3 <folder holding libtfvst3.dylib>] [--ffmpeg <ffmpeg program>]
# The bundle is ad-hoc signed (no Apple account needed): macOS reports a downloaded app with no signature as damaged.
# A Developer ID signature and notarising need YOUR Apple Developer ID: commented placeholders in the last section, fill the variables and uncomment.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SRC="$(cd "$HERE/.." && pwd)"                        # the Source folder
ROOT="$(cd "$SRC/.." && pwd)"                        # the workspace (holds Docs/ThirdPartyDownloads)
RID="osx-arm64"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$SRC/Directory.Build.props" | head -n1)"
OUT="${TABFORGE_PACKAGE_OUT:-$SRC/dist}/mac"
SOUNDFONT="${TABFORGE_SOUNDFONT:-}"
TFPORTABLE_DIR="${TABFORGE_TFPORTABLE:-}"
TFVST3_DIR="${TABFORGE_TFVST3:-}"
FFMPEG="${TABFORGE_FFMPEG_MAC:-}"
MACOS_MIN="14.0"

while [ $# -gt 0 ]; do
  case "$1" in
    --out) OUT="$2/mac"; shift 2 ;;
    --tfportable) TFPORTABLE_DIR="$2"; shift 2 ;;
    --tfvst3) TFVST3_DIR="$2"; shift 2 ;;
    --lame) TABFORGE_LAME="$2"; shift 2 ;;
    --ffmpeg) FFMPEG="$2"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done

[ "$(uname -s)" = "Darwin" ] && [ "$(uname -m)" = "arm64" ] || { echo "Run this packager on an Apple Silicon Mac." >&2; exit 1; }
(cd "$SRC" && dotnet --version >/dev/null) || { echo "Install the macOS Arm64 .NET SDK specified in global.json." >&2; exit 1; }

# 1. A scratch copy of the sources: the portable publish restores without the locked Windows lock files and must not rewrite them.
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
if [ -z "$SOUNDFONT" ]; then
  SOUNDFONT="$ROOT/Docs/ThirdPartyDownloads/generaluser/GeneralUser-GS.sf2"
  if [ ! -f "$SOUNDFONT" ]; then
    SOUNDFONT="$WORK/GeneralUser-GS.sf2"
    curl -fsSL --retry 3 -o "$SOUNDFONT" https://github.com/mrbumpy409/GeneralUser-GS/raw/main/GeneralUser-GS.sf2
    printf '%s  %s\n' '9575028c7a1f589f5770fccc8cff2734566af40cd26ed836944e9a5152688cfe' "$SOUNDFONT" | shasum -a 256 -c -
  fi
fi
[ -f "$SOUNDFONT" ] || { echo "SoundFont not found: $SOUNDFONT" >&2; exit 1; }

mkdir -p "$WORK/Source"
(cd "$SRC" && tar --exclude=bin --exclude=obj -cf - Directory.Build.props global.json nuget.config src vendor) | tar -C "$WORK/Source" -xf -

# 2. Publish. TabForgePortableBuild picks the net10.0 target; EnableWindowsTargeting lets Contracts restore its (unused) Windows target.
PUBLISH="$WORK/publish"
(cd "$WORK/Source" && dotnet publish src/TabForge.Avalonia/TabForge.Avalonia.csproj -c Release -r "$RID" --self-contained true \
  -p:TabForgePortableBuild=true -p:EnableWindowsTargeting=true -p:RestoreLockedMode=false -p:PublishReadyToRun=false \
  -p:ContinuousIntegrationBuild=true -p:Deterministic=true -o "$PUBLISH")

# 2a. Packaging guard: the private plug-in manifest is test-only and must never reach the publish output.
private_hits="$(find "$PUBLISH" -type f -name 'manifest.private*.json' -print | sed -n '1p')"
if [ -n "$private_hits" ]; then
  echo "ERROR: the private plug-in manifest is in the publish output; refusing to package: $private_hits" >&2
  exit 1
fi

# 2b. libtfportable (miniaudio audio + RtMidi MIDI, native/tfportable) built with CMake for this OS, unless a built one is given with --tfportable.
if [ -z "$TFPORTABLE_DIR" ]; then
  command -v cmake >/dev/null 2>&1 || { echo "cmake not found: install it or pass --tfportable" >&2; exit 1; }
  cmake -S "$SRC/native/tfportable" -B "$WORK/tfportable-build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=$MACOS_MIN
  cmake --build "$WORK/tfportable-build" --config Release
  TFPORTABLE_DIR="$WORK/tfportable"
  cmake --install "$WORK/tfportable-build" --config Release --prefix "$TFPORTABLE_DIR"
fi
TFPORTABLE_LIB="$TFPORTABLE_DIR/libtfportable.dylib"
if [ ! -f "$TFPORTABLE_LIB" ] || ! lipo "$TFPORTABLE_LIB" -verify_arch arm64; then
  echo "Missing arm64 audio/MIDI library: $TFPORTABLE_LIB" >&2
  exit 1
fi
lipo "$PUBLISH/TabForge" -verify_arch arm64

# 2b2. libtfvst3 (VST3 host helper, native/tfvst3/posix, module_mac.mm). It ships in the bundle, but the app keeps VST3 switched off on macOS
#      until it has been tried on a real Mac (TABFORGE_MAC_VST3=1 switches it on for that trial). Needs git (pinned SDK fetch) unless TABFORGE_VST3SDK is set.
#      Best effort while VST3 is off on macOS: the helper has never been built on a Mac, so a failed build only warns and the package
#      ships without it (TABFORGE_REQUIRE_TFVST3=1 makes a failure fatal, for the trial).
TFVST3_LIB=""
tfvst3_skip() { if [ "${TABFORGE_REQUIRE_TFVST3:-}" = 1 ]; then echo "ERROR: $1" >&2; exit 1; fi; echo "warning: $1; the package ships without the VST3 helper" >&2; }
if [ -z "$TFVST3_DIR" ]; then
  if ! command -v cmake >/dev/null 2>&1; then tfvst3_skip "cmake not found (install it or pass --tfvst3)"
  elif cmake -S "$SRC/native/tfvst3/posix" -B "$WORK/tfvst3-build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=$MACOS_MIN       ${TABFORGE_VST3SDK:+-DVST3SDK_DIR="$TABFORGE_VST3SDK"} && cmake --build "$WORK/tfvst3-build" --config Release; then
    TFVST3_DIR="$(dirname "$(find "$WORK/tfvst3-build" -name 'libtfvst3.dylib' | head -n1)")"
  else tfvst3_skip "the VST3 helper did not build"
  fi
fi
if [ -n "$TFVST3_DIR" ]; then
  TFVST3_LIB="$TFVST3_DIR/libtfvst3.dylib"
  VST3_SYMS="$(nm -gU "$TFVST3_LIB" 2>/dev/null || true)"   # not piped into grep -q: with pipefail an early grep exit would SIGPIPE nm
  if [ ! -f "$TFVST3_LIB" ] || ! lipo "$TFVST3_LIB" -verify_arch arm64; then tfvst3_skip "missing arm64 VST3 helper library: $TFVST3_LIB"; TFVST3_LIB=""
  else case "$VST3_SYMS" in *_tfv3_create*) ;; *) tfvst3_skip "libtfvst3.dylib does not export tfv3_create"; TFVST3_LIB="" ;; esac
  fi
fi

# 2c. libmp3lame (LAME, LGPL-2.1+): a separate, replaceable shared library next to the program, never linked in. Give it with --lame <file> or TABFORGE_LAME,
#     else the system copy is used (brew install lame). Its licence text is in THIRD_PARTY.md; the source is at https://lame.sourceforge.io/.
LAME="${TABFORGE_LAME:-}"
if [ -z "$LAME" ]; then
  for c in /opt/homebrew/lib/libmp3lame.0.dylib /opt/homebrew/lib/libmp3lame.dylib /usr/local/lib/libmp3lame.0.dylib; do [ -f "$c" ] && LAME="$c" && break; done
fi

# 2d. ffmpeg for video export, Record video and WMA files: a separate program next to TabForge (FfmpegLocator), built here from the official source release with only
#     the parts TabForge uses. LGPL (nothing GPL or nonfree is switched on); H.264 comes from Apple's VideoToolbox. --ffmpeg <program> uses a built one instead.
FFMPEG_VERSION="8.1.4"
FFMPEG_SHA256="8155bdaf6640bfcec206d543a152832d1737a225eb64edf7d9e4f912f0f04bac"
FFMPEG_CONFIG=(--arch=arm64 --cc=clang --disable-autodetect --disable-everything --disable-doc --disable-debug --disable-network --disable-ffplay --disable-ffprobe
  --enable-videotoolbox --enable-protocol=file,pipe
  --enable-demuxer=rawvideo,pcm_f32le,mov,asf,flac,mp3,ogg,wav --enable-muxer=mp4,ipod,wav,flac,asf
  --enable-decoder=rawvideo,pcm_f32le,pcm_s16le,aac,alac,flac,mp3float,vorbis,opus,wmav1,wmav2,wmapro,wmalossless
  --enable-encoder=h264_videotoolbox,aac,flac,wmav2,pcm_f32le --enable-parser=h264,aac,flac,mpegaudio,vorbis,opus
  --enable-bsf=extract_extradata,h264_metadata,aac_adtstoasc --enable-filter=scale,format,null,aresample,aformat,anull)
if [ -z "$FFMPEG" ]; then
  curl -fsSL --retry 3 -o "$WORK/ffmpeg.tar.xz" "https://ffmpeg.org/releases/ffmpeg-$FFMPEG_VERSION.tar.xz"
  printf '%s  %s\n' "$FFMPEG_SHA256" "$WORK/ffmpeg.tar.xz" | shasum -a 256 -c -
  tar -xf "$WORK/ffmpeg.tar.xz" -C "$WORK"
  (cd "$WORK/ffmpeg-$FFMPEG_VERSION" && ./configure "${FFMPEG_CONFIG[@]}" --extra-cflags="-mmacosx-version-min=$MACOS_MIN" --extra-ldflags="-mmacosx-version-min=$MACOS_MIN" >"$WORK/ffmpeg-configure.log" \
    || { tail -40 "$WORK/ffmpeg-configure.log" ffbuild/config.log >&2; exit 1; }
   make -j"$(sysctl -n hw.ncpu)" ffmpeg >"$WORK/ffmpeg-make.log" 2>&1 || { tail -40 "$WORK/ffmpeg-make.log" >&2; exit 1; })
  FFMPEG="$WORK/ffmpeg-$FFMPEG_VERSION/ffmpeg"
fi
lipo "$FFMPEG" -verify_arch arm64
if "$FFMPEG" -hide_banner -buildconf 2>&1 | grep -E -- '--enable-(gpl|nonfree)'; then echo "Refusing a GPL/nonfree FFmpeg build" >&2; exit 1; fi

# 3. The bundle.
APP="$OUT/TabForge.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH/." "$APP/Contents/MacOS/"
mkdir -p "$APP/Contents/MacOS/SoundFonts"
cp "$SOUNDFONT" "$APP/Contents/MacOS/SoundFonts/GeneralUser-GS.sf2"          # GmBank.DefaultBundledPath = <program folder>/SoundFonts/GeneralUser-GS.sf2
cp "$SRC/src/TabForge.Avalonia/licenses/GeneralUser-GS_LICENSE.txt" "$APP/Contents/MacOS/SoundFonts/GeneralUser-GS-LICENSE.txt"
cp "$TFPORTABLE_LIB" "$APP/Contents/MacOS/"
if [ -n "$TFVST3_LIB" ]; then cp "$TFVST3_LIB" "$APP/Contents/MacOS/"; fi       # Vst3Plugin loads it from the program folder (off on macOS for now)
if [ -n "$LAME" ]; then cp "$LAME" "$APP/Contents/MacOS/libmp3lame.0.dylib"; else echo "warning: libmp3lame not found (brew install lame or --lame); MP3 export is off" >&2; fi
cp "$FFMPEG" "$APP/Contents/MacOS/ffmpeg"
strip -x "$APP/Contents/MacOS/ffmpeg" 2>/dev/null || true
mkdir -p "$APP/Contents/MacOS/ThirdParty/ffmpeg"
if [ -d "$WORK/ffmpeg-$FFMPEG_VERSION" ]; then
  cp "$WORK/ffmpeg-$FFMPEG_VERSION/COPYING.LGPLv2.1" "$WORK/ffmpeg-$FFMPEG_VERSION/LICENSE.md" "$APP/Contents/MacOS/ThirdParty/ffmpeg/"
fi
printf '%s\n' "ffmpeg $FFMPEG_VERSION is shipped as the separate program 'ffmpeg' next to TabForge; TabForge only runs it as a process." \
  "Built unmodified from https://ffmpeg.org/releases/ffmpeg-$FFMPEG_VERSION.tar.xz (SHA-256 $FFMPEG_SHA256) by tools/package-mac.sh with:" \
  "./configure ${FFMPEG_CONFIG[*]}" \
  "Licence: LGPL-2.1-or-later; the text is COPYING.LGPLv2.1 beside this file." \
  "Written offer: for at least three years from this release, TabForge will give any third party, on request, a complete" \
  "machine-readable copy of the corresponding FFmpeg source, for no more than the cost of physically performing the distribution." \
  "Ask through https://github.com/cobhc95/TabForge/issues." \
  "Replace 'ffmpeg' with your own build, or set TABFORGE_FFMPEG, to use another one." > "$APP/Contents/MacOS/ThirdParty/ffmpeg/README.txt"
chmod +x "$APP/Contents/MacOS/TabForge" "$APP/Contents/MacOS/ffmpeg"
for f in libonnxruntime.dylib Models/drums-separator.onnx.br Models/drums-onsets.onnx Models/THIRD-PARTY.txt licenses/MIT_OnnxRuntime.txt licenses/THIRD-PARTY-NOTICES_OnnxRuntime.txt licenses/MIT_HT-Demucs.txt; do
  [ -f "$APP/Contents/MacOS/$f" ] || { echo "ERROR: $f is missing from the package" >&2; exit 1; }
done
# Homebrew's libmp3lame is read-only (0444) and cp keeps that: codesign could not rewrite it, and a user's `xattr -cr` failed with Permission denied.
chmod -R u+w "$APP"
python3 -I "$HERE/icon-from-ico.py" "$SRC/src/TabForge.Avalonia/Assets/TabForge.ico" --png "$WORK/icon.png" --icns "$APP/Contents/Resources/TabForge.icns"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleName</key><string>TabForge</string>
  <key>CFBundleDisplayName</key><string>TabForge</string>
  <key>CFBundleIdentifier</key><string>com.tabforge.app</string>
  <key>CFBundleExecutable</key><string>TabForge</string>
  <key>CFBundleIconFile</key><string>TabForge</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>@VERSION@</string>
  <key>CFBundleVersion</key><string>@VERSION@</string>
  <key>LSMinimumSystemVersion</key><string>@MACOS_MIN@</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.music</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>TabForge records audio from your instrument or microphone when you arm an audio track.</string>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key><string>TabForge project</string>
      <key>CFBundleTypeRole</key><string>Editor</string>
      <key>LSHandlerRank</key><string>Owner</string>
      <key>LSItemContentTypes</key><array><string>com.tabforge.tforge</string></array>
      <key>CFBundleTypeExtensions</key>
      <array><string>tforge</string></array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key><string>Guitar Pro or TuxGuitar score</string>
      <key>CFBundleTypeRole</key><string>Editor</string>
      <key>LSHandlerRank</key><string>Alternate</string>
      <key>CFBundleTypeExtensions</key>
      <array><string>gp</string><string>gp3</string><string>gp4</string><string>gp5</string><string>gpx</string><string>tg</string></array>
    </dict>
  </array>
  <key>UTExportedTypeDeclarations</key>
  <array>
    <dict>
      <key>UTTypeIdentifier</key><string>com.tabforge.tforge</string>
      <key>UTTypeDescription</key><string>TabForge project</string>
      <key>UTTypeConformsTo</key><array><string>public.data</string><string>public.content</string></array>
      <key>UTTypeIconFile</key><string>TabForge</string>
      <key>UTTypeTagSpecification</key>
      <dict>
        <key>public.filename-extension</key><array><string>tforge</string></array>
      </dict>
    </dict>
  </array>
</dict>
</plist>
PLIST
sed -i.bak -e "s/@VERSION@/$VERSION/g" -e "s/@MACOS_MIN@/$MACOS_MIN/g" "$APP/Contents/Info.plist" && rm -f "$APP/Contents/Info.plist.bak"
plutil -lint "$APP/Contents/Info.plist"
# The packaged program itself: a song is read, the drum models run on the shipped ONNX Runtime, compressed audio opens and a video is written with the shipped ffmpeg.
if ! "$APP/Contents/MacOS/TabForge" --selftest "$OUT/selftest.log" --areas guitarpro,engine \
    --only TestSyntheticGuitarProFixture,TestDrumSeparatorLoads,TestNetworksLoad,TestCompressedAudioReads,TestVideoFileWrites; then
  cat "$OUT/selftest.log" >&2 || true
  echo "ERROR: the packaged program failed its self-test" >&2; exit 1
fi
grep -E 'PASS|SKIP|self-test:' "$OUT/selftest.log"

# Hardened-runtime entitlements: microphone / audio input, and loading plug-ins signed by other developers (VST3, CLAP) without library validation.
cat > "$OUT/TabForge.entitlements" <<'ENT'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>com.apple.security.device.audio-input</key><true/>
  <key>com.apple.security.cs.disable-library-validation</key><true/>
  <key>com.apple.security.cs.allow-jit</key><true/>
  <key>com.apple.security.cs.allow-unsigned-executable-memory</key><true/>
</dict>
</plist>
ENT

# 4. Ad-hoc signature (free, no identity): every file of the program folder first, then the bundle, so the seal covers what is inside.
#    Without any signature Apple Silicon calls a downloaded copy "damaged"; with this one Gatekeeper asks instead, and Open Anyway works.
#    No hardened runtime here: that belongs with the Developer ID signature below.
#    The main executable is left to the bundle step: signed on its own it seals the bundle and fails on any file not yet signed.
adhoc_sign() {
  find "$APP/Contents/MacOS" -type f ! -path "$APP/Contents/MacOS/TabForge" -print0 | while IFS= read -r -d '' f; do codesign --force --sign - --timestamp=none "$f" || exit 1; done || return 1
  codesign --force --sign - --timestamp=none "$APP" && codesign --verify --deep --strict "$APP"
}
SIGNED="ad-hoc signed: Gatekeeper asks before the first launch until the Developer ID section is filled in"
# A failed signature must not cost the release its Mac package: say so loudly and ship it as before.
if ! adhoc_sign; then SIGNED="NOT SIGNED: macOS will call a downloaded copy damaged"; echo "::warning::ad-hoc signing failed; the macOS package is unsigned" >&2; fi

# 5. Developer ID signing and notarising replace the ad-hoc signature. They need an Apple Developer ID (about 99 USD a year) that only the owner has: placeholders, not run.
#    export DEVELOPER_ID="Developer ID Application: Your Name (TEAMID)"
#    export NOTARY_PROFILE="tabforge-notary"      # created once with: xcrun notarytool store-credentials tabforge-notary --apple-id you@example.com --team-id TEAMID
#
#    codesign --force --deep --options runtime --timestamp --entitlements "$OUT/TabForge.entitlements" --sign "$DEVELOPER_ID" "$APP"
#    codesign --verify --deep --strict --verbose=2 "$APP"
#    ditto -c -k --keepParent "$APP" "$OUT/TabForge-notarize.zip"
#    xcrun notarytool submit "$OUT/TabForge-notarize.zip" --keychain-profile "$NOTARY_PROFILE" --wait
#    xcrun stapler staple "$APP"
#    spctl --assess --type execute --verbose "$APP"

ditto -c -k --keepParent "$APP" "$OUT/TabForge-$VERSION-$RID.zip"
if command -v hdiutil >/dev/null 2>&1; then
  # The disk image shows the app beside an Applications link, so "drag TabForge into Applications" works in the window that opens.
  DMGROOT="$WORK/dmg"
  mkdir -p "$DMGROOT" && ditto "$APP" "$DMGROOT/TabForge.app" && ln -s /Applications "$DMGROOT/Applications"
  # hdiutil sometimes answers "Resource busy" on a fresh CI machine: try again after a pause.
  made=0
  for try in 1 2 3 4 5; do
    if hdiutil create -volname "TabForge $VERSION" -srcfolder "$DMGROOT" -ov -format UDZO "$OUT/TabForge-$VERSION-$RID.dmg" >/dev/null; then made=1; break; fi
    echo "hdiutil create failed (try $try of 5); trying again" >&2; sleep $((try * 5))
  done
  [ "$made" = 1 ] || { echo "error: hdiutil could not create the disk image" >&2; exit 1; }
  #   codesign --force --sign "$DEVELOPER_ID" "$OUT/TabForge-$VERSION-$RID.dmg" && xcrun notarytool submit "$OUT/TabForge-$VERSION-$RID.dmg" --keychain-profile "$NOTARY_PROFILE" --wait && xcrun stapler staple "$OUT/TabForge-$VERSION-$RID.dmg"
fi
echo "done: $OUT ($SIGNED)"
