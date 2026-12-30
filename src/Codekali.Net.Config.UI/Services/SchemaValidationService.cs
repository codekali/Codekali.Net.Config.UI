using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Codekali.Net.Config.UI.Interfaces;
using Codekali.Net.Config.UI.Models;
using Microsoft.Extensions.Logging;

namespace Codekali.Net.Config.UI.Services;

/// <summary>
/// Validates appsettings JSON against a JSON Schema draft-07 subset.
/// Supported keywords: type, required, properties, additionalProperties,
/// minLength, maxLength, pattern, minimum, maximum, enum, minItems, maxItems.
/// </summary>
/// <remarks>
/// <para>
/// <b>Suppression</b> — a key whose line carries the comment
/// <c>// schema-ignore</c> is exempt from validation. The marker is matched
/// against the raw source text, so the comment must sit on the same line as
/// the key (or immediately above it).
/// </para>
/// </remarks>
internal sealed class SchemaValidationService : ISchemaValidationService
{
    /// <summary>
    /// The comment marker that exempts a key from schema validation.
    /// </summary>
    private const string SuppressionMarker = "schema-ignore";

    /// <summary>
    /// Matches the suppression marker as a whole comment token — <c>//</c>
    /// followed by optional whitespace and the marker, not followed by a word
    /// character or a hyphen.
    /// </summary>
    /// <remarks>
    /// The marker is matched as a token rather than as a bare substring so
    /// that a key whose <em>value</em> happens to contain the text
    /// "schema-ignore" is not silently exempted from validation. The
    /// negative lookahead also rejects a longer word that merely starts with
    /// the marker, such as "schema-ignore-extra", while still allowing
    /// trailing prose after the marker ("// schema-ignore — set by CI").
    /// </remarks>
    private static readonly Regex _suppressionMarkerPattern = new(
        @"//\s*" + Regex.Escape(SuppressionMarker) + @"(?![\w-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly ConfigUIOptions _options;
    private readonly ILogger<SchemaValidationService> _logger;

    // Lazily loaded and cached schema — null until first access.
    private string? _schemaJson;
    private JsonObject? _schemaRoot;
    private volatile bool _loaded;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    public SchemaValidationService(ConfigUIOptions options, ILogger<SchemaValidationService> logger)
    {
        _options = options;
        _logger = logger;
    }

    public bool IsSchemaConfigured =>
        !string.IsNullOrWhiteSpace(_options.SchemaJson) ||
        !string.IsNullOrWhiteSpace(_options.SchemaPath);

    public string? GetSchemaJson()
    {
        // Retain the synchronous API for existing callers.
        if (_loaded) return _schemaJson;
        _loadGate.Wait();
        try
        {
            if (!_loaded)
            {
                var path = ResolveSchemaPath();
                ParseSchema(path is null ? _options.SchemaJson : File.ReadAllText(path));
                _loaded = true;
            }
        }
        finally { _loadGate.Release(); }
        return _schemaJson;
    }

    public async Task<string?> GetSchemaJsonAsync(CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return _schemaJson;
    }

    public async Task<IReadOnlyList<SchemaViolation>> ValidateAsync(
        string rawJson, CancellationToken ct = default)
    {
        if (!IsSchemaConfigured) return [];

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (_schemaRoot is null) return [];

        var doc = JsonPatchHelper.ParseObject(rawJson);
        if (doc is null)
            return [new SchemaViolation { KeyPath = "$", Message = "Document is not a valid JSON object.", Keyword = "type", Severity = "error" }];

        // Collect the keys the developer marked with "// schema-ignore".
        var suppressed = CollectSuppressedKeys(rawJson);

        var violations = new List<SchemaViolation>();
        ValidateObject(doc, _schemaRoot, "$", violations, suppressed);
        return violations;
    }

    /// <summary>
    /// Scans the raw JSON text for <c>// schema-ignore</c> comments and returns the
    /// set of key paths they suppress. A marker applies to the key declared on the
    /// same line, or to the first key declared on the following line when the marker
    /// sits on a line of its own.
    /// </summary>
    private static HashSet<string> CollectSuppressedKeys(string rawJson)
    {
        var suppressed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawJson)) return suppressed;

