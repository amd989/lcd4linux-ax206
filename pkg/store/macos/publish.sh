#!/usr/bin/env bash
# Builds a signed .pkg of the theme editor for the Mac App Store: Apple silicon, sandboxed.
# Upload it with Transporter, or let the release workflow do it (pkg/store/README.md).
#
# Needs, in the keychain:
#   - "Apple Distribution" (signs the app)
#   - "3rd Party Mac Developer Installer" (signs the .pkg)
# and a Mac App Store provisioning profile for md.alejandro.ax206-theme-editor named "$PROFILE".
#
# Usage: pkg/store/macos/publish.sh [BUILD]          build number; each upload needs a higher one
#        pkg/store/macos/publish.sh --sandbox-test   the same app signed ad hoc under another bundle
#                                                    id, to run in the sandbox here without a profile
#   DISPLAY_VERSION=1.2.3   overrides the version from the latest v* tag
#   PROFILE=...             profile name (default "AX206 Theme Editor Mac App Store")
#
# Output: ThemeEditor/bin/macos/AX206ThemeEditor-<version>.pkg
#
# Layout: the editor is published as one single-file executable plus the native libraries it
# loads (Avalonia, Skia, HarfBuzz), all in Contents/MacOS, which may only hold code. The bundled
# fonts and the themes listed in samples.txt go to Contents/Resources/Samples, where
# SampleLibrary looks for them.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../../.." && pwd)
name="AX206 Theme Editor"
bundle_id=md.alejandro.ax206-theme-editor
executable=ThemeEditor
stage=$(mktemp -d)   # on the system disk: productbuild crashes writing to an exFAT volume
trap 'rm -rf "${stage:?}"' EXIT
app="$stage/$name.app"

test_build=false
if [[ ${1:-} == "--sandbox-test" ]]; then test_build=true; shift; fi

dist=$root/ThemeEditor/bin/macos
version=${DISPLAY_VERSION:-}
if [[ -z $version ]]; then
  version=$(git -C "$root" describe --tags --match 'v*' --abbrev=0 2>/dev/null | sed -E 's/^v//; s/-.*//' || true)
