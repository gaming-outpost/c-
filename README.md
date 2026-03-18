# WORLDVIEW — Desktop Edition

A standalone Avalonia desktop application for monitoring Texas traffic cameras, beach cams, border crossing feeds, and live streams. Built with LibVLCSharp for native video playback and Leaflet for map visualization.

## Architecture

```
CoastalCommandCenter/
├── CoastalCommandCenter.sln
├── CoastalCommandCenter.csproj
├── Program.cs                          # Entry point (configures WebView + VLC)
├── App.axaml / App.axaml.cs            # Dark tactical theme + service initialization
├── src/
│   ├── Models/CameraModels.cs          # Camera, LiveFeed, RadioFeed POCOs
│   ├── ViewModels/MainViewModel.cs     # Core MVVM logic (cycling, selection, etc.)
│   ├── Views/
│   │   ├── MainWindow.axaml            # Three-panel layout (matches web app)
│   │   └── MainWindow.axaml.cs         # VLC player management, WebView map, dragging
│   ├── Services/
│   │   ├── DataService.cs              # Loads camera data from JSON files
│   │   ├── VlcPlayerService.cs         # LibVLC lifecycle management
│   │   └── YtDlpService.cs             # YouTube → direct URL extraction via yt-dlp
│   └── Assets/                         # Embedded resources (map HTML, etc.)
└── Data/                               # JSON camera databases (editable!)
    ├── traffic-cameras.json            # Houston Transtar + TxDOT cameras
    ├── hls-cameras.json                # HLS live cameras (left panel)
    ├── live-feeds.json                 # Right panel feeds (YouTube + HLS)
    └── radio-feeds.json                # Police scanner feeds
```

## Key Improvements Over Web Version

| Feature | Web App | Desktop App |
|---------|---------|-------------|
| HLS Playback | Requires Node.js proxy (server.js) | **VLC handles natively — no proxy!** |
| YouTube Streams | Browser iframe embed | **yt-dlp extracts → VLC plays directly** |
| CORS Issues | Constant headache | **Not a thing in desktop apps** |
| Offline Map Tiles | No | Possible with tile caching |
| Performance | Limited by browser tab memory | **Native GPU-accelerated rendering** |
| Multi-stream | Browser struggles with 6+ | **VLC handles dozens efficiently** |

## Prerequisites (CachyOS)

Everything installs cleanly from the official repos and AUR. One command gets you most of the way there.

### All-in-one install

```bash
# Core dependencies (official repos)
sudo pacman -S dotnet-sdk vlc webkit2gtk-4.1 yt-dlp

# Fonts for exact UI match (AUR)
paru -S ttf-ibm-plex ttf-rajdhani
```

That's it. Breakdown below if you want to cherry-pick.

### 1. .NET 8 SDK

```bash
sudo pacman -S dotnet-sdk
```

CachyOS ships the current .NET SDK in the official repos. Verify with:

```bash
dotnet --version
```

If you need a specific version or want to manage multiple SDKs side-by-side:

```bash
# Via the official install script
wget https://dot.net/v1/dotnet-install.sh -O dotnet-install.sh
chmod +x dotnet-install.sh
./dotnet-install.sh --channel 8.0
```

### 2. VLC

```bash
sudo pacman -S vlc
```

This pulls in `libvlc` as a dependency. The `VideoLAN.LibVLC.Linux.X64` NuGet package also bundles its own libvlc, but having the system package ensures codec availability.

### 3. WebKitGTK (for the Leaflet map WebView)

```bash
sudo pacman -S webkit2gtk-4.1
```

This provides the shared libraries that `Avalonia.WebView.Linux` links against. If you're on an older base that only has 4.0:

```bash
sudo pacman -S webkit2gtk
```

### 4. yt-dlp (for YouTube live stream extraction)

```bash
sudo pacman -S yt-dlp
```

Available directly in the official repos on CachyOS. Stays current via pacman updates. You can also install via pip if you prefer:

```bash
pip install --user yt-dlp
```

### 5. Fonts (optional, for exact UI match)

