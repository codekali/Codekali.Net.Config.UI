namespace Codekali.Net.Config.UI.Models;

/// <summary>Conventional environment names for the Config UI allow-list.</summary>
public static class EnvironmentNames
{
    public const string Development = "Development";
    public const string Staging = "Staging";
    public const string Production = "Production";

    /// <summary>Build an allow-list from standard environment names.</summary>
    public static IReadOnlyList<string> FromEnum(params AllowedEnvironment[] values) =>
        values.Select(value => Enum.GetName(value) ?? throw new ArgumentOutOfRangeException(nameof(values)))
              .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Append a named environment without changing the original allow-list.</summary>
    public static IReadOnlyList<string> AddCustom(this IReadOnlyList<string> names, string custom)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(custom);
        return names.Append(custom.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Replace the standard environments and return the options for chaining.</summary>
    public static ConfigUIOptions AllowEnvironments(this ConfigUIOptions options, params AllowedEnvironment[] values)
    {
        options.AllowedEnvironments = FromEnum(values);
        return options;
    }

    /// <summary>Include a custom environment such as UAT.</summary>
    public static ConfigUIOptions AllowCustomEnvironment(this ConfigUIOptions options, string name)
    {
        options.AllowedEnvironments = options.AllowedEnvironments.AddCustom(name);
        return options;
    }
}

/// <summary>Standard ASP.NET Core host environments.</summary>
public enum AllowedEnvironment { Development, Staging, Production }
