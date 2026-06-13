using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Timers;
using System.Windows.Forms;
using GameReaderCommon;
using InputManagerCS;
using SharedClasses;
using SimHub.Plugins;
using System.Windows.Threading;

namespace ERS_Boosttimer
{
  public class ERSTimePlugin : IPlugin, IDataPlugin
  {
    private int currentLap = -1;
    private double batteryStart = 0;
    private double batteryChargeGained = 0;
    private double lastBatteryLevel = 0;
    private double batteryChargeByLap = 0;
    private double batteryUsedByLap = 0;
    int i = 0;
    List<double> avgRecharge = new List<double>();
    private double avgRechargeByLap=0;
    private double balancedBattery = 0;
    private double boostTime = 0;
    private bool _isPressing = false;
    private double throttlePosition = 0;
    private double trackPercentage = 0;

    private const double MIN_BOOST_SECONDS = 1.0;
    private const double HYSTERESIS = 0.03;

    private bool boostPressed = false;
    private Stopwatch boostTimer = new Stopwatch();
    private Stopwatch minBoostTimer = new Stopwatch();

    private double speed = 0;

    private bool alreadyPressed = false;

    private int socMode = 2; // 0=OFF,1=75%,2=50%,3=25%,4=Hotlap

    public PluginManager PluginManager { get; set; }

    public void Init(PluginManager pluginManager)
    {
      pluginManager.AttachDelegate("rF2 ERS Charge", typeof(ERSTimePlugin), () => batteryChargeByLap);
      pluginManager.AttachDelegate("rF2 ERS Used", typeof(ERSTimePlugin), () => batteryUsedByLap);
      pluginManager.AttachDelegate("rF2 ERS Average", typeof(ERSTimePlugin), () => avgRechargeByLap);
      pluginManager.AttachDelegate("rF2 ERS Balanced", typeof(ERSTimePlugin), () => balancedBattery);
      pluginManager.AttachDelegate("rF2 ERS Boost Time", typeof(ERSTimePlugin), () => GetBoostTime());
      pluginManager.AttachDelegate("rF2 ERS Mode", typeof(ERSTimePlugin), () => socMode);

      List<BoostZone> zones = new List<BoostZone>
      {
        new BoostZone{ StartPercent = 0.18, EndPercent = 0.26, Priority = 3, SpeedCutoff = 340 },
        new BoostZone{ StartPercent = 0.54, EndPercent = 0.61, Priority = 2, SpeedCutoff = 300 },
        new BoostZone{ StartPercent = 0.75, EndPercent = 0.82, Priority = 1, SpeedCutoff = 300 },
      };

      /*try 
      {
        _timer = new Timer(5000); // 5 Sekunden
        _timer.Elapsed += async (s, e) =>
        {
          if (_isPressing) return;

          _isPressing = true;
          try
          {
            InputSimulator simulator = new InputSimulator();

            var end = DateTime.UtcNow.AddSeconds(2);
            bool available = false;
            while (true)
            {
              available = throttlePosition > 0.99;
              if (available) 
              {
                Console.WriteLine("on");
                // Dein Code
                PressKey();
              }
            }

          }
          finally
          {
            _isPressing = false;
          }
        };
        _timer.AutoReset = true;
        _timer.Start();
      }
      catch(Exception ex)
      {

      }*/
    }


