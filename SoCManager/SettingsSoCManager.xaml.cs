using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Ownskit.Utils;
using SharedClasses;
using SharpDX.DirectInput;
using SimHub.Plugins;
using static System.Net.Mime.MediaTypeNames;

namespace SoCManager
{
  /// <summary>
  /// Interaktionslogik für UserControl1.xaml
  /// </summary>
  public partial class SettingsSoCManager : UserControl
  {
    public SoCManagerPlugin Plugin { get; }
    private Task controllerTask;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetKeyNameText(int lParam, StringBuilder lpString, int nSize);
    // Windows API Funktionen importieren
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern short VkKeyScan(char ch);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    private System.Windows.Input.Key IncrementKeyCode { get; set; }
    private System.Windows.Input.Key DecrementKeyCode { get; set; }

    private string SocModeIncrementDevice { get; set; }
    private int SocModeIncrement { get; set; }
    private string SocModeDecrementDevice { get; set; }
    private int SocModeDecrement { get; set; }

    private System.Windows.Input.Key P2PKey { get; set; } 

    private RawKeyEventHandler KeyEvent;

    private KeyboardListener Listener;

    private bool escape = false;

    private JObject controllerSettings;
    private Button activeButton = null;

    private DeviceManager deviceManager = new DeviceManager();
    private readonly List<SocMode> _modes;

    private TrackData selectedTrack;
    private List<TrackData> trackdata;

    private List<string> toDeleteTracks;
    private readonly DataLoader dataLoader = new DataLoader();
    public SettingsSoCManager()
    {
      InitializeComponent();
    }

    public SettingsSoCManager(SoCManagerPlugin plugin) : this()
    {
      Plugin = plugin;
      _modes = new List<SocMode>
      {
        new SocMode { Mode = 0, Name = "OFF", Value = 0 },
        new SocMode { Mode = 1, Name = "Charge", Value = 0.8 },
        new SocMode { Mode = 2, Name = "Balanced", Value = 1 },
        new SocMode { Mode = 3, Name = "Hotlap", Value = 1 }
      };
    }

    private void Main_Loaded(object sender, RoutedEventArgs e)
    {
      cbDefaultMode.ItemsSource = _modes;
      cbDefaultMode.DisplayMemberPath = "Name";
      cbDefaultMode.SelectedValuePath = "Mode";

      LoadSettings();
      BtnApply.Content = "Applied";
    }

    private void LoadSettings()
    {
      controllerSettings = GetRFactorControllerSettigs();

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

      ceCoastMode.IsChecked = Plugin.Settings.CoastMode;

      ceActive.IsChecked = Plugin.Settings.Enabled;
      teThrottle.Text = Plugin.Settings.ThrottleValue.ToString();

      cePwmMode.IsChecked = Plugin.Settings.UsePedalModulation;
      teThrottlePwm.Text = Plugin.Settings.PwmThrottleValue.ToString();

      teThrottlePwm.Visibility = cePwmMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
      lcThrottleActivationPwm.Visibility = cePwmMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;


      SetButtonText(btnP2PKey, controllerSettings, "Control - Activate Push 2 Pass");


      var targetModeValue = Plugin.Settings.DefaultMode != null
      ? Plugin.Settings.DefaultMode.Mode
      : 0; // Fallback auf 0, wenn null

      // 2. Suche das EXAKTE Objekt direkt AUS der ItemsSource der ComboBox
      var objectFromList = _modes.FirstOrDefault(x => x.Mode == targetModeValue);

      cbDefaultMode.SelectedItem = objectFromList;

      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;

      SoCManagerPlugin.speicherPfad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
      trackdata = new List<TrackData>();
      foreach (var file in Directory.GetFiles(SoCManagerPlugin.speicherPfad, "*.json"))
      {
        try
        {
          var trackData = dataLoader.LoadData<TrackData>(SoCManagerPlugin.speicherPfad, Path.GetFileName(file));
          trackdata.Add(trackData);
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[Settings] Fehler beim Laden der Datei {file}: {ex.Message}");
        }
      }

      gridTracks.ItemsSource = trackdata;

      if (this.trackdata != null || this.trackdata.Count != 0)
        gridTracks.SelectedIndex = 0;

      toDeleteTracks = new List<string>();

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

        // Liste, um alle aktivierten Geräte zu verwalten
        var activeDevices = deviceManager.GetAllDevices();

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
        deviceManager.DirectInput.Dispose();
        Tweaks();
      }
      catch (Exception ex)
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

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;

