using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using Newtonsoft.Json;
using Ownskit.Utils;
using SharedClasses;
using SharpDX.DirectInput;
using SimHub.Plugins;
using static System.Runtime.CompilerServices.RuntimeHelpers;
using static Ownskit.Utils.InterceptKeys;

namespace SoCManager
{
  /// <summary>
  /// Interaktionslogik für UserControl1.xaml
  /// </summary>
  public partial class SettingsSoCManager : UserControl
  {
    public SoCManagerPlugin Plugin { get; }
    private Task controllerTask;

    private System.Windows.Input.Key IncrementKeyCode { get; set; }
    private System.Windows.Input.Key DecrementKeyCode { get; set; }

    private string SocModeIncrementDevice { get; set; }
    private int SocModeIncrement { get; set; }
    private string SocModeDecrementDevice { get; set; }
    private int SocModeDecrement { get; set; }

    private RawKeyEventHandler KeyEvent;

    private KeyboardListener Listener;

    private bool escape = false;

    private Button activeButton = null;
    public SettingsSoCManager()
    {
      InitializeComponent();
    }

    public SettingsSoCManager(SoCManagerPlugin plugin) : this()
    {
      Plugin = plugin;
      
    }

    private void Main_Loaded(object sender, RoutedEventArgs e)
    {
      LoadSettings();
      BtnApply.Content = "Applied";
    }

    private void LoadSettings()
    {
      IncrementKeyCode = Plugin.Settings.IncrementButton;
      btnIncrement.Content = IncrementKeyCode.ToString();
      DecrementKeyCode = Plugin.Settings.DecrementButton;
      btnDecrement.Content = DecrementKeyCode.ToString();
      SocModeDecrementDevice = Plugin.Settings.SocModeDecrementDevice;
      SocModeIncrementDevice = Plugin.Settings.SocModeIncrementDevice;
      SocModeIncrement = Plugin.Settings.SocModeIncremet ?? 0;
      btnIncrementSoc.Content = $"Button: {SocModeIncrementDevice} - {SocModeIncrement}";
      SocModeDecrement = Plugin.Settings.SocModeDecremet ?? 0;
      btnDecrementSoc.Content = $"Button: {SocModeDecrementDevice} - {SocModeDecrement}";

      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;
    }

    private void ReadControllerInput(CancellationToken cancellationToken, Button button)
    {
      try
      {
        string buttonName = "";
        button.Dispatcher.Invoke(() =>
        {
          buttonName = button.Name; // Sicher auf dem UI-Thread lesen
          button.Content = "Press Key (Esc to cancel)";
          button.IsEnabled = false;

          Listener = new KeyboardListener();
          KeyEvent = new RawKeyEventHandler(CheckEscape);

          escape = false;

          Listener.KeyDown += KeyEvent;
        });
        
        var directInput = new DirectInput();

        // 2. Suche nach Controllern/Lenkrädern
        var deviceInstance = directInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly);

        // Liste, um alle aktivierten Geräte zu verwalten
        var activeDevices = new List<Joystick>();

        foreach (var instance in deviceInstance)
        {
          try
          {
            var joystick = new Joystick(directInput, instance.InstanceGuid);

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

        if (activeDevices.Count == 0)
        {
          SimHub.Logging.Current.Warn("[Task] Keine kompatiblen Geräte gefunden!");
          button.Dispatcher.Invoke(() => { button.IsEnabled = true; });
          return;
        }

        string detectedDeviceName = "";
        bool buttonDetected = false;

        while (!cancellationToken.IsCancellationRequested)
        {
          int storedButton = 0;
          if (buttonName == "btnIncrementSoc")
            storedButton = SocModeIncrement;
          else if (buttonName == "btnDecrementSoc")
            storedButton = SocModeDecrement;
          if (escape)
          {
            SimHub.Logging.Current.Info("[Task] Eingabeerkennung abgebrochen.");
            button.Dispatcher.Invoke(() =>
            {
              button.Content = $"Button: {detectedDeviceName} - {storedButton}";
              button.IsEnabled = true;
            });

            break;
          }

          foreach (var joystick in activeDevices)
          {
            try
            {
              joystick.Poll();
              var state = joystick.GetCurrentState();

              // Buttons auslesen
              for (int i = 0; i < state.Buttons.Length; i++)
              {
                if (state.Buttons[i])
                {
                  // HIER HABEN WIR ALLE INFOS!
                  detectedDeviceName = joystick.Information.InstanceName;
                  SimHub.Logging.Current.Debug($"[Input] Button {i} gedrückt!");

                  if (buttonName == "btnIncrementSoc")
                  {

                    // Inkrement-Logik hier
                    SocModeIncrement = i;
                    SocModeIncrementDevice = detectedDeviceName;
                    SimHub.Logging.Current.Info("[Input] Inkrement-Button erkannt!");
                  }
                  else if (buttonName == "btnDecrementSoc")
                  {
                    SocModeDecrement = i;
                    SocModeDecrementDevice = detectedDeviceName;
                    // Dekrement-Logik hier
                    SimHub.Logging.Current.Info("[Input] Dekrement-Button erkannt!");
                  }
                  button.Dispatcher.Invoke(() =>
                  {
                    button.Content = $"Button: {detectedDeviceName} -  {i}";
                    button.IsEnabled = true;
                  });

                  buttonDetected = true;
                  break;
                }
              }

              if (buttonDetected)
                break;
            }
            catch (Exception ex)
            {
              SimHub.Logging.Current.Error($"[Task-Fehler] Fehler beim Lesen des Geräts: {ex.Message}");
              button.Dispatcher.Invoke(() =>
              {
                button.Content = $"Button: {detectedDeviceName} - {storedButton}";
                button.IsEnabled = true;
              });
              break;
            }

            // Wichtig: Kurze Pause, um die CPU im Hintergrund-Thread zu entlasten
            // Wir nutzen Thread.Sleep, da wir uns in einem synchronen Kontext innerhalb des Tasks befinden
            Thread.Sleep(10);
          }

          if (buttonDetected == true)
            break;

        }

        button.Dispatcher.Invoke(() =>
        {
          if (Listener != null)
          {
            Listener.KeyDown -= KeyEvent;
            Listener.Dispose();
          }
        });

        foreach (var joystick in activeDevices)
        {
          // 5. Aufräumen, wenn die Schleife verlassen wird
          joystick.Unacquire();
          joystick.Dispose();

        }
        directInput.Dispose();
        Tweaks();
      }
      catch(Exception ex)
      {
        SimHub.Logging.Current.Error($"[Task-Fehler] Unerwarteter Fehler: {ex.Message}");
        button.Dispatcher.Invoke(() => { button.IsEnabled = true; });
      }

    }

    private void CheckEscape(object sender, RawKeyEventArgs args)
    {

      //Cancel
      escape = args.Key == System.Windows.Input.Key.Escape;
      
    }

    private void BtnIncrement_Click(object sender, RoutedEventArgs e)
    {
      var button = sender as Button;
      activeButton = button;
      Listener = new KeyboardListener();
      KeyEvent = new RawKeyEventHandler(BoostKeyMap);

      Listener.KeyDown += KeyEvent;

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;
    }
    private void BtnDecrement_Click(object sender, RoutedEventArgs e)
    {
      var button = sender as Button;
      activeButton = button;
      Listener = new KeyboardListener();
      KeyEvent = new RawKeyEventHandler(BoostKeyMap);

      Listener.KeyDown += KeyEvent;

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;
    }

    private void BtnIncrementSoc_Click(object sender, RoutedEventArgs e)
    {
      ReadInput(btnIncrementSoc);
    }

    private void BtnDecrementSoc_Click(object sender, RoutedEventArgs e)
    {
      ReadInput(btnDecrementSoc);
    }

    private void ReadInput(Button button)
    {
      // CancellationTokenSource, um den Task sauber von außen zu stoppen
      CancellationTokenSource _cts = new CancellationTokenSource();
      // Starte den Controller-Task im Hintergrund
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token,button));
    }