    public void DataUpdate(PluginManager pluginManager, ref GameData data)
    {
      try
      {
        if (data.GamePaused || data.GameRunning == false)
          return;

        var batteryobject = pluginManager.GetPropertyValue("GameRawData.CurrentPlayerTelemetry.mBatteryChargeFraction");

        if (batteryobject == null)
          return;

        double battery = (double)batteryobject;

        var batteryStatusObject = pluginManager.GetPropertyValue("GameRawData.CurrentPlayerTelemetry.mElectricBoostMotorState");

        int batteryStatus = Convert.ToInt32(batteryStatusObject);

        int lapNumber = data.NewData.CurrentLap;

        int inpit = data.NewData.IsInPit;

        // Neue Runde erkannt -> Batterie-Ladung berechnen und resetten
        if (lapNumber != currentLap || inpit == 1)
        {
          /*if (currentLap != -1) // Falls nicht die erste Runde
          {
            batteryChargeByLap = battery - batteryStart; // Berechne, wie viel insgesamt geladen wurde
          }*/
          if (inpit == 1)
          {
            avgRecharge = new List<double>();
            avgRechargeByLap = 0;
            balancedBattery = 0;
          }
            
          if (batteryChargeByLap > 0)
          {
            if (i > 9)
              i = 0;

            if (avgRecharge.Count < 10)
              avgRecharge.Add(batteryChargeByLap);
            else
              avgRecharge[i++] = batteryChargeByLap;

            avgRechargeByLap = avgRecharge.Sum() / avgRecharge.Count;
          }

          batteryStart = battery;  // Startwert für neue Runde setzen
          batteryUsedByLap = batteryChargeByLap = batteryChargeGained = 0; // Reset für neue Runde
          currentLap = lapNumber;
          boostTime = 0;
          boostTimer.Reset();
          boostTimer.Stop();
        }

        // Batterie wurde aufgeladen (Status == 1)
        if (batteryStatus == 3)
          batteryChargeByLap += battery - lastBatteryLevel;
        else if (batteryStatus == 2)
        {
          batteryUsedByLap += lastBatteryLevel - battery;
          if (!boostTimer.IsRunning)
          {
            boostTimer.Start();
            boostTime += boostTimer.Elapsed.TotalSeconds;
          }
        }
        else
        {
          if (boostTimer.IsRunning)
          {
            boostTimer.Stop();
            //boostTime += boostTimer.Elapsed.TotalSeconds;

          }
        }

        lastBatteryLevel = battery; // Speichert den letzten Batteriestand

        batteryChargeGained = batteryUsedByLap;

        if (avgRechargeByLap > 0)
          balancedBattery = avgRechargeByLap - batteryUsedByLap;

        /*var trackPercentage = pluginManager.GetPropertyValue("Gamedata.TrackPositionPercent");

        if (trackPercentage != null)
          this.trackPercentage = (double)trackPercentage;

        var throttlePosition = pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mFilteredThrottle");
        if (throttlePosition != null)
          this.throttlePosition = (double)throttlePosition;

        var speed = pluginManager.GetPropertyValue("DataCorePlugin.GameData.GroundSpeedKmH");
        if (speed != null)
          this.speed = (double)speed;

        //var d = data.NewData;

        if (this.throttlePosition > 0.90 && this.speed > 105)
        {
          try
          {
            Keyboard.KeyDown(Keys.K);
            //Thread.Sleep(delay); //making sure the keyup promt was correctly recieved
          }
          catch
          {
            SimHub.Logging.Current.Error("HeadlightFlasher: Failed to Press Key");
          }
        }
        else
          Keyboard.KeyUp(Keys.K);*/

        /*double throttle = Convert.ToDouble(
               pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mFilteredThrottle") ?? 0.0);

        double speed = Convert.ToDouble(
            pluginManager.GetPropertyValue("DataCorePlugin.GameData.GroundSpeedKmH") ?? 0.0);

        double steering = Math.Abs(Convert.ToDouble(pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mFilteredSteering")));

        int mode = Convert.ToInt32(pluginManager.GetPropertyValue("DataCorePlugin.GameRawData.CurrentPlayerTelemetry.mElectricBoostMotorState"));

        if (socMode == 0)
        {
          SetBoost(false, mode);
          return;
        }

        if (socMode == 4)
        {
          bool onStraight =
              throttle > 0.95 &&
              steering < 2 &&
              speed > 130;

          SetBoost(onStraight, mode);
          return;
        }

        double targetSoc = socMode switch
        {
          1 => 0.75,
          2 => 0.50,
          3 => 0.25,
          _ => 1.0
        };

        bool allowDrivingBoost =
                throttle > 0.90 &&
                steering < 4 &&
                speed > 110;

        bool wantBoost = battery > targetSoc + HYSTERESIS;
        bool stopBoost = battery < targetSoc - HYSTERESIS;

        if (wantBoost && allowDrivingBoost)
          SetBoost(true, mode);
        else
          SetBoost(!stopBoost, mode);

        /*if (!boostPressed)
        {
          
        }
        else
        {
          // Mindestlaufzeit beachten
          if (minBoostTimer.Elapsed.TotalSeconds > MIN_BOOST_SECONDS)
          {
            if (stopBoost || !allowDrivingBoost)
              SetBoost(false);
          }
        }*/

      }
      catch(Exception ex)
      {
        SimHub.Logging.Current.Error($"ERSBoosttimer: Exception in DataUpdate: {ex}");
      }
    }

    private double GetBoostTime()
    {
      return boostTimer.IsRunning ? boostTimer.Elapsed.TotalSeconds : boostTimer.Elapsed.TotalSeconds;
    }

    private void SetBoost(bool state, int mode)
    {
      if (state)
      {
        if(mode == 1)
        {
          Keyboard.KeyDown(Keys.K);
          Keyboard.KeyUp(Keys.K);
        }
          
        boostPressed = true;

        //minBoostTimer.Restart();
        //boostTimer.Start();
      }
      else if (!state)
      {
        if(mode == 2)
        {
          Keyboard.KeyDown(Keys.K);
          Keyboard.KeyUp(Keys.K);
        }
        //boostPressed = false;

        //minBoostTimer.Reset();
      }
    }

    public void Dispose() { }

    public void End(PluginManager pluginManager)
    {
      //SetBoost(false); // Sicherheit
    }
  }
}
