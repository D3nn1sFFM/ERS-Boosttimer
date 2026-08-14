using System;
using System.Collections.Generic;
using System.Text;

namespace SharedClasses
{
  public class Straight
  {
    public double StartMeter { get; set; }
    public double EndMeter { get; set; }
    public double Length { get; set; }
    public bool Ignore { get; set; } = false;

    // ---- NEU: Die letzten 5 Rekuperationswerte genau NACH dieser Geraden ----
    public List<double> RekoHistorie { get; set; } = new List<double>();
  }
}
