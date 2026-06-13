using GameReaderCommon;
using SharedClasses;
using SimHub.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Controls;
using System.Windows.Media;
using SharpDX.DirectInput;

namespace SoCManager
{
  public class SoCManagerPlugin : IPlugin, IDataPlugin, IWPFSettingsV2
  {
    private int socMode = 2; // 0=OFF,1=75%,2=50%,3=25%,4=Hotlap
                             // 1. STATISCHE VARIABLEN DEFINIEREN (behalten ihren Wert zwischen den Frames)
    static double batterieVorher = 4000000; // Startwert (voll in Joule)
    private double geladenRunde = 0;
    private double entladenRunde = 0;
    static int lastLap = -1;

    private DirectInput directInput;
    private DeviceInstance deviceInstance;
    private Joystick joystick;

    static List<Straight> erkannteGeraden = new List<Straight>();
    static List<Straight> sortierteGeraden = new List<Straight>();
    static double geradeStartPos = 0;
    static bool aufGerade = false;
    static bool lernPhase = true;
    static bool initialized = false;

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

    private Queue<double> rekuperationsHistorie = new Queue<double>();

    // Das errechnete Budget für die aktuelle Runde (in Prozent)
    private double aktuellesRundenBudget = 0;

    // Tracker für den tatsächlichen Verbrauch in der aktuellen Runde
    private double verbrauchInAktuellerRunde = 0;

    private double gesamtGewichtErlaubterGeraden = 0;

    private double verbrauchAufAktuellerGerade = 0;
    private double letzteGeradenID = -1; // Nutzt StartMeter zur Identifikation

    private readonly DataLoader dataLoader = new DataLoader();

    private bool letzterBefehlWarBoost = false;

    private double boostbudget = 0;
    private double straightweight = 1.3;

    // Virtual Key Codes (Beispiel: 0x26 = Pfeiltaste HOCH, 0x28 = Pfeiltaste RUNTER)
    // Du kannst hier jeden Windows-VK-Code einsetzen, den du in rF2 belegst
    private const ushort KEY_MAP_UP = 0x26;
    private const ushort KEY_MAP_DOWN = 0x28;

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
          // ---- NEU: SPEICHERN BEIM EINFAHREN IN DIE BOX ----
          // Wir speichern nur, wenn das Plugin bereits initialisiert war, um Überschreiben beim Connecten zu verhindern
          if (initialized && (!lernPhase || (lernPhase && erkannteGeraden.Count > 0)))
          {
            if (lernPhase)
            {
              // Falls wir in der ersten fliegenden Runde waren, jetzt die Geraden sortieren
              sortierteGeraden = erkannteGeraden.OrderByDescending(g => g.Length).ToList();

              for (int i = 0; i < sortierteGeraden.Count; i++)
              {
                sortierteGeraden[i].Order = i + 1;
              }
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
          return;
        }
        else
          socMode = 2; 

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
      /*directInput = new DirectInput();

      deviceInstance = directInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)
                                        .FirstOrDefault();

      joystick = new Joystick(directInput, deviceInstance.InstanceGuid);*/

      Settings = this.ReadCommonSettings("SocManager", () => new SoCManagerSettings());

      pluginManager.AttachDelegate("rF2 ERS Mode", typeof(SoCManagerPlugin), () => socMode);
      pluginManager.AttachDelegate("rF2 ERS Used", typeof(SoCManagerPlugin), () => entladenRunde);
      pluginManager.AttachDelegate("rF2 ERS Charged", typeof(SoCManagerPlugin), () => geladenRunde);
      pluginManager.AttachDelegate("rF2 ERS boosting", typeof(SoCManagerPlugin), () => boosting);
      pluginManager.AttachDelegate("rF2 ERS learning", typeof(SoCManagerPlugin), () => learning);
      pluginManager.AttachDelegate("rF2 ERS boost budget", typeof(SoCManagerPlugin), () => boostbudget);

      pluginManager.AddAction("IncrementSoCMode",this.GetType(),IncrementSoCMode);
      pluginManager.AddAction("DecrementSoCMode", this.GetType(), DecrementSoCMode);

      // Starte den Controller-Task im Hintergrund
      controllerTask = Task.Run(() => ReadControllerInput(_cts.Token));

    }

