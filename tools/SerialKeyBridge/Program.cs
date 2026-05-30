using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

const string defaultPort = "COM3";
const int defaultBaud = 250000;
const int defaultPressMs = 2;

var portName = GetArg(args, "--port", defaultPort);
var baudRate = int.Parse(GetArg(args, "--baud", defaultBaud.ToString()));
var pressMs = int.Parse(GetArg(args, "--press-ms", defaultPressMs.ToString()));
var debug = HasArg(args, "--debug");

try
{
    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
    Thread.CurrentThread.Priority = ThreadPriority.Highest;
}
catch
{
}

using var serial = SerialDevice.Open(portName, baudRate);
var keyScheduler = new KeyScheduler(pressMs);

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    Environment.Exit(0);
};

Console.WriteLine($"Listening on {portName} at {baudRate} baud. Press Ctrl+C to stop.");
Console.WriteLine($"Low latency mode. Press duration: {pressMs}ms.");

while (true)
{
    keyScheduler.ReleaseDueKeys();

    if (!serial.TryReadByte(out var value))
    {
        continue;
    }

    if (!TryMapKey(value, out var key))
    {
        continue;
    }

    keyScheduler.Press(key);

    if (debug)
    {
        Console.Write((char)value);
    }
}

static string GetArg(string[] arguments, string name, string fallback)
{
    for (var index = 0; index < arguments.Length - 1; index++)
    {
        if (arguments[index].Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return arguments[index + 1];
        }
    }

    return fallback;
}

static bool HasArg(string[] arguments, string name)
{
    return arguments.Any(arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));
}

static bool TryMapKey(byte value, out Key key)
{
    switch (value)
    {
        case (byte)'O':
        case (byte)'Q':
            key = Key.O;
            return true;
        case (byte)'P':
        case (byte)'W':
            key = Key.P;
            return true;
        default:
            key = default;
            return false;
    }
}

readonly record struct Key(ushort VirtualKey, ushort ScanCode)
{
    public static readonly Key O = new(0x4F, 0x18);
    public static readonly Key P = new(0x50, 0x19);
}

sealed class SerialDevice : IDisposable
{
    private readonly SafeFileHandle handle;

    private SerialDevice(SafeFileHandle handle)
    {
        this.handle = handle;
    }

    public static SerialDevice Open(string portName, int baudRate)
    {
        var normalizedPortName = portName.StartsWith(@"\\.\", StringComparison.Ordinal)
            ? portName
            : @"\\.\" + portName;

        var handle = CreateFile(
            normalizedPortName,
            FileAccess.GenericRead,
            0,
            IntPtr.Zero,
            FileMode.OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open {portName}");
        }

        if (!BuildCommDCB($"baud={baudRate} parity=N data=8 stop=1", out var dcb))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "BuildCommDCB failed");
        }

        dcb.DCBlength = (uint)Marshal.SizeOf<DCB>();

        if (!SetCommState(handle, ref dcb))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCommState failed");
        }

        var timeouts = new COMMTIMEOUTS
        {
            ReadIntervalTimeout = 1,
            ReadTotalTimeoutMultiplier = 0,
            ReadTotalTimeoutConstant = 1
        };

        if (!SetCommTimeouts(handle, ref timeouts))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCommTimeouts failed");
        }

        PurgeComm(handle, 0x0008 | 0x0004);
        return new SerialDevice(handle);
    }

    public bool TryReadByte(out byte value)
    {
        var buffer = new byte[1];

        if (!ReadFile(handle, buffer, 1, out var bytesRead, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "ReadFile failed");
        }

        value = buffer[0];
        return bytesRead == 1;
    }

    public void Dispose()
    {
        handle.Dispose();
    }

    [Flags]
    private enum FileAccess : uint
    {
        GenericRead = 0x80000000
    }

    private enum FileMode : uint
    {
        OpenExisting = 3
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength;
        public uint BaudRate;
        public uint Flags;
        public ushort wReserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public sbyte XonChar;
        public sbyte XoffChar;
        public sbyte ErrorChar;
        public sbyte EofChar;
        public sbyte EvtChar;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMMTIMEOUTS
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        FileAccess desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        FileMode creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool BuildCommDCB(string deviceControlString, out DCB dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref DCB dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, ref COMMTIMEOUTS timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle file, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle file,
        byte[] buffer,
        uint bytesToRead,
        out uint bytesRead,
        IntPtr overlapped);
}

static class Keyboard
{
    private const int InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFScanCode = 0x0008;

    public static void Down(Key key)
    {
        Send(key, keyUp: false);
    }

    public static void Up(Key key)
    {
        Send(key, keyUp: true);
    }

    private static void Send(Key key, bool keyUp)
    {
        var input = new Input
        {
            Type = InputKeyboard,
            KeyboardInput = new KeyboardInput
            {
                VirtualKey = 0,
                ScanCode = key.ScanCode,
                Flags = KeyEventFScanCode | (keyUp ? KeyEventFKeyUp : 0)
            }
        };

        var sent = SendInput(1, [input], Marshal.SizeOf<Input>());

        if (sent != 1)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput failed");
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)]
        public int Type;

        [FieldOffset(8)]
        public KeyboardInput KeyboardInput;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }
}

sealed class KeyScheduler
{
    private readonly long pressTicks;
    private readonly Dictionary<Key, long> releaseAtTicks = [];

    public KeyScheduler(int pressMs)
    {
        pressTicks = Math.Max(0, pressMs) * Stopwatch.Frequency / 1000;
    }

    public void Press(Key key)
    {
        if (releaseAtTicks.Remove(key))
        {
            Keyboard.Up(key);
        }

        Keyboard.Down(key);

        if (pressTicks <= 0)
        {
            Keyboard.Up(key);
            return;
        }

        releaseAtTicks[key] = Stopwatch.GetTimestamp() + pressTicks;
    }

    public void ReleaseDueKeys()
    {
        if (releaseAtTicks.Count == 0)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();

        foreach (var item in releaseAtTicks.ToArray())
        {
            if (now < item.Value)
            {
                continue;
            }

            Keyboard.Up(item.Key);
            releaseAtTicks.Remove(item.Key);
        }
    }
}
