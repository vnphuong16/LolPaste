# LolPaste

A small Windows tray app that lets you paste (Ctrl+V) text copied from other apps into the League of Legends in-game chat.

> Personal project, not affiliated with Riot Games. The app simulates keyboard input; it does not read or modify the game's memory or files. There is no guarantee that Riot permits this software. Use it at your own risk.

## Usage

1. Run `LolPaste.exe`. A **V** icon appears in the system tray: green means on, gray means off.
2. Copy the text you want to send.
3. In a match, press Enter to open the chat, press Ctrl+V, then release the keys.
4. Press Enter to send. The app never sends the message for you.

Double-click the icon to turn the app on or off. Right-click it to exit.

### Long messages

Team chat was observed to cut messages off at about 127 UTF-8 bytes (roughly 100 characters of accented Vietnamese), while all chat was not. This figure is inferred from a single test message, not from official documentation.

The app splits long text into parts, in both channels. Each Ctrl+V pastes the next part; copy the text again to restart from the first part.

## Build

Requires 64-bit Windows with .NET Framework 4.x (included in Windows 10 and 11). Nothing else to install.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Output: `bin\LolPaste.exe`.

## How it works

- Checks the Ctrl and V keys only while the match window (`League of Legends.exe`) is in the foreground.
- Reads the clipboard, turns line breaks into spaces, and types the text as Unicode input with `SendInput`.
- Stops immediately if the game window loses focus.
- Writes status messages to `LolPaste.log` next to the executable. Clipboard contents are never logged.

`RegisterHotKey` is not used because, in testing, registration succeeded but no key presses were received in the game.

## Configuration

Constants at the top of the `PasteWindow` class in `src/LolPaste.cs`:

| Constant | Meaning |
|---|---|
| `MaxBytes` | Maximum UTF-8 bytes per part |
| `ChunkSize` | Characters sent per batch |
| `ChunkDelayMs` | Delay between batches, in milliseconds |
