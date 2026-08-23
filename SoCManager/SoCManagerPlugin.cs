using GameReaderCommon;
using SharedClasses;
using SharpDX.DirectInput;
using SimHub.Plugins;
using SimHub.Plugins.DataPlugins.DataCore;
using SimHub.Plugins.Devices.Registry.RacingFuelAcademy;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;

namespace SoCManager
{
  public class SoCManagerPlugin : IPlugin, IDataPlugin, IWPFSettingsV2
  {
    private int socMode = 2; // 0=OFF, 1=CHARGE (80%), 2=Balanced (100%), 3=Hotlap (No Limit)
    private string SocModeText
    {
      get
      {
        switch (socMode)
        {
          case 0: return "OFF";
          case 1: return "Charge";
          case 2: return "Balanced";
          case 3: return "Hotlap";
          default: return "Unknown";
        }
      }
    }

    private static double batterieVorher = 1500000; // Startwert (voll in Joule)
    private double geladenRunde = 0;
    private double entladenRunde = 0;
    private static int lastLap = -1;

    private DirectInput directInput;
    private DeviceInstance deviceInstance;
    private Joystick joystick;

    private static List<Straight> erkannteGeraden = new List<Straight>();
    private static List<Straight> sortierteGeraden = new List<Straight>();
    private static double geradeStartPos = 0;
    private static bool aufGerade = false;
    private static bool lernPhase = true;
    private static bool initialized = false;

    public double gespartesBudgetInDieserRunde = 0;

    // Dynamischer Speicherpfad für die JSON-Dateien
    public static string speicherPfad;
    public static string sichererDateiname;

    private double currentPosition;
    private double pedalPosition;
    private double speed;
    private double batPercent;
    private int currentLap;
    public static string trackName; // Eindeutiger Streckenname
    private TrackData trackData = null;
    private bool boosting = false;
    private bool outLapIgnored = false;
    private bool learning = false;
    public static bool blockLoad;

    // ---- NEU: Einstellbarer Maximal-Faktor für volle Batterie ----
    // Hier kannst du den Wert ganz bequem im Code anpassen (z.B. 1.25, 1.35, etc.)
    private double maxChargeFaktorVolleBatterie = 1;

    private Queue<double> rekuperationsHistorie = new Queue<double>();

    // Das errechnete Budget für die aktuelle Runde (in Prozent)
    private double aktuellesRundenBudget = 0;

    // Für die interne Logik und Dashboard-Ausgabe
    public double erwarteteRundenRekuperation { get; private set; } = 0.0;
    public double erwartetesGesamtRundenBudget { get; private set; } = 0.0;

    // Tracker für den tatsächlichen Verbrauch in der aktuellen Runde
    private double verbrauchInAktuellerRunde = 0;
    private double gesamtGewichtErlaubterGeraden = 0;

    private double verbrauchAufAktuellerGerade = 0;
    private double letzteGeradenID = -1; // Nutzt StartMeter zur Identifikation
    private bool budgetFuerDieseGeradeAufgebraucht = false; // NEU!

    private readonly DataLoader dataLoader = new DataLoader();
    private bool letzterBefehlWarBoost = false;

    private double boostbudget = 0;
    private double verbrauchLetzterFrame = 0;
    private double straightweight = 2.2; // V2.1: wird aus Settings.StraightWeight geladen
    private enum EnergyMode { charge, boost, balanced };
    private EnergyMode currentEnergyMode = EnergyMode.balanced;

    private Straight letzteGeradeFuerRekoTracking = null;
    private double rekoAufAktuellerBremsphase = 0;

    // CancellationTokenSource, um den Task sauber von außen zu stoppen
    private CancellationTokenSource _cts = new CancellationTokenSource();
    private Task controllerTask;

    //private List<SocMode> modes;

    public string LeftMenuTitle => "rFactor 2 Hybrid Manager";
    public ImageSource PictureIcon => this.ToIcon(Properties.Resources.sdkmenuicon);

    public PluginManager PluginManager { get; set; }

    public SoCManagerSettings Settings;

    private DeviceManager deviceManager = new DeviceManager();
    bool pitExit;
    private double fixesGeradenBudget;

    // Feldebenen-Variablen
    private DateTime letzterPwmWechsel = DateTime.Now;
    private bool pwmMotorZustand = false;

    // =========================================================================
    // TELEMETRIEDATEN ABFRAGEN
    // =========================================================================
    private double aktuellesEngineTorque = 0.0;
    private double maxEngineTorque = 0.0;

    // =========================================================================
    // V2.1 DEPLOYMENT / GANG / SHIFT-GUARD
    // =========================================================================
    private int currentGear = 0;
    private int previousGear = 0;
    private DateTime lastGearChangeUtc = DateTime.MinValue;
    private bool shiftGuardActive = false;
    private double requestedDeploymentPercent = 0.0;
    private bool actualDeploymentCommand = false;
    private double lastAppliedStraightWeight = -1.0;

    // =========================================================================
    // V2.2 TRACK-DEPLOYMENT-STRATEGIE
    // Die automatisch gelernte Track-JSON bleibt unveraendert. Fahrer-Offsets,
    // Prioritaet und Zonenlimit liegen separat unter SoCManager/strategy.
    // =========================================================================
    private TrackDeploymentStrategy activeDeploymentStrategy = null;
    private string activeStrategyFileName = null;
    private string activeStrategyPath = null;
    private DateTime activeStrategyLastWriteUtc = DateTime.MinValue;
    private DateTime lastStrategyFileCheckUtc = DateTime.MinValue;

    private double activeZoneBaseStart = -1;
    private double activeZoneBaseEnd = -1;
    private double activeZoneDeployStart = -1;
    private double activeZoneDeployEnd = -1;
    private int activeZonePriorityPercent = 100;
    private int activeZoneMaxDeploymentPercent = 100;

