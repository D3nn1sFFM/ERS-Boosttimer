using Newtonsoft.Json;
using Ownskit.Utils;
using SharedClasses;
using SharpDX.DirectInput;
using SimHub.Plugins;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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

    private DeviceManager deviceManager = new DeviceManager();
    private readonly List<SocMode> _modes;

    private List<TrackData> trackdata = new List<TrackData>();
    private readonly DataLoader dataLoader = new DataLoader();

    // V2.2: separate Deployment-Strategien (Track-JSON bleibt unveraendert)
    private string deploymentStrategyPath;
    private readonly Dictionary<string, TrackDeploymentStrategy> deploymentStrategies = new Dictionary<string, TrackDeploymentStrategy>(StringComparer.OrdinalIgnoreCase);
    private List<StraightDeploymentStrategyRow> strategyRows = new List<StraightDeploymentStrategyRow>();
    private StraightDeploymentStrategyRow selectedStrategyRow;
    private bool loadingZoneEditor = false;
    private bool reloadingStrategyTracks = false;
    private DispatcherTimer liveStatusTimer;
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

      liveStatusTimer = new DispatcherTimer();
      liveStatusTimer.Interval = TimeSpan.FromMilliseconds(250);
      liveStatusTimer.Tick += LiveStatusTimer_Tick;
      liveStatusTimer.Start();
      UpdateLiveStatus();
    }

    private void Main_Unloaded(object sender, RoutedEventArgs e)
    {
      if (liveStatusTimer != null)
      {
        liveStatusTimer.Stop();
        liveStatusTimer.Tick -= LiveStatusTimer_Tick;
        liveStatusTimer = null;
      }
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

      ceActive.IsChecked = Plugin.Settings.Enabled;
      teThrottle.Text = Plugin.Settings.ThrottleValue.ToString();

      cePwmMode.IsChecked = Plugin.Settings.UsePedalModulation;
      teThrottlePwm.Text = Plugin.Settings.PwmThrottleValue.ToString();

      teThrottlePwm.Visibility = cePwmMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
      lcThrottleActivationPwm.Visibility = cePwmMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

      // V2.1 Deployment Settings
      ceDryRun.IsChecked = Plugin.Settings.DryRun;
      teGear1.Text = Plugin.Settings.Gear1Deployment.ToString();
      teGear2.Text = Plugin.Settings.Gear2Deployment.ToString();
      teGear3.Text = Plugin.Settings.Gear3Deployment.ToString();
      teGear4.Text = Plugin.Settings.Gear4Deployment.ToString();
      teGear5.Text = Plugin.Settings.Gear5Deployment.ToString();
      teGear6.Text = Plugin.Settings.Gear6Deployment.ToString();
      teGear7.Text = Plugin.Settings.Gear7Deployment.ToString();
      teGear8.Text = Plugin.Settings.Gear8Deployment.ToString();
      ceShiftGuard.IsChecked = Plugin.Settings.ShiftGuardEnabled;
      teShiftGuardMs.Text = Plugin.Settings.ShiftGuardMs.ToString();
      tePwmCycleMs.Text = Plugin.Settings.PwmCycleMs.ToString();
      teStraightWeight.Text = Plugin.Settings.StraightWeight.ToString(CultureInfo.CurrentCulture);

      var targetModeValue = Plugin.Settings.DefaultMode != null
      ? Plugin.Settings.DefaultMode.Mode
      : 0; // Fallback auf 0, wenn null

      // 2. Suche das EXAKTE Objekt direkt AUS der ItemsSource der ComboBox
      var objectFromList = _modes.FirstOrDefault(x => x.Mode == targetModeValue);

      cbDefaultMode.SelectedItem = objectFromList;

      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;

      deploymentStrategyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "strategy");
      ReloadTrackDataForStrategy();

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
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token, button));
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

      // V2.1 Deployment Settings (mit sicheren Grenzen)
      Plugin.Settings.DryRun = ceDryRun.IsChecked ?? true;
      Plugin.Settings.Gear1Deployment = ParsePercent(teGear1.Text, Plugin.Settings.Gear1Deployment);
      Plugin.Settings.Gear2Deployment = ParsePercent(teGear2.Text, Plugin.Settings.Gear2Deployment);
      Plugin.Settings.Gear3Deployment = ParsePercent(teGear3.Text, Plugin.Settings.Gear3Deployment);
      Plugin.Settings.Gear4Deployment = ParsePercent(teGear4.Text, Plugin.Settings.Gear4Deployment);
      Plugin.Settings.Gear5Deployment = ParsePercent(teGear5.Text, Plugin.Settings.Gear5Deployment);
      Plugin.Settings.Gear6Deployment = ParsePercent(teGear6.Text, Plugin.Settings.Gear6Deployment);
      Plugin.Settings.Gear7Deployment = ParsePercent(teGear7.Text, Plugin.Settings.Gear7Deployment);
      Plugin.Settings.Gear8Deployment = ParsePercent(teGear8.Text, Plugin.Settings.Gear8Deployment);
      Plugin.Settings.ShiftGuardEnabled = ceShiftGuard.IsChecked ?? true;
      Plugin.Settings.ShiftGuardMs = ParseBoundedInt(teShiftGuardMs.Text, 0, 1000, Plugin.Settings.ShiftGuardMs);
      Plugin.Settings.PwmCycleMs = ParseBoundedInt(tePwmCycleMs.Text, 20, 1000, Plugin.Settings.PwmCycleMs);
      Plugin.Settings.StraightWeight = ParseBoundedDouble(teStraightWeight.Text, 0.1, 5.0, Plugin.Settings.StraightWeight);

      Plugin.Settings.DefaultMode = cbDefaultMode.SelectedItem as SocMode ?? new SocMode { Mode = 0, Name = "OFF", Value = 0 };

      Plugin.SaveCommonSettings("SocManager", Plugin.Settings);

      BtnApply.Content = "Applied";
      BtnApply.IsEnabled = false;
      BtnRevert.IsEnabled = false;

      SoCManagerPlugin.blockLoad = false;

      // Die automatisch gelernten Track-JSONs sind ab V2.2 in der UI nur noch Basisdaten.
      // Gespeichert werden hier ausschließlich die separaten Fahrer-/Deployment-Strategien.

      // V2.2: Fahrerstrategie getrennt von den automatisch gelernten Trackdaten speichern.
      CommitZoneEditorToSelection();
      SaveAllDeploymentStrategies();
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

    private void V2SettingChanged_Click(object sender, RoutedEventArgs e)
    {
      Tweaks();
    }

    private void V2SettingChanged_TextChanged(object sender, TextChangedEventArgs e)
    {
      Tweaks();
    }

    private int ParsePercent(string text, int fallback)
    {
      return ParseBoundedInt(text, 0, 100, fallback);
    }

    private int ParseBoundedInt(string text, int min, int max, int fallback)
    {
      if (!int.TryParse(text, out int value))
        return fallback;
      return Math.Max(min, Math.Min(max, value));
    }

    private double ParseBoundedDouble(string text, double min, double max, double fallback)
    {
      string normalized = (text ?? string.Empty).Replace(',', '.');
      if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        return fallback;
      return Math.Max(min, Math.Min(max, value));
    }

    private void LiveStatusTimer_Tick(object sender, EventArgs e)
    {
      UpdateLiveStatus();
    }

    private void UpdateLiveStatus()
    {
      if (Plugin == null || tbLiveGear == null)
        return;

      tbLiveGear.Text = $"Gang: {Plugin.LiveGear}";
      tbLiveThrottle.Text = $"Gas: {Plugin.LiveThrottlePercent:F0} %";
      tbLiveSoc.Text = $"SOC: {Plugin.LiveSocPercent:F1} %";
      tbLivePosition.Text = $"Position: {Plugin.LivePositionMeters:F0} m";
      tbLiveRequested.Text = $"Manager will: {Plugin.LiveRequestedDeploymentPercent:F0} % PWM";
      tbLiveShiftGuard.Text = $"ShiftGuard: {(Plugin.LiveShiftGuardActive ? "AKTIV" : "aus")}";
      tbLiveCommand.Text = $"E-Motor Command: {(Plugin.LiveDeploymentCommand ? "AN" : "AUS")}";
      tbLiveDryRun.Text = $"Dry Run: {(Plugin.LiveDryRun ? "AN – keine Tasten" : "AUS – echte Steuerung")}";

      if (Plugin.LiveZoneBaseStart >= 0)
      {
        tbLiveZone.Text = $"Zone Basis {Plugin.LiveZoneBaseStart:F0} → {Plugin.LiveZoneBaseEnd:F0} m | " +
                          $"Deploy {Plugin.LiveZoneDeployStart:F0} → {Plugin.LiveZoneDeployEnd:F0} m | " +
                          $"Priorität {Plugin.LiveZonePriorityPercent} % | Max PWM {Plugin.LiveZoneMaxDeploymentPercent} %";
      }
      else
      {
        tbLiveZone.Text = "Zone: aktuell keine Deployment-Zone";
      }
    }

    private string ResolveTrackDataPath()
    {
      var candidates = new List<string>();

      if (!string.IsNullOrWhiteSpace(SoCManagerPlugin.speicherPfad))
        candidates.Add(SoCManagerPlugin.speicherPfad);

      candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data"));

      string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
      if (!string.IsNullOrWhiteSpace(programFilesX86))
        candidates.Add(Path.Combine(programFilesX86, "SimHub", "SoCManager", "data"));

      // Bevorzugt einen existierenden Ordner, der tatsächlich Track-JSONs enthält.
      foreach (string candidate in candidates.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
      {
        try
        {
          if (Directory.Exists(candidate) && Directory.GetFiles(candidate, "*.json").Length > 0)
            return candidate;
        }
        catch { }
      }

      // Falls noch keine Track-Datei existiert, Standardpfad für die aktuelle Laufzeit verwenden.
      string fallback = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
      if (!Directory.Exists(fallback))
        Directory.CreateDirectory(fallback);
      return fallback;
    }

    private void ReloadTrackDataForStrategy(string preferredTrackName = null)
    {
      // Aktuelle Eingaben zuerst in das In-Memory-Strategieobjekt übernehmen.
      CommitZoneEditorToSelection();

      string previouslySelected = preferredTrackName;
      if (string.IsNullOrWhiteSpace(previouslySelected) &&
          cbStrategyTrack != null &&
          cbStrategyTrack.SelectedItem is TrackData previousTrack)
      {
        previouslySelected = previousTrack.TrackName;
      }

      string dataPath = ResolveTrackDataPath();
      SoCManagerPlugin.speicherPfad = dataPath;

      var loadedTracks = new List<TrackData>();

      try
      {
        foreach (var file in Directory.GetFiles(dataPath, "*.json"))
        {
          try
          {
            var loaded = dataLoader.LoadData<TrackData>(dataPath, Path.GetFileName(file));

            if (loaded == null || !loaded.IsValid())
            {
              SimHub.Logging.Current.Warn($"[V2.2 Strategy] Ungültige Track-Datei übersprungen: {file}");
              continue;
            }

            // Nur für die Anzeige bereinigen. Die Track-JSON selbst wird NICHT verändert.
            loaded.Straights = (loaded.Straights ?? new List<Straight>())
              .Where(s => s != null &&
                          s.Length > 0 &&
                          s.StartMeter >= 0 &&
                          s.EndMeter >= 0)
              .OrderBy(s => s.StartMeter)
              .ToList();

            if (loaded.Straights.Count == 0)
            {
              SimHub.Logging.Current.Warn($"[V2.2 Strategy] Keine gültigen Geraden in: {file}");
              continue;
            }

            loadedTracks.Add(loaded);
          }
          catch (Exception ex)
          {
            SimHub.Logging.Current.Error($"[V2.2 Strategy] Fehler beim Laden der Track-Datei {file}: {ex.Message}");
          }
        }
      }
      catch (Exception ex)
      {
        SimHub.Logging.Current.Error($"[V2.2 Strategy] Track-Verzeichnis konnte nicht gelesen werden: {ex.Message}");
      }

      // Falls mehrere JSON-Dateien denselben TrackName enthalten:
      // immer den Datensatz mit den meisten gültigen Geraden verwenden.
      trackdata = loadedTracks
        .Where(x => x != null)
        .GroupBy(x => x.TrackName, StringComparer.OrdinalIgnoreCase)
        .Select(g => g
          .OrderByDescending(x => x.Straights != null ? x.Straights.Count : 0)
          .First())
        .OrderBy(x => x.TrackName)
        .ToList();

      TrackData toSelect = null;
      if (!string.IsNullOrWhiteSpace(previouslySelected))
      {
        toSelect = trackdata.FirstOrDefault(x =>
          string.Equals(x.TrackName, previouslySelected, StringComparison.OrdinalIgnoreCase));
      }

      if (toSelect == null && trackdata.Count > 0)
        toSelect = trackdata[0];

      reloadingStrategyTracks = true;
      try
      {
        cbStrategyTrack.ItemsSource = null;
        cbStrategyTrack.DisplayMemberPath = "TrackName";
        cbStrategyTrack.ItemsSource = trackdata;
        cbStrategyTrack.SelectedItem = toSelect;
      }
      finally
      {
        reloadingStrategyTracks = false;
      }

      if (tbStrategyDataSource != null)
        tbStrategyDataSource.Text = $"Datenquelle: {dataPath}";

      // Wichtig: Nicht darauf verlassen, dass WPF SelectionChanged beim Reload
      // in der gewünschten Reihenfolge auslöst. Die Tabelle explizit aufbauen.
      LoadTrackIntoStrategyEditor(toSelect);
    }

    private void BtnReloadStrategyTracks_Click(object sender, RoutedEventArgs e)
    {
      ReloadTrackDataForStrategy();
    }

    private string BuildStrategyFileName(string trackName)
    {
      string safe = string.Join("_", (trackName ?? "UnknownTrack").Split(Path.GetInvalidFileNameChars()));
      return safe + ".strategy.json";
    }

    private TrackDeploymentStrategy GetOrLoadDeploymentStrategy(TrackData track)
    {
      if (track == null)
        return null;

      TrackDeploymentStrategy strategy;
      if (!deploymentStrategies.TryGetValue(track.TrackName, out strategy))
      {
        if (string.IsNullOrWhiteSpace(deploymentStrategyPath))
          deploymentStrategyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "strategy");

        strategy = dataLoader.LoadData<TrackDeploymentStrategy>(deploymentStrategyPath, BuildStrategyFileName(track.TrackName));
        if (strategy == null)
        {
          strategy = new TrackDeploymentStrategy
          {
            TrackName = track.TrackName,
            TrackLength = track.TrackLength,
            Zones = new List<StraightDeploymentStrategy>()
          };
        }

        deploymentStrategies[track.TrackName] = strategy;
      }

      // Auch nach einem Track-Reload die vorhandene Fahrerstrategie behalten,
      // aber Länge und neu erkannte Geraden mit den aktuellen Basisdaten synchronisieren.
      strategy.TrackName = track.TrackName;
      strategy.TrackLength = track.TrackLength;
      if (strategy.Zones == null)
        strategy.Zones = new List<StraightDeploymentStrategy>();
      else
        strategy.Zones = strategy.Zones.Where(x => x != null).ToList();

      if (track.Straights != null)
      {
        foreach (var straight in track.Straights.Where(x => x != null))
          strategy.GetOrCreateZone(straight);
      }

      return strategy;
    }

    private void SaveAllDeploymentStrategies()
    {
      if (string.IsNullOrWhiteSpace(deploymentStrategyPath))
        deploymentStrategyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "strategy");

      foreach (var pair in deploymentStrategies)
      {
        try
        {
          dataLoader.SaveData(deploymentStrategyPath, BuildStrategyFileName(pair.Key), pair.Value);
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[V2.2 Strategy] Fehler beim Speichern von {pair.Key}: {ex.Message}");
        }
      }
    }

    private void CbStrategyTrack_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (reloadingStrategyTracks)
        return;

      CommitZoneEditorToSelection();
      LoadTrackIntoStrategyEditor(cbStrategyTrack.SelectedItem as TrackData);
    }

    private void LoadTrackIntoStrategyEditor(TrackData track)
    {
      selectedStrategyRow = null;

      if (track == null || track.Straights == null)
      {
        strategyRows = new List<StraightDeploymentStrategyRow>();
        if (tbStrategyOverview != null)
          tbStrategyOverview.Text = "Keine Streckendaten geladen.";
        if (cbStrategyStraight != null)
          cbStrategyStraight.Items.Clear();
        ClearZoneEditor();

        if (tbStrategyTrackInfo != null)
          tbStrategyTrackInfo.Text = "-";

        return;
      }

      var validStraights = track.Straights
        .Where(straight => straight != null &&
                           straight.Length > 0 &&
                           straight.StartMeter >= 0 &&
                           straight.EndMeter >= 0)
        .OrderBy(straight => straight.StartMeter)
        .ToList();

      if (tbStrategyTrackInfo != null)
        tbStrategyTrackInfo.Text = $"{track.TrackLength:F0} m | {validStraights.Count} Geraden";

      SimHub.Logging.Current.Info(
        $"[V2.2.1 Strategy] {track.TrackName}: {validStraights.Count} Geraden -> " +
        string.Join(", ", validStraights.Select(x => $"{x.StartMeter:F0}-{x.EndMeter:F0}")));

      var strategy = GetOrLoadDeploymentStrategy(track);
      if (strategy == null)
      {
        strategy = new TrackDeploymentStrategy
        {
          TrackName = track.TrackName,
          TrackLength = track.TrackLength,
          Zones = new List<StraightDeploymentStrategy>()
        };
      }

      strategyRows = new List<StraightDeploymentStrategyRow>();
      foreach (var straight in validStraights)
      {
        try
        {
          var zone = strategy.GetOrCreateZone(straight);
          if (zone == null)
          {
            zone = new StraightDeploymentStrategy
            {
              BaseStartMeter = straight.StartMeter,
              BaseEndMeter = straight.EndMeter,
              StartOffsetMeters = 0,
              EndOffsetMeters = 0,
              PriorityPercent = 100,
              MaxDeploymentPercent = 100,
              Enabled = true
            };
          }

          strategyRows.Add(new StraightDeploymentStrategyRow
          {
            BaseStraight = straight,
            Strategy = zone,
            TrackLength = track.TrackLength
          });
        }
        catch (Exception ex)
        {
          SimHub.Logging.Current.Error($"[V2.2.1 Strategy] Gerade {straight.StartMeter:F0}-{straight.EndMeter:F0} konnte nicht vorbereitet werden: {ex.Message}");

          strategyRows.Add(new StraightDeploymentStrategyRow
          {
            BaseStraight = straight,
            Strategy = new StraightDeploymentStrategy
            {
              BaseStartMeter = straight.StartMeter,
              BaseEndMeter = straight.EndMeter,
              PriorityPercent = 100,
              MaxDeploymentPercent = 100,
              Enabled = true
            },
            TrackLength = track.TrackLength
          });
        }
      }

      RefreshStrategyGrid();

      if (strategyRows.Count > 0)
      {
        loadingZoneEditor = true;
        try
        {
          cbStrategyStraight.SelectedIndex = 0;
        }
        finally
        {
          loadingZoneEditor = false;
        }
        selectedStrategyRow = strategyRows[0];
        LoadZoneEditorFromSelection();
      }
      else
      {
        ClearZoneEditor();
      }
    }

    private void CbStrategyStraight_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (loadingZoneEditor)
        return;

      CommitZoneEditorToSelection();

      int index = cbStrategyStraight.SelectedIndex;
      selectedStrategyRow = index >= 0 && index < strategyRows.Count
        ? strategyRows[index]
        : null;

      LoadZoneEditorFromSelection();
    }

    private void LoadZoneEditorFromSelection()
    {
      loadingZoneEditor = true;
      try
      {
        if (selectedStrategyRow == null || selectedStrategyRow.Strategy == null)
        {
          ClearZoneEditor();
          return;
        }

        var row = selectedStrategyRow;
        var strategy = row.Strategy;
        tbZoneBase.Text = $"Erkannte Gerade: {row.BaseStartMeter:F0} → {row.BaseEndMeter:F0} m (Länge {row.Length:F0} m)";
        teZoneStartOffset.Text = strategy.StartOffsetMeters.ToString("0.##", CultureInfo.CurrentCulture);
        teZoneEndOffset.Text = strategy.EndOffsetMeters.ToString("0.##", CultureInfo.CurrentCulture);
        teZonePriority.Text = strategy.PriorityPercent.ToString(CultureInfo.CurrentCulture);
        teZoneMaxDeployment.Text = strategy.MaxDeploymentPercent.ToString(CultureInfo.CurrentCulture);
        ceZoneEnabled.IsChecked = strategy.Enabled;
        UpdateZoneEffectiveText();
      }
      finally
      {
        loadingZoneEditor = false;
      }
    }

    private void ClearZoneEditor()
    {
      loadingZoneEditor = true;
      try
      {
        selectedStrategyRow = null;
        if (tbZoneBase != null) tbZoneBase.Text = "Keine Zone ausgewählt";
        if (tbZoneEffective != null) tbZoneEffective.Text = "Deployment: -";
        if (teZoneStartOffset != null) teZoneStartOffset.Text = "0";
        if (teZoneEndOffset != null) teZoneEndOffset.Text = "0";
        if (teZonePriority != null) teZonePriority.Text = "100";
        if (teZoneMaxDeployment != null) teZoneMaxDeployment.Text = "100";
        if (ceZoneEnabled != null) ceZoneEnabled.IsChecked = false;
      }
      finally
      {
        loadingZoneEditor = false;
      }
    }

    private void CommitZoneEditorToSelection()
    {
      if (loadingZoneEditor || selectedStrategyRow == null || selectedStrategyRow.Strategy == null)
        return;

      var strategy = selectedStrategyRow.Strategy;
      strategy.StartOffsetMeters = ParseBoundedDouble(teZoneStartOffset.Text, -2000, 2000, strategy.StartOffsetMeters);
      strategy.EndOffsetMeters = ParseBoundedDouble(teZoneEndOffset.Text, -2000, 2000, strategy.EndOffsetMeters);
      strategy.PriorityPercent = ParseBoundedInt(teZonePriority.Text, 0, 300, strategy.PriorityPercent);
      strategy.MaxDeploymentPercent = ParseBoundedInt(teZoneMaxDeployment.Text, 0, 100, strategy.MaxDeploymentPercent);
      strategy.Enabled = ceZoneEnabled.IsChecked ?? true;

      UpdateZoneEffectiveText();
      RefreshStrategyGrid();
    }

    private void UpdateZoneEffectiveText()
    {
      if (selectedStrategyRow == null || selectedStrategyRow.Strategy == null)
        return;

      var row = selectedStrategyRow;
      double effectiveStart = DeploymentStrategyMath.NormalizeTrackMeter(row.BaseStartMeter + row.Strategy.StartOffsetMeters, row.TrackLength);
      double effectiveEnd = DeploymentStrategyMath.NormalizeTrackMeter(row.BaseEndMeter + row.Strategy.EndOffsetMeters, row.TrackLength);
      tbZoneEffective.Text = $"Deployment: {effectiveStart:F0} → {effectiveEnd:F0} m | Start {FormatSigned(row.Strategy.StartOffsetMeters)} m | Ende {FormatSigned(row.Strategy.EndOffsetMeters)} m";
    }

    private string FormatSigned(double value)
    {
      return value >= 0 ? "+" + value.ToString("0.##", CultureInfo.CurrentCulture) : value.ToString("0.##", CultureInfo.CurrentCulture);
    }

    private void RefreshStrategyGrid()
    {
      if (tbStrategyOverview == null || cbStrategyStraight == null)
        return;

      int selectedIndex = cbStrategyStraight.SelectedIndex;

      bool oldLoadingState = loadingZoneEditor;
      loadingZoneEditor = true;
      try
      {
        var overviewLines = new List<string>();
        cbStrategyStraight.Items.Clear();

        for (int i = 0; i < strategyRows.Count; i++)
        {
          var row = strategyRows[i];
          if (row == null || row.BaseStraight == null)
            continue;

          string active = row.Enabled ? "AN" : "AUS";
          string line =
            $"{i + 1,2}. Basis {row.BaseStartMeter,5:F0} → {row.BaseEndMeter,5:F0} m | " +
            $"Deploy {row.EffectiveStartMeter,5:F0} → {row.EffectiveEndMeter,5:F0} m | " +
            $"Start {FormatSigned(row.StartOffsetMeters),6} m | Ende {FormatSigned(row.EndOffsetMeters),6} m | " +
            $"Prio {row.PriorityPercent,3}% | PWM {row.MaxDeploymentPercent,3}% | {active}";

          overviewLines.Add(line);
          cbStrategyStraight.Items.Add($"Gerade {i + 1}: {row.BaseStartMeter:F0} → {row.BaseEndMeter:F0} m (Länge {row.Length:F0} m)");
        }

        tbStrategyOverview.Text = overviewLines.Count > 0
          ? string.Join(Environment.NewLine, overviewLines)
          : "Keine gültigen Geraden gefunden.";

        if (strategyRows.Count > 0)
        {
          if (selectedIndex < 0 || selectedIndex >= strategyRows.Count)
            selectedIndex = 0;
          cbStrategyStraight.SelectedIndex = selectedIndex;
        }
      }
      finally
      {
        loadingZoneEditor = oldLoadingState;
      }
    }

    private void ZoneEditorChanged_TextChanged(object sender, TextChangedEventArgs e)
    {
      if (loadingZoneEditor)
        return;
      CommitZoneEditorToSelection();
      Tweaks();
    }

    private void ZoneEditorChanged_Click(object sender, RoutedEventArgs e)
    {
      if (loadingZoneEditor)
        return;
      CommitZoneEditorToSelection();
      Tweaks();
    }

    private void ZoneOffsetButton_Click(object sender, RoutedEventArgs e)
    {
      if (selectedStrategyRow == null || selectedStrategyRow.Strategy == null)
        return;

      var button = sender as Button;
      string tag = button != null ? button.Tag as string : null;
      if (string.IsNullOrWhiteSpace(tag))
        return;

      string[] parts = tag.Split(':');
      if (parts.Length != 2)
        return;

      double delta;
      if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out delta))
        return;

      CommitZoneEditorToSelection();
      if (parts[0] == "Start")
        selectedStrategyRow.Strategy.StartOffsetMeters = Math.Max(-2000, Math.Min(2000, selectedStrategyRow.Strategy.StartOffsetMeters + delta));
      else if (parts[0] == "End")
        selectedStrategyRow.Strategy.EndOffsetMeters = Math.Max(-2000, Math.Min(2000, selectedStrategyRow.Strategy.EndOffsetMeters + delta));

      LoadZoneEditorFromSelection();
      RefreshStrategyGrid();
      Tweaks();
    }

    private void BtnResetZoneStrategy_Click(object sender, RoutedEventArgs e)
    {
      if (selectedStrategyRow == null || selectedStrategyRow.Strategy == null)
        return;

      var strategy = selectedStrategyRow.Strategy;
      strategy.StartOffsetMeters = 0;
      strategy.EndOffsetMeters = 0;
      strategy.PriorityPercent = 100;
      strategy.MaxDeploymentPercent = 100;
      strategy.Enabled = true;

      LoadZoneEditorFromSelection();
      RefreshStrategyGrid();
      Tweaks();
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

          // 4. Deploy-Zonen-Dropdown aus den Basisdaten neu laden und die importierte Strecke auswählen.
          deploymentStrategies.Remove(geladeneStrecke.TrackName);
          ReloadTrackDataForStrategy(geladeneStrecke.TrackName);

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
  }
  
}