      // Verwende das WPF PreviewKeyDown Event (fängt die Taste IMMER ab, auch im Fokus)
      this.PreviewKeyDown -= OnWpfPreviewKeyDown;
      this.PreviewKeyDown += OnWpfPreviewKeyDown;
    }

    private void BtnDecrement_Click(object sender, RoutedEventArgs e)
    {
      var button = sender as Button;
      activeButton = button;

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;

      this.PreviewKeyDown -= OnWpfPreviewKeyDown;
      this.PreviewKeyDown += OnWpfPreviewKeyDown;
    }

    private void BtnP2PKey_Click(object sender, RoutedEventArgs e)
    {
      var button = sender as Button;
      activeButton = button;

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;

      this.PreviewKeyDown -= OnWpfPreviewKeyDown;
      this.PreviewKeyDown += OnWpfPreviewKeyDown;
    }

    /*private void BtnIncrement_Click(object sender, RoutedEventArgs e)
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

    private void BtnP2PKey_Click(object sender, RoutedEventArgs e)
    {
      /*var button = sender as Button;
      activeButton = button;
      Listener = new KeyboardListener();
      KeyEvent = new RawKeyEventHandler(BoostKeyMap);

      Listener.KeyDown += KeyEvent;

      button.Content = "Press Key (Esc to cancel)";
      button.IsEnabled = false;
    }*/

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
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token, button));
    }

    private void BoostKeyMap(object sender, RawKeyEventArgs args)
    {
      var button = activeButton;
      button.IsEnabled = true;
      Listener.KeyDown -= KeyEvent;
      Listener.Dispose();

      //Can1cel
      if (args.Key == System.Windows.Input.Key.Escape)
      {
        if (button.Name == "btnIncrement")
          SetBoostKeyButton(IncrementKeyCode, IncrementKeyCode, button);

        else if (button.Name == "btnDecrement")
          SetBoostKeyButton(DecrementKeyCode, DecrementKeyCode, button);

        else if (button.Name == "btnP2PKey")
          SetBoostKeyButton(args.Key, P2PKey, button);
      }
      else
      {
        if (button.Name == "btnIncrement")
          IncrementKeyCode = SetBoostKeyButton(args.Key, IncrementKeyCode, button);

        else if (button.Name == "btnDecrement")
          DecrementKeyCode = SetBoostKeyButton(args.Key, DecrementKeyCode, button);

        else if (button.Name == "btnP2PKey")
          P2PKey = SetBoostKeyButton(args.Key, P2PKey, button);

        Tweaks();
      }
    }

    private void OnWpfPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
      // Event abmelden, damit nur EIN Tastendruck erfasst wird
      this.PreviewKeyDown -= OnWpfPreviewKeyDown;

      // Verhindert, dass WPF die Taste (z.B. Space oder Tab) weiter an das UI verarbeitet
      e.Handled = true;

      var button = activeButton;
      if (button == null) return;

      button.IsEnabled = true;

      // Escape-Abbruch
      if (e.Key == System.Windows.Input.Key.Escape)
      {
        if (button.Name == "btnIncrement")
          SetBoostKeyButton(IncrementKeyCode, IncrementKeyCode, button);

        else if (button.Name == "btnDecrement")
          SetBoostKeyButton(DecrementKeyCode, DecrementKeyCode, button);

        else if (button.Name == "btnP2PKey")
          SetBoostKeyButton(P2PKey, P2PKey, button);
      }
      else
      {
        // System-Key auflösen (falls Alt/Sondertasten gedrückt werden)
        System.Windows.Input.Key realKey = (e.Key == System.Windows.Input.Key.System) ? e.SystemKey : e.Key;

        if (button.Name == "btnIncrement")
          IncrementKeyCode = SetBoostKeyButton(realKey, IncrementKeyCode, button);

        else if (button.Name == "btnDecrement")
          DecrementKeyCode = SetBoostKeyButton(realKey, DecrementKeyCode, button);

        else if (button.Name == "btnP2PKey")
          P2PKey = SetBoostKeyButton(realKey, P2PKey, button);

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
      try
      {
        if (BtnApply == null)
          return;
        BtnApply.Dispatcher.Invoke(() =>
        {
          BtnApply.IsEnabled = true;
          BtnApply.Content = "Apply";
        });

        if (BtnRevert == null)
          return;
        BtnRevert.Dispatcher.Invoke(() =>
        {
          BtnRevert.IsEnabled = true;
        });
      }
      catch { }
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
      Plugin.Settings.Enabled = ceActive.IsChecked ?? false;
      Plugin.Settings.ThrottleValue = int.Parse(teThrottle.Text);

      Plugin.Settings.UsePedalModulation = cePwmMode.IsChecked ?? false;
      Plugin.Settings.PwmThrottleValue = int.Parse(teThrottlePwm.Text);
      Plugin.Settings.DefaultMode = cbDefaultMode.SelectedItem as SocMode ?? new SocMode { Mode = 0, Name = "OFF", Value = 0 };
      Plugin.Settings.CoastMode = ceCoastMode.IsChecked ?? false;

      Plugin.SaveCommonSettings("SocManager", Plugin.Settings);

      StoreRFactor2Settings(controllerSettings, "Control - Activate Push 2 Pass", GetDirectInputCode(P2PKey.ToString()), GetControllerJSONPath());

      BtnApply.Content = "Applied";
      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;

      SoCManagerPlugin.blockLoad = false;

      dataLoader.DeleteFiles(SoCManagerPlugin.speicherPfad, toDeleteTracks);

      foreach (var track in trackdata)
      {
        try
        {
          dataLoader.SaveData(SoCManagerPlugin.speicherPfad, $"{track.TrackName}.json", track);
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[Settings] Fehler beim Laden der Datei {track.TrackName}: {ex.Message}");
        }
      }
    }

    private void BtnRevert_Click(object sender, RoutedEventArgs e)
    {
      LoadSettings();

      BtnApply.Content = "Reset";
    }

    private void CbDefaultMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      Tweaks();
    }

    private void TeThrottle_TextChanged(object sender, TextChangedEventArgs e)
    {
      Tweaks();
    }


    private void CeActive_Click(object sender, RoutedEventArgs e)
    {
      Tweaks();

      var senderCheckBox = sender as CheckBox;

      teThrottlePwm.Visibility = senderCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
      lcThrottleActivationPwm.Visibility = cePwmMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GridTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      var grid = sender as DataGrid;

      if (grid.SelectedItem is TrackData selectedTrack)
      {
        // Hier können Sie die Logik implementieren, um die ausgewählte Strecke zu bearbeiten
        SimHub.Logging.Current.Info($"[Settings] Ausgewählte Strecke: {selectedTrack.TrackName}");
        this.selectedTrack = grid.SelectedItem as TrackData;
        gridStraightdata.ItemsSource = selectedTrack.Straights;

        if (this.selectedTrack.Straights == null || this.selectedTrack.Straights.Count == 0)
        {
          btnDeleteStraight.IsEnabled = false;
          btnEditStraight.IsEnabled = false;
          gridStraightdata.ItemsSource = null;
          return;
        }
        else
        {
          btnDeleteStraight.IsEnabled = true;
          btnEditStraight.IsEnabled = true;
        }
      }
    }

    private void BtnDeleteStraight_Click(object sender, RoutedEventArgs e)
    {
      if (!(gridStraightdata.SelectedItem is Straight straight))
        return;

      this.selectedTrack.Straights.Remove(straight);

      gridStraightdata.ItemsSource = null;
      gridStraightdata.ItemsSource = selectedTrack.Straights;

      Tweaks();
    }

    private void BtnEditStraight_Click(object sender, RoutedEventArgs e)
    {
      if (!(gridStraightdata.SelectedItem is Straight straight))
        return;

      var index = selectedTrack.Straights.IndexOf(straight);

      var editDialog = new DlgStraights(false, selectedTrack.Straights, straight, selectedTrack.TrackLength);
      editDialog.ShowDialog();

      var straightEdited = editDialog.Straight;
      if (straightEdited != null && editDialog.Save)
      {
        selectedTrack.Straights[index] = straightEdited;
        gridStraightdata.ItemsSource = null;
        gridStraightdata.ItemsSource = selectedTrack.Straights;
        Tweaks();
      }
    }

    private void BtnAddStraight_Click(object sender, RoutedEventArgs e)
    {
      var editDialog = new DlgStraights(true, selectedTrack.Straights, null, selectedTrack.TrackLength);
      editDialog.ShowDialog();
      var straight = editDialog.Straight;

      if (straight != null && this.selectedTrack != null && editDialog.Save)
      {
        this.selectedTrack.Straights.Add(straight);
        gridStraightdata.ItemsSource = null;
        gridStraightdata.ItemsSource = selectedTrack.Straights;
        Tweaks();
      }
    }

    private void BtnDeleteTrack_Click(object sender, RoutedEventArgs e)
    {
      try
      {
        if (!(gridTracks.SelectedItem is TrackData trackdata))
          return;

        this.trackdata.Remove(trackdata);
        toDeleteTracks.Add(trackdata.TrackName);

        gridTracks.ItemsSource = null;
        gridTracks.ItemsSource = this.trackdata;

        if (this.trackdata == null)
        {
          gridStraightdata.ItemsSource = null;
          return;
        }

        gridTracks.SelectedIndex = 0;
        Tweaks();
      }
      catch (Exception ex)
      {
        SimHub.Logging.Current.Error($"[Settings] Fehler beim Löschen der Strecke: {ex.Message}");
      }
    }

    private void BtnAddTrack_Click(object sender, RoutedEventArgs e)
    {

    }

    private void btnEditTrack_Click(object sender, RoutedEventArgs e)
    {

    }

    // =========================================================================
    // DRAG OVER: OVERLAY EINBLENDEN & PRÜFEN
    // =========================================================================
    private void FullWindow_DragEnter(object sender, DragEventArgs e)
    {
      if (e.Data.GetDataPresent(DataFormats.FileDrop))
      {
        e.Effects = DragDropEffects.Copy;
        DragOverlay.Visibility = Visibility.Visible;
      }
      else
      {
        e.Effects = DragDropEffects.None;
      }
      e.Handled = true;
    }

    private void FullWindow_DragOver(object sender, DragEventArgs e)
    {
      if (e.Data.GetDataPresent(DataFormats.FileDrop))
      {
        e.Effects = DragDropEffects.Copy;
      }
      else
      {
        e.Effects = DragDropEffects.None;
      }
      e.Handled = true;
    }

    private void FullWindow_DragLeave(object sender, DragEventArgs e)
    {
      // Blendet das Overlay wieder aus, wenn die Maus das Fenster verlässt
      DragOverlay.Visibility = Visibility.Collapsed;
      e.Handled = true;
    }

    // =========================================================================
    // DROP: NATIVE TOAST NOTIFICATION ANSTATT MESSAGEBOX
    // =========================================================================
    // =========================================================================
    // DROP: NATIVE TOAST NOTIFICATION & AUTO-REFRESH DATAGRID
    // =========================================================================
    private void FullWindow_Drop(object sender, DragEventArgs e)
    {
      DragOverlay.Visibility = Visibility.Collapsed;

      if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

      string[] dateien = (string[])e.Data.GetData(DataFormats.FileDrop);
      if (dateien == null || dateien.Length == 0) return;

      string quellDateiPfad = dateien[0];

      // 1. ENDUNGSPRÜFUNG
      if (!Path.GetExtension(quellDateiPfad).Equals(".json", StringComparison.OrdinalIgnoreCase))
      {
        ShowToast("Bitte nur eine .json Datei hineinziehen!", false);
        return;
      }

      // 2. STRUKTUR- UND INHALTSPRÜFUNG GEGEN TRACKDATA
      if (IstJsonStrukturGueltig(quellDateiPfad, out TrackData geladeneStrecke))
      {
        try
        {
          // Sicherstellen, dass der Zielordner existiert
          if (string.IsNullOrWhiteSpace(SoCManagerPlugin.speicherPfad))
          {
            SoCManagerPlugin.speicherPfad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
          }

          if (!Directory.Exists(SoCManagerPlugin.speicherPfad))
          {
            Directory.CreateDirectory(SoCManagerPlugin.speicherPfad);
          }

          // 3. DATEN SPEICHERN VIA DATALOADER
          string dateiName = $"{geladeneStrecke.TrackName}.json";
          dataLoader.SaveData(SoCManagerPlugin.speicherPfad, dateiName, geladeneStrecke);

          // 4. IN-MEMORY LISTE & DATAGRID AKTUALISIEREN
          if (trackdata == null)
          {
            trackdata = new List<TrackData>();
          }

          // Falls die Strecke bereits in der Liste war (Re-Import), alte entfernen
          var existierendeStrecke = trackdata.FirstOrDefault(t => t.TrackName.Equals(geladeneStrecke.TrackName, StringComparison.OrdinalIgnoreCase));
          if (existierendeStrecke != null)
          {
            trackdata.Remove(existierendeStrecke);
          }

          // Neue Strecke hinzufügen
          trackdata.Add(geladeneStrecke);

          // UI-Refresh
          gridTracks.ItemsSource = null;
          gridTracks.ItemsSource = trackdata;
          gridTracks.SelectedItem = geladeneStrecke;

          // Optional: Lösch-Vormerkungen bereinigen, falls die Datei zuvor gelöscht werden sollte
          if (toDeleteTracks != null && toDeleteTracks.Contains(geladeneStrecke.TrackName))
          {
            toDeleteTracks.Remove(geladeneStrecke.TrackName);
          }

          // Toast-Erfolgsmeldung
          ShowToast($"Strecke '{geladeneStrecke.TrackName}' erfolgreich importiert!", true);
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[Settings] Fehler beim Importieren/Speichern der Datei {quellDateiPfad}: {ex.Message}");
          ShowToast($"Fehler beim Speichern: {ex.Message}", false);
        }
      }
      else
      {
        ShowToast("Ungültige JSON-Struktur! Passt nicht zu TrackData.", false);
      }
    }

    // =========================================================================
    // ASYNCHRONE TOAST BENACHRICHTIGUNG (AUTO-HIDE NACH 4 SEKUNDEN)
    // =========================================================================
    private async void ShowToast(string message, bool isSuccess)
    {
      ToastText.Text = message;
      ToastIcon.Text = isSuccess ? "✅" : "❌";

      if (isSuccess)
      {
        ToastBanner.BorderBrush = Brushes.LimeGreen;
        ToastBanner.Background = new SolidColorBrush(Color.FromArgb(230, 20, 50, 20)); // Dunkelgrün
      }
      else
      {
        ToastBanner.BorderBrush = Brushes.Red;
        ToastBanner.Background = new SolidColorBrush(Color.FromArgb(230, 60, 20, 20)); // Dunkelrot
      }

      ToastBanner.Visibility = Visibility.Visible;

      // Blockiert NICHT die Anwendung/das Spiel
      await Task.Delay(4000);

      ToastBanner.Visibility = Visibility.Collapsed;
    }

    // Helper für die Schema-Validierung
    private bool IstJsonStrukturGueltig(string dateiPfad, out TrackData ergebnis)
    {
      ergebnis = null;

      try
      {
        string jsonText = File.ReadAllText(dateiPfad);

        var settings = new JsonSerializerSettings
        {
          MissingMemberHandling = MissingMemberHandling.Error // Verhindert fremde JSON-Formate
        };

        ergebnis = JsonConvert.DeserializeObject<TrackData>(jsonText, settings);
        return ergebnis != null && ergebnis.IsValid();
      }
      catch
      {
        return false;
      }
    }

    private void TeThrottle_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
      try
      {
        if (sender is TextBox textBox)
        {
          // 1. Zukünftigen Gesamttext der TextBox simulieren
          string futureText = textBox.Text
              .Remove(textBox.SelectionStart, textBox.SelectionLength)
              .Insert(textBox.SelectionStart, e.Text);

          // 2. Prüfen, ob das Format UND der Bereich (z. B. 0 bis 100) gültig sind
          // e.Handled = true BLOCKIERT die Eingabe, wenn die Prüfung fehlschlägt (!)
          e.Handled = !IsValidNumericRange(futureText, min: 0, max: 100);
        }
      }
      catch
      {
        e.Handled = true; // Im Fehlerfall sicherheitshalber die Eingabe blockieren
      }
    }

    private void TeThrottlePwm_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
      try
      {
        if (sender is TextBox textBox)
        {
          // 1. Zukünftigen Gesamttext der TextBox simulieren
          string futureText = textBox.Text
              .Remove(textBox.SelectionStart, textBox.SelectionLength)
              .Insert(textBox.SelectionStart, e.Text);

          // 2. Prüfen, ob das Format UND der Bereich (z. B. 0 bis 100) gültig sind
          // e.Handled = true BLOCKIERT die Eingabe, wenn die Prüfung fehlschlägt (!)
          e.Handled = !IsValidNumericRange(futureText, min: 0, max: 100);
        }
      }
      catch
      {
        e.Handled = true; // Im Fehlerfall sicherheitshalber die Eingabe blockieren
      }
    }

    private void TextBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
      if (e.DataObject.GetDataPresent(DataFormats.Text))
      {
        string text = (string)e.DataObject.GetData(DataFormats.Text);
        Regex regex = new Regex("[^0-9]+");

        // Bricht das Einfügen ab, wenn Buchstaben im Zwischenspeicher enthalten sind
        if (regex.IsMatch(text))
        {
          e.CancelCommand();
        }
      }
      else
      {
        e.CancelCommand();
      }
    }

    public static bool IsNumeric(string input)
    {
      if (string.IsNullOrEmpty(input)) return true;

      // Erlaubt Ziffern und MAXIMAL EIN Trennzeichen (. oder ,) auch am Ende
      Regex regex = new Regex(@"^\d*([.,]\d*)?$");

      return regex.IsMatch(input);
    }

    public static bool NumberIsValid(int number, int min, int max)
    {
      return number >= min && number <= max;
    }

    private bool IsValidNumericRange(string text, double min, double max)
    {
      // Leerer Text ist beim Löschen/Tippen vorübergehend erlaubt
      if (string.IsNullOrEmpty(text)) return true;

      // 1. FORMATPRÜFUNG: Nur Ziffern und maximal ein Punkt/Komma
      Regex regex = new Regex(@"^\d*([.,]\d*)?$");
      if (!regex.IsMatch(text)) return false;

      // 2. BEREICHSPRÜFUNG:
      // Komma vereinheitlichen und Punkte am Ende trimmen (für Zwischenschritte wie "12.")
      string normalized = text.Replace(',', '.').TrimEnd('.');

      // Falls nur "." oder "," getippt wurde, als Zwischenschritt erlauben
      if (string.IsNullOrEmpty(normalized)) return true;

      // Zahl parsen und prüfen, ob sie im Bereich liegt
      if (double.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out double value))
      {
        return value >= min && value <= max;
      }

      return false;
    }

    private void BtnBoost_Click(object sender, RoutedEventArgs e)
    {
      ReadInput(btnBoost);
    }

    

    private JObject GetRFactorControllerSettigs()
    {
      try
      {
        string jsonText = File.ReadAllText(GetControllerJSONPath());
        return JObject.Parse(jsonText);
      }
      catch (Exception ex)
      {
        SimHub.Logging.Current.Error(ex);
      }
      return null;
    }

    private string GetControllerJSONPath()
    {
      var rfactorPath = GetRFactor2Path();

      return Path.Combine(rfactorPath, "UserData", "player", "Controller.JSON");
    }

    public string GetRFactor2Path()
    {
      // 1. Pfad zu Steam aus der Registry auslesen
      string steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;

      if (string.IsNullOrEmpty(steamPath))
        return null;

      // Standard-Pfad prüfen (falls auf C:\ installiert)
      string defaultPath = Path.Combine(steamPath, "steamapps", "common", "rFactor 2");
      if (Directory.Exists(defaultPath))
        return defaultPath;

      // 2. Falls auf einer anderen Festplatte/Bibliothek installiert: libraryfolders.vdf durchsuchen
      string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
      if (File.Exists(vdfPath))
      {
        string currentPath = null;
        foreach (string line in File.ReadAllLines(vdfPath))
        {
          if (line.Contains("\"path\""))
          {
            currentPath = line.Split('"')[3].Replace(@"\\", @"\");
          }
          if (line.Contains("\"365960\"") && currentPath != null)
          {
            string candidate = Path.Combine(currentPath, "steamapps", "common", "rFactor 2");
            if (Directory.Exists(candidate))
              return candidate;
          }
        }
      }

      return null;
    }

    public void StoreRFactor2Settings(JObject settings,string key,int newkey,string filePath)
    {
      if (settings["Input"] is JObject inputSection)
      // Erstellt ein neues JArray [0, 18]
        inputSection[key] = new JArray(0, newkey);
      // 3. Datei formatiert zurückschreiben
      string updatedJson = settings.ToString(Formatting.Indented);
      File.WriteAllText(filePath, updatedJson);
    }

    public static string GetKeyName(int directInputCode)
    {
      // 89 oder 0 ist in rFactor 2 "Nicht belegt"
      if (directInputCode == 89 || directInputCode == 0)
        return "Nicht belegt";

      // DirectInput Scan Code in den lParam für GetKeyNameText umwandeln
      // Bit 16-23: Scan Code
      // Bit 24: Extended-Key-Flag (für Pfeiltasten, Numpad, Enter etc.)
      int scanCode = directInputCode & 0x7F; // Basis-ScanCode isolieren
      bool isExtended = directInputCode > 0x7F || directInputCode == 0x9D || directInputCode == 0xB8;

      int lParam = scanCode << 16;
      if (isExtended)
      {
        lParam |= (1 << 24); // Extended Bit setzen
      }

      StringBuilder sb = new StringBuilder(256);
      int result = GetKeyNameText(lParam, sb, sb.Capacity);

      if (result > 0)
      {
        return sb.ToString();
      }

      return $"Code {directInputCode}"; // Fallback, falls die Taste nicht aufgelöst werden kann
    }

    private void SetButtonText(Button button, JObject controllerSettings, string key)
    {
      if (controllerSettings["Input"] is JObject inputSection)
      {
        var p2pKey = inputSection[key];
        if (p2pKey is JArray array && array.Count > 1)
        {
          // Wert per Index auslesen und in int umwandeln
          int scanCode = array[1].Value<int>();
          int deviceId = array[0].Value<int>();

          if (deviceId == 0)
            button.Content = GetKeyName(scanCode);
        }
      }
    }

    public static int GetDirectInputCode(string keyName)
    {
      if (string.IsNullOrWhiteSpace(keyName) || keyName.Equals("Nicht belegt", StringComparison.OrdinalIgnoreCase))
      {
        return 89; // Standard für unbelegt in rFactor 2
      }

      // 1. Sonder- und Steuertasten prüfen
      int specialCode = GetSpecialKeyScanCode(keyName);
      if (specialCode != -1)
      {
        return specialCode;
      }

      // 2. Einzeltasten (Buchstaben, Zahlen)
      if (keyName.Length == 1)
      {
        char c = keyName[0];
        short vkState = VkKeyScan(c);
        uint vk = (uint)(vkState & 0xFF);

        if (vk != 0xFF)
        {
          uint scanCode = MapVirtualKey(vk, 0); // MAPVK_VK_TO_VSC
          if (scanCode != 0)
          {
            return (int)scanCode;
          }
        }
      }

      return 89; // Fallback
    }

    private static int GetSpecialKeyScanCode(string keyName)
    {
      string normalized = keyName.Trim().ToLower();

      switch (normalized)
      {
        case "nach-oben":
        case "up":
        case "pfeil oben":
          return 200;

        case "nach-unten":
        case "down":
        case "pfeil unten":
          return 208;

        case "nach-links":
        case "left":
        case "pfeil links":
          return 203;

        case "nach-rechts":
        case "right":
        case "pfeil rechts":
          return 205;

        case "eingabe":
        case "enter":
        case "return":
          return 28;

        case "leertaste":
        case "space":
          return 57;

        case "tab":
        case "tabulator":
          return 15;

        case "f1": return 59;
        case "f2": return 60;
        case "f3": return 61;
        case "f4": return 62;
        case "f5": return 63;
        case "f6": return 64;
        case "f7": return 65;
        case "f8": return 66;
        case "f9": return 67;
        case "f10": return 68;
        case "f11": return 87;
        case "f12": return 88;

        default:
          return -1;
      }
    }
    
  }
}