        // Stack of key names for the objects/arrays currently open.
        var stack = new Stack<string>();

        // True when the previous line was a bare "// schema-ignore" marker, which
        // therefore applies to the next key that is declared.
        var markerOnPreviousLine = false;

        foreach (var rawLine in rawJson.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            if (trimmed.Length == 0) continue;

            var hasMarker = _suppressionMarkerPattern.IsMatch(line);

            // A quoted key at the start of the line: "Key": value
            var keyMatch = Regex.Match(trimmed, "^\"(?<key>[^\"]+)\"\\s*:");

            if (!keyMatch.Success)
            {
                // No key on this line. A marker here applies to the next key.
                if (hasMarker)
                    markerOnPreviousLine = true;

                // Still track closing brackets so the path stack stays correct.
                UpdateStackForClosures(line, stack);
                continue;
            }

            var key = keyMatch.Groups["key"].Value;
            var path = stack.Count > 0
                ? string.Join(":", stack.Reverse()) + ":" + key
                : key;

            if (hasMarker || markerOnPreviousLine)
                suppressed.Add(path);

            markerOnPreviousLine = false;

            // Decide whether this key opens a container, based on the brackets that
            // appear after the key's colon on the same line.
            var afterColon = trimmed[(keyMatch.Index + keyMatch.Length)..];
            var opens = afterColon.Count(c => c == '{' || c == '[');
            var closes = afterColon.Count(c => c == '}' || c == ']');

            if (opens > closes)
                stack.Push(key);
            else if (opens < closes)
            {
                // This line also closes one or more ancestors.
                for (var i = 0; i < closes - opens; i++)
                    if (stack.Count > 0) stack.Pop();
            }
        }

