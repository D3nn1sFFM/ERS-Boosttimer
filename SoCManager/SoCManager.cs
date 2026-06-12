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

namespace SoCManager
{
  public class SoCManager : IPlugin, IDataPlugin
  {
    private int socMode = 2; // 0=OFF, 1=CHARGE (80%), 2=Balanced (100%), 3=Hotlap (No Limit)

    static double batterieVorher = 4000000; // Startwert (voll in Joule)
    private double geladenRunde = 0;
    private double entladenRunde = 0;
    static int lastLap = -1;

    static List<Straight> erkannteGeraden = new List<Straight>();
    static List<Straight> sortierteGeraden = new List<Straight>();
    static double geradeStartPos = 0;
    static bool aufGerade = false;
    static bool lernPhase = true;
    static bool initialized = false;

    // Dynamischer Speicherpfad für die JSON-Dateien
    private string speicherPfad;
    private string sichererDateiname;

    double currentPosition;
    double pedalPosition;
    double speed;
    double batPercent;
    int currentLap;
    string trackName; // Eindeutiger Streckenname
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

    private int aktuellesInGameMapping = 1; // 1 = Aus, 2 = Boost
    private bool tasteWirdGeradeGedrückt = false;

    private bool letzterBefehlWarBoost = false;

    private double boostbudget = 0;
    private double straightweight = 1.5; // Optimiert auf Exponent 1.5 für progressive Verteilung

    private double gespartesBudgetInDieserRunde = 0;
    public PluginManager PluginManager { get; set; }

    public void DataUpdate(PluginManager pluginManager, ref GameData data)
    {
      try
      {
        if (data.GamePaused || data.GameRunning == false)
          return;

        int inPit = data.NewData.IsInPit;

        if (inPit == 1)
        {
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
      //throw new NotImplementedException();
    }

    public void Init(PluginManager pluginManager)
    {
      pluginManager.AttachDelegate("rF2 ERS Mode", typeof(SoCManager), () => socMode);
      pluginManager.AttachDelegate("rF2 ERS Used", typeof(SoCManager), () => entladenRunde);
      pluginManager.AttachDelegate("rF2 ERS Charged", typeof(SoCManager), () => geladenRunde);
      pluginManager.AttachDelegate("rF2 ERS boosting", typeof(SoCManager), () => boosting);
      pluginManager.AttachDelegate("rF2 ERS learning", typeof(SoCManager), () => learning);
      pluginManager.AttachDelegate("rF2 ERS boost budget", typeof(SoCManager), () => boostbudget);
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
          rekuperationsHistorie.Enqueue(geladenRunde);

          if (rekuperationsHistorie.Count > 5)
            rekuperationsHistorie.Dequeue();

          aktuellesRundenBudget = rekuperationsHistorie.Average();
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

      // Verbrauchsmessung des aktuellen Frames vorbereiten
      double verbrauchLetzterFrame = 0;
      double verbrauchInDiesemFrame = Math.Max(0, verbrauchAufAktuellerGerade - verbrauchLetzterFrame);
      verbrauchLetzterFrame = verbrauchAufAktuellerGerade;

      double letztesMaximalesBudget = 0;

      // OPTIMIERUNG 1: Sofortiger Abbruch, wenn kein Vollgas anliegt (schützt SimHub vor Freezes/Verzögerungen)
      if (!lernPhase && pedalPosition >= 0.99 && socMode > 0)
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
              // BUDGET-ROLL-OVER: Wenn wir weniger verbraucht haben als erlaubt, nehmen wir das Gesparte mit
              if (letzteGeradenID != -1 && verbrauchAufAktuellerGerade < letztesMaximalesBudget)
              {
                double ersparnis = letztesMaximalesBudget - verbrauchAufAktuellerGerade;
                gespartesBudgetInDieserRunde += ersparnis;
              }

              verbrauchAufAktuellerGerade = 0;
              verbrauchInDiesemFrame = 0;
              verbrauchLetzterFrame = 0;
              letzteGeradenID = g.StartMeter;
            }

            if (socMode > 0)
            {
              double temporaeresRundenBudget = aktuellesRundenBudget;
              double chargeFaktor = 1.0;
              if (socMode == 3) // Hotlap ignoriert Budgetierungen komplett
              {
                // Erwartete Rekuperation aus der Historie holen (Fallback 20%, falls Historie leer)
                double erwarteteRekuperation = (rekuperationsHistorie.Count > 0) ? rekuperationsHistorie.Average() : 20.0;

                // Gesamtbudget = Aktueller SoC (batPercent) + das was wir beim Bremsen noch dazuladen werden
                temporaeresRundenBudget = batPercent + erwarteteRekuperation;
                chargeFaktor = 1.0; // Bei Hotlap wollen wir 100% verballern
              }
              else if (socMode == 1) // Charge Mode kappen wir das Budget auf 80% der Summe aus aktuellem SoC und erwarteter Rekuperation
                chargeFaktor = 0.8; // Bei Charge wollen wir nur 80% des Budgets nutzen

              if (gesamtGewichtErlaubterGeraden > 0)
              {
                double individuellesGewicht = Math.Pow(g.Length, straightweight);
                double laengenAnteil = individuellesGewicht / gesamtGewichtErlaubterGeraden;
                double basisBudgetFuerDieseGerade = aktuellesRundenBudget * laengenAnteil;

                // Maximales Budget für diese Gerade (Basis + Gespartes) * Skalierung
                double maximalesBudgetFuerDieseGerade = (basisBudgetFuerDieseGerade + gespartesBudgetInDieserRunde) * chargeFaktor;
                letztesMaximalesBudget = maximalesBudgetFuerDieseGerade;

                // PUSH-TO-PASS / DRIVER INTENT ERKENNUNG
                if (!letzterBefehlWarBoost && verbrauchInDiesemFrame > 0.001)
                {
                  if (socMode == 3)
                  {
                    // Im Hotlap-Modus passen wir das temporäre Budget an, damit das System nicht drosselt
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

                bool istStartZielGerade = g.StartMeter > g.EndMeter;

                if (istStartZielGerade)
                {
                  if (verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade)
                    darfBoosten = true;
                }
                else
                {
                  double maximalesRundenBudgetVerfuegbar = (aktuellesRundenBudget + gespartesBudgetInDieserRunde) * chargeFaktor;
                  if (verbrauchAufAktuellerGerade < maximalesBudgetFuerDieseGerade && verbrauchInAktuellerRunde < maximalesRundenBudgetVerfuegbar)
                    darfBoosten = true;
                }

                boostbudget = maximalesBudgetFuerDieseGerade - verbrauchAufAktuellerGerade;
              }

              break; // Gerade gefunden, Foreach verlassen
            }
          }
        }
      }

      // Wenn wir nicht boosten oder außerhalb einer Gerade sind, Frame-Zähler zurücksetzen
      if (!darfBoosten && !boosting)
      {
        verbrauchLetzterFrame = 0;
      }

      boosting = darfBoosten;

      // FLANKENSTEUERUNG / IN-GAME MAPPING AUSFÜHRUNG
      if (boosting && !letzterBefehlWarBoost)
      {
        TriggerMappingWechsel(Keys.F10, true);
      }
      else if (!boosting && letzterBefehlWarBoost)
      {
        TriggerMappingWechsel(Keys.F11, false);
      }
    }
  }
}
