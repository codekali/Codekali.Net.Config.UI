using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Codekali.Net.Config.UI.Services;

namespace Codekali.Net.Config.UI.Extensions;

/// <summary>
/// Handles all write-path JSON operations while preserving <c>//</c> and
/// <c>/* */</c> developer comments in appsettings files.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not DOM serialisation?</b><br/>
/// Neither <c>JsonConvert.SerializeObject</c> nor <c>JToken.WriteTo</c> emit
/// <c>JTokenType.Comment</c> nodes — they are silently dropped during
/// serialisation even when loaded with <c>CommentHandling.Load</c>. This is a
/// known Newtonsoft limitation with no built-in workaround.
/// </para>
/// <para>
/// <b>Approach — positional string surgery</b><br/>
/// We parse the raw JSON text with Newtonsoft (retaining comment tokens and
/// full source-position metadata via <c>IJsonLineInfo</c>), locate the target
/// value token by its line/column offset in the original string, then splice
/// only the new value into that exact byte range — leaving every other
/// character, including comments, whitespace, and formatting, completely
/// untouched.
/// </para>
/// <para>
/// For <b>Add</b> operations (new key) we insert a new property line before
/// the closing brace of the parent object, preserving all surrounding content.
/// </para>
/// <para>
/// Deletion removes the property and its separator, even on a shared line.
/// </para>
/// </remarks>
internal static class JsonCommentPreservingWriter
{
    private static readonly JsonLoadSettings _loadSettings = new()
    {
        CommentHandling = CommentHandling.Load,
        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
        LineInfoHandling = LineInfoHandling.Load,
    };

    // ── Public API ────────────────────────────────────────────────────────

    /// <summary>
    /// Sets the value at <paramref name="keyPath"/> in <paramref name="originalJson"/>,
    /// preserving all comments and formatting in the surrounding text.
    /// Creates intermediate objects and the key itself if they do not exist (Add).
    /// Replaces the existing value in-place if the key already exists (Update).
    /// </summary>
    public static string SetValue(string originalJson, string keyPath, string jsonValue)
    {
        var segments = SplitPath(keyPath);
        var root = Parse(originalJson);

        // Locate the target token if it already exists.
        var existing = GetToken(root, segments);

        if (existing != null)
        {
            var newValueToken = ParseValueToken(jsonValue);
            var newValueText = newValueToken.ToString(Formatting.Indented);
            var lineInfo = (IJsonLineInfo)existing;

            if (existing.Parent is JArray)
                return SpliceArrayItemValue(originalJson, lineInfo, existing, newValueText);

            var (_, start, end) = PropertyRange(originalJson, (JProperty)existing.Parent!);
            return originalJson[..start] + newValueText + originalJson[end..];
        }
        else
        {
            // ADD path — only reached for object property keys, not array indices.
            // (Appending to an array goes through AppendToArray, not SetValue.)
            return InsertProperty(originalJson, root, segments, jsonValue);
        }
    }

    /// <summary>
    /// Removes the property at <paramref name="keyPath"/> from
    /// <paramref name="originalJson"/>, preserving all other content.
    /// </summary>
    public static string RemoveKey(string originalJson, string keyPath)
    {
        var segments = SplitPath(keyPath);
        var root = Parse(originalJson);
        var target = GetToken(root, segments);

        if (target is null) return originalJson;  // already gone — no-op

        return DeleteProperty(originalJson, target);
    }

    /// <summary>
    /// Validates that <paramref name="rawJson"/> is well-formed JSON
    /// (comments and trailing commas are accepted).
    /// Returns <c>null</c> if valid; otherwise the parse error message.
    /// </summary>
    public static string? Validate(string rawJson)
    {
        try
        {
            JToken.Parse(rawJson, _loadSettings);
            return null;
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }
    }

    // ── Parsing ───────────────────────────────────────────────────────────

