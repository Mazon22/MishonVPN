# Runtime Tools Directory

Place the runtime files required by Mishon VPN in this folder.

## Expected structure

```text
runtime/
  tools/
    xray.exe          <- The Xray core executable
    wintun.dll        <- Required for Windows TUN mode
```

## Where to get the runtime files

Download the latest Windows release from the official Xray repository:
https://github.com/XTLS/Xray-core/releases

Extract `xray.exe` from the Windows 64-bit zip and place it here.

Download `wintun.dll` from the official Wintun project:
https://www.wintun.net/

Place `wintun.dll` in the same `runtime/tools` directory as `xray.exe`.

## Notes

- The application looks for `xray.exe` in this directory by default.
- TUN mode requires both `wintun.dll` and administrator rights on Windows.
- A custom tools directory can be passed programmatically to `IXrayProcessService.StartAsync`.
- If `xray.exe` is missing, the Connect button will report a clear error in the log viewer.
- If `wintun.dll` is missing, Proxy mode will still work, but TUN mode will refuse to start and will report the missing file path in the UI and logs.
