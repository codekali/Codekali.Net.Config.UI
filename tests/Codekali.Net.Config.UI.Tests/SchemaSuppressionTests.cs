using Codekali.Net.Config.UI.Models;
using Codekali.Net.Config.UI.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Codekali.Net.Config.UI.Tests;

/// <summary>
/// Tests for the <c>// schema-ignore</c> suppression marker.
///
/// The marker exempts a key (and its whole subtree) from schema validation.
/// Two placements are supported: on the same line as the key, and on the line
/// immediately above it. The feature had no automated coverage at all, so
/// these tests lock in the placement rules and the subtree inheritance.
/// </summary>
public class SchemaSuppressionTests
{
    /// <summary>
    /// A schema that requires <c>Strict</c> to be a number, so a violation is
    /// reported for a key of the wrong type.
    /// </summary>
    private const string TypeSchema = """
        {
          "type": "object",
          "properties": {
            "Strict": { "type": "number" },
            "Loose":   { "type": "number" }
          }
        }
        """;

    private static SchemaValidationService BuildService(string schemaJson = TypeSchema)
    {
        var options = new ConfigUIOptions { SchemaJson = schemaJson };
        return new SchemaValidationService(options, NullLogger<SchemaValidationService>.Instance);
    }

    // ── marker placement ───────────────────────────────────────────────────