    // Oeffentliche Live-Werte fuer die WPF-Statusanzeige.
    public int LiveGear => currentGear;
    public double LiveRequestedDeploymentPercent => requestedDeploymentPercent;
    public bool LiveShiftGuardActive => shiftGuardActive;
    public bool LiveDryRun => Settings != null && Settings.DryRun;
    public bool LiveDeploymentCommand => actualDeploymentCommand;
    public double LivePositionMeters => currentPosition;
    public double LiveSocPercent => batPercent;
    public double LiveThrottlePercent => pedalPosition;
    public double LiveZoneBaseStart => activeZoneBaseStart;
    public double LiveZoneBaseEnd => activeZoneBaseEnd;
    public double LiveZoneDeployStart => activeZoneDeployStart;
    public double LiveZoneDeployEnd => activeZoneDeployEnd;
    public int LiveZonePriorityPercent => activeZonePriorityPercent;
    public int LiveZoneMaxDeploymentPercent => activeZoneMaxDeploymentPercent;

    public void DataUpdate(PluginManager pluginManager, ref GameData data)
    {
      try
      {
        if (data.GamePaused || data.GameRunning == false || data.GameInMenu )
          return;

        int inPit = data.NewData.IsInPit;

        if (inPit == 1)
        {
          pitExit = true;
          if(!blockLoad)
            Settings = this.ReadCommonSettings("SocManager", () => new SoCManagerSettings());
          // SPEICHERN BEIM EINFAHREN IN DIE BOX ----
          // Wir speichern nur, wenn das Plugin bereits initialisiert war, um Überschreiben beim Connecten zu verhindern
          if (initialized && (!lernPhase || (lernPhase && erkannteGeraden.Count > 0)))
          {
            if (lernPhase)
            {
              double trackLength = data.NewData.TrackLength;
              VerschmelzeStartZielGerade(trackLength);
              lernPhase = false;
            }

            // Neues TrackData-Objekt mit aktuellen Geraden und der Historie bauen
            var updatedTrackData = new TrackData
            {
              TrackName = trackName,
              Straights = sortierteGeraden.Where(x => !x.Ignore).ToList(),
              SavedHistory = rekuperationsHistorie.ToList(), // Queue für JSON in Liste konvertieren
              TrackLength = data.NewData.TrackLength
            };

            // Einzelnes Objekt sicher im Ordner SoCManager/data abspeichern
            dataLoader.SaveData(speicherPfad, sichererDateiname, updatedTrackData);
            this.trackData = updatedTrackData;
          }

          initialized = false;
          socMode = 0;
          outLapIgnored = false;
          learning = false;
          erkannteGeraden = new List<Straight>();
          boosting = false;
          verbrauchInAktuellerRunde = 0;
          gespartesBudgetInDieserRunde = 0;
          return;
        }

        if(!Settings.Enabled)
          return;

        if (pitExit) 
        { 
          
          socMode = Settings.DefaultMode.Mode;
          pitExit = false;

          if (!data.GameName.Equals("RFactor2"))
          {
            TriggerMappingWechsel(Settings.DecrementButton, false);
            return;
          }

          double summePow = sortierteGeraden.Sum(x => Math.Pow(x.Length, straightweight));
          StringBuilder builder = new StringBuilder();
          foreach (var testG in sortierteGeraden.Where(x => !x.Ignore))
          {
            double powWert = Math.Pow(testG.Length, straightweight);
            double anteil = powWert / summePow;
            var debug = $"[PowerTest] L={testG.Length:F0}m | Weight={straightweight} | Pow={powWert:E2} | Anteil={anteil * 100:F1}%";

            builder.Append(debug);
            SimHub.Logging.Current.Info(debug);
          }
        }
        // 2. AKTUELLE DATEN AUS RFACTOR 2 HOLEN
        // Holt den Prozentwert (0.0 bis 1.0)

        if (!data.GameName.Equals("RFactor2"))
        {
          socMode = 4;
          return;
        }
          

        currentPosition = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.TrackPositionMeters");
        pedalPosition = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.Throttle");
        speed = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.SpeedKmh");
        batPercent = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mBatteryChargeFraction") * 100;
        currentLap = (int)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.CompletedLaps");
        trackName = (string)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.TrackId"); // Eindeutiger Streckenname

        aktuellesEngineTorque = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.EngineTorque");
        maxEngineTorque = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.MaxEngineTorque");

        // Gang robust aus SimHub lesen (je nach Datenquelle kann der Wert als Zahl oder Text kommen)
        currentGear = ReadCurrentGear(pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.Gear"));
        UpdateShiftGuardState();

        double chargeFraction = Math.Round((double)pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mBatteryChargeFraction"),4);

        CheckInitialization(chargeFraction);
       
        NewLapFlow(chargeFraction,data);

        EnergyCalculation(chargeFraction);

        LearnPhase(inPit, data);

        EnergyManagement();
      }
      catch { }
    }

    public void End(PluginManager pluginManager)
    {
      try
      {
        _cts.Cancel();

        try
        {
          controllerTask.GetAwaiter();
        }
        catch (OperationCanceledException)
        {
          // Ausnahme abfangen, da der Task abgebrochen wurde
        }

        this.SaveCommonSettings("SocManager", Settings);
      }
      catch { }
      //throw new NotImplementedException();
    }

    public void Init(PluginManager pluginManager)
    {
      Settings = this.ReadCommonSettings("SocManager", () => new SoCManagerSettings());

      pluginManager.AttachDelegate("rF2 ERS Mode", typeof(SoCManagerPlugin), () => socMode);
      pluginManager.AttachDelegate("rF2 ERS Used", typeof(SoCManagerPlugin), () => entladenRunde);
      pluginManager.AttachDelegate("rF2 ERS Charged", typeof(SoCManagerPlugin), () => geladenRunde);
      pluginManager.AttachDelegate("rF2 ERS boosting", typeof(SoCManagerPlugin), () => boosting);
      pluginManager.AttachDelegate("rF2 ERS learning", typeof(SoCManagerPlugin), () => learning);
      pluginManager.AttachDelegate("rF2 ERS boost budget", typeof(SoCManagerPlugin), () => boostbudget);
      pluginManager.AttachDelegate("rF2 ERS SocMode Text", typeof(SoCManagerPlugin), () => SocModeText);

      // V2.1 Live-Werte für Dash/Deploy-Monitor
      pluginManager.AttachDelegate("rF2 ERS Gear", typeof(SoCManagerPlugin), () => currentGear);
      pluginManager.AttachDelegate("rF2 ERS Requested Deployment", typeof(SoCManagerPlugin), () => Math.Round(requestedDeploymentPercent, 1));
      pluginManager.AttachDelegate("rF2 ERS ShiftGuard", typeof(SoCManagerPlugin), () => shiftGuardActive);
      pluginManager.AttachDelegate("rF2 ERS DryRun", typeof(SoCManagerPlugin), () => Settings != null && Settings.DryRun);
      pluginManager.AttachDelegate("rF2 ERS Deployment Command", typeof(SoCManagerPlugin), () => actualDeploymentCommand);
      pluginManager.AttachDelegate("rF2 ERS Track Position", typeof(SoCManagerPlugin), () => Math.Round(currentPosition, 1));
      pluginManager.AttachDelegate("rF2 ERS Zone Base Start", typeof(SoCManagerPlugin), () => Math.Round(activeZoneBaseStart, 1));
      pluginManager.AttachDelegate("rF2 ERS Zone Base End", typeof(SoCManagerPlugin), () => Math.Round(activeZoneBaseEnd, 1));
      pluginManager.AttachDelegate("rF2 ERS Zone Deploy Start", typeof(SoCManagerPlugin), () => Math.Round(activeZoneDeployStart, 1));
      pluginManager.AttachDelegate("rF2 ERS Zone Deploy End", typeof(SoCManagerPlugin), () => Math.Round(activeZoneDeployEnd, 1));
      pluginManager.AttachDelegate("rF2 ERS Zone Priority", typeof(SoCManagerPlugin), () => activeZonePriorityPercent);
      pluginManager.AttachDelegate("rF2 ERS Zone Max Deployment", typeof(SoCManagerPlugin), () => activeZoneMaxDeploymentPercent);

      // In deiner Init() Methode einfügen:
      this.AttachDelegate("ErwarteteRundenRekuperation", () => Math.Round(erwarteteRundenRekuperation, 2));
      this.AttachDelegate("ErwartetesGesamtRundenBudget", () => Math.Round(erwartetesGesamtRundenBudget, 2));

      // Starte den Controller-Task im Hintergrund
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token));
    }

