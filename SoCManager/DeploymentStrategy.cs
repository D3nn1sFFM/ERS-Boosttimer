using SharedClasses;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SoCManager
{
  public class TrackDeploymentStrategy
  {
    public string TrackName { get; set; }
    public double TrackLength { get; set; }
    public List<StraightDeploymentStrategy> Zones { get; set; } = new List<StraightDeploymentStrategy>();

    public StraightDeploymentStrategy GetOrCreateZone(Straight straight)
    {
      if (straight == null)
        return null;

      if (Zones == null)
        Zones = new List<StraightDeploymentStrategy>();

      Zones = Zones.Where(x => x != null).ToList();

      var zone = Zones.FirstOrDefault(x =>
        Math.Abs(x.BaseStartMeter - straight.StartMeter) < 0.5 &&
        Math.Abs(x.BaseEndMeter - straight.EndMeter) < 0.5);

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
        Zones.Add(zone);
      }

      return zone;
    }
  }

  public class StraightDeploymentStrategy
  {
    // Referenz auf die automatisch gelernte Gerade. Diese Werte werden nicht
    // als Ersatz fuer die Streckendaten benutzt, sondern nur zur Zuordnung.
    public double BaseStartMeter { get; set; }
    public double BaseEndMeter { get; set; }

    // Positiv = spaeter, negativ = frueher.
    public double StartOffsetMeters { get; set; } = 0;
    public double EndOffsetMeters { get; set; } = 0;

    // 100 = normale Gewichtung. 150 = 50 % wichtiger, 50 = halb so wichtig.
    public int PriorityPercent { get; set; } = 100;

    // Zusaetzliches PWM-Limit fuer diese Zone. 100 = kein weiteres Limit.
    public int MaxDeploymentPercent { get; set; } = 100;

    // False bedeutet: Diese erkannte Gerade wird fuer Deployment ausgelassen,
    // ohne die automatisch gelernte Track-JSON zu veraendern.
    public bool Enabled { get; set; } = true;
  }

  public class StraightDeploymentStrategyRow
  {
    public Straight BaseStraight { get; set; }
    public StraightDeploymentStrategy Strategy { get; set; }
    public double TrackLength { get; set; }

    public double BaseStartMeter => BaseStraight != null ? BaseStraight.StartMeter : 0;
    public double BaseEndMeter => BaseStraight != null ? BaseStraight.EndMeter : 0;
    public double Length => BaseStraight != null ? BaseStraight.Length : 0;
    public double StartOffsetMeters => Strategy != null ? Strategy.StartOffsetMeters : 0;
    public double EndOffsetMeters => Strategy != null ? Strategy.EndOffsetMeters : 0;
    public int PriorityPercent => Strategy != null ? Strategy.PriorityPercent : 100;
    public int MaxDeploymentPercent => Strategy != null ? Strategy.MaxDeploymentPercent : 100;
    public bool Enabled => Strategy == null || Strategy.Enabled;

    public double EffectiveStartMeter => DeploymentStrategyMath.NormalizeTrackMeter(BaseStartMeter + StartOffsetMeters, TrackLength);
    public double EffectiveEndMeter => DeploymentStrategyMath.NormalizeTrackMeter(BaseEndMeter + EndOffsetMeters, TrackLength);
  }

  public static class DeploymentStrategyMath
  {
    public static double NormalizeTrackMeter(double meter, double trackLength)
    {
      if (trackLength <= 0)
        return meter;

      meter %= trackLength;
      if (meter < 0)
        meter += trackLength;
      return meter;
    }

    public static bool IsInsideZone(double position, double start, double end)
    {
      if (start <= end)
        return position >= start && position <= end;

      // Zone laeuft ueber Start/Ziel.
      return position >= start || position <= end;
    }
  }
}