    private void ReadControllerInput(CancellationToken cancellationToken)
    {
      var directInput = new DirectInput();

      // 2. Suche nach Controllern/Lenkrädern
      var deviceInstance = directInput.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly)
                                      .FirstOrDefault();

      if (deviceInstance == null)
      {
        SimHub.Logging.Current.Warn("[Task] Kein kompatibles Gerät gefunden!");
        return;
      }

      SimHub.Logging.Current.Info($"[Task] Gerät erfolgreich verbunden: {deviceInstance.InstanceName}");

      // 3. Erstelle und öffne das Gerät
      var joystick = new Joystick(directInput, deviceInstance.InstanceGuid);
      joystick.Acquire();

      while (!cancellationToken.IsCancellationRequested)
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
      // 5. Aufräumen, wenn die Schleife verlassen wird
      joystick.Unacquire();
      joystick.Dispose();
      directInput.Dispose();
    }

    private void TriggerMappingWechsel(Keys key, bool wirdBoostGesendet)
    {
      letzterBefehlWarBoost = wirdBoostGesendet;

      try
      {
        InputManagerCS.Keyboard.KeyDown(key);
        Thread.Sleep(50); // Hier drin völlig harmlos, da im Hintergrund!
        InputManagerCS.Keyboard.KeyUp(key);
      }
      catch { }
    }

    private void CheckInitialization(double chargeFraction)
    {
      // 3. AUTOMATISCHES LADEN BEIM ERSTEN START (AUS DER BOX)
      if (!initialized)
      {
        lastLap = currentLap;
        batterieVorher = chargeFraction;

        speicherPfad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SoCManager", "data");
        sichererDateiname = string.Join("_", trackName.Split(Path.GetInvalidFileNameChars())) + ".json";
        // Versuchen, gespeicherte Daten für diese Strecke aus SimHub zu lesen
        // Wir nutzen den Streckennamen als Schlüssel für die Datei
        var loadedTrackData = dataLoader.LoadData<TrackData>(speicherPfad, sichererDateiname);

        if (loadedTrackData != null)
        {
          this.trackData = loadedTrackData;
          sortierteGeraden = loadedTrackData.Straights;
          erkannteGeraden = loadedTrackData.Straights;
          lernPhase = false; // Strecke bekannt -> Direkt in den Einsatzmodus

          rekuperationsHistorie.Clear();
          if (loadedTrackData.SavedHistory != null)
          {
            foreach (var wert in loadedTrackData.SavedHistory)
            {
              rekuperationsHistorie.Enqueue(wert);
            }

            if (rekuperationsHistorie.Count > 0)
            {
              aktuellesRundenBudget = rekuperationsHistorie.Average();
            }
          }
        }
        else
        {
          sortierteGeraden = new List<Straight>();
          erkannteGeraden = new List<Straight>();
          lernPhase = true;  // Keine Daten -> Wir müssen lernen
        }

        gesamtGewichtErlaubterGeraden = 0;
        foreach (var g in sortierteGeraden)
        {
          if ((socMode == 1 && g.Order == 1) ||
              (socMode == 2 && (g.Order == 1 || g.Order == 2)) ||
              (socMode == 3 && (g.Order == 1 || g.Order == 2 || g.Order == 3)))
          {
            gesamtGewichtErlaubterGeraden += Math.Pow(g.Length, straightweight);
          }
        }

        initialized = true;
      }
    }

