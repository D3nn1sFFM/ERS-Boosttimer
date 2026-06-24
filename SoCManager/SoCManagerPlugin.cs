using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using GameReaderCommon;
using SharedClasses;
using SharpDX.DirectInput;
using SimHub.Plugins;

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
    private string speicherPfad;
    private string sichererDateiname;

    private double currentPosition;
    private double pedalPosition;
    private double speed;
    private double batPercent;
    private int currentLap;
    private string trackName; // Eindeutiger Streckenname
    private TrackData trackData = null;
    private bool boosting = false;
    private bool outLapIgnored = false;
    private bool learning = false;
    public static bool blockLoad;

    // ---- NEU: Einstellbarer Maximal-Faktor für volle Batterie ----
    // Hier kannst du den Wert ganz bequem im Code anpassen (z.B. 1.25, 1.35, etc.)
    private double maxChargeFaktorVolleBatterie = 1.30;

    private Queue<double> rekuperationsHistorie = new Queue<double>();

    // Das errechnete Budget für die aktuelle Runde (in Prozent)
    private double aktuellesRundenBudget = 0;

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
    private double straightweight = 3.5; // Optimiert auf Exponent 1.5 für progressive Verteilung
    private enum EnergyMode { charge, boost, balanced };
    private EnergyMode currentEnergyMode = EnergyMode.balanced;

    private Straight letzteGeradeFuerRekoTracking = null;
    private double rekoAufAktuellerBremsphase = 0;

    // CancellationTokenSource, um den Task sauber von außen zu stoppen
    private CancellationTokenSource _cts = new CancellationTokenSource();
    private Task controllerTask;

    public string LeftMenuTitle => "rFactor 2 Hybrid Manager";
    public ImageSource PictureIcon => this.ToIcon(Properties.Resources.sdkmenuicon);

    public PluginManager PluginManager { get; set; }

    public SoCManagerSettings Settings;

    public void DataUpdate(PluginManager pluginManager, ref GameData data)
    {
      try
      {
        if (data.GamePaused || data.GameRunning == false)
          return;

        int inPit = data.NewData.IsInPit;

        if (inPit == 1)
        {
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
              Straights = sortierteGeraden,
              SavedHistory = rekuperationsHistorie.ToList() // Queue für JSON in Liste konvertieren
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

        // 2. AKTUELLE DATEN AUS RFACTOR 2 HOLEN
        // Holt den Prozentwert (0.0 bis 1.0)

        currentPosition = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.TrackPositionMeters");
        pedalPosition = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.Throttle");
        speed = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.SpeedKmh");
        batPercent = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mBatteryChargeFraction") * 100;
        currentLap = (int)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.CompletedLaps");
        trackName = (string)pluginManager.GetPropertyValue("DataCorePlugin.GameData.NewData.TrackId"); // Eindeutiger Streckenname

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

      // Starte den Controller-Task im Hintergrund
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token));
    }

    private void ReadControllerInput(CancellationToken cancellationToken)
    {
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
        return;
      }

      while (!cancellationToken.IsCancellationRequested)
      {
        foreach (var joystick in activeDevices)
        {
          if(!joystick.Information.InstanceName.Equals(Settings.SocModeIncrementDevice) || !joystick.Information.InstanceName.Equals(Settings.SocModeDecrementDevice))
            continue;

          try
          {
            joystick.Poll();
            var state = joystick.GetCurrentState();

            // Buttons auslesen
            for (int i = 0; i < state.Buttons.Length; i++)
            {
              if (state.Buttons[i])
              {
                SimHub.Logging.Current.Debug($"[Input] Button {i} gedrückt!");

                if (Settings.SocModeIncremet != null && i == Settings.SocModeIncremet)
                {
                  IncrementSoCMode(PluginManager, null);
                  SimHub.Logging.Current.Info($"[Input] SoC Mode erhöht: {socMode}");
                }
                else if (Settings.SocModeDecremet != null && i == Settings.SocModeDecremet)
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
          Thread.Sleep(10);
        }
      }

      foreach (var joystick in activeDevices)
      {
        // 5. Aufräumen, wenn die Schleife verlassen wird
        joystick.Unacquire();
        joystick.Dispose();

      }
      directInput.Dispose();

      // Wichtig: Kurze Pause, um die CPU im Hintergrund-Thread zu entlasten
      // Wir nutzen Thread.Sleep, da wir uns in einem synchronen Kontext innerhalb des Tasks befinden
      Thread.Sleep(10);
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
      catch { }
    }

    private void CheckInitialization(double chargeFraction)
    {
      if (!initialized)
      {
        lastLap = currentLap;
        batterieVorher = chargeFraction;

        speicherPfad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
        sichererDateiname = string.Join("_", trackName.Split(Path.GetInvalidFileNameChars())) + ".json";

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

        // Radikale Vereinfachung: Alle Geraden fließen gewichtet ein
        gesamtGewichtErlaubterGeraden = 0;
        foreach (var g in sortierteGeraden)
          gesamtGewichtErlaubterGeraden += Math.Pow(g.Length, straightweight);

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

        gesamtGewichtErlaubterGeraden = 0;
        foreach (var g in sortierteGeraden)
          gesamtGewichtErlaubterGeraden += Math.Pow(g.Length, straightweight);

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

      // Frame-Verbrauch sauber kalkulieren
      double verbrauchInDiesemFrame = Math.Max(0, verbrauchAufAktuellerGerade - verbrauchLetzterFrame);
      verbrauchLetzterFrame = verbrauchAufAktuellerGerade;

      double letztesMaximalesBudget = 0;

      if (!lernPhase && socMode > 0)
      {
        foreach (var g in sortierteGeraden)
        {
          bool autoIstAufGerade = false;

          if (g.StartMeter <= g.EndMeter)
          {
            if (currentPosition >= g.StartMeter && currentPosition <= g.EndMeter)
              autoIstAufGerade = true;
          }
          else
          {
            if (currentPosition >= g.StartMeter || currentPosition <= g.EndMeter)
              autoIstAufGerade = true;
          }

          if (autoIstAufGerade)
          {
            // WECHSEL AUF EINE NEUE GERADE (Triggert exakt einmal beim Befahren)
            if (letzteGeradenID != g.StartMeter)
            {
              // ---- VORHERIGE BREMSPHASE AUSWERTEN ----
              if (letzteGeradeFuerRekoTracking != null && rekoAufAktuellerBremsphase > 0)
              {
                letzteGeradeFuerRekoTracking.RekoHistorie.Add(rekoAufAktuellerBremsphase);

                // Auf 5 Einträge begrenzen
                if (letzteGeradeFuerRekoTracking.RekoHistorie.Count > 5)
                  letzteGeradeFuerRekoTracking.RekoHistorie.RemoveAt(0);

                SimHub.Logging.Current.Debug($"[SoC-Reko] Gerade ab {letzteGeradeFuerRekoTracking.StartMeter:F0}m trackte danach {rekoAufAktuellerBremsphase:F2}% Reko. (Schnitt: {letzteGeradeFuerRekoTracking.RekoHistorie.Average():F2}%)");
              }

              // BUDGET-ROLL-OVER: Nur echtes, unverfälschtes Sparen von der letzten Gerade mitnehmen
              if (letzteGeradenID != -1 && verbrauchAufAktuellerGerade < letztesMaximalesBudget)
              {
                double ersparnis = letztesMaximalesBudget - verbrauchAufAktuellerGerade;
                gespartesBudgetInDieserRunde += ersparnis;
              }

              // Variablen zurücksetzen für die neue Gerade & neue Bremsphase
              rekoAufAktuellerBremsphase = 0;
              letzteGeradeFuerRekoTracking = g;

              verbrauchAufAktuellerGerade = 0;
              verbrauchInDiesemFrame = 0;
              verbrauchLetzterFrame = 0;
              letzteGeradenID = g.StartMeter;
              budgetFuerDieseGeradeAufgebraucht = false;
            }

            if (gesamtGewichtErlaubterGeraden > 0)
            {
              // 1. ANTEILE DER GERADE BERECHNEN (Jetzt ganz am Anfang, damit für alles verfügbar!)
              double individuellesGewicht = Math.Pow(g.Length, straightweight);
              double laengenAnteil = individuellesGewicht / gesamtGewichtErlaubterGeraden;

              double temporaeresRundenBudget = aktuellesRundenBudget;
              double chargeFaktor = 1.0;

              // 2. MODUS-ABHÄNGIGE BERECHNUNG DES CHARGE-FAKTORS
              if (socMode == 3) // Hotlap
              {
                double erwarteteRekuperation = (rekuperationsHistorie.Count > 0) ? rekuperationsHistorie.Average() : 20.0;
                temporaeresRundenBudget = batPercent + erwarteteRekuperation;
                chargeFaktor = 1.0;
              }
              else if (socMode == 2) // Balanced Mode (Deine optimierte State-Machine)
              {
                if (batPercent >= 75.0 || currentEnergyMode == EnergyMode.boost)
                {
                  chargeFaktor = maxChargeFaktorVolleBatterie;
                  currentEnergyMode = EnergyMode.boost;
                }
                else if ((batPercent < 75.0 && batPercent >= 10.0) || currentEnergyMode == EnergyMode.balanced)
                {
                  chargeFaktor = 1.0;
                  currentEnergyMode = EnergyMode.balanced;
                }
                else // Notbremse
                {
                  chargeFaktor = 0.7;
                  currentEnergyMode = EnergyMode.charge;
                }

                // Sicherheits-Begrenzung des Faktors
                chargeFaktor = Math.Min(maxChargeFaktorVolleBatterie, Math.Max(0.40, chargeFaktor));
              }
              else if (socMode == 1) // Charge
              {
                chargeFaktor = 0.8;
              }

              // 3. BASIS-BUDGET ERMITTELN
              double basisBudgetFuerDieseGerade = temporaeresRundenBudget * laengenAnteil;
              double maximalesBudgetFuerDieseGerade = (basisBudgetFuerDieseGerade + gespartesBudgetInDieserRunde) * chargeFaktor;

              // 4. PRÄDIKTIVES FEATURE (Nur im Balanced-Mode bei hoher Batterie)
              // 4. PRÄDIKTIVES FEATURE (Optimiert mit intelligentem Fallback)
              if (socMode == 2 && currentEnergyMode == EnergyMode.boost)
              {
                double erwarteteRekoNachDieserGerade = 0;

                if (g.RekoHistorie != null && g.RekoHistorie.Count > 0)
                {
                  // Option A: Wir haben echte Daten aus den Vorrunden
                  erwarteteRekoNachDieserGerade = g.RekoHistorie.Average();
                }
                else
                {
                  // Option B: Kaltstart! Wir schätzen die Reko basierend auf der Geradenlänge.
                  // Wenn die Runde im Schnitt 15% rekuperiert und diese Gerade 30% der Strecke ausmacht,
                  // erwarten wir hier grob: 15% * 0.30 * 1.5 (Faktor, da lange Geraden oft härtere Bremszonen haben)
                  double geschätzteRundenReko = (rekuperationsHistorie.Count > 0) ? rekuperationsHistorie.Average() : 15.0;
                  erwarteteRekoNachDieserGerade = geschätzteRundenReko * laengenAnteil * 1.5;

                  // Sicherheitsdeckel: Nicht mehr als 10% im ersten Versuch schätzen
                  erwarteteRekoNachDieserGerade = Math.Min(10.0, erwarteteRekoNachDieserGerade);
                }

                // Wenn das geplante Budget kleiner ist als das, was wir (echt oder geschätzt) rekuperieren, anheben!
                if (maximalesBudgetFuerDieseGerade < erwarteteRekoNachDieserGerade)
                {
                  maximalesBudgetFuerDieseGerade = erwarteteRekoNachDieserGerade;
                  SimHub.Logging.Current.Debug($"[SoC-Predictive] Akku voll ({batPercent:F1}%). Erhöhe Budget auf Reko-Wert ({erwarteteRekoNachDieserGerade:F2}%). Datentyp: {(g.RekoHistorie.Count > 0 ? "ECHT" : "SCHÄTZUNG")}");
                }
              }

              letztesMaximalesBudget = maximalesBudgetFuerDieseGerade;

              // 5. SCHRITT 1: Sofortige harte Verriegelung, wenn verbraucht
              if (verbrauchAufAktuellerGerade >= maximalesBudgetFuerDieseGerade)
              {
                budgetFuerDieseGeradeAufgebraucht = true;
              }

              // 6. SCHRITT 2: PUSH-TO-PASS / DRIVER INTENT
              if (!letzterBefehlWarBoost && verbrauchInDiesemFrame > 0.001 && !budgetFuerDieseGeradeAufgebraucht)
              {
                if (socMode == 3)
                {
                  temporaeresRundenBudget += verbrauchInDiesemFrame;
                  maximalesBudgetFuerDieseGerade = ((temporaeresRundenBudget * laengenAnteil) + gespartesBudgetInDieserRunde) * chargeFaktor;
                }
                else
                {
                  aktuellesRundenBudget += verbrauchInDiesemFrame;
                  maximalesBudgetFuerDieseGerade = ((aktuellesRundenBudget * laengenAnteil) + gespartesBudgetInDieserRunde) * chargeFaktor;
                }
                letztesMaximalesBudget = maximalesBudgetFuerDieseGerade;
              }

              // 7. SCHRITT 3: Boost-Zuweisung auswerten
              bool istStartZielGerade = g.StartMeter > g.EndMeter;

              if (istStartZielGerade)
              {
                if (!budgetFuerDieseGeradeAufgebraucht && verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade)
                  darfBoosten = true;
                else
                  darfBoosten = false;
              }
              else
              {
                double maximalesRundenBudgetVerfuegbar = (temporaeresRundenBudget + gespartesBudgetInDieserRunde) * chargeFaktor;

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

              // Live-Budgetanzeige für SimHub berechnen
              boostbudget = Math.Max(0, maximalesBudgetFuerDieseGerade - verbrauchAufAktuellerGerade);
            }

            break; // Gerade verarbeitet, Schleife abbrechen
          }
          else
          {
            // Wenn wir uns nicht auf der Gerade befinden (also in der Kurve/Bremsphase)
            if (socMode == 2)
            {
              if ((batPercent < 75.0 && batPercent > 10.0) && currentEnergyMode != EnergyMode.balanced)
                currentEnergyMode = EnergyMode.balanced;
            }
          }
        }
      }

      // ZUSTANDS-SYNCHRONISIERUNG (Dein originaler Abschluss der Methode ab hier)
      if (!darfBoosten)
      {
        boosting = false;
        boostbudget = 0;
        verbrauchLetzterFrame = 0;
      }
      else
      {
        boosting = true;
      }

      if (boosting && !letzterBefehlWarBoost && pedalPosition >= 99)
      {
        letzterBefehlWarBoost = true;
        TriggerMappingWechsel(Settings.IncrementButton, true);
      }
      else if (!boosting || pedalPosition < 99)
      {
        letzterBefehlWarBoost = false;
        TriggerMappingWechsel(Settings.DecrementButton, false);
      }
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
  }
}