    private void ReadControllerInput(CancellationToken cancellationToken)
    {
      try
      {
        var deviceNames = new List<string>
        {
          Settings.SocModeIncrementDevice,
          Settings.SocModeDecrementDevice
        };
        var activeDevices = deviceManager.GetFilteredDevices(deviceNames);

        if (activeDevices.Count == 0)
        {
          SimHub.Logging.Current.Warn("[Task] Keine kompatiblen Geräte gefunden!");
          return;
        }

        //SimHub.Logging.Current.Info($"[Task] Gerät erfolgreich verbunden: {deviceInstance.InstanceName}");

        while (!cancellationToken.IsCancellationRequested)
        {
          foreach (var device in activeDevices)
          {
            try
            {
              device.Poll();
              var state = device.GetCurrentState();

              // Buttons auslesen
              for (int i = 0; i < state.Buttons.Length; i++)
              {
                if (state.Buttons[i])
                {
                  SimHub.Logging.Current.Debug($"[Input] Button {i} gedrückt!");

                  if (Settings.SocModeIncremet != null && i == Settings.SocModeIncremet && device.Information.InstanceName.Equals(Settings.SocModeIncrementDevice))
                  {
                    IncrementSoCMode(PluginManager, null);
                    SimHub.Logging.Current.Info($"[Input] SoC Mode erhöht: {socMode}");

                  }
                  else if (Settings.SocModeDecremet != null && i == Settings.SocModeDecremet && device.Information.InstanceName.Equals(Settings.SocModeDecrementDevice))
                  {
                    DecrementSoCMode(PluginManager, null);
                    SimHub.Logging.Current.Info($"[Input] SoC Mode verringert: {socMode}");
                  }
                }
              }
            }
            catch (Exception ex)
            {
              SimHub.Logging.Current.Error($"[Task-Fehler] Fehler beim Lesen des Geräts: {ex.Message}");
              break;
            }

            // Wichtig: Kurze Pause, um die CPU im Hintergrund-Thread zu entlasten
            // Wir nutzen Thread.Sleep, da wir uns in einem synchronen Kontext innerhalb des Tasks befinden
            Thread.Sleep(5);
          }
        }

        foreach (var joystick in activeDevices)
        {
          // 5. Aufräumen, wenn die Schleife verlassen wird
          joystick.Unacquire();
          joystick.Dispose();
        }
        deviceManager.DirectInput.Dispose();
      }
      catch (Exception ex)
      {
        SimHub.Logging.Current.Error($"[Task-Fehler] Unerwarteter Fehler im Controller-Task: {ex.Message}");
      }
    }

    private void TriggerMappingWechsel(System.Windows.Input.Key key, bool wirdBoostGesendet)
    {
      try
      {
        // Konvertierung zu WinForms Keys
        Keys winFormsKey = (Keys)KeyInterop.VirtualKeyFromKey(key);
        InputManagerCS.Keyboard.KeyDown(winFormsKey);
        Thread.Sleep(50); // Hier drin völlig harmlos, da im Hintergrund!
        InputManagerCS.Keyboard.KeyUp(winFormsKey);
      }
      catch (Exception ex)
      {
        SimHub.Logging.Current.Error($"[Task-Fehler] Fehler beim Auslösen der Mapping-Wechsel: {ex.Message}");
      }
    }

    private void CheckInitialization(double chargeFraction)
    {
      if (!initialized)
      {
        lastLap = currentLap;
        batterieVorher = chargeFraction;

        speicherPfad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
        sichererDateiname = string.Join("_", trackName.Split(Path.GetInvalidFileNameChars())) + ".json";

        activeStrategyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "strategy");
        activeStrategyFileName = BuildStrategyFileName(trackName);
        LoadActiveDeploymentStrategy();

        var loadedTrackData = dataLoader.LoadData<TrackData>(speicherPfad, sichererDateiname);

        if (loadedTrackData != null && loadedTrackData.Straights != null && loadedTrackData.Straights.Count != 0)
        {
          this.trackData = loadedTrackData;
          sortierteGeraden = loadedTrackData.Straights;
          erkannteGeraden = loadedTrackData.Straights;
          lernPhase = false;

          rekuperationsHistorie.Clear();
          if (loadedTrackData.SavedHistory != null && loadedTrackData.SavedHistory.Count > 0)
          {
            foreach (var wert in loadedTrackData.SavedHistory)
              rekuperationsHistorie.Enqueue(wert);

            
          }
          else
            rekuperationsHistorie.Enqueue(100.0);
        }
        else
        {
          sortierteGeraden = new List<Straight>();
          erkannteGeraden = new List<Straight>();
          rekuperationsHistorie.Enqueue(100.0);
          lernPhase = true;
        }

        if (rekuperationsHistorie.Count > 0)
          aktuellesRundenBudget = rekuperationsHistorie.Average();

        // V2.2: Laengengewicht * Fahrer-Prioritaet, ohne die Track-JSON zu veraendern.
        gesamtGewichtErlaubterGeraden = CalculateTotalStraightWeight();

        initialized = true;
      }
    }