    private void NewLapFlow(double chargeFraction, GameData data)
    {
      if (currentLap > lastLap)
      {
        verbrauchInAktuellerRunde = 0;
        outLapIgnored = true;

        // ---- NEU: BUDGET BERECHNUNG FÜR DIE NÄCHSTE RUNDE ----
        if (currentLap > 1 && geladenRunde > 0)
        {
          rekuperationsHistorie.Enqueue(geladenRunde);

          // Wenn mehr als 5 Runden in der Liste sind, die älteste entfernen
          if (rekuperationsHistorie.Count > 5)
          {
            rekuperationsHistorie.Dequeue();
          }

          // Durchschnitt der letzten max. 5 Runden berechnen
          aktuellesRundenBudget = rekuperationsHistorie.Average();
        }
        else if (aktuellesRundenBudget == 0)
        {
          // Fallback für die allererste fliegende Runde (z.B. pauschal 20% erlaubter Verbrauch)
          aktuellesRundenBudget = 20.0;
        }

        if (lernPhase && currentLap > 1 && erkannteGeraden.Count > 0)
        {
          double trackLength = data.NewData.TrackLength;

          // Wir suchen nach den Teilstücken an der Start/Ziel-Linie
          // Ein Teilstück am Ende der Runde endet sehr nah an der Streckenlänge (Toleranz: 15 Meter)
          var zielEndStueck = erkannteGeraden.FirstOrDefault(g => (trackLength - g.EndMeter) < 15);
          // Ein Teilstück am Anfang der Runde startet sehr nah bei 0 (Toleranz: 15 Meter)
          var zielStartStueck = erkannteGeraden.FirstOrDefault(g => g.StartMeter < 15);

          

          if (zielEndStueck != null && zielStartStueck != null && zielEndStueck != zielStartStueck)
          {
            // Wir erschaffen die kombinierte Start/Ziel-Gerade!
            Straight startZielGerade = new Straight()
            {
              StartMeter = zielEndStueck.StartMeter,
              EndMeter = zielStartStueck.EndMeter,
              Length = zielEndStueck.Length + zielStartStueck.Length
            };

            // Die beiden "halben" Geraden aus der Liste löschen
            erkannteGeraden.Remove(zielEndStueck);
            erkannteGeraden.Remove(zielStartStueck);

            // Die neue, kombinierte Gerade hinzufügen
            erkannteGeraden.Add(startZielGerade);
          }

          sortierteGeraden = erkannteGeraden.OrderByDescending(g => g.Length).ToList();

          for (int i = 0; i < sortierteGeraden.Count; i++)
          {
            // Wir weisen hier basierend auf der gemessenen Länge Kategorien zu
            if (sortierteGeraden[i].Length >= 600)
            {
              sortierteGeraden[i].Order = 1; // Super-Lang (Top-Priorität)
            }
            else if (sortierteGeraden[i].Length >= 300)
            {
              sortierteGeraden[i].Order = 2; // Mittel
            }
            else if (sortierteGeraden[i].Length >= 100)
            {
              sortierteGeraden[i].Order = 3; // Kurz
            }
            else
            {
              sortierteGeraden[i].Order = 4; // Mikro-Gerade
            }

            // Fallback für dein bestehendes "Order"-Feld, falls benötigt
            sortierteGeraden[i].Order = i + 1;
          }
          lernPhase = false;
        }

        // ---- NEU: GERADEN-LÄNGE BEI JEDEM RUNDENWECHSEL AKTUALISIEREN ----
        gesamtGewichtErlaubterGeraden = 0;
        foreach (var g in sortierteGeraden)
        {
          if ((socMode == 1 && (g.Order == 1 || g.Order == 2)) ||
              (socMode == 2 && (g.Order == 1 || g.Order == 2 || g.Order == 3)) ||
              (socMode == 3))
          {
            gesamtGewichtErlaubterGeraden += Math.Pow(g.Length, straightweight);
          }
        }

        // Reset der Rundenstatistiken für die neue Runde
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
        verbrauchInAktuellerRunde += verbrauchInDiesemFrame; // NEU: Für das dynamische Budget

        // NEU: Zählt den Verbrauch spezifisch für die aktuelle Gerade hoch
        verbrauchAufAktuellerGerade += verbrauchInDiesemFrame;
      }
      else if (diffEnergie > 0)
      {
        geladenRunde += diffEnergie * 100;
      }
      batterieVorher = chargeFraction;

    }

