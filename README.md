# Mishon VPN — Windows Desktop Client

A .NET 8 Avalonia UI desktop client for VLESS + REALITY VPN connections, powered by [Xray Core](https://github.com/XTLS/Xray-core).

---

## Prerequisites

| Requirement | Details |
|-------------|---------|
| **OS** | Windows 10 / 11 (x64) |
| **SDK** | [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) |
| **Runtime** | [Xray Core](https://github.com/XTLS/Xray-core/releases) — `xray.exe` (Windows amd64) |

Install the .NET 8 SDK from the official site. Verify:
```cmd
dotnet --version
```

---

## Where to Place xray.exe

1. Download the latest **Windows 64-bit** release from [XTLS/Xray-core](https://github.com/XTLS/Xray-core/releases).
2. Extract `xray.exe` from the zip archive.
3. Place it in the project's runtime tools folder:

```
d:\Projects\MishonVPN\
└── runtime\
    └── tools\
        ├── xray.exe          ← place the executable here
        └── sample-config.json
```

If `xray.exe` is missing, the **Connect** button will report a clear error in the Activity Log panel.

---

## How to Build

From the project root directory:
```cmd
dotnet build VpnClient.sln --configuration Release
```

For a self-contained publish:
```cmd
dotnet publish src\VpnClient.App\VpnClient.App.csproj ^
  -c Release -r win-x64 --self-contained ^
  -o publish
```

The output in `publish\` includes `VpnClient.App.exe`.

---

## How to Run

### Debug build
```cmd
dotnet run --project src\VpnClient.App\VpnClient.App.csproj
```

### Release build
```cmd
dotnet run --project src\VpnClient.App\VpnClient.App.csproj --configuration Release
```

### Published standalone
```cmd
publish\VpnClient.App.exe
```

---

## First Launch

On the **first launch**, the app loads a **sample VLESS profile** automatically:

```
vless://310dec8f-...@2.26.113.39:20988?...#310dec8f-vless_reality_vision
```

The profile appears in the **Saved Profile** card. The Xray config preview is generated automatically. You can:
- **Edit** the profile name via the "Edit profile name" field.
- **Clear** the profile with the "Clear" button and paste your own URI.
- Subsequent launches **restore** the last used profile from settings.

Settings are stored in:
```
%LOCALAPPDATA%\VpnClient\settings.json
```

---

## How Profile Parsing Works

1. Paste a full VLESS URI into the **VLESS URI** input box.
2. Click **Parse** (or press Enter if you wired a shortcut).
3. The `VlessUriParser` validates:
   - URI scheme must be `vless://`
   - UUID must be a valid GUID before `@`
   - Host and port must be present and valid
   - Query parameters: `encryption`, `security`, `type`/`network`, `sni`, `fp`, `pbk`, `sid`, `flow`
   - `security=reality` requires `sni`, `fp`, `pbk` present
   - Empty/unknown query parameters (like `pqv=`) are silently skipped
4. On success, the **Saved Profile** card populates with parsed fields (UUID is masked).
5. The Xray config preview is **auto-generated**.

---

## How Connect / Disconnect Works

### Connect Flow

1. Parse a VLESS URI → Xray config preview generated automatically.
2. Click **Connect**.
3. The app writes the full Xray config to:
   ```
   %LOCALAPPDATA%\VpnClient\xray\config.json
   ```
4. Launches `xray.exe -config "<path>"` from `runtime\tools\xray.exe`.
5. **stdout** and **stderr** stream into the **Activity Log** panel in real time.
6. After a 500ms stabilization check, if xray is still running → status becomes **Connected** (green).
7. If the **"Use system proxy"** toggle is ON, the app sets the Windows system HTTP proxy to `127.0.0.1:<http-port>`.

### Disconnect Flow

1. Click **Disconnect**.
2. Cancels any in-flight connect operation.
3. Kills the xray process tree cleanly (`Kill(entireProcessTree: true)`).
4. If the app enabled the system proxy, it **disables** it (restores previous state).
5. Status returns to **Disconnected** (gray).

### App Shutdown

- On exit, the app disposes `XrayProcessService`, which stops any running xray process.
- If the system proxy was enabled by the app, it is disabled during shutdown.
- Window size, proxy toggle, ports, and profile are saved to `settings.json`.

---

## State Reference

| State | Badge Color | Meaning |
|-------|-------------|---------|
| **Disconnected** | Gray | Ready to connect |
| **Connecting** | Goldenrod | Xray starting up |
| **Connected** | Green | Xray running, proxy active |
| **Error** | Red | Something failed — check Activity Log |

### Error Hints (shown in badge)

| Hint | Cause |
|------|-------|
| `Invalid URI` | VLESS URI parse error |
| `No profile` | No profile parsed before connect |
| `No config` | Xray config not generated |
| `Config write failed` | Filesystem error writing config |
| `Config build failed` | Profile missing required REALITY fields |
| `Invalid ports` | SOCKS/HTTP port values out of range |
| `xray.exe not found` | `xray.exe` missing from `runtime/tools/` |
| `xray failed to start` | Xray exited during startup (check logs) |
| `Disconnect error` | Error during disconnect cleanup |

---

## System Proxy Integration

When **"Use system proxy"** is enabled and you connect:

- Windows registry `HKCU\...\Internet Settings` is updated:
  - `ProxyEnable` = 1
  - `ProxyServer` = `127.0.0.1:<http-port>` (the Xray HTTP inbound)
- Only **HTTP proxy** is set. Windows does not support system-wide SOCKS via this API.
- Applications that respect WinINET proxy settings will route HTTP traffic through the local Xray proxy.
- On disconnect or app exit, the proxy is disabled (`ProxyEnable` = 0).

> **Note:** Some apps (e.g. Firefox, curl) may not respect WinINET settings and need manual proxy configuration.

---

## Known Limitations

| Limitation | Details |
|------------|---------|
| **Only `security=reality`** | Other security modes (`tls`, `none`) are not supported by the config builder. |
| **Only `encryption=none`** | Other encryption values are not supported. |
| **Only `type=tcp`** | WebSocket, gRPC, and other transports are not supported. |
| **Single profile** | Only one profile is stored. No profile list or management UI yet. |
| **No TUN mode** | System proxy only routes HTTP. TUN/layer-3 routing is not implemented. |
| **Plain-text settings** | The VLESS URI (containing the UUID) is stored in plain text in `%LOCALAPPDATA%\VpnClient\settings.json`. Suitable for a single-user desktop; add encryption if multi-user security is needed. |
| **System proxy HTTP only** | SOCKS cannot be set as the system proxy via WinINET API. Only the HTTP inbound is used for system proxy. |
| **No tray icon (Avalonia 11.1.3)** | Minimize-to-tray requires Avalonia 11.2+ (which introduced `SystemTrayIcon`). |
| **Windows only** | The app targets `net8.0-windows`. System proxy and xray process management are Windows-specific. |

---

## Project Structure

```
d:\Projects\MishonVPN\
├── VpnClient.sln
├── README.md
├── runtime\
│   └── tools\
│       ├── xray.exe              ← place xray executable here
│       ├── sample-config.json    ← reference config for the sample URI
│       └── README.md
└── src\
    ├── VpnClient.Core\                     ← Domain layer (interfaces, models)
    │   ├── Interfaces\
    │   │   ├── IAppSettingsStore.cs
    │   │   ├── IProcessRunner.cs
    │   │   ├── ISettingsService.cs
    │   │   ├── ISystemProxyService.cs
    │   │   ├── IVpnProfileParser.cs
    │   │   ├── IVpnSessionService.cs
    │   │   ├── IXrayConfigBuilder.cs
    │   │   └── IXrayProcessService.cs
    │   ├── Models\
    │   │   ├── AppSettingsSnapshot.cs
    │   │   ├── LocalProxyOptions.cs
    │   │   ├── ProcessExecutionRequest.cs
    │   │   ├── ProcessExecutionResult.cs
    │   │   ├── RealityOptions.cs
    │   │   ├── VlessEndpoint.cs
    │   │   ├── VpnConnectionState.cs
    │   │   ├── VpnProfile.cs               ← SampleVlessUri constant here
    │   │   ├── VpnProfileParseResult.cs
    │   │   ├── VpnProfileSummary.cs
    │   │   ├── XrayConfigBuildResult.cs
    │   │   └── XrayProcessState.cs
    │   ├── Configuration\
    │   │   └── XrayConfigBuildException.cs
    │   └── Parsing\
    │       └── VpnProfileParseException.cs
    │
    ├── VpnClient.Infrastructure\           ← Implementation layer
    │   ├── DependencyInjection\
    │   │   └── ServiceCollectionExtensions.cs
    │   ├── Services\
    │   │   ├── ProcessRunner.cs
    │   │   ├── SettingsService.cs
    │   │   ├── VlessUriParser.cs
    │   │   ├── XrayConfigBuilder.cs
    │   │   ├── XrayProcessService.cs
    │   │   └── PlaceholderVpnSessionService.cs
    │   ├── Settings\
    │   │   └── JsonAppSettingsStore.cs
    │   ├── Windows\
    │   │   └── WindowsProxyService.cs
    │   └── Xray\                           ← Internal config document types
    │       └── XrayClientConfigDocument.cs
    │
    └── VpnClient.App\                      ← Presentation layer (Avalonia UI)
        ├── App.axaml / App.axaml.cs
        ├── Program.cs
        ├── DependencyInjection\
        │   ├── ServiceRegistry.cs
        │   └── ServiceCollectionExtensions.cs
        ├── ViewModels\
        │   ├── ViewModelBase.cs
        │   └── MainWindowViewModel.cs
        ├── Views\
        │   ├── MainWindow.axaml
        │   └── MainWindow.axaml.cs
        └── Services\
            ├── IClipboardService.cs
            └── AvaloniaClipboardService.cs
```

---

## License

This project is provided as-is for educational and personal use.
