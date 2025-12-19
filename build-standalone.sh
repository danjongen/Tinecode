#!/bin/bash

# =============================================================================
# LTC Decoder - Standalone Build Script
# Creates a single self-contained executable (no .NET required to run)
# =============================================================================

set -e

PROJECT_DIR="$(cd "$(dirname "$0")" && pwd)"
OUTPUT_DIR="$PROJECT_DIR/dist"

# Detect OS and architecture
OS=$(uname -s)
ARCH=$(uname -m)

case "$OS" in
    Darwin)
        if [ "$ARCH" = "arm64" ]; then
            RUNTIME="osx-arm64"
            OUTPUT_NAME="ltc-decoder-macos-arm64"
        else
            RUNTIME="osx-x64"
            OUTPUT_NAME="ltc-decoder-macos-x64"
        fi
        ;;
    Linux)
        if [ "$ARCH" = "aarch64" ]; then
            RUNTIME="linux-arm64"
            OUTPUT_NAME="ltc-decoder-linux-arm64"
        else
            RUNTIME="linux-x64"
            OUTPUT_NAME="ltc-decoder-linux-x64"
        fi
        ;;
    MINGW*|MSYS*|CYGWIN*)
        RUNTIME="win-x64"
        OUTPUT_NAME="ltc-decoder-windows-x64.exe"
        ;;
    *)
        echo "Unsupported OS: $OS"
        exit 1
        ;;
esac

echo "Building for $RUNTIME..."
echo ""

# Clean and create output directory
rm -rf "$OUTPUT_DIR/$RUNTIME"
mkdir -p "$OUTPUT_DIR/$RUNTIME"

# Publish
dotnet publish "$PROJECT_DIR/WasapiLtcDecoder.TestHarness/WasapiLtcDecoder.TestHarness.csproj" \
    -c Release \
    -r "$RUNTIME" \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=false \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -o "$OUTPUT_DIR/$RUNTIME"

# Rename to friendly name
if [ "$OS" = "Darwin" ] || [ "$OS" = "Linux" ]; then
    mv "$OUTPUT_DIR/$RUNTIME/WasapiLtcDecoder.TestHarness" "$OUTPUT_DIR/$OUTPUT_NAME"
    chmod +x "$OUTPUT_DIR/$OUTPUT_NAME"
    rm -rf "$OUTPUT_DIR/$RUNTIME"
else
    mv "$OUTPUT_DIR/$RUNTIME/WasapiLtcDecoder.TestHarness.exe" "$OUTPUT_DIR/$OUTPUT_NAME"
    rm -rf "$OUTPUT_DIR/$RUNTIME"
fi

echo ""
echo "✅ Build complete!"
echo ""
echo "Output: $OUTPUT_DIR/$OUTPUT_NAME"
echo ""
echo "To run:"
echo "  $OUTPUT_DIR/$OUTPUT_NAME"
echo ""
