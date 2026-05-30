param(
  [string]$PortName = "COM3",
  [int]$BaudRate = 115200,
  [int]$PressMs = 12,
  [switch]$DebugLog,
  [switch]$NoKeyPress
)

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Threading;

public static class KeyboardBridge {
    private const int INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT {
        [FieldOffset(0)]
        public int type;

        [FieldOffset(8)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static int lastError = 0;

    public static int LastError {
        get { return lastError; }
    }

    public static bool TapKey(ushort virtualKey, ushort scanCode, int pressMs) {
        INPUT[] inputs = new INPUT[2];

        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].ki.wVk = 0;
        inputs[0].ki.wScan = scanCode;
        inputs[0].ki.dwFlags = KEYEVENTF_SCANCODE;

        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].ki.wVk = 0;
        inputs[1].ki.wScan = scanCode;
        inputs[1].ki.dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP;

        int inputSize = Marshal.SizeOf(typeof(INPUT));
        uint downSent = SendInput(1, new INPUT[] { inputs[0] }, inputSize);
        int downError = Marshal.GetLastWin32Error();
        Thread.Sleep(pressMs);
        uint upSent = SendInput(1, new INPUT[] { inputs[1] }, inputSize);
        int upError = Marshal.GetLastWin32Error();

        if (downSent == 1 && upSent == 1) {
            lastError = 0;
            return true;
        }

        lastError = downSent == 1 ? upError : downError;

        keybd_event((byte)virtualKey, (byte)scanCode, 0, UIntPtr.Zero);
        Thread.Sleep(pressMs);
        keybd_event((byte)virtualKey, (byte)scanCode, KEYEVENTF_KEYUP, UIntPtr.Zero);

        return false;
    }
}
"@

$keys = @{
  "O" = @{ Name = "O"; Vk = [UInt16]0x4F; Scan = [UInt16]0x18 }
  "P" = @{ Name = "P"; Vk = [UInt16]0x50; Scan = [UInt16]0x19 }
  "Q" = @{ Name = "O"; Vk = [UInt16]0x4F; Scan = [UInt16]0x18 }
  "W" = @{ Name = "P"; Vk = [UInt16]0x50; Scan = [UInt16]0x19 }
}

$script:running = $true
[Console]::add_CancelKeyPress({
  param($sender, $eventArgs)

  $eventArgs.Cancel = $true
  $script:running = $false
  Write-Host "`nStopping..."
})

$serialPort = [System.IO.Ports.SerialPort]::new($PortName, $BaudRate)
$serialPort.NewLine = "`n"
$serialPort.ReadTimeout = 10
$serialPort.DtrEnable = $true
$serialPort.RtsEnable = $true

try {
  $serialPort.Open()
  Write-Host "Listening on $PortName at $BaudRate baud. Press Ctrl+C to stop."
  Write-Host "Focus the game/window that should receive O/P. Press duration: ${PressMs}ms."
  Write-Host "Low-latency mode. Use -DebugLog only when diagnosing serial input."

  while ($script:running) {
    try {
      $line = $serialPort.ReadLine().Trim()
    } catch [System.TimeoutException] {
      continue
    }

    if ($DebugLog -and $line.Length -gt 0) {
      Write-Host "RX: $line"
    }

    if ($keys.ContainsKey($line)) {
      $key = $keys[$line]

      if (-not $NoKeyPress) {
        $sent = [KeyboardBridge]::TapKey($key.Vk, $key.Scan, $PressMs)

        if (-not $sent) {
          Write-Host "SendInput failed. Win32Error=$([KeyboardBridge]::LastError). Used keybd_event fallback."
        }
      }

      if ($DebugLog) {
        Write-Host "KEY: $($key.Name)"
      }
    }
  }
} finally {
  if ($serialPort.IsOpen) {
    $serialPort.Close()
  }

  Write-Host "Stopped."
}
