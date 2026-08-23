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

    // =====================================================================
    // V2.1 DEPLOYMENT SETTINGS
    // =====================================================================

    /// <summary>
    /// Wenn aktiv, berechnet und loggt der Manager das Deployment, sendet aber
    /// keine E-Motor-Tasten an rFactor 2. Empfohlen für den ersten Test.
    /// </summary>
    public bool DryRun { get; set; } = true;

    /// <summary>
    /// Maximale elektrische Deployment-Stärke je Gang in Prozent.
    /// Die Begrenzung wird per PWM realisiert.
    /// </summary>
    public int Gear1Deployment { get; set; } = 0;
    public int Gear2Deployment { get; set; } = 20;
    public int Gear3Deployment { get; set; } = 45;
    public int Gear4Deployment { get; set; } = 80;
    public int Gear5Deployment { get; set; } = 100;
    public int Gear6Deployment { get; set; } = 100;
    public int Gear7Deployment { get; set; } = 100;
    public int Gear8Deployment { get; set; } = 100;

    /// <summary>
    /// Unterdrückt E-Motor-Änderungen kurz nach einem erkannten Gangwechsel.
    /// </summary>
    public bool ShiftGuardEnabled { get; set; } = true;
    public int ShiftGuardMs { get; set; } = 120;

    /// <summary>
    /// Periodendauer der PWM. 100 ms ist ein konservativer Startwert.
    /// </summary>
    public int PwmCycleMs { get; set; } = 100;

    /// <summary>
    /// Exponent für die Längengewichtung der Geraden. Der bisherige feste Wert
    /// war 2.2. Kleinere Werte verteilen gleichmäßiger, größere bevorzugen lange
    /// Geraden stärker.
    /// </summary>
    public double StraightWeight { get; set; } = 2.2;
  }
}