    private void LearnPhase(int inPit, GameData data)
    {
      // 5. LERNPHASE: GERADEN ERKENNEN
      // Bedingung: Nahezu Vollgas und über 120 km/h
      bool erfuelltGerade = (pedalPosition >= 0.95 && speed > 120);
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
          {
            length = (data.NewData.TrackLength - geradeStartPos) + currentPosition;
          }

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

      if (!lernPhase)
      {
        foreach (var g in sortierteGeraden)
        {
          bool autoIstAufGerade = false;

          // FALL A: Normale Gerade
          if (g.StartMeter <= g.EndMeter)
          {
            if (currentPosition >= g.StartMeter && currentPosition <= g.EndMeter)
            {
              autoIstAufGerade = true;
            }
          }
          // FALL B: Kombinierte Start/Ziel-Gerade
          else
          {
            if (currentPosition >= g.StartMeter || currentPosition <= g.EndMeter)
            {
              autoIstAufGerade = true;
            }
          }

          // Wenn das Auto räumlich auf der aktuellen Gerade ist
          if (autoIstAufGerade)
          {
            // Reset des Zählers, sobald du auf eine NEUE Gerade fährst
            if (letzteGeradenID != g.StartMeter)
            {
              verbrauchAufAktuellerGerade = 0;
              letzteGeradenID = g.StartMeter;
            }

            bool modusErlaubtGerade = false;
            if (socMode == 1 && (g.Order == 1 || g.Order == 2)) modusErlaubtGerade = true;
            if (socMode == 2 && (g.Order == 1 || g.Order == 2 || g.Order == 3)) modusErlaubtGerade = true;
            if (socMode == 3) modusErlaubtGerade = true; // Hotlap

            if (modusErlaubtGerade)
            {
              if (socMode == 3)
              {
                // Hotlap ignoriert das Budget komplett
                darfBoosten = true;
              }
              else if (gesamtGewichtErlaubterGeraden > 0)
              {
                // ---- NEU: EXPONENTIELLE BUDGET-GEWICHTUNG ----
                double individuellesGewicht = Math.Pow(g.Length, straightweight);
                double laengenAnteil = individuellesGewicht / gesamtGewichtErlaubterGeraden;

                double maximalesBudgetFuerDieseGerade = aktuellesRundenBudget * laengenAnteil;

                bool istStartZielGerade = g.StartMeter > g.EndMeter;

                if (istStartZielGerade)
                {
                  // SONDERREGEL FÜR START/ZIEL: 
                  // Wir ignorieren das Rundenbudget, da es beim Überqueren der Linie auf 0 springt.
                  // Wir boosten stur so lange, bis das exklusive Budget dieser einen Gerade aufgebraucht ist!
                  if (verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade)
                    darfBoosten = true;
                }
                else
                {
                  // Der eigentliche Core-Trigger:
                  if (verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade && verbrauchInAktuellerRunde < aktuellesRundenBudget)
                    darfBoosten = true;
                }
                boostbudget = maximalesBudgetFuerDieseGerade - verbrauchAufAktuellerGerade; // NEU: Zeigt das verbleibende Budget für diese Gerade an
              }

              break; // Gerade identifiziert -> Schleife sofort beenden
            }
          }
        }
      }

      // ---- NEU: ZUWEISUNG ERST HIER AM ENDE FÜR ALLE FRAMES ----
      boosting = darfBoosten;
      bool sollElektroBoostFeuern = darfBoosten && (pedalPosition >= 99);


      if (sollElektroBoostFeuern && !letzterBefehlWarBoost)
      {
        // Wir müssen von Map 1 auf Map 2 hochschalten
        TriggerMappingWechsel(Keys.F10,true);
      }
      else if (!sollElektroBoostFeuern && letzterBefehlWarBoost)
      {
        // Wir müssen von Map 2 zurück auf Map 1 runterschalten
        TriggerMappingWechsel(Keys.F11, false);
      }
      

      if (!boosting)
      {
        // Hier kannst du später ein Derating oder ERS-Abschaltkommando an das Spiel senden
      }
    }

    private void IncrementSoCMode(PluginManager pluginManager, string para)
    {
      socMode++;
      if (socMode > 4) socMode = 0;
    }

    private void DecrementSoCMode(PluginManager pluginManager, string para)
    {
      socMode--;
      if (socMode < 0) socMode = 4;
    }

    public System.Windows.Controls.Control GetWPFSettingsControl(PluginManager pluginManager)
    {
      return new SettingsSoCManager(this);
    }
  }
}
