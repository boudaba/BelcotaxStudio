using System.Globalization;
using System.Windows.Data;

namespace Belcotax.Studio;

/// <summary>[nom de colonne, dictionnaire colonne → valeur] → valeur de la colonne sur la ligne d'aperçu (ou vide).</summary>
public sealed class ColumnSampleConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is string col && values[1] is IReadOnlyDictionary<string, string> d && d.TryGetValue(col, out var v)
            ? v : "";

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