    [Fact]
    public async Task CancelledFirstLoad_CanRetryWithConcurrentReaders()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, TypeSchema);
            var service = new SchemaValidationService(new ConfigUIOptions { SchemaPath = path },
                NullLogger<SchemaValidationService>.Instance);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.GetSchemaJsonAsync(new CancellationToken(true)));
            var readers = Enumerable.Range(0, 24).Select(_ => service.GetSchemaJsonAsync());
            Assert.All(await Task.WhenAll(readers), json => Assert.Equal(TypeSchema, json));
            Assert.Equal(TypeSchema, service.GetSchemaJson());
            Assert.Single(await service.ValidateAsync("""{"Strict":"wrong"}"""));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MarkerOnTheSameLineAsTheKey_SuppressesTheKey()
    {
        var svc = BuildService();

        var json = """
            {
              "Strict": "not-a-number", // schema-ignore
              "Loose": "also-not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath == "Strict");
        violations.Should().Contain(v => v.KeyPath == "Loose");
    }

    [Fact]
    public async Task MarkerOnTheLineAbove_SuppressesTheKey()
    {
        var svc = BuildService();

        var json = """
            {
              // schema-ignore
              "Strict": "not-a-number",
              "Loose": "also-not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath == "Strict");
        violations.Should().Contain(v => v.KeyPath == "Loose");
    }

    [Fact]
    public async Task MarkerWithSurroundingTextOnItsOwnLine_SuppressesTheKey()
    {
        var svc = BuildService();

        var json = """
            {
              // schema-ignore — set by the deployment pipeline
              "Strict": "not-a-number",
              "Loose": "also-not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath == "Strict");
        violations.Should().Contain(v => v.KeyPath == "Loose");
    }

    [Fact]
    public async Task NoMarker_ReportsTheViolation()
    {
        var svc = BuildService();

        var json = """
            {
              "Strict": "not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().Contain(v => v.KeyPath == "Strict" && v.Keyword == "type");
    }

    // ── subtree inheritance ────────────────────────────────────────────────

    [Fact]
    public async Task MarkerOnAParentObject_SuppressesTheWholeSubtree()
    {
        var svc = BuildService("""
            {
              "type": "object",
              "properties": {
                "Group": {
                  "type": "object",
                  "properties": {
                    "Inner": { "type": "number" }
                  }
                }
              }
            }
            """);

        var json = """
            {
              // schema-ignore
              "Group": {
                "Inner": "not-a-number"
              }
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath.StartsWith("Group"));
    }

    [Fact]
    public async Task MarkerOnALeafKey_DoesNotSuppressItsSiblings()
    {
        var svc = BuildService("""
            {
              "type": "object",
              "properties": {
                "Group": {
                  "type": "object",
                  "properties": {
                    "Inner":   { "type": "number" },
                    "Sibling": { "type": "number" }
                  }
                }
              }
            }
            """);

        var json = """
            {
              "Group": {
                "Inner": "not-a-number", // schema-ignore
                "Sibling": "also-not-a-number"
              }
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath == "Group:Inner");
        violations.Should().Contain(v => v.KeyPath == "Group:Sibling");
    }

    // ── required-key handling ──────────────────────────────────────────────

    [Fact]
    public async Task MarkerDoesNotSuppressAnUnrelatedMissingRequiredKey()
    {
        var svc = BuildService("""
            {
              "type": "object",
              "required": ["Suppressed", "Reported"]
            }
            """);

        var json = """
            {
              // schema-ignore
              "Reported": "present"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        // The marker applies to the next *declared* key, which is "Reported".
        // "Suppressed" is absent from the document entirely, so it has no
        // declaration line to carry a marker and must still be reported.
        violations.Should().Contain(v => v.KeyPath == "Suppressed" && v.Keyword == "required");
        violations.Should().NotContain(v => v.KeyPath == "Reported");
    }

    [Fact]
    public async Task MarkerOnAPresentRequiredKey_LeavesMissingRequiredKeysReported()
    {
        var svc = BuildService("""
            {
              "type": "object",
              "required": ["Marked", "Missing"]
            }
            """);

        var json = """
            {
              // schema-ignore
              "Marked": "present"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        // "Marked" is present, so it satisfies the requirement whether or not
        // the marker applies. "Missing" is absent and must still be reported.
        violations.Should().Contain(v => v.KeyPath == "Missing" && v.Keyword == "required");
        violations.Should().NotContain(v => v.KeyPath == "Marked");
    }

    // ── the marker is matched as a token ───────────────────────────────────

    [Fact]
    public async Task MarkerTextInsideAValue_DoesNotSuppressTheKey()
    {
        var svc = BuildService();

        // The value happens to contain the marker text, but it is not a comment.
        // Matching the marker as a bare substring would silently exempt this
        // key and hide a genuine violation.
        var json = """
            {
              "Strict": "value with schema-ignore inside it"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().Contain(v => v.KeyPath == "Strict" && v.Keyword == "type");
    }

    [Fact]
    public async Task MarkerAsPartOfALongerWord_DoesNotSuppressTheKey()
    {
        var svc = BuildService();

        // "schema-ignore-extra" is a different word, not the marker.
        var json = """
            {
              // schema-ignore-extra
              "Strict": "not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().Contain(v => v.KeyPath == "Strict" && v.Keyword == "type");
    }

    [Fact]
    public async Task MarkerInsideABlockComment_IsNotRecognised()
    {
        var svc = BuildService();

        // Only the line-comment form is the marker.
        var json = """
            {
              /* schema-ignore */
              "Strict": "not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().Contain(v => v.KeyPath == "Strict" && v.Keyword == "type");
    }

    [Fact]
    public async Task MarkerWithNoSpaceAfterTheSlashes_SuppressesTheKey()
    {
        var svc = BuildService();

        var json = """
            {
              //schema-ignore
              "Strict": "not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().NotContain(v => v.KeyPath == "Strict");
    }

    // ── no marker anywhere ─────────────────────────────────────────────────

    [Fact]
    public async Task MarkerSomewhereUnrelated_DoesNotSuppressAnyKey()
    {
        var svc = BuildService();

        var json = """
            {
              "Unrelated": {
                // schema-ignore
                "Nested": 1
              },
              "Strict": "not-a-number"
            }
            """;

        var violations = await svc.ValidateAsync(json);

        violations.Should().Contain(v => v.KeyPath == "Strict");
    }
}
