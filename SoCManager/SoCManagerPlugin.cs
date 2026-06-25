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

    private static double batterieVorher = 2000000; // Startwert (voll in Joule)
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
    private double straightweight = 4; // Optimiert auf Exponent 1.5 für progressive Verteilung

    // CancellationTokenSource, um den Task sauber von außen zu stoppen
    private CancellationTokenSource _cts = new CancellationTokenSource();
    private Task controllerTask;

    public string LeftMenuTitle => "rFactor 2 Hybrid Manager";
    public ImageSource PictureIcon => this.ToIcon(Properties.Resources.sdkmenuicon);

    public PluginManager PluginManager { get; set; }

    public SoCManagerSettings Settings;

    private DeviceManager deviceManager = new DeviceManager();

    public void DataUpdate(PluginManager pluginManager, ref GameData data)
    {
      try
      {
        if (data.GamePaused || data.GameRunning == false)
          return;

        int inPit = data.NewData.IsInPit;

        if (inPit == 1)
        {
          Settings = this.ReadCommonSettings("SocManager", () => new SoCManagerSettings());
          // SPEICHERN BEIM EINFAHREN IN DIE BOX ----
          // Wir speichern nur, wenn das Plugin bereits initialisiert war, um Überschreiben beim Connecten zu verhindern
          if (initialized && (!lernPhase || (lernPhase && erkannteGeraden.Count > 0)))
          {
            if (lernPhase)
            {
              // Falls wir in der ersten fliegenden Runde waren, jetzt die Geraden sortieren
              sortierteGeraden = erkannteGeraden.OrderByDescending(g => g.Length).ToList();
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
          socMode = 0; // In der Box: ERS ausschalten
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

        SimHub.Logging.Current.Info($"[Task] Gerät erfolgreich verbunden: {deviceInstance.InstanceName}");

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
            Thread.Sleep(10);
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

        var loadedTrackData = dataLoader.LoadData<TrackData>(speicherPfad, sichererDateiname);

        if (loadedTrackData != null)
        {
          this.trackData = loadedTrackData;
          sortierteGeraden = loadedTrackData.Straights;
          erkannteGeraden = loadedTrackData.Straights;
          lernPhase = false;

          rekuperationsHistorie.Clear();
          if (loadedTrackData.SavedHistory != null)
          {
            foreach (var wert in loadedTrackData.SavedHistory)
              rekuperationsHistorie.Enqueue(wert);

            if (rekuperationsHistorie.Count > 0)
              aktuellesRundenBudget = rekuperationsHistorie.Average();
          }
        }
        else
        {
          sortierteGeraden = new List<Straight>();
          erkannteGeraden = new List<Straight>();
          lernPhase = true;
        }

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
        verbrauchInAktuellerRunde = 0;
        gespartesBudgetInDieserRunde = 0; // Jede Runde startet frisch ohne Altlasten
        outLapIgnored = true;

        if (currentLap > 1 && geladenRunde > 0)
        {
          bool rundeIstGueltig = true;

          // 1. Safety-Car / Boxen-Filter über die Rundenzeit
          // Wenn die letzte Runde im Spiel existiert und registriert wurde
          if (data.OldData != null)
          {
            TimeSpan letzteRundenZeit = data.OldData.LastLapTime;

            // Falls SimHub ein gültiges Best-Lap-Objekt hat, vergleichen wir damit.
            // Wenn die gefahrene Runde mehr als 35% langsamer war als deine Bestzeit -> Safety Car / Dreher!
            if (data.NewData.BestLapTime.TotalSeconds > 0 &&
                letzteRundenZeit.TotalSeconds > (data.NewData.BestLapTime.TotalSeconds * 1.35))
            {
              rundeIstGueltig = false;
              SimHub.Logging.Current.Info($"[SoC-Filter] Runde {currentLap - 1} wegen Safety-Car/Schleichtempo ignoriert ({letzteRundenZeit.TotalSeconds:F1}s).");
            }
          }

          // 2. Statistischer Ausreißer-Filter (nur wenn wir schon Daten zum Vergleichen haben)
          if (rundeIstGueltig && rekuperationsHistorie.Count >= 3)
          {
            double aktuellerDurchschnitt = rekuperationsHistorie.Average();

            // Wenn die Rekuperation dieser Runde mehr als 50% vom gleitenden Durchschnitt abweicht,
            // ist sie erratisch (z.B. schwerer Verbremser, Unfall, Ausritt)
            if (geladenRunde < (aktuellerDurchschnitt * 0.5) || geladenRunde > (aktuellerDurchschnitt * 1.5))
            {
              rundeIstGueltig = false;
              SimHub.Logging.Current.Debug($"[SoC-Filter] Erratischen Rekuperationswert ignoriert: {geladenRunde:F2}% (Schnitt war: {aktuellerDurchschnitt:F2}%)");
            }
          }

          // Wert nur hinzufügen, wenn er alle Filter bestanden hat
          if (rundeIstGueltig)
          {
            rekuperationsHistorie.Enqueue(geladenRunde);

            if (rekuperationsHistorie.Count > 5)
              rekuperationsHistorie.Dequeue();

            aktuellesRundenBudget = rekuperationsHistorie.Average();
          }
          else
          {
            // FALLBACK BEI SCHLECHTEN RUNDEN:
            // Wir behalten einfach das alte 'aktuellesRundenBudget' bei, 
            // damit das System stabil mit den Werten der letzten "guten" Runden weiterrechnet!
            if (aktuellesRundenBudget == 0 && rekuperationsHistorie.Count > 0)
            {
              aktuellesRundenBudget = rekuperationsHistorie.Average();
            }
          }
        }
        else if (aktuellesRundenBudget == 0)
        {
          aktuellesRundenBudget = 20.0; // Fallback fliegende Runde 1
        }

        if (lernPhase && currentLap > 1 && erkannteGeraden.Count > 0)
        {
          double trackLength = data.NewData.TrackLength;

          var zielEndStueck = erkannteGeraden.FirstOrDefault(g => (trackLength - g.EndMeter) < 15);
          var zielStartStueck = erkannteGeraden.FirstOrDefault(g => g.StartMeter < 15);

          if (zielEndStueck != null && zielStartStueck != null && zielEndStueck != zielStartStueck)
          {
            Straight startZielGerade = new Straight()
            {
              StartMeter = zielEndStueck.StartMeter,
              EndMeter = zielStartStueck.EndMeter,
              Length = zielEndStueck.Length + zielStartStueck.Length
            };

            erkannteGeraden.Remove(zielEndStueck);
            erkannteGeraden.Remove(zielStartStueck);
            erkannteGeraden.Add(startZielGerade);
          }

          sortierteGeraden = erkannteGeraden.OrderByDescending(g => g.Length).ToList();
          lernPhase = false;
        }

        // Rundenwechsel: Gesamtgewicht aller bekannten Geraden stur neu berechnen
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
        geladenRunde += diffEnergie * 100;

      batterieVorher = chargeFraction;
    }

    private void LearnPhase(int inPit, GameData data)
    {
      // 5. LERNPHASE: GERADEN ERKENNEN
      // Bedingung: Nahezu Vollgas und über 120 km/h
      bool erfuelltGerade = (pedalPosition >= 95 && speed > 120);
      if (lernPhase && inPit == 0 && outLapIgnored) // In der Boxengasse wird nicht gelernt
      {
        learning = true;
        if (erfuelltGerade && !aufGerade)
        {
          aufGerade = true;
          geradeStartPos = currentPosition;
        }
        else if (!erfuelltGerade && aufGerade)
        {
          aufGerade = false;
          double length = currentPosition - geradeStartPos;

          // Korrektur für den Fall, dass die Gerade über Start/Ziel geht (negativer Wert)
          if (length < 0 && data.NewData.TrackLength > 0)
            length = (data.NewData.TrackLength - geradeStartPos) + currentPosition;

          if (length > 50) // Nur Abschnitte über 50 Meter abspeichern
          {
            // Erstellt ein neues Objekt deiner vorhandenen "Straight"-Struktur
            Straight neueGerade = new Straight()
            {
              StartMeter = geradeStartPos,
              EndMeter = currentPosition,
              Length = length
            };
            erkannteGeraden.Add(neueGerade);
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
            // WECHSEL AUF EINE NEUE GERADE
            if (letzteGeradenID != g.StartMeter)
            {
              // BUDGET-ROLL-OVER: Nur echtes, unverfälschtes Sparen mitnehmen
              if (letzteGeradenID != -1 && verbrauchAufAktuellerGerade < letztesMaximalesBudget)
              {
                double ersparnis = letztesMaximalesBudget - verbrauchAufAktuellerGerade;
                gespartesBudgetInDieserRunde += ersparnis;
              }

              verbrauchAufAktuellerGerade = 0;
              verbrauchInDiesemFrame = 0;
              verbrauchLetzterFrame = 0;
              letzteGeradenID = g.StartMeter;
              budgetFuerDieseGeradeAufgebraucht = false;
            }

            if (socMode > 0)
            {
              double temporaeresRundenBudget = aktuellesRundenBudget;
              double chargeFaktor = 1.0;

              if (socMode == 3) // Hotlap
              {
                double erwarteteRekuperation = (rekuperationsHistorie.Count > 0) ? rekuperationsHistorie.Average() : 20.0;
                temporaeresRundenBudget = batPercent + erwarteteRekuperation;
                chargeFaktor = 1.0;
              }
              else if (socMode == 2) // Balanced Mode (Optimierte Plateau-Regelung)
              {
                if (batPercent >= 80.0)
                {
                  // STUFE 1: Batterie voll -> Volles Rohr leersaugen!
                  chargeFaktor = maxChargeFaktorVolleBatterie; // Nutzt deine Variable (z.B. 1.4)
                }
                else if (batPercent < 80.0 && batPercent >= 20.0)
                {
                  // STUFE 2: Der normale Rennbetrieb
                  // Erst wenn die Batterie unter 78% fällt, sichern wir das 1.0er Budget ab
                  // Das verhindert das Hin- und Herspringen direkt an der 80%-Marke
                  chargeFaktor = 1.0;
                }
                else // batPercent < 20.0
                {
                  // STUFE 3: Die Notbremse unter 20%
                  // Erst wenn wir wieder über 22% rekuperiert haben, schaltet das System zurück auf 1.0
                  chargeFaktor = 0.8;
                }

                // Sicherheits-Begrenzung (Dynamisch gedeckelt auf deinen Maximalwert)
                chargeFaktor = Math.Min(maxChargeFaktorVolleBatterie, Math.Max(0.40, chargeFaktor));
              }
              else if (socMode == 1) // Charge
              {
                chargeFaktor = 0.8;
              }

              if (gesamtGewichtErlaubterGeraden > 0)
              {
                double individuellesGewicht = Math.Pow(g.Length, straightweight);
                double laengenAnteil = individuellesGewicht / gesamtGewichtErlaubterGeraden;
                double basisBudgetFuerDieseGerade = temporaeresRundenBudget * laengenAnteil;

                // Maximales Budget für DIESE Gerade ermitteln
                double maximalesBudgetFuerDieseGerade = (basisBudgetFuerDieseGerade + gespartesBudgetInDieserRunde) * chargeFaktor;
                letztesMaximalesBudget = maximalesBudgetFuerDieseGerade;

                // 1. SCHRITT: Sofortige harte Verriegelung, wenn verbraucht
                if (verbrauchAufAktuellerGerade >= maximalesBudgetFuerDieseGerade)
                {
                  budgetFuerDieseGeradeAufgebraucht = true;
                }

                // 2. SCHRITT: PUSH-TO-PASS / DRIVER INTENT (Nur wenn NICHT aufgebraucht und System nicht eh schon boostet)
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

                // 3. SCHRITT: Boost-Zuweisung auswerten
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
          }
        }
      }

      // Wenn das Budget unter 0 fällt, Boost rigoros kappen
      if (boostbudget <= 0)
        darfBoosten = false;

      // ZUSTANDS-SYNCHRONISIERUNG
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

      // FLANKENSTEUERUNG: Verhindert Tastatur-Spamming in Kurven!
      if (boosting && !letzterBefehlWarBoost && pedalPosition >= 99)
      {
        letzterBefehlWarBoost = true; // Synchron absichern
        TriggerMappingWechsel(Settings.IncrementButton, true);
      }
      else if (!boosting || pedalPosition < 99)
      {
        letzterBefehlWarBoost = false; // Synchron absichern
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

    public System.Windows.Controls.Control GetWPFSettingsControl(PluginManager pluginManager)
    {
      return new SettingsSoCManager(this);
    }
  }
}
