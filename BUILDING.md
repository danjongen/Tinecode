# Building & Packaging LTC Decoder

## Quick Build (Standalone Executable)

The simplest way to create a distributable file:

```bash
# On macOS
./build-standalone.sh

# Output: dist/ltc-decoder-macos-arm64  (or ltc-decoder-macos-x64 for Intel)
```

This creates a **single executable file** (~50MB) that includes everything needed to run - no .NET installation required on the target machine.

### To distribute:
1. Copy the `ltc-decoder-macos-*` file to another Mac
2. Make it executable: `chmod +x ltc-decoder-macos-arm64`
3. Run it: `./ltc-decoder-macos-arm64`

---

## macOS App Bundle (.app)

For a more "Mac-like" experience with a double-clickable app:

```bash
# Build the .app bundle
./build-macos.sh

# Output: dist/macos/LTC Decoder.app
```

### To distribute:
1. Zip the `LTC Decoder.app` folder
2. Share the zip file
3. Recipients unzip and drag to Applications folder

---

## macOS DMG Installer

For the most professional distribution:

```bash
# Build .app AND create DMG
./build-macos.sh --dmg

# Output: dist/macos/LTC-Decoder-1.0.0-arm64.dmg
```

### The DMG includes:
- LTC Decoder.app
- Shortcut to Applications folder (for easy drag-and-drop install)

---

## Universal Binary (Intel + Apple Silicon)

To support both old and new Macs with a single file:

```bash
# Build universal .app bundle
./build-macos.sh --universal

# Or universal .app + DMG
./build-macos.sh --universal --dmg
```

**Note:** Universal builds must be done on a Mac (requires `lipo` tool).

---

## Windows Build

On Windows, use the standalone script:

```powershell
# In PowerShell
dotnet publish WasapiLtcDecoder.TestHarness/WasapiLtcDecoder.TestHarness.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -o dist/windows
```

Output: `dist/windows/WasapiLtcDecoder.TestHarness.exe`

---

## Build Requirements

To **build** the packages, you need:
- .NET 8 SDK installed
- macOS 12+ (for macOS builds)
- Windows 10+ (for Windows builds)

To **run** the packaged app, targets need:
- Nothing! It's self-contained.

---

## File Sizes

Approximate sizes for self-contained builds:

| Platform | Size |
|----------|------|
| macOS arm64 | ~50 MB |
| macOS x64 | ~55 MB |
| macOS universal | ~100 MB |
| Windows x64 | ~55 MB |

The files are large because they include the entire .NET runtime. This is the trade-off for "just works" distribution.

---

## Code Signing (Optional)

For distribution outside of direct sharing, you may want to code sign:

### macOS
```bash
# Sign the app (requires Apple Developer account)
codesign --force --deep --sign "Developer ID Application: Your Name" "dist/macos/LTC Decoder.app"

# Notarize for Gatekeeper (required for public distribution)
xcrun notarytool submit "dist/macos/LTC-Decoder-1.0.0-arm64.dmg" --apple-id "you@email.com" --team-id "TEAMID" --password "app-specific-password"
```

### Windows
```powershell
# Sign with signtool (requires code signing certificate)
signtool sign /f certificate.pfx /p password /t http://timestamp.digicert.com dist\windows\WasapiLtcDecoder.TestHarness.exe
```

Without signing:
- **macOS**: Users will need to right-click → Open → Open to bypass Gatekeeper
- **Windows**: Users will see SmartScreen warning, click "More info" → "Run anyway"
