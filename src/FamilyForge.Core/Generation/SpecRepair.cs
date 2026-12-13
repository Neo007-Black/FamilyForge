using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Generation
{
    internal static class SpecRepair
    {
        public static JObject Apply(JObject original, JToken edits)
        {
            if (!(edits is JArray list) || list.Count == 0 || list.Count > 100)
                throw new FormatException("A repair needs between 1 and 100 changes.");

            var result = (JObject)original.DeepClone();
            foreach (var item in list)
            {
                if (!(item is JObject edit) || edit["path"]?.Type != JTokenType.String || edit["op"]?.Type != JTokenType.String)
                    throw new FormatException("A repair change needs a text operation and field path.");
                string path = (string)edit["path"];
                string op = (string)edit["op"];
                if (string.IsNullOrEmpty(path) || path[0] != '/' ||
                    (op != "add" && op != "replace" && op != "remove") ||
                    (op != "remove" && edit.Property("value") == null))
                    throw new FormatException("Each repair change needs an add, replace or remove operation with a field path.");

                var segments = path.Substring(1).Split('/').Select(key => key.Replace("~1", "/").Replace("~0", "~")).ToArray();
                JToken parent = result;
                foreach (string segment in segments.Take(segments.Length - 1))
                {
                    if (parent is JObject obj) parent = obj[segment];
                    else if (parent is JArray array) parent = array[Index(segment, array.Count, false)];
                    else parent = null;
                    if (parent == null) throw new FormatException($"Repair path '{path}' does not exist.");
                }

                string key = segments[segments.Length - 1];
                if (parent is JObject fields)
                {
                    if (op != "add" && fields.Property(key) == null)
                        throw new FormatException($"Repair field '{path}' does not exist.");
                    if (op == "remove") fields.Remove(key);
                    else fields[key] = edit["value"].DeepClone();
                }
                else if (parent is JArray items)
                {
                    int index = Index(key, items.Count, op == "add");
                    if (op == "add") items.Insert(index, edit["value"].DeepClone());
                    else if (op == "remove") items.RemoveAt(index);
                    else items[index] = edit["value"].DeepClone();
                }
                else throw new FormatException($"Repair path '{path}' must point to an object field or array item.");
            }
            return result;
        }

        private static int Index(string key, int count, bool allowEnd)
        {
            if (allowEnd && key == "-") return count;
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
                index < (allowEnd ? count + 1 : count))
                return index;
            throw new FormatException($"Invalid repair array index '{key}'.");
        }
    }
}
