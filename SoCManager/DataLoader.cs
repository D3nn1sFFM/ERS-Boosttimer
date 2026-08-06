using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SoCManager
{
  public class DataLoader
  {

    public T LoadData<T>(string directoryPath, string fileName) where T : class
    {
      try
      {
        if (!Directory.Exists(directoryPath))
          Directory.CreateDirectory(directoryPath);

        var filePath = Path.Combine(directoryPath, fileName);

        if (File.Exists(filePath))
        {
          var json = File.ReadAllText(filePath);
          var data = Newtonsoft.Json.JsonConvert.DeserializeObject<T>(json);

          // Datei existiert, laden Sie die Daten
          return data;
        }
        else
        {
          // Datei existiert nicht, erstellen Sie eine neue Datei oder geben Sie eine Fehlermeldung aus
          Console.WriteLine($"Die Datei {fileName} existiert nicht im Verzeichnis {directoryPath}.");
          return null;
        }
      }
      catch (Exception ex)
      {
        // Fehlerbehandlung, z.B. Loggen des Fehlers oder Anzeigen einer Fehlermeldung
        Console.WriteLine($"Fehler beim Laden der Daten: {ex.Message}");
        return null;
      }
    }

    public void SaveData(string directoryPath, string fileName, object data)
    {
      try
      {
        if (!Directory.Exists(directoryPath))
          Directory.CreateDirectory(directoryPath);

        var filePath = Path.Combine(directoryPath, fileName);
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(data, Newtonsoft.Json.Formatting.Indented);

        File.WriteAllText(filePath, json);
      }
      catch (Exception ex)
      {
        // Fehlerbehandlung, z.B. Loggen des Fehlers oder Anzeigen einer Fehlermeldung
        Console.WriteLine($"Fehler beim Speichern der Daten: {ex.Message}");
      }
    }

    internal void DeleteFiles(string filepath, List<string> toDeleteTracks)
    {
      var folder = filepath;
      foreach (var trackName in toDeleteTracks)
      {
        var filePath = Path.Combine(filepath, $"{trackName}.json");

        if (File.Exists(filePath))
        {
          var fileName = $"{folder}\\tmp\\{trackName}.json";
          int index = 0;
          while (File.Exists(fileName)) {
            fileName = $"{folder}\\tmp\\{trackName}_{index++}.json";
          }
          
          File.Move(filePath, fileName);
        }
      }
    }
  }
}
