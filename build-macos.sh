#!/bin/bash

# =============================================================================
# LTC Decoder - macOS Build Script
# Creates a self-contained .app bundle and optional DMG
# =============================================================================

set -e

# Configuration
APP_NAME="LTC Decoder"
BUNDLE_ID="com.tinecode.ltcdecoder"
VERSION="1.0.0"
PROJECT_DIR="$(cd "$(dirname "$0")" && pwd)"
OUTPUT_DIR="$PROJECT_DIR/dist/macos"
APP_BUNDLE="$OUTPUT_DIR/$APP_NAME.app"

# Detect architecture
ARCH=$(uname -m)
if [ "$ARCH" = "arm64" ]; then
    RUNTIME="osx-arm64"
    echo "Building for Apple Silicon (arm64)..."
elif [ "$ARCH" = "x86_64" ]; then
    RUNTIME="osx-x64"
    echo "Building for Intel (x64)..."
else
    echo "Unknown architecture: $ARCH"
    exit 1
fi

# Parse arguments
BUILD_DMG=false
UNIVERSAL=false
for arg in "$@"; do
    case $arg in
        --dmg)
            BUILD_DMG=true
            ;;
        --universal)
            UNIVERSAL=true
            ;;
        --help)
            echo "Usage: $0 [options]"
            echo ""
            echo "Options:"
            echo "  --dmg       Create a DMG installer"
            echo "  --universal Build universal binary (both arm64 and x64)"
            echo "  --help      Show this help"
            exit 0
            ;;
    esac
done

# Clean previous build
echo "Cleaning previous builds..."
rm -rf "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"

# Publish the application
echo "Publishing application..."
dotnet publish "$PROJECT_DIR/WasapiLtcDecoder.TestHarness/WasapiLtcDecoder.TestHarness.csproj" \
    -c Release \
    -r "$RUNTIME" \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=false \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -o "$OUTPUT_DIR/publish"

# If universal build requested, also build for the other architecture
if [ "$UNIVERSAL" = true ]; then
    echo "Building universal binary..."

    if [ "$ARCH" = "arm64" ]; then
        OTHER_RUNTIME="osx-x64"
    else
        OTHER_RUNTIME="osx-arm64"
    fi

    dotnet publish "$PROJECT_DIR/WasapiLtcDecoder.TestHarness/WasapiLtcDecoder.TestHarness.csproj" \
        -c Release \
        -r "$OTHER_RUNTIME" \
        --self-contained true \
        -p:PublishSingleFile=true \
        -p:PublishTrimmed=false \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -o "$OUTPUT_DIR/publish-other"

    # Create universal binary using lipo
    echo "Creating universal binary with lipo..."
    lipo -create \
        "$OUTPUT_DIR/publish/WasapiLtcDecoder.TestHarness" \
        "$OUTPUT_DIR/publish-other/WasapiLtcDecoder.TestHarness" \
        -output "$OUTPUT_DIR/publish/WasapiLtcDecoder.TestHarness.universal"

    mv "$OUTPUT_DIR/publish/WasapiLtcDecoder.TestHarness.universal" \
       "$OUTPUT_DIR/publish/WasapiLtcDecoder.TestHarness"

    rm -rf "$OUTPUT_DIR/publish-other"
fi

# Create .app bundle structure
echo "Creating app bundle..."
mkdir -p "$APP_BUNDLE/Contents/MacOS"
mkdir -p "$APP_BUNDLE/Contents/Resources"

# Copy executable
cp "$OUTPUT_DIR/publish/WasapiLtcDecoder.TestHarness" "$APP_BUNDLE/Contents/MacOS/LTCDecoder"
chmod +x "$APP_BUNDLE/Contents/MacOS/LTCDecoder"

# Copy Info.plist
cp "$PROJECT_DIR/WasapiLtcDecoder.TestHarness/macOS/Info.plist" "$APP_BUNDLE/Contents/Info.plist"

# Create a simple launcher script that opens Terminal
# (since this is a console app, it needs a terminal)
cat > "$APP_BUNDLE/Contents/MacOS/LTCDecoder-Launcher" << 'LAUNCHER'
#!/bin/bash
DIR="$(cd "$(dirname "$0")" && pwd)"
osascript -e "tell application \"Terminal\"
    activate
    do script \"'$DIR/LTCDecoder'; exit\"
end tell"
LAUNCHER
chmod +x "$APP_BUNDLE/Contents/MacOS/LTCDecoder-Launcher"

# Update Info.plist to use launcher
/usr/libexec/PlistBuddy -c "Set :CFBundleExecutable LTCDecoder-Launcher" "$APP_BUNDLE/Contents/Info.plist" 2>/dev/null || true

# Create PkgInfo
echo -n "APPL????" > "$APP_BUNDLE/Contents/PkgInfo"

# Create a simple icon (placeholder - you can replace with a real .icns file)
# For now, we'll skip the icon since creating .icns requires additional tools

# Clean up publish directory
rm -rf "$OUTPUT_DIR/publish"

echo ""
echo "✅ App bundle created: $APP_BUNDLE"
echo ""

# Create DMG if requested
if [ "$BUILD_DMG" = true ]; then
    echo "Creating DMG..."

    DMG_NAME="LTC-Decoder-${VERSION}-${ARCH}.dmg"
    DMG_PATH="$OUTPUT_DIR/$DMG_NAME"
    DMG_TEMP="$OUTPUT_DIR/dmg-temp"

    # Create temp directory for DMG contents
    mkdir -p "$DMG_TEMP"
    cp -R "$APP_BUNDLE" "$DMG_TEMP/"

    # Create symlink to Applications folder
    ln -s /Applications "$DMG_TEMP/Applications"

    # Create DMG
    hdiutil create -volname "LTC Decoder" \
        -srcfolder "$DMG_TEMP" \
        -ov -format UDZO \
        "$DMG_PATH"

    # Clean up
    rm -rf "$DMG_TEMP"

    echo ""
    echo "✅ DMG created: $DMG_PATH"
fi

echo ""
echo "=============================================="
echo "Build complete!"
echo ""
echo "To run the app:"
echo "  open \"$APP_BUNDLE\""
echo ""
echo "Or double-click '$APP_NAME.app' in Finder"
echo "=============================================="
