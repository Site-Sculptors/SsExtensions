using System.Collections.Generic;
using System.Text.RegularExpressions;
using EnvDTE;

namespace SsRefactor
{
    internal static class PropertyRegexHelper
    {
        public class PropertyInfo
        {
            public string Type { get; set; }
            public string FieldName { get; set; }
            public string PropertyName { get; set; }
            public string Kind { get; set; } // Observable, Auto, FullWithBacking, Full
            public List<string> DependentProperties { get; set; } = new List<string>();
            public string InitialValue { get; set; } // Added to store initial value
            public string NoMatchReason { get; set; }
        }

        // Helper to remove comments from code
        private static string RemoveComments(string text)
        {
            // Remove single-line comments
            text = Regex.Replace(text, @"//.*", "");
            // Remove multi-line comments
            text = Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);
            return text;
        }

        public static List<string> ExtractPropertyBlocks(string text)
        {
            var blocks = new List<string>();
            // Split by two or more newlines, which is a common separator between property blocks
            var candidates = Regex.Split(text, "(\r?\n){2,}");
            foreach (var candidate in candidates)
            {
                var trimmed = candidate.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;
                // Always add every non-empty block for processing
                blocks.Add(trimmed);
            }
            return blocks;
        }

        public static string GetLeadingWhitespace(string text)
        {
            var match = Regex.Match(text, @"^(\s*)");
            return match.Success ? match.Groups[1].Value : string.Empty;
        }


        /// <summary>
        /// Extracts all properties (auto, observable, full) from the given text, supporting multiple properties per line and nullable types.
        /// </summary>
        public static List<PropertyInfo> ExtractAllProperties(string text)
        {
            var results = new List<PropertyInfo>();
            var noComments = RemoveComments(text);

            // 1. Observable properties (one per line)
            var obsRegex = new Regex(@"\[ObservableProperty\]\s*private\s+([\w<>,\[\]\.\?]+)\s+_([\w_]+);", RegexOptions.Singleline);
            foreach (Match obsMatch in obsRegex.Matches(noComments))
            {
                var type = obsMatch.Groups[1].Value;
                var field = "_" + obsMatch.Groups[2].Value;
                var propertyName = char.ToUpperInvariant(obsMatch.Groups[2].Value[0]) + obsMatch.Groups[2].Value.Substring(1);
                results.Add(new PropertyInfo { Type = type, FieldName = field, PropertyName = propertyName, Kind = "Observable" });
            }

            // 2. Auto-properties (multiple per line supported)
            // This regex matches all auto-properties in the text, including nullable types and generic types
            var autoRegex = new Regex(@"(public|private|protected|internal)\s+([\w<>,\[\]\.\?]+)\s+([\w_]+)\s*\{\s*get;\s*set;\s*\}", RegexOptions.Singleline);
            foreach (Match autoMatch in autoRegex.Matches(noComments))
            {
                var type = autoMatch.Groups[2].Value;
                var propertyName = autoMatch.Groups[3].Value;
                results.Add(new PropertyInfo { Type = type, PropertyName = propertyName, Kind = "Auto" });
            }

            // 3. Full property blocks (multi-line, fallback to existing logic)
            // Try to find all full property blocks by splitting on accessors
            var blockRegex = new Regex(@"(public|private|protected|internal)\s+[\w<>,\[\]\.\?]+\s+[\w_]+\s*\{[^}]*get[^}]*;?[^}]*set[^}]*;?[^}]*\}", RegexOptions.Singleline);
            foreach (Match blockMatch in blockRegex.Matches(noComments))
            {
                var block = blockMatch.Value;
                var fullProp = MatchFullPropertyBlock(block, text);
                if (fullProp != null)
                {
                    results.Add(fullProp);
                }
            }

            // If nothing matched, add a no-match reason
            if (results.Count == 0)
            {
                results.Add(new PropertyInfo { NoMatchReason = "No recognizable property pattern found. Please select a valid property (auto, full, or observable)." });
            }

            return results;
        }

        /// <summary>
        /// Matches a single property (legacy API, now uses ExtractAllProperties and returns the first match).
        /// </summary>
        public static PropertyInfo MatchProperty(string text)
        {
            var props = ExtractAllProperties(text);
            return props.Count > 0 ? props[0] : new PropertyInfo { NoMatchReason = "No recognizable property pattern found. Please select a valid property (auto, full, or observable)." };
        }