    internal static JObject Parse(string json)
    {
        try
        {
            return JObject.Parse(json, _loadSettings);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"Cannot parse JSON for write operation: {ex.Message}", ex);
        }
    }

    // ── UPDATE: splice new value at exact source position ─────────────────

    /// <summary>
    /// Newtonsoft records a property's position at its colon. Use this exact
    /// separator, since siblings and nested objects may share the same line.
    /// </summary>
    private static (int Name, int Value, int End) PropertyRange(string source, JProperty property)
    {
        var info = (IJsonLineInfo)property;
        int colon = LineColToOffset(source, info.LineNumber, info.LinePosition);
        if (colon >= source.Length || source[colon] != ':')
            throw new InvalidOperationException("Cannot locate the property separator.");

        int name = -1;
        for (int i = 0; i < colon;)
        {
            if (source[i] == '"')
            {
                name = i;
                i = SkipString(source, i);
            }
            else if (source[i] == '/' && source[i + 1] == '/') i = SkipLineComment(source, i);
            else if (source[i] == '/' && source[i + 1] == '*') i = SkipBlockComment(source, i);
            else i++;
        }
        if (name < 0 || JsonConvert.DeserializeObject<string>(source[name..SkipString(source, name)]) != property.Name)
            throw new InvalidOperationException("Cannot locate the property name.");

        int start = colon + 1;
        while (start < source.Length)
        {
            if (char.IsWhiteSpace(source[start])) start++;
            else if (source.AsSpan(start).StartsWith("//")) start = SkipLineComment(source, start);
            else if (source.AsSpan(start).StartsWith("/*")) start = SkipBlockComment(source, start);
            else break;
        }

        int end = source[start] switch
        {
            '{' or '[' => FindMatchingClose(source, start),
            '"' => SkipString(source, start),
            _ => start + MeasureTokenLength(source, start, property.Value)
        };
        return (name, start, end);
    }


    /// <summary>
    /// Replaces the value of a bare array item (no ":" on its line).
    /// Locates the value by its Newtonsoft line number then measures and
    /// replaces its exact character span.
    /// </summary>
    private static string SpliceArrayItemValue(
        string source, IJsonLineInfo lineInfo, JToken existing, string newValueText)
    {
        int lineBegin = LineStart(source, lineInfo.LineNumber);

        // Skip leading whitespace to reach the start of the value.
        int valueStart = lineBegin;
        while (valueStart < source.Length && source[valueStart] is ' ' or '\t')
            valueStart++;

        int valueEnd;
        if (existing.Type is JTokenType.Object or JTokenType.Array)
        {
            valueEnd = existing.Type == JTokenType.Object
                ? FindMatchingClose(source, valueStart)
                : FindMatchingCloseBracket(source, valueStart);
        }
        else
        {
            valueEnd = valueStart + MeasureTokenLength(source, valueStart, existing);
        }

        return source[..valueStart] + newValueText + source[valueEnd..];
    }


    /// <summary>
    /// Returns the 0-based char offset of the first character on
    /// <paramref name="line"/> (1-based) in <paramref name="source"/>.
    /// </summary>
    private static int LineStart(string source, int line)
    {
        if (line <= 1) return 0;
        var offsets = LineOffsets.GetValue(source, static text =>
        {
            var starts = new List<int> { 0 };
            for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1))
                starts.Add(i + 1);
            return starts.ToArray();
        });
        return line <= offsets.Length ? offsets[line - 1] : source.Length;
    }

    // Weak keys keep offsets only while the immutable source is still in use.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, int[]> LineOffsets = new();

    // ── ADD: insert a new property line ───────────────────────────────────

    private static string InsertProperty(
        string source, JObject root, string[] segments, string jsonValue)
    {
        // Walk as deep as we can go with existing tokens, then insert.
        JObject current = root;
        string currentSrc = source;
        int depth = 0;

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (current[segments[i]] is JObject child)
            {
                current = child;
                depth = i + 1;
            }
            else
            {
                // Need to create the rest of the path as a nested object value.
                // Build the full nested JSON for the remaining segments.
                var remaining = segments[(i + 1)..];
                var nestedJson = BuildNestedJson(remaining, jsonValue);
                var propertyLine = BuildPropertyLine(segments[i], nestedJson, GetIndent(depth + 1, source));

                return InsertIntoObject(currentSrc, current, propertyLine);
            }
        }

        // All intermediate segments existed — just insert the leaf property.
        var leafLine = BuildPropertyLine(segments[^1], jsonValue, GetIndent(depth + 1, source));
        return InsertIntoObject(currentSrc, current, leafLine);
    }

    /// <summary>
    /// Inserts <paramref name="propertyLine"/> as the last property inside the
    /// closing brace of <paramref name="parentObj"/>.
    /// </summary>
    private static string InsertIntoObject(string source, JObject parentObj, string propertyLine)
    {
        var info = (IJsonLineInfo)parentObj;
        int open = LineColToOffset(source, info.LineNumber, info.LinePosition);
        if (open >= source.Length || source[open] != '{')
            throw new InvalidOperationException("Cannot locate the destination object.");

        var last = parentObj.Properties().LastOrDefault();
        int insertAt = last == null ? open + 1 : PropertyRange(source, last).End;
        string separator = last == null ? string.Empty : ",";
        string newline = source.Contains("\r\n") ? "\r\n" : "\n";
        string suffix = source[insertAt] == '}' ? newline : string.Empty;
        return source.Insert(insertAt, separator + newline + propertyLine + suffix);
    }

    private static string DeleteProperty(string source, JToken target)
    {
        if (target.Parent is not JProperty property) return source;
        var (start, _, end) = PropertyRange(source, property);
        while (start > 0 && source[start - 1] is ' ' or '\t') start--;
        while (end < source.Length && source[end] is ' ' or '\t') end++;
        if (end < source.Length && source[end] == ',')
        {
            end++;
            if (end < source.Length && source[end] == '\r') end++;
            if (end < source.Length && source[end] == '\n') end++;
            return source[..start] + source[end..];
        }
        return RemoveTrailingComma(source[..start] + source[end..], start);
    }

    // ── String-level helpers ──────────────────────────────────────────────

    /// <summary>
    /// Converts a 1-based Newtonsoft line/column to a 0-based char offset.
    /// </summary>
    private static int LineColToOffset(string source, int line, int col)
    {
        int i = LineStart(source, line);
        // col is 1-based; subtract 1 for the 0-based offset.
        return Math.Min(i + col - 1, source.Length);
    }

    /// <summary>
    /// Measures how many characters a scalar token (string, number, bool, null)
    /// occupies in the source at <paramref name="startOffset"/>.
    /// </summary>
    private static int MeasureTokenLength(string source, int startOffset, JToken token)
    {
        return token.Type switch
        {
            JTokenType.String => MeasureStringLength(source, startOffset),
            JTokenType.Boolean => token.Value<bool>() ? 4 : 5,  // "true" / "false"
            JTokenType.Null => 4,                              // "null"
            JTokenType.Integer or JTokenType.Float => MeasureNumberLength(source, startOffset),
            _ => token.ToString().Length
        };
    }

    private static int MeasureStringLength(string source, int start)
    {
        // Walk from the opening '"' to the closing '"', respecting escapes.
        if (start >= source.Length || source[start] != '"') return 0;
        int i = start + 1;
        while (i < source.Length)
        {
            if (source[i] == '\\') { i += 2; continue; }
            if (source[i] == '"') { i++; break; }
            i++;
        }
        return i - start;
    }

    private static int MeasureNumberLength(string source, int start)
    {
        int i = start;
        while (i < source.Length && !char.IsWhiteSpace(source[i])
               && source[i] != ',' && source[i] != '}' && source[i] != ']' && source[i] != '/')
            i++;
        return i - start;
    }

    /// <summary>
    /// Finds the offset of the closing <c>}</c> or <c>]</c> that matches the
    /// opening bracket at <paramref name="openOffset"/>.
    /// Correctly handles nested structures, strings, and comments.
    /// </summary>
    private static int FindMatchingClose(string source, int openOffset)
    {
        char open = source[openOffset];
        char close = open == '{' ? '}' : ']';
        int depth = 0;
        int i = openOffset;

        while (i < source.Length)
        {
            char c = source[i];

            if (c == '"') { i = SkipString(source, i); continue; }
            if (c == '/' && i + 1 < source.Length)
            {
                if (source[i + 1] == '/') { i = SkipLineComment(source, i); continue; }
                if (source[i + 1] == '*') { i = SkipBlockComment(source, i); continue; }
            }

            if (c == open) depth++;
            if (c == close) { depth--; if (depth == 0) return i + 1; }

            i++;
        }

        return source.Length;
    }

    /// <summary>
    /// Skips a quoted string including escaped characters.
    /// </summary>

    private static int SkipString(string s, int i)
    {
        i++; // skip opening '"'
        while (i < s.Length)
        {
            if (s[i] == '\\') { i += 2; continue; }
            if (s[i] == '"') { return i + 1; }
            i++;
        }
        return i;
    }

    private static int SkipLineComment(string s, int i)
    {
        while (i < s.Length && s[i] != '\n') i++;
        return i;
    }

    private static int SkipBlockComment(string s, int i)
    {
        i += 2; // skip '/*'
        while (i < s.Length - 1)
        {
            if (s[i] == '*' && s[i + 1] == '/') return i + 2;
            i++;
        }
        return s.Length;
    }

    /// <summary>
    /// Removes a trailing comma from the line immediately before
    /// <paramref name="offset"/> if one is present.
    /// </summary>
    private static string RemoveTrailingComma(string source, int offset)
    {
        // Scan backward from offset to find the previous non-whitespace char.
        int i = offset - 1;
        while (i >= 0 && (source[i] == '\r' || source[i] == '\n' || source[i] == ' ' || source[i] == '\t'))
            i--;

        if (i >= 0 && source[i] == ',')
            return source[..i] + source[(i + 1)..];

        return source;
    }

    // ── Indentation and formatting ─────────────────────────────────────────

    /// <summary>
    /// Detects the indentation unit used in <paramref name="source"/> by
    /// examining lines that contain JSON property keys (i.e. contain <c>":"</c>)
    /// and measuring their leading whitespace. Handles both spaces and tabs.
    /// Falls back to 2 spaces if the file has no indented properties.
    /// </summary>
    private static string DetectIndentUnit(string source)
    {
        foreach (var line in source.Split('\n'))
        {
            // Only consider lines that look like JSON properties.
            if (!line.Contains("\":")) continue;

            int len = line.Length;
            if (len == 0) continue;

            if (line[0] == '\t')
            {
                // Tab-indented file — count leading tabs.
                int tabs = 0;
                while (tabs < len && line[tabs] == '\t') tabs++;
                if (tabs > 0) return "\t";
            }
            else if (line[0] == ' ')
            {
                // Space-indented — the leading spaces on the first indented
                // property line IS the indent unit (one level deep).
                int spaces = 0;
                while (spaces < len && line[spaces] == ' ') spaces++;
                if (spaces > 0) return new string(' ', spaces);
            }
        }
        return "  "; // default: 2 spaces
    }

    private static string GetIndent(int depth, string source)
        => string.Concat(Enumerable.Repeat(DetectIndentUnit(source), depth));

    private static string BuildPropertyLine(string key, string jsonValue, string indent)
    {
        // Parse the value to get canonical formatting.  ParseValueToken falls
        // back to treating unparseable input as a plain string — but for nested
        // object literals built by BuildNestedJson the input IS valid JSON, so
        // JToken.Parse will return a JObject and ToString gives us proper indentation.
        JToken parsed;
        try { parsed = JToken.Parse(jsonValue); }
        catch { parsed = new Newtonsoft.Json.Linq.JValue(jsonValue); }

        var value = parsed.ToString(Formatting.Indented);
        var indentedVal = IndentValue(value, indent);
        return $"{indent}\"{EscapeKey(key)}\": {indentedVal}";
    }

    private static string IndentValue(string value, string indent)
    {
        if (!value.Contains('\n')) return value;
        var lines = value.Split('\n');
        return string.Join('\n', lines.Select((l, i) => i == 0 ? l : indent + l));
    }

    private static string BuildNestedJson(string[] remainingSegments, string leafValue)
    {
        if (remainingSegments.Length == 0)
        {
            // Ensure the leaf is a valid JSON fragment.
            // If the value is not already parseable JSON, treat it as a plain
            // string and quote it so the resulting object literal is valid.
            try { Newtonsoft.Json.Linq.JToken.Parse(leafValue); return leafValue; }
            catch { return Newtonsoft.Json.JsonConvert.SerializeObject(leafValue); }
        }

        var inner = BuildNestedJson(remainingSegments[1..], leafValue);
        return $"{{\n  \"{EscapeKey(remainingSegments[0])}\": {inner}\n}}";
    }

    private static string EscapeKey(string key)
        => key.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // ── Token helpers ─────────────────────────────────────────────────────

    private static JToken? GetToken(JObject root, string[] segments)
    {
        JToken? current = root;
        foreach (var seg in segments)
        {
            if (current is JObject obj)
            {
                current = obj[seg];
            }
            else if (current is JArray arr && int.TryParse(seg, out var idx))
            {
                if (idx < 0 || idx >= arr.Count) return null;
                current = arr[idx];
            }
            else return null;

            if (current is null) return null;
        }
        return current;
    }

    private static JToken ParseValueToken(string jsonValue)
    {
        if (string.IsNullOrEmpty(jsonValue)) return JValue.CreateNull();
        try { return JToken.Parse(jsonValue); }
        catch { return new JValue(jsonValue); }
    }

    private static string[] SplitPath(string path)
        => InternalHelpers.SplitPath(path);
    // ── Array operations ──────────────────────────────────────────────────

    /// <summary>
    /// Appends <paramref name="jsonValue"/> as a new item at the end of the
    /// JSON array at <paramref name="keyPath"/> in <paramref name="originalJson"/>.
    /// If the key does not exist, a new single-item array is created.
    /// If the key exists but is not an array, returns a failure message.
    /// </summary>
    public static (string result, string? error) AppendToArray(
        string originalJson, string keyPath, string jsonValue)
    {
        var root = Parse(originalJson);
        var segments = SplitPath(keyPath);
        var existing = GetNestedToken(root, segments);

        JToken newItem;
        try { newItem = JToken.Parse(jsonValue); }
        catch { newItem = new JValue(jsonValue); }

        if (existing is null)
        {
            // Key does not exist — create a new array with one item.
            var arr = new JArray(newItem);
            SetNestedToken(root, segments, arr);
            return (SerializePreserving(originalJson, root, keyPath, arr.ToString(Formatting.Indented)), null);
        }

        if (existing is not JArray jArray)
            return (originalJson, $"'{keyPath}' exists but is not an array.");

        // Append in place on the JToken tree — but we can't serialize back
        // with comments, so we do string surgery: find the closing ']' and
        // insert before it.
        jArray.Add(newItem);

        // Use string surgery to insert the new item before the closing ']'.
        var itemJson = newItem.ToString(Formatting.None);

        return (InsertArrayItem(originalJson, keyPath, itemJson), null);
    }

    /// <summary>
    /// Removes the array item at zero-based <paramref name="index"/> from the
    /// array at <paramref name="keyPath"/>. Remaining items are not re-keyed in
    /// the source (JSON arrays are positional, not keyed).
    /// </summary>
    public static (string result, string? error) RemoveFromArray(
        string originalJson, string keyPath, int index)
    {
        var root = Parse(originalJson);
        var segments = SplitPath(keyPath);
        var existing = GetNestedToken(root, segments);

        if (existing is null)
            return (originalJson, $"Key '{keyPath}' not found.");

        if (existing is not JArray jArray)
            return (originalJson, $"'{keyPath}' is not an array.");

        if (index < 0 || index >= jArray.Count)
            return (originalJson, $"Index {index} is out of range (array has {jArray.Count} items).");

        // String surgery: find the array in the source and remove the nth item line.
        return (RemoveArrayItemAtIndex(originalJson, keyPath, index, jArray.Count), null);
    }

    // ── Array string-surgery helpers ──────────────────────────────────────

    /// <summary>
    /// Inserts a formatted item line before the closing <c>]</c> of the array
    /// identified by <paramref name="keyPath"/> in <paramref name="source"/>.
    /// </summary>
    private static string InsertArrayItem(string source, string keyPath, string itemJson)
    {
        // Locate the array's opening bracket.
        var segments = SplitPath(keyPath);
        var root = Parse(source);
        var arrToken = GetNestedToken(root, segments) as JArray;
        if (arrToken is null) return source;

        var lineInfo = (IJsonLineInfo)arrToken;
        int openBracket = LineColToOffset(source, lineInfo.LineNumber, lineInfo.LinePosition);
        if (openBracket >= source.Length || source[openBracket] != '[')
            throw new InvalidOperationException("Cannot locate the array.");

        int closeBracket = FindMatchingCloseBracket(source, openBracket);

        // Walk backward from closing ']' to find the last non-whitespace char.
        int insertAt = closeBracket - 2; // closeBracket points past ']'
        while (insertAt > openBracket && char.IsWhiteSpace(source[insertAt]))
            insertAt--;
        insertAt++;

        // The array is re-parsed from the source, so its count is the number of
        // items already present — the item being added is not in it yet. A
        // separating comma is needed whenever the array is non-empty.
        bool hadItems = arrToken.Count > 0;
        string separator = hadItems ? "," : string.Empty;

        // Indent the new item to match the items already in the array. When the
        // array is empty, fall back to one indent unit deeper than the key.
        string itemIndent = hadItems
            ? DetectItemIndent(source, openBracket)
            : string.Concat(Enumerable.Repeat(DetectIndentUnit(source), segments.Length + 1));

        // Keep the closing bracket's own indentation: it sits on its own line
        // after the last item, so re-use the whitespace that preceded it.
        var tail = source[insertAt..(closeBracket - 1)];
        int lastNewline = tail.LastIndexOf('\n');
        string closingIndent = lastNewline >= 0 ? tail[(lastNewline + 1)..] : tail;

        string insertion = $"{separator}\n{itemIndent}{itemJson}\n{closingIndent}";

        return source[..insertAt] + insertion + source[(closeBracket - 1)..];
    }

    /// <summary>
    /// Returns the leading whitespace of the first item line inside the array
    /// that starts at <paramref name="openBracket"/>, so a newly appended item
    /// lines up with its siblings.
    /// </summary>
    private static string DetectItemIndent(string source, int openBracket)
    {
        int i = openBracket + 1;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == ' ' || c == '\t') { i++; continue; }
            if (c == '\r' || c == '\n')
            {
                // Move to the next line and measure its indentation.
                int lineStart = i;
                while (lineStart < source.Length && (source[lineStart] == '\r' || source[lineStart] == '\n'))
                    lineStart++;
                int indentEnd = lineStart;
                while (indentEnd < source.Length && (source[indentEnd] == ' ' || source[indentEnd] == '\t'))
                    indentEnd++;
                return indentEnd > lineStart ? source[lineStart..indentEnd] : string.Empty;
            }
            break;
        }
        return string.Empty;
    }

    /// <summary>
    /// Removes the item at <paramref name="index"/> from the array at
    /// <paramref name="keyPath"/> by locating it in the source text by
    /// counting item-start positions inside the array's brackets.
    /// </summary>
    private static string RemoveArrayItemAtIndex(
        string source, string keyPath, int index, int totalCount)
    {
        var segments = SplitPath(keyPath);
        var root = Parse(source);
        var arrToken = GetNestedToken(root, segments) as JArray;
        if (arrToken is null) return source;

        var lineInfo = (IJsonLineInfo)arrToken;
        int openBracket = LineColToOffset(source, lineInfo.LineNumber, lineInfo.LinePosition);
        if (openBracket >= source.Length || source[openBracket] != '[')
            throw new InvalidOperationException("Cannot locate the array.");

        int closeBracket = FindMatchingCloseBracket(source, openBracket);

        // Walk through the array content and find the start/end of the nth item.
        var (itemStart, itemEnd) = FindArrayItemSpan(source, openBracket, closeBracket, index, totalCount);
        if (itemStart < 0) return source;

        var result = source[..itemStart] + source[itemEnd..];

        // Clean up orphaned trailing comma if we removed a non-last item.
        if (index < totalCount - 1)
        {
            // Nothing to do — we already removed the item and its trailing comma
            // is included in itemEnd.
        }
        else
        {
            // Removed the last item — clean up trailing comma on the new last item.
            result = RemoveTrailingComma(result, itemStart);
        }

        return result;
    }

    /// <summary>
    /// Returns the (start, end) character span of the nth item inside an array,
    /// including any leading/trailing whitespace on its line(s) and a following
    /// comma if present. The span is suitable for direct removal.
    /// </summary>
    private static (int start, int end) FindArrayItemSpan(
        string source, int openBracket, int closeBracket, int targetIndex, int totalCount)
    {
        int i = openBracket + 1; // skip '['
        int itemNo = 0;

        while (i < closeBracket - 1)
        {
            // Skip whitespace between items.
            while (i < source.Length && char.IsWhiteSpace(source[i])) i++;

            if (i >= closeBracket - 1) break;

            // Skip comments.
            if (source[i] == '/' && i + 1 < source.Length)
            {
                if (source[i + 1] == '/') { i = SkipLineComment(source, i); continue; }
                if (source[i + 1] == '*') { i = SkipBlockComment(source, i); continue; }
            }

            // Consume only indentation. Compact arrays can share a line with other keys.
            int lineStart = i;
            while (lineStart > openBracket + 1 && source[lineStart - 1] is ' ' or '\t') lineStart--;

            // Measure the item extent.
            int itemEnd;
            if (source[i] == '{' || source[i] == '[')
            {
                itemEnd = source[i] == '{' ? FindMatchingClose(source, i) : FindMatchingCloseBracket(source, i);
            }
            else if (source[i] == '"')
            {
                itemEnd = SkipString(source, i);
            }
            else
            {
                itemEnd = i;
                while (itemEnd < source.Length
                    && source[itemEnd] != ','
                    && source[itemEnd] != ']'
                    && source[itemEnd] != '\n')
                    itemEnd++;
            }

            // Include trailing comma if present.
            int afterItem = itemEnd;
            while (afterItem < source.Length && source[afterItem] is ' ' or '	') afterItem++;
            if (afterItem < source.Length && source[afterItem] == ',') afterItem++;

            // Include the trailing newline.
            if (afterItem < source.Length && source[afterItem] == '\n') afterItem++;

            if (itemNo == targetIndex)
                return (lineStart, afterItem);

            i = afterItem;
            itemNo++;
        }

        return (-1, -1);
    }

    // ── Bracket scanning helpers ──────────────────────────────────────────

    private static int FindMatchingCloseBracket(string source, int openOffset)
    {
        int depth = 0;
        int i = openOffset;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '"') { i = SkipString(source, i); continue; }
            if (c == '/' && i + 1 < source.Length)
            {
                if (source[i + 1] == '/') { i = SkipLineComment(source, i); continue; }
                if (source[i + 1] == '*') { i = SkipBlockComment(source, i); continue; }
            }
            if (c == '[') depth++;
            if (c == ']') { depth--; if (depth == 0) return i + 1; }
            i++;
        }
        return source.Length;
    }

    // ── JObject/JArray tree navigation (for array write path) ────────────

    private static JToken? GetNestedToken(JObject root, string[] segments)
    {
        JToken? current = root;
        foreach (var seg in segments)
        {
            if (current is JObject obj) { current = obj[seg]; }
            else if (current is JArray arr && int.TryParse(seg, out var idx)) { current = arr[idx]; }
            else return null;
            if (current is null) return null;
        }
        return current;
    }

    private static void SetNestedToken(JObject root, string[] segments, JToken value)
    {
        JObject current = root;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (current[segments[i]] is not JObject child)
            {
                child = new JObject();
                current[segments[i]] = child;
            }
            current = child;
        }
        current[segments[^1]] = value;
    }

    private static string SerializePreserving(
        string originalJson, JObject mutatedRoot, string keyPath, string valueJson)
    {
        // For the case where the key didn't exist, we delegate to SetValue
        // which handles insertion with comment preservation.
        return SetValue(originalJson, keyPath, valueJson);
    }

}
