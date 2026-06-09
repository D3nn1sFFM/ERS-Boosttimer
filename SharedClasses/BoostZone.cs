using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SharedClasses
{
    public class BoostZone
    {
      public double StartPercent { get; set; }
      public double EndPercent { get; set; }
      public int Priority { get; set; } // höhere Zahl = wichtiger
      public int SpeedCutoff { get; set; } 
  }
}
