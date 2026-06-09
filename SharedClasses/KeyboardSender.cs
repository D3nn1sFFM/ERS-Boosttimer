using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace SharedClasses
{
  using System;
  using System.Runtime.InteropServices;
  using System.Threading.Tasks;

  public static class KeyboardSender
  {
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
      public uint type;
      public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
      [FieldOffset(0)]
      public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
      public ushort wVk;
      public ushort wScan;
      public uint dwFlags;
      public uint time;
      public IntPtr dwExtraInfo;
    }

    const int INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_SCANCODE = 0x0008;
    const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern ushort MapVirtualKey(uint uCode, uint uMapType);

    public static async Task PressKey(ushort virtualKey, int durationMs)
    {
      ushort scanCode = MapVirtualKey(virtualKey, 0);

      INPUT keyDown = new INPUT
      {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
          ki = new KEYBDINPUT
          {
            wVk = 0,
            wScan = scanCode,
            dwFlags = KEYEVENTF_SCANCODE
          }
        }
      };

      INPUT keyUp = new INPUT
      {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
          ki = new KEYBDINPUT
          {
            wVk = 0,
            wScan = scanCode,
            dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP
          }
        }
      };

      SendInput(1, new[] { keyDown }, Marshal.SizeOf(typeof(INPUT)));
      await Task.Delay(durationMs);
      SendInput(1, new[] { keyUp }, Marshal.SizeOf(typeof(INPUT)));
    }
  }


}