    private void BoostKeyMap(object sender, RawKeyEventArgs args)
    {
      var button = activeButton;
      button.IsEnabled = true;
      Listener.KeyDown -= KeyEvent;
      Listener.Dispose();

      //Cancel
      if (args.Key == System.Windows.Input.Key.Escape)
      {
        if (button.Name == "btnIncrement")
          SetBoostKeyButton(IncrementKeyCode, IncrementKeyCode, button);
        
        else if (button.Name == "btnDecrement")
          SetBoostKeyButton(DecrementKeyCode, DecrementKeyCode, button);
      }
      else
      {
        if (button.Name == "btnIncrement")
          IncrementKeyCode = SetBoostKeyButton(args.Key, IncrementKeyCode, button);

        else if (button.Name == "btnDecrement")
          DecrementKeyCode = SetBoostKeyButton(args.Key, DecrementKeyCode, button);

        Tweaks();
      }
    }

    private System.Windows.Input.Key SetBoostKeyButton(System.Windows.Input.Key key, System.Windows.Input.Key toMapKey, Button button)
    {
      toMapKey = key;
      button.Content = toMapKey.ToString();
      return toMapKey;
    }

    private void Tweaks()
    {
      BtnApply.Dispatcher.Invoke(() =>
      {
        BtnApply.IsEnabled = true;
        BtnApply.Content = "Apply";
      });
      BtnRevert.Dispatcher.Invoke(() =>
      {
        BtnRevert.IsEnabled = true;
      });
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
      SoCManagerPlugin.blockLoad = true;
      Plugin.Settings.IncrementButton = IncrementKeyCode;
      Plugin.Settings.DecrementButton = DecrementKeyCode;
      Plugin.Settings.SocModeIncremet = SocModeIncrement;
      Plugin.Settings.SocModeDecremet = SocModeDecrement;
      Plugin.Settings.SocModeIncrementDevice = SocModeIncrementDevice;
      Plugin.Settings.SocModeDecrementDevice = SocModeDecrementDevice;

      Plugin.SaveCommonSettings("SocManager", Plugin.Settings);

      BtnApply.Content = "Applied";
      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;

      SoCManagerPlugin.blockLoad = false;
    }

    private void BtnRevert_Click(object sender, RoutedEventArgs e)
    {
      LoadSettings();

      BtnApply.Content = "Reset";
    }
  }
}
