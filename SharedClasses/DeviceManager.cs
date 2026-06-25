using SharpDX.DirectInput;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SharedClasses
{
  public class DeviceManager
  {
    public DirectInput DirectInput { get; private set; }
    public List<Joystick> GetAllDevices()
    {
      DirectInput = new DirectInput();

      // 2. Suche nach Controllern/Lenkrädern
      var deviceInstances = DirectInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly);

      // Liste, um alle aktivierten Geräte zu verwalten
      var activeDevices = new List<Joystick>();

      foreach (var instance in deviceInstances)
      {
        try
        {
          var joystick = new Joystick(DirectInput, instance.InstanceGuid);

          // KORREKTUR 2: Kooperations-Level für Hintergrund-Abfrage setzen 
          // Das verhindert, dass andere USB-Geräte den Zugriff blockieren
          joystick.SetCooperativeLevel(new IntPtr(0), CooperativeLevel.Background | CooperativeLevel.NonExclusive);

          joystick.Acquire();
          activeDevices.Add(joystick);

          SimHub.Logging.Current.Info($"[Task] Überwache Gerät: {instance.InstanceName}");
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[Task] Konnte Gerät {instance.InstanceName} nicht öffnen: {ex.Message}");
        }
      }
      return activeDevices;
    }

    public List<Joystick> GetFilteredDevices(List<string> deviceNames)
    {
      return GetAllDevices().Where(d => deviceNames.Contains(d.Information.InstanceName)).ToList();
    }
  }
}