        /// <summary>
        /// Extracts the full property block (including attributes) given a cursor line.
        /// </summary>
        public static string ExtractFullPropertyBlock(TextDocument textDoc, int cursorLine)
        {
            var totalLines = textDoc.EndPoint.Line;
            int startLine = cursorLine;
            int endLine = cursorLine;

            // Expand upwards to include all contiguous attribute lines
            for (int i = cursorLine; i >= 1; i--)
            {
                var lineText = textDoc.CreateEditPoint().GetLines(i, i + 1).Trim();
                if (lineText.StartsWith("["))
                {
                    startLine = i;
                }
                else
                {
                    break;
                }
            }

            // Expand upwards to the property/field declaration if not already there
            for (int i = startLine; i >= 1; i--)
            {
                var lineText = textDoc.CreateEditPoint().GetLines(i, i + 1).Trim();
                if (lineText.Contains("public ") || lineText.Contains("private ") || lineText.Contains("protected ") || lineText.Contains("internal "))
                {
                    startLine = i;
                    break;
                }
            }

            // Check if this is a single-line auto-property
            var propLine = textDoc.CreateEditPoint().GetLines(startLine, startLine + 1).Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(propLine, @"\{\s*get;\s*set;\s*\}"))
            {
                return propLine;
            }

            // Otherwise, expand downwards to find the end of the property block (matching braces)
            int openBraces = 0;
            bool foundStart = false;
            for (int i = startLine; i <= totalLines; i++)
            {
                var lineText = textDoc.CreateEditPoint().GetLines(i, i + 1);
                if (lineText.Contains("{"))
                {
                    openBraces += CountChar(lineText, '{');
                    foundStart = true;
                }
                if (lineText.Contains("}"))
                {
                    openBraces -= CountChar(lineText, '}');
                }
                if (foundStart && openBraces <= 0)
                {
                    endLine = i;
                    break;
                }
                // For field+attribute, just return the attribute+field
                if (!foundStart && i > startLine && !lineText.Trim().StartsWith("["))
                {
                    endLine = i;
                    break;
                }
            }
            var editPoint = textDoc.CreateEditPoint();
            var propertyText = editPoint.GetLines(startLine, endLine + 1);
            return propertyText.Trim();
        }

        private static int CountChar(string s, char c)
        {
            int count = 0;
            foreach (var ch in s)
                if (ch == c) count++;
            return count;
        }

        // Matches full property blocks (with or without backing field)
        private static PropertyInfo MatchFullPropertyBlock(string text, string originalText)
        {
            // 1. Full property with explicit backing field (field + property, SetProperty)
            // Match with or without initial value
            var backingFieldMatch = Regex.Match(text,
                @"([a-zA-Z0-9_<>,\[\]\.\?]+)\s+([a-zA-Z0-9_]+)(\s*=\s*(.*?))?;\s*public\s+\1\s+([a-zA-Z0-9_]+)\s*\{[^}]*get\s*\{\s*return\s+([a-zA-Z0-9_]+);\s*\}[^}]*set\s*\{([^}]*)\}\s*\}",
                RegexOptions.Singleline);
            if (backingFieldMatch.Success)
            {
                var type = backingFieldMatch.Groups[1].Value;
                var field = backingFieldMatch.Groups[6].Value; // Use the field from the getter
                var propertyName = backingFieldMatch.Groups[5].Value;
                var initialValue = backingFieldMatch.Groups[4].Success ? backingFieldMatch.Groups[4].Value.Trim() : null;
                var setterBody = backingFieldMatch.Groups[7].Value;
                var dependentProperties = ExtractDependentProperties(setterBody, propertyName);
                return new PropertyInfo { Type = type, FieldName = field, PropertyName = propertyName, Kind = "FullWithBacking", DependentProperties = dependentProperties, InitialValue = initialValue };
            }

            // 2. Expression-bodied get/set (e.g. get => isBusy; set => SetProperty(ref isBusy, value);)
            var exprMatch = Regex.Match(text, "(public|private|protected|internal)\\s+([\\w<>,\\[\\]\\.\\?]+)\\s+([\\w_]+)\\s*\\{\\s*get\\s*=>\\s*([\\w_]+);\\s*set\\s*=>\\s*SetProperty\\(ref\\s+([\\w_]+),\\s*value\\);\\s*\\}", RegexOptions.Singleline);
            if (exprMatch.Success)
            {
                var type = exprMatch.Groups[2].Value;
                var propertyName = exprMatch.Groups[3].Value;
                var field = exprMatch.Groups[4].Value;
                var initialValue = ExtractInitialValueFromField(originalText, field);
                var dependentProperties = new List<string>();
                return new PropertyInfo { Type = type, FieldName = field, PropertyName = propertyName, Kind = "FullWithBacking", DependentProperties = dependentProperties, InitialValue = initialValue };
            }

            // 3. Prism-style property: get { return myVar; } set { myVar = value; RaisePropertyChanged(); }
            var prismMatch = Regex.Match(text,
                @"(public|private|protected|internal)\s+([\w<>,\[\]\.\?]+)\s+([\w_]+)\s*\{\s*get\s*\{\s*return\s+([\w_]+);\s*\}\s*set\s*\{\s*\4\s*=\s*value;\s*RaisePropertyChanged\s*\(\s*\)\s*;?\s*\}\s*\}",
                RegexOptions.Singleline);
            if (prismMatch.Success)
            {
                var type = prismMatch.Groups[2].Value;
                var propertyName = prismMatch.Groups[3].Value;
                var field = prismMatch.Groups[4].Value;
                var initialValue = ExtractInitialValueFromField(originalText, field);
                return new PropertyInfo { Type = type, FieldName = field, PropertyName = propertyName, Kind = "PrismFullWithBacking", InitialValue = initialValue };
            }

            // 4. INotifyPropertyChanged pattern: set { field = value; OnPropertyChanged(); }
            var notifyMatch = Regex.Match(text,
                @"(public|private|protected|internal)\s+([\w<>,\[\]\.\?]+)\s+([\w_]+)\s*\{\s*get\s*\{\s*return\s+([\w_]+);\s*\}\s*set\s*\{\s*\4\s*=\s*value;\s*OnPropertyChanged\s*\(\s*\)\s*;?\s*\}\s*\}",
                RegexOptions.Singleline);
            if (notifyMatch.Success)
            {
                var type = notifyMatch.Groups[2].Value;
                var propertyName = notifyMatch.Groups[3].Value;
                var field = notifyMatch.Groups[4].Value;
                var initialValue = ExtractInitialValueFromField(originalText, field);
                return new PropertyInfo { Type = type, FieldName = field, PropertyName = propertyName, Kind = "NotifyFullWithBacking", InitialValue = initialValue };
            }

            // 5. General full property (fallback, no backing field extraction)
            var fullMatch = Regex.Match(text, "(public|private|protected|internal)\\s+([\\w<>,\\[\\]\\.\\?]+)\\s+([\\w_]+)\\s*\\{([^}]*)get([^;}]*)[;}]([^}]*)set\\s*\\{([^}]*)\\}[^}]*\\}", RegexOptions.Singleline);
            if (fullMatch.Success)
            {
                var type = fullMatch.Groups[2].Value;
                var propertyName = fullMatch.Groups[3].Value;
                var getterBody = fullMatch.Groups[5].Value;
                var setterBody = fullMatch.Groups[7].Value;
                var dependentProperties = ExtractDependentProperties(setterBody, propertyName);
                // Try to extract field name from getter (e.g., 'return fooBar;')
                string fieldName = null;
                var getterFieldMatch = Regex.Match(getterBody, @"return\\s+([a-zA-Z0-9_]+)\\s*;");
                if (getterFieldMatch.Success)
                {
                    fieldName = getterFieldMatch.Groups[1].Value;
                }
                return new PropertyInfo { Type = type, PropertyName = propertyName, FieldName = fieldName, Kind = "Full", DependentProperties = dependentProperties };
            }

            return null;
        }

        // Extract initial value from backing field declaration in the original text
        private static string ExtractInitialValueFromField(string text, string fieldName)
        {
            var match = Regex.Match(text, $@"{Regex.Escape(fieldName)}\s*=\s*(.*?);", RegexOptions.Singleline);
            if (match.Success)
            {
                return match.Groups[1].Value.Trim();
            }
            return null;
        }

        // Extracts all property names from OnPropertyChanged calls in the setter body
        private static List<string> ExtractDependentProperties(string setterBody, string currentProperty)
        {
            var result = new List<string>();
            // Match OnPropertyChanged(nameof(...)) or OnPropertyChanged("...")
            var regex = new Regex(@"OnPropertyChanged\s*\(\s*(?:nameof\s*\(\s*([a-zA-Z0-9_]+)\s*\)|""([a-zA-Z0-9_]+)"")\s*\)");
            foreach (Match m in regex.Matches(setterBody))
            {
                var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!string.IsNullOrEmpty(name) && name != currentProperty)
                    result.Add(name);
            }
            return result;
        }
    }
}
