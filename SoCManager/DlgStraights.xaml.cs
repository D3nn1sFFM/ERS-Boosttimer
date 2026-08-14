using SharedClasses;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using static System.Net.Mime.MediaTypeNames;

namespace SoCManager
{
  /// <summary>
  /// Interaktionslogik für DlgStraights.xaml
  /// </summary>
  public partial class DlgStraights : Window
  {
    private bool isNew;
    public Straight Straight;
    private double trackLength;
    private double tmpLength;

    public bool Save = false;

    private List<Straight> straightList;

    public DlgStraights(bool isNew, List<Straight> straightList, Straight Straight = null, double trackLength = 0)
    {
      InitializeComponent();
      this.isNew = isNew;
      this.trackLength = trackLength;
      this.straightList = straightList;

      if (Straight != null)
        this.Straight = Straight;
      else
        this.Straight = new Straight();

      if (!isNew)
      {
        teStart.Text = this.Straight.StartMeter.ToString();
        teEnd.Text = this.Straight.EndMeter.ToString();

        telength.Text = CalculateLength(this.Straight.StartMeter, this.Straight.EndMeter).ToString();
        ceIgnore.IsChecked = this.Straight.Ignore;
      }
      else
      {
        teStart.Text = "0";
        teEnd.Text = "0";
        telength.Text = "0";
        ceIgnore.IsChecked = false;
      }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
      Straight.StartMeter = teStart.Text != "" ? Convert.ToDouble(teStart.Text) : 0;
      Straight.EndMeter = teEnd.Text != "" ? Convert.ToDouble(teEnd.Text) : 0;
      Straight.Length = CalculateLength(Straight.StartMeter, Straight.EndMeter);

      Straight.Ignore = ceIgnore.IsChecked ?? false;

      if (CheckIfStraightExists(Straight.StartMeter, Straight.EndMeter) || Straight.Length <= 0 || Straight.EndMeter > trackLength || Straight.StartMeter < 0)
      {
        Save = false;
        MessageBox.Show("Die Gerade existiert bereits oder hat eine ungültige Länge", "Error", MessageBoxButton.OK, MessageBoxImage.Error);

        return;
      }

      Save = true;
      this.Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
      Save = false;
      this.Close();
    }

    private double CalculateLength(double start, double end)
    {
      if (start > end)
        return (this.trackLength - start) + end;
      else
        return end - start;
    }

    private bool CheckIfStraightExists(double start, double end)
    {
      foreach (var straight in straightList)
      {
        if (DoStraightsOverlap(start, end, straight.StartMeter, straight.EndMeter, trackLength))
          return true;
      }
      return false;
    }

    private bool DoStraightsOverlap(double s1, double e1, double s2, double e2, double trackLen)
    {
      bool s1Wraps = s1 > e1; // Abschnitt 1 geht über die Start/Ziel-Linie
      bool s2Wraps = s2 > e2; // Abschnitt 2 geht über die Start/Ziel-Linie

      // Fall 1: Beide Abschnitte sind normal (kein Wrap-Around)
      if (!s1Wraps && !s2Wraps)
      {
        return IsLinearOverlap(s1, e1, s2, e2);
      }

      // Fall 2: Abschnitt 1 geht über Start/Ziel, Abschnitt 2 ist normal
      if (s1Wraps && !s2Wraps)
      {
        return IsLinearOverlap(s1, trackLen, s2, e2) || IsLinearOverlap(0, e1, s2, e2);
      }

      // Fall 3: Abschnitt 1 ist normal, Abschnitt 2 geht über Start/Ziel
      if (!s1Wraps && s2Wraps)
      {
        return IsLinearOverlap(s1, e1, s2, trackLen) || IsLinearOverlap(s1, e1, 0, e2);
      }

      // Fall 4: Beide Abschnitte gehen über die Start/Ziel-Linie
      // In diesem Fall überschneiden sie sich GARANTIERT an der Start/Ziel-Linie (Meter 0)
      return true;
    }

    // Prüft reine lineare Überlappung zweier Abschnitte
    private bool IsLinearOverlap(double s1, double e1, double s2, double e2)
    {
      // Echtes Überschneiden (Aneinandergrenzen wie e1 == s2 ist KEINE Überlappung)
      return s1 < e2 && e1 > s2;
    }

    private void Telength_TextChanged(object sender, TextChangedEventArgs e)
    {
     
    }

    private void TeStart_TextChanged(object sender, TextChangedEventArgs e)
    {
      if (teEnd == null || teStart == null || telength == null || !SettingsSoCManager.IsNumeric(teEnd.Text) || !SettingsSoCManager.IsNumeric(teStart.Text))
        return;
     var start = teStart.Text != "" ? Convert.ToDouble(teStart.Text) : 0;
      var end = teEnd.Text != "" ? Convert.ToDouble(teEnd.Text) : 0;
      telength.Text = CalculateLength(start,end).ToString();
    }

    private void TeEnd_TextChanged(object sender, TextChangedEventArgs e)
    {
      if (teEnd == null || teStart == null || telength == null)
        return;
      var start = teStart.Text != "" ? Convert.ToDouble(teStart.Text) : 0;
      var end = teEnd.Text != "" ? Convert.ToDouble(teEnd.Text) : 0;
      telength.Text = CalculateLength(start, end).ToString();
    }

    // Reagiert auf Tastatureingaben
    private void NumberValidationTextBox(object sender, TextCompositionEventArgs e)
    {
      if (sender is TextBox textBox)
      {
        // 1. Zukünftigen Gesamttext simulieren
        string futureText = textBox.Text
            .Remove(textBox.SelectionStart, textBox.SelectionLength)
            .Insert(textBox.SelectionStart, e.Text);

        // 2. Den ZUKÜNFTIGEN Gesamttext prüfen
        // Falls IsNumeric 'true' bei Gültigkeit zurückgibt, invertieren (!):
        // e.Handled = true blockiert die Eingabe, wenn der Text UNGÜLTIG ist.
        e.Handled = !SettingsSoCManager.IsNumeric(futureText);
      }
    }

    // Reagiert auf Einfügen per Strg+V oder Kontextmenü
    private void TextBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
      if (sender is TextBox textBox && e.DataObject.GetDataPresent(DataFormats.Text))
      {
        string pastedText = (string)e.DataObject.GetData(DataFormats.Text);

        // 1. Simuliere den Text, der NACH dem Einfügen im Feld stehen würde
        string futureText = textBox.Text
            .Remove(textBox.SelectionStart, textBox.SelectionLength)
            .Insert(textBox.SelectionStart, pastedText);

        // Regex: Muss mit Ziffern beginnen, DARF MAXIMAL EIN Komma/Punkt enthalten, gefolgt von Ziffern
        // ^ = Textanfang, $ = Textende (verhindert Teiltreffer wie "35135......3253")
        Regex regex = new Regex(@"^\d*([.,]\d*)?$");

        // Bereichsprüfung (0 bis 100)
        string normalizedText = futureText.Replace(',', '.');

        // 2. Abbrechen, wenn der Gesamttext ungültig ist ODER nicht konvertiert werden kann ODER außerhalb von 0-100 liegt
        if (!regex.IsMatch(futureText) ||
            !double.TryParse(normalizedText, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsedNumber))
        {
          e.CancelCommand(); // Bricht das Einfügen komplett ab
        }
      }
      else
      {
        e.CancelCommand();
      }
    }
  }
}
