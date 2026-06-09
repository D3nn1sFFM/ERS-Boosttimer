using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GameReaderCommon;
using SharedClasses;
using SimHub.Plugins;

namespace SoCManager
{
  public class SoCManager : IPlugin, IDataPlugin
  {
    private int socMode = 2; // 0=OFF,1=75%,2=50%,3=25%,4=Hotlap
                             // 1. STATISCHE VARIABLEN DEFINIEREN (behalten ihren Wert zwischen den Frames)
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


    private readonly DataLoader dataLoader = new DataLoader();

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
          initialized = false;
          socMode = 0; // In der Box: ERS ausschalten
          outLapIgnored = false;
          learning = false;
          erkannteGeraden = new List<Straight>();
          boosting = false;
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

        double chargeFraction = (double)pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mBatteryChargeFraction");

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
        var trackData = dataLoader.LoadData<TrackData>(speicherPfad, sichererDateiname);

        if (trackData != null)
        {
          this.trackData = trackData;
          sortierteGeraden = trackData.Straights;
          erkannteGeraden = trackData.Straights;
          lernPhase = false; // Strecke bekannt -> Direkt in den Einsatzmodus
        }
        else
        {
          sortierteGeraden = new List<Straight>();
          lernPhase = true;  // Keine Daten -> Wir müssen lernen
        }

        initialized = true;
      }
    }

    private void NewLapFlow(double chargeFraction, GameData data)
    {
      if (currentLap > lastLap)
      {

        outLapIgnored = true;

        if (lernPhase && currentLap > 1 && erkannteGeraden.Count > 0)
        {
          double trackLength = data.NewData.TrackLength;

          // Wir suchen nach den Teilstücken an der Start/Ziel-Linie
          // Ein Teilstück am Ende der Runde endet sehr nah an der Streckenlänge (Toleranz: 15 Meter)
          var zielEndStueck = erkannteGeraden.FirstOrDefault(g => (trackLength - g.EndMeter) < 15);
          // Ein Teilstück am Anfang der Runde startet sehr nah bei 0 (Toleranz: 15 Meter)
          var zielStartStueck = erkannteGeraden.FirstOrDefault(g => g.StartMeter < 15);

          sortierteGeraden = erkannteGeraden.OrderBy(g => g.Length).ToList();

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

          var newTrackData = new TrackData
          {
            TrackName = trackName,
            Straights = sortierteGeraden
          };

          dataLoader.SaveData(speicherPfad,sichererDateiname, newTrackData);
          lernPhase = false;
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
      // 4. VERBRAUCHS- UND REKUPERATIONSBERECHNUNG (In Prozentpunkten für rF2 ERS Used/Charged)
      double diffEnergie = chargeFraction - batterieVorher;
      if (diffEnergie < 0)
      {
        entladenRunde += Math.Abs(diffEnergie) * 100; // In echten Prozentwerten aufaddieren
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
      // 6. ENERGIEVERWALTUNG: Je nach Modus (OFF, 75%, 50%, 25%, Hotlap) die ERS-Nutzung steuern
      // Hier könntest du die Logik implementieren, um basierend auf den erkannten Geraden und dem aktuellen Modus die ERS-Nutzung zu optimieren
      // Zum Beispiel: In Hotlap-Modus könnte die ERS-Nutzung aggressiver sein, während in 25%-Modus eher konservativ gefahren wird
      // 6. EINSATZPHASE: AUTOMATISCHE BOOST-ENTSCHEIDUNG (Dynamisch nach socMode)
      bool darfBoosten = false;

      if (!lernPhase)
      {
        foreach (var g in sortierteGeraden)
        {
          bool autoIstAufGerade = false;

          // FALL A: Normale Gerade (liegt komplett innerhalb der Runde, z.B. von Meter 1000 bis 1500)
          if (g.StartMeter <= g.EndMeter)
          {
            if (currentPosition >= g.StartMeter && currentPosition <= g.EndMeter)
            {
              autoIstAufGerade = true;
            }
          }
          // FALL B: Kombinierte Start/Ziel-Gerade (geht über die Ziellinie, z.B. von Meter 4300 bis Meter 400)
          else
          {
            // Das Auto ist auf der Gerade, wenn es ENTWEDER kurz vor Start/Ziel ist ODER kurz dahinter
            if (currentPosition >= g.StartMeter || currentPosition <= g.EndMeter)
            {
              autoIstAufGerade = true;
            }
          }

          // Wenn das Auto räumlich auf der aktuellen Gerade ist, prüfen wir den ERS-Modus
          if (autoIstAufGerade)
          {
            int erlaubteTopGeraden = 0;

            switch (socMode)
            {
              case 0: erlaubteTopGeraden = 0; break;
              case 1: erlaubteTopGeraden = 1; break;
              case 2: erlaubteTopGeraden = 2; break;
              case 3: erlaubteTopGeraden = 3; break; // In deinem Code stand hier Case 3 = 4, falls beabsichtigt wieder abändern
              case 4: erlaubteTopGeraden = 5; break; // Schaltet alle frei
            }

            // Steuerung über die neu berechnete Kategorie
            if (socMode == 4 ||
               (socMode == 1 && g.Order == 1) ||
               (socMode == 2 && (g.Order == 1 || g.Order == 2)) ||
               (socMode == 3 && (g.Order == 1 || g.Order == 2 || g.Order == 3)))
            {
              darfBoosten = true;
            }

            if (darfBoosten)
            {
              boosting = true;
              break; // Schleife beenden, da wir boosten dürfen
            }
          }

          if (!darfBoosten)
          {
            boosting = false;
            //derate(boost mindern oder ganz abschalten)
          }
        }
      }
    }
  }
}
