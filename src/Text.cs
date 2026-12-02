using System.Globalization;
using KSP.Localization;

namespace LVDStageBuilder
{
    internal static class Text
    {
        internal static string Get(string key, params string[] values) => Localizer.Format("#LVDStageBuilder_" + key, values);
        internal static string Number(double? value, int decimals = 6) => value.HasValue
            ? value.Value.ToString("F" + decimals, CultureInfo.CurrentCulture) : Get("Unknown");
    }
}