    private void NewLapFlow(double chargeFraction, GameData data)
    {
      if (currentLap > lastLap)
      {
        if (lernPhase && aufGerade)
        {
          double trackLength = data.NewData.TrackLength;
          // Die Länge geht stur vom Start der Gerade bis zum absoluten Ende der Strecke
          double length = trackLength - geradeStartPos;

          if (length > 50)
          {
            Straight endStueck = new Straight()
            {
              StartMeter = geradeStartPos,
              EndMeter = trackLength, // Nutzt die volle Streckenlänge als Endpunkt
              Length = length
            };
            erkannteGeraden.Add(endStueck);
            SimHub.Logging.Current.Info($"[SoC-Lernphase] Rundenwechsel-Trigger: Endstück der Start-Ziel-Geraden gerettet ({length:F0}m).");
          }

          // WICHTIG: Wir tun so, als ob die Gerade kurz unterbrochen wurde,
          // damit auf der neuen Runde bei 0m sofort ein neues Startstück gelernt werden kann!
          aufGerade = false;
        }

        verbrauchInAktuellerRunde = 0;
        gespartesBudgetInDieserRunde = 0; // Jede Runde startet frisch ohne Altlasten
        outLapIgnored = true;

        if (currentLap > 1 && geladenRunde > 0)
        {
          bool rundeIstGueltig = true;

          // ... (Hier bleibt dein bestehender Safety-Car-Filter komplett unverändert) ...
          if (data.OldData != null)
          {
            TimeSpan letzteRundenZeit = data.OldData.LastLapTime;
            if (data.NewData.BestLapTime.TotalSeconds > 0 && letzteRundenZeit.TotalSeconds > (data.NewData.BestLapTime.TotalSeconds * 1.35))
            {
              rundeIstGueltig = false;
            }
          }

          if (rundeIstGueltig && rekuperationsHistorie.Count >= 3)
          {
            double aktuellerDurchschnitt = rekuperationsHistorie.Average();
            if (geladenRunde < (aktuellerDurchschnitt * 0.5) || geladenRunde > (aktuellerDurchschnitt * 1.5))
            {
              rundeIstGueltig = false;
            }
          }

          if (rundeIstGueltig)
          {
            rekuperationsHistorie.Enqueue(geladenRunde);
            if (rekuperationsHistorie.Count > 5) rekuperationsHistorie.Dequeue();
            aktuellesRundenBudget = rekuperationsHistorie.Average();
          }
        }

        if (lernPhase && currentLap > 2 && erkannteGeraden.Count > 0)
        {
          // In Runde 3 angekommen, verschmelzen wir das gerettete Endstück (aus Runde 1) 
          // mit dem regulär beendeten Startstück (aus Runde 2)
          double trackLength = data.NewData.TrackLength;
          VerschmelzeStartZielGerade(trackLength);
          lernPhase = false;
        }

        gesamtGewichtErlaubterGeraden = CalculateTotalStraightWeight();

        geladenRunde = 0;
        entladenRunde = 0;
        lastLap = currentLap;
        batterieVorher = chargeFraction;
      }
    }

    private void EnergyCalculation(double chargeFraction)
    {
      double diffEnergie = chargeFraction - batterieVorher;
      if (diffEnergie < 0)
      {
        double verbrauchInDiesemFrame = Math.Abs(diffEnergie) * 100;
        entladenRunde += verbrauchInDiesemFrame;
        verbrauchInAktuellerRunde += verbrauchInDiesemFrame;
        verbrauchAufAktuellerGerade += verbrauchInDiesemFrame;
      }
      else if (diffEnergie > 0)
      {
        double geladenInDiesemFrame = diffEnergie * 100;
        geladenRunde += geladenInDiesemFrame;

        // Wenn wir uns im Bremsbereich nach einer Geraden befinden, sammeln wir den Wert
        if (letzteGeradeFuerRekoTracking != null)
        {
          rekoAufAktuellerBremsphase += geladenInDiesemFrame;
        }
      }

      batterieVorher = chargeFraction;
    }

    private void LearnPhase(int inPit, GameData data)
    {
      bool erfuelltGerade = (pedalPosition >= 95 && speed > 120);

      if (lernPhase && inPit == 0 && outLapIgnored)
      {
        learning = true;

        if (erfuelltGerade && !aufGerade)
        {
          aufGerade = true;
          // Wenn wir uns innerhalb der ersten 20 Meter der neuen Runde befinden, 
          // setzen wir den Startpunkt stur auf 0, um lückenlos anzuknüpfen
          geradeStartPos = (currentPosition < 20) ? 0 : currentPosition;
        }
        else if (!erfuelltGerade && aufGerade)
        {
          aufGerade = false;
          double length = currentPosition - geradeStartPos;

          if (length < 0 && data.NewData.TrackLength > 0)
            length = (data.NewData.TrackLength - geradeStartPos) + currentPosition;

          if (length > 50)
          {
            Straight neueGerade = new Straight()
            {
              StartMeter = geradeStartPos,
              EndMeter = currentPosition,
              Length = length
            };
            erkannteGeraden.Add(neueGerade);
            SimHub.Logging.Current.Info($"[SoC-Lernphase] Reguläres Ende: Gerade gelernt von {geradeStartPos:F0}m bis {currentPosition:F0}m (Länge: {length:F0}m).");
          }
        }
      }
      else
        learning = false;
    }

