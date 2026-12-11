using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Forms;
using System.Windows.Input;

namespace SharedClasses
{
  public class SoCManagerSettings
  {
    public Key IncrementButton { get; set; } = Key.F11;
    public Key DecrementButton { get; set; } = Key.F10;

    public string SocModeIncrementDevice { get; set; }
    public int? SocModeIncremet { get; set; } = 1;
    public string SocModeDecrementDevice { get; set; }  
    public int? SocModeDecremet { get; set; } = 2;

    public SocMode DefaultMode { get; set; } = new SocMode() { Mode = 0, Name = "OFF", Value = 0 };

    public bool Enabled { get; set; }

    public int ThrottleValue { get; set; } = 99;

    public bool UsePedalModulation { get; set; } = false;

    public int PwmThrottleValue { get; set; } = 50;

    public bool CoastMode { get; set; } = false;
  }
}