```bash
# IBM Plex Mono (AUR)
paru -S ttf-ibm-plex

# Rajdhani (AUR)
paru -S ttf-rajdhani
```

Or manually: download from Google Fonts and drop into `~/.local/share/fonts/`, then run `fc-cache -fv`.

## Build & Run

```bash
cd CoastalCommandCenter

# Restore NuGet packages
dotnet restore

# Build
dotnet build

# Run
dotnet run
```

For a release build:

```bash
dotnet publish -c Release -r linux-x64 --self-contained
# Output: bin/Release/net8.0/linux-x64/publish/
```

For an optimized CachyOS release (trimmed, single file):

```bash
dotnet publish -c Release -r linux-x64 --self-contained \
  -p:PublishSingleFile=true \
  -p:PublishTrimmed=true \
  -p:TrimMode=partial
# Single binary in bin/Release/net8.0/linux-x64/publish/
```

## Adding Cameras

All camera data lives in editable JSON files under `Data/`. The app reads these at startup — no recompile needed, just edit and restart.

### traffic-cameras.json — Houston Transtar & TxDOT

```json
{
    "id": 100,
    "name": "IH-45 N @ Tidwell",
    "location": "Houston North",
    "lat": 29.8339,
    "lng": -95.3626,
    "camId": 166,
    "type": "transtar"
}
```

### hls-cameras.json — Left Panel HLS Live Streams

```json
{
    "id": 1,
    "name": "28th and Seawall",
    "location": "Galveston",
    "lat": 29.284,
    "lng": -94.805,
    "hlsUrl": "https://...ozolio.com/.../playlist.m3u8"
}
```

### live-feeds.json — Right Panel (YouTube + HLS)

```json
{
    "id": "yt-galv-seawall",
    "name": "Galveston Seawall",
    "type": "youtube",
    "url": "https://www.youtube-nocookie.com/embed/HkHhXsWci7Q",
    "lat": 29.2849,
    "lng": -94.7970
}
```

## Keyboard Shortcuts (Planned)

| Key | Action |
|-----|--------|
| `Space` | Play/Pause current stream |
| `M` | Mute/Unmute |
| `C` | Toggle camera cycling |
| `L` | Toggle live feed mode |
| `Escape` | Close overlay |
| `F` | Fullscreen current stream |

## Troubleshooting

**"WebView not available" / map shows fallback text**
- Verify WebKitGTK is installed: `pacman -Qs webkit2gtk`
- If only `webkit2gtk` (4.0) is available and not `webkit2gtk-4.1`, the Avalonia WebView package may need the 4.0 variant — check `Avalonia.WebView.Linux` release notes
- The app still works without the map; it just shows a placeholder

**"yt-dlp not found" / YouTube feeds show "yt-dlp failed"**
- Check: `which yt-dlp` and `yt-dlp --version`
- Install: `sudo pacman -S yt-dlp`
- All HLS feeds work fine without yt-dlp — only YouTube streams need it

**VLC errors or no video output**
- Verify: `pacman -Qs vlc` shows both `vlc` and `libvlc` installed
- Check VA-API/VDPAU hardware acceleration: `vainfo` or `vdpauinfo`
- CachyOS with mesa/NVIDIA drivers should have hardware decode out of the box
- If video is black but audio plays, try setting the VLC output module:
  ```bash
  # In VlcPlayerService.cs, add to LibVLC args:
  "--vout=xcb_xv"    # or "--vout=gl" for OpenGL
  ```

**NuGet restore fails**
- Ensure you're online for the first restore (downloads ~200MB of packages)
- If `Avalonia.WebView.Linux` fails, check that `webkit2gtk-4.1` headers are present
- Clear NuGet cache and retry: `dotnet nuget locals all --clear && dotnet restore`

**Wayland-specific issues**
- CachyOS may default to Wayland. If the app has rendering glitches:
  ```bash
  # Force X11 backend
  AVALONIA_SCREEN_SCALE_FACTORS="1" dotnet run
  # Or
  GDK_BACKEND=x11 dotnet run
  ```
- LibVLCSharp generally works better on X11/XWayland currently