    private void EnergyManagement()
    {
      bool darfBoosten = false;
      StraightDeploymentStrategy activeZoneStrategy = null;

      // Strategy-Datei wird maximal einmal pro Sekunde auf Aenderungen geprueft.
      // Dadurch greifen im SimHub-UI gespeicherte Offsets ohne Neustart.
      ReloadActiveDeploymentStrategyIfChanged();

      // Live-Zonenstatus standardmaessig leeren; wird unten bei Treffer gesetzt.
      activeZoneBaseStart = -1;
      activeZoneBaseEnd = -1;
      activeZoneDeployStart = -1;
      activeZoneDeployEnd = -1;
      activeZonePriorityPercent = 100;
      activeZoneMaxDeploymentPercent = 100;

      // V2.2: Geradengewichtung ist nicht mehr fest im Code verdrahtet.
      // Bei Änderungen im Settings-Fenster wird die Summe einmal neu aufgebaut.
      double configuredStraightWeight = Settings != null ? Settings.StraightWeight : 2.2;
      configuredStraightWeight = Math.Max(0.1, Math.Min(5.0, configuredStraightWeight));
      if (Math.Abs(configuredStraightWeight - lastAppliedStraightWeight) > 0.0001)
      {
        straightweight = configuredStraightWeight;
        gesamtGewichtErlaubterGeraden = CalculateTotalStraightWeight();
        lastAppliedStraightWeight = configuredStraightWeight;
      }

      // 1. Erwartete Rekuperation für die gesamte Runde ermitteln
      if (rekuperationsHistorie != null && rekuperationsHistorie.Count > 0)
      {
        erwarteteRundenRekuperation = rekuperationsHistorie.Average();
      }
      else
      {
        erwarteteRundenRekuperation = 20.0; // Fallback
      }

      // =========================================================================
      // RUNDENBUDGET BESTIMMEN (HOTLAP MODE = 3 VS. STINT/RACE)
      // =========================================================================
      double effizientesRundenBudget = 0;

      if (socMode == 3)
      {
        // HOTLAP MODE (3): Vollgas! Gesamte Batterie + Erwartete Reko stehen zur Verfügung!
        effizientesRundenBudget = batPercent + erwarteteRundenRekuperation;
      }
      else
      {
        // QUALI / STINT MODE (1 & 2): Normales errechnetes Rundenbudget nutzen
        effizientesRundenBudget = aktuellesRundenBudget;
      }

      // Erwartetes komplettes Rundenbudget für Anzeigen
      erwartetesGesamtRundenBudget = effizientesRundenBudget + gespartesBudgetInDieserRunde;

      // Frame-Verbrauch kalkulieren
      double verbrauchInDiesemFrame = Math.Max(0, verbrauchAufAktuellerGerade - verbrauchLetzterFrame);
      verbrauchLetzterFrame = verbrauchAufAktuellerGerade;

      double letztesMaximalesBudget = 0;

      if (!lernPhase && socMode > 0)
      {
        foreach (var g in sortierteGeraden.Where(x => !x.Ignore))
        {
          var zoneStrategy = GetStrategyForStraight(g);
          if (zoneStrategy != null && !zoneStrategy.Enabled)
            continue;

          double trackLengthForStrategy = trackData != null && trackData.TrackLength > 0
            ? trackData.TrackLength
            : 0;

          double deployStart = DeploymentStrategyMath.NormalizeTrackMeter(
            g.StartMeter + (zoneStrategy != null ? zoneStrategy.StartOffsetMeters : 0),
            trackLengthForStrategy);
          double deployEnd = DeploymentStrategyMath.NormalizeTrackMeter(
            g.EndMeter + (zoneStrategy != null ? zoneStrategy.EndOffsetMeters : 0),
            trackLengthForStrategy);

          bool autoIstAufGerade = DeploymentStrategyMath.IsInsideZone(currentPosition, deployStart, deployEnd);

          if (autoIstAufGerade)
          {
            activeZoneStrategy = zoneStrategy;
            activeZoneBaseStart = g.StartMeter;
            activeZoneBaseEnd = g.EndMeter;
            activeZoneDeployStart = deployStart;
            activeZoneDeployEnd = deployEnd;
            activeZonePriorityPercent = zoneStrategy != null ? ClampInt(zoneStrategy.PriorityPercent, 0, 300) : 100;
            activeZoneMaxDeploymentPercent = zoneStrategy != null ? ClampInt(zoneStrategy.MaxDeploymentPercent, 0, 100) : 100;
            // WECHSEL AUF EINE NEUE GERADE (Triggert exakt einmal beim Befahren)
            if (letzteGeradenID != g.StartMeter)
            {
              // ---- VORHERIGE BREMSPHASE AUSWERTEN ----
              if (letzteGeradeFuerRekoTracking != null && rekoAufAktuellerBremsphase > 0)
              {
                letzteGeradeFuerRekoTracking.RekoHistorie.Add(rekoAufAktuellerBremsphase);

                if (letzteGeradeFuerRekoTracking.RekoHistorie.Count > 5)
                  letzteGeradeFuerRekoTracking.RekoHistorie.RemoveAt(0);
              }

              bool istStartZiel = g.StartMeter > g.EndMeter;

              // BUDGET-ROLL-OVER: Nur innerhalb der gleichen Runde Sparguthaben mitnehmen
              if (letzteGeradenID != -1 && !istStartZiel)
              {
                if (verbrauchAufAktuellerGerade < fixesGeradenBudget)
                {
                  // Nur die ungenutzte Differenz der direkt vorherigen Gerade als Sparguthaben mitnehmen
                  gespartesBudgetInDieserRunde = fixesGeradenBudget - verbrauchAufAktuellerGerade;
                }
                else
                {
                  gespartesBudgetInDieserRunde = 0;
                }
              }
              else
              {
                // Auf Start/Ziel oder beim allerersten Start: SPARGUTHABEN IST STRIKT 0!
                gespartesBudgetInDieserRunde = 0;
              }

              // VARIABLEN SAUBER UND STRIKT ZURÜCKSETZEN
              rekoAufAktuellerBremsphase = 0;
              letzteGeradeFuerRekoTracking = g;

              verbrauchAufAktuellerGerade = 0;
              verbrauchInDiesemFrame = 0;
              verbrauchLetzterFrame = 0;

              letzteGeradenID = g.StartMeter;
              budgetFuerDieseGeradeAufgebraucht = false;

              // =========================================================================
              // BUDGET EINMALIG & STARR FÜR DIESE GERADE BERECHNEN
              // =========================================================================
              if (gesamtGewichtErlaubterGeraden > 0)
              {
                // 1. Reinen Anteils-Faktor berechnen
                double priorityFactor = GetPriorityFactor(zoneStrategy);
                double individuellesGewicht = Math.Pow(g.Length, straightweight) * priorityFactor;
                double laengenAnteil = individuellesGewicht / gesamtGewichtErlaubterGeraden;

                // 2. Roh-Budget aus dem dynamischen Rundenbudget ziehen (Hotlap vs Stint)
                double rohesGeradenBudget = effizientesRundenBudget * laengenAnteil;

                // 3. Nur in SOC-Mode 2 (Balanced) greift der Reko-Schutz für Stints
                if (socMode == 2)
                {
                  double erwarteteReko = (g.RekoHistorie != null && g.RekoHistorie.Count > 0)
                      ? g.RekoHistorie.Average()
                      : Math.Min(3.0, ((rekuperationsHistorie.Count > 0) ? rekuperationsHistorie.Average() : 15.0) * laengenAnteil);

                  rohesGeradenBudget = Math.Max(rohesGeradenBudget, erwarteteReko * laengenAnteil);
                }

                // 4. Sparguthaben von Vor-Geraden proportional aufschlagen
                double basisBudget = rohesGeradenBudget + (gespartesBudgetInDieserRunde * laengenAnteil);

                // Charging-Drosselung gilt nur in Stint-Modi (socMode 1 & 2)
                double chargeFaktor = 1.0;
                if (socMode == 1) chargeFaktor = 0.8;
                else if (socMode == 2 && batPercent < 10.0) chargeFaktor = 0.7;

                fixesGeradenBudget = basisBudget * chargeFaktor;

                // 5. Absoluter Batterieschutz
                double maxErlaubt = Math.Max(0.0, batPercent - 0.5);
                if (fixesGeradenBudget > maxErlaubt && socMode != 3)
                {
                  // Im Stint kappen (damit kein Abbruch entsteht), bei Hotlap (3) lassen wir das volle Budget frei!
                  fixesGeradenBudget = maxErlaubt;
                }

                SimHub.Logging.Current.Debug($"[FIX-BUDGET Mode:{socMode}] Gerade:{g.StartMeter}m | Länge:{g.Length}m | Anteilsfaktor:{laengenAnteil:F3} | Budget:{fixesGeradenBudget:F2}%");
              }
            }

            // Während der Fahrt auf dieser Gerade gilt starr das fixierte Budget!
            double maximalesBudgetFuerDieseGerade = fixesGeradenBudget;
            letztesMaximalesBudget = maximalesBudgetFuerDieseGerade;

            // SCHRITT 1: Sofortige Verriegelung, wenn das fixesGeradenBudget verbraucht ist
            if (verbrauchAufAktuellerGerade >= maximalesBudgetFuerDieseGerade)
            {
              budgetFuerDieseGeradeAufgebraucht = true;
            }

            // SCHRITT 2: Boost-Zuweisung auswerten
            bool istStartZielGerade = g.StartMeter > g.EndMeter;

            if (istStartZielGerade || socMode == 3)
            {
              // Im Hotlap Mode 3 (oder auf Start/Ziel) zählt NUR das Geradenbudget!
              if (!budgetFuerDieseGeradeAufgebraucht && verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade)
                darfBoosten = true;
              else
                darfBoosten = false;
            }
            else
            {
              double chargeFaktor = 1.0;
              if (socMode == 1) chargeFaktor = 0.8;
              else if (socMode == 2 && batPercent < 10.0) chargeFaktor = 0.7;

              double maximalesRundenBudgetVerfuegbar = (effizientesRundenBudget + gespartesBudgetInDieserRunde) * chargeFaktor;

              if (!budgetFuerDieseGeradeAufgebraucht &&
                  verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade &&
                  verbrauchInAktuellerRunde < maximalesRundenBudgetVerfuegbar)
              {
                darfBoosten = true;
              }
              else
              {
                budgetFuerDieseGeradeAufgebraucht = true;
                darfBoosten = false;
              }
            }

            // Live-Budgetanzeige für SimHub
            boostbudget = Math.Max(0, maximalesBudgetFuerDieseGerade - verbrauchAufAktuellerGerade);

            break; // Gerade verarbeitet, Schleife abbrechen
          }
          else
          {
            if (socMode == 2)
            {
              if (batPercent < 10.0 && currentEnergyMode != EnergyMode.charge)
                currentEnergyMode = EnergyMode.charge;
              else if (batPercent >= 10.0 && currentEnergyMode != EnergyMode.balanced)
                currentEnergyMode = EnergyMode.balanced;
            }
          }
        }
      }

      // =========================================================================
      // V2.1 BOOST-AUSLÖSUNG
      // 1) bestehende Pedal-/Torque-Fill-Logik erzeugt einen Basis-Duty-Cycle
      // 2) Ganglimit begrenzt diesen Duty-Cycle
      // 3) ShiftGuard setzt ihn während des Gangwechsels kurz auf 0
      // 4) ein EIN/AUS-State verhindert unnötige Up/Down-Befehle
      // =========================================================================
      double basisDutyCycle = 0.0;

      if (darfBoosten)
      {
        if (Settings.UsePedalModulation)
        {
          if (pedalPosition >= 99.0)
          {
            basisDutyCycle = 1.0;
          }
          else if (pedalPosition >= Settings.PwmThrottleValue)
          {
            basisDutyCycle = BerechneLinearisiertesTorqueFilling(
                pedalPosition,
                aktuellesEngineTorque,
                maxEngineTorque,
                Settings.PwmThrottleValue
            );
          }
        }
        else if (pedalPosition >= Settings.ThrottleValue)
        {
          basisDutyCycle = 1.0;
        }
      }

      double gearLimit = GetGearDeploymentFactor(currentGear);
      double zoneLimit = activeZoneStrategy != null
        ? ClampInt(activeZoneStrategy.MaxDeploymentPercent, 0, 100) / 100.0
        : 1.0;

      // V2.2: Gang und Zone sind echte LIMITS.
      // Beispiel: Torque-Fill will 30 %, Ganglimit ist 45 % -> 30 % bleiben erhalten.
      // Will der Manager 80 %, begrenzt Gang 3 auf 45 %.
      double finalDutyCycle = Math.Min(basisDutyCycle, Math.Min(gearLimit, zoneLimit));

      if (shiftGuardActive)
        finalDutyCycle = 0.0;

      finalDutyCycle = Math.Max(0.0, Math.Min(1.0, finalDutyCycle));
      requestedDeploymentPercent = finalDutyCycle * 100.0;

      int pwmCycleMs = Settings != null ? Settings.PwmCycleMs : 100;
      pwmCycleMs = Math.Max(20, Math.Min(1000, pwmCycleMs));
      bool sollBoostenAnSein = BerechnePwmAusDutyCycle(finalDutyCycle, pwmCycleMs);

      boosting = sollBoostenAnSein;

      // DRY RUN: Berechnung und Live-Werte laufen weiter, aber es werden keine
      // Tastendrücke an rFactor 2 gesendet. Der Command-State bleibt AUS, damit
      // beim späteren Deaktivieren von Dry Run sauber ein Up-Befehl ausgelöst wird.
      if (Settings != null && Settings.DryRun)
      {
        letzterBefehlWarBoost = false;
        actualDeploymentCommand = false;
        return;
      }

      // =========================================================================
      // TASTEN-TRIGGERSYNCHRONISATION
      // =========================================================================
      if (sollBoostenAnSein)
      {
        TriggerMappingWechsel(Settings.IncrementButton, true);
        letzterBefehlWarBoost = true;
        actualDeploymentCommand = true;
      }
      else if (!sollBoostenAnSein && letzterBefehlWarBoost)
      {
        TriggerMappingWechsel(Settings.DecrementButton, false);
        letzterBefehlWarBoost = false;
        actualDeploymentCommand = false;
      }
      else
      {
        actualDeploymentCommand = letzterBefehlWarBoost;
      }
    }

