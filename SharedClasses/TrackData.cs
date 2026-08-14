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

    /// <summary>
    /// Prüft, ob die geladenen Streckendaten gültig und vollständig sind.
    /// </summary>
    public bool IsValid()
    {
      // 1. Streckenname darf nicht leer oder null sein
      if (string.IsNullOrWhiteSpace(TrackName))
        return false;

      // 2. Streckenlänge muss größer als 0 sein
      if (TrackLength <= 0)
        return false;

      // 3. Die Liste der Geraden sollte existieren (kann optional auch > 0 Elemente verlangen)
      if (Straights == null)
        return false;

      // 4. SavedHistory darf nicht null sein (falls im JSON gelöscht)
      if (SavedHistory == null)
        SavedHistory = new List<double>();

      return true;
    }

  }
}
