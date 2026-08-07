using System;
using System.Collections.Generic;
using System.Text;

namespace SharedClasses
{
  public class TrackData
  {
    public string TrackName { get; set; }
    public double TrackLength { get; set; } = 0;
    public List<Straight> Straights { get; set; }

    // NEU: Hierdrin speichern wir die Rekuperationswerte der letzten Runden ab
    public List<double> SavedHistory { get; set; } = new List<double>();
  }
}