    /// <summary>
    /// Liest den Gang robust aus einem SimHub-Property-Wert.
    /// N/R werden als 0 behandelt.
    /// </summary>
    private int ReadCurrentGear(object rawGear)
    {
      if (rawGear == null) return 0;

      try
      {
        if (rawGear is int intGear) return intGear;
        if (rawGear is long longGear) return (int)longGear;
        if (rawGear is short shortGear) return shortGear;
        if (rawGear is byte byteGear) return byteGear;

        string text = rawGear.ToString().Trim();
        if (string.Equals(text, "N", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "R", StringComparison.OrdinalIgnoreCase))
          return 0;

        if (int.TryParse(text, out int parsed))
          return parsed;
      }
      catch { }

      return 0;
    }

    /// <summary>
    /// Erkennt Gangwechsel und hält das Deployment für die konfigurierte Zeit zurück.
    /// </summary>
    private void UpdateShiftGuardState()
    {
      if (currentGear > 0 && previousGear > 0 && currentGear != previousGear)
      {
        lastGearChangeUtc = DateTime.UtcNow;
      }

      if (currentGear > 0)
        previousGear = currentGear;

      if (Settings == null || !Settings.ShiftGuardEnabled || Settings.ShiftGuardMs <= 0)
      {
        shiftGuardActive = false;
        return;
      }

      shiftGuardActive = (DateTime.UtcNow - lastGearChangeUtc).TotalMilliseconds < Settings.ShiftGuardMs;
    }