fi
version=${version:-0.0.0}
build=${1:-$(date +%y%m%d).$((10#$(date +%H%M)))}
profile_name=${PROFILE:-AX206 Theme Editor Mac App Store}

if $test_build; then
  key=-
else
  # Check everything before the long build.
  key=$(security find-identity -v -p codesigning | grep -o '"Apple Distribution: [^"]*"' | head -1 | tr -d '"' || true)
  installer=$(security find-identity -v | grep -o '"3rd Party Mac Developer Installer: [^"]*"' | head -1 | tr -d '"' || true)
  if [[ -z $key ]]; then
    echo "No Apple Distribution certificate in the keychain (Xcode > Settings > Accounts > Manage Certificates)." >&2
    exit 1
  fi
  if [[ -z $installer ]]; then
    echo "No \"3rd Party Mac Developer Installer\" certificate in the keychain (Manage Certificates > + > Mac Installer Distribution)." >&2
    exit 1
  fi

  profile=
  for file in "$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles/"*.provisionprofile \
              "$HOME/Library/MobileDevice/Provisioning Profiles/"*.provisionprofile; do
    [[ -f $file ]] || continue
    security cms -D -i "$file" > "$stage/profile.plist" 2>/dev/null || continue
    if [[ $(plutil -extract Name raw -o - "$stage/profile.plist") == "$profile_name" ]]; then
      profile=$file
      break
    fi
  done
  if [[ -z $profile ]]; then
    echo "No provisioning profile named \"$profile_name\" (see pkg/store/README.md, Mac App Store setup)." >&2
    exit 1
  fi

  app_id=$(/usr/libexec/PlistBuddy -c "Print :Entitlements:com.apple.application-identifier" "$stage/profile.plist")
  team=$(plutil -extract TeamIdentifier.0 raw -o - "$stage/profile.plist")
  if [[ $app_id != "$team.$bundle_id" ]]; then
    echo "Profile \"$profile_name\" is for $app_id, not $bundle_id." >&2
    exit 1
  fi
fi

echo "Publishing $name $version ($build) for Apple silicon"
dotnet publish "$root/ThemeEditor/ThemeEditor.csproj" \
  -c Release -r osx-arm64 --self-contained true -o "$stage/publish" \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:DebugType=None -p:DebugSymbols=false -p:Version="$version" \
  --nologo -v quiet -clp:ErrorsOnly

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$dist"
if [[ ! -d $stage/publish/Samples/themes ]]; then
  echo "The build has no Samples/themes; New from sample would have nothing to offer." >&2
  exit 1
fi
mv "$stage/publish/Samples" "$app/Contents/Resources/Samples"

# Only the themes in samples.txt go to the Mac App Store: most of themes/ are other people's
# GPL-3.0 designs (pkg/store/README.md, Notes). The fonts all stay; they are OFL or Apache.
samples=$app/Contents/Resources/Samples/themes
keep=" "
while IFS= read -r line || [[ -n $line ]]; do
  line=${line%%#*}
  line=${line//[[:space:]]/}
  [[ -z $line ]] && continue
  if [[ ! -d $samples/$line ]]; then
    echo "samples.txt lists $line, which is not in themes/." >&2
    exit 1
  fi
  keep="$keep$line "
done < "$here/samples.txt"
if [[ $keep == " " ]]; then
  echo "samples.txt lists no themes; New from sample would have nothing to offer." >&2
  exit 1
fi
for dir in "$samples"/*/; do
  theme=$(basename "$dir")
  [[ $keep == *" $theme "* ]] || rm -rf "${dir:?}"
done
find "$stage/publish" -maxdepth 1 -type f -exec cp {} "$app/Contents/MacOS/" \;
if [[ -n $(find "$stage/publish" -mindepth 1 -type d) ]]; then
  echo "Unexpected folders in the publish output:" >&2
  find "$stage/publish" -mindepth 1 -type d >&2
  exit 1
fi
# Contents/MacOS may only hold code: anything else there breaks the signature.
for file in "$app/Contents/MacOS"/*; do
  if [[ $(file -b "$file") != Mach-O* ]]; then
    echo "Not code, can't go in Contents/MacOS: $(basename "$file")" >&2
    exit 1
  fi
done

echo "Assembling the bundle"
plist=$app/Contents/Info.plist
cp "$here/Info.plist" "$plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" -c "Set :CFBundleVersion $build" "$plist"
cp "$here/PrivacyInfo.xcprivacy" "$app/Contents/Resources/"

# AppIcon.icns from the 1024 px icon (pkg/store/branding/make-icons.py draws it).
iconset="$stage/AppIcon.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$root/pkg/store/branding/icon-1024.png" --out "$iconset/icon_${size}x${size}.png" > /dev/null
  double=$((size * 2))
  sips -z "$double" "$double" "$root/pkg/store/branding/icon-1024.png" --out "$iconset/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/AppIcon.icns"

# What Xcode would add: App Store Connect checks which SDK and Xcode built the app.
sdk=$(xcrun --sdk macosx --show-sdk-version)
sdk_build=$(xcrun --sdk macosx --show-sdk-build-version)
xcode_build=$(xcodebuild -version | awk '/Build version/ {print $3}')
# 27.2 -> 2720, 26.4.1 -> 2641
xcode=$(xcodebuild -version | awk '/^Xcode/ {split($2, v, "."); printf "%02d%d%d", v[1], v[2], v[3]}')
for entry in "BuildMachineOSBuild=$(sw_vers -buildVersion)" DTCompiler=com.apple.compilers.llvm.clang.1_0 \
             "DTPlatformBuild=$sdk_build" DTPlatformName=macosx "DTPlatformVersion=$sdk" \
             "DTSDKBuild=$sdk_build" "DTSDKName=macosx$sdk" "DTXcode=$xcode" "DTXcodeBuild=$xcode_build"; do
  plutil -insert "${entry%%=*}" -string "${entry#*=}" "$plist"
done

cp "$here/App.entitlements" "$stage/app.entitlements"
if $test_build; then
  bundle_id=$bundle_id.sandbox-test
  plutil -replace CFBundleIdentifier -string "$bundle_id" "$plist"
else
  /usr/libexec/PlistBuddy -c "Add :com.apple.application-identifier string $app_id" \
    -c "Add :com.apple.developer.team-identifier string $team" "$stage/app.entitlements"
  cp "$profile" "$app/Contents/embedded.provisionprofile"
fi
xattr -cr "$app"   # App Store Connect refuses quarantined files (a downloaded profile is one)
chmod -R u+rw,go+r "$app"

# Some native libraries come universal (Avalonia's ships x86_64 + arm64). This build is for
# Apple silicon only, so keep just the arm64 slice.
for library in "$app/Contents/MacOS"/*.dylib; do
  if [[ $(lipo -archs "$library") != "arm64" ]]; then
    lipo "$library" -thin arm64 -output "$library.arm64"
    mv "$library.arm64" "$library"
  fi
done

echo "Signing"
# The libraries first, then the app, whose signature seals them.
for library in "$app/Contents/MacOS"/*.dylib; do
  codesign --force --sign "$key" "$library"
done
codesign --force --sign "$key" --entitlements "$stage/app.entitlements" "$app"

echo "Checking the app"
codesign --verify --deep --strict "$app"
for binary in "$app/Contents/MacOS"/*; do
  if [[ $(lipo -archs "$binary") != "arm64" ]]; then
    echo "Not arm64 only: $(basename "$binary") ($(lipo -archs "$binary"))" >&2
    exit 1
  fi
done
entitlements=$(codesign -d --entitlements - --xml "$app" 2>/dev/null)
if [[ $entitlements != *com.apple.security.app-sandbox* ]]; then
  echo "The app is not sandboxed." >&2
  exit 1
fi

if $test_build; then
  out=$(mktemp -d)/app   # not cleaned up: it is the result
  ditto "$app" "$out/$name.app"
  echo "Built: $out/$name.app"
  echo "Run it with: open \"$out/$name.app\""
  exit 0
fi

pkg=$dist/AX206ThemeEditor-$version.pkg
productbuild --component "$app" /Applications --sign "$installer" "$stage/app.pkg"
pkgutil --check-signature "$stage/app.pkg" > /dev/null
cp -X "$stage/app.pkg" "$pkg"
echo "Done: $pkg (build $build)"