        return suppressed;
    }

    /// <summary>
    /// Pops the path stack for any closing brackets that appear on <paramref name="line"/>
    /// without a matching opening bracket on the same line.
    /// </summary>
    private static void UpdateStackForClosures(string line, Stack<string> stack)
    {
        var opens = line.Count(c => c == '{' || c == '[');
        var closes = line.Count(c => c == '}' || c == ']');
        for (var i = 0; i < closes - opens; i++)
            if (stack.Count > 0) stack.Pop();
    }

    /// <summary>
    /// Returns true when the given key path has been suppressed by a
    /// <c>// schema-ignore</c> comment.
    /// </summary>
    private static bool IsSuppressed(string path, HashSet<string> suppressed)
    {
        if (suppressed.Count == 0) return false;
        if (suppressed.Contains(path)) return true;

        // A marker on a parent object suppresses everything beneath it.
        var index = path.LastIndexOf(':');
        while (index > 0)
        {
            var parent = path[..index];
            if (suppressed.Contains(parent)) return true;
            index = parent.LastIndexOf(':');
        }

        return false;
    }

    // ── Schema loading ────────────────────────────────────────────────────

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (_loaded) return;
        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            var path = ResolveSchemaPath();
            ParseSchema(path is null ? _options.SchemaJson
                : await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
            _loaded = true;
        }
        finally { _loadGate.Release(); }
    }

    private string? ResolveSchemaPath()
    {
        if (!string.IsNullOrWhiteSpace(_options.SchemaJson) ||
            string.IsNullOrWhiteSpace(_options.SchemaPath)) return null;

        var path = Path.Combine(_options.ConfigDirectory ?? Directory.GetCurrentDirectory(), _options.SchemaPath);
        if (File.Exists(path)) return path;
        _logger.LogWarning("[ConfigUI Schema] Schema file not found: {Path}", path);
        return null;
    }

    private void ParseSchema(string? json)
    {
        _schemaJson = json;
        if (string.IsNullOrWhiteSpace(_schemaJson)) return;

        try
        {
            _schemaRoot = JsonNode.Parse(_schemaJson) as JsonObject;
            if (_schemaRoot is null)
                _logger.LogWarning("[ConfigUI Schema] Schema root is not a JSON object.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "[ConfigUI Schema] Failed to parse schema JSON.");
            _schemaJson = null;
        }
    }

    // ── Validation walker ─────────────────────────────────────────────────

    private void ValidateObject(
        JsonObject doc, JsonObject schema, string path, List<SchemaViolation> violations, HashSet<string> suppressed)
    {
        // ── required ──────────────────────────────────────────────────────
        if (schema["required"] is JsonArray required)
        {
            foreach (var item in required)
            {
                var key = item?.GetValue<string>();
                if (key is null) continue;
                var requiredPath = path == "$" ? key : $"{path}:{key}";
                if (IsSuppressed(requiredPath, suppressed)) continue;
                if (!doc.ContainsKey(key))
                    violations.Add(new SchemaViolation
                    {
                        KeyPath = $"{path}:{key}".TrimStart('$').TrimStart(':'),
                        Message = $"Required key '{key}' is missing.",
                        Keyword = "required",
                        Severity = "error"
                    });
            }
        }

        // ── properties ────────────────────────────────────────────────────
        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (key, propSchema) in properties)
            {
                if (propSchema is not JsonObject propObj) continue;
                var childPath = path == "$" ? key : $"{path}:{key}";

                // A "// schema-ignore" marker exempts this key (and its subtree).
                if (IsSuppressed(childPath, suppressed)) continue;

                if (!doc.TryGetPropertyValue(key, out var value) || value is null)
                    continue; // missing optional — required check above handles it

                ValidateNode(value, propObj, childPath, violations, suppressed);
            }
        }

        // ── additionalProperties: false ───────────────────────────────────
        if (schema["additionalProperties"] is JsonValue apVal &&
            apVal.TryGetValue<bool>(out var apBool) && !apBool)
        {
            if (schema["properties"] is JsonObject definedProps)
            {
                foreach (var (key, _) in doc)
                {
                    if (!definedProps.ContainsKey(key))
                        violations.Add(new SchemaViolation
                        {
                            KeyPath = path == "$" ? key : $"{path}:{key}",
                            Message = $"Additional property '{key}' is not allowed.",
                            Keyword = "additionalProperties",
                            Severity = "warning"
                        });
                }
            }
        }
    }

    private void ValidateNode(
        JsonNode node, JsonObject schema, string path, List<SchemaViolation> violations, HashSet<string> suppressed)
    {
        // ── type ──────────────────────────────────────────────────────────
        if (schema["type"] is JsonValue typeVal && typeVal.TryGetValue<string>(out var expectedType))
        {
            var actualType = GetJsonType(node);
            if (!TypeMatches(actualType, expectedType))
            {
                violations.Add(new SchemaViolation
                {
                    KeyPath = path,
                    Message = $"Expected type '{expectedType}' but got '{actualType}'.",
                    Keyword = "type",
                    Severity = "error"
                });
                return; // further checks on mismatched type are noisy
            }
        }

        switch (node)
        {
            case JsonObject obj:
                ValidateObject(obj, schema, path, violations, suppressed);
                break;

            case JsonArray arr:
                ValidateArray(arr, schema, path, violations, suppressed);
                break;

            case JsonValue val:
                ValidateScalar(val, schema, path, violations);
                break;
        }
    }

    private static void ValidateScalar(
        JsonValue val, JsonObject schema, string path, List<SchemaViolation> violations)
    {
        // ── enum ──────────────────────────────────────────────────────────
        if (schema["enum"] is JsonArray enumArr)
        {
            var raw = val.ToJsonString();
            var match = enumArr.Any(e => e?.ToJsonString() == raw);
            if (!match)
            {
                var allowed = string.Join(", ", enumArr.Select(e => e?.ToJsonString() ?? "null"));
                violations.Add(new SchemaViolation
                {
                    KeyPath = path,
                    Message = $"Value must be one of: {allowed}.",
                    Keyword = "enum",
                    Severity = "error"
                });
            }
        }

        // ── string keywords ───────────────────────────────────────────────
        if (val.TryGetValue<string>(out var str))
        {
            if (schema["minLength"] is JsonValue minLenVal && minLenVal.TryGetValue<int>(out var minLen) && str.Length < minLen)
                violations.Add(new SchemaViolation { KeyPath = path, Message = $"Must be at least {minLen} character(s) long.", Keyword = "minLength", Severity = "error" });

            if (schema["maxLength"] is JsonValue maxLenVal && maxLenVal.TryGetValue<int>(out var maxLen) && str.Length > maxLen)
                violations.Add(new SchemaViolation { KeyPath = path, Message = $"Must be at most {maxLen} character(s) long.", Keyword = "maxLength", Severity = "error" });

            if (schema["pattern"] is JsonValue patVal && patVal.TryGetValue<string>(out var pattern))
            {
                try
                {
                    if (!Regex.IsMatch(str, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)))
                        violations.Add(new SchemaViolation { KeyPath = path, Message = $"Value does not match required pattern: {pattern}.", Keyword = "pattern", Severity = "error" });
                }
                catch (RegexMatchTimeoutException)
                {
                    violations.Add(new SchemaViolation { KeyPath = path, Message = "Pattern validation timed out.", Keyword = "pattern", Severity = "warning" });
                }
            }
        }

        // ── numeric keywords ──────────────────────────────────────────────
        if (val.TryGetValue<double>(out var num))
        {
            if (schema["minimum"] is JsonValue minVal && minVal.TryGetValue<double>(out var min) && num < min)
                violations.Add(new SchemaViolation { KeyPath = path, Message = $"Value must be >= {min}.", Keyword = "minimum", Severity = "error" });

            if (schema["maximum"] is JsonValue maxVal && maxVal.TryGetValue<double>(out var max) && num > max)
                violations.Add(new SchemaViolation { KeyPath = path, Message = $"Value must be <= {max}.", Keyword = "maximum", Severity = "error" });
        }
    }

    private void ValidateArray(
        JsonArray arr, JsonObject schema, string path, List<SchemaViolation> violations, HashSet<string> suppressed)
    {
        if (schema["minItems"] is JsonValue minVal && minVal.TryGetValue<int>(out var min) && arr.Count < min)
            violations.Add(new SchemaViolation { KeyPath = path, Message = $"Array must have at least {min} item(s).", Keyword = "minItems", Severity = "error" });

        if (schema["maxItems"] is JsonValue maxVal && maxVal.TryGetValue<int>(out var max) && arr.Count > max)
            violations.Add(new SchemaViolation { KeyPath = path, Message = $"Array must have at most {max} item(s).", Keyword = "maxItems", Severity = "error" });

        if (schema["items"] is JsonObject itemSchema)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not null)
                    ValidateNode(arr[i]!, itemSchema, $"{path}:{i}", violations, suppressed);
            }
        }
    }

    // ── Type helpers ──────────────────────────────────────────────────────

    private static string GetJsonType(JsonNode node) => node switch
    {
        JsonObject => "object",
        JsonArray => "array",
        JsonValue val when val.TryGetValue<bool>(out _) => "boolean",
        JsonValue val when val.TryGetValue<long>(out _) || val.TryGetValue<double>(out _) => "number",
        JsonValue val when val.TryGetValue<string>(out _) => "string",
        _ => "null"
    };

    private static bool TypeMatches(string actual, string expected) =>
        expected switch
        {
            "integer" => actual == "number", // JSON has no distinct integer type
            _ => actual == expected
        };
}