    /// <summary>
    /// Liefert das in SimHub einstellbare Deployment-Limit des aktuellen Gangs.
    /// </summary>
    private double GetGearDeploymentFactor(int gear)
    {
      if (Settings == null) return 1.0;

      int percent;
      switch (gear)
      {
        case 1: percent = Settings.Gear1Deployment; break;
        case 2: percent = Settings.Gear2Deployment; break;
        case 3: percent = Settings.Gear3Deployment; break;
        case 4: percent = Settings.Gear4Deployment; break;
        case 5: percent = Settings.Gear5Deployment; break;
        case 6: percent = Settings.Gear6Deployment; break;
        case 7: percent = Settings.Gear7Deployment; break;
        case 8: percent = Settings.Gear8Deployment; break;
        default: percent = 0; break;
      }

      percent = Math.Max(0, Math.Min(100, percent));
      return percent / 100.0;
    }

    private string BuildStrategyFileName(string name)
    {
      string safe = string.Join("_", (name ?? "UnknownTrack").Split(Path.GetInvalidFileNameChars()));
      return safe + ".strategy.json";
    }

    private void LoadActiveDeploymentStrategy()
    {
      try
      {
        if (string.IsNullOrWhiteSpace(activeStrategyPath) || string.IsNullOrWhiteSpace(activeStrategyFileName))
        {
          activeDeploymentStrategy = null;
          return;
        }

        var loaded = dataLoader.LoadData<TrackDeploymentStrategy>(activeStrategyPath, activeStrategyFileName);
        activeDeploymentStrategy = loaded;

        string fullPath = Path.Combine(activeStrategyPath, activeStrategyFileName);
        activeStrategyLastWriteUtc = File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath) : DateTime.MinValue;
        lastAppliedStraightWeight = -1.0;
      }
      catch (Exception ex)
      {
        activeDeploymentStrategy = null;
        SimHub.Logging.Current.Warn($"[V2.2 Strategy] Strategie konnte nicht geladen werden: {ex.Message}");
      }
    }

    private void ReloadActiveDeploymentStrategyIfChanged()
    {
      if ((DateTime.UtcNow - lastStrategyFileCheckUtc).TotalMilliseconds < 1000)
        return;

      lastStrategyFileCheckUtc = DateTime.UtcNow;

      try
      {
        if (string.IsNullOrWhiteSpace(activeStrategyPath) || string.IsNullOrWhiteSpace(activeStrategyFileName))
          return;

        string fullPath = Path.Combine(activeStrategyPath, activeStrategyFileName);
        DateTime currentWrite = File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath) : DateTime.MinValue;
        if (currentWrite != activeStrategyLastWriteUtc)
          LoadActiveDeploymentStrategy();
      }
      catch { }
    }

    private StraightDeploymentStrategy GetStrategyForStraight(Straight straight)
    {
      if (activeDeploymentStrategy == null || activeDeploymentStrategy.Zones == null || straight == null)
        return null;

      return activeDeploymentStrategy.Zones.FirstOrDefault(x =>
        Math.Abs(x.BaseStartMeter - straight.StartMeter) < 0.5 &&
        Math.Abs(x.BaseEndMeter - straight.EndMeter) < 0.5);
    }

    private double GetPriorityFactor(StraightDeploymentStrategy strategy)
    {
      if (strategy == null) return 1.0;
      if (!strategy.Enabled) return 0.0;
      return ClampInt(strategy.PriorityPercent, 0, 300) / 100.0;
    }

    private double CalculateTotalStraightWeight()
    {
      if (sortierteGeraden == null)
        return 0;

      double total = 0;
      foreach (var straight in sortierteGeraden.Where(x => !x.Ignore))
      {
        var strategy = GetStrategyForStraight(straight);
        if (strategy != null && !strategy.Enabled)
          continue;

        total += Math.Pow(straight.Length, straightweight) * GetPriorityFactor(strategy);
      }
      return total;
    }

    private int ClampInt(int value, int min, int max)
    {
      return Math.Max(min, Math.Min(max, value));
    }

    private void IncrementSoCMode(PluginManager pluginManager, string para)
    {
      socMode++;
      if (socMode > 3) socMode = 0;
      Thread.Sleep(500);
    }

    private void DecrementSoCMode(PluginManager pluginManager, string para)
    {
      socMode--;
      if (socMode < 0) socMode = 3;
      Thread.Sleep(500);
    }

    private void VerschmelzeStartZielGerade(double trackLength)
    {
      if (erkannteGeraden.Count < 2) return;

      // 1. Finde das Endstück (endet weniger als 25 Meter vor dem Rundenende)
      var zielEndStueck = erkannteGeraden.FirstOrDefault(g => (trackLength - g.EndMeter) < 25);

      // 2. Finde das Startstück (beginnt weniger als 25 Meter nach dem Rundenstart)
      var zielStartStueck = erkannteGeraden.FirstOrDefault(g => g.StartMeter < 25);

      // Wenn beide Stücke existieren und es nicht fälschlicherweise dieselbe Gerade ist
      if (zielEndStueck != null && zielStartStueck != null && zielEndStueck != zielStartStueck)
      {
        SimHub.Logging.Current.Info($"[SoC-Lernphase] Start-Ziel-Gerade erkannt! Verschmelze Endstück ({zielEndStueck.Length:F0}m) und Startstück ({zielStartStueck.Length:F0}m).");

        Straight startZielGerade = new Straight()
        {
          StartMeter = zielEndStueck.StartMeter, // Startet ganz normal auf der alten Runde
          EndMeter = zielStartStueck.EndMeter,   // Endet auf der neuen Runde
          Length = zielEndStueck.Length + zielStartStueck.Length
        };

        // Altes Stückwerk entfernen und die neue kombinierte Gerade hinzufügen
        erkannteGeraden.Remove(zielEndStueck);
        erkannteGeraden.Remove(zielStartStueck);
        erkannteGeraden.Add(startZielGerade);

        // Listen neu sortieren und Gewichte aktualisieren
        sortierteGeraden = erkannteGeraden.OrderByDescending(g => g.Length).ToList();
      }
    }

    public System.Windows.Controls.Control GetWPFSettingsControl(PluginManager pluginManager)
    {
      return new SettingsSoCManager(this);
    }

    /// <summary>
    /// Steuert das Ein-/Ausschalten basierend auf einem Duty Cycle (0.0 bis 1.0).
    /// </summary>
    /// <param name="dutyCycle">Soll-Einschaltdauer von 0.0 (0%) bis 1.0 (100%)</param>
    /// <param name="zyklusDauerMs">Periodendauer in Millisekunden (Standard 100ms)</param>
    private bool BerechnePwmAusDutyCycle(double dutyCycle, int zyklusDauerMs = 100)
    {
      // Begrenzt den Wert auf den Bereich 0.0 bis 1.0
      dutyCycle = Math.Max(0.0, Math.Min(1.0, dutyCycle));

      // 0% -> Dauerhaft Aus
      if (dutyCycle <= 0.0) return false;

      // 100% -> Dauerhaft An (kein Timer-Overhead)
      if (dutyCycle >= 1.0) return true;

      double vergangeneZeitMs = (DateTime.Now - letzterPwmWechsel).TotalMilliseconds;

      // Neustart des PWM-Zyklus nach Ablauf der Zyklenzeit
      if (vergangeneZeitMs >= zyklusDauerMs)
      {
        letzterPwmWechsel = DateTime.Now;
        vergangeneZeitMs = 0;
      }

      double anZeitMs = zyklusDauerMs * dutyCycle;

      return vergangeneZeitMs < anZeitMs;
    }

    /// <summary>
    /// Füllt das Drehmoment-Defizit des Verbrenners bei Teillast präzise auf,
    /// basierend auf dem maximalen Motordrehmoment aus der Telemetrie.
    /// </summary>
    private double BerechneLinearisiertesTorqueFilling(
        double pedalPosition,
        double aktuellesEngineTorque,
        double maxEngineTorque,
        double pedalSchwelle)
    {
      // 1. Unter der Schwelle: E-Motor bleibt aus
      if (pedalPosition < pedalSchwelle)
        return 0.0;

      // 2. VOLLGAS-BYPASS (>= 99%): 100% Dauer-Boost (Verbrenner 100% + E-Motor 100%)
      if (pedalPosition >= 99.0)
        return 1.0;

      // Plausibilitäts-Schutz: Falls die Telemetrie noch keinen Max-Wert liefert
      double sicheresMaxTorque = maxEngineTorque > 0 ? maxEngineTorque : 1.0;

      // 3. Soll-Drehmoment berechnen (z. B. 60% Pedal = 60% des maximalen Drehmoments)
      double pedalProzent = pedalPosition / 100.0;
      double zielGesamtTorque = sicheresMaxTorque * pedalProzent;

      // 4. Drehmoment-Lücke ermitteln
      double drehmomentLuecke = zielGesamtTorque - aktuellesEngineTorque;

      // Wenn der Verbrenner das geforderte Drehmoment bereits liefert: E-Motor AUS
      if (drehmomentLuecke <= 0)
        return 0.0;

      // 5. Nur die exakte Lücke über die E-Motor Taktung ausgleichen
      double eMotorSollTaktung = drehmomentLuecke / sicheresMaxTorque;

      // Auf den Bereich 0.0 bis 1.0 beschränken
      return Math.Min(1.0, Math.Max(0.0, eMotorSollTaktung));
    }
  }
}
