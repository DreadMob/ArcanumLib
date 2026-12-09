using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace ArcanumLib.Boards.Gui
{
    /// <summary>
    /// Item-name handling of the post window's target field: comparing what the field shows with a picked name, and
    /// looking an item code up by its display name through an index built once on first use.
    /// </summary>
    internal sealed class BoardTargetNames
    {
        private static readonly Regex VtmlTag = new("<[^<>]*>", RegexOptions.Compiled);

        private readonly Func<IEnumerable<KeyValuePair<string, string>>> source;
        private Dictionary<string, string>? index;

        /// <param name="source">(display name, item code) pairs; read once, on the first lookup.</param>
        public BoardTargetNames(Func<IEnumerable<KeyValuePair<string, string>>> source)
        {
            this.source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>Whether the index has been built.</summary>
        public bool IsBuilt => index != null;

        /// <summary>
        /// A name reduced for comparison: VTML tags removed, common entities decoded, whitespace trimmed and collapsed.
        /// </summary>
        public static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = VtmlTag.Replace(text, "")
                .Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");

            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Whether two names read the same after <see cref="Normalize" /> (case-insensitive).</summary>
        public static bool SameName(string? a, string? b) =>
            string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>The item code whose display name matches the text, or null. The first code listed for a name wins.</summary>
        public string? Find(string? name)
        {
            string key = Normalize(name);
            if (key.Length == 0) return null;
            index ??= Build();
            return index.TryGetValue(key, out var code) ? code : null;
        }

        private Dictionary<string, string> Build()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in source())
            {
                string key = Normalize(pair.Key);
                if (key.Length == 0 || string.IsNullOrEmpty(pair.Value)) continue;
                map.TryAdd(key, pair.Value);
            }
            return map;
        }
    }
}
