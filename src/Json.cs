using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace LVDStageBuilder
{
    internal static class Json
    {
        internal static string Encode(object value)
        {
            var text = new StringBuilder();
            Write(text, value, 0);
            return text.ToString();
        }
        private static void Quote(StringBuilder text, string value)
        {
            text.Append('"');
            foreach (var c in value)
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < 32) text.Append("\\u").Append(((int)c).ToString("x4"));
                        else text.Append(c);
                        break;
                }
            text.Append('"');
        }
        private static void Write(StringBuilder text, object value, int depth)
        {
            if (depth > 25) throw new InvalidOperationException("JSON depth limit exceeded.");
            if (value == null) { text.Append("null"); return; }
            if (value is string || value is Enum) { Quote(text, value.ToString()); return; }
            if (value is bool) { text.Append((bool)value ? "true" : "false"); return; }
            if (value is double || value is float)
            {
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                text.Append(EngineData.Finite(number) ? number.ToString("R", CultureInfo.InvariantCulture) : "null"); return;
            }
            if (value is int || value is long || value is uint || value is decimal)
            { text.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); return; }
            if (value is IEnumerable values)
            {
                text.Append('['); bool first = true;
                foreach (var item in values) { if (!first) text.Append(','); first = false; Write(text, item, depth + 1); }
                text.Append(']'); return;
            }
            text.Append('{'); bool initial = true;
            var type = value.GetType();
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!initial) text.Append(','); initial = false;
                Quote(text, field.Name); text.Append(':'); Write(text, field.GetValue(value), depth + 1);
            }
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
            {
                if (!initial) text.Append(','); initial = false;
                Quote(text, property.Name); text.Append(':'); Write(text, property.GetValue(value, null), depth + 1);
            }
            text.Append('}');
        }
    }
}
