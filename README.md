# DeskClock

A small desktop clock for Windows that stays in the upper-left corner of a laptop's built-in screen.

![DeskClock showing the time and date](screenshot.png)

- Finds the laptop's own panel by its connection type, so it isn't thrown off when displays are renumbered or rearranged.
- Checks its position every second and whenever display settings change, and moves back if it has been shifted.
- Sits behind other windows, but stays visible with Show Desktop (Win+D).
- Hides while the laptop screen is off, and returns when it comes back.
- No updater and no network access.

It only shows on a built-in screen, so it won't appear on a desktop PC with external monitors.

## Build

Needs 64-bit Windows 10 or 11. There is nothing to install: `build.cmd` uses the C# compiler that comes with the .NET Framework in Windows.

```
build.cmd
```

Then run `DeskClock.exe`. If the clock is already running, exit it before rebuilding.

## Use

Right-click the clock for:

- 24-hour time
- Show seconds
- Always on top
- Size
- Start with Windows
- Exit

Settings are saved in `DeskClock.ini` next to the program, so keep it in a folder you can write to. Unexpected errors are logged to `DeskClock.log` in the same place.

## Uninstall

Turn off **Start with Windows**, choose **Exit**, and delete the folder.

## License

[MIT](LICENSE)