**High-DPI scaling looks off**
- Avalonia respects `GDK_SCALE` and `GDK_DPI_SCALE`:
  ```bash
  GDK_SCALE=2 dotnet run
  ```

## Creating a Desktop Entry

```bash
cat > ~/.local/share/applications/coastal-command-center.desktop << 'EOF'
[Desktop Entry]
Name=WorldView
Comment=Texas Traffic & Live Camera Monitor
Exec=/path/to/CoastalCommandCenter
Icon=camera-web
Terminal=false
Type=Application
Categories=Network;Monitor;
EOF
```

Replace `/path/to/CoastalCommandCenter` with the actual published binary path.

## Migration Notes

This app was converted from a web-based (HTML/JS/Node.js) application:

| Web Component | Desktop Equivalent |
|---------------|-------------------|
| `index.html` layout | `MainWindow.axaml` |
| `ui.js` functions | `MainViewModel.cs` + `MainWindow.axaml.cs` |
| `hls.js` (browser lib) | LibVLCSharp (plays HLS natively) |
| `server.js` (Node proxy) | **Eliminated** — VLC handles CORS-free |
| `data.js` arrays | JSON files in `Data/` |
| `config.js` state | `MainViewModel` observable properties |
| `map.js` Leaflet | WebView loading generated `map.html` |
| CSS `styles.css` | `App.axaml` Avalonia styles |

## LibVLCSharp.Avalonia HLS Setup (Galveston + Trinity Bay)

The project already references both `LibVLCSharp` and `LibVLCSharp.Avalonia` in `CoastalCommandCenter.csproj`, so `VideoView` can be used directly in Avalonia XAML.

### 1) C# model for HLS streams

```csharp
var rightPanelStreams = new List<LiveFeed>
{
    new()
    {
        Id = "hls-beach-cam",
        Name = "28th and Seawall",
        Type = "hls",
        City = "Galveston",
        State = "Texas",
        Url = "https://usw01-smr03-relay.ozolio.com/hll-live/_definst_/relay01.ranl5w.fd0.sm1.av1.mt0.at0.as0.dv0.sh2.rt19793.rc0.edge.basic.stream/playlist.m3u8"
    },
    new()
    {
        Id = "hls-beach-cam3",
        Name = "Trinity Bay",
        Type = "hls",
        City = "Trinity Bay",
        State = "Texas",
        Url = "https://use01-smr04-relay.ozolio.com/hls-live/_definst_/relay01.uwqo1a.fd0.sm1.av2.mt0.at0.as0.dv0.sh2.rt19793.rc0.edge.basic.stream/chunklist_w1967131251.m3u8"
    }
};
```

### 2) Avalonia XAML `VideoView` snippet

```xml
<Window
    xmlns="https://github.com/avaloniaui"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:vlc="using:LibVLCSharp.Avalonia"
    x:Class="CoastalCommandCenter.Views.MainWindow">

    <Grid>
        <vlc:VideoView x:Name="MainVideoView"
                       HorizontalAlignment="Stretch"
                       VerticalAlignment="Stretch" />
    </Grid>
</Window>
```

### 3) Code-behind / ViewModel playback initialization (`:network-caching=300`)

```csharp
using LibVLCSharp.Shared;

Core.Initialize();

private readonly LibVLC _libVlc = new("--no-video-title-show", "--quiet");
private readonly MediaPlayer _player;

public MainWindow()
{
    InitializeComponent();

    _player = new MediaPlayer(_libVlc);
    MainVideoView.MediaPlayer = _player; // VideoView from LibVLCSharp.Avalonia

    PlayHls("https://use01-smr04-relay.ozolio.com/hls-live/_definst_/relay01.uwqo1a.fd0.sm1.av2.mt0.at0.as0.dv0.sh2.rt19793.rc0.edge.basic.stream/chunklist_w1967131251.m3u8");
}

private void PlayHls(string hlsUrl)
{
    using var media = new Media(_libVlc, new Uri(hlsUrl));
    media.AddOption(":network-caching=300");
    _player.Play(media);
}
```

In this repository, `VlcPlayerService` now supports a `networkCachingMs` argument and includes a helper for Galveston/Trinity streams that forces `300ms` caching.
