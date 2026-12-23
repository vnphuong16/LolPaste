using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Ctrl+V in a League of Legends match types the clipboard text into the open chat box.
// Ctrl+V is only watched while the game window is in the foreground.
static class Program
{
    [STAThread]
    static void Main()
    {
        bool isNew;
        using (new Mutex(true, "LolPaste_SingleInstance", out isNew))
        {
            if (!isNew) return;
            Application.EnableVisualStyles();
            using (var app = new PasteWindow())
                Application.Run();
        }
    }
}

class PasteWindow : IDisposable
{
    const string GameProcess = "League of Legends";
    const int MaxBytes = 127; // observed team chat limit, in UTF-8 bytes
    const int ChunkSize = 10; // lower this if the game drops characters
    const int ChunkDelayMs = 10;

    const int VK_CONTROL = 0x11, VK_V = 0x56;

    readonly NotifyIcon tray = new NotifyIcon();
    readonly MenuItem toggleItem;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Icon iconOn = MakeIcon(Color.SeaGreen);
    readonly Icon iconOff = MakeIcon(Color.Gray);

    bool enabled = true;
    bool wasDown;
    volatile bool typing;
    volatile int nextPart;
    uint lastClipboard;
    IntPtr lastWindow;
    bool lastIsGame;

    public PasteWindow()
    {
        toggleItem = new MenuItem("Enabled", delegate { Toggle(); });
        tray.ContextMenu = new ContextMenu(new[]
        {
            toggleItem,
            new MenuItem("-"),
            new MenuItem("Exit", delegate { Application.Exit(); })
        });
        tray.DoubleClick += delegate { Toggle(); };
        UpdateTray();
        tray.Visible = true;

        timer.Interval = 15;
        timer.Tick += delegate { PollKeys(); };
        timer.Start();
    }

    static readonly object logLock = new object();
    // Logs status only, never clipboard contents.
    static void Log(string message)
    {
        try
        {
            lock (logLock)
                System.IO.File.AppendAllText(System.IO.Path.Combine(Application.StartupPath, "LolPaste.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff ") + message + Environment.NewLine);
        }
        catch (Exception) { }
    }

    void Toggle()
    {
        enabled = !enabled;
        UpdateTray();
    }

    void UpdateTray()
    {
        toggleItem.Checked = enabled;
        tray.Icon = enabled ? iconOn : iconOff;
        tray.Text = enabled ? "LolPaste: on" : "LolPaste: off";
    }

    void PollKeys()
    {
        IntPtr window = GetForegroundWindow();
        if (window != lastWindow)
        {
            lastWindow = window;
            lastIsGame = IsGame(window);
            wasDown = true; // ignore a Ctrl+V still held from the previous window
            if (lastIsGame) Log("Game focused");
        }
        if (!enabled || !lastIsGame) return;

        bool down = IsDown(VK_CONTROL) && IsDown(VK_V);
        if (down && !wasDown) Paste();
        wasDown = down;
    }

    static bool IsGame(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        try
        {
            using (var p = Process.GetProcessById((int)pid))
                return p.ProcessName.Equals(GameProcess, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    void Paste()
    {
        Log("Ctrl+V detected, typing=" + typing);
        IntPtr window = GetForegroundWindow();
        if (typing || !enabled || !IsGame(window)) return;

        string text;
        try { text = Clean(Clipboard.GetText()); }
        catch (ExternalException ex) { Log("Clipboard error " + ex.ErrorCode); return; } // clipboard is locked by another app
        Log("Clipboard length=" + text.Length);
        if (text.Length == 0) return;

        // Copying again restarts from part 1; after the last part it wraps around.
        uint clipboard = GetClipboardSequenceNumber();
        if (clipboard != lastClipboard) { lastClipboard = clipboard; nextPart = 0; }
        var parts = Split(text);
        int index = nextPart % parts.Count;
        string part = parts[index];
        Log("Part " + (index + 1) + "/" + parts.Count);

        typing = true;
        var worker = new Thread(delegate()
        {
            try { if (TypeText(part, window)) nextPart = (index + 1) % parts.Count; }
            finally { typing = false; }
        });
        worker.IsBackground = true;
        worker.Start();
    }

    // The chat box is single-line: turn line breaks and tabs into spaces, drop control characters.
    static string Clean(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s.Replace("\r\n", "\n").Normalize(NormalizationForm.FormC))
        {
            if (c == '\n' || c == '\r' || c == '\t') sb.Append(' ');
            else if (!char.IsControl(c)) sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    // Split into parts that fit one message, preferring to cut at spaces.
    static System.Collections.Generic.List<string> Split(string text)
    {
        var parts = new System.Collections.Generic.List<string>();
        while (text.Length > 0)
        {
            int end = 0, bytes = 0, lastSpace = -1;
            while (end < text.Length)
            {
                int step = char.IsSurrogatePair(text, end) ? 2 : 1;
                bytes += Encoding.UTF8.GetByteCount(text.Substring(end, step));
                if (text[end] == ' ') lastSpace = end;
                if (bytes > MaxBytes) break;
                end += step;
            }
            if (end < text.Length && lastSpace > 0) end = lastSpace;
            parts.Add(text.Substring(0, end).TrimEnd());
            text = text.Substring(end).TrimStart();
        }
        return parts;
    }

    static bool TypeText(string text, IntPtr window)
    {
        // Wait for Ctrl+V to be released so the game does not see Ctrl+key combinations.
        var wait = Stopwatch.StartNew();
        while (IsDown(VK_CONTROL) || IsDown(VK_V))
        {
            if (wait.ElapsedMilliseconds > 2000) { Log("Ctrl/V still held, abort"); return false; }
            Thread.Sleep(10);
        }

        int sent = 0;
        while (sent < text.Length)
        {
            if (GetForegroundWindow() != window) { Log("Focus lost after " + sent); return false; }
            int count = Math.Min(ChunkSize, text.Length - sent);
            var inputs = new INPUT[count * 2];
            for (int i = 0; i < count; i++)
            {
                inputs[i * 2] = UnicodeKey(text[sent + i], false);
                inputs[i * 2 + 1] = UnicodeKey(text[sent + i], true);
            }
            uint n = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (n != inputs.Length) { Log("SendInput failed, error=" + Marshal.GetLastWin32Error()); return false; }
            sent += count;
            if (sent < text.Length) Thread.Sleep(ChunkDelayMs);
        }
        Log("Sent " + sent + " chars");
        return true;
    }

    static bool IsDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    static INPUT UnicodeKey(char c, bool up)
    {
        var input = new INPUT();
        input.type = 1; // INPUT_KEYBOARD
        input.u.ki.wScan = c;
        input.u.ki.dwFlags = 0x0004u | (up ? 0x0002u : 0u); // UNICODE | KEYUP
        return input;
    }

    static Icon MakeIcon(Color color)
    {
        using (var bmp = new Bitmap(16, 16))
        {
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(color))
            using (var font = new Font("Segoe UI", 11, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.FillRectangle(brush, 0, 0, 16, 16);
                g.DrawString("V", font, Brushes.White, 2, 0);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        tray.Visible = false;
        tray.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi; // needed for the correct struct size
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
