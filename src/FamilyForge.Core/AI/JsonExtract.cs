using System;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.AI
{
    /// <summary>Pulls the first complete JSON object out of a model reply (handles ``` fences and chatter).</summary>
    public static class JsonExtract
    {
        public static JObject FirstObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("The reply was empty.");
            string s = text;
            int fence = s.IndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                int nl = s.IndexOf('\n', fence);
                int end = nl >= 0 ? s.IndexOf("```", nl, StringComparison.Ordinal) : -1;
                if (nl >= 0 && end > nl)
                {
                    string inner = s.Substring(nl + 1, end - nl - 1);
                    if (inner.TrimStart().StartsWith("{")) s = inner;
                }
            }
            int start = s.IndexOf('{');
            if (start < 0) throw new FormatException("The reply contained no JSON object.");
            int depth = 0; bool inStr = false, esc = false;
            for (int i = start; i < s.Length; i++)
            {
                char c = s[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') inStr = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) return JObject.Parse(s.Substring(start, i - start + 1));
            }
            throw new FormatException("The JSON object in the reply was not closed (the answer may have been cut off).");
        }
    }
}
