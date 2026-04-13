# Runtime Tools Directory

Place `xray.exe` (Windows amd64 build) in this folder.

## Expected structure

```
runtime/
  tools/
    xray.exe          <- The Xray core executable
```

## Where to get xray.exe

Download the latest Windows release from the official Xray repository:
https://github.com/XTLS/Xray-core/releases

Extract `xray.exe` from the Windows 64-bit zip and place it here.

## Notes

- The application looks for `xray.exe` in this directory by default.
- A custom tools directory can be passed programmatically to `IXrayProcessService.StartAsync`.
- If `xray.exe` is missing, the Connect button will report a clear error in the log viewer.
